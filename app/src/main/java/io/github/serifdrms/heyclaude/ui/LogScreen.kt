// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.ui

import android.content.ClipData
import android.content.ClipboardManager
import android.os.Build
import android.widget.Toast
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.unit.dp
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.serifdrms.heyclaude.BuildConfig
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.log.LogRelay
import io.github.serifdrms.heyclaude.log.SentLog
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun LogScreen(onBack: () -> Unit) {
    BackHandler(onBack = onBack)
    val context = LocalContext.current
    val log by EventLog.text.collectAsStateWithLifecycle()
    // The newest first, because that's what one comes here for.
    val lines = remember(log) { log.lines().asReversed() }

    val scope = rememberCoroutineScope()
    /** The part of the log to send, while the user is asked what went wrong. */
    var asking by remember { mutableStateOf<String?>(null) }
    var why by remember { mutableStateOf("") }
    var sending by remember { mutableStateOf(false) }
    var result by remember { mutableStateOf<String?>(null) }

    fun copy(text: String = log) {
        context.getSystemService(ClipboardManager::class.java).setPrimaryClip(ClipData.newPlainText(context.getString(R.string.logs_subject), text))
        // From Android 13 the system shows this itself.
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU) Toast.makeText(context, R.string.logs_copied, Toast.LENGTH_SHORT).show()
    }

    fun send(description: String, recent: String) {
        sending = true
        result = null
        scope.launch {
            result = try {
                val number = withContext(Dispatchers.IO) { LogRelay().send(BuildConfig.VERSION_NAME, description, SentLog.clean(recent, log)) }
                why = ""
                context.getString(R.string.logs_sent, number)
            } catch (e: LogRelay.TooMany) {
                context.getString(R.string.logs_too_many)
            } catch (e: Exception) {
                context.getString(R.string.logs_not_sent, e.message ?: e.toString())
            }
            sending = false
        }
    }

    asking?.let { recent ->
        AlertDialog(
            onDismissRequest = { asking = null },
            title = { Text(stringResource(R.string.why_title)) },
            text = {
                OutlinedTextField(
                    why, { why = it.take(LogRelay.LONGEST_WHY) },
                    label = { Text(stringResource(R.string.why_label)) },
                    supportingText = { Text(stringResource(R.string.why_desc)) },
                    minLines = 3,
                    maxLines = 6,
                )
            },
            confirmButton = {
                Button(
                    onClick = {
                        asking = null
                        send(why, recent)
                    },
                    enabled = why.isNotBlank(),
                ) { Text(stringResource(R.string.logs_send)) }
            },
            dismissButton = { TextButton(onClick = { asking = null }) { Text(stringResource(R.string.cancel)) } },
        )
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(stringResource(R.string.logs_title)) },
                actions = { TextButton(onClick = onBack) { Text(stringResource(R.string.back)) } },
            )
        },
    ) { padding ->
        Column(
            Modifier.fillMaxSize().padding(padding).padding(horizontal = 16.dp),
            verticalArrangement = Arrangement.spacedBy(8.dp),
        ) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                if (LogRelay.there) Button(onClick = {
                    val recent = EventLog.recent()
                    if (recent.isEmpty()) result = context.getString(R.string.logs_nothing) else asking = recent
                }, enabled = !sending) { Text(stringResource(R.string.logs_send)) }
                FilledTonalButton(onClick = { copy() }) { Text(stringResource(R.string.logs_copy)) }
                OutlinedButton(onClick = EventLog::clear) { Text(stringResource(R.string.logs_clear)) }
            }
            result?.let { Text(it) }
            Note(stringResource(R.string.logs_desc))
            SelectionContainer(Modifier.fillMaxWidth().weight(1f)) {
                LazyColumn {
                    items(lines) { Text(it, style = MaterialTheme.typography.bodySmall, fontFamily = FontFamily.Monospace) }
                }
            }
        }
    }
}
