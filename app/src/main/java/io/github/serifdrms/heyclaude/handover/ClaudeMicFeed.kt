// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioPlaybackConfiguration
import android.media.AudioRecordingConfiguration
import android.media.AudioTrack
import android.media.PlaybackParams
import android.media.audiofx.AcousticEchoCanceler
import android.os.Build
import android.os.SystemClock
import android.util.Log
import java.io.IOException
import java.lang.reflect.InvocationTargetException

/**
 * Runs in the helper process that [io.github.serifdrms.heyclaude.adb.AdbHelper] starts as the shell user. Opens the way for one recorded sentence to be played to Claude's
 * microphone. Afterwards the audio route is removed and Claude gets the real microphone back,
 * with its own echo cancellation.
 *
 * Android's audio policy API for this is not public, hence the reflection.
 */
@SuppressLint("PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi", "MissingPermission", "NewApi")
class ClaudeMicFeed(base: Context) {

    private val context = ShellContext(base)
    private val claudeUid: Int = base.packageManager.getApplicationInfo(CLAUDE, 0).uid
    private val audio: AudioManager = runCatching {
        AudioManager::class.java.getConstructor(Context::class.java).newInstance(context)
    }.getOrElse { context.getSystemService(AudioManager::class.java) }

    private var policy: Any? = null
    private var track: AudioTrack? = null
    @Volatile private var active = false

    /** Whether Claude has opened its microphone. */
    @Volatile var claudeCame = false
        private set
    private var gaveUp = false

    /** Whether Claude closed its microphone for good before it got anything of the sentence. */
    @Volatile var claudeEnded = false
        private set
    private var startedAt = 0L
    private val notes = StringBuilder()

    @Volatile private var report: String = ""
    private val timeline = StringBuilder()
    @Volatile private var listening = false
    @Volatile private var stopWatching = false
    private var watcher: Thread? = null

    val fullReport: String get() = report + synchronized(timeline) { timeline.toString() }

    /** True while a sentence is still being passed to Claude. */
    fun isFeeding(): Boolean = active

    private val identity = context.actAsShell()

    /** Sets up the route. Returns null when ready, or the reason it can't be done. */
    @Synchronized
    fun start(sentence: ShortArray): String? {
        if (active) return "busy"
        startedAt = SystemClock.elapsedRealtime()
        notes.setLength(0)
        gaveUp = false
        claudeEnded = false
        claudeCame = false
        report = ""
        stopWatching = true
        watcher?.join(500)
        stopWatching = false
        listening = false
        synchronized(timeline) { timeline.setLength(0) }
        try {
            createRoute()
        } catch (t: Throwable) {
            val cause = (t as? InvocationTargetException)?.targetException ?: t
            Log.w(TAG, "Route refused", cause)
            removeRoute()
            report = "Not allowed by this phone: ${cause.javaClass.simpleName}: ${cause.message}"
            return report
        }
        note("route ready")
        active = true
        watcher = Thread(::watchLoop, "claude-watch").apply { start() }
        Thread({ feed(sentence) }, "speech-feed").apply { priority = Thread.MAX_PRIORITY }.start()
        return null
    }

    private fun note(text: String) {
        synchronized(notes) {
            if (notes.isNotEmpty()) notes.append("; ")
            notes.append(text).append(" ").append(SystemClock.elapsedRealtime() - startedAt).append(" ms")
        }
    }

    // region sound out

    private fun feed(sentence: ShortArray) {
        try {
            // Whatever Claude hears before it has connected is lost.
            if (!waitUntilReady()) {
                claudeEnded = gaveUp
                report = (if (gaveUp) "Claude closed its microphone again before it connected" else "Claude didn't connect in time") + " ($notes)"
                return
            }
            note("Claude connected")
            val out = track ?: return
            // A long sentence is played a little faster at the same pitch, to save waiting.
            if (sentence.size > LONG_SENTENCE) runCatching {
                out.playbackParams = PlaybackParams().setSpeed(LONG_SENTENCE_SPEED).setPitch(1f)
            }.onFailure { note("normal speed") }
            if (!switchToFeed(out)) {
                claudeEnded = claudeRecording() == null
                report = "Claude's microphone didn't switch over ($notes)"
                return
            }
            note("switched over")
            earlyUntil = SystemClock.elapsedRealtime() + EARLY_MS
            var last: Short = 0
            for (at in sentence.indices step CHUNK) {
                val piece = sentence.copyOfRange(at, minOf(at + CHUNK, sentence.size))
                write(out, Pcm.upsample(piece, last))
                last = piece.last()
            }
            // Let everything still in the buffer reach Claude before the route goes away.
            repeat(5) { write(out, QUIET) }
            note("sentence passed on")
            holdSilence(out)
            note("microphone given back")
            report = "Passed %.1f s of speech to Claude (%s)".format(sentence.size / RATE_IN.toFloat(), notes)
        } catch (t: Throwable) {
            Log.w(TAG, "Feeding failed", t)
            claudeEnded = t is Ended
            report = "Stopped: ${t.message} ($notes)"
        } finally {
            val before = claudeRecording() != null
            active = false
            removeRoute()
            report += afterwards(before)
        }
    }

