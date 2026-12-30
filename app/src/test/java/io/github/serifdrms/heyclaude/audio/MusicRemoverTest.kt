// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import java.util.Random
import kotlin.math.PI
import kotlin.math.exp
import kotlin.math.log10
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class MusicRemoverTest {
    private val random = Random(7)
    private val music = ShortArray(20 * RATE) { (random.nextGaussian() * 2500 * (1 + sin(it / 9000.0)) / 2).toInt().toShort() }

    /** How the microphone hears [music]: later by [delay] samples and with an echo in the room. */
    private fun room(delay: Int): FloatArray {
        val path = FloatArray(1200) { (random.nextGaussian() * 0.25 * exp(-it / 250.0)).toFloat() }
        val out = FloatArray(music.size)
        for (i in out.indices) {
            var sum = 0f
            for (k in path.indices) {
                val at = i - delay - k
                if (at in music.indices) sum += path[k] * music[at]
            }
            out[i] = sum
        }
        return out
    }

    private var learned: EchoCanceller? = null

    private fun run(mic: ShortArray, playing: Boolean = true, known: EchoCanceller? = null, found: (Int) -> Unit = {}): ShortArray {
        val remover = MusicRemover(known, onFound = found)
        val out = ArrayList<Short>()
        var played = 0
        for (at in 0..mic.size - CHUNK step CHUNK) {
            // Arrives in small pieces, up to 100 ms late.
            while (playing && played + 320 <= at + CHUNK - random.nextInt(1600)) {
                remover.played(music.copyOfRange(played, played + 320), 320)
                played += 320
            }
            remover.heard(mic.copyOfRange(at, at + CHUNK)) { piece ->
                assertEquals(CHUNK, piece.size)
                piece.forEach(out::add)
            }
        }
        learned = remover.learned
        return out.toShortArray()
    }

    private fun power(sound: (Int) -> Double) = (12 * RATE until 18 * RATE).sumOf { sound(it) * sound(it) }

    @Test
    fun `music goes and speech stays`() = listOf(1900, -1300).forEach { delay ->
        val echo = room(delay)
        // Something else than the music in the middle of it.
        val speech = { i: Int -> if (i in 14 * RATE until 16 * RATE) 600 * sin(2 * PI * 440 * i / RATE) else 0.0 }
        val shifts = ArrayList<Int>()
        val out = run(ShortArray(echo.size) { (echo[it] + speech(it)).toInt().toShort() }) { shifts += it }
        assertEquals(1, shifts.size)
        // Counted from how the two sounds arrived, so the lateness is in it.
        assertTrue("shift $shifts", shifts[0] in delay / 16 - 110..delay / 16 + 8)
        // Cleaning takes one block of time.
        val left = power { out[it] - speech(it - EchoCanceller.BLOCK) }
        val gone = 10 * log10(power { echo[it].toDouble() } / left)
        assertTrue("only $gone dB less", gone > 12)
        val kept = (14 * RATE + 4000 until 16 * RATE - 4000).sumOf { out[it] * speech(it - EchoCanceller.BLOCK) } /
            (14 * RATE + 4000 until 16 * RATE - 4000).sumOf { speech(it) * speech(it) }
        assertTrue("$kept of the speech is left", kept > 0.7)
    }

    @Test
    fun `a speaker whose loudness keeps changing`() {
        val echo = room(1900)
        // Up to 6 dB quieter, three times a second.
        val mic = ShortArray(echo.size) { (echo[it] * (0.75 + 0.25 * sin(2 * PI * 3 * it / RATE))).toInt().toShort() }
        val out = run(mic)
        val gone = 10 * log10(power { mic[it].toDouble() } / power { out[it].toDouble() })
        assertTrue("only $gone dB less", gone > 15)
    }

    @Test
    fun `clocks that differ don't matter`() {
        val echo = room(1900)
        // The microphone's clock is 0.03 percent off.
        val mic = ShortArray(echo.size) {
            val exact = it * 1.0003
            val at = exact.toInt()
            if (at + 1 < echo.size) (echo[at] + (exact - at) * (echo[at + 1] - echo[at])).toInt().toShort() else 0
        }
        val out = run(mic)
        val gone = 10 * log10(power { mic[it].toDouble() } / power { out[it].toDouble() })
        assertTrue("only $gone dB less", gone > 8)
    }

    /** By how many dB the music is less from second [from] to [to]. */
    private fun gone(mic: ShortArray, out: ShortArray, from: Double, to: Double): Double {
        val part = (from * RATE).toInt() until (to * RATE).toInt()
        return 10 * log10(part.sumOf { mic[it].toDouble() * mic[it] } / part.sumOf { out[it].toDouble() * out[it] })
    }

    @Test
    fun `slips of the captured sound are followed at once`() {
        val echo = room(2500)
        // As in the log of a real phone: up to a tenth of a second, in both directions.
        val slips = listOf(0 to 0, 9 to 700, 12 to -400, 15 to 1100)
        val mic = ShortArray(echo.size) { i ->
            val by = slips.last { it.first * RATE <= i }.second
            (if (i - by in echo.indices) echo[i - by] else 0f).toInt().toShort()
        }
        val out = run(mic)
        for ((second, by) in slips.drop(1)) {
            val less = gone(mic, out, second + 1.0, second + 2.5)
            assertTrue("only $less dB less after a slip of $by", less > 12)
        }
    }

    /** Half a second is a beat of music, so the place next to the right one seems to fit as well. */
    @Test
    fun `finds the place again after a gap of half a second in music with a beat`() {
        val beats = ShortArray(music.size) { i ->
            val t = (i % 8000) / RATE.toDouble()
            val note = listOf(165, 220, 196, 247, 294, 330)[i / 8000 * 5 % 6]
            val chord = (1..8).sumOf { sin(2 * PI * note * it * t) / it }
            ((3000 * chord + 2000 * random.nextGaussian() * exp(-t * 25)) * exp(-3 * t)).toInt().toShort()
        }
        beats.copyInto(music)
        val echo = room(2000)
        val mic = ShortArray(echo.size) { i ->
            val at = if (i > 5 * RATE / 2) i - 8000 else i
            (if (at in echo.indices) echo[at] else 0f).toInt().toShort()
        }
        val less = gone(mic, run(mic), 14.0, 18.0)
        assertTrue("only $less dB less", less > 8)
    }

    @Test
    fun `the next music finds the room known`() {
        val echo = room(1900)
        val mic = ShortArray(echo.size) { echo[it].toInt().toShort() }
        run(mic)
        val out = run(mic, known = learned)
        val less = gone(mic, out, 3.0, 4.0)
        assertTrue("only $less dB less", less > 15)
    }

    @Test
    fun `a microphone that gives nothing at first`() {
        val echo = room(1900)
        val shifts = ArrayList<Int>()
        val out = run(ShortArray(echo.size) { if (it < 5 * RATE) 0 else echo[it].toInt().toShort() }) { shifts += it }
        assertEquals(1, shifts.size)
        assertTrue(out.take(5 * RATE - 2000).all { it.toInt() == 0 })
        assertTrue(10 * log10(power { echo[it].toDouble() } / power { out[it].toDouble() }) > 8)
    }

    @Test
    fun `without music nothing changes`() {
        val mic = room(0).map { it.toInt().toShort() }.toShortArray()
        assertArrayEquals(mic, run(mic, playing = false))
    }

    /** Chords that change slowly, without a drum. */
    private fun soft() = ShortArray(music.size) { i ->
        val chord = listOf(listOf(220.0, 277.2, 329.6), listOf(174.6, 220.0, 261.6), listOf(196.0, 246.9, 293.7), listOf(164.8, 207.7, 246.9))[i / RATE / 2 % 4]
        (1500 * chord.sumOf { note -> (1..6).sumOf { sin(2 * PI * note * it * i / RATE + it * note) / (it * it) } }).toInt().toShort()
    }

    /** What the microphone hears of [music], with the noise of a room that is so many dB quieter than its end. */
    private fun noisy(quieter: Int): ShortArray {
        val echo = room(1600)
        val end = 12 * RATE until 18 * RATE
        val noise = sqrt(end.sumOf { echo[it].toDouble() * echo[it] } / end.count() / 10.0.pow(quieter / 10.0))
        return ShortArray(echo.size) { (echo[it] + noise * random.nextGaussian()).toInt().toShort() }
    }

    @Test
    fun `soft music without a beat is found soon`() {
        soft().copyInto(music)
        val mic = noisy(8)
        val less = gone(mic, run(mic), 5.0, 9.0)
        assertTrue("only $less dB less", less > 4)
    }

    @Test
    fun `a quiet beginning doesn't keep it from learning the rest`() {
        val drums = music.copyOf()
        soft().forEachIndexed { i, tone -> music[i] = (if (i < 8 * RATE) tone * 0.1 else tone + 1.5 * drums[i]).toInt().toShort() }
        val mic = noisy(30)
        val out = run(mic)
        val soon = gone(mic, out, 5.0, 8.0)
        assertTrue("only $soon dB less at first", soon > 2)
        val less = gone(mic, out, 14.0, 18.0)
        assertTrue("only $less dB less", less > 10)
    }

    private companion object {
        const val RATE = 16_000
        const val CHUNK = 1280
    }
}
