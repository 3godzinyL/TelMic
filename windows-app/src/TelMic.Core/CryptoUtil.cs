using System.Security.Cryptography;
using System.Text;

namespace TelMic.Core;

/// <summary>
/// Kryptografia TelMic. Ręczny HKDF-SHA256 (RFC 5869) — zgodny bajt w bajt
/// z implementacją Python (cryptography) i Kotlin (ręczny HKDF).
/// </summary>
public static class CryptoUtil
{
    /// <summary>HKDF-SHA256(IKM=sharedSecret, salt=sessionSalt, info="telmic-audio-v1", L=16).</summary>
    public static byte[] DeriveAudioKey(ReadOnlySpan<byte> sharedSecret, ReadOnlySpan<byte> sessionSalt)
    {
        // Extract: PRK = HMAC-Hash(salt, IKM)
        byte[] prk;
        using (var extract = new HMACSHA256(sessionSalt.ToArray()))
            prk = extract.ComputeHash(sharedSecret.ToArray());

        // Expand (L=16 < 32, wystarcza jedna iteracja):
        //   T1 = HMAC(PRK, info || 0x01); OKM = T1[..16]
        byte[] info = Encoding.ASCII.GetBytes("telmic-audio-v1");
        using var expand = new HMACSHA256(prk);
        var input = new byte[info.Length + 1];
        info.CopyTo(input.AsSpan());
        input[^1] = 0x01;
        var okm = expand.ComputeHash(input);
        return okm[..16];
    }

    /// <summary>HMAC-SHA256(key=sharedSecret, msg=sessionId) — dowód posiadania sekretu.</summary>
    public static byte[] AuthHmac(ReadOnlySpan<byte> sessionId, ReadOnlySpan<byte> sharedSecret)
    {
        using var h = new HMACSHA256(sharedSecret.ToArray());
        return h.ComputeHash(sessionId.ToArray());
    }

    public static byte[] RandomBytes(int n) => RandomNumberGenerator.GetBytes(n);

    /// <summary>Odcisk SHA-256 certyfikatu jako hex (do przypinania na telefonie i kodu QR).</summary>
    public static string FingerprintHex(ReadOnlySpan<byte> certDer)
    {
        var hash = SHA256.HashData(certDer);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>
/// AES-128-GCM dla pakietów audio. Uwaga: .NET AesGcm jest dostępne na Windows 10/11
/// (ChaCha20-Poly1305 nie jest obsługiwane przez Schannel/.NET na Win10 — dlatego AES-GCM).
/// </summary>
public sealed class AudioCipher : IDisposable
{
    private readonly AesGcm _aes;
    private readonly byte[] _salt;

    public AudioCipher(byte[] key16, byte[] sessionSalt8)
    {
        if (key16.Length != 16) throw new ArgumentException("klucz AES musi mieć 16 bajtów", nameof(key16));
        if (sessionSalt8.Length != 8) throw new ArgumentException("sól sesji musi mieć 8 bajtów", nameof(sessionSalt8));
        _aes = new AesGcm(key16, Protocol.GcmTagLen);
        _salt = sessionSalt8;
    }

    /// <summary>Szyfruje ramkę Opus i zwraca cały pakiet: nagłówek(33) || nonce(12) || CT+tag.</summary>
    public byte[] EncryptPacket(byte[] sessionId, uint seq, long rtpTs, byte flags, ReadOnlySpan<byte> opusFrame)
    {
        var header = AudioPacketCodec.BuildHeader(sessionId, seq, rtpTs, flags);
        var nonce = AudioPacketCodec.BuildNonce(_salt, seq);
        var cipher = new byte[opusFrame.Length];
        var tag = new byte[Protocol.GcmTagLen];
        _aes.Encrypt(nonce, opusFrame, cipher, tag, header);

        var packet = new byte[Protocol.AudioHeaderLen + cipher.Length + tag.Length];
        header.CopyTo(packet.AsSpan(0, Protocol.AudioAadLen));
        nonce.CopyTo(packet.AsSpan(Protocol.AudioNonceOff, Protocol.AudioNonceLen));
        cipher.CopyTo(packet.AsSpan(Protocol.AudioHeaderLen));
        tag.CopyTo(packet.AsSpan(Protocol.AudioHeaderLen + cipher.Length));
        return packet;
    }

    /// <summary>Deszyfruje pakiet. Zwraca bajty Opus. Rzuca CryptographicException przy błędnym tagu/AAD.</summary>
    public byte[] Decrypt(AudioPacket packet)
    {
        var ct = packet.Ciphertext;
        if (ct.Length < Protocol.GcmTagLen) throw new CryptographicException("pakiet audio za krótki");
        var cipher = ct.AsSpan(0, ct.Length - Protocol.GcmTagLen);
        var tag = ct.AsSpan(ct.Length - Protocol.GcmTagLen);
        var plain = new byte[cipher.Length];
        _aes.Decrypt(packet.Nonce, cipher, tag, plain, packet.Aad);
        return plain;
    }

    public byte[] Decrypt(ReadOnlySpan<byte> rawPacket)
    {
        if (!AudioPacketCodec.TryParse(rawPacket, out var p) || p is null)
            throw new CryptographicException("nieprawidłowy pakiet audio");
        return Decrypt(p);
    }

    public void Dispose() => _aes.Dispose();
}

/// <summary>Pary kluczy ECDH P-256. Klucz publiczny wymieniamy jako SPKI DER (Base64 w JSON).</summary>
public static class Ecdh
{
    public static ECDiffieHellman CreateKeyPair()
    {
        return ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    }

    public static byte[] ExportPublicSpki(ECDiffieHellman keyPair) =>
        keyPair.ExportSubjectPublicKeyInfo();

    public static ECDiffieHellman ImportPublicSpki(ReadOnlySpan<byte> spkiDer)
    {
        var pub = ECDiffieHellman.Create();
        pub.ImportSubjectPublicKeyInfo(spkiDer, out _);
        return pub;
    }

    /// <summary>
    /// Wspólny sekret ECDH P-256 = surowa współrzędna X (32 B, big-endian).
    /// Używamy DeriveRawSecretAgreement: DeriveKeyMaterial w .NET dokleja krok KDF
    /// i NIE jest zgodny z Androidem (KeyAgreement.generateSecret = IEEE P1363 X)
    /// ani z Pythonem (exchange() = X). Zgodność zweryfikowana testem integracyjnym
    /// protocol/reference/mock_pc.py ↔ TelMic.FakePhone (odszyfrowanie AES-GCM).
    /// </summary>
    public static byte[] DeriveSharedSecret(ECDiffieHellman mine, ECDiffieHellman peerPublic)
    {
        using var pubKey = peerPublic.PublicKey;
        return mine.DeriveRawSecretAgreement(pubKey);
    }
}
