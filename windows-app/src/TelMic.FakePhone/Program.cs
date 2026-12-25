using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Concentus;
using Concentus.Enums;
using Concentus.Structs;
using TelMic.Core;

// Sztuczny telefon TelMic (CLI) — testuje aplikację Windows bez prawdziwego urządzenia.
// Przykłady:
//   TelMic.FakePhone --host 127.0.0.1 --minutes 2 --mode tone
//   TelMic.FakePhone --host 192.168.1.20 --minutes 0 --mode walk --always
// Pierwsze połączenie paruje (kod pokaże się na obu ekranach — wpisz na PC i naciśnij Enter tutaj).

string GetArg(string name, string def)
{
    for (var i = 0; i < args.Length - 1; i++)
        if (args[i] == name) return args[i + 1];
    return def;
}
bool HasArg(string name) => args.Contains(name);

if (HasArg("--help") || HasArg("-h"))
{
    Console.WriteLine("""
        TelMic — sztuczny telefon (testowy)
        Użycie: TelMic.FakePhone --host ADRES [--port 52341] [--minutes MIN] [--mode tone|noise|silence|walk] [--always] [--bitrate 32000]
          --host      adres IP komputera (dla kabla: 127.0.0.1 po adb reverse)
          --minutes   ile minut nadawać (0 = bez ograniczenia)
          --mode      tone=ton 440 Hz, noise=szum, silence=cisza DTX, walk=mieszany co 5 s
          --always    nadawaj od razu po połączeniu, ignoruj STOP
          --bitrate   32000 lub 64000
        Sekret parowania zapisywany jest w telmic-fake-secret.txt obok programu (testowy!). Usuń go, aby sparować od nowa.
        """);
    return 0;
}

var host = GetArg("--host", "127.0.0.1");
var port = int.Parse(GetArg("--port", Protocol.ControlPort.ToString()));
var minutes = int.Parse(GetArg("--minutes", "2"));
var mode = GetArg("--mode", "tone");
var always = HasArg("--always");
var bitrate = int.Parse(GetArg("--bitrate", "32000"));

var secretPath = Path.Combine(AppContext.BaseDirectory, "telmic-fake-secret.txt");
byte[]? sharedSecret = null;
string? pinnedFp = null;
if (File.Exists(secretPath))
{
    var lines = File.ReadAllLines(secretPath);
    if (lines.Length >= 1) sharedSecret = Convert.FromBase64String(lines[0].Trim());
    if (lines.Length >= 2) pinnedFp = lines[1].Trim();
}
bool paired = sharedSecret is not null;

using var tcp = new TcpClient();
Console.WriteLine($"Łączenie z {host}:{port} …");
await tcp.ConnectAsync(host, port);
tcp.NoDelay = true;
var stream = tcp.GetStream();

string? seenFp = null;
using var ssl = new SslStream(stream, leaveInnerStreamOpen: false, (sender, cert, chain, errors) =>
{
    if (cert is null) return false;
    seenFp = CryptoUtil.FingerprintHex(cert.GetRawCertData());
    if (pinnedFp is not null && !string.Equals(pinnedFp, seenFp, StringComparison.OrdinalIgnoreCase))
    {
        Console.WriteLine($"UWAGA: certyfikat PC zmienił się! Przypięty: {pinnedFp}, obecny: {seenFp}");
        return false;
    }
    return true;
});
await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
{
    TargetHost = host,
    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
});

Console.WriteLine($"Połączono (TLS). Odcisk certyfikatu PC: {seenFp}");
if (pinnedFp is null && seenFp is not null)
{
    // Przypinamy przy pierwszym kontakcie (parowanie chroni kod na obu ekranach).
    pinnedFp = seenFp;
}

var sessionId = CryptoUtil.RandomBytes(16);
var gate = new object();
uint controlSeq = 0;
ECDiffieHellman? pendingKp = null; // para kluczy ECDH na czas parowania

void SendControl(byte type, object bodyObj)
{
    var json = JsonSerializer.Serialize(bodyObj);
    var bytes = ControlFrameCodec.Encode(sessionId, controlSeq++, Environment.TickCount64, type, json);
    lock (gate)
    {
        ssl.Write(bytes);
        ssl.Flush();
    }
}

