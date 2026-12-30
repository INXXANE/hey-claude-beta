// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.content.Context
import android.os.SystemClock
import android.provider.Settings
import io.github.muntashirakon.adb.AdbPairingRequiredException
import io.github.serifdrms.heyclaude.handover.Pcm
import io.github.serifdrms.heyclaude.log.EventLog
import java.io.BufferedInputStream
import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/**
 * Keeps a connection to this phone's own wireless debugging, which may press the assistant key and
 * feed Claude's microphone; an ordinary app may not. The user pairs once. After that the app
 * connects by itself, also after an update. It leaves a [Resident] behind, which does the same when
 * wireless debugging is off again, until the phone restarts.
 */
object AdbBridge {

    enum class State { UNPAIRED, SWITCHED_OFF, CONNECTING, READY }

    const val ASSIST_KEY = "input keyevent 219"
    const val WIRELESS_DEBUGGING = "adb_wifi_enabled"
    private const val FIND_TIMEOUT_MS = 10_000L
    private const val HELPER_TIMEOUT_MS = 15_000
    private const val RETRY_MS = 600_000L
    private const val RESIDENT = "heyclaude_helper"

    private val _state = MutableStateFlow(State.SWITCHED_OFF)
    val state: StateFlow<State> = _state.asStateFlow()

    private val worker = Executors.newSingleThreadExecutor { Thread(it, "adb-connect") }
    private val waiting = AtomicBoolean()

    /** Makes sure there is a connection, in the background. Cheap when there already is. */
    fun connectSoon(context: Context) {
        val app = context.applicationContext
        if (waiting.getAndSet(true)) return
        worker.execute {
            waiting.set(false)
            connect(app)
        }
    }

    @Synchronized
    private fun connect(app: Context): Boolean {
        if (!AdbCrypto.exists(app)) return become(State.UNPAIRED)
        if (resident(app)?.use { true } == true) return become(State.READY)
        val manager = AdbManager.getInstance(app)
        if (manager.isConnected && !isSwitchedOff(app)) {
            startResident(app)
            return become(State.READY)
        }
        if (isSwitchedOff(app)) return become(State.SWITCHED_OFF)
        _state.value = State.CONNECTING
        return try {
            runCatching { manager.disconnect() }
            val connected = manager.autoConnect(app, FIND_TIMEOUT_MS)
            if (connected) startResident(app)
            become(if (connected) State.READY else State.SWITCHED_OFF)
        } catch (e: AdbPairingRequiredException) {
            become(State.UNPAIRED)
        } catch (e: Exception) {
            EventLog.add("Wireless debugging not reached: ${e.message ?: e}")
            become(State.SWITCHED_OFF)
        }
    }

    private fun notes(app: Context) = app.getSharedPreferences("resident", Context.MODE_PRIVATE)

    private fun resident(app: Context): Socket? {
        val notes = notes(app)
        return Resident.connect(notes.getInt("port", 0).takeIf { it > 0 } ?: return null, notes.getString("secret", null) ?: return null)
    }

    private var triedAt = -RETRY_MS

