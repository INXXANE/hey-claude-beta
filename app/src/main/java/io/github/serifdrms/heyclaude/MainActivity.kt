// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude

import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import io.github.serifdrms.heyclaude.ui.HomeScreen
import io.github.serifdrms.heyclaude.ui.LogScreen
import io.github.serifdrms.heyclaude.ui.theme.HeyClaudeTheme

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        setContent {
            HeyClaudeTheme {
                var logs by rememberSaveable { mutableStateOf(false) }
                if (logs) LogScreen(onBack = { logs = false }) else HomeScreen(onLogs = { logs = true })
            }
        }
    }
}
