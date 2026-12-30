// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.link

import io.github.serifdrms.heyclaude.wakeword.VoiceMatcher
import java.nio.ByteBuffer
import java.security.MessageDigest

/**
 * The voice training of all paired devices. Each device has its own page, and a newer page
 * replaces an older one, so wherever and in whatever order they meet, everyone ends up with the
 * same book. It holds numbers, no sound. VoiceBook.cs in the laptop app is the same.
 */
class VoiceBook(pages: List<Page> = emptyList()) {

    /** An empty list of [templates] says that the training was deleted. */
    class Page(val owner: Long, val stamp: Long, val templates: List<FloatArray>)

    val pages = pages.sortedBy { it.owner }

    /** Everyone's recordings, each only once. */
    val templates: List<FloatArray> by lazy {
        val all = ArrayList<FloatArray>()
        this.pages.flatMap { it.templates }.forEach { t -> if (all.none { it.contentEquals(t) }) all += t }
        all
    }

    /** Equal for equal books. */
    val tag: Long by lazy {
        if (this.pages.isEmpty()) return@lazy 0L
        val b = ByteBuffer.allocate(this.pages.size * 16)
        this.pages.forEach { b.putLong(it.owner).putLong(it.stamp) }
        ByteBuffer.wrap(MessageDigest.getInstance("SHA-256").digest(b.array())).long
    }

    fun merge(other: VoiceBook): VoiceBook =
        VoiceBook((pages + other.pages).groupBy { it.owner }.map { (_, same) -> same.maxBy { it.stamp } })

    /** [owner] was trained again. */
    fun trained(owner: Long, templates: List<FloatArray>, now: Long): VoiceBook =
        merge(VoiceBook(listOf(Page(owner, after(now), templates))))

    /** Forgets everyone's training; the empty pages carry that to the other devices. */
    fun cleared(now: Long): VoiceBook = VoiceBook(pages.map { Page(it.owner, after(now), emptyList()) })

    /** Later than every page, even if another device's clock is ahead. */
    private fun after(now: Long) = maxOf(now, (pages.maxOfOrNull { it.stamp } ?: 0) + 1)

    fun toBytes(): ByteArray {
        val out = ByteBuffer.allocate(8 + pages.sumOf { 20 + it.templates.size * VoiceMatcher.VECTOR_SIZE * 4 })
        out.putInt(MAGIC).putInt(pages.size)
        for (p in pages) {
            out.putLong(p.owner).putLong(p.stamp).putInt(p.templates.size)
            p.templates.forEach { t -> t.forEach(out::putFloat) }
        }
        return out.array()
    }

    companion object {
        private const val MAGIC = 0x48434231 // "HCB1"
        private const val MAX_PAGES = 32
        private const val MAX_TEMPLATES = 40

        /** Throws IllegalArgumentException when this isn't a training book. */
        fun read(bytes: ByteArray): VoiceBook {
            val b = ByteBuffer.wrap(bytes)
            fun need(size: Int) = require(b.remaining() >= size) { "Too short" }
            need(8)
            require(b.int == MAGIC) { "Not voice training" }
            val count = b.int
            require(count in 0..MAX_PAGES) { "Damaged" }
            val pages = List(count) {
                need(20)
                val owner = b.long
                val stamp = b.long
                val size = b.int
                require(size in 0..MAX_TEMPLATES) { "Damaged" }
                need(size * VoiceMatcher.VECTOR_SIZE * 4)
                Page(owner, stamp, List(size) {
                    FloatArray(VoiceMatcher.VECTOR_SIZE) { b.float }
                        .also { t -> require(t.all { it in -1.01f..1.01f }) { "Damaged" } }
                })
            }
            require(!b.hasRemaining() && pages.distinctBy { it.owner }.size == count) { "Damaged" }
            return VoiceBook(pages)
        }
    }
}
