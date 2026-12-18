package com.csquaredsolutions.aiannounce

import android.content.Context
import android.content.SharedPreferences
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import org.json.JSONArray
import org.json.JSONObject
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

// What the pairing QR code carries: where the PC is, the pin of its certificate, a one-time code.
data class PairingInfo(val pc: String, val hosts: List<String>, val port: Int, val pin: String, val code: String) {
    companion object {
        fun parse(link: String): PairingInfo? {
            val text = link.trim()
            val data = when {
                text.startsWith("aiannounce://pair?d=") -> text.substringAfter("d=").substringBefore('&')
                text.startsWith("{") -> null
                else -> return null
            }
            val json = runCatching {
                if (data == null) JSONObject(text)
                else JSONObject(String(Base64.decode(data, Base64.URL_SAFE or Base64.NO_PADDING or Base64.NO_WRAP), Charsets.UTF_8))
            }.getOrNull() ?: return null
            return fromJson(json)
        }

        fun fromJson(json: JSONObject): PairingInfo? {
            if (json.optInt("v") != 1) return null
            val hosts = json.optJSONArray("hosts")?.let { a -> (0 until a.length()).map { a.optString(it) }.filter(::validHost) } ?: emptyList()
            val port = json.optInt("port")
            val pin = json.optString("pin")
            val code = json.optString("code")
            if (hosts.isEmpty() || port !in 1..65535 || pin.length != 44 || code.length < 16) return null
            return PairingInfo(json.optString("pc", "PC"), hosts, port, pin, code)
        }

        // an IPv4 address or a DNS name; nothing that could smuggle a path or credentials into a URL
        fun validHost(h: String) = h.isNotEmpty() && h.length <= 253 && h.all { it.isLetterOrDigit() || it == '.' || it == '-' }
    }
}

// A paired PC: its addresses, the certificate pin, and this phone's token for it.
data class Connection(val pc: String, val hosts: List<String>, val port: Int, val pin: String, val deviceId: String, val token: String)

// The token is encrypted with an AES key that never leaves the Android Keystore.
// One per paired PC; the first PC keeps the file it had before there could be several.
class SecureStore(context: Context, id: String) {
    private val prefs = context.getSharedPreferences(if (id == "main") "connection" else "connection_$id", Context.MODE_PRIVATE)

    private fun key(): SecretKey {
        val ks = KeyStore.getInstance("AndroidKeyStore").apply { load(null) }
        (ks.getKey(ALIAS, null) as? SecretKey)?.let { return it }
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore")
        gen.init(
            KeyGenParameterSpec.Builder(ALIAS, KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build(),
        )
        return gen.generateKey()
    }

    private fun encrypt(plain: String): String {
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key())
        val out = cipher.iv + cipher.doFinal(plain.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(out, Base64.NO_WRAP)
    }

    private fun decrypt(stored: String): String? = runCatching {
        val all = Base64.decode(stored, Base64.NO_WRAP)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key(), GCMParameterSpec(128, all, 0, 12))
        String(cipher.doFinal(all, 12, all.size - 12), Charsets.UTF_8)
    }.getOrNull()

    fun save(c: Connection) {
        prefs.edit()
            .putString("pc", c.pc)
            .putString("hosts", JSONArray(c.hosts).toString())
            .putInt("port", c.port)
            .putString("pin", c.pin)
            .putString("deviceId", c.deviceId)
            .putString("token", encrypt(c.token))
            .apply()
    }

    fun load(): Connection? {
        val token = prefs.getString("token", null)?.let(::decrypt) ?: return null
        val hosts = runCatching { JSONArray(prefs.getString("hosts", "[]")) }.getOrNull()?.let { a -> (0 until a.length()).map { a.optString(it) } } ?: return null
        val extra = prefs.getString("extraHost", null)?.takeIf { PairingInfo.validHost(it) }
        return Connection(
            prefs.getString("pc", "PC") ?: "PC",
            (listOfNotNull(extra) + hosts).distinct(),
            prefs.getInt("port", 0),
            prefs.getString("pin", "") ?: "",
            prefs.getString("deviceId", "") ?: "",
            token,
        )
    }

    var lastGoodHost: String?
        get() = prefs.getString("lastGoodHost", null)
        set(v) = prefs.edit().putString("lastGoodHost", v).apply()

    // An address you typed yourself (a Tailscale name, a new LAN address), tried first.
    var extraHost: String?
        get() = prefs.getString("extraHost", null)
        set(v) = prefs.edit().putString("extraHost", v?.takeIf { PairingInfo.validHost(it) }).apply()

    fun clear() = prefs.edit().clear().apply()

    companion object {
        private const val ALIAS = "aiannounce_token_key"
    }
}

// The phone's own preferences: notifications, sounds, app lock.
class Prefs(context: Context) {
    val raw: SharedPreferences = context.getSharedPreferences("prefs", Context.MODE_PRIVATE)

    fun enabled(category: String) = raw.getBoolean("on_$category", true)
    fun setEnabled(category: String, on: Boolean) = raw.edit().putBoolean("on_$category", on).apply()

    // null: the system default notification sound; "": silent
    fun sound(category: String): String? = raw.getString("sound_$category", null)
    fun setSound(category: String, uri: String?) = raw.edit().putString("sound_$category", uri).putInt("ver_$category", version(category) + 1).apply()
    fun vibrate(category: String) = raw.getBoolean("vib_$category", true)
    fun setVibrate(category: String, on: Boolean) = raw.edit().putBoolean("vib_$category", on).putInt("ver_$category", version(category) + 1).apply()
    fun version(category: String) = raw.getInt("ver_$category", 0)

    // Silence: notifications still arrive, without sound or vibration.
    var silent: Boolean
        get() = raw.getBoolean("silent", false)
        set(v) = raw.edit().putBoolean("silent", v).apply()

    // Paused: nothing is posted until this time (Long.MAX_VALUE: until turned back on).
    var pausedUntil: Long
        get() = raw.getLong("pausedUntil", 0)
        set(v) = raw.edit().putLong("pausedUntil", v).apply()
    val paused get() = System.currentTimeMillis() < pausedUntil

    var appLock: Boolean
        get() = raw.getBoolean("appLock", true)
        set(v) = raw.edit().putBoolean("appLock", v).apply()

    var hideInRecents: Boolean
        get() = raw.getBoolean("hideInRecents", true)
        set(v) = raw.edit().putBoolean("hideInRecents", v).apply()

    var keepConnected: Boolean
        get() = raw.getBoolean("keepConnected", true)
        set(v) = raw.edit().putBoolean("keepConnected", v).apply()

    // Allow/Deny buttons on permission notifications (they still ask you to unlock first).
    var quickAnswers: Boolean
        get() = raw.getBoolean("quickAnswers", true)
        set(v) = raw.edit().putBoolean("quickAnswers", v).apply()
}
