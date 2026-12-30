// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.halo

import android.content.Context
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.LinearGradient
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.RadialGradient
import android.graphics.Shader
import android.os.SystemClock
import android.view.View
import kotlin.math.PI
import kotlin.math.exp
import kotlin.math.sin

/**
 * A soft blue glow rising from the bottom edge. It breathes slowly while waiting and grows with
 * the voice. Time drives it directly rather than an Animator, which Battery Saver switches off.
 */
class HaloView(context: Context) : View(context) {

    /** Loudness from 0 to 1; may be set from any thread. */
    @Volatile var level = 0f

    /** The sentence is complete and on its way: the glow swells once. */
    var sending = false

    private class Blob(val color: Int, val x: Float, val drift: Float, val speed: Float, val phase: Float, val width: Float)

    private val blobs = listOf(
        Blob(0xFF2F6BFF.toInt(), 0.18f, 0.10f, 0.45f, 0.0f, 0.62f),
        Blob(0xFF58A6FF.toInt(), 0.52f, 0.14f, 0.33f, 2.1f, 0.70f),
        Blob(0xFF3D5AFE.toInt(), 0.84f, 0.09f, 0.52f, 4.0f, 0.60f),
    )
    private val paints = blobs.map { blob ->
        Paint(Paint.ANTI_ALIAS_FLAG or Paint.DITHER_FLAG).apply {
            shader = RadialGradient(
                0f, 0f, 1f,
                intArrayOf(blob.color, fade(blob.color, 0.45f), fade(blob.color, 0.12f), fade(blob.color, 0f)),
                floatArrayOf(0f, 0.4f, 0.72f, 1f),
                Shader.TileMode.CLAMP,
            )
        }
    }
    private val edge = Paint(Paint.DITHER_FLAG)
    private val matrix = Matrix()
    private var shown = 0f
    private var last = 0L

    private fun fade(color: Int, alpha: Float) =
        Color.argb((alpha * 255).toInt(), Color.red(color), Color.green(color), Color.blue(color))

    override fun onSizeChanged(w: Int, h: Int, oldw: Int, oldh: Int) {
        edge.shader = LinearGradient(
            0f, h.toFloat(), 0f, h * 0.72f,
            fade(0xFF8CC4FF.toInt(), 0.85f), fade(0xFF58A6FF.toInt(), 0f), Shader.TileMode.CLAMP,
        )
    }

    override fun onDraw(canvas: Canvas) {
        val now = SystemClock.uptimeMillis()
        val passed = if (last == 0L) 16f else (now - last).coerceAtMost(100).toFloat()
        last = now

        // Up quickly with the voice, down gently, so it doesn't flicker between syllables.
        val target = if (sending) 1f else level
        shown += (target - shown) * (1f - exp(-passed / if (target > shown) 70f else 260f))

        val t = now / 1000f
        val breath = 0.5f + 0.5f * sin(t * 2f * PI.toFloat() * 0.35f)
        val power = 0.34f + 0.05f * breath + 0.61f * shown
        for ((i, blob) in blobs.withIndex()) {
            val wave = sin(t * 2f * PI.toFloat() * blob.speed + blob.phase)
            val high = height * power * (0.88f + 0.12f * wave)
            matrix.setScale(width * blob.width * (0.85f + 0.2f * shown), high)
            matrix.postTranslate(width * (blob.x + blob.drift * wave), height.toFloat())
            val paint = paints[i]
            paint.shader.setLocalMatrix(matrix)
            paint.alpha = (255 * (0.55f + 0.4f * shown)).toInt()
            canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), paint)
        }
        edge.alpha = (255 * (0.5f + 0.5f * shown)).toInt()
        canvas.drawRect(0f, 0f, width.toFloat(), height.toFloat(), edge)
        postInvalidateOnAnimation()
    }
}
