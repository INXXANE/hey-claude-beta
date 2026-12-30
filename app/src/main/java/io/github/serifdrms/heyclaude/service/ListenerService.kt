// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.service

import android.Manifest
import android.app.KeyguardManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.content.pm.ServiceInfo
import android.database.ContentObserver
import android.media.AudioAttributes
import android.media.AudioManager
import android.media.AudioRecordingConfiguration
import android.media.MediaRecorder
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.PowerManager
import android.os.SystemClock
import android.os.VibrationEffect
import android.os.Vibrator
import android.provider.Settings
import android.text.format.DateFormat
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import io.github.serifdrms.heyclaude.MainActivity
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.adb.AdbBridge
import io.github.serifdrms.heyclaude.audio.MicCapture
import io.github.serifdrms.heyclaude.audio.MusicPause
import io.github.serifdrms.heyclaude.audio.MusicTap
import io.github.serifdrms.heyclaude.halo.Halo
import io.github.serifdrms.heyclaude.handover.Pcm
import io.github.serifdrms.heyclaude.handover.SentenceRecorder
import io.github.serifdrms.heyclaude.link.Council.Verdict
import io.github.serifdrms.heyclaude.link.Loudness
import io.github.serifdrms.heyclaude.link.PeerLink
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.settings.AppSettings
import io.github.serifdrms.heyclaude.settings.VoiceStore
import io.github.serifdrms.heyclaude.wakeword.WakeWordEngine
import java.util.Date
import java.util.concurrent.Executors
import java.util.concurrent.FutureTask
import java.util.concurrent.TimeUnit
import kotlinx.coroutines.MainScope
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch

/**
 * Foreground service that listens for the wake word while the phone is unlocked and wireless
 * debugging is there to open Claude with.
 *
 * Android only lets a microphone foreground service start while the app is on screen, so it is
 * started from there and then keeps running. The microphone itself is opened and closed as needed.
 */
class ListenerService : Service() {

    private val main = Handler(Looper.getMainLooper())
    private val scope = MainScope()
    private lateinit var settings: AppSettings
    private lateinit var audio: AudioManager
    private lateinit var halo: Halo
    private var engine: WakeWordEngine? = null
    private var mic: MicCapture? = null
    @Volatile private var music: MusicTap? = null
    private lateinit var musicPause: MusicPause

    // Opening Claude takes a while, so it happens here instead of on the main thread.
    private val background = Executors.newSingleThreadExecutor()

    /** When the user's pause ends, on the clock that keeps running while the phone sleeps. */
    private var pausedUntil = 0L
    @Volatile private var claudeStarting = false

    /** This app has opened Claude, and Claude's voice mode is up. */
    private var inConversation = false

    /** The sentence is still being passed on. Claude may be started again meanwhile, if it ends the call by itself. */
    @Volatile private var passing = false

    /** Looks for the voice button of the chat that is open in Claude, while the user is still speaking. */
    @Volatile private var chatButton: FutureTask<String>? = null

    // Only while the user has the option on and this phone is listening.
    @Volatile private var link: PeerLink? = null
    private var linkEvents: LinkEvents? = null
    private var linkKey: ByteArray? = null
    private var wifiLock: WifiManager.MulticastLock? = null

    // What happens after the wake phrase. Changed on the capture thread, or while that is stopped.
    @Volatile private var recorder: SentenceRecorder? = null
    @Volatile private var opening = false

    /** Set from hearing the phrase until it's clear whether another device answers instead. */
    @Volatile private var undecided = false
    private var roomLevel = 0
    private val preroll = ArrayDeque<ShortArray>()
    private val levels = ArrayDeque<Float>()

    // Claude keeps the microphone open while its voice mode is up. Listening at the same time
    // can leave Claude hearing silence, so we stay off until nobody else is recording.
    // Android only tells us that some recording exists, not whose it is or what it hears.
    private val recordingWatch = object : AudioManager.AudioRecordingCallback() {
        override fun onRecordingConfigChanged(configs: List<AudioRecordingConfiguration>) = onMicUsageChanged()
    }
    private val debuggingWatch = object : ContentObserver(main) {
        override fun onChange(selfChange: Boolean) = AdbBridge.connectSoon(this@ListenerService)
    }
    private val resume = Runnable {
        // Tells why it had to wait this long.
        if (inConversation && ListenerState.status.value == ListenerStatus.PausedMicBusy) EventLog.add("Went on after the longest wait, sounds of kind ${playing()} still open")
        resumeIfPossible()
    }

