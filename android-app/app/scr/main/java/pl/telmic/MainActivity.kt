package pl.telmic

import android.Manifest
import android.app.Activity
import android.content.ContextWrapper
import android.view.WindowManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.PowerManager
import android.provider.Settings as AndroidSettings
import android.widget.Toast
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.border
import androidx.compose.material.icons.automirrored.filled.ArrowBack
import androidx.compose.material.icons.filled.Check
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.Mic
import androidx.compose.material.icons.filled.MicOff
import androidx.compose.material.icons.filled.PlayArrow
import androidx.compose.material.icons.filled.PowerSettingsNew
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material.icons.filled.Refresh
import androidx.compose.material.icons.filled.Settings
import androidx.compose.material.icons.filled.Usb
import androidx.compose.material.icons.filled.Wifi
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Card
import androidx.compose.material3.CardDefaults
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Scaffold
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TopAppBar
import androidx.compose.material3.TopAppBarDefaults
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.content.ContextCompat
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import pl.telmic.audio.MicProfile
import pl.telmic.net.ConnectionMode
import pl.telmic.net.ConnectionState
import pl.telmic.service.MicService

private const val PERM_LOCAL_NETWORK = "android.permission.ACCESS_LOCAL_NETWORK"

class MainActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        setContent {
            MaterialTheme(colorScheme = darkColorScheme(
                primary = Color(0xFF2DD4BF), onPrimary = Color(0xFF052E2B),
                secondary = Color(0xFF7DD3FC), background = Color(0xFF07090F),
                surface = Color(0xFF111827), surfaceVariant = Color(0xFF16233A),
                onSurface = Color.White, onSurfaceVariant = Color(0xFF9FB3C8),
                outline = Color(0xFF2A3D5C), error = Color(0xFFFF6B6B)
            )) {
                TelMicApp()
            }
        }
    }
}

private enum class Screen { STATUS, SETTINGS, HELP, BATTERY }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun TelMicApp() {
    val context = LocalContext.current
    val settings = remember { Settings(context) }
    val vault = remember { KeystoreVault(context) }
    var screen by remember { mutableStateOf(Screen.STATUS) }

    val state by AppState.state.collectAsState()
    val level by AppState.level.collectAsState()
    val muted by AppState.muted.collectAsState()
    val systemMuted by AppState.systemMuted.collectAsState()
    val transport by AppState.transport.collectAsState()
    val latency by AppState.latencyMs.collectAsState()
    val pcName by AppState.pcName.collectAsState()

    var localNetDeniedDialog by remember { mutableStateOf(false) }
    var pendingConnect by remember { mutableStateOf(false) }
    var pairConfirmSent by remember { mutableStateOf(false) }
    var pairSlowHint by remember { mutableStateOf(false) }

    LaunchedEffect(state) {
        if (state !is ConnectionState.WaitingPair) {
            pairConfirmSent = false
            pairSlowHint = false
        }
    }
    LaunchedEffect(pairConfirmSent) {
        if (pairConfirmSent) {
            kotlinx.coroutines.delay(8000)
            pairSlowHint = true
        }
    }

    fun startServiceNow() {
        val intent = MicService.startIntent(context)
        ContextCompat.startForegroundService(context, intent)
    }

    val localNetLauncher = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { granted ->
        if (pendingConnect) {
            pendingConnect = false
            if (!granted && Build.VERSION.SDK_INT >= 37 && settings.mode == ConnectionMode.WIFI_ONLY) {
                localNetDeniedDialog = true
            } else {
                if (!granted) {
                    Toast.makeText(context, R.string.localnet_needed_wifi, Toast.LENGTH_LONG).show()
                }
                startServiceNow()
            }
        }
    }

