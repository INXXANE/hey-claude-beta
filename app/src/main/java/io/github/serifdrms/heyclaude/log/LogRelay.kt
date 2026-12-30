// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.log

import io.github.serifdrms.heyclaude.BuildConfig
import java.io.IOException
import java.net.HttpURLConnection
import java.net.URL
import org.json.JSONObject

/**
 * Sends a log to the relay (relay/worker.js), which files it as an issue in the private GitHub repository.
 * The key for GitHub is only there, because anybody can download this app and look into it.
 */
class LogRelay(private val address: String = BuildConfig.LOGS_URL) {
    class TooMany : IOException()

    /** [why] is what the user wrote about it, or nothing. Returns the number of the new issue. Blocks. */
    fun send(version: String, why: String, log: String): String {
        val body = JSONObject().put("app", "phone").put("version", version).put("why", why.take(LONGEST_WHY)).put("log", shorten(log)).toString().toByteArray()
        val connection = URL(address).openConnection() as HttpURLConnection
        try {
            connection.requestMethod = "POST"
            connection.connectTimeout = 15_000
            connection.readTimeout = 20_000
            connection.instanceFollowRedirects = false
            connection.doOutput = true
            // The relay wants to know the length before it reads.
            connection.setFixedLengthStreamingMode(body.size)
            connection.setRequestProperty("Content-Type", "application/json")
            connection.setRequestProperty("User-Agent", "HeyClaude")
            connection.outputStream.use { it.write(body) }
            return when (val code = connection.responseCode) {
                201 -> connection.inputStream.use { it.readBytes().decodeToString() }
                429 -> throw TooMany()
                else -> throw IOException("the server answered $code")
            }
        } finally {
            connection.disconnect()
        }
    }

    companion object {
        /** Only a build that knows a relay can send. */
        val there get() = BuildConfig.LOGS_URL.isNotEmpty()

        const val LONGEST_WHY = 2_000

        /** The relay takes 60,000 characters. */
        private const val LONGEST = 59_000

        /** If it's too long, the oldest lines go. */
        internal fun shorten(log: String): String =
            if (log.length <= LONGEST) log else "(the beginning is left out)\n" + log.takeLast(LONGEST).substringAfter('\n')
    }
}
