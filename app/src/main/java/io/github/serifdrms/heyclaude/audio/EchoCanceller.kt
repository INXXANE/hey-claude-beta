// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.sin
import kotlin.math.sqrt

/**
 * Takes what the phone itself plays out of what its microphone hears, so that "Hey Claude" is heard
 * over music. It learns by itself how the sound gets from the speaker to the microphone and keeps
 * following it, also while someone speaks: a partitioned-block Kalman filter in the frequency domain
 * (Enzner and Vary, 2006; Kuech and others, 2014), and after it a gentle filter for what is left.
 *
 * Both sounds are 16 kHz mono. Not thread safe.
 */
class EchoCanceller {
    private val fft = Fft(SIZE)
    private val xr = Array(PARTS) { FloatArray(BINS) }
    private val xi = Array(PARTS) { FloatArray(BINS) }
    private val wr = Array(PARTS) { FloatArray(BINS) }
    private val wi = Array(PARTS) { FloatArray(BINS) }
    private val doubt = Array(PARTS) { FloatArray(BINS) { 1f } }
    private val noise = FloatArray(BINS) { 1f }
    private val played = FloatArray(SIZE)
    private val re = FloatArray(SIZE)
    private val im = FloatArray(SIZE)
    private val yr = FloatArray(BINS)
    private val yi = FloatArray(BINS)
    private val er = FloatArray(BINS)
    private val ei = FloatArray(BINS)
    private val leftOver = FloatArray(BINS)
    private val total = FloatArray(BINS)
    private val overlap = FloatArray(BLOCK)
    private val lastError = FloatArray(BLOCK)
    private var newest = 0
    private var heardPower = 0f
    private var leftPower = 0f
    private var worse = 0
    private var match = 0f
    private var power = 0f
    private var usualPower = 0f

    /** The echo that the filter expected in the last block. */
    val expected = FloatArray(BLOCK)

    // What it knew a moment ago, and before that.
    private var keptR = Array(PARTS) { FloatArray(BINS) }
    private var keptI = Array(PARTS) { FloatArray(BINS) }
    private var oldR = Array(PARTS) { FloatArray(BINS) }
    private var oldI = Array(PARTS) { FloatArray(BINS) }
    private var since = 0
    private var keeps = 0
    private var ratio = 1f

    /** [BLOCK] samples of [mic] from [from] on, and what belongs to them in [speaker]. Writes the result into the same place of [out]. */
    fun process(mic: ShortArray, from: Int, speaker: ShortArray, out: ShortArray) {
        // The spectrum of the last two blocks that were played.
        System.arraycopy(played, BLOCK, played, 0, BLOCK)
        for (i in 0 until BLOCK) played[BLOCK + i] = speaker[i] * SCALE
        newest = (newest + PARTS - 1) % PARTS
        played.copyInto(re)
        im.fill(0f)
        fft.run(re, im, false)
        System.arraycopy(re, 0, xr[newest], 0, BINS)
        System.arraycopy(im, 0, xi[newest], 0, BINS)

        // What the microphone should hear of it.
        yr.fill(0f)
        yi.fill(0f)
        for (p in 0 until PARTS) {
            val a = xr[(newest + p) % PARTS]
            val b = xi[(newest + p) % PARTS]
            val c = wr[p]
            val d = wi[p]
            for (k in 0 until BINS) {
                yr[k] += a[k] * c[k] - b[k] * d[k]
                yi[k] += a[k] * d[k] + b[k] * c[k]
            }
        }
        toTime(yr, yi)
        val gain = loudness(mic, from)
        for (i in 0 until BLOCK) expected[i] = gain * re[BLOCK + i]
        val error = FloatArray(BLOCK) { mic[from + it] * SCALE - expected[it] }
        for (k in 0 until BINS) {
            yr[k] *= gain
            yi[k] *= gain
        }

        // The spectrum of what doesn't fit.
        re.fill(0f)
        im.fill(0f)
        for (i in 0 until BLOCK) re[BLOCK + i] = error[i]
        fft.run(re, im, false)
        System.arraycopy(re, 0, er, 0, BINS)
        System.arraycopy(im, 0, ei, 0, BINS)

        learn()
        check(mic, from, error)
        keep()
        clean(error, out, from)
    }