    val essentialLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestMultiplePermissions()
    ) { results ->
        val micOk = results[Manifest.permission.RECORD_AUDIO] == true
        if (!pendingConnect) return@rememberLauncherForActivityResult
        if (!micOk) {
            pendingConnect = false
            Toast.makeText(context, R.string.mic_permission_needed, Toast.LENGTH_LONG).show()
            return@rememberLauncherForActivityResult
        }
        // Mikrofon jest — przed startem domknij zgodę na sieć lokalną (tryby z Wi-Fi).
        val grantedNow = ContextCompat.checkSelfPermission(
            context, PERM_LOCAL_NETWORK
        ) == PackageManager.PERMISSION_GRANTED
        if (Build.VERSION.SDK_INT >= 37 && settings.mode != ConnectionMode.USB_ONLY && !grantedNow) {
            localNetLauncher.launch(PERM_LOCAL_NETWORK) // pendingConnect zostaje true
        } else {
            pendingConnect = false
            startServiceNow()
        }
    }

    fun hasPermission(perm: String): Boolean =
        ContextCompat.checkSelfPermission(context, perm) == PackageManager.PERMISSION_GRANTED

    fun connectTapped() {
        val essential = mutableListOf(Manifest.permission.RECORD_AUDIO)
        if (Build.VERSION.SDK_INT >= 33 && !hasPermission(Manifest.permission.POST_NOTIFICATIONS)) {
            essential += Manifest.permission.POST_NOTIFICATIONS
        }
        val missing = essential.filter { !hasPermission(it) }
        if (missing.isNotEmpty()) {
            pendingConnect = true
            essentialLauncher.launch(missing.toTypedArray())
            return
        }
        if (Build.VERSION.SDK_INT >= 37 && settings.mode != ConnectionMode.USB_ONLY && !hasPermission(PERM_LOCAL_NETWORK)) {
            // Android 17: zgoda na sieć lokalną przed pierwszym połączeniem po Wi-Fi.
            // Kabel (127.0.0.1) działa bez niej — po odmowie i tak próbujemy.
            pendingConnect = true
            localNetLauncher.launch(PERM_LOCAL_NETWORK)
            return
        }
        startServiceNow()
    }

    /** Szybkie połączenie z ostatnio używanym komputerem (jedno dotknięcie na liście). */
    fun quickConnect(entry: RecentPc) {
        settings.setPreferred(entry)
        MicService.instance?.connectionManager()?.setPreferredTarget(entry.ip, entry.port, entry.transport)
        connectTapped()
    }

    fun disconnectTapped() {
        context.stopService(Intent(context, MicService::class.java))
        AppState.reset()
    }

    fun toggleMute() {
        val svc = MicService.instance
        if (svc != null) {
            val newValue = !svc.connectionManager().isMuted()
            svc.connectionManager().setMuted(newValue)
            AppState.setMuted(newValue)
            // odśwież powiadomienie usługi
            svc.refreshSettingsFromUi()
        }
    }

    val connected = state !is ConnectionState.Idle

    // ---- Dialog parowania ----
    (state as? ConnectionState.WaitingPair)?.let { waiting ->
        AlertDialog(
            onDismissRequest = { /* wymuszamy wybór przyciskami */ },
            title = { Text(stringResource(R.string.title_pairing)) },
            text = {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Text(stringResource(R.string.pairing_intro))
                    Spacer(Modifier.height(16.dp))
                    Text(stringResource(R.string.pairing_code_label), style = MaterialTheme.typography.labelLarge)
                    Text(waiting.code, fontSize = 48.sp, fontWeight = FontWeight.Bold,
                        color = Color(0xFF2DD4BF), letterSpacing = 6.sp)
                    Spacer(Modifier.height(8.dp))
                    if (pairConfirmSent) {
                        CircularProgressIndicator(color = Color(0xFF2DD4BF))
                        Spacer(Modifier.height(8.dp))
                        Text(
                            "Kod wysłany — czekam na potwierdzenie komputera. Okno zamknie się samo po sparowaniu.",
                            textAlign = androidx.compose.ui.text.style.TextAlign.Center
                        )
                        if (pairSlowHint) {
                            Spacer(Modifier.height(6.dp))
                            Text(
                                "To trwa dłużej niż zwykle — upewnij się, że na obu ekranach jest TEN SAM kod.",
                                color = Color(0xFFF9A825),
                                textAlign = androidx.compose.ui.text.style.TextAlign.Center
                            )
                        }
                    } else {
                        Text(stringResource(R.string.pairing_wait))
                    }
                }
            },
            confirmButton = {
                Button(
                    onClick = {
                        pairConfirmSent = true
                        MicService.instance?.connectionManager()?.confirmPairing()
                    },
                    enabled = !pairConfirmSent
                ) {
                    Text(if (pairConfirmSent) "Czekam…" else stringResource(R.string.btn_pair))
                }
            },
            dismissButton = {
                TextButton(onClick = { MicService.instance?.connectionManager()?.cancelPairing() }) {
                    Text(stringResource(R.string.btn_cancel))
                }
            }
        )
    }

    // ---- Dialog: odmówiona zgoda na sieć lokalną (tylko Wi-Fi) ----
    if (localNetDeniedDialog) {
        AlertDialog(
            onDismissRequest = { localNetDeniedDialog = false },
            title = { Text(stringResource(R.string.state_error)) },
            text = { Text(stringResource(R.string.err_localnet_denied)) },
            confirmButton = {
                Button(onClick = {
                    localNetDeniedDialog = false
                    openAppSettings(context)
                }) { Text(stringResource(R.string.btn_open_settings)) }
            },
            dismissButton = {
                TextButton(onClick = { localNetDeniedDialog = false }) {
                    Text(stringResource(R.string.btn_close))
                }
            }
        )
    }

    Scaffold(
        topBar = {
            TopAppBar(
                title = {
                    Column {
                        Text(stringResource(R.string.app_name), fontWeight = FontWeight.Bold, fontSize = 19.sp)
                        Text("telefon jako mikrofon komputera", style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
                    }
                },
                navigationIcon = {
                    if (screen != Screen.STATUS) {
                        IconButton(onClick = { screen = Screen.STATUS }) {
                            Icon(Icons.AutoMirrored.Filled.ArrowBack, contentDescription = stringResource(R.string.btn_close))
                        }
                    }
                },
                colors = TopAppBarDefaults.topAppBarColors(containerColor = Color(0xFF07090F))
            )
        },
        containerColor = Color(0xFF07090F)
    ) { padding ->
        Box(Modifier.fillMaxSize().padding(padding)) {
            when (screen) {
                Screen.STATUS -> StatusScreen(
                    state = state, level = level, muted = muted, systemMuted = systemMuted,
                    transport = transport, latency = latency, connected = connected, pcName = pcName,
                    settings = settings,
                    onConnect = { connectTapped() },
                    onQuickConnect = { entry -> quickConnect(entry) },
                    onDisconnect = { disconnectTapped() },
                    onToggleMute = { toggleMute() },
                    onOpenSettings = { screen = Screen.SETTINGS },
                    onOpenHelp = { screen = Screen.HELP },
                    onOpenBattery = { screen = Screen.BATTERY }
                )
                Screen.SETTINGS -> SettingsScreen(
                    settings = settings, vault = vault,
                    onChanged = { MicService.instance?.refreshSettingsFromUi() }
                )
                Screen.HELP -> HelpScreen()
                Screen.BATTERY -> BatteryScreen(settings)
            }
        }
    }
}

