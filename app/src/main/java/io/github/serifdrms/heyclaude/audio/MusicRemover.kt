// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.log10
import kotlin.math.roundToInt

/**
 * Brings the sound of the microphone and the captured sound of the phone together, which arrive in
 * different threads and with an unknown shift, and takes the second out of the first.
 *
 * [known] is the filter of the last time, so that it needn't learn the same room again.
 */
class MusicRemover(
    private var known: EchoCanceller? = null,
    private val onReport: (less: Int, clocks: Int, moves: Int) -> Unit = { _, _, _ -> },
    /** For every piece, how strong the phone's sound was as captured, and what is left in the microphone's. */
    private val onPiece: (played: Double, left: Double) -> Unit = { _, _ -> },
    private val onFound: (delayMs: Int) -> Unit = {},
) {
    private val lock = Any()
    private val speaker = Ring()
    private val mic = Ring()

    /** Sample s of the microphone arrived together with sample s + [offset] of the phone's sound. */
    private var offset = 0L
    private var began = false
    private val delay = EchoDelay()
    private val clocks = Clocks()
    private var found = false
    private var other: Double? = null
    private var misses = 0
    private var nextLook = LOOK
    private var canceller = EchoCanceller()
    private var tracker = EchoTracker()
    private var moves = 0
    private var searchFrom = 0L

    /** How long the last search took. */
    var searchedMs = 0L
        private set

    /** Which part of the microphone's sound was left lately. */
    private var part = 1.0

    /** How loud the captured sound is now, over a longer time, and the most of that so far. */
    private var level = 0.0
    private var usual = 0.0
    private var top = 0.0

    /** Pieces since it was found. */
    private var heardSince = 0

    /** The filter comes from an earlier song. */
    private var experienced = false

    /** By how many dB the sound became less lately. */
    val less get() = synchronized(lock) { if (found) (-10 * log10(part + 1e-9)).roundToInt() else 0 }

    /** What it has learned, for the next time. Null if nothing. */
    val learned get() = synchronized(lock) { if (found) canceller else known }

    private var before = 0.0
    private var after = 0.0
    private var nextReport = REPORT

    // The same since [tried], to notice that it looks at the wrong place.
    private var heardThen = 0.0
    private var leftThen = 0.0
    private var tried = 0
    private var patience = PATIENCE

    /** Up to here the microphone's sound has been passed on. */
    private var done = 0L

    /** Sound that the phone plays, as captured. */
    fun played(sound: ShortArray, count: Int) = synchronized(lock) { speaker.add(sound, count) }

    /** Calls [pass] with pieces of the same size, now or together with a later one, always in order. */
    fun heard(chunk: ShortArray, pass: (ShortArray) -> Unit) {
        val ready = ArrayList<ShortArray>()
        synchronized(lock) {
            if (!began && speaker.end > 0) {
                began = true
                offset = speaker.end - mic.end - chunk.size
                searchFrom = mic.end
            }
            mic.add(chunk, chunk.size)
            if (began && mic.end >= nextLook) look()
            while (mic.end - done >= chunk.size) {
                ready += remove(chunk.size) ?: break
                done += chunk.size
            }
        }
        ready.forEach(pass)
    }

    /** Null to wait for the phone's sound. */
    private fun remove(size: Int): ShortArray? {
        val sound = mic.copy(done, size)
        if (!found) return sound
        if (done + size * 1.002 + offset - clocks.shift(done) + HEAD + 4 > speaker.end) return if (mic.end - done > LONGEST_WAIT) sound else null
        val out = ShortArray(size)
        var captured = 0.0
        for (at in 0..size - EchoCanceller.BLOCK step EchoCanceller.BLOCK) {
            val from = done + at
            val played = speaker.copy(from + offset - clocks.shift(from) + HEAD, EchoCanceller.BLOCK, 1 - clocks.rate)
            canceller.process(sound, at, played, out)
            for (sample in played) captured += sample * sample
            tracker.hear(sound, at, canceller.expected)?.let { track(it, from + EchoCanceller.BLOCK) }
        }
        var left = 0.0
        var heard = 0.0
        for (i in out.indices) {
            heard += sound[i] * sound[i]
            left += out[i] * out[i]
        }
        before += heard
        after += left
        if (heard > 0) part += LATELY * (left / heard - part)
        onPiece(captured / size, left / size)
        if (!experienced) loudness(captured / size)
        if (done >= nextReport) {
            if (before > 0 && after > 0) onReport((10 * log10(before / after)).roundToInt(), (clocks.rate * 1e6).roundToInt(), moves)
            before = 0.0
            after = 0.0
            nextReport = done + minOf(done, MOST_REPORT)
        }
        if (captured / size > LOUD) judge(heard, left, size)
        return out
    }

    /**
     * What the filter learned from a quiet beginning doesn't fit when the other instruments come in, and then it
     * takes that for jumps of the sound and never learns them. The place can be a little off too. So it begins again.
     */
    private fun loudness(captured: Double) {
        level += NOW * (captured - level)
        usual = if (usual == 0.0) captured else usual + SLOWLY * (captured - usual)
        when {
            // It may have been found in a quiet moment between two beats.
            ++heardSince < SOON -> top = maxOf(top, level)
            level > LOUDER * top -> searchAgain()
            else -> top = maxOf(top, usual)
        }
    }

    /**
     * Music repeats itself, so the first place found can be a beat too early or too late, and then nothing
     * goes away however long it learns. The same after a long gap. So then it looks for the place again.
     */
    private fun judge(heard: Double, left: Double, size: Int) {
        heardThen += heard
        leftThen += left
        tried += size
        if (tried < patience) return
        val useless = leftThen > USELESS * heardThen
        heardThen = 0.0
        leftThen = 0.0
        tried = 0
        if (!useless) {
            patience = PATIENCE
            return
        }
        patience = minOf(patience * 2, MOST_PATIENCE)
        searchAgain()
    }

    private fun searchAgain() {
        found = false
        other = null
        delay.reset()
        nextLook = mic.end
        searchFrom = mic.end
        clocks.start(mic.end, 0.0)
    }

    private fun look() {
        val size = EchoDelay.SIZE / 2
        nextLook = mic.end + if (found) LOOK * 2 else LOOK
        // The newest part of which both are there.
        val ahead = offset - if (found) clocks.shift(mic.end) else 0.0
        val first = minOf(mic.end, (speaker.end - ahead).toLong() - 40) - size
        if (first < 0) return
        val from = first + offset - if (found) clocks.shift(first) else 0.0
        val heard = mic.copy(first, size)
        val played = speaker.copy(from, size, 1 - clocks.rate)
        if (found) follow(heard, played) else begin(delay.find(heard, played) ?: return)
    }

    private fun begin(now: Double) {
        // A single answer can be a repeating beat.
        val before = other
        other = now
        if (before == null || abs(now - before) > SAME) return
        other = null
        misses = 0
        delay.reset()
        found = true
        searchedMs = (mic.end - searchFrom) / 16
        part = 1.0
        level = 0.0
        usual = 0.0
        top = 0.0
        heardSince = 0
        experienced = known != null
        clocks.start(mic.end, now)
        canceller = known?.apply { again() } ?: EchoCanceller()
        known = null
        tracker = EchoTracker()
        onFound((now / 16).roundToInt())
    }

    /** The echo came [later] than the filter expected. */
    private fun track(later: Float, end: Long) {
        val jump = abs(later) > SMALL
        val by = if (jump) later else 0.4f * later
        if (jump) {
            canceller.restore()
            moves++
        }
        clocks.correct(end, by.toDouble(), if (jump) 0.0 else 5e-5 * later)
        tracker.moved(by)
    }

    /** For what is too far for [track]. */
    private fun follow(heard: ShortArray, played: ShortArray) {
        val moved = delay.moved(heard, played)
        if (moved == null) {
            // The phone has been picked up, for example.
            if (++misses % MISSES == 0) delay.reset()
            return
        }
        misses = 0
        // Less than that has been followed already.
        if (abs(moved) < FAR) {
            other = null
            return
        }
        val before = other
        other = moved
        if (before == null || abs(moved - before) > JUMP) return
        // The room is still the same, so what the filter knows is right again after the same shift.
        other = null
        moves++
        clocks.correct(done, moved, 0.0)
        canceller.restore()
        tracker = EchoTracker()
    }

    /**
     * The microphone and the captured sound can run on different clocks, which differ by some millionths.
     * That moves the echo all the time, and a filter that has to follow that never becomes exact.
     */
    private class Clocks {
        /** Samples that the shift grows by with every sample. */
        var rate = 0.0
            private set
        private var base = 0.0
        private var at = 0L

        fun shift(sample: Long) = base + rate * (sample - at)

        fun correct(sample: Long, by: Double, faster: Double) {
            base = shift(sample) + by
            at = sample
            rate = (rate + faster).coerceIn(-FASTEST, FASTEST)
        }

        fun start(sample: Long, shift: Double) {
            base = shift
            at = sample
            rate = 0.0
        }

        private companion object {
            const val FASTEST = 0.001
        }
    }

    /** The last seconds of a sound, by the number of the sample. Before and after them is silence. */
    private class Ring {
        private val data = ShortArray(1 shl 17)
        var end = 0L
            private set

        fun add(sound: ShortArray, count: Int) {
            for (i in 0 until count) data[((end + i) and MASK).toInt()] = sound[i]
            end += count
        }

        private operator fun get(at: Long): Short = if (at < 0 || at >= end || at < end - data.size) 0 else data[(at and MASK).toInt()]

        fun copy(from: Long, size: Int) = ShortArray(size) { this[from + it] }

        /** Every [step]th sample, also between two of them. */
        fun copy(from: Double, size: Int, step: Double) = ShortArray(size) {
            val exact = from + it * step
            val at = floor(exact).toLong()
            val t = (exact - at).toFloat()
            val a = this[at - 1].toFloat()
            val b = this[at].toFloat()
            val c = this[at + 1].toFloat()
            val d = this[at + 2].toFloat()
            // Hermite's cubic curve through the four around it.
            val y = b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)))
            y.coerceIn(-32768f, 32767f).toInt().toShort()
        }

        private companion object {
            const val MASK = (1L shl 17) - 1
        }
    }

    private companion object {
        /** Half a second. */
        const val LOOK = 8_000L

        /** The filter begins this much earlier than the echo, so that small changes don't matter. */
        const val HEAD = 512
        const val SAME = 300
        const val JUMP = 24
        const val SMALL = 8
        const val FAR = 1_200
        const val MISSES = 4

        /** The first after ten seconds, then after twice the time, and later once a minute. */
        const val REPORT = 160_000L
        const val MOST_REPORT = 960_000L
        const val LONGEST_WAIT = 12_800L

        /** About a second. */
        const val LATELY = 0.08

        /** Per piece of 80 ms: a third of a second, and five seconds. */
        const val NOW = 0.25
        const val SLOWLY = 0.016

        /** 12 dB. */
        const val LOUDER = 16

        /** Two seconds. */
        const val SOON = 25

        /** Samples with music, for which it may take nothing away. */
        const val PATIENCE = 48_000
        const val MOST_PATIENCE = 384_000

        /** Less than 2 dB. */
        const val USELESS = 0.63
        const val LOUD = 1_000.0
    }
}
