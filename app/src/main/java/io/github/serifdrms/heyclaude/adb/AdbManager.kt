// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.content.Context
import android.os.Build
import io.github.muntashirakon.adb.AbsAdbConnectionManager
import java.security.PrivateKey
import java.security.cert.Certificate

/** The embedded ADB client, told which key and name to present. One per app. */
class AdbManager private constructor(context: Context) : AbsAdbConnectionManager() {

    private val keyPair = AdbCrypto.load(context)

    init {
        api = Build.VERSION.SDK_INT
    }

    override fun getPrivateKey(): PrivateKey = keyPair.first

    override fun getCertificate(): Certificate = keyPair.second

    override fun getDeviceName(): String = "HeyClaude"

    companion object {
        @Volatile private var instance: AdbManager? = null

        fun getInstance(context: Context): AdbManager =
            instance ?: synchronized(this) {
                instance ?: AdbManager(context.applicationContext).also { instance = it }
            }
    }
}
