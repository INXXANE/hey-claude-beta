// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import kotlin.concurrent.thread
import org.json.JSONObject
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

class LogRelayTest {
    @Volatile private var status = 201
    @Volatile private var got = ""
    private val server = ServerSocket(0, 5, InetAddress.getLoopbackAddress())

    init {
        thread(isDaemon = true) {
            while (!server.isClosed) runCatching {
                server.accept().use { socket ->
                    val input = socket.getInputStream()
                    val head = StringBuilder()
                    while (!head.endsWith("\r\n\r\n")) head.append(input.read().toChar())
                    val length = Regex("(?i)content-length: (\\d+)").find(head)!!.groupValues[1].toInt()
                    got = input.readNBytes(length).decodeToString()
                    socket.getOutputStream().write("HTTP/1.1 $status x\r\nContent-Length: 2\r\nConnection: close\r\n\r\n12".toByteArray())
                }
            }
        }
    }

    private val relay = LogRelay("http://127.0.0.1:${server.localPort}/")

    @After
    fun stop() = server.close()

    @Test
    fun sendsTheLog() {
        assertEquals("12", relay.send("1.0.47", "It missed me", "one\ntwo \"é\""))
        val sent = JSONObject(got)
        assertEquals("phone", sent.getString("app"))
        assertEquals("It missed me", sent.getString("why"))
        assertEquals("1.0.47", sent.getString("version"))
        assertEquals("one\ntwo \"é\"", sent.getString("log"))
    }

    @Test
    fun saysWhenItIsNotTaken() {
        status = 429
        assertThrows(LogRelay.TooMany::class.java) { relay.send("1.0.47", "", "one") }
        status = 502
        assertThrows(IOException::class.java) { relay.send("1.0.47", "", "one") }
    }

    @Test
    fun aLongLogKeepsItsEnd() {
        val text = LogRelay.shorten((1..10_000).joinToString("\n") { "line $it" })
        assertTrue(text.length <= 60_000)
        assertTrue(text.endsWith("line 10000"))
        assertTrue(Regex("""^\(the beginning is left out\)\nline \d+\n""").containsMatchIn(text))
    }
}
