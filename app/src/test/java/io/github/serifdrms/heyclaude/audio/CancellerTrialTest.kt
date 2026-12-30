// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.audio

import org.junit.Assert.assertEquals
import org.junit.Test

class CancellerTrialTest {
    private var on = false
    private val results = ArrayList<Boolean>()

    private fun trial(has: Boolean = true) = CancellerTrial({ on = it && has; has }) { helps, _, _ -> results += helps }

    private fun CancellerTrial.play(pieces: Int, volume: Int = 7, withIt: Double, without: Double) =
        repeat(pieces) { hear(1e6, if (it % 9 == 0) 1e7 else if (on) withIt else without, volume) }

    @Test
    fun keepsItIfItHelps() {
        trial().play(400, withIt = 1e3, without = 1e4)
        assertEquals(listOf(true), results)
        assertEquals(true, on)
    }

    @Test
    fun turnsItOffIfItDoesNot() {
        trial().play(400, withIt = 0.9e4, without = 1e4)
        assertEquals(listOf(false), results)
        assertEquals(false, on)
    }

    @Test
    fun phoneWithoutOne() {
        trial(has = false).play(400, withIt = 1e3, without = 1e4)
        assertEquals(listOf(false), results)
    }

    @Test
    fun beginsAgainWhenTheVolumeChanges() {
        val trial = trial()
        trial.play(200, volume = 7, withIt = 1e3, without = 1e4)
        assertEquals(true, on)
        // Louder: only that would look like a canceller that does harm.
        trial.play(160, volume = 9, withIt = 1e4, without = 1e5)
        assertEquals(emptyList<Boolean>(), results)
        trial.play(200, volume = 9, withIt = 1e4, without = 1e5)
        assertEquals(listOf(true), results)
    }
}
