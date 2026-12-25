package pl.telmic

import android.content.Context
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.SecretKey
import javax.crypto.spec.SecretKeySpec

/**
 * Przechowuje sekret parowania (shared_secret) i przypięty odcisk certyfikatu PC.
 * Sekret jest szyfrowany kluczem AES-256-GCM z Android Keystore (nieekstrahowalny),
 * szyfrogram leży w SharedPreferences. Bez chmury, bez kont.
 */
class KeystoreVault(context: Context) {

    private val prefs: SharedPreferences =
        context.getSharedPreferences("telmic-vault", Context.MODE_PRIVATE)

    private fun keyStoreKey(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore")
        ks.load(null)
        val alias = "telmic-shared-secret"
        if (!ks.containsAlias(alias)) {
            val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
            val spec = KeyGenParameterSpec.Builder(
                alias,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build()
            gen.init(spec)
            gen.generateKey()
        }
        val key = ks.getKey(alias, null)
        // Uwaga: klucz z Android Keystore NIE jest SecretKeySpec — używamy typu SecretKey.
        return key as SecretKey
    }

    fun saveSharedSecret(secret: ByteArray) {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, keyStoreKey())
        val iv = cipher.iv
        val ct = cipher.doFinal(secret)
        prefs.edit()
            .putString("secret_iv", encode(iv))
            .putString("secret_ct", encode(ct))
            .apply()
    }

    fun loadSharedSecret(): ByteArray? {
        val iv = decode(prefs.getString("secret_iv", null) ?: return null)
        val ct = decode(prefs.getString("secret_ct", null) ?: return null)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, keyStoreKey(), GCMParameterSpec(128, iv))
        return cipher.doFinal(ct)
    }

    fun clearSharedSecret() {
        prefs.edit().remove("secret_iv").remove("secret_ct").apply()
    }

    fun savePinnedCertFingerprint(sha256Hex: String) {
        prefs.edit().putString("pc_cert_sha256", sha256Hex).apply()
    }

    fun loadPinnedCertFingerprint(): String? =
        prefs.getString("pc_cert_sha256", null)

    fun saveLastKnownIp(ip: String) {
        prefs.edit().putString("last_ip", ip).apply()
    }

    fun loadLastKnownIp(): String? = prefs.getString("last_ip", null)

    fun savePcName(name: String) {
        prefs.edit().putString("pc_name", name).apply()
    }

    fun loadPcName(): String? = prefs.getString("pc_name", null)

    private fun encode(b: ByteArray): String =
        android.util.Base64.encodeToString(b, android.util.Base64.NO_WRAP)

    private fun decode(s: String): ByteArray =
        android.util.Base64.decode(s, android.util.Base64.NO_WRAP)
}
