// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.ui

import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.input.KeyboardType
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.link.Calibration
import io.github.serifdrms.heyclaude.link.LinkCodec
import io.github.serifdrms.heyclaude.service.ListenerService
import io.github.serifdrms.heyclaude.service.ListenerState
import io.github.serifdrms.heyclaude.settings.AppSettings
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** Pairs any number of phones and laptops, so that only the closest one answers. */
@Composable
internal fun DevicesCard(settings: AppSettings) {
    var on by remember { mutableStateOf(settings.linkOn) }
    var paired by remember { mutableStateOf(settings.linkKey != null) }

    SectionCard(title = stringResource(R.string.link_title)) {
        SwitchRow(stringResource(R.string.link_toggle), stringResource(R.string.link_desc), on) {
            on = it
            settings.linkOn = it
        }
        if (!on) return@SectionCard
        if (paired) {
            Paired(settings.linkCode)
            OutlinedButton(onClick = {
                settings.setLink(null, null)
                paired = false
            }) { Text(stringResource(R.string.link_leave)) }
        } else {
            CodeEntry { code, key ->
                settings.setLink(code, key)
                paired = true
            }
        }
    }
}

@Composable
private fun CodeEntry(onCode: (String, ByteArray) -> Unit) {
    var code by remember { mutableStateOf("") }
    // Making the key from the code takes a moment.
    LaunchedEffect(code) {
        if (code.length == LinkCodec.CODE_DIGITS) onCode(code, withContext(Dispatchers.Default) { LinkCodec.keyFrom(code) })
    }
    OutlinedTextField(
        value = code,
        onValueChange = { typed -> code = typed.filter(Char::isDigit).take(LinkCodec.CODE_DIGITS) },
        label = { Text(stringResource(R.string.link_code)) },
        singleLine = true,
        keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Number),
        modifier = Modifier.fillMaxWidth(),
    )
    OutlinedButton(onClick = { code = LinkCodec.newCode() }) { Text(stringResource(R.string.link_new)) }
}

@Composable
private fun Paired(code: String?) {
    val peers by ListenerState.peers.collectAsStateWithLifecycle()
    val calibration by ListenerState.calibration.collectAsStateWithLifecycle()

    if (code != null) {
        Text(code.chunked(4).joinToString(" "), style = MaterialTheme.typography.headlineSmall)
        Note(stringResource(R.string.link_code_desc))
    } else {
        Note(stringResource(R.string.link_code_elsewhere))
    }
    Text(
        if (peers.isEmpty()) stringResource(R.string.link_searching)
        else stringResource(R.string.link_connected, peers.joinToString()),
    )

    val state = calibration
    val busy = state != null && !state.done
    val view = LocalView.current
    DisposableEffect(busy) {
        view.keepScreenOn = busy
        onDispose { view.keepScreenOn = false }
    }
    when {
        state == null -> Note(stringResource(R.string.calibrate_why))
        state.done -> Text(stringResource(R.string.calibrate_done))
        else -> {
            Text(stringResource(R.string.calibrate_say, Calibration.TIMES, state.count))
            if (state.missing.isNotEmpty()) Note(stringResource(R.string.calibrate_missing, state.missing.joinToString()))
        }
    }
    if (busy) {
        OutlinedButton(onClick = ListenerService::stopCalibration) { Text(stringResource(R.string.cancel)) }
    } else {
        FilledTonalButton(onClick = ListenerService::calibrate, enabled = peers.isNotEmpty()) {
            Text(stringResource(R.string.calibrate))
        }
    }
}
