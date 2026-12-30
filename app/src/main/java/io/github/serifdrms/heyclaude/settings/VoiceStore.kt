// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.settings

import android.content.Context
import android.util.AtomicFile
import io.github.serifdrms.heyclaude.link.PeerLink
import io.github.serifdrms.heyclaude.link.VoiceBook
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.wakeword.VoiceMatcher
import java.io.File
import java.nio.ByteBuffer
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow

/** Keeps the voice training of this and all paired devices, as numbers. No sound is saved. */
object VoiceStore : PeerLink.Voice {

    private lateinit var file: AtomicFile
    private var device = 0L
    private val _book = MutableStateFlow(VoiceBook())
    val books: StateFlow<VoiceBook> = _book.asStateFlow()

    /** Called once when the app starts. */
    fun open(context: Context, device: Long) {
        this.device = device
        file = AtomicFile(File(context.filesDir, "voice_book.bin"))
        val old = File(context.filesDir, "voice_profile.bin")
        try {
            if (file.baseFile.exists()) _book.value = VoiceBook.read(file.readFully())
            else if (old.exists()) save(VoiceBook().trained(device, readOld(old), old.lastModified()))
        } catch (e: Exception) {
            EventLog.add("Voice training is unreadable: $e")
        }
    }

    /** Up to build 43 there was only this phone's training, in a simpler file. */
    private fun readOld(old: File): List<FloatArray> {
        val floats = ByteBuffer.wrap(old.readBytes()).asFloatBuffer()
        return List(floats.remaining() / VoiceMatcher.VECTOR_SIZE) { FloatArray(VoiceMatcher.VECTOR_SIZE).also(floats::get) }
    }

    override fun book(): VoiceBook = _book.value

    @Synchronized
    override fun merge(other: VoiceBook) {
        val merged = book().merge(other)
        if (merged.tag != book().tag) save(merged)
    }

    /** The user has trained this phone. */
    @Synchronized
    fun train(templates: List<FloatArray>) = save(book().trained(device, templates, System.currentTimeMillis()))

    /** Deletes the training here and, once they connect, on the paired devices. */
    @Synchronized
    fun clear() = save(book().cleared(System.currentTimeMillis()))

    private fun save(book: VoiceBook) {
        val out = file.startWrite()
        try {
            out.write(book.toBytes())
            file.finishWrite(out)
        } catch (e: Exception) {
            file.failWrite(out)
            throw e
        }
        _book.value = book
        EventLog.add("Voice training now has ${book.templates.size} recordings")
    }
}
