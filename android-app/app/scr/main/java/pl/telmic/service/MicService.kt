package pl.telmic.service

import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.wifi.WifiManager
import android.os.Build
import android.os.IBinder
import android.os.PowerManager
import androidx.core.app.NotificationCompat
import pl.telmic.AppState
import pl.telmic.KeystoreVault
import pl.telmic.R
import pl.telmic.Settings
import pl.telmic.net.ConnectionManager
import pl.telmic.net.ConnectionState

/**
 * Usługa pierwszoplanowa typu microphone.
 * ZASADA (Android 17): usługę wolno startować tylko, gdy ekran aplikacji jest
 * widoczny — robi to MainActivity po naciśnięciu „Połącz". Nie startujemy z tła
 * ani po restarcie (system na to nie pozwala).
 *
 * Partial wake lock trzymamy wyłącznie podczas nadawania. Udostępnia ją też
 * opcja Wi-Fi lock (domyślnie wyłączona — patrz ustawienia).
 */
class MicService : Service() {

    private lateinit var manager: ConnectionManager
    private lateinit var settings: Settings
    private var wakeLock: PowerManager.WakeLock? = null
    private var wakeLockType: Int = PowerManager.PARTIAL_WAKE_LOCK
    private var wifiLock: WifiManager.WifiLock? = null
    private var lastState: ConnectionState = ConnectionState.Idle

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        instance = this
        settings = Settings(this)
        val vault = KeystoreVault(this)
        manager = ConnectionManager(
            context = this,
            vault = vault,
            onState = { st ->
                lastState = st
                AppState.setState(st)
                applyLocks(st)
                updateNotification()
            },
            onLevel = { AppState.setLevel(it) },
            onSystemMuted = { AppState.setSystemMuted(it) },
            onTransport = { AppState.setTransport(it) },
            onLatency = { AppState.setLatency(it) },
            onPcName = { AppState.setPcName(it) },
            onDeviceSeen = { ip, port, name, tr -> settings.addRecentPc(ip, port, name, tr) }
        )
        applySettingsToManager()
        createChannel()
        startForegroundCompat(buildNotification())
    }

    private fun applySettingsToManager() {
        manager.mode = settings.mode
        manager.profile = settings.profile
        manager.bitrate = settings.bitrate
        manager.alwaysTransmit = settings.alwaysTransmit
        manager.micGain = settings.micGainPercent / 100f
        manager.phoneName = settings.phoneName.trim()
        val ip = settings.manualIp.trim()
        if (ip.isNotEmpty()) {
            try { manager.manualAddress = java.net.InetAddress.getByName(ip) } catch (_: Exception) {}
        }
        settings.preferredPc()?.let { pref ->
            manager.setPreferredTarget(pref.ip, pref.port, pref.transport)
        }
        manager.recentTargets = settings.recentPcs().mapNotNull { e ->
            try { java.net.InetAddress.getByName(e.ip) to e.port } catch (_: Exception) { null }
        }
    }

    /** Wywoływane z UI po zmianie ustawień (ten sam proces). */
    fun refreshSettingsFromUi() {
        applySettingsToManager()
        applyLocks(lastState)
    }

    fun connectionManager(): ConnectionManager = manager

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        when (intent?.action) {
            ACTION_START -> {
                applySettingsToManager()
                manager.connect()
            }
            ACTION_STOP -> {
                manager.disconnect()
                AppState.reset()
                stopForeground(STOP_FOREGROUND_REMOVE)
                stopSelf()
            }
            ACTION_TOGGLE_MUTE -> {
                val newMuted = !manager.isMuted()
                manager.setMuted(newMuted)
                AppState.setMuted(newMuted)
                updateNotification()
            }
        }
        // NOT_STICKY: Android 17 nie pozwala restartować usługi mikrofonowej z tła,
        // a „zombie” po restarcie tylko trzymałaby powiadomienie bez połączenia.
        return START_NOT_STICKY
    }

    override fun onDestroy() {
        try { manager.disconnect() } catch (_: Exception) {}
        releaseLocks()
        if (instance === this) instance = null
        super.onDestroy()
    }

    // ---------- Blokady (bateria) ----------
    private fun applyLocks(st: ConnectionState) {
        val streaming = st is ConnectionState.Streaming
        if (streaming) acquireLocks() else releaseLocks()
    }

    private fun acquireLocks() {
        // screenOffOk=true: tylko PARTIAL (ekran może się wygasić — oszczędzanie baterii).
        // screenOffOk=false: SCREEN_DIM trzyma też ekran (użytkownik tego chce).
        @Suppress("DEPRECATION")
        val wantedType = if (settings.screenOffOk) PowerManager.PARTIAL_WAKE_LOCK
            else PowerManager.SCREEN_DIM_WAKE_LOCK
        if (wakeLockType != wantedType) {
            try { if (wakeLock?.isHeld == true) wakeLock?.release() } catch (_: Exception) {}
            wakeLock = null
            wakeLockType = wantedType
        }
        if (wakeLock == null) {
            val pm = getSystemService(Context.POWER_SERVICE) as PowerManager
            wakeLock = pm.newWakeLock(wakeLockType, "TelMic:transmitting")
        }
        if (wakeLock?.isHeld != true) wakeLock?.acquire()
        if (!settings.wifiLock) {
            try { if (wifiLock?.isHeld == true) wifiLock?.release() } catch (_: Exception) {}
            wifiLock = null
        }
        if (settings.wifiLock && wifiLock == null) {
            val wm = applicationContext.getSystemService(Context.WIFI_SERVICE) as WifiManager
            @Suppress("DEPRECATION")
            wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "TelMic:wifi")
            wifiLock?.acquire()
        }
    }

    private fun releaseLocks() {
        try { if (wakeLock?.isHeld == true) wakeLock?.release() } catch (_: Exception) {}
        try { if (wifiLock?.isHeld == true) wifiLock?.release() } catch (_: Exception) {}
        wifiLock = null
    }

    // ---------- Powiadomienie ----------
    private fun createChannel() {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        val ch = NotificationChannel(CHANNEL_ID, getString(R.string.notif_channel_name), NotificationManager.IMPORTANCE_LOW)
        ch.description = getString(R.string.notif_channel_desc)
        ch.setShowBadge(false)
        nm.createNotificationChannel(ch)
    }

    private fun buildNotification(): Notification {
        val openIntent = PendingIntent.getActivity(
            this, 0,
            Intent(this, pl.telmic.MainActivity::class.java).apply {
                flags = Intent.FLAG_ACTIVITY_SINGLE_TOP or Intent.FLAG_ACTIVITY_CLEAR_TOP
            },
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val muted = manager.isMuted()
        val text = when {
            AppState.systemMuted.value -> getString(R.string.mic_in_use_by_system)
            muted -> getString(R.string.notif_muted)
            lastState is ConnectionState.Streaming -> getString(R.string.notif_text)
            else -> getString(R.string.state_connected)
        }
        val textShown = if (settings.screenOffOk && lastState is ConnectionState.Streaming && !muted) {
            "$text • ekran może być zgaszony"
        } else text
        val builder = NotificationCompat.Builder(this, CHANNEL_ID)
            .setSmallIcon(R.drawable.ic_stat_mic)
            .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setContentTitle(getString(R.string.notif_title))
            .setContentText(textShown)
            .setContentIntent(openIntent)
            .setOngoing(true)
            .setSilent(true)
        val muteIntent = PendingIntent.getService(
            this, 1,
            Intent(this, MicService::class.java).setAction(ACTION_TOGGLE_MUTE),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        val stopIntent = PendingIntent.getService(
            this, 2,
            Intent(this, MicService::class.java).setAction(ACTION_STOP),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        builder.addAction(
            0,
            getString(if (muted) R.string.notif_action_unmute else R.string.notif_action_mute),
            muteIntent
        )
        builder.addAction(0, getString(R.string.notif_action_stop), stopIntent)
        return builder.build()
    }

    private fun updateNotification() {
        val nm = getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.notify(NOTIF_ID, buildNotification())
    }

    private fun startForegroundCompat(n: Notification) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIF_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE)
        } else {
            startForeground(NOTIF_ID, n)
        }
    }

    companion object {
        const val CHANNEL_ID = "telmic-mic"
        const val NOTIF_ID = 1001
        const val ACTION_START = "pl.telmic.action.START"
        const val ACTION_STOP = "pl.telmic.action.STOP"
        const val ACTION_TOGGLE_MUTE = "pl.telmic.action.TOGGLE_MUTE"

        @Volatile var instance: MicService? = null

        fun startIntent(ctx: Context): Intent =
            Intent(ctx, MicService::class.java).setAction(ACTION_START)

        fun stopIntent(ctx: Context): Intent =
            Intent(ctx, MicService::class.java).setAction(ACTION_STOP)
    }
}
