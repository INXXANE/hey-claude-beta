// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

import org.junit.Assert.assertEquals
import org.junit.Test

class SentLogTest {
    private fun line(event: String) = "12-29 23:09:32.5  $event"

    @Test
    fun hidesTheNamesOfDevices() = assertEquals(
        listOf(
            "Connected to device 1, device 2",
            "Calibration take 1: device 1 58+0, here 49+10, missing [device 2]",
            "This phone answers: device 1 56+0, here 47-10",
            "Voice training shared with device 2",
        ).joinToString("\n", transform = ::line),
        SentLog.clean(
            listOf(
                "Connected to LAPTOP-AB12, Sam's phone",
                "Calibration take 1: LAPTOP-AB12 58+0, here 49+10, missing [Sam's phone]",
                "This phone answers: LAPTOP-AB12 56+0, here 47-10",
                "Voice training shared with Sam's phone",
            ).joinToString("\n", transform = ::line),
        ),
    )

    @Test
    fun knowsANameFromBeforeTheHalfHour() =
        assertEquals("Link: LINK to device 1", SentLog.clean("Link: LINK to Office", line("Connected to Office")))

    @Test
    fun hidesAddresses() = assertEquals(
        line("Link: failed to connect to /(address) (port 5555), (address), (address), (address)"),
        SentLog.clean(line("Link: failed to connect to /192.168.1.20 (port 5555), fe80::1c2:33ff%wlan0, 2001:db8:0:1:2:3:4:5, sam@example.com")),
    )

    @Test
    fun leavesTheRestAsItIs() {
        val log = listOf(
            "Connected to wireless debugging", "Connected to this phone's shell", "Started version 1.0.46", "This phone answers: here 53+10",
            "Passed 1.0 s of speech to Claude (route ready 113 ms)",
        ).joinToString("\n", transform = ::line) + "\n848: mic 48313 src 6 real fx app[] phone[], playing 1/2, mode 0"
        assertEquals(log, SentLog.clean(log))
    }
}