    /**
     * Phones keep changing how loud the speaker is, to protect it and to make music sound fuller. The copy
     * of the music doesn't show that, and it's too quick for the filter. So this finds out for every block
     * how loud the music is compared to what the filter expects, which is now in [re].
     */
    private fun loudness(mic: ShortArray, from: Int): Float {
        var together = 0f
        var expected = 0f
        for (i in 0 until BLOCK) {
            val echo = re[BLOCK + i]
            together += echo * mic[from + i] * SCALE
            expected += echo * echo
        }
        match = FOLLOW * match + (1 - FOLLOW) * together
        power = FOLLOW * power + (1 - FOLLOW) * expected
        usualPower = 0.99f * usualPower + 0.01f * expected
        // In a quiet moment there's nothing to compare.
        val some = 0.05f * usualPower + 1e-7f
        return ((match + some) / (power + some)).coerceIn(0.25f, 2f)
    }

    /**
     * If this makes the sound louder, what was learned doesn't fit, for example after a single long tone.
     * Then the microphone's own sound is better, and if it lasts, learning starts again.
     */
    private fun check(mic: ShortArray, from: Int, error: FloatArray) {
        var heard = 0f
        var left = 0f
        for (i in 0 until BLOCK) {
            val sample = mic[from + i] * SCALE
            heard += sample * sample
            left += error[i] * error[i]
        }
        heardPower = 0.8f * heardPower + 0.2f * heard
        leftPower = 0.8f * leftPower + 0.2f * left
        if (leftPower > heardPower) {
            for (i in 0 until BLOCK) error[i] = mic[from + i] * SCALE
            yr.fill(0f)
            yi.fill(0f)
        }
        worse = if (leftPower > 1.5f * heardPower) worse + 1 else 0
        if (worse < GIVE_UP) return
        worse = 0
        keeps = 0
        for (p in 0 until PARTS) {
            wr[p].fill(0f)
            wi[p].fill(0f)
            doubt[p].fill(1f)
        }
        noise.fill(1f)
    }

    /** Now and then remembers what it has learned, while that works. */
    private fun keep() {
        val now = leftPower / (heardPower + 1e-9f)
        ratio += 0.02f * (now - ratio)
        if (++since < KEEP_EVERY || now > 1.2f * ratio) return
        since = 0
        // The one before is surely from before the sound moved.
        oldR = keptR.also { keptR = oldR }
        oldI = keptI.also { keptI = oldI }
        for (p in 0 until PARTS) {
            wr[p].copyInto(keptR[p])
            wi[p].copyInto(keptI[p])
        }
        keeps++
    }

    /** Back to what it knew before the sound moved, because since then it has learned something wrong. */
    fun restore() {
        if (keeps < 2) return
        for (p in 0 until PARTS) {
            oldR[p].copyInto(wr[p])
            oldI[p].copyInto(wi[p])
        }
        since = 0
        worse = 0
    }

    /** For new sound in the same room: forgets what was heard, but not what was learned from it. */
    fun again() {
        restore()
        for (p in 0 until PARTS) {
            xr[p].fill(0f)
            xi[p].fill(0f)
        }
        listOf(played, overlap, lastError, leftOver, total).forEach { it.fill(0f) }
        heardPower = 0f
        leftPower = 0f
        match = 0f
        power = 0f
        usualPower = 0f
        ratio = 1f
    }

    private fun learn() {
        val sum = FloatArray(BINS)
        for (p in 0 until PARTS) {
            val a = xr[(newest + p) % PARTS]
            val b = xi[(newest + p) % PARTS]
            for (k in 0 until BINS) sum[k] += (a[k] * a[k] + b[k] * b[k]) * doubt[p][k]
        }
        for (k in 0 until BINS) {
            noise[k] = NOISE_MEMORY * noise[k] + (1 - NOISE_MEMORY) * (er[k] * er[k] + ei[k] * ei[k])
            sum[k] = 0.5f * sum[k] + noise[k] + TINY
        }
        for (p in 0 until PARTS) {
            val a = xr[(newest + p) % PARTS]
            val b = xi[(newest + p) % PARTS]
            re.fill(0f)
            im.fill(0f)
            for (k in 0 until BINS) {
                val step = doubt[p][k] / sum[k]
                re[k] = step * (a[k] * er[k] + b[k] * ei[k])
                im[k] = step * (a[k] * ei[k] - b[k] * er[k])
                val power = a[k] * a[k] + b[k] * b[k]
                val w = wr[p][k] * wr[p][k] + wi[p][k] * wi[p][k]
                doubt[p][k] = STAY * STAY * max(0f, 1 - 0.5f * step * power) * doubt[p][k] + (1 - STAY * STAY) * w + 1e-9f
            }
            // The echo of one partition is only one block long.
            mirror()
            fft.run(re, im, true)
            for (i in BLOCK until SIZE) re[i] = 0f
            im.fill(0f)
            fft.run(re, im, false)
            for (k in 0 until BINS) {
                wr[p][k] = STAY * (wr[p][k] + re[k])
                wi[p][k] = STAY * (wi[p][k] + im[k])
            }
        }
    }

