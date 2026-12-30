// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

import android.content.Context
import android.util.Log
import java.io.File
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** What the app did and when, for finding out why something went wrong. Never what was said. */
object EventLog {

    private const val MAX_LINES = 600
    private val time = DateTimeFormatter.ofPattern("MM-dd HH:mm:ss.S")

    private var file: File? = null
    private var lines = ArrayDeque<String>()
    private val _text = MutableStateFlow("")
    val text: StateFlow<String> = _text.asStateFlow()

    /** Called once when the app starts, before anything is logged. */
    @Synchronized
    fun open(context: Context) {
        val opened = File(context.filesDir, "log.txt")
        file = opened
        lines = ArrayDeque(runCatching { opened.readLines() }.getOrDefault(emptyList()).takeLast(MAX_LINES))
        save()
    }

    @Synchronized
    fun add(event: String) {
        Log.i("HeyClaude", event)
        val entry = "${LocalDateTime.now().format(time)}  $event".lines()
        lines.addAll(entry)
        if (lines.size > MAX_LINES * 5 / 4) {
            lines = ArrayDeque(lines.takeLast(MAX_LINES))
            save()
        } else {
            // Logging must never break the app.
            runCatching { file?.appendText(entry.joinToString("") { it + "\n" }) }
            _text.value = lines.joinToString("\n")
        }
    }

    /** What was logged in the last half hour, which is all that "Send" sends. */
    @Synchronized
    fun recent(): String = since(lines, LocalDateTime.now().minusMinutes(30))

    /** From the first line of [lines] at or after [from]. The log has no year, so a time that seems to be in the future is last year's. */
    internal fun since(lines: List<String>, from: LocalDateTime): String {
        val end = from.plusDays(1)
        val first = lines.indexOfFirst { line ->
            val at = STAMP.find(line)?.destructured?.let { (month, day, hour, minute, second) ->
                runCatching { LocalDateTime.of(from.year, month.toInt(), day.toInt(), hour.toInt(), minute.toInt(), second.toInt()) }.getOrNull()
            } ?: return@indexOfFirst false
            // Around New Year the half hour lies in two years.
            listOf(at, at.plusYears(1)).any { it >= from.withNano(0) && it < end }
        }
        return if (first < 0) "" else lines.drop(first).joinToString("\n")
    }

    private val STAMP = Regex("""^(\d\d)-(\d\d) (\d\d):(\d\d):(\d\d)""")

    @Synchronized
    fun clear() {
        lines.clear()
        save()
    }

    private fun save() {
        runCatching { file?.writeText(lines.joinToString("") { it + "\n" }) }
        _text.value = lines.joinToString("\n")
    }
}