    /**
     * When the route goes away, Claude restarts its sound system and for a moment doesn't
     * recognise its own voice coming from the speaker. A second of silence usually moves that
     * moment to before its answer, so it doesn't take itself for the user.
     */
    private fun holdSilence(out: AudioTrack) {
        val until = SystemClock.elapsedRealtime() + HOLD_MS
        while (listening && SystemClock.elapsedRealtime() < until) {
            // Keeps the route in use. A full buffer is fine, so the result doesn't matter.
            out.write(QUIET, 0, QUIET_STEP * 2, AudioTrack.WRITE_NON_BLOCKING)
            Thread.sleep(50)
        }
    }

    /** Whether Claude kept its microphone when the route was taken away. */
    private fun afterwards(before: Boolean): String {
        if (!before) return ". Claude had already stopped listening"
        val from = SystemClock.elapsedRealtime()
        var last = "gone"
        while (SystemClock.elapsedRealtime() - from < 2_500) {
            val mic = claudeRecording()
            last = when {
                mic == null -> "gone"
                isRouted(mic) -> "on the old route"
                mic.isClientSilenced -> "muted"
                else -> return ". Claude has the real mic after ${SystemClock.elapsedRealtime() - from} ms"
            }
            Thread.sleep(50)
        }
        return ". Claude's mic afterwards: $last"
    }

    /** Claude ended the call by itself right after it began, so nobody heard the sentence. */
    private class Ended : IOException("Claude ended the call before it had heard the sentence")

    /** Until when a call that ends was hardly ended by the user. */
    private var earlyUntil = 0L

    /** Sound only counts while Claude is recording, so it waits whenever Claude isn't. */
    private fun write(out: AudioTrack, pcm: ShortArray) {
        var at = 0
        val giveUp = SystemClock.elapsedRealtime() + GAP_TIMEOUT_MS
        var seen = SystemClock.elapsedRealtime()
        while (at < pcm.size) {
            val now = SystemClock.elapsedRealtime()
            if (listening) seen = now
            else if (seen < earlyUntil && now - seen >= ReadySignal.ENDED_MS) throw Ended()
            if (SystemClock.elapsedRealtime() > giveUp) throw IOException("Claude stopped taking sound")
            if (!listening) {
                Thread.sleep(20)
                continue
            }
            val n = out.write(pcm, at, pcm.size - at, AudioTrack.WRITE_NON_BLOCKING)
            if (n < 0) throw IOException("audio write returned $n")
            at += n
            if (n == 0) Thread.sleep(10)
        }
    }

    /**
     * Notes every change in what Claude does with sound, with times but never any sound. This is
     * how the moment it connects can be found out.
     */
    private fun watchLoop() {
        var last = ""
        while (SystemClock.elapsedRealtime() - startedAt < WATCH_MS && !stopWatching) {
            val mic = claudeRecording()
            listening = mic != null
            if (mic != null) claudeCame = true
            if (mic != null && !isRouted(mic)) cancelEcho(mic)
            val now = buildString {
                append(if (mic == null) "mic off" else "mic ${mic.clientAudioSessionId} src ${mic.clientAudioSource}")
                if (mic != null) append(if (isRouted(mic)) " fed" else " real").append(if (mic.isClientSilenced) " muted" else "")
                    .append(" fx ").append(effects(mic))
                append(", playing ").append(claudePlayers())
                append(", mode ").append(audio.mode)
            }
            if (now != last) {
                synchronized(timeline) {
                    timeline.append("\n").append(SystemClock.elapsedRealtime() - startedAt).append(": ").append(now)
                }
                last = now
            }
            Thread.sleep(40)
        }
        releaseEchoCanceller()
    }

    private var canceller: AcousticEchoCanceler? = null
    private var cancelledSession = 0

