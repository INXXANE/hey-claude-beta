// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.update

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageInstaller
import androidx.core.app.NotificationCompat
import androidx.core.content.IntentCompat
import io.github.serifdrms.heyclaude.BuildConfig
import io.github.serifdrms.heyclaude.MainActivity
import io.github.serifdrms.heyclaude.R
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.settings.AppSettings
import java.io.File
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import java.security.MessageDigest
import kotlin.concurrent.thread
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import org.json.JSONArray

/** Looks for a newer build on the public download page, but only when the user asks for it. */
object Updater {

    sealed interface State {
        data object Idle : State
        data object Checking : State
        data object UpToDate : State

        /** Nothing is downloaded until the user wants it. */
        data class Available(val build: Build) : State
        data class Downloading(val build: Int, val progress: Float) : State

        /** Android asks the user whether to install it. */
        data object Installing : State
        data class Failed(val reason: String) : State
    }

    /** A finished build on the download page. */
    class Build(
        val number: Int,
        val url: String,
        val size: Long,
        val sha256: String?,
        /** What has changed since this version, the newest first. */
        val news: List<String> = emptyList(),
    )

    private val _state = MutableStateFlow<State>(State.Idle)
    val state: StateFlow<State> = _state.asStateFlow()

    /** Only looks. */
    fun check() {
        if (_state.value is State.Checking || _state.value is State.Downloading) return
        _state.value = State.Checking
        thread(name = "update") {
            try {
                val newest = newest(open(BuildConfig.UPDATES_URL).use { it.readBytes().decodeToString() }, BuildConfig.BUILD)
                if (newest == null || newest.number <= BuildConfig.BUILD) {
                    EventLog.add("No newer version (newest is ${newest?.number})")
                    _state.value = State.UpToDate
                } else {
                    EventLog.add("There is build ${newest.number}")
                    _state.value = State.Available(newest)
                }
            } catch (e: Exception) {
                fail(e.message ?: e.toString())
            }
        }
    }

    /** Downloads what [check] has found, and has Android ask whether to install it. */
    fun install(context: Context) {
        val build = (_state.value as? State.Available)?.build ?: return
        _state.value = State.Downloading(build.number, 0f)
        val app = context.applicationContext
        thread(name = "update") {
            try {
                EventLog.add("Downloading build ${build.number}")
                val file = File(app.cacheDir, "update.apk")
                download(build, file)
                _state.value = State.Installing
                install(app, file)
            } catch (e: Exception) {
                fail(e.message ?: e.toString())
            }
        }
    }

    /** The answer lists releases of both apps; the phone's are called build-1, build-2 and so on. */
    fun newest(releases: String, since: Int): Build? {
        val list = JSONArray(releases)
        val news = ArrayList<Pair<Int, String>>()
        val best = (0 until list.length()).map(list::getJSONObject).mapNotNull { release ->
            val number = release.getString("tag_name").removePrefix("build-").toIntOrNull() ?: return@mapNotNull null
            if (number > since) release.optString("body").lines().filter { it.startsWith("- ") }.mapTo(news) { number to it.drop(2).trim() }
            val assets = release.getJSONArray("assets")
            (0 until assets.length()).map(assets::getJSONObject).firstOrNull { it.getString("name") == "hey-claude.apk" }?.let {
                Build(
                    number, it.getString("browser_download_url"), it.getLong("size"),
                    it.optString("digest").takeIf { d -> d.startsWith("sha256:") }?.removePrefix("sha256:"),
                )
            }
        }.maxByOrNull { it.number } ?: return null
        val lines = news.filter { it.first <= best.number }.sortedByDescending { it.first }.map { it.second }.distinct().take(12)
        return Build(best.number, best.url, best.size, best.sha256, lines)
    }

    private fun open(url: String) = (URL(url).openConnection() as HttpURLConnection).run {
        connectTimeout = 15_000
        readTimeout = 30_000
        setRequestProperty("User-Agent", "HeyClaude")
        if (responseCode != 200) throw IOException(if (responseCode == 404) "The download page wasn't found." else "GitHub answered $responseCode.")
        inputStream
    }

    private fun download(build: Build, to: File) {
        val hash = MessageDigest.getInstance("SHA-256")
        var done = 0L
        open(build.url).use { input ->
            to.outputStream().use { output ->
                val buffer = ByteArray(64 * 1024)
                while (true) {
                    val n = input.read(buffer)
                    if (n < 0) break
                    output.write(buffer, 0, n)
                    hash.update(buffer, 0, n)
                    done += n
                    _state.value = State.Downloading(build.number, done.toFloat() / build.size)
                }
            }
        }
        val actual = hash.digest().joinToString("") { "%02x".format(it) }
        if (done != build.size || build.sha256 != null && build.sha256 != actual) throw IOException("The download was damaged.")
    }

    /** Android itself refuses anything that isn't signed with this app's own key. */
    private fun install(app: Context, file: File) {
        val installer = app.packageManager.packageInstaller
        val params = PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL)
            .apply { setAppPackageName(app.packageName) }
        installer.openSession(installer.createSession(params)).use { session ->
            session.openWrite("app", 0, file.length()).use { out ->
                file.inputStream().use { it.copyTo(out) }
                session.fsync(out)
            }
            val result = PendingIntent.getBroadcast(
                app, 0, Intent(app, UpdateReceiver::class.java),
                // Android puts the result into this intent.
                PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
            )
            session.commit(result.intentSender)
        }
        file.delete()
    }

    internal fun fail(reason: String) {
        EventLog.add("Update: $reason")
        _state.value = State.Failed(reason)
    }

    internal fun cancelled() {
        _state.value = State.Idle
    }
}

/** Hears from Android how installing an update goes, and when it's done. */
class UpdateReceiver : BroadcastReceiver() {

    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action == Intent.ACTION_MY_PACKAGE_REPLACED) return onUpdated(context)
        when (val status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE)) {
            PackageInstaller.STATUS_PENDING_USER_ACTION ->
                IntentCompat.getParcelableExtra(intent, Intent.EXTRA_INTENT, Intent::class.java)
                    ?.let { context.startActivity(it.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) }
            PackageInstaller.STATUS_SUCCESS -> Unit
            PackageInstaller.STATUS_FAILURE_ABORTED -> Updater.cancelled()
            else -> Updater.fail(intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE) ?: "Android refused it ($status).")
        }
    }

    /** Android lets an app use the microphone again only after the user has opened it. */
    private fun onUpdated(context: Context) {
        EventLog.add("Updated")
        if (!AppSettings(context).listening) return
        val notifications = context.getSystemService(NotificationManager::class.java)
        notifications.createNotificationChannel(
            NotificationChannel(CHANNEL, context.getString(R.string.update_channel), NotificationManager.IMPORTANCE_HIGH),
        )
        val open = PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), PendingIntent.FLAG_IMMUTABLE)
        notifications.notify(
            NOTIFICATION_ID,
            NotificationCompat.Builder(context, CHANNEL)
                .setSmallIcon(R.drawable.ic_notification)
                .setContentTitle(context.getString(R.string.update_done))
                .setContentText(context.getString(R.string.update_done_text))
                .setContentIntent(open)
                .setAutoCancel(true)
                .build(),
        )
    }

    companion object {
        private const val CHANNEL = "updates"
        private const val NOTIFICATION_ID = 4205

        /** The app is open, so nothing has to ask for that any more. */
        fun opened(context: Context) = context.getSystemService(NotificationManager::class.java).cancel(NOTIFICATION_ID)
    }
}
