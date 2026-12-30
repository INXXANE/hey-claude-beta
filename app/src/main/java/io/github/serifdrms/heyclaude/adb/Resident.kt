// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import java.io.Closeable
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.IOException
import java.io.InputStream
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import kotlin.concurrent.thread

/** A command that runs as the shell user. Closing it ends the command. */
class Running(val output: InputStream, private val connection: Closeable) : Closeable {
    override fun close() = connection.close()
}

/**
 * Wireless debugging ends with the Wi-Fi. This is a process of the shell user that was started through
 * it and stays behind until the phone restarts, so that the app also works on mobile data.
 *
 * It can be reached only from this phone, and only by whoever knows the secret that the app made up for
 * it. Both sides prove that they know it before anything else happens. An open debugging port
 * would do the same job, but on every network that the phone joins.
 */
object Resident {
    private const val HANDSHAKE_MS = 5_000
    private const val LOOK_AROUND_MS = 3_600_000
    private val local: InetAddress get() = InetAddress.getByName("127.0.0.1")

    // region in the app

    /** Null if there is none at [port] that knows [secret]. */
    fun connect(port: Int, secret: String): Socket? {
        val socket = Socket()
        try {
            socket.connect(InetSocketAddress(local, port), HANDSHAKE_MS)
            socket.soTimeout = HANDSHAKE_MS
            val input = DataInputStream(socket.getInputStream())
            val output = DataOutputStream(socket.getOutputStream())
            val theirs = ByteArray(16).also(input::readFully)
            val mine = random()
            output.write(mine)
            output.write(proof(secret, "app", theirs, mine))
            val answer = ByteArray(32).also(input::readFully)
            if (!MessageDigest.isEqual(answer, proof(secret, "helper", theirs, mine))) throw IOException("wrong answer")
            return socket
        } catch (e: IOException) {
            runCatching { socket.close() }
            return null
        }
    }

    /** Starts [command] on a connection from [connect]. */
    fun run(socket: Socket, command: String): Running {
        DataOutputStream(socket.getOutputStream()).writeUTF(command)
        socket.soTimeout = 0
        return Running(socket.getInputStream(), socket)
    }

    // endregion
    // region in the process that stays

    /** Tells [ready] its port and then serves until [wanted] says no, which it asks once an hour. */
    fun serve(secret: String, wanted: () -> Boolean, ready: (Int) -> Unit) {
        ServerSocket(0, 8, local).use { server ->
            server.soTimeout = LOOK_AROUND_MS
            ready(server.localPort)
            while (true) {
                val socket = try {
                    server.accept()
                } catch (_: SocketTimeoutException) {
                    if (wanted()) continue else return
                }
                thread { runCatching { socket.use { answer(it, secret) } } }
            }
        }
    }

    private fun answer(socket: Socket, secret: String) {
        socket.soTimeout = HANDSHAKE_MS
        val input = DataInputStream(socket.getInputStream())
        val output = DataOutputStream(socket.getOutputStream())
        val mine = random()
        output.write(mine)
        val theirs = ByteArray(16).also(input::readFully)
        val answer = ByteArray(32).also(input::readFully)
        if (!MessageDigest.isEqual(answer, proof(secret, "app", mine, theirs))) return
        output.write(proof(secret, "helper", mine, theirs))
        val command = input.readUTF()
        socket.soTimeout = 0
        val process = ProcessBuilder("sh", "-c", command).redirectErrorStream(true).start()
        thread {
            runCatching { while (input.read() >= 0) Unit }
            process.destroy()
        }
        process.outputStream.close()
        process.inputStream.copyTo(output)
        process.waitFor()
    }

    // endregion

    private fun random() = ByteArray(16).also { SecureRandom().nextBytes(it) }

    private fun proof(secret: String, side: String, helpers: ByteArray, apps: ByteArray): ByteArray =
        Mac.getInstance("HmacSHA256").run {
            init(SecretKeySpec(secret.toByteArray(), "HmacSHA256"))
            update("1 $side".toByteArray())
            update(helpers)
            doFinal(apps)
        }
}