async Task<int> ReadExactAsync(Memory<byte> buf)
{
    var total = 0;
    while (total < buf.Length)
    {
        var n = await ssl.ReadAsync(buf[total..]);
        if (n <= 0) break;
        total += n;
    }
    return total;
}

async Task<ControlFrame?> ReadFrameAsync()
{
    var header = new byte[Protocol.ControlHeaderLen];
    if (await ReadExactAsync(header) < header.Length) return null;
    var bodyLen = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(34, 4));
    var body = new byte[bodyLen];
    if (bodyLen > 0 && await ReadExactAsync(body) < body.Length) return null;
    return new ControlFrame(header[5], header[6..22].ToArray(),
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(22, 4)),
        System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(26, 8)),
        Encoding.UTF8.GetString(body));
}

SendControl(Protocol.MtHello, new { name = "Sztuczny telefon", paired, proto_min = 1, proto_max = 1 });

if (paired)
{
    SendControl(Protocol.MtAuth, new { hmac = Convert.ToBase64String(CryptoUtil.AuthHmac(sessionId, sharedSecret!)) });
}

#pragma warning disable CS0618 // zarządzany enkoder Concentus — celowy wybór (brak zależności natywnej)
using var encoder = new OpusEncoder(Protocol.SampleRate, 1, OpusApplication.OPUS_APPLICATION_VOIP);
#pragma warning restore CS0618
encoder.Bitrate = bitrate;
encoder.Complexity = 5;
encoder.UseInbandFEC = true;
encoder.UseDTX = true;
encoder.UseVBR = true;

AudioCipher? cipher = null;
string transport = "udp";
var audioPort = Protocol.AudioPort;
UdpClient? udp = null;
try { udp = new UdpClient(); udp.Connect(host, Protocol.AudioPort); } catch { udp = null; }

var sending = new ManualResetEventSlim(always);
var stopAll = new ManualResetEventSlim(false);
long sentCount = 0;
uint audioSeq = 0;
long rtpTs = 0;
var rng = new Random(1234);
var pcm = new short[Protocol.FrameSamples];
var opusBuf = new byte[4000];
var startedAt = Stopwatch.StartNew();

void SendAudioPacket(byte[] opus, byte flags)
{
    if (cipher is null) return;
    var pkt = cipher.EncryptPacket(sessionId, audioSeq++, rtpTs, flags, opus);
    rtpTs += Protocol.FrameSamples;
    Interlocked.Increment(ref sentCount);
    try
    {
        if (transport == "tcp")
        {
            var len = new byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(len, (uint)pkt.Length);
            lock (gate)
            {
                ssl.Write(len);
                ssl.Write(pkt);
                ssl.Flush();
            }
        }
        else if (udp is not null)
        {
            udp.Send(pkt);
        }
    }
    catch { /* zerwane połączenie — główna pętla to zauważy */ }
}

void GenerateFrame(long frameIndex)
{
    var effectiveMode = mode;
    if (mode == "walk")
    {
        var phase = (int)((frameIndex / 250) % 4); // co 5 s (250 ramek)
        effectiveMode = phase switch { 0 => "tone", 1 => "silence", 2 => "noise", _ => "tone" };
    }
    if (effectiveMode == "silence")
    {
        SendAudioPacket(Array.Empty<byte>(), Protocol.FlagDtx);
        return;
    }
    for (var i = 0; i < pcm.Length; i++)
    {
        var t = (frameIndex * Protocol.FrameSamples + i) / (double)Protocol.SampleRate;
        pcm[i] = effectiveMode switch
        {
            "tone" => (short)(0.30 * short.MaxValue * Math.Sin(2 * Math.PI * 440 * t)),
            "noise" => (short)(rng.Next(-9000, 9000)),
            _ => 0,
        };
    }
    var len = encoder.Encode(pcm, 0, Protocol.FrameSamples, opusBuf, 0, opusBuf.Length);
    SendAudioPacket(opusBuf.AsSpan(0, len).ToArray(), 0);
}

