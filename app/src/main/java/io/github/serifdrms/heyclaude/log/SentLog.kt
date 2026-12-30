// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

/** Makes the log fit for sending: without the names and addresses of the user's devices. */
object SentLog {
    /** The names are looked for in [all] of the log, because [part] may mention one without the line that tells it's a name. */
    fun clean(part: String, all: String = part): String {
        val names = (names(part) + names(all)).distinct()
        // The longest first, for one can be part of another.
        val numbers = names.withIndex().sortedByDescending { it.value.length }
        return part.lines().joinToString("\n") { line ->
            var text = line
            for ((i, name) in numbers) {
                text = Regex("(?<![\\p{L}\\d])" + Regex.escape(name) + "(?![\\p{L}\\d])").replace(text, "device ${i + 1}")
            }
            text.replace(MAIL, "(address)").replace(IPV4, "(address)").replace(LONG_ADDRESS, "(address)").replace(SHORT_ADDRESS, "(address)")
        }
    }

    private fun names(log: String): List<String> = log.lines().flatMap { line ->
        val event = line.replace(STAMP, "")
        val listed = LISTS.mapNotNull { it.find(event)?.groupValues?.get(1) }.flatMap { it.split(", ") }
        val measured = MEASURED.find(event)?.groupValues?.get(1).orEmpty().split(", ").mapNotNull { LEVEL.find(it)?.groupValues?.get(1) }
        listed + measured
    }.map { it.trim() }.filter { it.isNotEmpty() && it !in OURS }

    private val STAMP = Regex("""^\d\d-\d\d \d\d:\d\d:\d\d\.\d  """)
    private val LISTS = listOf(
        Regex("""^Connected to (.+)$"""),
        Regex("""^Voice training shared with (.+)$"""),
        Regex(""", missing \[(.+)]$"""),
    )
    private val MEASURED = Regex("""^(?:This phone answers|Another device answers|Calibration take \d+): (.+)$""")
    private val LEVEL = Regex("""^(.+) -?\d+[+-]\d+""")
    private val OURS = setOf("wireless debugging", "this phone's shell", "here", "?")

    private val MAIL = Regex("""[^\s@]+@[^\s@]+\.[^\s@]+""")
    private val IPV4 = Regex("""\b\d{1,3}(?:\.\d{1,3}){3}\b""")
    private val LONG_ADDRESS = Regex("""(?i)\b[0-9a-f]{1,4}(?::[0-9a-f]{0,4}){3,}(?:%\w+)?""")
    private val SHORT_ADDRESS = Regex("""(?i)\b[0-9a-f]{0,4}::[0-9a-f:]*(?:%\w+)?""")
}