private fun openAppSettings(context: Context) {
    val intent = Intent(AndroidSettings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
        data = Uri.parse("package:" + context.packageName)
    }
    context.startActivity(intent)
}

private fun stateText(state: ConnectionState, muted: Boolean, context: Context): String {
    return when (state) {
        ConnectionState.Idle -> context.getString(R.string.state_idle)
        ConnectionState.Searching -> context.getString(R.string.state_searching)
        ConnectionState.Connecting -> context.getString(R.string.state_searching)
        ConnectionState.Authenticating -> context.getString(R.string.state_pairing)
        is ConnectionState.WaitingPair -> context.getString(R.string.state_pairing)
        ConnectionState.Paired -> context.getString(R.string.state_connected)
        ConnectionState.Streaming -> context.getString(if (muted) R.string.state_muted else R.string.state_transmitting)
        ConnectionState.Reconnecting -> context.getString(R.string.state_searching)
        is ConnectionState.Error -> context.getString(R.string.state_error)
    }
}

private fun stateColor(state: ConnectionState, muted: Boolean): Color {
    return when (state) {
        ConnectionState.Idle -> Color.Gray
        ConnectionState.Searching, ConnectionState.Connecting, ConnectionState.Reconnecting,
        ConnectionState.Authenticating, is ConnectionState.WaitingPair -> Color(0xFFF9A825)
        ConnectionState.Paired -> Color(0xFF43A047)
        ConnectionState.Streaming -> if (muted) Color(0xFFE53935) else Color(0xFF43A047)
        is ConnectionState.Error -> Color(0xFFE53935)
    }
}

private fun errorText(state: ConnectionState.Error, context: Context): String {
    val id = context.resources.getIdentifier(state.messageRes, "string", context.packageName)
    return if (id != 0) context.getString(id) else context.getString(R.string.diag_connect_failed)
}

@Composable
private fun RoundedLevelBar(level: Float, muted: Boolean) {
    val frac = level.coerceIn(0f, 1f)
    Box(
        Modifier.fillMaxWidth().height(14.dp)
            .clip(RoundedCornerShape(7.dp))
            .background(Color(0xFF1F2C47))
    ) {
        if (frac > 0.01f) {
            Box(
                Modifier.fillMaxWidth(frac).height(14.dp)
                    .clip(RoundedCornerShape(7.dp))
                    .background(
                        if (muted) Brush.horizontalGradient(listOf(Color(0xFFB91C1C), Color(0xFFF87171)))
                        else Brush.horizontalGradient(listOf(Color(0xFF14B8A6), Color(0xFF38BDF8)))
                    )
            )
        }
    }
}

