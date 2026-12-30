// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

class ChatButtonTest {
    @Test
    fun knowsTheButtonByItsWholeName() {
        for (name in listOf("Voice mode", "Use voice mode", "Start voice chat", "voice", "Talk to Claude")) assertTrue(name, ChatButton.startsVoice(name))
        for (name in listOf("Voice mode for my app", "Stop voice mode", "Dictate", "")) assertFalse(name, ChatButton.startsVoice(name))
    }
}
