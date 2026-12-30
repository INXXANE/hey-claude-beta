// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.update

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Test

class UpdaterTest {

    private fun release(tag: String, file: String, news: String = "") =
        """{"tag_name":"$tag","body":"$news","assets":[{"name":"$file","browser_download_url":"https://x/$tag","size":5,"digest":"sha256:ab"}]}"""

    @Test
    fun findsTheNewestPhoneBuildByNumber() {
        val list = listOf(
            release("laptop-99", "HeyClaude.exe"), release("build-9", "hey-claude.apk"),
            release("build-10", "hey-claude.apk"), release("build-11", "other.txt"), release("notes", "hey-claude.apk"),
        )
        val newest = Updater.newest(list.joinToString(",", "[", "]"), 1)!!
        assertEquals(10, newest.number)
        assertEquals("https://x/build-10", newest.url)
        assertEquals("ab", newest.sha256)
        assertNull(Updater.newest("[]", 1))
    }

    @Test
    fun tellsWhatIsNewSinceThisVersion() {
        val list = listOf(
            release("build-10", "hey-claude.apk", "- Ten\\n- Same"), release("build-12", "hey-claude.apk", "- Twelve\\r\\n- Same\\nPersonal build"),
            release("build-9", "hey-claude.apk", "- Nine"), release("laptop-20", "HeyClaude.exe", "- Laptop"),
        )
        assertEquals(listOf("Twelve", "Same", "Ten"), Updater.newest(list.joinToString(",", "[", "]"), 9)!!.news)
    }
}