@Composable
private fun ChoiceSection(title: String, content: @Composable () -> Unit) {
    Card(
        shape = RoundedCornerShape(18.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
        border = BorderStroke(1.dp, Color(0xFF26364F)),
        modifier = Modifier.fillMaxWidth()
    ) {
        Column(Modifier.padding(16.dp)) {
            Text(title, style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
            Spacer(Modifier.height(10.dp))
            content()
        }
    }
}

@Composable
private fun SettingSwitchCard(title: String, desc: String, checked: Boolean, onChange: (Boolean) -> Unit) {
    Card(
        shape = RoundedCornerShape(18.dp),
        colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
        border = BorderStroke(1.dp, Color(0xFF26364F)),
        modifier = Modifier.fillMaxWidth()
    ) {
        Row(Modifier.fillMaxWidth().padding(16.dp), verticalAlignment = Alignment.CenterVertically) {
            Column(Modifier.weight(1f)) {
                Text(title, fontWeight = FontWeight.SemiBold)
                Text(desc, style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
            }
            Spacer(Modifier.width(12.dp))
            Switch(checked = checked, onCheckedChange = onChange)
        }
    }
}

@Composable
private fun StatusScreen(
    state: ConnectionState, level: Float, muted: Boolean, systemMuted: Boolean,
    transport: String, latency: Int, connected: Boolean, pcName: String?,
    settings: Settings,
    onConnect: () -> Unit, onDisconnect: () -> Unit, onToggleMute: () -> Unit,
    onQuickConnect: (RecentPc) -> Unit,
    onOpenSettings: () -> Unit, onOpenHelp: () -> Unit, onOpenBattery: () -> Unit
) {
    val context = LocalContext.current
    var mode by remember { mutableStateOf(settings.mode) }
    var profile by remember { mutableStateOf(settings.profile) }
    var bitrate by remember { mutableStateOf(settings.bitrate) }
    var screenOff by remember { mutableStateOf(settings.screenOffOk) }
    var micGainPct by remember { mutableStateOf(settings.micGainPercent) }
    var recent by remember { mutableStateOf(settings.recentPcs()) }

    fun applyToService() { MicService.instance?.refreshSettingsFromUi() }

    // Odśwież listę ostatnich urządzeń po każdej zmianie stanu (nowe połączenia lądują na górze).
    LaunchedEffect(connected, state) { recent = settings.recentPcs() }

    // Ekran włączony tylko, gdy użytkownik wyłączył tryb „ekran może się wygasić”.
    DisposableEffect(screenOff, connected) {
        val act = findActivity(context)
        if (!screenOff && connected) {
            act?.window?.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        } else {
            act?.window?.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        }
        onDispose { act?.window?.clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON) }
    }

    val accent = Color(0xFF2DD4BF)
    val cardColor = Color(0xFF111827)
    val chipColors = FilterChipDefaults.filterChipColors(
        selectedContainerColor = Color(0xFF0E7C66),
        selectedLabelColor = Color.White,
        containerColor = Color(0xFF1C2A44),
        labelColor = Color(0xFFB8C6DA)
    )

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        // ---- Karta statusu: ikona stanu, nazwa komputera, kafelki, poziom ----
        val statusColor = stateColor(state, muted)
        val statusIcon = when {
            state is ConnectionState.Error -> Icons.Filled.Close
            state is ConnectionState.Searching || state is ConnectionState.Connecting ||
                state is ConnectionState.Reconnecting || state is ConnectionState.Authenticating ||
                state is ConnectionState.WaitingPair -> Icons.Filled.Refresh
            muted -> Icons.Filled.MicOff
            state is ConnectionState.Streaming -> Icons.Filled.Mic
            state is ConnectionState.Paired -> Icons.Filled.Check
            else -> Icons.Filled.PowerSettingsNew
        }
        Box(
            Modifier.fillMaxWidth()
                .clip(RoundedCornerShape(24.dp))
                .background(Brush.verticalGradient(listOf(Color(0xFF0B3B3A), Color(0xFF111827), Color(0xFF0B1220))))
                .border(1.dp, Color(0xFF1F4A45), RoundedCornerShape(24.dp))
                .padding(20.dp)
        ) {
            Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally,
                verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Box(
                    Modifier.size(72.dp).clip(CircleShape)
                        .background(statusColor.copy(alpha = 0.16f))
                        .border(2.dp, statusColor.copy(alpha = 0.45f), CircleShape),
                    contentAlignment = Alignment.Center
                ) {
                    Icon(statusIcon, contentDescription = null, tint = statusColor, modifier = Modifier.size(36.dp))
                }
                Text(stateText(state, muted, context), color = statusColor, fontSize = 26.sp, fontWeight = FontWeight.ExtraBold)
                pcName?.takeIf { it.isNotBlank() }?.let { name ->
                    Text("${stringResource(R.string.computer_label)}: $name", color = Color(0xFFBFEFE8), fontWeight = FontWeight.SemiBold)
                }
                Row(Modifier.fillMaxWidth()) {
                    Box(
                        Modifier.weight(1f).clip(RoundedCornerShape(12.dp))
                            .background(Color(0xFF0B1526)).padding(10.dp)
                    ) {
                        Column {
                            Text("POŁĄCZENIE", style = MaterialTheme.typography.labelSmall, color = Color(0xFF7A90A8))
                            Spacer(Modifier.height(2.dp))
                            Text(
                                when (transport) {
                                    "usb" -> stringResource(R.string.transport_usb)
                                    "wifi" -> stringResource(R.string.transport_wifi)
                                    else -> stringResource(R.string.transport_none)
                                },
                                fontWeight = FontWeight.SemiBold
                            )
                        }
                    }
                    Spacer(Modifier.width(8.dp))
                    Box(
                        Modifier.weight(1f).clip(RoundedCornerShape(12.dp))
                            .background(Color(0xFF0B1526)).padding(10.dp)
                    ) {
                        Column {
                            Text("OPÓŹNIENIE", style = MaterialTheme.typography.labelSmall, color = Color(0xFF7A90A8))
                            Spacer(Modifier.height(2.dp))
                            Text(
                                if (latency > 0) "$latency ms" else "—",
                                fontWeight = FontWeight.SemiBold
                            )
                        }
                    }
                }
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text(stringResource(R.string.level_label), style = MaterialTheme.typography.labelLarge)
                    Text("${(level.coerceIn(0f, 1f) * 100).toInt()}%", color = accent, fontWeight = FontWeight.Bold)
                }
                RoundedLevelBar(level, muted)
                if (state is ConnectionState.Searching || state is ConnectionState.Connecting ||
                    state is ConnectionState.Reconnecting || state is ConnectionState.Authenticating
                ) {
                    CircularProgressIndicator(color = Color(0xFFF9A825))
                }
                (state as? ConnectionState.Error)?.let { err ->
                    Text(errorText(err, context), color = Color(0xFFEF9A9A), textAlign = androidx.compose.ui.text.style.TextAlign.Center)
                    if (err.messageRes == "err_localnet_denied") {
                        OutlinedButton(onClick = { openAppSettings(context) }) {
                            Text(stringResource(R.string.btn_open_settings))
                        }
                    }
                    if (err.messageRes == "err_cert_mismatch") {
                        Text("Jak naprawić: Ustawienia → „Zapomnij sparowany komputer”, potem „Połącz” jeszcze raz.",
                            style = MaterialTheme.typography.bodySmall, color = Color(0xFFF9A825),
                            textAlign = androidx.compose.ui.text.style.TextAlign.Center)
                    }
                }
                if (systemMuted) {
                    Text(stringResource(R.string.mic_in_use_by_system), color = Color(0xFFF9A825))
                }
            }
        }

        // ---- Główne akcje: Połącz / szybkie Wyciszenie ----
        if (!connected) {
            Button(
                onClick = onConnect,
                modifier = Modifier.fillMaxWidth().height(62.dp),
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = Color(0xFF14B8A6),
                    contentColor = Color(0xFF052E2B)
                )
            ) {
                Icon(Icons.Filled.PlayArrow, contentDescription = null)
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.btn_connect), fontSize = 19.sp, fontWeight = FontWeight.Bold)
            }
        } else {
            Button(
                onClick = onToggleMute,
                modifier = Modifier.fillMaxWidth().height(64.dp),
                shape = RoundedCornerShape(16.dp),
                colors = ButtonDefaults.buttonColors(
                    containerColor = if (muted) Color(0xFF881337) else Color(0xFF14B8A6),
                    contentColor = Color.White
                )
            ) {
                Icon(if (muted) Icons.Filled.Mic else Icons.Filled.MicOff, contentDescription = null)
                Spacer(Modifier.width(8.dp))
                Text(
                    stringResource(if (muted) R.string.btn_unmute else R.string.btn_mute),
                    fontSize = 20.sp, fontWeight = FontWeight.Bold
                )
            }
            Text(stringResource(R.string.mute_quick_hint), style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
            OutlinedButton(onClick = onDisconnect, modifier = Modifier.fillMaxWidth().height(50.dp),
                shape = RoundedCornerShape(14.dp)) {
                Text(stringResource(R.string.btn_disconnect), fontSize = 16.sp)
            }
        }

        // ---- Tryb oszczędzania baterii: ekran może się wygasić ----
        SettingSwitchCard(
            title = stringResource(R.string.settings_screen_off),
            desc = stringResource(R.string.settings_screen_off_desc),
            checked = screenOff,
            onChange = {
                screenOff = it; settings.screenOffOk = it; applyToService()
            }
        )

        // ---- Wzmocnienie mikrofonu na telefonie: podgłośnienie własnego głosu u źródła ----
        Card(
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = cardColor),
            border = BorderStroke(1.dp, Color(0xFF26364F)),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(Modifier.padding(16.dp)) {
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    Text("Głośność mojego głosu", style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                    Spacer(Modifier.weight(1f))
                    Text("$micGainPct%", color = accent, fontWeight = FontWeight.Bold)
                }
                Spacer(Modifier.height(4.dp))
                Text(
                    "Podgłaśnia Twój głos już w telefonie. Miękki limiter chroni przed przesterami — bezpiecznie jest do ok. 150%.",
                    style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8)
                )
                Slider(
                    value = micGainPct.toFloat(),
                    onValueChange = { v ->
                        micGainPct = v.toInt()
                        settings.micGainPercent = micGainPct
                        applyToService()
                    },
                    valueRange = 50f..200f
                )
                Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.SpaceBetween) {
                    Text("50%", style = MaterialTheme.typography.bodySmall, color = Color(0xFF7A90A8))
                    Text("100%", style = MaterialTheme.typography.bodySmall, color = Color(0xFF7A90A8))
                    Text("200%", style = MaterialTheme.typography.bodySmall, color = Color(0xFF7A90A8))
                }
            }
        }

        // ---- Ostatnie komputery: szybkie połączenie jednym dotknięciem ----
        Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.recent_pcs_title), style = MaterialTheme.typography.titleMedium, fontWeight = FontWeight.Bold)
            Spacer(Modifier.weight(1f))
            if (recent.isNotEmpty()) {
                TextButton(onClick = { settings.clearRecentPcs(); recent = settings.recentPcs() }) {
                    Text(stringResource(R.string.recent_clear))
                }
            }
        }
        if (recent.isEmpty()) {
            Text(stringResource(R.string.recent_pcs_empty), style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
        } else {
            recent.forEach { entry ->
                val isUsb = entry.transport == "usb"
                Card(
                    shape = RoundedCornerShape(16.dp),
                    colors = CardDefaults.cardColors(containerColor = cardColor),
                    border = BorderStroke(1.dp, Color(0xFF26364F)),
                    modifier = Modifier.fillMaxWidth().clickable { onQuickConnect(entry) }
                ) {
                    Row(Modifier.fillMaxWidth().padding(14.dp), verticalAlignment = Alignment.CenterVertically) {
                        Box(
                            Modifier.size(46.dp).clip(CircleShape).background(Color(0xFF0B3B3A)),
                            contentAlignment = Alignment.Center
                        ) {
                            Icon(if (isUsb) Icons.Filled.Usb else Icons.Filled.Wifi,
                                contentDescription = null, tint = accent, modifier = Modifier.size(22.dp))
                        }
                        Spacer(Modifier.width(12.dp))
                        Column(Modifier.weight(1f)) {
                            Text(
                                entry.name.ifBlank { entry.ip },
                                fontWeight = FontWeight.Bold, fontSize = 16.sp,
                                maxLines = 1, overflow = TextOverflow.Ellipsis
                            )
                            Text(
                                "${entry.ip}:${entry.port} • " +
                                    (if (isUsb) stringResource(R.string.transport_usb) else stringResource(R.string.transport_wifi)) +
                                    " • " + formatRecentTime(context, entry.lastSeenMs),
                                style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8)
                            )
                        }
                        Column(horizontalAlignment = Alignment.End) {
                            Text(stringResource(R.string.quick_connect), color = accent, fontWeight = FontWeight.Bold)
                            TextButton(onClick = {
                                settings.removeRecentPc(entry); recent = settings.recentPcs()
                            }) { Text(stringResource(R.string.recent_delete)) }
                        }
                    }
                }
            }
        }

        ChoiceSection(stringResource(R.string.mode_auto).substringBefore(" (")) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(selected = mode == ConnectionMode.AUTO, onClick = {
                    mode = ConnectionMode.AUTO; settings.mode = mode; applyToService()
                }, label = { Text("Auto") }, colors = chipColors)
                FilterChip(selected = mode == ConnectionMode.USB_ONLY, onClick = {
                    mode = ConnectionMode.USB_ONLY; settings.mode = mode; applyToService()
                }, label = { Text(stringResource(R.string.transport_usb)) }, colors = chipColors)
                FilterChip(selected = mode == ConnectionMode.WIFI_ONLY, onClick = {
                    mode = ConnectionMode.WIFI_ONLY; settings.mode = mode; applyToService()
                }, label = { Text("Wi-Fi") }, colors = chipColors)
            }
        }

        ChoiceSection(stringResource(R.string.profile_talk).substringBefore(" (")) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(selected = profile == MicProfile.TALK, onClick = {
                    profile = MicProfile.TALK; settings.profile = profile; applyToService()
                }, label = { Text("Rozmowa") }, colors = chipColors)
                FilterChip(selected = profile == MicProfile.CLEAN, onClick = {
                    profile = MicProfile.CLEAN; settings.profile = profile; applyToService()
                }, label = { Text("Czysty") }, colors = chipColors)
            }
        }

        ChoiceSection(stringResource(R.string.quality_32).substringBefore(" (")) {
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                FilterChip(selected = bitrate == 32000, onClick = {
                    bitrate = 32000; settings.bitrate = bitrate; applyToService()
                }, label = { Text("32 kb/s") }, colors = chipColors)
                FilterChip(selected = bitrate == 64000, onClick = {
                    bitrate = 64000; settings.bitrate = bitrate; applyToService()
                }, label = { Text("64 kb/s") }, colors = chipColors)
            }
        }

        Spacer(Modifier.height(4.dp))
        Row(Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
            OutlinedButton(onClick = onOpenSettings, modifier = Modifier.weight(1f).height(48.dp),
                shape = RoundedCornerShape(14.dp)) {
                Icon(Icons.Filled.Settings, contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(R.string.title_settings))
            }
            OutlinedButton(onClick = onOpenHelp, modifier = Modifier.weight(1f).height(48.dp),
                shape = RoundedCornerShape(14.dp)) {
                Text(stringResource(R.string.title_help))
            }
            OutlinedButton(onClick = onOpenBattery, modifier = Modifier.weight(1f).height(48.dp),
                shape = RoundedCornerShape(14.dp)) {
                Text(stringResource(R.string.title_battery).substringBefore(" "))
            }
        }
    }
}


