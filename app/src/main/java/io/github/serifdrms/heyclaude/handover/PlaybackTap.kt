// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.handover

import android.annotation.SuppressLint
import android.content.Context
import android.media.AudioAttributes
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord

/**
 * Runs in the helper process as the shell user. Gives a copy of the music, videos and games that the
 * phone plays, while they go on playing. It's needed only to take that sound out of the microphone's.
 *
 * An app that doesn't let others record it still lets the system, at the quality of a phone call.
 * That is all that's needed here, and nothing is kept.
 */
@SuppressLint("PrivateApi", "DiscouragedPrivateApi", "SoonBlockedPrivateApi", "MissingPermission", "NewApi")
class PlaybackTap(base: Context) {
    private val context = ShellContext(base).apply { actAsShell() }
    private val audio: AudioManager = AudioManager::class.java.getConstructor(Context::class.java).newInstance(context)
    private var policy: Any? = null
    private var record: AudioRecord? = null

    fun start() {
        val int = Integer.TYPE
        val pkg = "android.media.audiopolicy"
        val ruleClass = Class.forName("$pkg.AudioMixingRule")
        val ruleBuilder = Class.forName("$pkg.AudioMixingRule\$Builder")
        val mixClass = Class.forName("$pkg.AudioMix")
        val mixBuilder = Class.forName("$pkg.AudioMix\$Builder")
        val policyClass = Class.forName("$pkg.AudioPolicy")
        val policyBuilder = Class.forName("$pkg.AudioPolicy\$Builder")

        val rules = ruleBuilder.getConstructor().newInstance()
        ruleBuilder.getMethod("setTargetMixRole", int).invoke(rules, ruleClass.getField("MIX_ROLE_PLAYERS").getInt(null))
        val usage = ruleClass.getField("RULE_MATCH_ATTRIBUTE_USAGE").getInt(null)
        for (kind in listOf(AudioAttributes.USAGE_MEDIA, AudioAttributes.USAGE_GAME, AudioAttributes.USAGE_UNKNOWN))
            ruleBuilder.getMethod("addMixRule", int, Any::class.java)
                .invoke(rules, usage, AudioAttributes.Builder().setUsage(kind).build())
        ruleBuilder.getMethod("allowPrivilegedPlaybackCapture", java.lang.Boolean.TYPE).invoke(rules, true)

        val format = AudioFormat.Builder().setSampleRate(RATE).setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
            .setEncoding(AudioFormat.ENCODING_PCM_16BIT).build()
        val mixes = mixBuilder.getConstructor(ruleClass).newInstance(ruleBuilder.getMethod("build").invoke(rules))
        mixBuilder.getMethod("setFormat", AudioFormat::class.java).invoke(mixes, format)
        mixBuilder.getMethod("setRouteFlags", int).invoke(mixes, mixClass.getField("ROUTE_FLAG_LOOP_BACK_RENDER").getInt(null))
        val mix = mixBuilder.getMethod("build").invoke(mixes)

        val policies = policyBuilder.getConstructor(Context::class.java).newInstance(context)
        policyBuilder.getMethod("addMix", mixClass).invoke(policies, mix)
        val created = policyBuilder.getMethod("build").invoke(policies)
        val code = AudioManager::class.java.getMethod("registerAudioPolicy", policyClass).invoke(audio, created) as Int
        check(code == 0) { "capturing refused ($code)" }
        policy = created
        val made = policyClass.getMethod("createAudioRecordSink", mixClass).invoke(created, mix) as? AudioRecord
        check(made?.state == AudioRecord.STATE_INITIALIZED) { "captured sound can't be read" }
        record = made
        made!!.startRecording()
    }

    fun read(into: ShortArray): Int = record?.read(into, 0, into.size) ?: -1

    fun stop() {
        runCatching { record?.stop() }
        runCatching { record?.release() }
        record = null
        policy?.let { p ->
            runCatching { AudioManager::class.java.getMethod("unregisterAudioPolicy", p.javaClass).invoke(audio, p) }
        }
        policy = null
    }

    private companion object {
        const val RATE = 16_000
    }
}
