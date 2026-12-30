// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import androidx.core.app.NotificationCompat
import androidx.core.app.RemoteInput
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.log.EventLog
import java.net.NetworkInterface
import kotlin.concurrent.thread

/**
 * Waits for the user to open "Pair device with pairing code" and then shows a notification to type
 * the code into. The system's window closes, and its code changes, as soon as another app comes to
 * the front, so the code can't be typed into this app itself. A service, because Android stops
 * apps in the background from noticing anything.
 */
class PairingService : Service() {

    private val main = Handler(Looper.getMainLooper())
    private val notifications by lazy { getSystemService(NotificationManager::class.java) }
    private val nsd by lazy { getSystemService(NsdManager::class.java) }
    private var searching = false
    private var pairing = false

    /** Where the pairing window that is open right now can be reached. */
    private var window: Pair<String, Int>? = null
    private val giveUp = Runnable { stopSelf() }

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        try {
            createChannels()
            ServiceCompat.startForeground(this, WAITING_ID, waiting(), ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        } catch (e: RuntimeException) {
            EventLog.add("Can't wait for the pairing code: $e")
            stopSelf()
            return START_NOT_STICKY
        }
        main.removeCallbacks(giveUp)
        main.postDelayed(giveUp, LONGEST_MS)
        if (!searching) {
            searching = true
            nsd.discoverServices(SERVICE, NsdManager.PROTOCOL_DNS_SD, search)
        }
        intent?.let(RemoteInput::getResultsFromIntent)?.getCharSequence(CODE)?.let { pair(it.filter(Char::isDigit).toString()) }
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        main.removeCallbacksAndMessages(null)
        if (searching) runCatching { nsd.stopServiceDiscovery(search) }
        notifications.cancel(CODE_ID)
        super.onDestroy()
    }

    private val search = object : NsdManager.DiscoveryListener {
        override fun onServiceFound(info: NsdServiceInfo) = resolve(info, tries = 5)
        override fun onServiceLost(info: NsdServiceInfo) {
            main.post {
                window = null
                if (!pairing) notifications.cancel(CODE_ID)
            }
        }
        override fun onStartDiscoveryFailed(type: String, error: Int) = EventLog.add("Can't search for the pairing window ($error)")
        override fun onStopDiscoveryFailed(type: String, error: Int) = Unit
        override fun onDiscoveryStarted(type: String) = Unit
        override fun onDiscoveryStopped(type: String) = Unit
    }

    @Suppress("DEPRECATION") // The replacement needs Android 14.
    private fun resolve(info: NsdServiceInfo, tries: Int): Unit = nsd.resolveService(info, object : NsdManager.ResolveListener {
        override fun onServiceResolved(found: NsdServiceInfo) {
            // Another phone on this Wi-Fi could be pairing too.
            val host = found.host?.takeIf { NetworkInterface.getByInetAddress(it) != null }?.hostAddress ?: return
            main.post {
                window = host to found.port
                if (!pairing) askForCode(getString(R.string.pairing_text))
            }
        }

        override fun onResolveFailed(failed: NsdServiceInfo, error: Int) {
            if (tries > 1) main.postDelayed({ resolve(info, tries - 1) }, 400)
        }
    })

    private fun pair(code: String) {
        val (host, port) = window ?: return askForCode(getString(R.string.pairing_window_closed))
        if (code.length != CODE_DIGITS) return askForCode(getString(R.string.pairing_wrong_length))
        if (pairing) return
        pairing = true
        // Android shows a spinner on the reply until the notification is posted again.
        notifications.notify(CODE_ID, builder(CODE_CHANNEL, R.string.pairing_busy).build())
        thread(name = "adb-pair") {
            val problem = AdbBridge.pair(this, host, port, code)
            main.post {
                pairing = false
                if (AdbBridge.state.value == AdbBridge.State.READY || problem == null) {
                    notifications.notify(DONE_ID, builder(CODE_CHANNEL, R.string.pairing_done).setTimeoutAfter(8_000).build())
                    stopSelf()
                } else {
                    askForCode(getString(R.string.pairing_failed))
                }
            }
        }
    }

    private fun askForCode(text: String) {
        val reply = PendingIntent.getForegroundService(
            this, 0, Intent(this, PairingService::class.java),
            // Android puts the typed code into this intent.
            PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
        val action = NotificationCompat.Action.Builder(0, getString(R.string.pairing_enter), reply)
            .addRemoteInput(RemoteInput.Builder(CODE).setLabel(getString(R.string.pairing_code)).build())
            .setAllowGeneratedReplies(false)
            .build()
        notifications.notify(
            CODE_ID,
            builder(CODE_CHANNEL, R.string.pairing_title).setContentText(text)
                .setStyle(NotificationCompat.BigTextStyle().bigText(text)).addAction(action).build(),
        )
    }

    private fun waiting(): Notification = builder(WAITING_CHANNEL, R.string.pairing_waiting)
        .setContentText(getString(R.string.pairing_waiting_text)).setOngoing(true).setSilent(true).build()

    private fun builder(channel: String, title: Int) = NotificationCompat.Builder(this, channel)
        .setSmallIcon(R.drawable.ic_notification).setContentTitle(getString(title))

    private fun createChannels() {
        fun channel(id: String, name: Int, importance: Int) = notifications.createNotificationChannel(
            NotificationChannel(id, getString(name), importance).apply { setShowBadge(false) },
        )
        channel(CODE_CHANNEL, R.string.pairing_channel, NotificationManager.IMPORTANCE_HIGH)
        channel(WAITING_CHANNEL, R.string.pairing_waiting_channel, NotificationManager.IMPORTANCE_LOW)
    }

    companion object {
        private const val SERVICE = "_adb-tls-pairing._tcp"
        private const val CODE_CHANNEL = "adb_pairing"
        private const val WAITING_CHANNEL = "adb_waiting"
        private const val CODE_ID = 4202
        private const val WAITING_ID = 4203
        private const val DONE_ID = 4204
        private const val CODE = "code"
        private const val CODE_DIGITS = 6
        private const val LONGEST_MS = 15 * 60_000L

        /** Must be called while the app is on screen. */
        fun start(context: Context) {
            ContextCompat.startForegroundService(context, Intent(context, PairingService::class.java))
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, PairingService::class.java))
        }
    }
}
