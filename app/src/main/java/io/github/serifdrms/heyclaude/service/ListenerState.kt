// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.service

import io.github.serifdrms.heyclaude.link.PeerLink
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

sealed interface ListenerStatus {
    data object Stopped : ListenerStatus
    data object Listening : ListenerStatus
    data object Recording : ListenerStatus
    data object PausedLocked : ListenerStatus
    data object PausedOpening : ListenerStatus
    data object PausedMicBusy : ListenerStatus

    /** The user paused it; [until] is a time of day in milliseconds, for display only. */
    data class PausedByUser(val until: Long) : ListenerStatus

    /** Without wireless debugging Claude can't be opened, so there's no point in listening. */
    data object NoDebugging : ListenerStatus
    data class Error(val reason: ErrorReason, val detail: String? = null) : ListenerStatus
}

enum class ErrorReason { MODELS, MICROPHONE, PERMISSION }

/** Shared between the service and the UI; both live in the same process. */
object ListenerState {
    private val _status = MutableStateFlow<ListenerStatus>(ListenerStatus.Stopped)
    val status: StateFlow<ListenerStatus> = _status.asStateFlow()

    private val _closeness = MutableStateFlow(0f)

    /** How close the last sound was to triggering, from 0 to 1. */
    val closeness: StateFlow<Float> = _closeness.asStateFlow()

    private val _peers = MutableStateFlow<List<String>>(emptyList())

    /** The names of the paired devices that are there right now. */
    val peers: StateFlow<List<String>> = _peers.asStateFlow()

    private val _calibration = MutableStateFlow<PeerLink.CalibrationState?>(null)
    val calibration: StateFlow<PeerLink.CalibrationState?> = _calibration.asStateFlow()

    internal fun setStatus(value: ListenerStatus) {
        _status.value = value
        if (value != ListenerStatus.Listening) _closeness.value = 0f
    }

    internal fun setCloseness(value: Float) {
        _closeness.value = value
    }

    internal fun setPeers(value: List<String>) {
        _peers.value = value
    }

    internal fun setCalibration(value: PeerLink.CalibrationState?) {
        _calibration.value = value
    }
}
