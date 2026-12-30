// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import kotlin.math.log10

/**
 * Finds out whether this phone's own echo canceller helps against its own music. Some phones have a good
 * one that knows what the speaker really does, on others it does nothing or takes the user's voice too.
 * So it's tried once, for a few seconds without and with it, and the better way stays.
 *
 * [switch] turns it on or off and returns false if the phone has none.
 */
class CancellerTrial(private val switch: (Boolean) -> Boolean, private val onDone: (helps: Boolean, without: Double, with: Double) -> Unit) {
    private var pieces = 0
    private var without: Double? = null
    private val levels = ArrayList<Double>()
    private var volume = -1
    private var over = false

    /** For every 80 ms of music: how strong it is, what is left of it, and the volume it's played at. */
    fun hear(played: Double, left: Double, volume: Int) {
        if (over || played < FAINT) return
        if (volume != this.volume) {
            // The two halves can only be compared at the same volume.
            this.volume = volume
            if (without != null) switch(false)
            without = null
            restart()
        }
        if (++pieces <= SETTLE) return
        levels += 10 * log10((left + 1) / played)
        if (levels.size < MEASURE) return
        // The middle one, so that someone who speaks meanwhile doesn't count.
        val level = levels.sorted()[levels.size / 2]
        restart()
        val before = without
        if (before == null) {
            without = level
            if (!switch(true)) finish(false, level, level)
            return
        }
        val helps = level < before - WORTH
        if (!helps) switch(false)
        finish(helps, before, level)
    }

    private fun restart() {
        pieces = 0
        levels.clear()
    }

    private fun finish(helps: Boolean, without: Double, with: Double) {
        over = true
        onDone(helps, without, with)
    }

    companion object {
        /** Six seconds, for the filter to learn the way of the sound again. */
        const val SETTLE = 75
        const val MEASURE = 75
        private const val WORTH = 2.0
        private const val FAINT = 2_000.0
    }
}
