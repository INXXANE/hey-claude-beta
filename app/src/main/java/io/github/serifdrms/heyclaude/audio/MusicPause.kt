// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFocusRequest
import android.media.AudioManager
import io.github.serifdrms.heyclaude.log.EventLog

/** Asks the app that plays music or a video to pause, from the wake phrase until Claude is done. */
class MusicPause(context: Context) {
    private val audio = context.getSystemService(AudioManager::class.java)
    private val request = AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN_TRANSIENT)
        .setAudioAttributes(
            AudioAttributes.Builder().setUsage(AudioAttributes.USAGE_ASSISTANT)
                .setContentType(AudioAttributes.CONTENT_TYPE_SPEECH).build(),
        )
        .setOnAudioFocusChangeListener {}
        .build()
    private var held = false

    @Synchronized
    fun hold() {
        if (held || !audio.isMusicActive) return
        held = audio.requestAudioFocus(request) == AudioManager.AUDIOFOCUS_REQUEST_GRANTED
        EventLog.add(if (held) "The music pauses" else "The music can't be paused")
    }

    /** Lets it go on. */
    @Synchronized
    fun release() {
        if (!held) return
        held = false
        audio.abandonAudioFocusRequest(request)
        EventLog.add("The music can go on")
    }
}
