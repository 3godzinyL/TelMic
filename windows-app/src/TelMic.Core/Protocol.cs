namespace TelMic.Core;

/// <summary>
/// Stałe protokołu TelMic — zgodne co do bajtu z protocol/reference (Python)
/// i aplikacją Android (Kotlin). Wszystkie liczby wielobajtowe: little-endian.
/// </summary>
public static class Protocol
{
    public const int Version = 1;

    public static ReadOnlySpan<byte> MagicControl => "TELM"u8;
    public static ReadOnlySpan<byte> MagicAudio => "TELA"u8;

    public const int ControlPort = 52341;
    public const int AudioPort = 52342;
    public const string MdnsType = "_telmic._tcp";

    public const int SampleRate = 48000;
    public const int FrameSamples = 960; // 20 ms @ 48 kHz
    public const int FrameMs = 20;

    // Typy komunikatów sterujących
    public const byte MtHello = 1;
    public const byte MtAuth = 2;
    public const byte MtPairCode = 3;
    public const byte MtPairConfirm = 4;
    public const byte MtPairResult = 5;
    public const byte MtConfig = 6;
    public const byte MtStart = 7;
    public const byte MtStop = 8;
    public const byte MtStatus = 9;
    public const byte MtHeartbeat = 10;
    public const byte MtBye = 11;
    public const byte MtError = 12;

    public const byte FlagDtx = 0x01; // pakiet-cisza (DTX), nie zgubiony pakiet

    public const int ControlHeaderLen = 38;
    public const int AudioHeaderLen = 45;
    public const int AudioAadLen = 33;
    public const int AudioNonceOff = 33;
    public const int AudioNonceLen = 12;
    public const int GcmTagLen = 16;
}
