// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.wakeword

/**
 * A wake word classifier: takes the last [inputFrames] embeddings and returns a score in 0..1.
 */
class WakeWord(
    val id: String,
    val inputFrames: Int,
    private val classify: (Array<FloatArray>) -> Float,
) {
    fun score(features: Array<FloatArray>): Float = classify(features)
}

data class Detection(val wakeWordId: String, val score: Float)

/**
 * Runs every wake word on each chunk and reports a hit when a model stays above the
 * threshold for [patience] consecutive chunks. Requiring more than one chunk filters
 * out most single-frame spikes from TV or music.
 */
class WakeWordDetector(
    private val extractor: FeatureExtractor,
    private val wakeWords: List<WakeWord>,
    @Volatile var threshold: Float = DEFAULT_THRESHOLD,
    private val patience: Int = DEFAULT_PATIENCE,
    @Volatile var voice: VoiceMatcher? = null,
    @Volatile var voiceThreshold: Float = VoiceMatcher.DEFAULT_THRESHOLD,
) {
    private val streaks = IntArray(wakeWords.size)

    /** How close the last chunk was to triggering, in either way: 1 means that it does. */
    var closeness: Float = 0f
        private set

    init {
        require(wakeWords.isNotEmpty()) { "At least one wake word model is required" }
        require(patience >= 1)
    }

    fun reset() {
        extractor.reset()
        streaks.fill(0)
        closeness = 0f
    }

    fun process(chunk: ShortArray): Detection? {
        extractor.accept(chunk)

        var best: Detection? = null
        var top = 0f
        for ((index, wakeWord) in wakeWords.withIndex()) {
            val window = extractor.latest(wakeWord.inputFrames) ?: continue
            val score = wakeWord.score(window)
            if (score > top) top = score

            streaks[index] = if (score >= threshold) streaks[index] + 1 else 0
            if (streaks[index] >= patience && (best == null || score > best.score)) {
                best = Detection(wakeWord.id, score)
            }
        }
        // The trained voice is a second way to trigger, so it can only catch more, never less.
        val match = voice?.let { v -> extractor.latest(VoiceMatcher.FRAMES)?.let(v::score) }
        if (best == null && match != null && match >= voiceThreshold) best = Detection(VOICE_ID, match)
        closeness = maxOf(top / threshold, (match ?: 0f) / voiceThreshold).coerceIn(0f, 1f)

        if (best != null) streaks.fill(0)
        return best
    }

    companion object {
        const val DEFAULT_THRESHOLD = 0.5f
        const val DEFAULT_PATIENCE = 2
        const val VOICE_ID = "voice"
    }
}
