package pl.telmic.net

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.os.BatteryManager
import android.util.Log
import org.json.JSONObject
import pl.telmic.KeystoreVault
import pl.telmic.Protocol
import pl.telmic.audio.AudioCapture
import pl.telmic.audio.MicProfile
import pl.telmic.audio.OpusCodec
import java.io.InputStream
import java.io.OutputStream
import java.net.DatagramPacket
import java.net.DatagramSocket
import java.net.InetAddress
import java.net.InetSocketAddress
import java.net.Socket
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.security.KeyPairGenerator
import java.security.MessageDigest
import java.security.cert.Certificate
import java.security.cert.X509Certificate
import java.util.concurrent.CountDownLatch
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.math.roundToInt
import javax.crypto.KeyAgreement
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSocket
import javax.net.ssl.X509TrustManager

/** Tryb połączenia. */
enum class ConnectionMode { AUTO, USB_ONLY, WIFI_ONLY }

/** Maszyna stanów połączenia (pokazywana w interfejsie). */
sealed interface ConnectionState {
    data object Idle : ConnectionState
    data object Searching : ConnectionState
    data object Connecting : ConnectionState
    data object Authenticating : ConnectionState
    data class WaitingPair(val code: String) : ConnectionState
    data object Paired : ConnectionState
    data object Streaming : ConnectionState
    data object Reconnecting : ConnectionState
    /** messageRes: klucz komunikatu PL (np. "err_localnet_denied") — mapowany w UI. */
    data class Error(val messageRes: String) : ConnectionState
}

/** Transport audio. */
enum class AudioTransport { UDP, TCP }

/**
 * Zarządza połączeniem z komputerem: kolejność prób (kabel → ostatni adres →
 * adres ręczny/QR → mDNS), TLS z przypinaniem certyfikatu, parowanie ECDH,
 * sterowanie (START/STOP), wysyłka audio (UDP AES-GCM; po kablu i przy
 * zablokowanym UDP: TCP z ramkowaniem długością uint32 LE na tym samym TLS)
 * oraz ponowne łączenie z backoffem.
 *
 * Kabel USB: komputer ustawia `adb reverse tcp:52341 tcp:52341`, więc telefon
 * łączy się z 127.0.0.1 — bez uprawnienia ACCESS_LOCAL_NETWORK. ADB przenosi
 * tylko TCP, dlatego przez kabel audio leci po TCP (ten sam strumień TLS).
 *
 * Bezpieczeństwo nonce: klucz sesji powstaje z soli sesji (CONFIG od PC),
 * a numer sekwencji resetujemy WYŁĄCZNIE na początku nowej sesji TLS —
 * nigdy przy ponownym START w tej samej sesji.
 */