    /** Turns down frequencies in which mostly the rest of the music is left. */
    private fun clean(error: FloatArray, out: ShortArray, at: Int) {
        for (i in 0 until BLOCK) {
            re[i] = lastError[i] * WINDOW[i]
            re[BLOCK + i] = error[i] * WINDOW[BLOCK + i]
        }
        error.copyInto(lastError)
        im.fill(0f)
        fft.run(re, im, false)
        for (k in 0 until BINS) {
            val echo = yr[k] * yr[k] + yi[k] * yi[k]
            val now = re[k] * re[k] + im[k] * im[k]
            leftOver[k] = 0.6f * leftOver[k] + 0.4f * LEAK * echo
            total[k] = 0.6f * total[k] + 0.4f * now
            val gain = max(FLOOR, sqrt(max(0f, 1 - leftOver[k] / (total[k] + TINY))))
            re[k] *= gain
            im[k] *= gain
        }
        mirror()
        fft.run(re, im, true)
        for (i in 0 until BLOCK) {
            val sample = (overlap[i] + re[i] * WINDOW[i]) / SCALE
            out[at + i] = sample.coerceIn(-32768f, 32767f).toInt().toShort()
            overlap[i] = re[BLOCK + i] * WINDOW[BLOCK + i]
        }
    }

    private fun toTime(r: FloatArray, i: FloatArray) {
        System.arraycopy(r, 0, re, 0, BINS)
        System.arraycopy(i, 0, im, 0, BINS)
        mirror()
        fft.run(re, im, true)
    }

    private fun mirror() {
        im[0] = 0f
        im[BLOCK] = 0f
        for (k in 1 until BLOCK) {
            re[SIZE - k] = re[k]
            im[SIZE - k] = -im[k]
        }
    }

    companion object {
        /** 16 ms. */
        const val BLOCK = 256
        private const val SIZE = 2 * BLOCK
        private const val BINS = BLOCK + 1

        /** How long an echo can last: a fifth of a second. */
        private const val PARTS = 12
        private const val SCALE = 1 / 32768f
        private const val TINY = 1e-10f
        private const val STAY = 0.998f
        private const val FOLLOW = 0.6f

        /** Half a second. */
        private const val GIVE_UP = 30
        private const val KEEP_EVERY = 30
        private const val NOISE_MEMORY = 0.8f
        private const val LEAK = 0.1f
        private const val FLOOR = 0.1f
        private val WINDOW = FloatArray(SIZE) { sin(PI * (it + 0.5) / SIZE).toFloat() }
    }
}

/**
 * Finds by how much the captured sound of the phone and the sound of the microphone are shifted.
 * Android promises nothing about that, and it changes whenever the speaker is started again.
 */
class EchoDelay {
    private val fft = Fft(SIZE)
    private val crossR = FloatArray(SIZE)
    private val crossI = FloatArray(SIZE)
    private val nowR = FloatArray(SIZE)
    private val nowI = FloatArray(SIZE)
    private var known = false

    /**
     * Give it [SIZE] / 2 samples of each. Returns the shift in samples once it is sure: positive if
     * the microphone hears something later than it is in [speaker].
     */
    fun find(mic: ShortArray, speaker: ShortArray): Double? {
        if (!compare(mic, speaker)) return null
        for (k in 0 until SIZE) {
            crossR[k] = 0.7f * crossR[k] + nowR[k]
            crossI[k] = 0.7f * crossI[k] + nowI[k]
        }
        return peak(crossR.copyOf(), crossI.copyOf(), SOONEST..LATEST)
    }

    /**
     * How many samples later the echo comes than at the first call since [reset]. The whole pattern
     * of the room is compared, because its strongest single echo can be another one each time.
     */
    fun moved(mic: ShortArray, speaker: ShortArray): Double? {
        if (!compare(mic, speaker)) return null
        if (!known) {
            known = true
            nowR.copyInto(crossR)
            nowI.copyInto(crossI)
            return 0.0
        }
        return peak(
            FloatArray(SIZE) { nowR[it] * crossR[it] + nowI[it] * crossI[it] },
            FloatArray(SIZE) { nowI[it] * crossR[it] - nowR[it] * crossI[it] },
        )
    }

