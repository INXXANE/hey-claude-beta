// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.wakeword

import kotlin.math.sqrt

/**
 * Average and spread of each embedding value over general speech. Removing them leaves what
 * is particular to a phrase, so ordinary talking scores low against a recorded example.
 */
class VoiceStats(val mean: FloatArray, val std: FloatArray) {
    init {
        require(mean.size == FeatureExtractor.EMBEDDING_SIZE && std.size == mean.size) { "Bad voice stats" }
    }

    /** Normalizes a window of embeddings into one unit-length vector. */
    fun toVector(window: Array<FloatArray>): FloatArray {
        val n = mean.size
        val out = FloatArray(window.size * n)
        var sum = 0.0
        for (row in window.indices) for (i in 0 until n) {
            val v = (window[row][i] - mean[i]) / std[i]
            out[row * n + i] = v
            sum += v.toDouble() * v
        }
        val length = sqrt(sum).toFloat()
        if (length > 0f) for (i in out.indices) out[i] /= length
        return out
    }

    companion object {
        /** Two lines of space separated numbers: means, then standard deviations. */
        fun parse(text: String): VoiceStats {
            val rows = text.trim().lines().map { line ->
                line.trim().split(' ').map(String::toFloat).toFloatArray()
            }
            require(rows.size == 2) { "Bad voice stats" }
            return VoiceStats(rows[0], rows[1])
        }
    }
}

/**
 * Compares live audio with the user's own recordings of the phrase. The score is the average
 * similarity to the [BEST_OF] closest recordings, so one odd recording does no harm.
 */
class VoiceMatcher(private val stats: VoiceStats, private val templates: List<FloatArray>) {

    init {
        require(templates.isNotEmpty())
        require(templates.all { it.size == VECTOR_SIZE }) { "Bad voice recording size" }
    }

    fun score(window: Array<FloatArray>): Float {
        val live = stats.toVector(window)
        val sims = FloatArray(templates.size) { t ->
            val template = templates[t]
            var dot = 0f
            for (i in live.indices) dot += live[i] * template[i]
            dot
        }
        sims.sortDescending()
        val n = minOf(BEST_OF, sims.size)
        var sum = 0f
        for (i in 0 until n) sum += sims[i]
        return (sum / n).coerceIn(0f, 1f)
    }

    companion object {
        const val FRAMES = 16
        const val VECTOR_SIZE = FRAMES * FeatureExtractor.EMBEDDING_SIZE
        const val DEFAULT_THRESHOLD = 0.65f
        private const val BEST_OF = 3
    }
}
