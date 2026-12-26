package pl.telmic

import android.content.Context
import android.content.SharedPreferences
import pl.telmic.audio.MicProfile
import pl.telmic.net.ConnectionMode

/** Ostatnio połączony komputer (telefon): szybkie ponowne połączenie jednym dotknięciem. */
data class RecentPc(
    val ip: String,
    val port: Int,
    val name: String,
    val lastSeenMs: Long,
    val transport: String // "wifi" | "usb"
)

/** Ustawienia użytkownika (tryb, profil, jakość, bateria, ostatnie komputery). Trzymane lokalnie. */
class Settings(context: Context) {
    private val prefs: SharedPreferences =
        context.getSharedPreferences("telmic-settings", Context.MODE_PRIVATE)

    var mode: ConnectionMode
        get() = try { ConnectionMode.valueOf(prefs.getString("mode", ConnectionMode.AUTO.name)!!) }
                catch (_: Exception) { ConnectionMode.AUTO }
        set(v) = prefs.edit().putString("mode", v.name).apply()

    var profile: MicProfile
        get() = try { MicProfile.valueOf(prefs.getString("profile", MicProfile.TALK.name)!!) }
                catch (_: Exception) { MicProfile.TALK }
        set(v) = prefs.edit().putString("profile", v.name).apply()

    var bitrate: Int
        get() = prefs.getInt("bitrate", 32000)
        set(v) = prefs.edit().putInt("bitrate", v).apply()

    var alwaysTransmit: Boolean
        get() = prefs.getBoolean("alwaysTransmit", false)
        set(v) = prefs.edit().putBoolean("alwaysTransmit", v).apply()

    var wifiLock: Boolean
        // Domyślnie WŁĄCZONE: przy zgaszonym ekranie system potrafi usypiać Wi-Fi,
        // co objawia się przycięciami dźwięku w paczkach. Kosztem jest wyższe zużycie baterii.
        get() = prefs.getBoolean("wifiLock", true)
        set(v) = prefs.edit().putBoolean("wifiLock", v).apply()

    /**
     * true (domyślnie): ekran może się normalnie wygasić podczas nadawania
     * (oszczędzanie baterii; CPU trzyma tylko partial wake lock w trakcie transmisji).
     * false: ekran zostaje zapalony, dopóki trwa połączenie.
     */
    var screenOffOk: Boolean
        get() = prefs.getBoolean("screenOffOk", true)
        set(v) = prefs.edit().putBoolean("screenOffOk", v).apply()

    /** Wzmocnienie mikrofonu na telefonie w procentach (50–200, domyślnie 100). */
    var micGainPercent: Int
        get() = prefs.getInt("micGainPercent", 100).coerceIn(50, 200)
        set(v) = prefs.edit().putInt("micGainPercent", v.coerceIn(50, 200)).apply()

    var phoneName: String
        get() = prefs.getString("phoneName", "") ?: ""
        set(v) = prefs.edit().putString("phoneName", v).apply()

    var manualIp: String
        get() = prefs.getString("manualIp", "") ?: ""
        set(v) = prefs.edit().putString("manualIp", v).apply()

    // ---------- Ostatnie komputery + preferowany cel szybkiego połączenia ----------

    companion object {
        private const val KEY_RECENT = "recentPcs"
        private const val KEY_PREF_IP = "preferredIp"
        private const val KEY_PREF_PORT = "preferredPort"
        private const val KEY_PREF_TRANSPORT = "preferredTransport"
        private const val MAX_RECENT = 5
    }

    private fun cleanName(name: String): String =
        name.replace("|", " ").replace(";", " ").trim()

    /** Zapisz/odśwież wpis na liście ostatnich komputerów (najnowsze pierwsze, maks. 5). */
    fun addRecentPc(ip: String, port: Int, name: String, transport: String) {
        if (ip.isBlank()) return
        val entry = RecentPc(
            ip = ip,
            port = if (port > 0) port else 52341,
            name = cleanName(name).ifBlank { if (transport == "usb") "Kabel USB" else "Komputer" },
            lastSeenMs = System.currentTimeMillis(),
            transport = if (transport == "usb") "usb" else "wifi"
        )
        val list = recentPcs().filterNot { it.ip == entry.ip && it.transport == entry.transport }
            .toMutableList()
        list.add(0, entry)
        saveRecent(list.take(MAX_RECENT))
    }

    fun recentPcs(): List<RecentPc> {
        val raw = prefs.getString(KEY_RECENT, "") ?: ""
        if (raw.isBlank()) return emptyList()
        return raw.split(";").mapNotNull { part ->
            val f = part.split("|")
            if (f.size != 5) return@mapNotNull null
            val ip = f[0].trim()
            val port = f[1].toIntOrNull() ?: 52341
            val last = f[3].toLongOrNull() ?: 0L
            if (ip.isBlank() || last <= 0L) return@mapNotNull null
            RecentPc(ip, port, f[2].trim(), last, f[4].trim())
        }.sortedByDescending { it.lastSeenMs }
    }

    fun removeRecentPc(entry: RecentPc) {
        saveRecent(recentPcs().filterNot { it.ip == entry.ip && it.transport == entry.transport })
    }

    fun clearRecentPcs() {
        prefs.edit().remove(KEY_RECENT).apply()
    }

    private fun saveRecent(list: List<RecentPc>) {
        val raw = list.joinToString(";") { e ->
            listOf(e.ip, e.port.toString(), cleanName(e.name), e.lastSeenMs.toString(), e.transport)
                .joinToString("|")
        }
        prefs.edit().putString(KEY_RECENT, raw).apply()
    }

    /** Cel wybrany przez użytkownika z listy „Ostatnie komputery” — próbujemy go przed mDNS. */
    fun setPreferred(entry: RecentPc) {
        prefs.edit()
            .putString(KEY_PREF_IP, entry.ip)
            .putInt(KEY_PREF_PORT, entry.port)
            .putString(KEY_PREF_TRANSPORT, entry.transport)
            .apply()
    }

    fun preferredPc(): RecentPc? {
        val ip = prefs.getString(KEY_PREF_IP, null)?.takeIf { it.isNotBlank() } ?: return null
        return RecentPc(
            ip = ip,
            port = prefs.getInt(KEY_PREF_PORT, 52341),
            name = "",
            lastSeenMs = 0L,
            transport = prefs.getString(KEY_PREF_TRANSPORT, "wifi") ?: "wifi"
        )
    }
}
