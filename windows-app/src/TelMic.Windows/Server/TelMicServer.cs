using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using TelMic.Core;
using TelMic.Windows.Audio;

namespace TelMic.Windows.Server;

/// <summary>Zrzut stanu sesji telefonu (do UI).</summary>
public sealed class PhoneSessionSnapshot
{
    public string PhoneName { get; set; } = "";
    public string RemoteAddress { get; set; } = "";
    public bool IsLoopback { get; set; }
    public bool Authenticated { get; set; }
    public string Transport { get; set; } = "udp";
    public bool PhoneMuted { get; set; }
    public int BatteryPercent { get; set; } = -1;
    public bool TransmitRequested { get; set; }
}

/// <summary>
/// Serwer TelMic: TLS (sterowanie+parowanie) na porcie 52341, audio UDP 52342,
/// audio TCP po kablu/fwallbacku na tym samym TLS, mDNS _telmic._tcp.
/// Bezpieczeństwo: parowanie ECDH P-256 + kod 6-cyfrowy, sekret pod DPAPI,
/// certyfikat przypinany na telefonie; audio AES-GCM (Win10-safe). Jedna sesja naraz.
/// </summary>
public sealed class TelMicServer : IDisposable
{
    private readonly AppSettings _settings;
    private readonly DpapiVault _vault;
    private readonly X509Certificate2 _cert;
    private readonly AudioEngine _engine;

    private CancellationTokenSource? _cts;
    private TcpListener? _tcp;
    private UdpClient? _udp;
    private MdnsResponder? _mdns;
    private PhoneConnection? _active;
    private Task? _heartbeatTask;

    private volatile bool _micInUse;
    private volatile bool _startSent;
    private DateTime? _idleSince;
    private byte[]? _sessionSalt;
    private byte[]? _sessionId;
    private readonly object _transmitGate = new();

    public string Fingerprint => CertificateGen.Fingerprint(_cert);
    public AudioEngine Engine => _engine;
    public PhoneSessionSnapshot? CurrentSession { get; private set; }

    public event Action<PhoneSessionSnapshot?>? SessionChanged;
    public event Action<string>? PairingCodeShown;      // kod 6-cyfrowy (PL UI)
    public event Action? PairingCompleted;
    public event Action<string>? Notice;                // komunikat PL do UI (np. rozmowa telefoniczna)

    public TelMicServer(AppSettings settings, DpapiVault vault, X509Certificate2 cert, AudioEngine engine)
    {
        _settings = settings;
        _vault = vault;
        _cert = cert;
        _engine = engine;
    }

    public void Start()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _tcp = new TcpListener(IPAddress.Any, Protocol.ControlPort);
        _tcp.Start();
        _ = Task.Run(() => AcceptLoopAsync(ct), ct);

        _udp = new UdpClient(Protocol.AudioPort);
        _ = Task.Run(() => UdpLoopAsync(ct), ct);

        _mdns = new MdnsResponder(Environment.MachineName, Fingerprint, DiagTools.GetLocalIpv4);
        _mdns.Start();

