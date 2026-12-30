// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import android.annotation.SuppressLint
import android.app.Application
import android.content.AttributionSource
import android.content.Context
import android.content.ContextWrapper
import android.os.Process

/** For the helper process, which runs as the shell user but has loaded this app's code. */
class ShellContext(base: Context) : ContextWrapper(base) {
    override fun getPackageName() = SHELL
    override fun getOpPackageName() = SHELL
    override fun getApplicationContext(): Context = this
    override fun getAttributionSource(): AttributionSource =
        AttributionSource.Builder(Process.myUid()).setPackageName(SHELL).build()

    /**
     * Android's audio takes the caller's name from the process's Application. Here that is this
     * app, but the process runs as the shell user, and Android refuses such a mismatch.
     */
    @SuppressLint("PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi")
    fun actAsShell(): String = runCatching {
        val threads = Class.forName("android.app.ActivityThread")
        val thread = threads.getMethod("currentActivityThread").invoke(null) ?: return@runCatching "no thread"
        val shell = Application()
        ContextWrapper::class.java.getDeclaredMethod("attachBaseContext", Context::class.java)
            .apply { isAccessible = true }.invoke(shell, this)
        threads.getDeclaredField("mInitialApplication").apply { isAccessible = true }.set(thread, shell)
        AttributionSource.myAttributionSource().let { "${it.uid} ${it.packageName}" }
    }.getOrElse { "${it.javaClass.simpleName}: ${it.message}" }

    private companion object {
        const val SHELL = "com.android.shell"
    }
}
