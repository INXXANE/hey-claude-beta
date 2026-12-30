// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.ui

import android.Manifest
import android.annotation.SuppressLint
import android.content.ActivityNotFoundException
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import android.os.PowerManager
import android.provider.Settings
import android.text.format.DateFormat
import android.widget.Toast
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.core.net.toUri
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.serifdrms.heyclaude.BuildConfig
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.adb.AdbBridge
import io.github.serifdrms.heyclaude.adb.PairingService
import io.github.serifdrms.heyclaude.service.ErrorReason
import io.github.serifdrms.heyclaude.service.ListenerService
import io.github.serifdrms.heyclaude.service.ListenerState
import io.github.serifdrms.heyclaude.service.ListenerStatus
import io.github.serifdrms.heyclaude.settings.AppSettings
import io.github.serifdrms.heyclaude.settings.VoiceStore
import io.github.serifdrms.heyclaude.training.TrainingState
import io.github.serifdrms.heyclaude.training.VoiceTrainer
import io.github.serifdrms.heyclaude.update.UpdateReceiver
import io.github.serifdrms.heyclaude.update.Updater
import java.util.Date
import kotlin.concurrent.thread
import kotlin.math.roundToInt

private const val CLAUDE = "com.anthropic.claude"

private data class SetupState(
    val microphone: Boolean,
    val notifications: Boolean,
    val overlay: Boolean,
    val battery: Boolean,
    val claudeInstalled: Boolean,
)

private fun readSetup(context: Context): SetupState {
    fun granted(permission: String) = context.checkSelfPermission(permission) == PackageManager.PERMISSION_GRANTED
    return SetupState(
        microphone = granted(Manifest.permission.RECORD_AUDIO),
        notifications = Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU || granted(Manifest.permission.POST_NOTIFICATIONS),
        overlay = Settings.canDrawOverlays(context),
        battery = context.getSystemService(PowerManager::class.java).isIgnoringBatteryOptimizations(context.packageName),
        claudeInstalled = runCatching { context.packageManager.getPackageInfo(CLAUDE, 0) }.isSuccess,
    )
}

