// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.halo

import android.content.Context
import android.graphics.PixelFormat
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.util.Log
import android.view.Gravity
import android.view.WindowManager
import android.view.WindowManager.LayoutParams
import io.github.serifdrms.heyclaude.handover.Pcm
import kotlin.math.log10
import kotlin.math.max

/**
 * Shows [HaloView] over whatever is on screen while a sentence is being recorded. It can't be
 * touched, so the app underneath keeps working. Needs "Display over other apps"; without it
 * nothing is shown. All functions can be called from any thread.
 */
class Halo(context: Context) {

    private val context = context.applicationContext
    private val windows = context.getSystemService(WindowManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    @Volatile private var view: HaloView? = null
    private val remove = Runnable { removeNow() }

    fun show() = main.post {
        removeNow()
        if (!Settings.canDrawOverlays(context)) return@post
        val height = (HEIGHT_DP * context.resources.displayMetrics.density).toInt()
        val params = LayoutParams(
            LayoutParams.MATCH_PARENT, height,
            LayoutParams.TYPE_APPLICATION_OVERLAY,
            LayoutParams.FLAG_NOT_FOCUSABLE or LayoutParams.FLAG_NOT_TOUCHABLE or
                LayoutParams.FLAG_LAYOUT_NO_LIMITS or LayoutParams.FLAG_LAYOUT_IN_SCREEN or
                LayoutParams.FLAG_HARDWARE_ACCELERATED,
            PixelFormat.TRANSLUCENT,
        ).apply {
            gravity = Gravity.BOTTOM
            title = "Hey Claude halo"
            // Down to the very edge, behind the navigation bar.
            if (android.os.Build.VERSION.SDK_INT >= 30) {
                fitInsetsTypes = 0
                layoutInDisplayCutoutMode = LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_ALWAYS
            }
            // Android lets touches through to the app below only up to this opacity.
            alpha = 0.8f
        }
        val halo = HaloView(context).apply { alpha = 0f }
        try {
            windows.addView(halo, params)
        } catch (e: RuntimeException) {
            Log.w(TAG, "Halo not shown", e)
            return@post
        }
        view = halo
        fadeTo(1f, FADE_IN_MS)
        main.postDelayed(remove, LONGEST_MS)
    }

    /** Takes 80 ms of sound; [room] is how loud the room is without speech. */
    fun hear(chunk: ShortArray, room: Int) {
        val db = 20f * log10(max(Pcm.rms(chunk), 1f) / max(room, 30).toFloat())
        view?.level = ((db - 5f) / 27f).coerceIn(0f, 1f)
    }

    /** The sentence is complete: swell, then make way for Claude's own screen. */
    fun send() = main.post {
        val halo = view ?: return@post
        halo.sending = true
        main.removeCallbacks(remove)
        main.postDelayed({ if (view === halo) fadeOut() }, SEND_MS)
    }

    fun hide() = main.post { fadeOut() }

    private fun fadeOut() {
        if (view == null) return
        fadeTo(0f, FADE_OUT_MS)
        main.removeCallbacks(remove)
        main.postDelayed(remove, FADE_OUT_MS + 50)
    }

    /** By hand instead of animate(), because Battery Saver turns that off. */
    private fun fadeTo(target: Float, duration: Long) {
        val halo = view ?: return
        val from = halo.alpha
        val start = android.os.SystemClock.uptimeMillis()
        val step = object : Runnable {
            override fun run() {
                if (view !== halo) return
                val p = ((android.os.SystemClock.uptimeMillis() - start).toFloat() / duration).coerceAtMost(1f)
                halo.alpha = from + (target - from) * p
                if (p < 1f) halo.postOnAnimation(this)
            }
        }
        step.run()
    }

    private fun removeNow() {
        main.removeCallbacks(remove)
        view?.let { runCatching { windows.removeViewImmediate(it) } }
        view = null
    }

    private companion object {
        const val TAG = "Halo"
        const val HEIGHT_DP = 230
        const val FADE_IN_MS = 180L
        const val FADE_OUT_MS = 350L
        const val SEND_MS = 900L
        const val LONGEST_MS = 40_000L
    }
}