private fun findActivity(context: Context): Activity? {
    var ctx: Context = context
    while (ctx is ContextWrapper) {
        if (ctx is Activity) return ctx
        ctx = ctx.baseContext
    }
    return null
}

private fun formatRecentTime(context: Context, lastSeenMs: Long): String {
    val diff = System.currentTimeMillis() - lastSeenMs
    return when {
        diff < 60_000 -> context.getString(R.string.recent_time_just)
        diff < 3_600_000 -> context.getString(R.string.recent_time_min, (diff / 60_000).toInt())
        diff < 86_400_000 -> context.getString(R.string.recent_time_hrs, (diff / 3_600_000).toInt())
        diff < 7 * 86_400_000L -> context.getString(R.string.recent_time_days, (diff / 86_400_000L).toInt())
        else -> java.text.SimpleDateFormat("dd.MM.yyyy", java.util.Locale.getDefault()).format(java.util.Date(lastSeenMs))
    }
}

@Composable
private fun SettingsScreen(settings: Settings, vault: KeystoreVault, onChanged: () -> Unit) {
    val context = LocalContext.current
    var alwaysTx by remember { mutableStateOf(settings.alwaysTransmit) }
    var wifiLock by remember { mutableStateOf(settings.wifiLock) }
    var screenOff by remember { mutableStateOf(settings.screenOffOk) }
    var phoneName by remember { mutableStateOf(settings.phoneName) }
    var manualIp by remember { mutableStateOf(settings.manualIp) }
    var ipError by remember { mutableStateOf<String?>(null) }
    var confirmForget by remember { mutableStateOf(false) }
    var pairedVersion by remember { mutableStateOf(0) }
    val paired = remember(pairedVersion) { vault.loadSharedSecret() != null }

    fun scanQr() {
        try {
            GmsBarcodeScanning.getClient(context).startScan()
                .addOnSuccessListener { barcode ->
                    val raw = barcode.rawValue ?: ""
                    if (handleQrPayload(context, settings, vault, raw)) {
                        manualIp = settings.manualIp
                        onChanged()
                        Toast.makeText(context, R.string.qr_ok, Toast.LENGTH_LONG).show()
                    } else {
                        Toast.makeText(context, R.string.err_qr_invalid, Toast.LENGTH_LONG).show()
                    }
                }
                .addOnCanceledListener { }
                .addOnFailureListener {
                    Toast.makeText(context, R.string.err_qr_unavailable, Toast.LENGTH_LONG).show()
                }
        } catch (_: Exception) {
            Toast.makeText(context, R.string.err_qr_unavailable, Toast.LENGTH_LONG).show()
        }
    }

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Text(stringResource(R.string.title_settings), style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)

        SettingSwitchCard(
            title = stringResource(R.string.settings_always_transmit),
            desc = stringResource(R.string.settings_always_transmit_desc),
            checked = alwaysTx,
            onChange = { alwaysTx = it; settings.alwaysTransmit = it; onChanged() }
        )
        SettingSwitchCard(
            title = stringResource(R.string.settings_wifi_lock),
            desc = stringResource(R.string.settings_wifi_lock_desc),
            checked = wifiLock,
            onChange = { wifiLock = it; settings.wifiLock = it; onChanged() }
        )
        SettingSwitchCard(
            title = stringResource(R.string.settings_screen_off),
            desc = stringResource(R.string.settings_screen_off_desc),
            checked = screenOff,
            onChange = { screenOff = it; settings.screenOffOk = it; onChanged() }
        )

        Card(
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
            border = BorderStroke(1.dp, Color(0xFF26364F)),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(Modifier.padding(16.dp)) {
                Text(stringResource(R.string.settings_pc_name), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(4.dp))
                Text("Nazwa telefonu pokazywana na komputerze podczas parowania.",
                    style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
                Spacer(Modifier.height(10.dp))
                OutlinedTextField(
                    value = phoneName, onValueChange = { phoneName = it },
                    label = { Text(stringResource(R.string.settings_pc_name)) },
                    modifier = Modifier.fillMaxWidth(), singleLine = true
                )
                Spacer(Modifier.height(8.dp))
                Button(onClick = {
                    settings.phoneName = phoneName.trim(); onChanged()
                    Toast.makeText(context, R.string.ip_saved, Toast.LENGTH_SHORT).show()
                }, modifier = Modifier.align(Alignment.End)) { Text(stringResource(R.string.btn_save)) }
            }
        }

        Card(
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
            border = BorderStroke(1.dp, Color(0xFF26364F)),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(Modifier.padding(16.dp)) {
                Text(stringResource(R.string.paired_device), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(6.dp))
                Text(
                    if (paired) (vault.loadPcName() ?: stringResource(R.string.paired_device))
                    else stringResource(R.string.not_paired_yet),
                    color = if (paired) Color(0xFF81C784) else Color(0xFF9FB3C8)
                )
                Spacer(Modifier.height(12.dp))
                OutlinedButton(onClick = {
                    settings.clearRecentPcs()
                    Toast.makeText(context, R.string.recent_pcs_title, Toast.LENGTH_SHORT).show()
                }, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.recent_clear) + " — " + stringResource(R.string.recent_pcs_title))
                }
                Spacer(Modifier.height(8.dp))
                OutlinedButton(
                    onClick = { confirmForget = true },
                    modifier = Modifier.fillMaxWidth(),
                    colors = ButtonDefaults.outlinedButtonColors(contentColor = Color(0xFFF87171))
                ) {
                    Text(stringResource(R.string.settings_forget))
                }
            }
        }

        Card(
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
            border = BorderStroke(1.dp, Color(0xFF26364F)),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(Modifier.padding(16.dp)) {
                Text(stringResource(R.string.btn_enter_ip), style = MaterialTheme.typography.titleSmall, fontWeight = FontWeight.Bold)
                Spacer(Modifier.height(4.dp))
                Text(stringResource(R.string.ip_hint), style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
                Spacer(Modifier.height(10.dp))
                OutlinedTextField(
                    value = manualIp, onValueChange = { manualIp = it; ipError = null },
                    label = { Text(stringResource(R.string.ip_hint)) },
                    modifier = Modifier.fillMaxWidth(), singleLine = true,
                    keyboardOptions = KeyboardOptions(keyboardType = KeyboardType.Ascii),
                    isError = ipError != null,
                    supportingText = { ipError?.let { Text(it, color = MaterialTheme.colorScheme.error) } }
                )
                Row(horizontalArrangement = Arrangement.spacedBy(12.dp)) {
                    Button(onClick = {
                        val ip = manualIp.trim()
                        if (!isValidIpv4(ip)) {
                            ipError = context.getString(R.string.ip_invalid)
                        } else {
                            settings.manualIp = ip; onChanged()
                            val mgr = MicService.instance?.connectionManager()
                            try { mgr?.manualAddress = java.net.InetAddress.getByName(ip) } catch (_: Exception) {}
                            mgr?.clearCertMismatch()
                            Toast.makeText(context, R.string.ip_saved, Toast.LENGTH_SHORT).show()
                        }
                    }) { Text(stringResource(R.string.btn_save)) }
                    OutlinedButton(onClick = { scanQr() }) {
                        Icon(Icons.Filled.QrCodeScanner, contentDescription = null, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.btn_scan_qr))
                    }
                }
                Spacer(Modifier.height(6.dp))
                Text(stringResource(R.string.qr_hint), style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))
            }
        }

        OutlinedButton(onClick = { openAppSettings(context) }, modifier = Modifier.fillMaxWidth()) {
            Text(stringResource(R.string.btn_open_settings))
        }
    }

    if (confirmForget) {
        AlertDialog(
            onDismissRequest = { confirmForget = false },
            title = { Text(stringResource(R.string.settings_forget)) },
            text = { Text(stringResource(R.string.settings_forget_confirm)) },
            confirmButton = {
                Button(onClick = {
                    confirmForget = false
                    MicService.instance?.connectionManager()?.forgetPairing()
                    pairedVersion++
                    Toast.makeText(context, R.string.paired_pc_deleted, Toast.LENGTH_LONG).show()
                }) { Text(stringResource(R.string.btn_confirm_remove)) }
            },
            dismissButton = {
                TextButton(onClick = { confirmForget = false }) { Text(stringResource(R.string.btn_cancel)) }
            }
        )
    }
}