private fun Context.open(intent: Intent) {
    try {
        // As its own task, or opening Hey Claude again would show the settings page instead of the app.
        startActivity(intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    } catch (e: ActivityNotFoundException) {
        Toast.makeText(this, R.string.cannot_open, Toast.LENGTH_LONG).show()
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun HomeScreen(onLogs: () -> Unit) {
    val context = LocalContext.current
    val settings = remember { AppSettings(context) }
    val status by ListenerState.status.collectAsStateWithLifecycle()
    val training by VoiceTrainer.state.collectAsStateWithLifecycle()
    val debugging by AdbBridge.state.collectAsStateWithLifecycle()

    var resumed by remember { mutableStateOf(false) }
    var setup by remember { mutableStateOf(readSetup(context)) }
    LifecycleResumeEffect(Unit) {
        setup = readSetup(context)
        AdbBridge.connectSoon(context)
        if (status == ListenerStatus.PausedLocked) ListenerService.recheck(context)
        resumed = true
        onPauseOrDispose {
            resumed = false
            // Leaving the app ends a recording session, so the microphone never stays on unnoticed.
            VoiceTrainer.cancel()
        }
    }

    // The pairing notification then comes by itself as soon as the user opens the code.
    LaunchedEffect(resumed, debugging, setup.notifications) {
        if (resumed && setup.notifications && debugging == AdbBridge.State.UNPAIRED) PairingService.start(context)
        if (debugging == AdbBridge.State.READY) PairingService.stop(context)
    }

    val usbDebugging = remember(resumed, debugging) {
        runCatching { Settings.Global.getInt(context.contentResolver, Settings.Global.ADB_ENABLED, 1) != 0 }.getOrDefault(true)
    }

    LaunchedEffect(resumed) { if (resumed) UpdateReceiver.opened(context) }

    // Comes back by itself after an update, a restart or voice training.
    val canListen = setup.microphone && debugging == AdbBridge.State.READY && !training.isRunning()
    LaunchedEffect(resumed, canListen) {
        if (resumed && canListen && settings.listening && status == ListenerStatus.Stopped) ListenerService.start(context)
    }

    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { setup = readSetup(context) }

    Scaffold(
        topBar = {
            TopAppBar(
                title = { Text(stringResource(R.string.app_name)) },
                actions = { TextButton(onClick = onLogs) { Text(stringResource(R.string.logs_title)) } },
            )
        },
    ) { padding ->
        Column(
            modifier = Modifier.fillMaxSize().padding(padding).verticalScroll(rememberScrollState())
                .padding(horizontal = 16.dp, vertical = 8.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            StatusCard(
                status = status,
                canStart = canListen,
                training = training.isRunning(),
                onStart = { ListenerService.start(context) },
                onResume = { ListenerService.resume(context) },
                onStop = {
                    settings.listening = false
                    ListenerService.stop(context)
                },
            )
            if (debugging != AdbBridge.State.READY) DebuggingCard(debugging, setup.notifications)
            else if (!usbDebugging) UsbDebuggingCard()
            SetupCard(setup, permission::launch)
            VoiceTrainingCard(training, setup.microphone)
            OpeningCard(settings, debugging == AdbBridge.State.READY)
            DevicesCard(settings)
            TuningCard(settings)
            UpdateCard()
            Note(stringResource(R.string.footer_privacy))
            Note(stringResource(R.string.footer_unofficial))
            Spacer(Modifier.height(16.dp))
        }
    }
}

@Composable
private fun StatusCard(
    status: ListenerStatus,
    canStart: Boolean,
    training: Boolean,
    onStart: () -> Unit,
    onResume: () -> Unit,
    onStop: () -> Unit,
) {
    val context = LocalContext.current
    val text = when (status) {
        ListenerStatus.Stopped -> stringResource(R.string.status_stopped)
        ListenerStatus.Listening -> stringResource(R.string.status_listening)
        ListenerStatus.Recording -> stringResource(R.string.status_recording)
        ListenerStatus.PausedLocked -> stringResource(R.string.status_paused_locked)
        ListenerStatus.PausedOpening -> stringResource(R.string.status_opening)
        ListenerStatus.PausedMicBusy -> stringResource(R.string.status_paused_mic_busy)
        is ListenerStatus.PausedByUser ->
            stringResource(R.string.status_paused_by_user, DateFormat.getTimeFormat(context).format(Date(status.until)))
        ListenerStatus.NoDebugging -> stringResource(R.string.status_no_debugging)
        is ListenerStatus.Error -> stringResource(
            when (status.reason) {
                ErrorReason.MODELS -> R.string.status_error_models
                ErrorReason.MICROPHONE -> R.string.status_error_mic
                ErrorReason.PERMISSION -> R.string.status_error_permission
            },
        ) + status.detail?.let { "\n$it" }.orEmpty()
    }

    SectionCard(title = stringResource(R.string.status_title)) {
        Text(text, style = MaterialTheme.typography.bodyLarge, fontWeight = FontWeight.SemiBold)
        if (status == ListenerStatus.Listening) {
            val closeness by ListenerState.closeness.collectAsStateWithLifecycle()
            LinearProgressIndicator(progress = { closeness }, modifier = Modifier.fillMaxWidth())
            Note(stringResource(R.string.closeness))
        }
        if (status is ListenerStatus.PausedByUser) {
            Button(onClick = onResume, modifier = Modifier.fillMaxWidth()) { Text(stringResource(R.string.action_resume)) }
        }
        if (status != ListenerStatus.Stopped && status !is ListenerStatus.Error) {
            OutlinedButton(onClick = onStop, modifier = Modifier.fillMaxWidth()) { Text(stringResource(R.string.action_stop)) }
        } else {
            Button(onClick = onStart, enabled = canStart, modifier = Modifier.fillMaxWidth()) {
                Text(stringResource(R.string.action_start))
            }
            if (!canStart) Note(stringResource(if (training) R.string.start_training else R.string.start_needs))
        }
    }
}

/** Shown until the app can open Claude; there is no other way to do that. */
@Composable
private fun DebuggingCard(state: AdbBridge.State, notifications: Boolean) {
    val context = LocalContext.current
    SectionCard(title = stringResource(R.string.debugging_title)) {
        Text(
            stringResource(
                when (state) {
                    AdbBridge.State.CONNECTING -> R.string.debugging_connecting
                    AdbBridge.State.UNPAIRED -> if (notifications) R.string.debugging_pair else R.string.debugging_needs_notifications
                    else -> R.string.debugging_off
                },
            ),
        )
        if (state != AdbBridge.State.CONNECTING) {
            Button(
                onClick = {
                    context.open(
                        Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS)
                            // Scrolls to the switch, on phones that know this.
                            .putExtra(":settings:fragment_args_key", "toggle_adb_wireless"),
                    )
                },
                modifier = Modifier.fillMaxWidth(),
            ) { Text(stringResource(R.string.debugging_open)) }
            Note(stringResource(R.string.debugging_hint))
        }
    }
}

/** Without it Android may end everything that debugging has started, once the Wi-Fi is gone. */
@Composable
private fun UsbDebuggingCard() {
    val context = LocalContext.current
    SectionCard(title = stringResource(R.string.usb_title)) {
        Text(stringResource(R.string.usb_text))
        Button(
            onClick = { context.open(Intent(Settings.ACTION_APPLICATION_DEVELOPMENT_SETTINGS).putExtra(":settings:fragment_args_key", "enable_adb")) },
            modifier = Modifier.fillMaxWidth(),
        ) { Text(stringResource(R.string.debugging_open)) }
    }
}

@SuppressLint("BatteryLife", "InlinedApi") // Listening is what this app is for.
@Composable
private fun SetupCard(setup: SetupState, request: (String) -> Unit) {
    val context = LocalContext.current
    val thisApp = "package:${context.packageName}".toUri()
    val allow = stringResource(R.string.grant)
    SectionCard(title = stringResource(R.string.setup_title)) {
        SetupRow(stringResource(R.string.setup_mic), stringResource(R.string.setup_mic_desc), setup.microphone, allow) {
            request(Manifest.permission.RECORD_AUDIO)
        }
        SetupRow(stringResource(R.string.setup_notifications), stringResource(R.string.setup_notifications_desc), setup.notifications, allow) {
            request(Manifest.permission.POST_NOTIFICATIONS)
        }
        SetupRow(stringResource(R.string.setup_overlay), stringResource(R.string.setup_overlay_desc), setup.overlay, allow) {
            context.open(Intent(Settings.ACTION_MANAGE_OVERLAY_PERMISSION, thisApp))
        }
        SetupRow(stringResource(R.string.setup_battery), stringResource(R.string.setup_battery_desc), setup.battery, allow) {
            context.open(Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS, thisApp))
        }
        SetupRow(
            stringResource(R.string.setup_claude), stringResource(R.string.setup_claude_desc),
            setup.claudeInstalled, stringResource(R.string.open_store),
        ) {
            context.open(Intent(Intent.ACTION_VIEW, "market://details?id=$CLAUDE".toUri()))
        }
    }
}

private fun TrainingState.isRunning() = this is TrainingState.Starting || this is TrainingState.Recording

@Composable
private fun VoiceTrainingCard(state: TrainingState, canTrain: Boolean) {
    val context = LocalContext.current
    val book by VoiceStore.books.collectAsStateWithLifecycle()
    val trained = book.templates.isNotEmpty()

    SectionCard(title = stringResource(R.string.training_title)) {
        when (state) {
            TrainingState.Starting -> Text(stringResource(R.string.training_starting))
            is TrainingState.Recording -> {
                Text(
                    stringResource(R.string.training_say, state.done + 1, VoiceTrainer.TAKES),
                    style = MaterialTheme.typography.titleLarge,
                )
                LinearProgressIndicator(
                    progress = { state.done / VoiceTrainer.TAKES.toFloat() },
                    modifier = Modifier.fillMaxWidth(),
                )
                Note(stringResource(if (state.rejected) R.string.training_rejected else R.string.training_hint))
            }
            TrainingState.Finished -> Text(stringResource(R.string.training_finished))
            TrainingState.Failed -> Text(stringResource(R.string.training_failed))
            TrainingState.Idle -> Text(stringResource(if (trained) R.string.training_done_before else R.string.training_intro))
        }
        if (state.isRunning()) {
            OutlinedButton(onClick = VoiceTrainer::cancel) { Text(stringResource(R.string.cancel)) }
        } else {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                Button(
                    onClick = {
                        // Only one of the two can hold the microphone.
                        ListenerService.stop(context)
                        VoiceTrainer.start(context)
                    },
                    enabled = canTrain,
                ) { Text(stringResource(if (trained) R.string.training_again else R.string.training_start)) }
                if (trained) {
                    OutlinedButton(onClick = {
                        VoiceStore.clear()
                        VoiceTrainer.dismiss()
                    }) { Text(stringResource(R.string.training_delete)) }
                }
            }
            Note(stringResource(R.string.training_share_desc))
        }
    }
}

@Composable
private fun OpeningCard(settings: AppSettings, ready: Boolean) {
    val context = LocalContext.current
    var oneBreath by remember { mutableStateOf(settings.oneBreath) }
    SectionCard(title = stringResource(R.string.opening_title)) {
        SwitchRow(stringResource(R.string.one_breath), stringResource(R.string.one_breath_desc), oneBreath) {
            oneBreath = it
            settings.oneBreath = it
        }
        OutlinedButton(
            onClick = {
                val app = context.applicationContext
                Toast.makeText(app, R.string.test_toast, Toast.LENGTH_LONG).show()
                thread {
                    Thread.sleep(5_000)
                    AdbBridge.openClaude(app)
                }
            },
            enabled = ready,
        ) { Text(stringResource(R.string.test)) }
    }
}

@Composable
private fun TuningCard(settings: AppSettings) {
    var sensitivity by remember { mutableFloatStateOf(settings.sensitivity) }
    SectionCard(title = stringResource(R.string.tuning_title)) {
        Text(stringResource(R.string.sensitivity, (sensitivity * 100).roundToInt()))
        Slider(
            value = sensitivity,
            onValueChange = { sensitivity = it },
            onValueChangeFinished = { settings.sensitivity = sensitivity },
        )
        Note(stringResource(R.string.sensitivity_desc))
    }
}

@Composable
private fun UpdateCard() {
    val context = LocalContext.current
    val state by Updater.state.collectAsStateWithLifecycle()
    SectionCard(title = stringResource(R.string.update_title)) {
        Text(
            when (val s = state) {
                Updater.State.Idle -> stringResource(R.string.update_version, BuildConfig.VERSION_NAME)
                Updater.State.Checking -> stringResource(R.string.update_checking)
                Updater.State.UpToDate -> stringResource(R.string.update_none, BuildConfig.VERSION_NAME)
                is Updater.State.Available -> stringResource(R.string.update_available, s.build.number, BuildConfig.VERSION_NAME)
                is Updater.State.Downloading -> stringResource(R.string.update_downloading, s.build, (s.progress * 100).roundToInt())
                Updater.State.Installing -> stringResource(R.string.update_installing)
                is Updater.State.Failed -> stringResource(R.string.update_failed, s.reason)
            },
        )
        (state as? Updater.State.Available)?.let { s ->
            if (s.build.news.isNotEmpty()) {
                Text(stringResource(R.string.update_news), fontWeight = FontWeight.SemiBold)
                s.build.news.forEach { Text("• $it") }
            }
            Button(onClick = { Updater.install(context) }, modifier = Modifier.fillMaxWidth()) { Text(stringResource(R.string.update_now)) }
        }
        (state as? Updater.State.Downloading)?.let { s ->
            LinearProgressIndicator(progress = { s.progress }, modifier = Modifier.fillMaxWidth())
        }
        FilledTonalButton(
            onClick = Updater::check,
            enabled = state !is Updater.State.Checking && state !is Updater.State.Downloading,
        ) { Text(stringResource(R.string.update_check)) }
    }
}
