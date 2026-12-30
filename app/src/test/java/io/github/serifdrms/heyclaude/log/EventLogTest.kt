// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

import java.time.LocalDateTime
import org.junit.Assert.assertEquals
import org.junit.Test

class EventLogTest {

    @Test
    fun givesOnlyTheLinesSinceThen() {
        val lines = listOf("12-29 17:10:00.0  Old", "710: more of the old", "12-29 17:30:00.4  New", "117: mic off", "12-29 17:45:00.0  Newer")
        assertEquals(lines.drop(2).joinToString("\n"), EventLog.since(lines, LocalDateTime.of(2026, 12, 29, 17, 30)))
        assertEquals("", EventLog.since(lines, LocalDateTime.of(2026, 12, 29, 18, 0)))
        assertEquals("", EventLog.since(emptyList(), LocalDateTime.of(2026, 12, 29, 18, 0)))
    }

    @Test
    fun goesOnOverNewYear() {
        val lines = listOf("12-31 23:20:00.0  Old", "12-31 23:50:00.0  Last year", "01-01 00:05:00.0  This year")
        assertEquals(lines.drop(1).joinToString("\n"), EventLog.since(lines, LocalDateTime.of(2026, 12, 31, 23, 40)))
        assertEquals(lines.last(), EventLog.since(lines, LocalDateTime.of(2027, 1, 1, 0, 1)))
    }
}