@Composable
private fun HelpScreen() {
    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp)
    ) {
        Text(stringResource(R.string.title_help), style = MaterialTheme.typography.headlineSmall)
        Card(shape = RoundedCornerShape(18.dp), colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)), border = BorderStroke(1.dp, Color(0xFF26364F))) {
            Column(Modifier.padding(16.dp)) {
                Text(stringResource(R.string.transport_usb), fontWeight = FontWeight.Bold, fontSize = 18.sp)
                Spacer(Modifier.height(8.dp))
                Text(stringResource(R.string.help_usb_steps))
            }
        }
        Card(shape = RoundedCornerShape(18.dp), colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)), border = BorderStroke(1.dp, Color(0xFF26364F))) {
            Column(Modifier.padding(16.dp)) {
                Text("Wi-Fi", fontWeight = FontWeight.Bold, fontSize = 18.sp)
                Spacer(Modifier.height(8.dp))
                Text(stringResource(R.string.help_wifi_steps))
                Spacer(Modifier.height(8.dp))
                Text(stringResource(R.string.diag_network_guest), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.diag_network_public), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.diag_network_vpn), style = MaterialTheme.typography.bodySmall)
                Text(stringResource(R.string.diag_network_firewall), style = MaterialTheme.typography.bodySmall)
            }
        }
    }
}

