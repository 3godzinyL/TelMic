using System.Text.Json;
using TelMic.Core;
using Xunit;

namespace TelMic.Core.Tests;

/// <summary>Testy zgodności z wektorami z protocol/test_vectors (generowanymi przez referencję Python).</summary>
public class Vectors
{
    private static string FindVectorsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "protocol", "test_vectors");
            if (Directory.Exists(candidate)) return candidate;
            candidate = Path.Combine(dir.FullName, "..", "..", "..", "..", "protocol", "test_vectors");
            if (Directory.Exists(Path.GetFullPath(candidate))) return Path.GetFullPath(candidate);
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Nie znaleziono katalogu protocol/test_vectors");
    }

    private static JsonElement Load(string file)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindVectorsDir(), file)));
        return doc.RootElement.Clone();
    }

    private static byte[] Hex(string hex) => Convert.FromHexString(hex);

    [Fact]
    public void ControlFrameVector_Decodes()
    {
        var v = Load("control_frame.json");
        var raw = Hex(v.GetProperty("hex").GetString()!);
        Assert.True(ControlFrameCodec.TryDecode(raw, out var frame, out var consumed));
        Assert.Equal(raw.Length, consumed);
        Assert.Equal(Protocol.MtHello, frame!.MessageType);
        Assert.Equal(7u, frame.Seq);
        Assert.Equal(1700000000000L, frame.TimestampMs);
        using var body = frame.ParseBody();
        Assert.Equal("Mój PC", body.RootElement.GetProperty("name").GetString());
        Assert.False(body.RootElement.GetProperty("paired").GetBoolean());
    }

    [Fact]
    public void AudioPacketVector_Decrypts()
    {
        var keys = Load("keys.json");
        var ap = Load("audio_packet.json");
        var salt = Hex(ap.GetProperty("session_salt_hex").GetString()!);
        var key = Hex(ap.GetProperty("audio_key_hex").GetString()!);
        var shared = Hex(keys.GetProperty("shared_secret_hex").GetString()!);
        // HKDF musi dać ten sam klucz co wektor (Python).
        Assert.Equal(key, CryptoUtil.DeriveAudioKey(shared, salt));

        var raw = Hex(ap.GetProperty("hex").GetString()!);
        Assert.True(AudioPacketCodec.TryParse(raw, out var packet));
        using var cipher = new AudioCipher(key, salt);
        var opus = cipher.Decrypt(packet!);
        Assert.Equal(ap.GetProperty("expected_decrypted_opus_hex").GetString(), Convert.ToHexString(opus).ToLowerInvariant());
    }

    [Fact]
    public void AuthHmacVector_Matches()
    {
        var keys = Load("keys.json");
        var sid = Hex(keys.GetProperty("session_id_hex").GetString()!);
        var shared = Hex(keys.GetProperty("shared_secret_hex").GetString()!);
        var hmac = CryptoUtil.AuthHmac(sid, shared);
        Assert.Equal(keys.GetProperty("auth_hmac_hex").GetString(), Convert.ToHexString(hmac).ToLowerInvariant());
    }

    [Fact]
    public void Ecdh_BothSidesDeriveSameSecret()
    {
        using var a = Ecdh.CreateKeyPair();
        using var b = Ecdh.CreateKeyPair();
        var aPub = Ecdh.ImportPublicSpki(Ecdh.ExportPublicSpki(a));
        var bPub = Ecdh.ImportPublicSpki(Ecdh.ExportPublicSpki(b));
        var sa = Ecdh.DeriveSharedSecret(a, bPub);
        var sb = Ecdh.DeriveSharedSecret(b, aPub);
        Assert.Equal(sa, sb);
        Assert.Equal(32, sa.Length); // P-256: współrzędna X = 32 bajty
        aPub.Dispose(); bPub.Dispose();
    }

    [Fact]
    public void AudioCipher_RoundTrip_AndTamperDetected()
    {
        var sid = CryptoUtil.RandomBytes(16);
        var salt = CryptoUtil.RandomBytes(8);
        var key = CryptoUtil.DeriveAudioKey(CryptoUtil.RandomBytes(32), salt);
        using var cipher = new AudioCipher(key, salt);
        var opus = new byte[] { 1, 2, 3, 4, 5 };
        for (uint seq = 0; seq < 3; seq++)
        {
            var pkt = cipher.EncryptPacket(sid, seq, seq * 960L, 0, opus);
            Assert.Equal(opus, cipher.Decrypt(pkt));
        }
        var tampered = cipher.EncryptPacket(sid, 9, 8640, 0, opus);
        tampered[^1] ^= 0xFF;
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => cipher.Decrypt(tampered));
    }
}
