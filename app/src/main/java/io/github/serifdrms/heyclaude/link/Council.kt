// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.link

import kotlin.math.log10

/**
 * Works out which device answers when several heard the same "Hey Claude": the one that heard it
 * loudest after correction. One device, the arbiter, decides for all, so they can't come to
 * different conclusions; the others decide by themselves only if they hear nothing from it.
 * Times are in milliseconds. Council.cs in the laptop app is the same.
 */
class Council(private val me: Long) {

    enum class Verdict { WAIT, ME, OTHER }

    data class Level(val raw: Float, val adjust: Float) {
        val corrected get() = raw + adjust
    }

    private val levels = HashMap<Long, Level>()
    private var startedAt = Long.MIN_VALUE / 2
    private var winner: Long? = null

    private fun join(now: Long) {
        if (now - startedAt <= MEMORY_MS) return
        startedAt = now
        levels.clear()
        winner = null
    }

    /** Returns whether this is news; every message is sent twice, and only the first one counts. */
    @Synchronized
    fun heard(now: Long, id: Long, level: Level): Boolean {
        join(now)
        return levels.putIfAbsent(id, level) == null
    }

    /** Someone has settled it. The first word counts. */
    @Synchronized
    fun settled(now: Long, id: Long) {
        join(now)
        if (winner == null) winner = id
    }

    /** Another device heard the phrase and nothing has been said about it here yet. */
    @Synchronized
    fun asked(now: Long): Boolean =
        now - startedAt <= MEMORY_MS && winner == null && levels.isNotEmpty() && me !in levels

    /** For the arbiter: the device that answers, once, as soon as that can be said. */
    @Synchronized
    fun decide(now: Long, others: Set<Long>): Long? {
        if (winner != null || levels.isEmpty() || now - startedAt > MEMORY_MS) return null
        val complete = me in levels && levels.keys.containsAll(others)
        if (!complete && now - startedAt < WINDOW_MS) return null
        return loudest().also { winner = it }
    }

    /** Ask after [heard] for this device, again and again until it isn't [Verdict.WAIT]. */
    @Synchronized
    fun verdict(now: Long): Verdict {
        val decided = winner ?: if (now - startedAt < PATIENCE_MS) return Verdict.WAIT else loudest().also { winner = it }
        return if (decided == me) Verdict.ME else Verdict.OTHER
    }

    /** What every device reported in this round. */
    @Synchronized
    fun levels(): Map<Long, Level> = HashMap(levels)

    private fun loudest(): Long =
        levels.entries.maxWithOrNull(compareBy({ it.value.corrected }, { -it.key }))?.key ?: me

    companion object {
        /** How much later than the first device another one may hear the phrase. */
        const val WINDOW_MS = 550L

        /** How long to wait for the arbiter. */
        const val PATIENCE_MS = 900L

        /** Everything within this time is about the same phrase. */
        const val MEMORY_MS = 1_500L
    }
}

/** How loud the phrase was, in decibels. */
object Loudness {
    /** From the loudness of the last 80 ms pieces, oldest first. */
    fun level(rms: List<Float>): Float {
        val loudest = rms.takeLast(15).sortedDescending().take(5)
        if (loudest.isEmpty()) return 0f
        return 20f * log10(loudest.average().toFloat().coerceAtLeast(1f))
    }
}

/**
 * Microphones differ. With all devices side by side, everyone should hear the user equally loudly,
 * so whatever a device hears less than the loudest one is added to it from then on: a laptop at 55
 * next to a phone at 47 makes the phone's correction 8.
 */
class Calibration(private val ids: Set<Long>) {

    private val takes = ArrayList<Map<Long, Float>>()
    val count: Int get() = takes.size
    val done: Boolean get() = count >= TIMES

    /** Returns the devices that were missing; the take counts only when there are none. */
    fun add(levels: Map<Long, Float>): Set<Long> {
        val missing = ids - levels.keys
        if (missing.isEmpty() && !done) takes += levels
        return missing
    }

    fun corrections(): Map<Long, Float> {
        val usual = ids.associateWith { id -> takes.map { it.getValue(id) }.average().toFloat() }
        val loudest = usual.values.max()
        return usual.mapValues { loudest - it.value }
    }

    companion object {
        const val TIMES = 3
    }
}
