// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class SentenceRecorderTest {

    private fun chunk(level: Int) = ShortArray(1280) { (if (it % 2 == 0) level else -level).toShort() }

    /** Feeds loudness levels until the recorder stops; returns how many were used. */
    private fun SentenceRecorder.hear(vararg parts: Pair<Int, Int>): Int {
        var used = 0
        for ((count, level) in parts) repeat(count) {
            used++
            if (add(chunk(level))) return used
        }
        return used
    }

    private fun recorder(noise: Int = 20) = SentenceRecorder(List(3) { chunk(1999) }, noise)

    private fun countOf(pcm: ShortArray, level: Int) = pcm.toList().chunked(1280).count { it[0].toInt() == level }

    @Test
    fun wakePhraseAloneGivesNothing() {
        val r = recorder()
        assertEquals(12, r.hear(2 to 2000, 50 to 20))
        assertNull(r.sentence())
    }

    @Test
    fun longSentenceStaysComplete() {
        val r = recorder()
        // Four seconds, half a second to think, five more seconds.
        assertEquals(50 + 6 + 62 + 10, r.hear(50 to 2000, 6 to 20, 62 to 1500, 50 to 20))
        val said = r.sentence()!!
        assertEquals(3, countOf(said, 1999))
        assertEquals(50, countOf(said, 2000))
        assertEquals(62, countOf(said, 1500))
    }

    @Test
    fun shortCommandAfterAPauseCounts() {
        val r = recorder()
        r.hear(2 to 2000, 5 to 20, 3 to 1500, 50 to 20)
        assertEquals(3, countOf(r.sentence()!!, 1500))
    }

    @Test
    fun softSoundsNextToSpeechAreKept() {
        val r = recorder()
        r.hear(10 to 2000, 2 to 60, 50 to 20)
        assertEquals(2, countOf(r.sentence()!!, 60))
    }

    @Test
    fun softSentenceAfterMusicThatPauses() {
        val r = SentenceRecorder(List(3) { chunk(1999) }, 400, musicStops = true)
        // The music fades, then someone speaks more softly than it was.
        assertEquals(10 + 40 + 10, r.hear(5 to 700, 5 to 60, 40 to 500, 50 to 20))
        assertEquals(40, countOf(r.sentence()!!, 500))
    }

    @Test
    fun noisyRoomStillEnds() {
        val r = recorder(noise = 250)
        assertEquals(30, r.hear(20 to 3000, 100 to 400))
    }

    @Test
    fun neverRecordsForever() {
        val r = recorder()
        assertTrue(r.hear(1000 to 2000) <= 375)
    }

    @Test
    fun upsamplingTriplesTheRateInStereo() {
        assertArrayEquals(shortArrayOf(1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6), Pcm.upsample(shortArrayOf(3, 6), 0))
    }

    @Test
    fun bytesAndBack() {
        val pcm = shortArrayOf(0, 1, -1, 32767, -32768)
        assertArrayEquals(pcm, Pcm.fromBytes(Pcm.toBytes(pcm)))
    }
}