var senderTask = Task.Run(() =>
{
    long frame = 0;
    var sw = Stopwatch.StartNew();
    while (!stopAll.IsSet)
    {
        if (minutes > 0 && startedAt.Elapsed.TotalMinutes >= minutes)
        {
            Console.WriteLine($"Minął czas nadawania ({minutes} min). Kończę…");
            Environment.Exit(0);
        }
        if (sending.IsSet && cipher is not null)
        {
            GenerateFrame(frame++);
            var target = TimeSpan.FromMilliseconds(frame * Protocol.FrameMs);
            var wait = target - sw.Elapsed;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
        }
        else
        {
            Thread.Sleep(5);
            sw.Restart();
            frame = 0;
        }
    }
});

// Pętla odbioru sterowania
while (!stopAll.IsSet)
{
    var frameMsg = await ReadFrameAsync();
    if (frameMsg is null)
    {
        Console.WriteLine("Połączenie zamknięte przez komputer.");
        break;
    }
    switch (frameMsg.MessageType)
    {
        case Protocol.MtPairCode:
        {
            using var body = frameMsg.ParseBody();
            var code = body.RootElement.GetProperty("code").GetString();
            Console.WriteLine($"\n=== KOD PAROWANIA: {code} ===");
            Console.WriteLine("Ten sam kod musi pokazać się na komputerze. Naciśnij Enter, aby potwierdzić parowanie…");
            Console.ReadLine();
            var kp = Ecdh.CreateKeyPair();
            var pub = Convert.ToBase64String(Ecdh.ExportPublicSpki(kp));
            SendControl(Protocol.MtPairConfirm, new { code, pub });
            // zachowujemy parę do dokończenia po PAIR_RESULT — uproszczone: trzymamy w zmiennej sesji procesu
            pendingKp = kp;
            break;
        }
        case Protocol.MtPairResult:
        {
            using var body = frameMsg.ParseBody();
            var ok = body.RootElement.GetProperty("ok").GetBoolean();
            if (!ok || pendingKp is null)
            {
                Console.WriteLine("Parowanie odrzucone przez komputer.");
                stopAll.Set();
                break;
            }
            var pcPubBytes = Convert.FromBase64String(body.RootElement.GetProperty("pub").GetString()!);
            using var pcPub = Ecdh.ImportPublicSpki(pcPubBytes);
            sharedSecret = Ecdh.DeriveSharedSecret(pendingKp, pcPub);
            pendingKp.Dispose();
            pendingKp = null;
            File.WriteAllLines(secretPath, new[]
            {
                Convert.ToBase64String(sharedSecret),
                pinnedFp ?? ""
            });
            Console.WriteLine($"Sparowano. Sekret testowy zapisany w: {secretPath}");
            paired = true;
            break;
        }
        case Protocol.MtConfig:
        {
            using var body = frameMsg.ParseBody();
            var root = body.RootElement;
            var salt = Convert.FromBase64String(root.GetProperty("session_salt").GetString()!);
            if (root.TryGetProperty("transport", out var tr)) transport = tr.GetString() ?? "udp";
            if (root.TryGetProperty("audio_port", out var ap)) audioPort = ap.GetInt32();
            if (sharedSecret is null)
            {
                Console.WriteLine("CONFIG bez sekretu — nie mogę szyfrować. Rozłączam.");
                stopAll.Set();
                break;
            }
            cipher?.Dispose();
            cipher = new AudioCipher(CryptoUtil.DeriveAudioKey(sharedSecret, salt), salt);
            try { udp?.Connect(host, audioPort); } catch { }
            Console.WriteLine($"CONFIG: transport={transport}, port audio={audioPort}, bitrate={bitrate}");
            if (always) sending.Set();
            break;
        }
        case Protocol.MtStart:
            Console.WriteLine("START od komputera — zaczynam nadawać.");
            sending.Set();
            break;
        case Protocol.MtStop:
            Console.WriteLine("STOP od komputera — przestaję nadawać.");
            if (!always) sending.Reset();
            break;
        case Protocol.MtHeartbeat:
            SendControl(Protocol.MtHeartbeat, new { battery = 100 });
            break;
        case Protocol.MtError:
            Console.WriteLine($"Błąd z komputera: {frameMsg.BodyJson}");
            break;
        case Protocol.MtBye:
            stopAll.Set();
            break;
    }
}

try { SendControl(Protocol.MtBye, new { }); } catch { }
Console.WriteLine($"Koniec. Wysłano pakietów audio: {sentCount}");
return 0;