class ConnectionManager(
    private val context: Context,
    private val vault: KeystoreVault,
    private val onState: (ConnectionState) -> Unit,
    private val onLevel: (Float) -> Unit,
    private val onSystemMuted: (Boolean) -> Unit,
    private val onTransport: (String) -> Unit,
    private val onLatency: (Int) -> Unit,
    private val onPcName: (String?) -> Unit = {},
    private val onDeviceSeen: (String, Int, String, String) -> Unit = { _, _, _, _ -> }
) {
    @Volatile var mode: ConnectionMode = ConnectionMode.AUTO
    @Volatile var profile: MicProfile = MicProfile.TALK
    @Volatile var bitrate: Int = 32000
    @Volatile var alwaysTransmit: Boolean = false
    /** Nazwa telefonu pokazywana na PC (pusta = model urządzenia). */
        @Volatile var phoneName: String = ""
    /** Wzmocnienie mikrofonu (0.5–2.0) z miękkim limiterem — bez twardych przesterów. */
    @Volatile var micGain: Float = 1.0f
    /** Adres ustawiony ręcznie lub z kodu QR (ma pierwszeństwo przed mDNS). */
    @Volatile var manualAddress: InetAddress? = null
    @Volatile var manualPort: Int = Protocol.CONTROL_PORT
    /** Cel z listy „Ostatnie komputery” (szybkie połączenie jednym dotknięciem). */
    @Volatile var preferredAddress: InetAddress? = null
    @Volatile var preferredPort: Int = Protocol.CONTROL_PORT
    @Volatile var preferredTransport: String = "wifi"
    /** Ostatnie komputery z ustawień — próbujemy po ostatnio znanym adresie. */
    @Volatile var recentTargets: List<Pair<InetAddress, Int>> = emptyList()

    fun setPreferredTarget(ip: String, port: Int, transport: String) {
        preferredTransport = transport
        preferredPort = if (port > 0) port else Protocol.CONTROL_PORT
        preferredAddress = try { InetAddress.getByName(ip) } catch (_: Exception) { null }
    }

    private val running = AtomicBoolean(false)
    private var thread: Thread? = null
    // Generacja pętli: disconnect()+szybkie connect() nie mogą zostawić dwóch pętli naraz
    // (stara mogłaby obudzić się po uśpieniu i połączyć się równolegle z nową).
    @Volatile private var generation = 0
    @Volatile private var authenticated = false
    // Błąd certyfikatu: nie kręcimy się w kółko z backoffem nadpisującym komunikat —
    // czekamy, aż użytkownik zapomni parowanie albo zeskanuje nowy kod QR.
    @Volatile private var certMismatch = false

    // Stan sesji
    private var controlSocket: SSLSocket? = null
    private var controlIn: InputStream? = null
    private var controlOut: OutputStream? = null
    private var udpSocket: DatagramSocket? = null
    private var pcAddress: InetAddress? = null
    private var audioPort: Int = Protocol.AUDIO_PORT
    private var transport: AudioTransport = AudioTransport.UDP

    private var sessionId: ByteArray = Protocol.randomBytes(16)
    private var sessionSalt: ByteArray = Protocol.randomBytes(8)
    private var audioKey: ByteArray? = null
    private var sharedSecret: ByteArray? = null

    private var controlSeq = 0
    private var audioSeq = 0
    private var rtpTs: Long = 0

    private var capture: AudioCapture? = null
    private var codec: OpusCodec? = null
    @Volatile private var transmitting = false
    @Volatile private var muted = false
    @Volatile private var systemMutedFlag = false
    @Volatile private var currentState: ConnectionState = ConnectionState.Idle

        // Parowanie (tymczasowe klucze ECDH P-256; pub wymieniany jako SPKI DER)
    @Volatile private var pairKeyPair: java.security.KeyPair? = null
    @Volatile private var pendingPairCode: String = ""
    @Volatile private var pairConfirmSent: Boolean = false

    private val nsdManager: NsdManager =
        context.getSystemService(Context.NSD_SERVICE) as NsdManager
    private var discoveryListener: NsdManager.DiscoveryListener? = null
    private var mdnsResult: Pair<InetAddress, Int>? = null

    private fun emit(state: ConnectionState) {
        currentState = state
        onState(state)
    }

    // ---------- API publiczne ----------
    fun connect() {
        synchronized(this) {
            if (running.get()) return
            running.set(true)
            generation++
            val gen = generation
            thread = Thread({ runLoop(gen) }, "telmic-conn").apply { start() }
        }
    }

    fun disconnect() {
        val t: Thread?
        synchronized(this) {
            running.set(false)
            generation++
            certMismatch = false
            t = thread
        }
        t?.interrupt() // budzi ewentualne uśpienie w backoffie
        stopCapture(updateUi = false)
        authenticated = false
        closeSockets()
        stopDiscovery()
        emit(ConnectionState.Idle)
    }

    /** Nowy kod QR z nowym certyfikatem PC — pozwalamy wznowić próby po błędzie certyfikatu. */
    fun clearCertMismatch() {
        certMismatch = false
    }

    fun setMuted(m: Boolean) {
        muted = m
        sendControl(Protocol.MT_STATUS, JSONObject().put("muted", m))
        updateState()
        if (m) onLevel(0f)
    }

    fun isMuted(): Boolean = muted
    fun isTransmitting(): Boolean = transmitting

    /** Użytkownik zatwierdził kod parowania na ekranie telefonu. */
    fun confirmPairing() {
        val kp = pairKeyPair
        if (kp == null) {
            Log.w(TAG, "confirmPairing bez wygenerowanej pary kluczy")
            return
        }
        if (pairConfirmSent) return // jedno wysłanie na kod — drugie kliknięcie niczego nie zmienia
        pairConfirmSent = true
        val pubB64 = android.util.Base64.encodeToString(kp.public.encoded, android.util.Base64.NO_WRAP)
        val body = JSONObject()
            .put("code", pendingPairCode)
            .put("pub", pubB64)
        sendControl(Protocol.MT_PAIR_CONFIRM, body)
    }

    fun cancelPairing() {
        pendingPairCode = ""
        pairKeyPair = null
        pairConfirmSent = false
        disconnect()
    }

    fun forgetPairing() {
        vault.clearSharedSecret()
        vault.savePinnedCertFingerprint("")
        sharedSecret = null
        audioKey = null
        certMismatch = false
    }

    // ---------- Główna pętla ----------
    private fun runLoop(gen: Int) {
        var backoffMs = 1000L
        while (running.get() && generation == gen) {
            if (certMismatch) {
                // Komunikat błędu zostaje na ekranie — nie nadpisujemy go kolejnymi próbami.
                try { Thread.sleep(1500) } catch (_: InterruptedException) { break }
                continue
            }
            var connected = false
            try {
                val target = findTarget()
                if (target == null) {
                    emit(ConnectionState.Searching)
                    Thread.sleep(backoffMs)
                    backoffMs = minOf(backoffMs * 2, 30_000)
                    continue
                }
                emit(ConnectionState.Connecting)
                openControl(target.first, target.second)
                handshake()
                connected = true
                backoffMs = 1000L
                // Połączenie aktywne: czytaj ramki sterujące do zerwania.
                readControlLoop()
            } catch (e: Exception) {
                if (!running.get()) break
                Log.w(TAG, "zerwane połączenie (${e.javaClass.simpleName}: ${e.message})")
                if (e is java.security.cert.CertificateException) {
                    certMismatch = true
                    emit(ConnectionState.Error("err_cert_mismatch"))
                } else if (!connected) {
                    emit(ConnectionState.Reconnecting)
                }
            } finally {
                stopCapture(updateUi = false)
                authenticated = false
                closeSockets()
            }
            if (running.get() && generation == gen) {
                if (currentState !is ConnectionState.Error && !certMismatch) emit(ConnectionState.Reconnecting)
                try { Thread.sleep(backoffMs) } catch (_: InterruptedException) { break }
                backoffMs = minOf(backoffMs * 2, 30_000)
            }
        }
    }

    /** Kolejność prób: kabel (krótki timeout) → ostatni adres → ręczny/QR → mDNS. */
    private fun findTarget(): Pair<InetAddress, Int>? {
        // 1) Kabel USB: 127.0.0.1 (adb reverse). Działa bez ACCESS_LOCAL_NETWORK.
        if (mode != ConnectionMode.WIFI_ONLY) {
            val loopback = InetAddress.getByName("127.0.0.1")
            if (canConnect(loopback, Protocol.CONTROL_PORT, 400)) {
                return loopback to Protocol.CONTROL_PORT
            }
        }
        if (mode != ConnectionMode.USB_ONLY) {
            // 1b) Szybkie połączenie: komputer wybrany z listy ostatnich urządzeń.
            preferredAddress?.let { addr ->
                val ok = if (addr.isLoopbackAddress) {
                    canConnect(addr, Protocol.CONTROL_PORT, 400)
                } else {
                    canConnect(addr, preferredPort, 800)
                }
                if (ok) return addr to if (addr.isLoopbackAddress) Protocol.CONTROL_PORT else preferredPort
            }
            // 2) Ostatni znany adres.
            vault.loadLastKnownIp()?.let { ip ->
                if (ip != "127.0.0.1") {
                    try {
                        val addr = InetAddress.getByName(ip)
                        if (canConnect(addr, Protocol.CONTROL_PORT, 800)) {
                            return addr to Protocol.CONTROL_PORT
                        }
                    } catch (_: Exception) {}
                }
            }
            // 2b) Pozostałe ostatnie komputery (po kolei, najnowsze pierwsze).
            for ((addr, port) in recentTargets) {
                if (addr.isLoopbackAddress) continue
                if (addr == preferredAddress) continue
                if (canConnect(addr, port, 700)) return addr to port
            }
            // 3) Adres ręczny / z kodu QR.
            manualAddress?.let { addr ->
                if (canConnect(addr, manualPort, 800)) return addr to manualPort
            }
            // 4) mDNS _telmic._tcp (tylko gdy brak połączenia, z przerwami).
            discoverMdns()?.let { return it }
        }
        return null
    }

    private fun canConnect(addr: InetAddress, port: Int, timeoutMs: Int): Boolean {
        return try {
            Socket().use { s ->
                s.connect(InetSocketAddress(addr, port), timeoutMs)
                true
            }
        } catch (_: Exception) {
            // M.in. SecurityException przy braku ACCESS_LOCAL_NETWORK (Android 17).
            false
        }
    }

    private fun discoverMdns(): Pair<InetAddress, Int>? {
        mdnsResult = null
        val latch = CountDownLatch(1)
        val executor = Executors.newSingleThreadExecutor()
        var infoCallback: NsdManager.ServiceInfoCallback? = null
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(regId: String) {}
            override fun onDiscoveryStopped(regId: String) {}
            // Android 17 (API 37): błędy startu/stopu odkrycia zamiast onDiscoveryFailure.
            override fun onStartDiscoveryFailed(regId: String, errorCode: Int) { latch.countDown() }
            override fun onStopDiscoveryFailed(regId: String, errorCode: Int) { latch.countDown() }
            override fun onServiceFound(serviceInfo: NsdServiceInfo) {
                val type = serviceInfo.serviceType?.trimEnd('.') ?: return
                if (type == Protocol.MDNS_TYPE) {
                    try {
                        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
                            // Android 14+: callback API (resolveService jest wycofane).
                            val cb = object : NsdManager.ServiceInfoCallback {
                                override fun onServiceInfoCallbackRegistrationFailed(errorCode: Int) {
                                    latch.countDown()
                                }
                                override fun onServiceInfoCallbackUnregistered() {}
                                override fun onServiceLost() { latch.countDown() }
                                override fun onServiceUpdated(info: NsdServiceInfo) {
                                    info.host?.let { mdnsResult = it to info.port }
                                    latch.countDown()
                                }
                            }
                            infoCallback = cb
                            nsdManager.registerServiceInfoCallback(serviceInfo, executor, cb)
                        } else {
                            @Suppress("DEPRECATION")
                            nsdManager.resolveService(serviceInfo, object : NsdManager.ResolveListener {
                                override fun onServiceResolved(info: NsdServiceInfo) {
                                    info.host?.let { mdnsResult = it to info.port }
                                    latch.countDown()
                                }
                                override fun onResolveFailed(info: NsdServiceInfo, errorCode: Int) {
                                    latch.countDown()
                                }
                            })
                        }
                    } catch (_: Exception) {
                        latch.countDown()
                    }
                }
            }
            override fun onServiceLost(serviceInfo: NsdServiceInfo) {}
        }
        discoveryListener = listener
        try {
            nsdManager.discoverServices(Protocol.MDNS_TYPE, NsdManager.PROTOCOL_DNS_SD, listener)
            // mDNS tylko gdy nie ma połączenia; przerywamy najpóźniej po oknie wyszukiwania.
            latch.await(10, TimeUnit.SECONDS)
        } catch (_: Exception) {
        } finally {
            infoCallback?.let { cb ->
                try { nsdManager.unregisterServiceInfoCallback(cb) } catch (_: Exception) {}
            }
            stopDiscovery()
            executor.shutdownNow()
        }
        return mdnsResult
    }

    private fun stopDiscovery() {
        try { discoveryListener?.let { nsdManager.stopServiceDiscovery(it) } } catch (_: Exception) {}
        discoveryListener = null
    }

    // ---------- TLS + przypinanie certyfikatu ----------
    private fun openControl(addr: InetAddress, port: Int) {
        pcAddress = addr
        val pinned = vault.loadPinnedCertFingerprint()?.takeIf { it.isNotEmpty() }
        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {}
            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                if (chain.isNullOrEmpty()) throw java.security.cert.CertificateException("brak certyfikatu")
                val fp = fingerprint(chain[0])
                if (pinned != null && fp != pinned) {
                    throw java.security.cert.CertificateException("certyfikat PC niezgodny z przypiętym")
                }
                // TOFU: pierwszy kontakt (parowanie) odciskiem przypinamy do magazynu.
                // Kod parowania na obu ekranach chroni przed podmianą w trakcie parowania.
                if (pinned == null) vault.savePinnedCertFingerprint(fp)
            }
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val ctx = SSLContext.getInstance("TLS")
        ctx.init(null, arrayOf(trustManager), null)
        val raw = Socket()
        raw.connect(InetSocketAddress(addr, port), 3000)
        raw.tcpNoDelay = true
        val ssl = ctx.socketFactory.createSocket(raw, addr.hostAddress, port, true) as SSLSocket
        // Nie wymuszamy TLS 1.3 (Windows 10 w Schannel go nie ma) — negocjujemy 1.2+.
        ssl.enabledProtocols = arrayOf("TLSv1.2", "TLSv1.3").filter { p ->
            ssl.supportedProtocols.contains(p)
        }.toTypedArray().ifEmpty { ssl.supportedProtocols }
        // Handshake/parowanie: długi timeout (użytkownik porównuje kody), pętla sterowania skróci go do 60 s.
        try { ssl.soTimeout = 180_000 } catch (_: Exception) {}
        ssl.startHandshake()
        controlSocket = ssl
        controlIn = ssl.getInputStream()
        controlOut = ssl.getOutputStream()
        // UDP do audio (gdy zablokowane albo przez kabel, PC przełączy na TCP w CONFIG).
        try {
            udpSocket = DatagramSocket().apply { connect(addr, audioPort) }
        } catch (_: Exception) {
            udpSocket = null // wymusi transport TCP po CONFIG
        }
        if (!addr.isLoopbackAddress && !addr.isAnyLocalAddress) {
            vault.saveLastKnownIp(addr.hostAddress)
        }
        val tr = if (addr.isLoopbackAddress) "usb" else "wifi"
        onTransport(tr)
        // Historia urządzeń do szybkiego połączenia (nazwę doprecyzujemy z CONFIG).
        val seenName = vault.loadPcName() ?: if (addr.isLoopbackAddress) "Kabel USB" else "Komputer"
        onDeviceSeen(addr.hostAddress ?: "", port, seenName, tr)
    }

    private fun fingerprint(cert: Certificate): String {
        val md = MessageDigest.getInstance("SHA-256")
        return md.digest(cert.encoded).joinToString("") { "%02x".format(it) }
    }

    // ---------- Handshake / parowanie ----------
    private fun handshake() {
        authenticated = false
        // Nowa sesja: nowe session_id i reset sekwencji audio (nowy klucz z CONFIG).
        sessionId = Protocol.randomBytes(16)
        sessionSalt = Protocol.randomBytes(8)
        audioKey = null
        audioSeq = 0
        rtpTs = 0
        controlSeq = 0
        sharedSecret = vault.loadSharedSecret()
        val paired = sharedSecret != null
        val hello = JSONObject()
            .put("name", phoneName.trim().ifBlank { Build.MODEL ?: "Telefon" })
            .put("paired", paired)
            .put("proto_min", Protocol.VERSION)
            .put("proto_max", Protocol.VERSION)
        sendControl(Protocol.MT_HELLO, hello)
        if (paired) {
            // Sparowany telefon od razu dowodzi posiadania sekretu.
            emit(ConnectionState.Authenticating)
            val secret = sharedSecret!!
            val hmac = Protocol.authHmac(sessionId, secret)
            sendControl(Protocol.MT_AUTH, JSONObject().put(
                "hmac", android.util.Base64.encodeToString(hmac, android.util.Base64.NO_WRAP)
            ))
        }
        val deadline = System.currentTimeMillis() + 180_000 // parowanie może wymagać czasu użytkownika
        while (System.currentTimeMillis() < deadline && running.get()) {
            val frame: Protocol.ControlFrame?
            try {
                frame = readControlFrame()
            } catch (_: java.net.SocketTimeoutException) {
                continue // PC jeszcze nie odpowiedział — czekamy do deadline'u parowania
            }
            if (frame == null) break
            when (frame.mtype) {
                Protocol.MT_PAIR_CODE -> {
                    // Para kluczy ECDH powstaje od razu, aby PAIR_CONFIRM miał co wysłać.
                    pairKeyPair = generateEcKeyPair()
                    pairConfirmSent = false
                    pendingPairCode = frame.body.optString("code", "")
                    emit(ConnectionState.WaitingPair(pendingPairCode))
                }
                Protocol.MT_PAIR_RESULT -> {
                    val ok = frame.body.optBoolean("ok", false)
                    if (!ok) throw IllegalStateException("parowanie odrzucone przez PC")
                    // OD RAZU zamykamy ekran parowania — komputer w tym momencie już sparował
                    // i zaraz wyśle CONFIG. Bez tego okno „Czekam na komputer” wisiało jeszcze
                    // przez chwilę po sparowaniu (i kliknięte „Anuluj” rozłączało gotowe połączenie).
                    emit(ConnectionState.Paired)
                    finishPairing(frame.body.optString("pub", ""))
                    pendingPairCode = ""
                    // PC zaraz wyśle CONFIG z solą sesji — czekamy na niego w tej samej pętli.
                }
                Protocol.MT_CONFIG -> {
                    applyConfig(frame.body)
                    emit(ConnectionState.Paired)
                    return
                }
                Protocol.MT_ERROR -> {
                    throw IllegalStateException(frame.body.optString("message", "błąd PC"))
                }
            }
        }
        throw IllegalStateException("timeout handshake")
    }

    private fun finishPairing(pcPubB64: String) {
        val kp = pairKeyPair ?: generateEcKeyPair().also { pairKeyPair = it }
        // Klucz PC przychodzi jako Base64(SPKI DER) — jak nasz public.encoded.
        val pcPubBytes = android.util.Base64.decode(pcPubB64, android.util.Base64.NO_WRAP)
        val pcPub = java.security.KeyFactory.getInstance("EC")
            .generatePublic(java.security.spec.X509EncodedKeySpec(pcPubBytes))
        val agreement = KeyAgreement.getInstance("ECDH")
        agreement.init(kp.private)
        agreement.doPhase(pcPub, true)
        val secret = agreement.generateSecret()
        sharedSecret = secret
        vault.saveSharedSecret(secret)
        // Klucz audio policzymy w applyConfig(), gdy PC poda sól sesji.
        emit(ConnectionState.Paired)
    }

    private fun generateEcKeyPair(): java.security.KeyPair {
        val gen = KeyPairGenerator.getInstance("EC")
        gen.initialize(java.security.spec.ECGenParameterSpec("secp256r1"))
        return gen.generateKeyPair()
    }

    private fun applyConfig(body: JSONObject) {
        authenticated = true
        audioPort = body.optInt("audio_port", Protocol.AUDIO_PORT)
        transport = if (body.optString("transport", "udp") == "tcp" || udpSocket == null) {
            AudioTransport.TCP
        } else {
            AudioTransport.UDP
        }
        val cfgBitrate = body.optInt("bitrate", 0)
        if (cfgBitrate > 0) bitrate = cfgBitrate
        val saltB64 = body.optString("session_salt", "")
        if (saltB64.isNotEmpty()) {
            sessionSalt = android.util.Base64.decode(saltB64, android.util.Base64.NO_WRAP)
        }
        val secret = sharedSecret
        if (secret != null) {
            audioKey = Protocol.deriveAudioKey(secret, sessionSalt)
        }
        try { udpSocket?.connect(pcAddress, audioPort) } catch (_: Exception) {}
        onTransport(if (pcAddress?.isLoopbackAddress == true) "usb" else "wifi")
        val pcName = body.optString("pc_name", "").trim()
        if (pcName.isNotEmpty()) {
            vault.savePcName(pcName)
            onPcName(pcName)
        } else {
            onPcName(vault.loadPcName())
        }
        pcAddress?.let { addr ->
            val tr2 = if (addr.isLoopbackAddress) "usb" else "wifi"
            onDeviceSeen(
                addr.hostAddress ?: "", Protocol.CONTROL_PORT,
                pcName.ifEmpty { vault.loadPcName() ?: if (addr.isLoopbackAddress) "Kabel USB" else "Komputer" },
                tr2
            )
        }
    }

    // ---------- Pętla sterowania ----------
    private fun readControlLoop() {
        // Bezpiecznik: po CONFIG zawsze jesteśmy „połączeni” — gdyby któryś emit po drodze
        // zginął w szumie, ekran parowania nie może wisieć przy działającym połączeniu.
        if (authenticated && currentState is ConnectionState.WaitingPair) emit(ConnectionState.Paired)
        // PC wysyła STATUS co 15 s — brak czegokolwiek przez 60 s oznacza martwego peera:
        // przerywamy i łączymy od nowa zamiast wisieć w „Nadaję” z trzymanym wake lockiem.
        try { controlSocket?.soTimeout = 60_000 } catch (_: Exception) {}
        while (running.get()) {
            val frame = readControlFrame() ?: break
            when (frame.mtype) {
                Protocol.MT_START -> startCapture()
                Protocol.MT_STOP -> if (!alwaysTransmit) stopCapture()
                Protocol.MT_STATUS -> {
                    val sm = frame.body.optBoolean("system_muted", false)
                    if (sm != systemMutedFlag) {
                        systemMutedFlag = sm
                        onSystemMuted(sm)
                    }
                    frame.body.optInt("latency_ms", 0).takeIf { it > 0 }?.let(onLatency)
                }
                Protocol.MT_HEARTBEAT -> sendControl(
                    Protocol.MT_HEARTBEAT,
                    JSONObject().put("battery", batteryPercent())
                )
                Protocol.MT_BYE -> return
                Protocol.MT_ERROR -> Log.w(TAG, "PC: ${frame.body.optString("message")}")
            }
        }
    }

    private fun batteryPercent(): Int {
        return try {
            val bm = context.getSystemService(Context.BATTERY_SERVICE) as BatteryManager
            bm.getIntProperty(BatteryManager.BATTERY_PROPERTY_CAPACITY)
        } catch (_: Exception) { -1 }
    }

    private fun readControlFrame(): Protocol.ControlFrame? {
        val input = controlIn ?: return null
        val header = ByteArray(Protocol.CONTROL_HEADER_LEN)
        if (!readFully(input, header)) return null
        val b = ByteBuffer.wrap(header).order(ByteOrder.LITTLE_ENDIAN)
        val magic = ByteArray(4).also { b.get(it) }
        if (!magic.contentEquals(Protocol.MAGIC_CONTROL)) return null
        b.get() // version
        val mtype = b.get().toInt() and 0xFF
        val sid = ByteArray(16).also { b.get(it) }
        val seq = b.getInt()
        val ts = b.getLong()
        val bodyLen = b.getInt()
        if (bodyLen < 0 || bodyLen > 1_048_576) return null
        val bodyBytes = ByteArray(bodyLen)
        if (!readFully(input, bodyBytes)) return null
        val body = if (bodyLen == 0) JSONObject() else JSONObject(String(bodyBytes, Charsets.UTF_8))
        return Protocol.ControlFrame(mtype, sid, seq, ts, body)
    }

    private fun readFully(input: InputStream, buf: ByteArray): Boolean {
        var off = 0
        while (off < buf.size) {
            val n = input.read(buf, off, buf.size - off)
            if (n < 0) return false
            off += n
        }
        return true
    }

    @Synchronized
    private fun sendControl(mtype: Int, body: JSONObject) {
        val out = controlOut ?: return
        try {
            val bytes = Protocol.encodeControl(sessionId, controlSeq++, System.currentTimeMillis(), mtype, body)
            out.write(bytes)
            out.flush()
        } catch (_: Exception) {
        }
    }

    // ---------- Nagrywanie i wysyłka ----------
    private fun startCapture() {
        if (transmitting) return
        val c = try {
            OpusCodec(bitrate).also { it.init() }
        } catch (e: Exception) {
            Log.e(TAG, "Nie udało się zainicjalizować enkodera Opus", e)
            return
        }
        val cap = AudioCapture(
            profile = profile,
            onFrame = { pcm -> onPcmFrame(pcm) },
            onSystemMuted = { m ->
                systemMutedFlag = m
                onSystemMuted(m)
                sendControl(Protocol.MT_STATUS, JSONObject().put("system_muted", m))
            },
            onError = { resName -> emit(ConnectionState.Error(resName)) }
        )
        if (cap.start()) {
            codec = c
            capture = cap
            transmitting = true
            // UWAGA: audioSeq/rtpTs NIE są resetowane — reset następuje tylko
            // w handshake() nowej sesji. Inaczej nonce AES-GCM by się powtórzył.
            updateState()
        }
    }

    private fun stopCapture(updateUi: Boolean = true) {
        capture?.stop()
        capture = null
        codec?.close()
        codec = null
        transmitting = false
        if (updateUi) updateState()
    }

    private fun onPcmFrame(pcm: ByteArray) {
        val key = audioKey ?: return
        if (muted) {
            onLevel(0f)
            sendAudio(key, ByteArray(0), Protocol.FLAG_DTX)
            return
        }
        // Wzmocnienie mikrofonu z miękkim limiterem (telefon „podgłaśnia” głos bez przesterów),
        // dopiero potem mierzymy poziom i ciszę — zgodnie z tym, co realnie leci do komputera.
        val processed = applyGainAndLimit(pcm, micGain)
        onLevel(rms(processed))
        if (isSilence(processed)) {
            // Cisza oznaczona flagą DTX — odbiorca odróżnia ją od zgubionego pakietu.
            sendAudio(key, ByteArray(0), Protocol.FLAG_DTX)
            return
        }
        val c = codec ?: return
        val opus = try { c.encode(processed) } catch (_: Exception) { return }
        sendAudio(key, opus, 0)
    }

    /**
     * Miękki limiter: do progu 0.75 sygnał przechodzi bez zmian, powyżej kolano tanh
     * płynnie nasyca do ±1.0. W przeciwieństwie do twardego clampowania nie produkuje
     * ostrego przesteru — głośne sylaby są przygładzane, a nie ścinane jak piła.
     */
    private fun softLimit(x: Float): Float {
        val t = 0.75f
        val ax = kotlin.math.abs(x)
        if (ax <= t) return x
        val y = t + (1f - t) * kotlin.math.tanh((ax - t) / (1f - t))
        val capped = minOf(y, 0.98f)
        return if (x < 0f) -capped else capped
    }

    private fun applyGainAndLimit(pcm: ByteArray, gain: Float): ByteArray {
        if (gain == 1.0f) return pcm
        val outBytes = ByteArray(pcm.size)
        var i = 0
        while (i + 1 < pcm.size) {
            val raw = (pcm[i].toInt() and 0xFF) or (pcm[i + 1].toInt() shl 8)
            val s = if (raw > 32767) raw - 65536 else raw
            val y = softLimit((s / 32768f) * gain)
            val v = (y * 32767f).roundToInt().coerceIn(-32768, 32767)
            outBytes[i] = (v and 0xFF).toByte()
            outBytes[i + 1] = ((v shr 8) and 0xFF).toByte()
            i += 2
        }
        return outBytes
    }

    private fun sendAudio(key: ByteArray, opus: ByteArray, flags: Int) {
        val pkt = Protocol.encryptAudio(key, sessionId, sessionSalt, audioSeq, rtpTs, flags, opus)
        audioSeq++
        rtpTs += Protocol.FRAME_SAMPLES
        try {
            if (transport == AudioTransport.UDP) {
                val s = udpSocket ?: return
                s.send(DatagramPacket(pkt, pkt.size))
            } else {
                // Fallback TCP: [uint32 LE długość][pakiet audio] na tym samym TLS.
                // Odbiorca (PC) rozróżnia ramki sterujące po magii "TELM".
                val out = controlOut ?: return
                val lenBuf = ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(pkt.size)
                synchronized(this) {
                    out.write(lenBuf.array())
                    out.write(pkt)
                    out.flush()
                }
            }
        } catch (_: Exception) {
            // UDP zablokowane przed CONFIG — PC przełączy transport po nawiązaniu.
        }
    }

    private fun rms(pcm: ByteArray): Float {
        var sum = 0.0
        var i = 0
        while (i + 1 < pcm.size) {
            val v = (pcm[i].toInt() and 0xFF) or (pcm[i + 1].toInt() shl 8)
            val s = if (v > 32767) v - 65536 else v
            sum += s * s
            i += 2
        }
        val n = maxOf(1, pcm.size / 2)
        return kotlin.math.sqrt(sum / n).toFloat() / 32768f
    }

    private fun isSilence(pcm: ByteArray): Boolean = rms(pcm) < 0.004

    private fun updateState() {
        // Nieudane/zerwane łączenie nie może mignąć jako „Połączony” (Paired).
        if (!authenticated) return
        emit(
            when {
                transmitting -> ConnectionState.Streaming
                else -> ConnectionState.Paired
            }
        )
    }

    private fun closeSockets() {
        try { controlSocket?.close() } catch (_: Exception) {}
        try { udpSocket?.close() } catch (_: Exception) {}
        controlSocket = null
        udpSocket = null
        controlIn = null
        controlOut = null
    }

    companion object {
        private const val TAG = "TelMicConn"
    }
}