    /** What kinds of sound the phone plays now, or could go on playing any moment. Also silent ones of other apps. */
    private fun playing() = audio.activePlaybackConfigurations.map { it.audioAttributes.usage }

    /**
     * Claude lets go of the microphone between turns too, but its sound stays open then. When both are closed the
     * conversation is over, and the music needn't wait for [resume]. Other apps only see sounds that are playing.
     */
    private var micFreeSince = 0L
    private var silentSince = 0L
    private val closedWatch = object : Runnable {
        override fun run() {
            if (!inConversation || ListenerState.status.value != ListenerStatus.PausedMicBusy || othersRecording()) return
            val now = SystemClock.elapsedRealtime()
            if (passing || playing().any { it in CLAUDE_USAGES }) silentSince = 0
            else if (silentSince == 0L) silentSince = now
            else if (now - silentSince >= CLOSED_MS) {
                EventLog.add("Claude has closed its sound, ${silentSince - micFreeSince} ms after its microphone")
                main.removeCallbacks(resume)
                return resumeIfPossible()
            }
            main.postDelayed(this, CLOSED_CHECK_MS)
        }
    }

    // Only runs if Claude never took the microphone.
    private val resumeIfNotStarted = Runnable {
        claudeStarting = false
        resumeIfPossible()
    }

    /** The connection can end without a word, for example when the Wi-Fi changes. */
    private val connectionCheck = object : Runnable {
        override fun run() {
            if (isUnlocked()) AdbBridge.connectSoon(this@ListenerService)
            main.postDelayed(this, CONNECTION_CHECK_MS)
        }
    }

    // USER_PRESENT can arrive a moment before the keyguard reports itself unlocked, so a
    // single check right after the broadcast isn't enough. Poll briefly while the screen is on.
    private var unlockChecks = 0
    private val unlockWatch = object : Runnable {
        override fun run() {
            if (isUnlocked()) {
                AdbBridge.connectSoon(this@ListenerService)
                resumeIfPossible()
            } else if (getSystemService(PowerManager::class.java).isInteractive && ++unlockChecks < UNLOCK_CHECK_LIMIT) {
                main.postDelayed(this, UNLOCK_CHECK_INTERVAL_MS)
            }
        }
    }

