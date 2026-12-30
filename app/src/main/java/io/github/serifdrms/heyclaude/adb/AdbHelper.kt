// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.annotation.SuppressLint
import android.content.Context
import android.os.Looper
import io.github.serifdrms.heyclaude.handover.ClaudeMicFeed
import io.github.serifdrms.heyclaude.handover.Pcm
import io.github.serifdrms.heyclaude.handover.PlaybackTap
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.lang.reflect.InvocationTargetException
import java.net.Socket
import kotlin.system.exitProcess

/**
 * A process that [AdbBridge] starts over wireless debugging, so it has the
 * shell user's audio rights. It connects back to the app, reads one recorded sentence, feeds it
 * into Claude's microphone and presses the assistant key.
 *
 * The sentence comes over a local socket because a process started this way has no usable input.
 */
@SuppressLint("PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi")
object AdbHelper {

    const val PLAYBACK = "playback"
    const val STAY = "stay"
    const val BUTTON = "button"
    private const val MAX_BYTES = 20_000_000
    private const val LONGEST_MS = 45_000L

    /** Claude opens its microphone less than a second after it was started. */
    private const val BUTTON_MS = 3_000L

    @JvmStatic
    fun main(args: Array<String>) {
        try {
            allowHiddenApis()
            // The framework context below needs a message loop, and this process has none.
            Looper.prepareMainLooper()
            Socket("127.0.0.1", args[0].toInt()).use {
                when (args.getOrNull(2)) {
                    PLAYBACK -> sendPlayback(it, token = args[1])
                    BUTTON -> sendButton(it, token = args[1])
                    STAY -> stay(it, secret = args[1], app = args[3])
                    else -> serve(it, token = args[1])
                }
            }
        } catch (t: Throwable) {
            println(describe(t))
        }
        System.out.flush()
        exitProcess(0)
    }

    /** Answers with whether the assistant key was pressed, and a report. */
    private fun serve(socket: Socket, token: String) {
        val output = DataOutputStream(socket.getOutputStream())
        // Shows that this is the helper and not another app that found the port.
        output.writeUTF(token)
        output.flush()
        var pressed = false
        val report = try {
            val input = DataInputStream(socket.getInputStream())
            val size = input.readInt()
            require(size in 1..MAX_BYTES) { "bad size $size" }
            val sentence = Pcm.fromBytes(ByteArray(size).also(input::readFully))
            val button = input.readUTF()
            val feed = ClaudeMicFeed(systemContext())
            val first = pass(feed, sentence, button) { pressed = it }
            // Sometimes Claude ends the call by itself just after it began. The next one then usually works.
            if (feed.claudeEnded && feed.waitUntilClosed()) first + "\nClaude ended the call by itself, so it is started again\n" + pass(feed, sentence, button) {}
            else first
        } catch (t: Throwable) {
            describe(t)
        }
        output.writeBoolean(pressed)
        output.write(report.toByteArray())
        output.flush()
    }

    /** Starts Claude with [button], the place of its voice button on the screen, or if that is empty with the assistant key. */
    private fun pass(feed: ClaudeMicFeed, sentence: ShortArray, button: String, onPressed: (Boolean) -> Unit): String {
        val problem = feed.start(sentence)
        // Pressed once the route exists, so Claude opens its microphone straight onto it.
        var how = "\nstarted by the assistant key"
        if (button.isNotEmpty() && ChatButton.isInFront() && run("input tap $button")) {
            onPressed(true)
            how = "\nstarted in the open chat"
            val until = System.currentTimeMillis() + BUTTON_MS
            while (!feed.claudeCame && System.currentTimeMillis() < until) Thread.sleep(50)
            if (!feed.claudeCame) {
                how = "\nthe button in the open chat did nothing, so started by the assistant key"
                run(AdbBridge.ASSIST_KEY)
            }
        } else onPressed(run(AdbBridge.ASSIST_KEY))
        val deadline = System.currentTimeMillis() + LONGEST_MS
        while (feed.isFeeding() && System.currentTimeMillis() < deadline) Thread.sleep(50)
        return (problem ?: feed.fullReport) + how
    }

    private fun run(command: String) = Runtime.getRuntime().exec(command.split(' ').toTypedArray()).waitFor() == 0

    private fun sendButton(socket: Socket, token: String) {
        val output = DataOutputStream(socket.getOutputStream())
        output.writeUTF(token)
        val found = try {
            ChatButton.find()
        } catch (t: Throwable) {
            ChatButton.Found("", describe(t))
        }
        output.writeUTF(found.place)
        output.writeUTF(found.note)
        output.flush()
    }

    /** See [Resident]. Ends when the app is uninstalled. */
    private fun stay(socket: Socket, secret: String, app: String) {
        val installed = { Runtime.getRuntime().exec(arrayOf("pm", "path", app)).inputStream.readBytes().isNotEmpty() }
        Resident.serve(secret, installed) { port ->
            DataOutputStream(socket.getOutputStream()).run { writeUTF(secret); writeInt(port); flush() }
            socket.close()
        }
    }

    /** Sends what the phone plays, until the app hangs up. */
    private fun sendPlayback(socket: Socket, token: String) {
        val output = DataOutputStream(socket.getOutputStream())
        output.writeUTF(token)
        val tap = PlaybackTap(systemContext())
        try {
            tap.start()
        } catch (t: Throwable) {
            tap.stop()
            output.writeUTF(describe(t))
            return
        }
        try {
            output.writeUTF("")
            val sound = ShortArray(640)
            while (true) {
                val count = tap.read(sound)
                if (count < 0) break
                output.write(Pcm.toBytes(sound.copyOf(count)))
            }
        } catch (_: IOException) {
            // The app has enough.
        } finally {
            tap.stop()
        }
    }

    private fun allowHiddenApis() {
        val runtime = Class.forName("dalvik.system.VMRuntime")
        val instance = runtime.getDeclaredMethod("getRuntime").invoke(null)
        runtime.getDeclaredMethod("setHiddenApiExemptions", Array<String>::class.java).invoke(instance, arrayOf("L"))
    }

    /** A Context without an app, the way Android's own shell tools get one. */
    private fun systemContext(): Context {
        val activityThread = Class.forName("android.app.ActivityThread")
        val main = activityThread.getMethod("systemMain").invoke(null)
        return activityThread.getMethod("getSystemContext").invoke(main) as Context
    }

    private fun describe(t: Throwable): String {
        val cause = generateSequence(t) { (it as? InvocationTargetException)?.targetException ?: it.cause }.last()
        return "Helper failed: ${cause.javaClass.simpleName}: ${cause.message} at ${cause.stackTrace.firstOrNull()}"
    }
}