    /** False if nothing is played, or the microphone gives nothing at all. */
    private fun compare(mic: ShortArray, speaker: ShortArray): Boolean {
        val n = SIZE / 2
        val ar = FloatArray(SIZE) { if (it < n) mic[it] / 32768f else 0f }
        val ai = FloatArray(SIZE)
        val br = FloatArray(SIZE) { if (it < n) speaker[it] / 32768f else 0f }
        val bi = FloatArray(SIZE)
        if (br.maxOf { abs(it) } < 0.002f || ar.all { it == 0f }) return false
        fft.run(ar, ai, false)
        fft.run(br, bi, false)
        var mean = 0f
        for (k in 0 until SIZE) mean += br[k] * br[k] + bi[k] * bi[k]
        mean /= SIZE
        for (k in 0 until SIZE) {
            val r = ar[k] * br[k] + ai[k] * bi[k]
            val i = ai[k] * br[k] - ar[k] * bi[k]
            // Every frequency that is played counts the same, which makes the peak sharp. In soft music without
            // a beat most of them aren't played, and the noise of the room in those would hide the peak.
            val power = br[k] * br[k] + bi[k] * bi[k]
            val weight = power / ((power + 0.01f * mean) * (sqrt(r * r + i * i) + 1e-9f))
            nowR[k] = weight * r
            nowI[k] = weight * i
        }
        return true
    }

    private fun peak(r: FloatArray, i: FloatArray, places: IntRange = -SIZE / 2..SIZE / 2): Double? {
        fft.run(r, i, true)
        var best = 0
        var sum = 0.0
        for (k in 0 until SIZE) {
            sum += r[k] * r[k]
            if ((if (k < SIZE / 2) k else k - SIZE) in places && abs(r[k]) > abs(r[best])) best = k
        }
        val usual = sqrt(sum / SIZE)
        if (usual == 0.0 || abs(r[best]) < SURE * usual) return null
        // The top of the curve through the peak and its neighbours.
        val a = abs(r[(best + SIZE - 1) % SIZE])
        val b = abs(r[best])
        val c = abs(r[(best + 1) % SIZE])
        val bend = a - 2 * b + c
        return (if (best < SIZE / 2) best else best - SIZE) + if (bend < 0) 0.5 * (a - c) / bend else 0.0
    }

    fun reset() {
        crossR.fill(0f)
        crossI.fill(0f)
        known = false
    }

    companion object {
        /**
         * An echo can't come long before its sound, apart from what the buffers differ. Music repeats itself, so a
         * place outside of this is only a repetition.
         */
        private const val SOONEST = -4_800
        private const val LATEST = 16_000

        /** Two seconds of sound, and as much space for the shift. */
        const val SIZE = 65_536
        private const val SURE = 12
    }
}

/**
 * Notices within a fraction of a second when the echo comes earlier or later than the filter expects. The
 * captured sound of a phone slips by up to a tenth of a second now and then, and a millisecond is enough to
 * make the filter useless.
 */
class EchoTracker {
    private val fft = Fft(SIZE)
    private val mic = FloatArray(SIZE)
    private val echo = FloatArray(SIZE)
    private val ar = FloatArray(SIZE)
    private val ai = FloatArray(SIZE)
    private val br = FloatArray(SIZE)
    private val bi = FloatArray(SIZE)
    private var blocks = 0
    private var filled = 0
    private var other = 0f

