// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude

import android.app.Application
import io.github.serifdrms.heyclaude.log.EventLog
import io.github.serifdrms.heyclaude.settings.AppSettings
import io.github.serifdrms.heyclaude.settings.VoiceStore

class HeyClaudeApp : Application() {
    override fun onCreate() {
        super.onCreate()
        EventLog.open(this)
        EventLog.add("Started version ${BuildConfig.VERSION_NAME}")
        VoiceStore.open(this, AppSettings(this).device.id)
    }
}
