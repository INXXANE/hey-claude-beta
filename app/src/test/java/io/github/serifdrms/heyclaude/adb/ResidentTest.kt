// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import java.io.File
import java.net.InetAddress
import java.net.Socket
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import kotlin.concurrent.thread
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ResidentTest {
    private val port: Int = LinkedBlockingQueue<Int>().let { found ->
        thread(isDaemon = true) { Resident.serve("secret", { true }) { found.add(it) } }
        found.poll(5, TimeUnit.SECONDS)!!
    }

    @Test
    fun `runs commands for the app`() = repeat(3) {
        val socket = Resident.connect(port, "secret")
        assertNotNull(socket)
        val said = Resident.run(socket!!, "echo one; echo two >&2").use { it.output.readBytes().decodeToString() }
        assertEquals("one\ntwo\n", said)
    }

    @Test
    fun `answers nobody else`() {
        assertNull(Resident.connect(port, "guess"))
        Socket(InetAddress.getByName("127.0.0.1"), port).use { socket ->
            socket.soTimeout = 7_000
            // 16 random bytes and then nothing, whatever is sent.
            socket.getOutputStream().write(ByteArray(48) + byteArrayOf(0, 2) + "id".toByteArray())
            assertTrue(runCatching { socket.getInputStream().readBytes().size }.getOrDefault(16) == 16)
        }
        assertNotNull(Resident.connect(port, "secret"))
    }

    @Test
    fun `hanging up ends a command`() {
        val socket = Resident.connect(port, "secret")!!
        val running = Resident.run(socket, "echo $$; exec sleep 60")
        val pid = running.output.bufferedReader().readLine()
        val process = File("/proc/$pid")
        assertTrue(process.exists())
        running.close()
        repeat(50) { if (process.exists()) Thread.sleep(100) }
        assertFalse(process.exists())
    }
}