@Composable
private fun BatteryScreen(settings: Settings) {
    val context = LocalContext.current
    var exempt by remember { mutableStateOf(isIgnoringBatteryOptimizations(context)) }
    var screenOff by remember { mutableStateOf(settings.screenOffOk) }

    fun refresh() { exempt = isIgnoringBatteryOptimizations(context) }

    // Odśwież status po powrocie z systemowych ustawień baterii (nie tylko przyciskiem).
    LaunchedEffect(Unit) {
        while (true) {
            refresh()
            kotlinx.coroutines.delay(1000)
        }
    }

    Column(
        Modifier.fillMaxSize().verticalScroll(rememberScrollState()).padding(16.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Text(stringResource(R.string.title_battery), style = MaterialTheme.typography.headlineSmall, fontWeight = FontWeight.Bold)
        Text(stringResource(R.string.help_battery_steps), color = Color(0xFFB8C6DA))

        SettingSwitchCard(
            title = stringResource(R.string.settings_screen_off),
            desc = stringResource(R.string.settings_screen_off_desc),
            checked = screenOff,
            onChange = {
                screenOff = it; settings.screenOffOk = it
                MicService.instance?.refreshSettingsFromUi()
            }
        )
        Text(stringResource(R.string.battery_screen_off_note), style = MaterialTheme.typography.bodySmall, color = Color(0xFF9FB3C8))

        Card(
            shape = RoundedCornerShape(18.dp),
            colors = CardDefaults.cardColors(containerColor = Color(0xFF111827)),
            border = BorderStroke(1.dp, Color(0xFF26364F)),
            modifier = Modifier.fillMaxWidth()
        ) {
            Column(Modifier.padding(16.dp)) {
                Text(
                    if (exempt) "TelMic jest wyłączony z optymalizacji baterii." else "TelMic NIE jest jeszcze wyłączony z optymalizacji baterii.",
                    color = if (exempt) Color(0xFF81C784) else Color(0xFFF9A825),
                    fontWeight = FontWeight.SemiBold
                )
                Spacer(Modifier.height(12.dp))
                Button(onClick = {
                    try {
                        val intent = Intent(AndroidSettings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS).apply {
                            data = Uri.parse("package:" + context.packageName)
                        }
                        context.startActivity(intent)
                    } catch (_: Exception) {
                        openBatterySettings(context)
                    }
                }, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.btn_request_exempt))
                }
                Spacer(Modifier.height(8.dp))
                OutlinedButton(onClick = { openBatterySettings(context) }, modifier = Modifier.fillMaxWidth()) {
                    Text(stringResource(R.string.btn_open_battery_settings))
                }
                TextButton(onClick = { refresh() }, modifier = Modifier.align(Alignment.CenterHorizontally)) {
                    Text(stringResource(R.string.btn_retry))
                }
            }
        }
    }
}