    /** By how many samples the echo in [heard] is later than [expected], or null if that can't be said now. */
    fun hear(heard: ShortArray, from: Int, expected: FloatArray): Float? {
        val n = expected.size
        System.arraycopy(mic, n, mic, 0, SIZE - n)
        System.arraycopy(echo, n, echo, 0, SIZE - n)
        for (i in 0 until n) mic[SIZE - n + i] = heard[from + i] / 32768f
        expected.copyInto(echo, SIZE - n)
        filled = minOf(SIZE, filled + n)
        if (filled < SIZE || ++blocks % EVERY != 0) return null
        for (i in 0 until SIZE) {
            ar[i] = mic[i] * WINDOW[i]
            br[i] = echo[i] * WINDOW[i]
        }
        ai.fill(0f)
        bi.fill(0f)
        fft.run(ar, ai, false)
        fft.run(br, bi, false)
        var mean = 0f
        for (k in 0 until SIZE) mean += br[k] * br[k] + bi[k] * bi[k]
        mean /= SIZE
        if (mean < 1e-6f) return null
        var spread = 0f
        for (k in 0 until SIZE) {
            val x = ar[k] * br[k] + ai[k] * bi[k]
            val y = ai[k] * br[k] - ar[k] * bi[k]
            val power = br[k] * br[k] + bi[k] * bi[k]
            // Every frequency counts the same, except those in which there is hardly an echo.
            val counts = power / (power + 0.01f * mean)
            spread += counts
            val weight = counts / (sqrt(x * x + y * y) + 1e-12f)
            ar[k] = x * weight
            ai[k] = y * weight
        }
        // Single tones fit at many places.
        if (spread < SPREAD * SIZE) return null
        fft.run(ar, ai, true)
        var sum = 0f
        for (i in 0 until SIZE) sum += ar[i] * ar[i]
        var best = 0
        var near = 0f
        for (lag in -FAR..FAR) {
            val v = at(lag)
            if (v > at(best)) best = lag
            if (abs(lag) <= NEAR) near = max(near, v)
        }
        val b = at(best)
        val before = other
        other = 0f
        if (b < SURE * sqrt(sum / SIZE)) return null
        val a = at(best - 1)
        val c = at(best + 1)
        val bend = a - 2 * b + c
        val found = best + if (bend < 0) 0.5f * (a - c) / bend else 0f
        if (abs(best) <= NEAR) return found
        // A single answer can be a repeating beat.
        if (b < BETTER * near) return null
        // A chord also fits after one of its own periods, but never as well as at the right place.
        // Someone's voice hides that difference, but then the other places don't fit at all.
        val worth = if (b < CLEAR * near) WORTH else 1.02f
        if (left(best) > worth * (-NEAR..NEAR).minOf(::left)) return null
        if (abs(found - before) <= 2) return found
        other = found
        return null
    }

    private fun at(lag: Int) = ar[lag and (SIZE - 1)]

    /** Which part of the microphone's sound would be left if the echo came [lag] samples later than expected. */
    private fun left(lag: Int): Float {
        var together = 0f
        var heard = 1e-9f
        var expected = 1e-9f
        for (i in max(0, lag) until SIZE + minOf(0, lag)) {
            val m = mic[i]
            val e = echo[i - lag]
            together += m * e
            heard += m * m
            expected += e * e
        }
        return 1 - max(0f, together) * together / (heard * expected)
    }

    /** From now on the echo is expected so many samples later. */
    fun moved(by: Float) {
        echo.copyInto(br)
        for (i in 0 until SIZE) {
            val at = i - by
            val whole = floor(at).toInt()
            val part = at - whole
            echo[i] = if (whole < 0 || whole + 1 >= SIZE) 0f else (1 - part) * br[whole] + part * br[whole + 1]
        }
    }

    private companion object {
        const val SIZE = 4_096
        const val EVERY = 2

        /** A tenth of a second. */
        const val FAR = 1_600
        const val NEAR = 8
        const val SURE = 5f
        const val BETTER = 1.4f
        const val CLEAR = 3.5f
        const val WORTH = 0.85f
        const val SPREAD = 0.04f
        val WINDOW = FloatArray(SIZE) { (0.5 - 0.5 * cos(2 * PI * it / SIZE)).toFloat() }
    }
}

/** A plain radix-2 Fourier transform in place. */
class Fft(private val size: Int) {
    private val c = FloatArray(size / 2) { cos(2 * PI * it / size).toFloat() }
    private val s = FloatArray(size / 2) { sin(2 * PI * it / size).toFloat() }

    init {
        require(size > 1 && size and (size - 1) == 0)
    }

    fun run(re: FloatArray, im: FloatArray, back: Boolean) {
        var j = 0
        for (i in 1 until size) {
            var bit = size shr 1
            while (j and bit != 0) {
                j = j xor bit
                bit = bit shr 1
            }
            j = j or bit
            if (i < j) {
                val r = re[i]; re[i] = re[j]; re[j] = r
                val m = im[i]; im[i] = im[j]; im[j] = m
            }
        }
        var half = 1
        while (half < size) {
            val stride = size / (2 * half)
            var start = 0
            while (start < size) {
                for (k in 0 until half) {
                    val wr = c[k * stride]
                    val wi = if (back) s[k * stride] else -s[k * stride]
                    val a = start + k
                    val b = a + half
                    val tr = re[b] * wr - im[b] * wi
                    val ti = re[b] * wi + im[b] * wr
                    re[b] = re[a] - tr
                    im[b] = im[a] - ti
                    re[a] += tr
                    im[a] += ti
                }
                start += 2 * half
            }
            half *= 2
        }
        if (back) for (i in 0 until size) {
            re[i] /= size
            im[i] /= size
        }
    }
}
