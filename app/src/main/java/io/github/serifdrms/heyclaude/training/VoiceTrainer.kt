// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.training

import android.content.Context
import android.os.Handler
import android.os.Looper
import io.github.serifdrms.heyclaude.audio.MicCapture
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.settings.VoiceStore
import io.github.serifdrms.heyclaude.wakeword.VoiceEnroller
import io.github.serifdrms.heyclaude.wakeword.WakeWordEngine
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed interface TrainingState {
    data object Idle : TrainingState
    data object Starting : TrainingState
    data class Recording(val done: Int, val rejected: Boolean) : TrainingState
    data object Finished : TrainingState
    data object Failed : TrainingState
}

/**
 * Records the examples while the app is on screen. All state changes happen on the main
 * thread; loading the models and reading the microphone do not.
 */
object VoiceTrainer {

    const val TAKES = 10

    private val main = Handler(Looper.getMainLooper())
    private val _state = MutableStateFlow<TrainingState>(TrainingState.Idle)
    val state: StateFlow<TrainingState> = _state.asStateFlow()

    private class Session(val engine: WakeWordEngine, val mic: MicCapture)

    private var session: Session? = null
    private var generation = 0

    val isActive: Boolean
        get() = _state.value is TrainingState.Starting || _state.value is TrainingState.Recording

    fun start(context: Context) {
        if (isActive) return
        val app = context.applicationContext
        val id = ++generation
        _state.value = TrainingState.Starting
        Thread {
            val engine = try {
                WakeWordEngine.load(app)
            } catch (e: Exception) {
                EventLog.add("Could not load models: $e")
                main.post { if (id == generation) _state.value = TrainingState.Failed }
                return@Thread
            }
            main.post {
                if (id == generation) record(app, engine, id) else engine.close()
            }
        }.start()
    }

    private fun record(app: Context, engine: WakeWordEngine, id: Int) {
        val enroller = VoiceEnroller(engine.extractor, engine.voiceStats)
        val mic = MicCapture(
            app,
            onChunk = { chunk ->
                // Runs on the capture thread, which is the only one touching the enroller.
                if (enroller.templates.size < TAKES) {
                    val event = enroller.accept(chunk)
                    if (event != VoiceEnroller.Event.NONE) {
                        val snapshot = enroller.templates.toList()
                        val rejected = event == VoiceEnroller.Event.REJECTED
                        main.post { if (id == generation) onTake(snapshot, rejected) }
                    }
                }
            },
            onError = { error ->
                EventLog.add("Microphone error: $error")
                main.post { if (id == generation) end(TrainingState.Failed) }
            },
        )
        session = Session(engine, mic)
        _state.value = TrainingState.Recording(done = 0, rejected = false)
        mic.start()
    }

    private fun onTake(templates: List<FloatArray>, rejected: Boolean) {
        if (templates.size < TAKES) {
            _state.value = TrainingState.Recording(templates.size, rejected)
            return
        }
        val saved = runCatching { VoiceStore.train(templates) }
            .onFailure { EventLog.add("Could not save the voice profile: $it") }
        end(if (saved.isSuccess) TrainingState.Finished else TrainingState.Failed)
    }

    fun cancel() {
        if (isActive) end(TrainingState.Idle)
    }

    fun dismiss() {
        if (!isActive) _state.value = TrainingState.Idle
    }

    private fun end(result: TrainingState) {
        generation++
        // Stop the microphone first: it joins the capture thread, which still uses the engine.
        session?.mic?.shutdown()
        session?.engine?.close()
        session = null
        _state.value = result
    }
}
