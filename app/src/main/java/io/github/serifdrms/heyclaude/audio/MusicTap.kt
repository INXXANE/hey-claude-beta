// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioDeviceInfo
import android.media.AudioManager
import android.media.AudioPlaybackConfiguration
import android.media.audiofx.AcousticEchoCanceler
import android.os.Build
import android.os.Handler
import android.os.Looper
import io.github.serifdrms.heyclaude.adb.AdbBridge
import io.github.serifdrms.heyclaude.handover.Pcm
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.settings.AppSettings
import java.io.Closeable
import kotlin.concurrent.thread

/**
 * While this phone listens and plays something over its speaker, takes that out of what the microphone
 * hears. Used from the main thread, apart from [hear]. Calls [onRefused] if that sound can't be had.
 */
class MusicTap(
    private val context: Context,
    private val settings: AppSettings,
    /** Turns the phone's own echo canceller on or off. False if there is none. */
    private val phoneCanceller: (Boolean) -> Boolean,
    private val onRefused: () -> Unit,
) {
    private val audio = context.getSystemService(AudioManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private var listening = false
    private var failures = 0

    private class Session(val remover: MusicRemover) {
        @Volatile var stream: Closeable? = null
        @Volatile var over = false
    }

    @Volatile private var session: Session? = null

    /** The phone plays something over its speaker right now, which is being taken out. */
    val playing get() = session != null

    /** For the log: how much of the phone's own sound is being taken out right now. Empty if it plays nothing. */
    fun state() = session?.remover?.less?.let { ", with the phone's own sound $it dB less" }.orEmpty()

    /** How the sound gets from the speaker to the microphone, learned from the last music. */
    private var room: EchoCanceller? = null

    private val playback = object : AudioManager.AudioPlaybackCallback() {
        override fun onPlaybackConfigChanged(configs: List<AudioPlaybackConfiguration>) = check()
    }
    private val end = Runnable { if (!wanted()) close() }

    fun start() {
        if (listening) return
        listening = true
        audio.registerAudioPlaybackCallback(playback, main)
        check()
    }

    fun stop() {
        if (!listening) return
        listening = false
        audio.unregisterAudioPlaybackCallback(playback)
        main.removeCallbacks(end)
        close()
    }

    /** On the microphone's thread. */
    fun hear(chunk: ShortArray, pass: (ShortArray) -> Unit) {
        val remover = session?.remover ?: return pass(chunk)
        remover.heard(chunk, pass)
    }

    private fun wanted() = listening && audio.isMusicActive && onSpeaker()

    private fun check() {
        main.removeCallbacks(end)
        // Between two songs it goes on.
        if (!wanted()) main.postDelayed(end, PAUSE_MS) else if (session == null && failures < TRIES) open()
    }

    private fun onSpeaker(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE) return false // the helper needs Android 14
        val media = AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_MEDIA).build()
        return audio.getAudioDevicesForAttributes(media).any {
            it.type == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER || it.type == AudioDeviceInfo.TYPE_BUILTIN_SPEAKER_SAFE
        }
    }

    /** Null once it is known whether the phone's own canceller helps. Its answers come on the microphone's thread. */
    private fun trial(): CancellerTrial? {
        when (settings.phoneCancellerHelps) {
            true -> phoneCanceller(true)
            false -> Unit
            null -> return CancellerTrial(
                { on ->
                    // Not on the microphone's thread, which may be stopping right now.
                    val possible = !on || AcousticEchoCanceler.isAvailable()
                    if (possible) main.post { if (listening) phoneCanceller(on) }
                    possible
                },
            ) { helps, without, with ->
                settings.phoneCancellerHelps = helps
                EventLog.add("The phone's own echo canceller %s: %.0f dB left with it, %.0f dB without".format(if (helps) "helps" else "doesn't help", with, without))
            }
        }
        return null
    }

    private fun open() {
        val trial = trial()
        lateinit var mine: Session
        mine = Session(
            MusicRemover(
                room,
                { less, clocks, moves -> EventLog.add("The phone's own sound is $less dB less, its clock $clocks millionths off, moved $moves times") },
                { played, left -> trial?.hear(played, left, audio.getStreamVolume(AudioManager.STREAM_MUSIC)) },
            ) { EventLog.add("Taking the phone's own sound out of the microphone's, $it ms apart, found after %.1f s".format(mine.remover.searchedMs / 1000f)) },
        )
        room = null
        session = mine
        thread(name = "music-tap") {
            try {
                AdbBridge.listenToPlayback(context) { stream, input ->
                    mine.stream = stream
                    val bytes = ByteArray(PIECE * 2)
                    val sound = ShortArray(PIECE)
                    var pieces = 0
                    var loudest = 0f
                    while (!mine.over) {
                        input.readFully(bytes)
                        for (i in sound.indices) sound[i] = ((bytes[2 * i].toInt() and 0xff) or (bytes[2 * i + 1].toInt() shl 8)).toShort()
                        mine.remover.played(sound, PIECE)
                        if (loudest >= 1f && pieces > CHECKED) continue
                        val before = loudest
                        loudest = maxOf(loudest, Pcm.rms(sound))
                        // Some songs begin with silence, so a late sound counts too.
                        if (++pieces == CHECKED || pieces > CHECKED && before < 1f && loudest >= 1f) {
                            val level = loudest
                            main.post { judge(mine, level) }
                        }
                    }
                }
            } catch (e: Exception) {
                if (!mine.over) {
                    EventLog.add("The phone's own sound can't be captured: ${e.message ?: e}")
                    main.post {
                        failures++
                        if (listening) onRefused()
                        if (session === mine) {
                            session = null
                            room = mine.remover.learned
                        }
                        main.postDelayed({ check() }, PAUSE_MS)
                    }
                }
            }
        }
    }

    /** An app can also refuse by giving silence. */
    private fun judge(session: Session, loudest: Float) {
        if (session !== this.session) return
        val silent = loudest < 1f
        EventLog.add(if (silent) "The phone's own sound is captured as silence" else "Capturing the phone's own sound (${loudest.toInt()})")
        if (silent && wanted()) onRefused()
    }

    private fun close() {
        val old = session ?: return
        session = null
        old.over = true
        room = old.remover.learned
        phoneCanceller(false)
        thread { runCatching { old.stream?.close() } }
    }

    private companion object {
        const val PIECE = 320 // 20 ms
        const val CHECKED = 250 // 5 s
        const val PAUSE_MS = 5_000L
        const val TRIES = 3
    }
}
