// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.wakeword

import kotlin.math.sqrt

/**
 * Turns a hands-free recording session into voice examples. The user says the phrase with a
 * short pause after each time; speech is found by loudness compared to the room.
 *
 * Only the numeric vectors are kept. The audio itself is never stored.
 */
class VoiceEnroller(private val extractor: FeatureExtractor, private val stats: VoiceStats) {

    enum class Event { NONE, ACCEPTED, REJECTED }

    val templates = mutableListOf<FloatArray>()

    private var chunks = 0
    private var floor = 0f
    private var first = -1
    private var last = -1
    private var quiet = 0

    fun accept(chunk: ShortArray): Event {
        extractor.accept(chunk)
        val rms = rms(chunk)
        val index = chunks++
        if (index < WARMUP_CHUNKS) {
            // Microphones often start with digital silence, so measure the room over several chunks.
            floor = maxOf(floor, minOf(rms, MAX_FLOOR))
            return Event.NONE
        }

        if (rms > maxOf(LOUD_FACTOR * floor, MIN_LOUD)) {
            if (first < 0) first = index
            last = index
            quiet = 0
            // Constant noise or long talking: treat it as the new room level and start over.
            if (index - first > STUCK_CHUNKS) {
                floor = minOf(rms, MAX_FLOOR)
                first = -1
                return Event.REJECTED
            }
            return Event.NONE
        }

        if (first < 0) {
            floor = 0.95f * floor + 0.05f * rms
            return Event.NONE
        }
        if (++quiet < QUIET_CHUNKS) return Event.NONE

        val length = last - first + 1
        first = -1
        val window = extractor.latest(VoiceMatcher.FRAMES)
        if (length !in MIN_SPEECH..MAX_SPEECH || window == null) return Event.REJECTED
        templates += stats.toVector(window)
        return Event.ACCEPTED
    }

    private fun rms(chunk: ShortArray): Float {
        var sum = 0.0
        for (s in chunk) sum += s.toDouble() * s
        return sqrt(sum / chunk.size).toFloat()
    }

    private companion object {
        // All counted in 80 ms chunks.
        const val WARMUP_CHUNKS = 10
        const val QUIET_CHUNKS = 5
        const val MIN_SPEECH = 4
        const val MAX_SPEECH = 18
        const val STUCK_CHUNKS = 40

        const val LOUD_FACTOR = 3f
        const val MIN_LOUD = 100f
        const val MAX_FLOOR = 600f
    }
}
