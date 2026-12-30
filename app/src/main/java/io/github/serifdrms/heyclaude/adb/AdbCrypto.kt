// Part of Hey Claude Beta, a changed version of hey-claude-android by Ömer Şerif Durmuş (Apache-2.0). See NOTICE.
package io.github.serifdrms.heyclaude.adb

import android.content.Context
import org.bouncycastle.cert.jcajce.JcaX509CertificateConverter
import org.bouncycastle.cert.jcajce.JcaX509v3CertificateBuilder
import org.bouncycastle.asn1.x500.X500Name
import org.bouncycastle.operator.jcajce.JcaContentSignerBuilder
import java.io.File
import java.math.BigInteger
import java.security.KeyFactory
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.PrivateKey
import java.security.cert.Certificate
import java.security.cert.CertificateFactory
import java.security.spec.PKCS8EncodedKeySpec
import java.util.Date

/**
 * The key and certificate this phone shows to its own wireless-debugging daemon. Made once and
 * kept, so the user pairs a single time and updates of the app don't change that.
 */
object AdbCrypto {

    private const val SUBJECT = "CN=HeyClaude"

    private fun keyFile(context: Context) = File(context.filesDir, "adb_key.pk8")
    private fun certFile(context: Context) = File(context.filesDir, "adb_cert.der")

    /** Without a key, the phone can't have been paired yet. */
    fun exists(context: Context): Boolean = keyFile(context).exists() && certFile(context).exists()

    fun load(context: Context): Pair<PrivateKey, Certificate> {
        val keyFile = keyFile(context)
        val certFile = certFile(context)
        if (keyFile.exists() && certFile.exists()) {
            runCatching {
                val key = KeyFactory.getInstance("RSA")
                    .generatePrivate(PKCS8EncodedKeySpec(keyFile.readBytes()))
                val cert = certFile.inputStream().use {
                    CertificateFactory.getInstance("X.509").generateCertificate(it)
                }
                return key to cert
            }
        }
        return create(keyFile, certFile)
    }

    private fun create(keyFile: File, certFile: File): Pair<PrivateKey, Certificate> {
        val pair = KeyPairGenerator.getInstance("RSA").apply { initialize(2048) }.generateKeyPair()
        val cert = certificateFor(pair)
        keyFile.writeBytes(pair.private.encoded)
        certFile.writeBytes(cert.encoded)
        return pair.private to cert
    }

    private fun certificateFor(pair: KeyPair): Certificate {
        val name = X500Name(SUBJECT)
        val from = Date(System.currentTimeMillis() - 1000L * 60 * 60)
        val until = Date(System.currentTimeMillis() + 1000L * 60 * 60 * 24 * 365 * 30)
        val builder = JcaX509v3CertificateBuilder(
            name, BigInteger.valueOf(System.currentTimeMillis()), from, until, name, pair.public,
        )
        val signer = JcaContentSignerBuilder("SHA512withRSA").build(pair.private)
        return JcaX509CertificateConverter().getCertificate(builder.build(signer))
    }
}
