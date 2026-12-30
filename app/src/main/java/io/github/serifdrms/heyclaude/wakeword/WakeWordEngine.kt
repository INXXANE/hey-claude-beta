// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.wakeword

import ai.onnxruntime.OrtEnvironment
import android.content.Context
import java.security.MessageDigest

class ModelIntegrityException(message: String) : Exception(message)

/**
 * Loads the bundled ONNX models, checks their hashes and wires them into a [WakeWordDetector].
 */
class WakeWordEngine private constructor(
    val detector: WakeWordDetector,
    val extractor: FeatureExtractor,
    val voiceStats: VoiceStats,
    private val models: List<OnnxModel>,
) : AutoCloseable {

    /** Uses these recordings of the user's voice from now on. */
    fun setVoice(templates: List<FloatArray>) {
        detector.voice = if (templates.isEmpty()) null else VoiceMatcher(voiceStats, templates)
    }

    override fun close() {
        models.forEach { it.close() }
    }

    companion object {
        fun load(context: Context): WakeWordEngine {
            val env = OrtEnvironment.getEnvironment()
            val loaded = mutableListOf<OnnxModel>()
            try {
                val mel = OnnxModel(env, readVerified(context, ModelCatalog.melSpectrogram)).also(loaded::add)
                val emb = OnnxModel(env, readVerified(context, ModelCatalog.embedding)).also(loaded::add)

                val extractor = FeatureExtractor(
                    melSpectrogram = { samples ->
                        val out = mel.run(samples, longArrayOf(1, samples.size.toLong()))
                        Array(out.size / FeatureExtractor.MEL_BINS) { frame ->
                            out.copyOfRange(frame * FeatureExtractor.MEL_BINS, (frame + 1) * FeatureExtractor.MEL_BINS)
                        }
                    },
                    embedding = { window ->
                        val flat = FloatArray(FeatureExtractor.MEL_WINDOW * FeatureExtractor.MEL_BINS)
                        window.forEachIndexed { i, row -> row.copyInto(flat, i * FeatureExtractor.MEL_BINS) }
                        emb.run(
                            flat,
                            longArrayOf(1, FeatureExtractor.MEL_WINDOW.toLong(), FeatureExtractor.MEL_BINS.toLong(), 1),
                        )
                    },
                )

                val wakeWords = mutableListOf<WakeWord>()
                for (spec in ModelCatalog.wakeWords) {
                    val model = OnnxModel(env, readVerified(context, spec.asset)).also(loaded::add)
                    val frames = model.inputShape[1].toInt()
                    wakeWords += WakeWord(spec.id, frames) { features ->
                        val flat = FloatArray(frames * FeatureExtractor.EMBEDDING_SIZE)
                        features.forEachIndexed { i, row -> row.copyInto(flat, i * FeatureExtractor.EMBEDDING_SIZE) }
                        model.run(flat, longArrayOf(1, frames.toLong(), FeatureExtractor.EMBEDDING_SIZE.toLong()))[0]
                    }
                }

                val stats = VoiceStats.parse(readVerified(context, ModelCatalog.voiceStats).decodeToString())
                return WakeWordEngine(WakeWordDetector(extractor, wakeWords), extractor, stats, loaded)
            } catch (e: Exception) {
                loaded.forEach { it.close() }
                throw e
            }
        }

        private fun readVerified(context: Context, asset: ModelAsset): ByteArray {
            val bytes = context.assets.open(asset.path).use { it.readBytes() }
            val actual = MessageDigest.getInstance("SHA-256").digest(bytes)
                .joinToString("") { "%02x".format(it) }
            if (!actual.equals(asset.sha256, ignoreCase = true)) {
                throw ModelIntegrityException("${asset.path} hash mismatch: $actual")
            }
            return bytes
        }
    }
}