        _engine.Start();
        TelMicLog.Info($"Serwer nasłuchuje: TCP/TLS {Protocol.ControlPort}, UDP {Protocol.AudioPort}. Odcisk certyfikatu: {Fingerprint}");
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _tcp?.Stop(); } catch { }
        try { _udp?.Close(); } catch { }
        _mdns?.Stop();
        try { _active?.Close(); } catch { }
        _cts = null;
    }

    public void Dispose() => Stop();

    public void ReannounceMdns() => _mdns?.Restart();

    public string? LocalAddressForQr()
    {
        var ips = DiagTools.GetLocalIpv4();
        return ips.FirstOrDefault()?.ToString();
    }

    public string QrPayload()
    {
        var ip = LocalAddressForQr() ?? "127.0.0.1";
        return $"telmic://connect?ip={ip}&port={Protocol.ControlPort}&fp={Fingerprint}";
    }

    // ---------- Sterowanie z UI ----------
    public void SetMuted(bool muted)
    {
        _engine.Muted = muted;
        _active?.SendControl(Protocol.MtStatus, new { muted });
    }

    public void SetGain(double gain) => _engine.Gain = (float)gain;

    /// <summary>Nowy bitrate: CONFIG od PC; telefon zastosuje go od kolejnego START.</summary>
    public void SetBitrate(int bitrate)
    {
        _settings.Bitrate = bitrate;
        _settings.Save();
        if (_active is { Authenticated: true }) SendConfig(_active);
    }

    public void DisconnectPhone()
    {
        _active?.Close();
    }

    // ---------- Logika START/STOP (bateria) ----------
    public void SetMicInUse(bool inUse)
    {
        _micInUse = inUse;
        EvaluateTransmitLogic();
    }

    public void RefreshTransmitLogic() => EvaluateTransmitLogic();

    private void EvaluateTransmitLogic()
    {
        lock (_transmitGate) EvaluateTransmitLogicLocked();
    }

    private void EvaluateTransmitLogicLocked()
    {
        var conn = _active;
        if (conn is null || !conn.Authenticated) return;
        var want = _settings.AlwaysTransmit || _micInUse;
        if (want)
        {
            _idleSince = null;
            if (!_startSent)
            {
                conn.SendControl(Protocol.MtStart, new { });
                _startSent = true;
                TelMicLog.Info(_settings.AlwaysTransmit
                    ? "Wysyłam START (opcja „Zawsze nadawaj”)…"
                    : "Program używa CABLE Output — wysyłam START…");
                PublishSnapshot(transmitRequested: true);
            }
        }
        else if (_startSent)
        {
            _idleSince ??= DateTime.UtcNow;
            if (DateTime.UtcNow - _idleSince.Value > TimeSpan.FromSeconds(5))
            {
                conn.SendControl(Protocol.MtStop, new { });
                _startSent = false;
                _idleSince = null;
                TelMicLog.Info("Cisza od 5 s — wysyłam STOP (telefon przestaje nagrywać).");
                PublishSnapshot(transmitRequested: false);
            }
        }
    }

    private void PublishSnapshot(bool? transmitRequested = null)
    {
        var conn = _active;
        if (conn is null)
        {
            CurrentSession = null;
            SessionChanged?.Invoke(null);
            return;
        }
        CurrentSession = new PhoneSessionSnapshot
        {
            PhoneName = conn.PhoneName,
            RemoteAddress = conn.RemoteAddress,
            IsLoopback = conn.IsLoopback,
            Authenticated = conn.Authenticated,
            Transport = conn.Transport,
            PhoneMuted = conn.PhoneMuted,
            BatteryPercent = conn.BatteryPercent,
            TransmitRequested = transmitRequested ?? _startSent,
        };
        SessionChanged?.Invoke(CurrentSession);
    }

    // ---------- Pętle sieciowe ----------
    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _tcp!.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { break; }

            if (_active is not null)
            {
                if (_active.Authenticated)
                {
                    // Druga uwierzytelniona sesja naraz nie jest obsługiwana.
                    try { client.Close(); } catch { }
                    continue;
                }
                // Wisząca sesja przed uwierzytelnieniem (np. telefon padł/aplikacja ubita
                // w trakcie parowania) nie może blokować ponownego łączenia w nieskończoność —
                // nowe połączenie przejmuje slot.
                TelMicLog.Warn("Zastępuję nieukończone połączenie innym (przejęcie sesji).");
                try { _active.Close(); } catch { }
                _active = null;
            }
            var conn = new PhoneConnection(client, this);
            _ = Task.Run(() => conn.RunAsync(ct), ct);
        }
    }

    private async Task UdpLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[65535];
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try { result = await _udp!.ReceiveAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException)
            {
                // Chwilowy błąd gniazda nie może zamieniać pętli w gorące kręcenie CPU.
                try { await Task.Delay(50, ct); } catch (OperationCanceledException) { break; }
                continue;
            }
            if (result.Buffer.Length >= Protocol.AudioHeaderLen)
                _engine.Ingest(result.Buffer);
            _ = buffer;
        }
    }

    // ---------- CONFIG / handshake helpers ----------
    private void SendConfig(PhoneConnection conn)
    {
        var body = new
        {
            sample_rate = Protocol.SampleRate,
            frame_ms = Protocol.FrameMs,
            bitrate = _settings.Bitrate,
            transport = conn.Transport,
            audio_port = Protocol.AudioPort,
            session_salt = Convert.ToBase64String(_sessionSalt ?? Array.Empty<byte>()),
            pc_name = Environment.MachineName,
        };
        conn.SendControl(Protocol.MtConfig, body);
    }

    private void OnAuthenticated(PhoneConnection conn, byte[] sharedSecret)
    {
        _sessionId = conn.SessionId;
        _sessionSalt = CryptoUtil.RandomBytes(8);
        conn.Authenticated = true;
        conn.Transport = conn.IsLoopback ? "tcp" : "udp"; // ADB przenosi tylko TCP
        var startDelay = conn.IsLoopback ? 30 : 60;
        _engine.SetJitterStartDelayMs(startDelay);
        var key = CryptoUtil.DeriveAudioKey(sharedSecret, _sessionSalt);
        _engine.SetSession(key, _sessionSalt, conn.SessionId!);
        _active = conn;
        SendConfig(conn);
        TelMicLog.Info($"Telefon „{conn.PhoneName}” uwierzytelniony ({(conn.IsLoopback ? "kabel USB" : "Wi-Fi")}, audio {conn.Transport}).");
        Notice?.Invoke($"Połączono z telefonem „{conn.PhoneName}” ({(conn.IsLoopback ? "kabel USB" : "Wi-Fi")}).");
        PublishSnapshot(transmitRequested: false);
        EvaluateTransmitLogic();
        _heartbeatTask = Task.Run(() => HeartbeatLoopAsync(conn));
    }

    private async Task HeartbeatLoopAsync(PhoneConnection conn)
    {
        while (_active == conn && conn.Authenticated && !conn.Closed)
        {
            try { await Task.Delay(15000); } catch { return; }
            if (_active != conn || conn.Closed) return;
            conn.SendControl(Protocol.MtHeartbeat, new { });
            conn.SendControl(Protocol.MtStatus, new
            {
                latency_ms = _engine.EstimatedLatencyMs,
                transport = conn.Transport,
                muted = _engine.Muted,
                packets = _engine.PacketsReceived,
            });
        }
    }

    private bool VerifyAuth(byte[] sessionId, string? hmacB64)
    {
        var secret = _vault.LoadSharedSecret();
        if (secret is null || string.IsNullOrEmpty(hmacB64)) return false;
        byte[] provided;
        try { provided = Convert.FromBase64String(hmacB64); } catch { return false; }
        var expected = CryptoUtil.AuthHmac(sessionId, secret);
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }

    private static string? JsonString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static bool JsonBool(JsonElement root, string name, bool def = false) =>
        root.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : def;
    private static int JsonInt(JsonElement root, string name, int def = 0) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : def;

    // ---------- Połączenie z telefonem ----------
    private sealed class PhoneConnection
    {
        private readonly TelMicServer _server;
        private readonly TcpClient _tcp;
        private SslStream? _ssl;
        private readonly object _sendGate = new();
        private uint _seq;
        private bool _systemMutedShown;

        public bool Closed { get; private set; }
        public bool Authenticated { get; set; }
        public string Transport { get; set; } = "udp";
        public string PhoneName { get; set; } = "";
        public string RemoteAddress { get; private set; } = "";
        public bool IsLoopback { get; private set; }
        public byte[]? SessionId { get; private set; }
        public bool PhoneMuted { get; set; }
        public int BatteryPercent { get; set; } = -1;

        public PhoneConnection(TcpClient tcp, TelMicServer server)
        {
            _tcp = tcp;
            _server = server;
            _tcp.NoDelay = true;
            var ep = tcp.Client.RemoteEndPoint as IPEndPoint;
            RemoteAddress = ep?.Address.ToString() ?? "?";
            IsLoopback = ep is not null && (IPAddress.IsLoopback(ep.Address) || ep.Address.Equals(IPAddress.Loopback));
        }

        public void Close()
        {
            Closed = true;
            try { _ssl?.Close(); } catch { }
            try { _tcp.Close(); } catch { }
        }

        public void SendControl(byte type, object bodyObj)
        {
            if (_ssl is null || Closed) return;
            var json = JsonSerializer.Serialize(bodyObj);
            lock (_sendGate)
            {
                var bytes = ControlFrameCodec.Encode(SessionId ?? new byte[16], _seq++, Environment.TickCount64, type, json);
                try
                {
                    _ssl.Write(bytes);
                    _ssl.Flush();
                }
                catch { Close(); }
            }
        }

        private enum ReadKind { Control, Audio, Eof }

        private async Task<(ReadKind Kind, ControlFrame? Frame)> ReadNextAsync()
        {
            var ssl = _ssl!;
            var prefix = new byte[4];
            if (await ReadExactAsync(prefix) < 4) return (ReadKind.Eof, null);

            if (prefix.AsSpan().SequenceEqual(Protocol.MagicControl))
            {
                var rest = new byte[Protocol.ControlHeaderLen - 4];
                if (await ReadExactAsync(rest) < rest.Length) return (ReadKind.Eof, null);
                var header = new byte[Protocol.ControlHeaderLen];
                prefix.CopyTo(header.AsSpan());
                rest.CopyTo(header.AsSpan(4));
                var bodyLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(34, 4));
                if (bodyLen > 1_048_576) return (ReadKind.Eof, null);
                var body = new byte[bodyLen];
                if (bodyLen > 0 && await ReadExactAsync(body) < body.Length) return (ReadKind.Eof, null);
                var frame = new ControlFrame(header[5], header[6..22].ToArray(),
                    System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22, 4)),
                    System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(26, 8)),
                    Encoding.UTF8.GetString(body));
                return (ReadKind.Control, frame);
            }

            // Ramkowanie TCP audio: [uint32 LE długość][pakiet]
            var len = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(prefix);
            if (len < Protocol.AudioHeaderLen || len > 65536) return (ReadKind.Eof, null);
            var packet = new byte[len];
            if (await ReadExactAsync(packet) < packet.Length) return (ReadKind.Eof, null);
            _server._engine.Ingest(packet);
            return (ReadKind.Audio, null);
        }

        private async Task<int> ReadExactAsync(byte[] buffer)
        {
            var total = 0;
            while (total < buffer.Length)
            {
                int n;
                try { n = await _ssl!.ReadAsync(buffer.AsMemory(total)); }
                catch { return total; }
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        public async Task RunAsync(CancellationToken ct)
        {
            var server = _server;
            try
            {
                _ssl = new SslStream(_tcp.GetStream(), leaveInnerStreamOpen: false);
                // Nie wymuszamy TLS 1.3: Windows 10 (Schannel) obsługuje tylko do 1.2 — negocjujemy najlepiej, co umie klient.
                // Limit 30 s na handshake: gołe sondy/skanery portów nie trzymają wątku w nieskończoność.
                using var hsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                hsCts.CancelAfter(TimeSpan.FromSeconds(30));
                await _ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = server._cert,
                    ClientCertificateRequired = false,
                }, hsCts.Token);

                // --- HELLO ---
                var (kind, hello) = await ReadNextAsync();
                if (kind != ReadKind.Control || hello is null) return;
                if (hello.MessageType != Protocol.MtHello) return;
                SessionId = hello.SessionId;
                // Zajęte od HELLO (UI pokazuje telefon już przy parowaniu). Jeśli w międzyczasie
                // trwa inna uwierzytelniona sesja — odrzucamy; nieukończoną zastępujemy.
                var prev = server._active;
                if (prev is not null && !ReferenceEquals(prev, this) && prev.Authenticated) return;
                if (prev is not null && !ReferenceEquals(prev, this)) { try { prev.Close(); } catch { } }
                server._active = this;
                using (var doc = hello.ParseBody())
                {
                    PhoneName = JsonString(doc.RootElement, "name") ?? "Telefon";
                    var paired = JsonBool(doc.RootElement, "paired");
                    // Historia urządzeń (UI: „Ostatnie telefony” + szybkie rozpoznanie adresu).
                    server._settings.RecordRecentPhone(PhoneName, RemoteAddress, IsLoopback ? "usb" : "wifi");
                    server.PublishSnapshot();

                    if (paired)
                    {
                        // --- AUTH ---
                        var (k2, auth) = await ReadNextAsync();
                        if (k2 != ReadKind.Control || auth is null || auth.MessageType != Protocol.MtAuth)
                        {
                            SendControl(Protocol.MtError, new { code = "auth", message = "Oczekiwano potwierdzenia tożsamości telefonu." });
                            return;
                        }
                        using var adoc = auth.ParseBody();
                        var hmacB64 = JsonString(adoc.RootElement, "hmac");
                        if (!server.VerifyAuth(SessionId!, hmacB64))
                        {
                            SendControl(Protocol.MtError, new { code = "auth", message = "Nie udało się potwierdzić tożsamości telefonu. Sparuj urządzenia od nowa (przycisk „Zapomnij” w ustawieniach telefonu)." });
                            TelMicLog.Warn($"Odrzucono AUTH od {RemoteAddress} (telefon „{PhoneName}”).");
                            return;
                        }
                        var secret = server._vault.LoadSharedSecret()!;
                        server.OnAuthenticated(this, secret);
                    }
                    else
                    {
                        // --- PAROWANIE ---
                        var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
                        TelMicLog.Info($"Parowanie: telefon „{PhoneName}” czeka na kod {code}.");
                        server.PairingCodeShown?.Invoke(code);
                        SendControl(Protocol.MtPairCode, new { code });
                        byte[]? shared = null;
                        var deadline = DateTime.UtcNow.AddMinutes(3);
                        while (DateTime.UtcNow < deadline && !Closed && !ct.IsCancellationRequested)
                        {
                            var (k3, confirm) = await ReadNextAsync();
                            if (k3 == ReadKind.Eof) return;
                            if (k3 != ReadKind.Control || confirm is null) continue;
                            if (confirm.MessageType == Protocol.MtBye) return;
                            if (confirm.MessageType != Protocol.MtPairConfirm) continue;
                            using var cdoc = confirm.ParseBody();
                            var givenCode = JsonString(cdoc.RootElement, "code") ?? "";
                            var pubB64 = JsonString(cdoc.RootElement, "pub") ?? "";
                            if (!string.Equals(givenCode, code, StringComparison.Ordinal))
                            {
                                SendControl(Protocol.MtError, new { code = "pair", message = "Kod parowania się nie zgadza. Sprawdź, czy oba ekrany pokazują ten sam kod." });
                                TelMicLog.Warn("Parowanie: nieprawidłowy kod od telefonu.");
                                return;
                            }
                            using var mine = Ecdh.CreateKeyPair();
                            using var peer = Ecdh.ImportPublicSpki(Convert.FromBase64String(pubB64));
                            shared = Ecdh.DeriveSharedSecret(mine, peer);
                            server._vault.SaveSharedSecret(shared);
                            server.SendControlDirect(this, Protocol.MtPairResult, new
                            {
                                ok = true,
                                pub = Convert.ToBase64String(Ecdh.ExportPublicSpki(mine)),
                            });
                            server.PairingCompleted?.Invoke();
                            TelMicLog.Info("Parowanie zakończone — sekret zapisany (DPAPI).");
                            break;
                        }
                        if (shared is null) return;
                        server.OnAuthenticated(this, shared);
                    }
                }

                // --- Pętla sterowania po uwierzytelnieniu ---
                while (!Closed && !ct.IsCancellationRequested)
                {
                    var (k, frame) = await ReadNextAsync();
                    if (k == ReadKind.Eof) break;
                    if (k == ReadKind.Audio || frame is null) continue;
                    switch (frame.MessageType)
                    {
                        case Protocol.MtStatus:
                        {
                            using var doc = frame.ParseBody();
                            PhoneMuted = JsonBool(doc.RootElement, "muted", PhoneMuted);
                            BatteryPercent = JsonInt(doc.RootElement, "battery", BatteryPercent);
                            var sysMuted = JsonBool(doc.RootElement, "system_muted", false);
                            if (sysMuted && !_systemMutedShown)
                            {
                                _systemMutedShown = true;
                                server.Notice?.Invoke("Telefon informuje: system wyciszył nagrywanie (np. rozmowa telefoniczna). Dźwięk wróci automatycznie po zakończeniu rozmowy.");
                            }
                            else if (!sysMuted) _systemMutedShown = false;
                            server.PublishSnapshot();
                            break;
                        }
                        case Protocol.MtHeartbeat:
                            SendControl(Protocol.MtHeartbeat, new { });
                            break;
                        case Protocol.MtError:
                            TelMicLog.Warn($"Telefon zgłasza błąd: {frame.BodyJson}");
                            break;
                        case Protocol.MtBye:
                            return;
                    }
                    server.EvaluateTransmitLogic();
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                TelMicLog.Warn($"Połączenie z {RemoteAddress} zakończone: {ex.Message}");
            }
            finally
            {
                var wasActive = ReferenceEquals(server._active, this);
                if (wasActive)
                {
                    server._active = null;
                    server._startSent = false;
                    server._idleSince = null;
                    server._engine.ClearSession();
                    server.PublishSnapshot();
                    TelMicLog.Info($"Telefon „{PhoneName}” rozłączony.");
                }
                Close();
            }
        }
    }

    private void SendControlDirect(PhoneConnection conn, byte type, object body) => conn.SendControl(type, body);
}
