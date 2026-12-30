// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.annotation.SuppressLint
import android.app.UiAutomation
import android.graphics.Rect
import android.os.HandlerThread
import android.os.Looper
import android.os.SystemClock
import android.view.accessibility.AccessibilityNodeInfo

/**
 * Runs in the helper process. If the user has a chat open in Claude, finds the button there that starts
 * voice mode, so that they can go on in that chat. The assistant key always begins a new one. Of what is on
 * the screen, only the names of buttons are looked at.
 */
@SuppressLint("PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi", "BlockedPrivateApi")
object ChatButton {

    /** [place] is where to tap, as "x y", or empty if there is nothing to tap. [note] is for the log. */
    class Found(val place: String, val note: String)

    private const val CLAUDE = "com.anthropic.claude"
    private const val LONGEST_MS = 1_500L

    /** Succeeds if Claude is in front. */
    const val IN_FRONT = "dumpsys activity activities | grep -m1 ResumedActivity | grep -q ' $CLAUDE/'"

    // The same names as in the laptop app. Whole names only, so a chat called "voice something" is never pressed.
    private val START = Regex(
        "((use|start|open|enter|turn on|begin) )?voice( mode| chat| conversation| call)?|talk (with|to) claude|start (a )?(voice )?(call|conversation)",
        RegexOption.IGNORE_CASE,
    )
    private val HINT = Regex("voice|talk|speak|call|mic|microphone|dictat\\w*|audio", RegexOption.IGNORE_CASE)

    fun startsVoice(name: String) = START.matches(name.trim())

    fun isInFront() = Runtime.getRuntime().exec(arrayOf("sh", "-c", IN_FRONT)).waitFor() == 0

    fun find(): Found {
        if (!isInFront()) return Found("", "")
        val thread = HandlerThread("screen").apply { start() }
        val connection = Class.forName("android.app.UiAutomationConnection").getConstructor().newInstance()
        val screen = UiAutomation::class.java
            .getDeclaredConstructor(Looper::class.java, Class.forName("android.app.IUiAutomationConnection"))
            .apply { isAccessible = true }.newInstance(thread.looper, connection)
        UiAutomation::class.java.getMethod("connect", Integer.TYPE).invoke(screen, UiAutomation.FLAG_DONT_SUPPRESS_ACCESSIBILITY_SERVICES)
        try {
            val names = LinkedHashSet<String>()
            val end = SystemClock.elapsedRealtime() + LONGEST_MS
            // An app describes its screen only once someone asks, so the first answers can be empty.
            while (SystemClock.elapsedRealtime() < end) {
                val root = screen.rootInActiveWindow
                if (root?.packageName == CLAUDE) search(root, names)?.let { return Found("${it.centerX()} ${it.centerY()}", "") }
                Thread.sleep(100)
            }
            return Found("", "Claude is open, but has no voice button that can be pressed" + if (names.isEmpty()) "" else ", only: ${names.take(6).joinToString()}")
        } finally {
            runCatching { UiAutomation::class.java.getMethod("disconnect").invoke(screen) }
            thread.quit()
        }
    }

    private fun search(node: AccessibilityNodeInfo, names: MutableSet<String>): Rect? {
        val name = (node.contentDescription ?: node.text)?.toString()?.trim().orEmpty()
        if (node.isVisibleToUser && node.isEnabled && name.isNotEmpty()) {
            val place = Rect().also(node::getBoundsInScreen)
            if (startsVoice(name) && pressable(node) && !place.isEmpty) return place
            // Never the text of a chat: only what a button is called.
            if (name.length < 30 && node.contentDescription != null && HINT.containsMatchIn(name)) names += name
        }
        for (i in 0 until node.childCount) node.getChild(i)?.let { search(it, names) }?.let { return it }
        return null
    }

    /** The name is often on the picture inside the button. */
    private fun pressable(node: AccessibilityNodeInfo) = generateSequence(node) { it.parent }.take(3).any { it.isClickable }
}
