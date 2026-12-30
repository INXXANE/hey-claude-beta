// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import org.junit.Assert.assertEquals
import org.junit.Test

/** Replays the sessions that were recorded on the phone. */
class ReadySignalTest {

    private class Session(val from: Long, val to: Long, val id: Int, val source: Int)

    private fun readyAt(vararg sessions: Session): Long? {
        val signal = ReadySignal()
        for (now in 0L..20_000L step 20) {
            val s = sessions.firstOrNull { now >= it.from && now < it.to }
            if (signal.update(s?.id, s?.source ?: 0, now)) return now
        }
        return null
    }

    @Test
    fun callModeIsReadyWhenItConnects() {
        val at = readyAt(Session(631, 714, 32593, 6), Session(9720, 99_999, 32665, 7))
        assertEquals(9_800.0, at!!.toDouble(), 40.0)
    }

    @Test
    fun otherModeIgnoresTheFirstShortSession() {
        val at = readyAt(Session(791, 887, 32473, 6), Session(933, 99_999, 32481, 6))
        assertEquals(1_640.0, at!!.toDouble(), 40.0)
    }

    /** As on the phone while a voice chat was open on the laptop. */
    @Test
    fun givesUpAfterClaudeDid() {
        val signal = ReadySignal()
        val at = (0L..30_000L step 20).first { now ->
            signal.update(if (now in 1332..1950) 50737 else null, 6, now)
            signal.gaveUp(now)
        }
        assertEquals(14_960.0, at.toDouble(), 40.0)
    }

    /** As on the phone when Claude ended the call by itself, and closed its sound a second later. */
    @Test
    fun noticesSoonThatClaudeEndedTheCall() {
        val signal = ReadySignal()
        val at = (0L..30_000L step 20).first { now ->
            signal.update(if (now in 1705..2193) 51913 else null, 6, now)
            signal.gaveUp(now, playing = now in 1129..3310)
        }
        assertEquals(3_320.0, at.toDouble(), 40.0)
    }

    @Test
    fun neverReadyWithoutAConnection() {
        assertEquals(null, readyAt(Session(1128, 1170, 32329, 6)))
    }
}