    /** Needs wireless debugging. Without it everything still works for as long as that is on. */
    private fun startResident(app: Context) {
        val now = SystemClock.elapsedRealtime()
        if (now - triedAt < RETRY_MS) return
        triedAt = now
        val secret = UUID.randomUUID().toString() + UUID.randomUUID()
        try {
            val manager = AdbManager.getInstance(app)
            // One that this app has lost track of. The brackets keep the command from finding itself.
            // Reading a stream that ends without any output fails, so it says something.
            manager.openStream("shell:pkill -f '${RESIDENT.dropLast(1)}[${RESIDENT.last()}]'; echo done").use { it.openInputStream().read() }
            ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
                server.soTimeout = HELPER_TIMEOUT_MS
                val command = "CLASSPATH='${app.applicationInfo.sourceDir}' setsid nohup app_process /system/bin " +
                    "--nice-name=$RESIDENT ${AdbHelper::class.java.name} ${server.localPort} $secret ${AdbHelper.STAY} " +
                    "${app.packageName} </dev/null >/dev/null 2>&1 & sleep 1"
                manager.openStream("shell:$command").use {
                    server.accept().use { socket ->
                        socket.soTimeout = HELPER_TIMEOUT_MS
                        val input = DataInputStream(socket.getInputStream())
                        if (input.readUTF() != secret) throw IOException("another app answered")
                        notes(app).edit().putString("secret", secret).putInt("port", input.readInt()).apply()
                    }
                }
            }
            EventLog.add("The helper runs. It doesn't need Wi-Fi until the phone restarts")
        } catch (e: Exception) {
            EventLog.add("The helper that works without Wi-Fi didn't start: $e")
        }
    }

    /** Runs a command as the shell user, with or without wireless debugging. */
    private fun shell(app: Context, command: String): Running {
        resident(app)?.let { return Resident.run(it, command) }
        val stream = AdbManager.getInstance(app).openStream("shell:$command")
        return Running(stream.openInputStream(), stream)
    }

    private fun become(new: State): Boolean {
        if (reported != new) EventLog.add(
            when (new) {
                State.UNPAIRED -> "Not paired with wireless debugging"
                State.READY -> "Connected to this phone's shell"
                else -> "Wireless debugging is off"
            },
        )
        reported = new
        _state.value = new
        return new == State.READY
    }

    private var reported: State? = null

    private fun isSwitchedOff(app: Context): Boolean =
        runCatching { Settings.Global.getInt(app.contentResolver, WIRELESS_DEBUGGING, 1) == 0 }.getOrDefault(false)

    /** Returns null when paired and connected, or what went wrong. Blocks. */
    @Synchronized
    fun pair(context: Context, host: String, port: Int, code: String): String? {
        val app = context.applicationContext
        try {
            AdbManager.getInstance(app).pair(host, port, code)
        } catch (e: Exception) {
            EventLog.add("Pairing failed: $e")
            return e.message ?: e.toString()
        }
        EventLog.add("Paired with wireless debugging")
        return if (connect(app)) null else "Paired, but not connected"
    }

    /** Presses the assistant key, which opens Claude's voice overlay. Blocks. */
    fun openClaude(context: Context, button: String = ""): Boolean {
        val app = context.applicationContext
        repeat(2) {
            try {
                val output = shell(app, if (button.isEmpty()) ASSIST_KEY else "if ${ChatButton.IN_FRONT}; then input tap $button; else $ASSIST_KEY; fi").use { it.output.readBytes().decodeToString().trim() }
                if (output.isEmpty()) return true
                EventLog.add("Assistant key: $output")
            } catch (e: Exception) {
                EventLog.add("Assistant key: $e")
            }
            // The connection may have been lost without anyone noticing yet.
            if (!connect(app)) return false
        }
        return false
    }

    /** Opens Claude and passes [sentence] silently into its microphone. Blocks until that's done. */
    fun openClaude(context: Context, sentence: ShortArray, button: String): Boolean {
        val app = context.applicationContext
        val opened = try {
            if (!connect(app)) return false
            passSentence(app, sentence, button)
        } catch (e: Exception) {
            EventLog.add("Sentence not passed on: $e")
            false
        }
        return opened || openClaude(app)
    }

    /** Returns whether the helper has opened Claude. */
    private fun passSentence(app: Context, sentence: ShortArray, button: String): Boolean = withHelper(app, "") { socket, input ->
        val bytes = Pcm.toBytes(sentence)
        DataOutputStream(socket.getOutputStream()).apply { writeInt(bytes.size); write(bytes); writeUTF(button); flush() }
        // Claude may take long to connect, and the sentence can be long too.
        socket.soTimeout = 0
        val opened = input.readBoolean()
        EventLog.add(input.readBytes().decodeToString().trim())
        opened
    }

    /** Where the button is that starts voice mode in the chat that is open in Claude, as "x y", or empty. Blocks. */
    fun findChatButton(context: Context): String = try {
        withHelper(context.applicationContext, AdbHelper.BUTTON) { _, input ->
            val place = input.readUTF()
            input.readUTF().ifEmpty { null }?.let(EventLog::add)
            place
        }
    } catch (e: Exception) {
        EventLog.add("Claude's screen can't be read: $e")
        ""
    }

    /** Calls [use] with a copy of what this phone plays: 16 kHz, mono, 16 bit. Closing the socket ends it. Blocks. */
    fun listenToPlayback(context: Context, use: (Closeable, DataInputStream) -> Unit) =
        withHelper(context.applicationContext, AdbHelper.PLAYBACK) { socket, input ->
            val problem = input.readUTF()
            if (problem.isNotEmpty()) throw IOException(problem)
            use(socket, input)
        }

    private fun <T> withHelper(app: Context, task: String, use: (Socket, DataInputStream) -> T): T {
        val token = UUID.randomUUID().toString()
        ServerSocket(0, 1, InetAddress.getByName("127.0.0.1")).use { server ->
            server.soTimeout = HELPER_TIMEOUT_MS
            val command = "CLASSPATH='${app.applicationInfo.sourceDir}' app_process /system/bin " +
                "${AdbHelper::class.java.name} ${server.localPort} $token $task"
            shell(app, command).use { stream ->
                val client = try {
                    server.accept()
                } catch (e: SocketTimeoutException) {
                    throw IOException("the helper didn't start. ${outputOf(stream)}")
                }
                client.use { socket ->
                    val input = DataInputStream(BufferedInputStream(socket.getInputStream()))
                    socket.soTimeout = HELPER_TIMEOUT_MS
                    if (input.readUTF() != token) throw IOException("another app answered instead of the helper")
                    return use(socket, input)
                }
            }
        }
    }

    /** What a command that went wrong has printed, without waiting for one that hangs. */
    private fun outputOf(stream: Running): String {
        var output = ""
        thread { runCatching { output = stream.output.readBytes().decodeToString().trim() } }.join(1_000)
        return output
    }
}
