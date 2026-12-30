// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.settings

import android.content.Context
import android.content.SharedPreferences
import android.os.Build
import android.provider.Settings
import android.util.Base64
import androidx.core.content.edit
import io.github.serifdrms.heyclaude.link.Device
import io.github.serifdrms.heyclaude.link.DeviceKind
import java.security.SecureRandom

class AppSettings(private val context: Context) {

    private val prefs = context.applicationContext.getSharedPreferences("settings", Context.MODE_PRIVATE)

    init {
        // Version 1.0.46 kept a GitHub key here, which isn't needed any more.
        if (prefs.contains("issue_key")) prefs.edit { remove("issue_key") }
    }

    /** What the phrase model's score has to reach. */
    val threshold: Float get() = prefs.getFloat(KEY_THRESHOLD, 0.25f)

    /** How close a sound has to be to the user's own recordings. */
    val voiceThreshold: Float get() = prefs.getFloat(KEY_VOICE_THRESHOLD, 0.65f)

    /**
     * From 0, strict, to 1, eager. Moves both thresholds together, over the same range as the
     * laptop app. Until it's moved, thresholds from earlier versions stay as they were.
     */
    var sensitivity: Float
        get() = ((STRICT - threshold) / (STRICT - EAGER)).coerceIn(0f, 1f)
        set(value) = prefs.edit {
            putFloat(KEY_THRESHOLD, STRICT - value * (STRICT - EAGER))
            putFloat(KEY_VOICE_THRESHOLD, VOICE_STRICT - value * (VOICE_STRICT - VOICE_EAGER))
        }

    /** The user wants listening to be on, so it comes back after an update or a restart of the app. */
    var listening: Boolean
        get() = prefs.getBoolean(KEY_LISTENING, false)
        set(value) = prefs.edit { putBoolean(KEY_LISTENING, value) }

    /** Pass on what is said right after the wake phrase, while Claude is still opening. */
    var oneBreath: Boolean
        get() = prefs.getBoolean(KEY_ONE_BREATH, true)
        set(value) = prefs.edit { putBoolean(KEY_ONE_BREATH, value) }

    /** Other devices are used with Hey Claude too, so they agree on who answers. Uses the network. */
    var linkOn: Boolean
        get() = prefs.getBoolean(KEY_LINK_ON, false)
        set(value) = prefs.edit { putBoolean(KEY_LINK_ON, value) }

    /** Made from the pairing code; null until there is one. */
    val linkKey: ByteArray? get() = prefs.getString(KEY_LINK_KEY, null)?.let { Base64.decode(it, Base64.NO_WRAP) }

    /** Shown for pairing more devices. Null if the code was typed in before build 44. */
    val linkCode: String? get() = prefs.getString(KEY_LINK_CODE, null)

    fun setLink(code: String?, key: ByteArray?) = prefs.edit {
        putString(KEY_LINK_CODE, code)
        putString(KEY_LINK_KEY, key?.let { Base64.encodeToString(it, Base64.NO_WRAP) })
    }

    /** Decibels added to what this phone hears, to make up for the difference between microphones. */
    var linkAdjust: Float
        get() = prefs.getFloat(KEY_LINK_ADJUST, USUAL_ADJUST)
        set(value) = prefs.edit { putFloat(KEY_LINK_ADJUST, value) }

    /** Whether the phone's own echo canceller helps to hear the phrase over music. Null until it was tried. */
    var phoneCancellerHelps: Boolean?
        get() = if (prefs.contains(KEY_CANCELLER)) prefs.getBoolean(KEY_CANCELLER, false) else null
        set(value) = prefs.edit { if (value == null) remove(KEY_CANCELLER) else putBoolean(KEY_CANCELLER, value) }

    /** This phone, as other devices see it. */
    val device: Device
        get() {
            var id = prefs.getLong(KEY_DEVICE, 0)
            if (id == 0L) {
                id = SecureRandom().nextLong()
                prefs.edit { putLong(KEY_DEVICE, id) }
            }
            val name = Settings.Global.getString(context.contentResolver, Settings.Global.DEVICE_NAME)
            return Device(id, DeviceKind.PHONE, name?.takeIf(String::isNotBlank) ?: Build.MODEL)
        }

    // Android holds listeners only weakly, so it has to be kept here.
    private var listener: SharedPreferences.OnSharedPreferenceChangeListener? = null

    /** Lets the running service pick up changes without a restart. */
    fun onChanged(block: (() -> Unit)?) {
        listener?.let(prefs::unregisterOnSharedPreferenceChangeListener)
        listener = block?.let { callback ->
            SharedPreferences.OnSharedPreferenceChangeListener { _, key -> if (key in LIVE) callback() }
                .also(prefs::registerOnSharedPreferenceChangeListener)
        }
    }

    private companion object {
        const val KEY_THRESHOLD = "threshold"
        const val KEY_VOICE_THRESHOLD = "voice_threshold"
        const val KEY_CANCELLER = "canceller_helps"
        const val KEY_LISTENING = "listening"
        const val KEY_ONE_BREATH = "one_breath"
        const val KEY_LINK_ON = "link_on"
        const val KEY_LINK_KEY = "link_key"
        const val KEY_LINK_CODE = "link_code"
        const val KEY_LINK_ADJUST = "link_adjust"
        const val KEY_DEVICE = "device_id"
        val LIVE = setOf(KEY_THRESHOLD, KEY_VOICE_THRESHOLD, KEY_LINK_ON, KEY_LINK_KEY)

        /** Chosen by the user for this phone and laptop; used until they are calibrated. */
        const val USUAL_ADJUST = 10f

        const val STRICT = 0.7f
        const val EAGER = 0.1f
        const val VOICE_STRICT = 0.8f
        const val VOICE_EAGER = 0.55f
    }
}
