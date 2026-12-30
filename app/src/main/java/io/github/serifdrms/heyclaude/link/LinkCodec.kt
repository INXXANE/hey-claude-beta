// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.link

import java.nio.ByteBuffer
import java.security.GeneralSecurityException
import java.security.MessageDigest
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec

/** The order is part of the format, so new messages go at the end. */
enum class LinkMessage {
    /** "I'm here": [LinkCodec.Packet.value] is the loudness correction, subject the training tag. */
    HELLO,
    HELLO_BACK,
    BYE,

    /** The phrase was heard: value is the loudness, subject the correction to add to it. */
    HEARD,

    /** Subject is the device that answers. */
    WINNER,

    /** Value 1 starts measuring how the microphones differ, 0 ends it. */
    CALIBRATE,

    /** The device in subject should correct its loudness by value from now on. */
    ADJUST,
}

enum class DeviceKind { PHONE, LAPTOP }

data class Device(val id: Long, val kind: DeviceKind, val name: String)

/**
 * What paired devices send each other. Every message is signed, and voice training is encrypted,
 * with keys made from the pairing code. LinkCodec.cs in the laptop app does exactly the same.
 */
class LinkCodec(key: ByteArray) {

    class Packet(
        val message: LinkMessage,
        val from: Device,
        val time: Long,
        val value: Float = 0f,
        val subject: Long = 0,
    )

    private val signKey = SecretKeySpec(key, HMAC)
    private val voiceKey = SecretKeySpec(sign("hey-claude-voice".toByteArray()), "AES")

    fun write(p: Packet): ByteArray {
        val name = shorten(p.from.name)
        val body = ByteBuffer.allocate(HEAD + name.size).put(MAGIC)
            .put(p.message.ordinal.toByte()).put(p.from.kind.ordinal.toByte())
            .putLong(p.from.id).putLong(p.time).putFloat(p.value).putLong(p.subject)
            .put(name.size.toByte()).put(name).array()
        return body + sign(body).copyOf(SIGNATURE)
    }

    /** Null for anything that wasn't sent by a paired device. */
    fun read(bytes: ByteArray, size: Int): Packet? {
        val length = size - SIGNATURE
        if (length !in HEAD..HEAD + MAX_NAME) return null
        val body = bytes.copyOf(length)
        if (!MessageDigest.isEqual(sign(body).copyOf(SIGNATURE), bytes.copyOfRange(length, size))) return null
        val b = ByteBuffer.wrap(body)
        if (!ByteArray(4).also(b::get).contentEquals(MAGIC)) return null
        val message = LinkMessage.entries.getOrNull(b.get().toInt()) ?: return null
        val kind = DeviceKind.entries.getOrNull(b.get().toInt()) ?: return null
        val id = b.long
        val time = b.long
        val value = b.float
        val subject = b.long
        if (b.get().toInt() != b.remaining() || !value.isFinite()) return null
        return Packet(message, Device(id, kind, String(body, HEAD, length - HEAD)), time, value, subject)
    }

    fun encrypt(plain: ByteArray): ByteArray {
        val nonce = ByteArray(NONCE).also(SecureRandom()::nextBytes)
        return nonce + cipher(Cipher.ENCRYPT_MODE, nonce).doFinal(plain)
    }

    /** Throws [GeneralSecurityException] for anything that a paired device didn't encrypt. */
    fun decrypt(bytes: ByteArray): ByteArray {
        if (bytes.size < NONCE) throw GeneralSecurityException("Too short")
        return cipher(Cipher.DECRYPT_MODE, bytes.copyOf(NONCE)).doFinal(bytes, NONCE, bytes.size - NONCE)
    }

    private fun cipher(mode: Int, nonce: ByteArray) =
        Cipher.getInstance("AES/GCM/NoPadding").apply { init(mode, voiceKey, GCMParameterSpec(128, nonce)) }

    private fun sign(body: ByteArray) = Mac.getInstance(HMAC).apply { init(signKey) }.doFinal(body)

    /** Cuts a long name without splitting a character. */
    private fun shorten(name: String): ByteArray {
        var text = name
        while (text.toByteArray().size > MAX_NAME) text = text.dropLast(1)
        return text.toByteArray()
    }

    companion object {
        const val CODE_DIGITS = 8
        const val MAX_PACKET = 128
        private const val HMAC = "HmacSHA256"
        private val MAGIC = "HCL2".toByteArray()
        private const val HEAD = 35
        private const val MAX_NAME = 40
        private const val SIGNATURE = 16
        private const val NONCE = 12

        /** Slow on purpose, so the short code is harder to guess. Not for the main thread. */
        fun keyFrom(code: String): ByteArray = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256")
            .generateSecret(PBEKeySpec(code.toCharArray(), "hey-claude-link-1".toByteArray(), 100_000, 256)).encoded

        fun newCode(): String = "%08d".format(SecureRandom().nextInt(100_000_000))
    }
}