    /**
     * Each time its microphone changes hands, Claude restarts its sound and at first hears its own
     * voice from the speaker. The phone's own echo canceller helps from the first word.
     */
    private fun cancelEcho(mic: AudioRecordingConfiguration) {
        val session = mic.clientAudioSessionId
        if (session == cancelledSession) return
        cancelledSession = session
        runCatching { canceller?.release() }
        canceller = null
        val result = runCatching {
            val made = AcousticEchoCanceler.create(session) ?: return@runCatching "none (available ${AcousticEchoCanceler.isAvailable()}, as $identity)"
            canceller = made
            val was = made.enabled
            "was $was, control ${made.hasControl()}, set ${made.setEnabled(true)}, now ${made.enabled}"
        }.getOrElse { "${it.javaClass.simpleName}: ${it.message}" }
        synchronized(timeline) {
            timeline.append("\n").append(SystemClock.elapsedRealtime() - startedAt)
                .append(": echo canceller for ").append(session).append(": ").append(result)
        }
    }

    private fun releaseEchoCanceller() {
        runCatching { canceller?.release() }
        canceller = null
        cancelledSession = 0
    }

    private fun effects(mic: AudioRecordingConfiguration): String = runCatching {
        "app[" + mic.clientEffects.joinToString { it.name } + "] phone[" + mic.effects.joinToString { it.name } + "]"
    }.getOrElse { it.javaClass.simpleName }

    private fun claudePlayers(): String = runCatching {
        val config = AudioPlaybackConfiguration::class.java
        val uidOf = config.getMethod("getClientUid")
        val stateOf = config.getMethod("getPlayerState")
        audio.activePlaybackConfigurations.filter { uidOf.invoke(it) == claudeUid }
            .joinToString("+") { "${it.audioAttributes.usage}/${stateOf.invoke(it)}" }.ifEmpty { NOTHING }
    }.getOrElse { "?" }

    /**
     * Android sends Claude's recording to the feed only while the feed is playing. Measured on the
     * phone: with the feed already playing while Claude connects, connecting takes nine seconds
     * instead of under two. So it starts only now, and the words wait until the switch is done,
     * because anything played before that is lost.
     */
    private fun switchToFeed(out: AudioTrack): Boolean {
        out.play()
        val deadline = SystemClock.elapsedRealtime() + SWITCH_TIMEOUT_MS
        var since = 0L
        var seen = SystemClock.elapsedRealtime()
        while (SystemClock.elapsedRealtime() < deadline) {
            out.write(QUIET, 0, QUIET_STEP, AudioTrack.WRITE_NON_BLOCKING)
            val now = SystemClock.elapsedRealtime()
            val mic = claudeRecording()
            if (mic != null) seen = now
            // While it changes over, the microphone is gone for a tenth of a second.
            else if (now - seen >= ReadySignal.ENDED_MS) return false
            if (mic?.let(::isRouted) != true) since = 0
            else if (since == 0L) since = now
            else if (now - since >= SWITCH_STEADY_MS) return true
            Thread.sleep(20)
        }
        return false
    }

    private fun waitUntilReady(): Boolean {
        val deadline = SystemClock.elapsedRealtime() + CONNECT_TIMEOUT_MS
        val signal = ReadySignal()
        while (SystemClock.elapsedRealtime() < deadline) {
            val mic = claudeRecording()
            if (signal.update(mic?.clientAudioSessionId, mic?.clientAudioSource ?: 0, SystemClock.elapsedRealtime())) return true
            if (signal.gaveUp(SystemClock.elapsedRealtime(), claudePlayers() != NOTHING)) {
                gaveUp = true
                return false
            }
            Thread.sleep(20)
        }
        return false
    }

    /** After [claudeEnded]: waits until Claude has also closed its sound. False if it goes on after all. */
    fun waitUntilClosed(): Boolean {
        val deadline = SystemClock.elapsedRealtime() + CLOSING_MS
        while (SystemClock.elapsedRealtime() < deadline) {
            if (claudeRecording() != null) return false
            if (claudePlayers() == NOTHING) break
            Thread.sleep(50)
        }
        return true
    }

    private fun claudeRecording(): AudioRecordingConfiguration? = runCatching {
        val uidOf = AudioRecordingConfiguration::class.java.getMethod("getClientUid")
        audio.activeRecordingConfigurations.firstOrNull { uidOf.invoke(it) == claudeUid }
    }.getOrNull()

    private fun isRouted(c: AudioRecordingConfiguration) =
        c.audioDevice?.type == AudioDeviceInfo.TYPE_REMOTE_SUBMIX

