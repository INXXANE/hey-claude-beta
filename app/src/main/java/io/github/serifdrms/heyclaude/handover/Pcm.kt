// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.sqrt

/** Small helpers for 16 kHz mono sound. */
object Pcm {

    fun rms(pcm: ShortArray): Float {
        if (pcm.isEmpty()) return 0f
        var sum = 0.0
        for (s in pcm) sum += s.toDouble() * s
        return sqrt(sum / pcm.size).toFloat()
    }

    /** 16 kHz mono to 48 kHz stereo. [last] is the sample before this piece. */
    fun upsample(pcm: ShortArray, last: Short): ShortArray {
        val out = ShortArray(pcm.size * 6)
        var previous = last.toInt()
        var o = 0
        for (s in pcm) {
            val now = s.toInt()
            for (step in 1..3) {
                val v = (previous + (now - previous) * step / 3).toShort()
                out[o++] = v
                out[o++] = v
            }
            previous = now
        }
        return out
    }

    fun toBytes(pcm: ShortArray): ByteArray {
        val bytes = ByteBuffer.allocate(pcm.size * 2).order(ByteOrder.LITTLE_ENDIAN)
        bytes.asShortBuffer().put(pcm)
        return bytes.array()
    }

    fun fromBytes(bytes: ByteArray): ShortArray {
        val pcm = ShortArray(bytes.size / 2)
        ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asShortBuffer().get(pcm)
        return pcm
    }
}