private fun openBatterySettings(context: Context) {
    try {
        context.startActivity(Intent(AndroidSettings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS))
    } catch (_: Exception) {
        openAppSettings(context)
    }
}

private fun isIgnoringBatteryOptimizations(context: Context): Boolean {
    val pm = context.getSystemService(Context.POWER_SERVICE) as PowerManager
    return pm.isIgnoringBatteryOptimizations(context.packageName)
}

internal fun isValidIpv4(ip: String): Boolean {
    val parts = ip.split(".")
    if (parts.size != 4) return false
    return parts.all { p ->
        p.isNotEmpty() && p.length <= 3 && p.all { it.isDigit() } && (p.toIntOrNull() ?: -1 in 0..255)
    }
}

/**
 * Format kodu QR z komputera: telmic://connect?ip=192.168.1.20&port=52341&fp=<sha256 hex>
 * Akceptujemy też sam adres IPv4 (ręczny wpis jako kod).
 */
internal fun handleQrPayload(context: Context, settings: Settings, vault: KeystoreVault, raw: String): Boolean {
    val text = raw.trim()
    if (isValidIpv4(text)) {
        settings.manualIp = text
        return true
    }
    val uri = try { Uri.parse(text) } catch (_: Exception) { return false }
    if (uri.scheme != "telmic") return false
    val ip = uri.getQueryParameter("ip") ?: return false
    if (!isValidIpv4(ip)) return false
    settings.manualIp = ip
    val fp = uri.getQueryParameter("fp")?.lowercase()?.replace(":", "")
    if (!fp.isNullOrEmpty() && fp.all { it in "0123456789abcdef" } && fp.length == 64) {
        // Kod QR niesie odcisk certyfikatu PC — bezpieczny punkt startu przypinania.
        vault.savePinnedCertFingerprint(fp)
    }
    val mgr = MicService.instance?.connectionManager()
    try { mgr?.manualAddress = java.net.InetAddress.getByName(ip) } catch (_: Exception) {}
    mgr?.clearCertMismatch()
    return true
}