    private val screenReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            if (intent.action == Intent.ACTION_SCREEN_OFF) {
                main.removeCallbacks(unlockWatch)
                pause(ListenerStatus.PausedLocked)
                if (pausedUntil > SystemClock.elapsedRealtime()) resumeIfPossible() // shows the longer pause
            } else {
                watchForUnlock()
            }
        }
    }

    // region starting and stopping

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        settings = AppSettings(this)
        halo = Halo(this)
        audio = getSystemService(AudioManager::class.java)
        musicPause = MusicPause(this)
        getSystemService(NotificationManager::class.java).createNotificationChannel(
            NotificationChannel(CHANNEL_ID, getString(R.string.notification_channel), NotificationManager.IMPORTANCE_LOW)
                .apply { setShowBadge(false) },
        )
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_PAUSE -> if (engine != null) pauseForUser(PAUSE_MS) else stopSelf()
            ACTION_RESUME -> if (engine != null) pauseForUser(0) else stopSelf()
            // The UI is on screen, so the phone is certainly unlocked.
            ACTION_RECHECK -> if (engine != null) watchForUnlock() else stopSelf()
            else -> if (!begin()) stopSelf()
        }
        return START_NOT_STICKY
    }

    private fun begin(): Boolean {
        if (checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            setStatus(ListenerStatus.Error(ErrorReason.PERMISSION))
            return false
        }
        try {
            ServiceCompat.startForeground(
                this, NOTIFICATION_ID, buildNotification(ListenerState.status.value),
                ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE,
            )
        } catch (e: RuntimeException) {
            // Thrown when the start didn't come from the foreground (e.g. a restart by the system).
            EventLog.add("Could not start listening: $e")
            return false
        }
        if (engine == null) {
            try {
                engine = WakeWordEngine.load(this)
            } catch (e: Exception) {
                EventLog.add("Could not load the models: $e")
                setStatus(ListenerStatus.Error(ErrorReason.MODELS, e.message))
                return false
            }
            music = MusicTap(this, settings, { mic?.cancelEcho(it) == true }) {
                val works = mic?.cancelEcho(true) == true
                EventLog.add(if (works) "Using the phone's own echo canceller" else "This phone has no echo canceller for this")
            }
            mic = MicCapture(this, { chunk -> music?.hear(chunk, ::onChunk) }, ::onMicError, onMuted = { main.post(::cancelSentence) })
            active = this
            watchEverything()
            EventLog.add("Listening is on")
        }
        settings.listening = true
        pausedUntil = 0
        if (isUnlocked()) resumeIfPossible() else pause(ListenerStatus.PausedLocked)
        return true
    }

    private fun watchEverything() {
        applyThresholds()
        settings.onChanged {
            applyThresholds()
            updateLink()
        }
        audio.registerAudioRecordingCallback(recordingWatch, main)
        val filter = IntentFilter(Intent.ACTION_SCREEN_OFF).apply {
            addAction(Intent.ACTION_SCREEN_ON)
            addAction(Intent.ACTION_USER_PRESENT)
        }
        ContextCompat.registerReceiver(this, screenReceiver, filter, ContextCompat.RECEIVER_NOT_EXPORTED)
        contentResolver.registerContentObserver(Settings.Global.getUriFor(AdbBridge.WIRELESS_DEBUGGING), false, debuggingWatch)
        connectionCheck.run()
        scope.launch {
            VoiceStore.books.collect {
                engine?.setVoice(it.templates)
                link?.voiceChanged()
            }
        }
        scope.launch {
            AdbBridge.state.collect { state ->
                if (state == AdbBridge.State.READY) resumeIfPossible()
                // A routine check of a working connection doesn't come through here.
                else if (mic?.isRunning == true) pause(ListenerStatus.NoDebugging)
            }
        }
    }

    override fun onDestroy() {
        if (active != null) {
            active = null
            settings.onChanged(null)
            audio.unregisterAudioRecordingCallback(recordingWatch)
            unregisterReceiver(screenReceiver)
            contentResolver.unregisterContentObserver(debuggingWatch)
            EventLog.add("Listening is off")
        }
        scope.cancel()
        main.removeCallbacksAndMessages(null)
        recorder = null
        musicPause.release()
        halo.hide()
        mic?.shutdown()
        mic = null
        music?.stop()
        music = null
        updateLink()
        background.shutdown()
        engine?.close()
        engine = null
        // Keep a startup error on screen; otherwise show that listening has stopped.
        if (ListenerState.status.value !is ListenerStatus.Error) ListenerState.setStatus(ListenerStatus.Stopped)
        super.onDestroy()
    }

    private fun applyThresholds() {
        engine?.detector?.apply {
            threshold = settings.threshold
            voiceThreshold = settings.voiceThreshold
        }
    }

    // endregion
    // region hearing the phrase, on the capture thread

    private var nextNear = 0L

    private fun onChunk(chunk: ShortArray) {
        val link = link
        val asked = link?.asked() == true
        // In the middle of a sentence for this phone, the other devices stay out of it.
        if (asked && (opening || recorder != null && !undecided)) link?.claim()
        if (opening) return
        if (undecided) when (link?.verdict() ?: Verdict.ME) {
            Verdict.WAIT -> Unit
            Verdict.ME -> answer()
            Verdict.OTHER -> return leaveToOther()
        }
        recorder?.let { return record(it, chunk) }
        if (undecided || opening) return
        val detector = engine?.detector ?: return
        preroll.addLast(chunk.copyOf())
        while (preroll.size > SentenceRecorder.PIECES_BEFORE) preroll.removeFirst()
        levels.addLast(Pcm.rms(chunk))
        while (levels.size > NOISE_CHUNKS) levels.removeFirst()
        // Music hides some of the voice. The rest of it hardly ever sounds like the user.
        detector.voiceThreshold = settings.voiceThreshold - if (music?.playing == true) OVER_MUSIC else 0f
        val hit = detector.process(chunk) != null
        ListenerState.setCloseness(detector.closeness)
        if (!hit && detector.closeness > 0.7f && SystemClock.elapsedRealtime() > nextNear) {
            // If the user says that it missed them, this shows whether it was close.
            nextNear = SystemClock.elapsedRealtime() + 5_000
            EventLog.add("Almost the phrase (%.0f%%)".format(detector.closeness * 100) + music?.state().orEmpty())
        }
        if (!hit && !asked) return
        if (link?.calibrating == true) {
            link.heard(Loudness.level(levels.toList()))
            return
        }
        // Never open Claude over a phone or internet call.
        if (audio.mode != AudioManager.MODE_NORMAL) return

        // Heard here, or by another device while the user may be closer to this phone.
        link?.heard(Loudness.level(levels.toList()))
        EventLog.add((if (hit) "Heard the phrase" else "Another device heard the phrase") + music?.state().orEmpty())
        if (settings.oneBreath) {
            roomLevel = levels.min().toInt()
            recorder = SentenceRecorder(preroll.toList(), roomLevel, musicStops = audio.isMusicActive)
        }
        preroll.clear()
        // The sentence is recorded meanwhile, so waiting for the others costs nothing.
        if (link?.connected == true) undecided = true else answer()
    }

    private fun record(sentence: SentenceRecorder, chunk: ShortArray) {
        halo.hear(chunk, roomLevel)
        // While undecided, a pause isn't the end yet: another device may still answer.
        if (!sentence.add(chunk) || undecided) return
        halo.send()
        opening = true
        recorder = null
        main.post { openClaude(sentence.sentence()) }
    }

    private fun leaveToOther() {
        EventLog.add("Another device answers: ${link?.summary()}")
        undecided = false
        recorder = null
        engine?.detector?.reset()
    }

    private fun answer() {
        undecided = false
        chatButton = FutureTask { AdbBridge.findChatButton(this) }.also { Thread(it, "chat-button").start() }
        musicPause.hold()
        link?.let {
            it.claim()
            if (it.connected) EventLog.add("This phone answers: ${it.summary()}")
        }
        if (recorder != null) {
            halo.show()
            main.post(::showRecording)
        } else {
            opening = true
            main.post { openClaude(null) }
        }
    }

    // endregion
    // region opening Claude

    /** A short buzz says "go on, I'm listening", since Claude itself opens only afterwards. */
    private fun showRecording() {
        if (recorder == null) return
        setStatus(ListenerStatus.Recording)
        getSystemService(Vibrator::class.java).vibrate(VibrationEffect.createPredefined(VibrationEffect.EFFECT_CLICK))
    }

    /** Another app took the microphone in the middle of a sentence. */
    private fun cancelSentence() {
        if (recorder == null) return
        recorder = null
        undecided = false
        musicPause.release()
        halo.hide()
        setStatus(ListenerStatus.Listening)
    }

    /** Opens Claude and passes on [sentence], if something was said after the wake phrase. */
    private fun openClaude(sentence: ShortArray?) {
        // The screen may have been locked in the meantime.
        if (!opening) return
        // Claude needs the microphone, so ours has to be free first.
        pause(ListenerStatus.PausedOpening)
        claudeStarting = true
        passing = true
        main.postDelayed(resumeIfNotStarted, CLAUDE_START_MS)
        background.execute {
            val button = runCatching { chatButton?.get(CHAT_BUTTON_MS, TimeUnit.MILLISECONDS) }.getOrNull().orEmpty()
            val opened = if (sentence == null) AdbBridge.openClaude(this, button) else AdbBridge.openClaude(this, sentence, button)
            passing = false
            if (opened && sentence == null && button.isNotEmpty()) {
                Thread.sleep(CHAT_BUTTON_MS)
                if (claudeStarting) AdbBridge.openClaude(this)
            }
            if (!opened) {
                EventLog.add("Claude could not be opened")
                main.post(resumeIfNotStarted)
            }
        }
    }

    // endregion
    // region pausing and resuming, on the main thread

    private fun setStatus(status: ListenerStatus) {
        val before = ListenerState.status.value
        ListenerState.setStatus(status)
        if (active != null && notificationText(before) != notificationText(status)) {
            getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(status))
        }
    }

    private fun pause(status: ListenerStatus) {
        mic?.stop()
        music?.stop()
        updateLink()
        if (recorder != null) halo.hide()
        recorder = null
        undecided = false
        opening = false
        // Claude's turn is part of the conversation.
        if (status != ListenerStatus.PausedOpening && status != ListenerStatus.PausedMicBusy) musicPause.release()
        if (status == ListenerStatus.PausedLocked) {
            // Locking the screen cancels the wait for Claude; unlocking starts fresh.
            main.removeCallbacks(resumeIfNotStarted)
            claudeStarting = false
        }
        setStatus(status)
    }

    private fun pauseForUser(duration: Long) {
        pausedUntil = SystemClock.elapsedRealtime() + duration
        EventLog.add(if (duration > 0) "Paused for ${duration / 60_000} minutes" else "Resumed")
        resumeIfPossible()
    }

    /** Listens if nothing speaks against it; otherwise shows what does. */
    private fun resumeIfPossible() {
        val capture = mic ?: return
        val left = pausedUntil - SystemClock.elapsedRealtime()
        if (left > 0) {
            // The timer stands still while the phone sleeps, but unlocking comes through here again.
            main.removeCallbacks(resume)
            main.postDelayed(resume, left)
            return pause(ListenerStatus.PausedByUser(System.currentTimeMillis() + left))
        }
        if (claudeStarting || capture.isRunning || !isUnlocked()) return
        if (AdbBridge.state.value != AdbBridge.State.READY) return setStatus(ListenerStatus.NoDebugging)
        if (othersRecording()) return setStatus(ListenerStatus.PausedMicBusy)
        engine?.detector?.reset()
        levels.clear()
        capture.start()
        if (capture.isRunning) {
            inConversation = false
            musicPause.release()
            music?.start()
            setStatus(ListenerStatus.Listening)
        }
        updateLink()
    }

    private fun onMicError(error: Throwable) {
        EventLog.add("Microphone: $error")
        main.post { setStatus(ListenerStatus.Error(ErrorReason.MICROPHONE, error.message)) }
    }

    private fun othersRecording(): Boolean {
        val own = mic?.sessionId ?: -1
        // Capturing what the phone plays shows up here too, but doesn't need the microphone.
        return audio.activeRecordingConfigurations.any {
            it.clientAudioSessionId != own && it.clientAudioSource != MediaRecorder.AudioSource.REMOTE_SUBMIX
        }
    }

    private fun onMicUsageChanged() {
        val capture = mic ?: return
        if (othersRecording()) {
            main.removeCallbacks(resume)
            if (claudeStarting) {
                // Claude has started. From here on, its microphone tells us when it's done.
                main.removeCallbacks(resumeIfNotStarted)
                claudeStarting = false
                inConversation = true
                setStatus(ListenerStatus.PausedMicBusy)
            } else if (capture.isRunning) {
                pause(ListenerStatus.PausedMicBusy)
            }
        } else if (ListenerState.status.value == ListenerStatus.PausedMicBusy) {
            // Wait a little: voice apps often release the mic briefly between turns.
            main.removeCallbacks(resume)
            main.postDelayed(resume, MIC_FREE_DELAY_MS)
            micFreeSince = SystemClock.elapsedRealtime()
            silentSince = 0
            main.removeCallbacks(closedWatch)
            main.post(closedWatch)
        }
    }

    private fun watchForUnlock() {
        unlockChecks = 0
        main.removeCallbacks(unlockWatch)
        main.post(unlockWatch)
    }

    private fun isUnlocked(): Boolean = getSystemService(PowerManager::class.java).isInteractive &&
        !getSystemService(KeyguardManager::class.java).isKeyguardLocked

    /** Opens or closes the connection to the other devices as needed. */
    private fun updateLink() {
        val key = settings.linkKey?.takeIf { settings.linkOn && mic?.isRunning == true }
        if (key.contentEquals(linkKey)) return
        linkKey = key
        link?.close()
        link = null
        linkEvents = null
        wifiLock?.release()
        wifiLock = null
        ListenerState.setPeers(emptyList())
        ListenerState.setCalibration(null)
        if (key == null) return
        // Without this, Android may drop the other devices' search for the phone.
        wifiLock = applicationContext.getSystemService(WifiManager::class.java)
            .createMulticastLock("hey-claude").apply { setReferenceCounted(false); acquire() }
        val events = LinkEvents()
        linkEvents = events
        link = PeerLink(key, settings.device, settings.linkAdjust, VoiceStore, events).also { it.open() }
    }

    private inner class LinkEvents : PeerLink.Events {
        /** Not after this link was closed or replaced. */
        private fun ifCurrent(block: () -> Unit) {
            main.post { if (linkEvents === this) block() }
        }

        override fun onPeers(names: List<String>) = ifCurrent { ListenerState.setPeers(names) }
        override fun onCalibration(state: PeerLink.CalibrationState?) = ifCurrent { ListenerState.setCalibration(state) }
        override fun onAdjust(value: Float) {
            settings.linkAdjust = value
        }
        override fun log(text: String) = EventLog.add(text)
    }

    // endregion
    // region notification

    private fun notificationText(status: ListenerStatus): Pair<Int, String> = when (status) {
        is ListenerStatus.PausedByUser -> R.string.notification_paused to
            getString(R.string.notification_paused_text, DateFormat.getTimeFormat(this).format(Date(status.until)))
        ListenerStatus.NoDebugging -> R.string.notification_no_debugging to getString(R.string.notification_no_debugging_text)
        else -> R.string.notification_title to getString(R.string.notification_text)
    }

    private fun buildNotification(status: ListenerStatus): Notification {
        val (title, text) = notificationText(status)
        val open = PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        val (label, action) = if (status is ListenerStatus.PausedByUser) R.string.action_resume to ACTION_RESUME
        else R.string.action_pause to ACTION_PAUSE
        val button = PendingIntent.getService(
            this, 1, Intent(this, ListenerService::class.java).setAction(action), PendingIntent.FLAG_IMMUTABLE,
        )
        return NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_notification)
            .setContentTitle(getString(title))
            .setContentText(text)
            .setContentIntent(open)
            .addAction(0, getString(label), button)
            .setOngoing(true)
            .setOnlyAlertOnce(true)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .build()
    }

    // endregion

    companion object {
        private const val CHANNEL_ID = "listening"
        private const val NOTIFICATION_ID = 1
        private const val ACTION_PAUSE = "io.github.serifdrms.heyclaude.action.PAUSE"
        private const val ACTION_RESUME = "io.github.serifdrms.heyclaude.action.RESUME"
        private const val ACTION_RECHECK = "io.github.serifdrms.heyclaude.action.RECHECK"
        private const val PAUSE_MS = 30 * 60_000L
        private const val CONNECTION_CHECK_MS = 60_000L
        private const val UNLOCK_CHECK_INTERVAL_MS = 500L
        private const val UNLOCK_CHECK_LIMIT = 120 // one minute of polling at most
        private const val CLAUDE_START_MS = 10_000L // normally it takes under two seconds
        private const val CHAT_BUTTON_MS = 3_000L
        private const val MIC_FREE_DELAY_MS = 4_000L

        /** Claude's voice mode uses the first. The others are in case that changes. */
        private val CLAUDE_USAGES = setOf(
            AudioAttributes.USAGE_MEDIA, AudioAttributes.USAGE_ASSISTANT, AudioAttributes.USAGE_VOICE_COMMUNICATION,
        )
        private const val CLOSED_CHECK_MS = 100L
        private const val CLOSED_MS = 500L
        private const val OVER_MUSIC = 0.04f // as in the laptop app
        private const val NOISE_CHUNKS = 50 // the quietest moment of the last four seconds

        @Volatile private var active: ListenerService? = null

        fun calibrate() {
            active?.link?.calibrate()
        }

        fun stopCalibration() {
            active?.link?.stopCalibration()
            ListenerState.setCalibration(null)
        }

        /** Must be called while the app is on screen. */
        fun start(context: Context) {
            ContextCompat.startForegroundService(context, Intent(context, ListenerService::class.java))
        }

        fun resume(context: Context) = send(context, ACTION_RESUME)

        /** Asks a running service to look at the lock state again. Call while the UI is visible. */
        fun recheck(context: Context) = send(context, ACTION_RECHECK)

        private fun send(context: Context, action: String) {
            context.startService(Intent(context, ListenerService::class.java).setAction(action))
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, ListenerService::class.java))
        }
    }
}
