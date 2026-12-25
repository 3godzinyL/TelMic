using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace TelMic.Core;

/// <summary>Ramka sterująca (TCP, wewnątrz TLS): nagłówek 38 B + JSON.</summary>
public sealed record ControlFrame(
    byte MessageType,
    byte[] SessionId,
    uint Seq,
    long TimestampMs,
    string BodyJson)
{
    public JsonDocument ParseBody() => JsonDocument.Parse(BodyJson);
}

public static class ControlFrameCodec
{
    public static byte[] Encode(byte[] sessionId, uint seq, long timestampMs, byte messageType, string bodyJson)
    {
        if (sessionId.Length != 16) throw new ArgumentException("session_id musi mieć 16 bajtów", nameof(sessionId));
        var body = Encoding.UTF8.GetBytes(bodyJson);
        var frame = new byte[Protocol.ControlHeaderLen + body.Length];
        Protocol.MagicControl.CopyTo(frame.AsSpan(0, 4));
        frame[4] = Protocol.Version;
        frame[5] = messageType;
        sessionId.CopyTo(frame.AsSpan(6, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(22, 4), seq);
        BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(26, 8), timestampMs);
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(34, 4), (uint)body.Length);
        body.CopyTo(frame.AsSpan(Protocol.ControlHeaderLen));
        return frame;
    }

    /// <summary>Dekoduje ramkę z bufora zawierającego co najmniej jedną pełną ramkę.
    /// Zwraca ramkę i liczbę zużytych bajtów.</summary>
    public static bool TryDecode(ReadOnlySpan<byte> data, out ControlFrame? frame, out int consumed)
    {
        frame = null;
        consumed = 0;
        if (data.Length < Protocol.ControlHeaderLen) return false;
        if (!data[..4].SequenceEqual(Protocol.MagicControl)) return false;
        var version = data[4];
        if (version != Protocol.Version) return false;
        var mtype = data[5];
        var sid = data.Slice(6, 16).ToArray();
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(22, 4));
        var ts = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(26, 8));
        var bodyLen = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(34, 4));
        if (data.Length < Protocol.ControlHeaderLen + (long)bodyLen) return false;
        var body = Encoding.UTF8.GetString(data.Slice(Protocol.ControlHeaderLen, (int)bodyLen));
        frame = new ControlFrame(mtype, sid, seq, ts, body);
        consumed = Protocol.ControlHeaderLen + (int)bodyLen;
        return true;
    }
}

/// <summary>Rozebrany pakiet audio (jeszcze zaszyfrowany).</summary>
public sealed record AudioPacket(
    byte[] SessionId,
    uint Seq,
    long RtpTs,
    byte Flags,
    byte[] Nonce,
    byte[] Aad,
    byte[] Ciphertext)
{
    public bool IsDtx => (Flags & Protocol.FlagDtx) != 0;
}

public static class AudioPacketCodec
{
    public static bool TryParse(ReadOnlySpan<byte> data, out AudioPacket? packet)
    {
        packet = null;
        if (data.Length < Protocol.AudioHeaderLen) return false;
        if (!data[..4].SequenceEqual(Protocol.MagicAudio)) return false;
        var sid = data.Slice(4, 16).ToArray();
        var seq = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(20, 4));
        var rtpTs = BinaryPrimitives.ReadInt64LittleEndian(data.Slice(24, 8));
        var flags = data[32];
        var nonce = data.Slice(Protocol.AudioNonceOff, Protocol.AudioNonceLen).ToArray();
        var aad = data[..Protocol.AudioAadLen].ToArray();
        var ct = data[Protocol.AudioHeaderLen..].ToArray();
        packet = new AudioPacket(sid, seq, rtpTs, flags, nonce, aad, ct);
        return true;
    }

    /// <summary>Buduje nagłówek AAD (pierwsze 33 bajty pakietu).</summary>
    public static byte[] BuildHeader(byte[] sessionId, uint seq, long rtpTs, byte flags)
    {
        var h = new byte[Protocol.AudioAadLen];
        Protocol.MagicAudio.CopyTo(h.AsSpan(0, 4));
        sessionId.CopyTo(h.AsSpan(4, 16));
        BinaryPrimitives.WriteUInt32LittleEndian(h.AsSpan(20, 4), seq);
        BinaryPrimitives.WriteInt64LittleEndian(h.AsSpan(24, 8), rtpTs);
        h[32] = flags;
        return h;
    }

    /// <summary>Nonce = sól sesji (8 B) || seq low32 LE. Nigdy się nie powtarza w sesji.</summary>
    public static byte[] BuildNonce(ReadOnlySpan<byte> sessionSalt8, uint seq)
    {
        if (sessionSalt8.Length != 8) throw new ArgumentException("sól sesji musi mieć 8 bajtów");
        var n = new byte[Protocol.AudioNonceLen];
        sessionSalt8.CopyTo(n.AsSpan(0, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(n.AsSpan(8, 4), seq);
        return n;
    }
}
