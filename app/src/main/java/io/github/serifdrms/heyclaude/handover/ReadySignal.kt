// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

/**
 * Tells when Claude is really listening, from its recording sessions as Android reports them.
 *
 * Measured on the phone: Claude first opens its microphone for about 0.1 s and closes it again.
 * Then one of two things happens. In call mode (source VOICE_COMMUNICATION) the microphone comes
 * back only once Claude has connected, which can take ten seconds. Otherwise (source
 * VOICE_RECOGNITION) it comes back at once and stays. So a call session counts right away, and
 * any other has to last a little while first.
 */
class ReadySignal {

    private var session: Int? = null
    private var since = 0L
    private var opened = false

    /** Call regularly with Claude's current recording session, or null while it isn't recording. */
    fun update(session: Int?, source: Int, now: Long): Boolean {
        if (session != this.session) {
            this.session = session
            since = now
        }
        if (session == null) return false
        opened = true
        return now - since >= if (source == CALL_SOURCE) CALL_STEADY_MS else OTHER_STEADY_MS
    }

    /**
     * Claude opened its microphone and has left it alone for so long that it won't connect any more. That is
     * clear at once when it isn't [playing] anything either: while it connects, it always keeps its sound open.
     */
    fun gaveUp(now: Long, playing: Boolean = true) =
        opened && session == null && now - since >= if (playing) GIVEN_UP_MS else ENDED_MS

    companion object {
        /** Longer than the ten seconds that connecting was seen to take. */
        const val GIVEN_UP_MS = 13_000L

        /** Much longer than the microphone is gone when it only changes hands. */
        const val ENDED_MS = 700L

        /** MediaRecorder.AudioSource.VOICE_COMMUNICATION */
        const val CALL_SOURCE = 7
        const val CALL_STEADY_MS = 80L
        const val OTHER_STEADY_MS = 700L
    }
}
