// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import kotlin.math.max

/**
 * Collects everything said after the wake phrase until the speaker stops. Claude is opened only
 * then, because Android mutes this app as soon as Claude uses the microphone.
 *
 * [before] is the sound from just before the phrase was recognised, so that a sentence that
 * follows without a pause keeps its start. [noiseLevel] is how loud the room was before that, and
 * with [musicStops] part of that was music that is being paused now.
 */
class SentenceRecorder(before: List<ShortArray>, noiseLevel: Int, private val musicStops: Boolean = false) {

    private class Piece(val pcm: ShortArray, val speech: Boolean)

    private val pieces = ArrayList<Piece>()
    private var noise = noiseLevel.toFloat().coerceIn(10f, 1_000f)

    // Without a pause for breath, the quietest moment is still speech. The room can't have become
    // much louder than it was before the wake phrase, so don't believe that.
    private val roomLimit get() = max(noise * 4f, 150f)
    private val recent = ArrayDeque<Float>()
    private var heard = 0
    private var speech = 0
    private var speechAfterGap = 0
    private var gapSeen = false
    private var quietRun = 0

    init {
        before.forEach { pieces += Piece(it.copyOf(), true) }
    }

    /** False when only the wake phrase was said. */
    val hasCommand: Boolean get() = speech >= MIN_COMMAND || speechAfterGap >= 2

    /** Adds 80 ms of sound. Returns true once the speaker has stopped. */
    fun add(chunk: ShortArray): Boolean {
        val level = Pcm.rms(chunk)
        if (musicStops && heard == MUSIC_FADES) {
            // Until now a soft voice could be missed in the music.
            noise = 10f
            quietRun = 0
        }
        recent.addLast(level)
        if (recent.size > ROOM_CHUNKS) recent.removeFirst()
        val room = if (recent.size < ROOM_CHUNKS / 2) noise else recent.min().coerceIn(noise, roomLimit)
        val isSpeech = level > max(MIN_SPEECH, room * LOUD_FACTOR)
        pieces += Piece(chunk.copyOf(), isSpeech)
        heard++
        if (isSpeech) {
            speech++
            if (gapSeen) speechAfterGap++
            quietRun = 0
        } else if (++quietRun >= 2) {
            gapSeen = true
        }
        return quietRun >= END_QUIET || heard >= MAX_CHUNKS
    }

    /** The whole sentence with long pauses shortened, or null when nothing followed the phrase. */
    fun sentence(): ShortArray? {
        if (!hasCommand) return null
        val end = pieces.indexOfLast { it.speech } + 1 + KEEP_AFTER
        val used = pieces.subList(0, end.coerceAtMost(pieces.size))
        val kept = ArrayList<ShortArray>()
        for (i in used.indices) {
            // Only the middle of a pause is dropped: the soft end of one word and the soft start of
            // the next can look quiet too.
            val from = (i - KEEP_AROUND).coerceAtLeast(0)
            val to = (i + KEEP_AROUND).coerceAtMost(used.lastIndex)
            if ((from..to).any { used[it].speech } || to == used.lastIndex) kept += used[i].pcm
        }
        val out = ShortArray(kept.sumOf { it.size })
        var at = 0
        for (pcm in kept) {
            pcm.copyInto(out, at)
            at += pcm.size
        }
        return out
    }

    companion object {
        /** Pieces kept from just before the phrase was recognised (80 ms each). */
        const val PIECES_BEFORE = 3

        /** How long a pause ends the sentence: 0.8 s. */
        const val END_QUIET = 10
        private const val MAX_CHUNKS = 375 // 30 s
        private const val MUSIC_FADES = 6 // half a second
        private const val MIN_COMMAND = 5
        private const val KEEP_AROUND = 3
        private const val KEEP_AFTER = 3
        private const val ROOM_CHUNKS = 25
        private const val MIN_SPEECH = 80f
        private const val LOUD_FACTOR = 2.2f
    }
}