    // endregion
    // region audio route

    private fun createRoute() {
        check(Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) { "needs Android 14" }
        val int = Integer.TYPE
        val pkg = "android.media.audiopolicy"
        val ruleClass = Class.forName("$pkg.AudioMixingRule")
        val ruleBuilder = Class.forName("$pkg.AudioMixingRule\$Builder")
        val mixClass = Class.forName("$pkg.AudioMix")
        val mixBuilder = Class.forName("$pkg.AudioMix\$Builder")
        val policyClass = Class.forName("$pkg.AudioPolicy")
        val policyBuilder = Class.forName("$pkg.AudioPolicy\$Builder")
        val format = AudioFormat.Builder().setSampleRate(RATE_OUT)
            .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build()

        // Only recordings made by Claude are affected.
        val rules = ruleBuilder.getConstructor().newInstance()
        ruleBuilder.getMethod("setTargetMixRole", int)
            .invoke(rules, ruleClass.getField("MIX_ROLE_INJECTOR").getInt(null))
        ruleBuilder.getMethod("addMixRule", int, Any::class.java)
            .invoke(rules, ruleClass.getField("RULE_MATCH_UID").getInt(null), claudeUid)
        val mixes = mixBuilder.getConstructor(ruleClass)
            .newInstance(ruleBuilder.getMethod("build").invoke(rules))
        mixBuilder.getMethod("setFormat", AudioFormat::class.java).invoke(mixes, format)
        mixBuilder.getMethod("setRouteFlags", int)
            .invoke(mixes, mixClass.getField("ROUTE_FLAG_LOOP_BACK").getInt(null))
        val mix = mixBuilder.getMethod("build").invoke(mixes)

        val policies = policyBuilder.getConstructor(Context::class.java).newInstance(context)
        policyBuilder.getMethod("addMix", mixClass).invoke(policies, mix)
        val created = policyBuilder.getMethod("build").invoke(policies)
        val code = AudioManager::class.java.getMethod("registerAudioPolicy", policyClass)
            .invoke(audio, created) as Int
        check(code == 0) { "audio route refused ($code)" }
        policy = created

        // The policy's own createAudioTrackSource() names the wrong package when run as the
        // shell user, which recent Android versions reject, so the track is built here.
        val address = mixClass.getMethod("getRegistration").invoke(mix) as String
        val attributes = AudioAttributes.Builder()
        attributes.setUsage(AudioAttributes::class.java.getField("USAGE_VIRTUAL_SOURCE").getInt(null))
        AudioAttributes.Builder::class.java.getMethod("addTag", String::class.java)
            .invoke(attributes, if (address.startsWith("addr=")) address else "addr=$address")
        val built = AudioTrack.Builder().setAudioAttributes(attributes.build()).setAudioFormat(format)
            .setBufferSizeInBytes(CHUNK * 3 * 4 * 4)
            .setTransferMode(AudioTrack.MODE_STREAM).setContext(context).build()
        check(built.state == AudioTrack.STATE_INITIALIZED) { "audio track not ready" }
        track = built
    }

    private fun removeRoute() {
        runCatching { track?.stop() }
        runCatching { track?.release() }
        track = null
        policy?.let { p ->
            runCatching {
                AudioManager::class.java.getMethod("unregisterAudioPolicy", p.javaClass).invoke(audio, p)
            }.onFailure { Log.w(TAG, "Could not remove the route", it) }
        }
        policy = null
    }

    // endregion

    private companion object {
        const val TAG = "ClaudeMicFeed"
        const val CLAUDE = "com.anthropic.claude"
        const val NOTHING = "no"
        const val CLOSING_MS = 4_000L
        const val CHUNK = 1280 // 80 ms at 16 kHz
        val QUIET = ShortArray(CHUNK * 6)
        const val QUIET_STEP = 960 * 2 * 2 // 40 ms, for a loop that runs every 20 ms
        const val RATE_IN = 16_000
        const val RATE_OUT = 48_000
        const val CONNECT_TIMEOUT_MS = 30_000L
        const val EARLY_MS = 3_000L
        const val GAP_TIMEOUT_MS = 12_000L
        const val SWITCH_TIMEOUT_MS = 4_000L
        const val SWITCH_STEADY_MS = 150L
        const val HOLD_MS = 1_050
        const val WATCH_MS = 45_000L
        const val LONG_SENTENCE = RATE_IN * 2 // samples
        const val LONG_SENTENCE_SPEED = 1.25f
    }
}
