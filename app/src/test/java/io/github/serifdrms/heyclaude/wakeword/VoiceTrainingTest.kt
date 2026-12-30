// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.wakeword

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import java.io.File
import kotlin.random.Random

class VoiceTrainingTest {

    private val size = FeatureExtractor.EMBEDDING_SIZE
    private val stats = VoiceStats(FloatArray(size), FloatArray(size) { 1f })

    private fun window(seed: Int, noise: Float = 0f): Array<FloatArray> {
        val base = Random(seed)
        val extra = Random(seed + 1000)
        return Array(VoiceMatcher.FRAMES) {
            FloatArray(size) { base.nextFloat() - 0.5f + noise * (extra.nextFloat() - 0.5f) }
        }
    }

    private fun extractor() = FeatureExtractor(
        melSpectrogram = { samples -> Array(samples.size / 160 - 3) { FloatArray(FeatureExtractor.MEL_BINS) } },
        embedding = { FloatArray(size) { 1f } },
    )

    private fun chunk(level: Int) = ShortArray(FeatureExtractor.CHUNK_SAMPLES) {
        (if (it % 2 == 0) level else -level).toShort()
    }

    @Test
    fun samePhraseScoresHighAndOtherSoundsScoreLow() {
        val matcher = VoiceMatcher(stats, listOf(1, 1, 1).map { stats.toVector(window(it, 0.3f)) })
        assertTrue(matcher.score(window(1)) > 0.9f)
        assertTrue(matcher.score(window(2)) < 0.3f)
    }

    @Test
    fun recordsOneExamplePerPhrase() {
        val enroller = VoiceEnroller(extractor(), stats)
        repeat(12) { assertEquals(VoiceEnroller.Event.NONE, enroller.accept(chunk(20))) }
        repeat(3) {
            val events = List(8) { enroller.accept(chunk(2000)) } + List(10) { enroller.accept(chunk(20)) }
            assertEquals(1, events.count { it == VoiceEnroller.Event.ACCEPTED })
        }
        assertEquals(3, enroller.templates.size)
        assertEquals(VoiceMatcher.VECTOR_SIZE, enroller.templates[0].size)
    }

    @Test
    fun clicksAndLongTalkingAreNotRecorded() {
        val enroller = VoiceEnroller(extractor(), stats)
        repeat(20) { enroller.accept(chunk(20)) }
        enroller.accept(chunk(3000))
        repeat(10) { enroller.accept(chunk(20)) }
        repeat(25) { enroller.accept(chunk(3000)) }
        repeat(10) { enroller.accept(chunk(20)) }
        assertTrue(enroller.templates.isEmpty())
    }

    @Test
    fun trainedVoiceTriggersWhenTheModelMisses() {
        val live = FloatArray(size) { 1f }
        val same = stats.toVector(Array(VoiceMatcher.FRAMES) { live })
        val silentModel = WakeWord("a", inputFrames = 16) { 0f }
        val detector = WakeWordDetector(extractor(), listOf(silentModel), voice = VoiceMatcher(stats, listOf(same)))
        repeat(15) { assertNull(detector.process(chunk(0))) }
        assertEquals(WakeWordDetector.VOICE_ID, assertHit(detector.process(chunk(0))).wakeWordId)

        detector.voiceThreshold = 1.1f
        assertNull(detector.process(chunk(0)))
    }

    private fun assertHit(detection: Detection?): Detection {
        assertNotNull(detection)
        return detection!!
    }

    @Test
    fun bundledStatsAreValid() {
        val parsed = VoiceStats.parse(File("src/main/assets/models/voice_stats.txt").readText())
        assertTrue(parsed.std.all { it > 0f })
    }
}
