using System.Diagnostics;
using Concentus.Structs;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using TelMic.Core;

namespace TelMic.Windows.Audio;

/// <summary>
/// Silnik audio PC: pakiety (UDP/TCP) → odszyfrowanie AES-GCM → bufor jittera (adaptacyjny)
/// → dekodowanie Opus (PLC/FEC/DTX) → kompensacja dryfu zegarów (resampler liniowy)
/// → WASAPI (współdzielony, sterowany zdarzeniami) na urządzenie „CABLE Input”.
/// Format wyjściowy wynika z urządzenia; w razie potrzeby wykonywany jest resampling.
/// </summary>
public sealed class AudioEngine : IWaveProvider, IDisposable
{
    private readonly object _gate = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private JitterBuffer _jitter;
    private readonly DriftController _drift = new();
    // Celowo zarządzany dekoder Concentus (Structs) — bez natywnej zależności libopus na PC.
#pragma warning disable CS0618
    private readonly OpusDecoder _decoder = new(Protocol.SampleRate, 1);
#pragma warning restore CS0618

    private AudioCipher? _cipher;
    private byte[]? _sessionId;
    private WasapiPlayer? _player;
    private MMDevice? _device;
    private WaveFormat _format = new(Protocol.SampleRate, 2);

    // bufor próbek źródłowych (mono PCM16 po dekoderze)
    private readonly List<short> _queue = new();
    private int _qHead;
    private double _fracPos;

    public volatile float Gain = 1.0f;
    public volatile bool Muted;

    public event Action<float>? LevelChanged;
    public event Action<string>? DeviceProblem;

    private long _packets;
    private long _lastLevelTicks;
    private long _lastDecodeWarnTicks;
    private float _levelSmooth;

    public long PacketsReceived => Interlocked.Read(ref _packets);
    public long PlcFrames => _jitter.PlcCount;
    public long FecRecovered => _jitter.FecCount;
    public long DtxFrames => _jitter.DtxCount;
    public int EstimatedLatencyMs => (int)(_jitter.Target / 48.0) + 20;
    public string? CurrentDeviceName { get; private set; }
    public bool IsRunning => _player is not null;

    public AudioEngine()
    {
        // Start bufora: 60 ms (Wi-Fi); serwer ustawia 30 ms dla pętli lokalnej (kabel).
        _jitter = new JitterBuffer(Protocol.SampleRate, minDelayMs: 20, startDelayMs: 60, maxDelayMs: 200);
    }

    public WaveFormat WaveFormat => _format;

    private long ClockSamples() => (long)(_clock.Elapsed.TotalSeconds * Protocol.SampleRate);

    public void SetJitterStartDelayMs(int ms)
    {
        lock (_gate)
        {
            // Uwaga: bufor musi zostać PODMIENIONY (poprzednio tworzony egzemplarz był wyrzucany,
            // więc opóźnienie dla kabla USB nigdy nie działało).
            _jitter = new JitterBuffer(Protocol.SampleRate, 20, ms, 200);
        }
    }

    // ---------- Sesja ----------
    public void SetSession(byte[] key, byte[] salt, byte[] sessionId)
    {
        lock (_gate)
        {
            _cipher?.Dispose();
            _cipher = new AudioCipher(key, salt);
            _sessionId = sessionId;
            _jitter.Reset();
            _queue.Clear();
            _qHead = 0;
            _fracPos = 0;
            _packets = 0;
        }
        TelMicLog.Info("Silnik audio: ustawiono klucz sesji (nowy bufor jittera).");
    }

    public void ClearSession()
    {
        lock (_gate)
        {
            _cipher = null;
            _sessionId = null;
            _jitter.Reset();
            _queue.Clear();
            _qHead = 0;
            _fracPos = 0;
        }
    }

    /// <summary>Przyjmuje surowy pakiet audio (UDP lub TCP), odszyfrowuje i wrzuca do bufora jittera.</summary>
    public void Ingest(ReadOnlySpan<byte> rawPacket)
    {
        AudioCipher? cipher;
        byte[]? sid;
        lock (_gate) { cipher = _cipher; sid = _sessionId; }
        if (cipher is null || sid is null) return;

        if (!AudioPacketCodec.TryParse(rawPacket, out var pkt) || pkt is null) return;
        if (!pkt.SessionId.AsSpan().SequenceEqual(sid)) return;

        byte[] opus;
        try { opus = cipher.Decrypt(pkt); }
        catch (System.Security.Cryptography.CryptographicException)
        {
            TelMicLog.Warn("Pakiet audio: błąd odszyfrowania (odrzucono).");
            return;
        }

        long arrival = ClockSamples();
        _drift.Update(arrival); // dryf liczony z odstępów przybycia pakietów
        lock (_gate)
        {
            _jitter.Push(pkt.RtpTs, pkt.IsDtx ? Array.Empty<byte>() : opus, pkt.Flags, arrival);
        }
        Interlocked.Increment(ref _packets);
    }

    // ---------- Urządzenie ----------
    private MMDevice? FindCableInput()
    {
        using var enumerator = new MMDeviceEnumerator();
        foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (dev.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                return dev; // uwaga: nie disposed — należy do silnika do czasu restartu
        }
        return null;
    }

    public bool Start()
    {
        lock (_gate)
        {
            if (_player is not null) return true;
            try
            {
                _device = FindCableInput();
                if (_device is null)
                {
                    DeviceProblem?.Invoke("Nie wykryto urządzenia „CABLE Input”. Zainstaluj sterownik VB-CABLE (kreator pierwszego uruchomienia) i uruchom ponownie TelMic.");
                    TelMicLog.Warn("Silnik audio: brak urządzenia CABLE Input.");
                    return false;
                }
                CurrentDeviceName = _device.FriendlyName;
                _player = new WasapiPlayerBuilder()
                    .WithDevice(_device)
                    .WithSharedMode()
                    .WithEventSync()
                    .WithLatency(20)
                    .Build();
                try { _format = _player.DeviceMixFormat; }
                catch { _format = new WaveFormat(Protocol.SampleRate, 32, 2); }
                _player.Init(this);
                _player.Play();
                TelMicLog.Info($"Silnik audio: WASAPI → „{CurrentDeviceName}” format {_format.SampleRate} Hz, {_format.Channels} kanał(y), {_format.BitsPerSample} bit ({_format.Encoding}).");
                return true;
            }
            catch (Exception ex)
            {
                TelMicLog.Error($"Silnik audio: nie udało się uruchomić WASAPI: {ex.Message}");
                DeviceProblem?.Invoke("Nie udało się otworzyć urządzenia „CABLE Input”: " + ex.Message);
                try { _player?.Dispose(); } catch { }
                _player = null;
                return false;
            }
        }
    }

    /// <summary>Odświeża urządzenie (zniknięcie/zmiana sterownika). Wołane okresowo z UI.</summary>
    public void RefreshDevice()
    {
      try
      {
        var currentId = _player?.DeviceId;
        using var enumerator = new MMDeviceEnumerator();
        string? cableId = null;
        MMDevice? cable = null;
        foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            if (dev.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
            {
                cable = dev;
                cableId = dev.ID;
                break;
            }
        }
        if (cable is null)
        {
            if (_player is not null)
            {
                TelMicLog.Warn("Silnik audio: CABLE Input zniknął — zatrzymuję odtwarzanie.");
                Stop();
                DeviceProblem?.Invoke("Urządzenie „CABLE Input” zniknęło. Sprawdź sterownik VB-CABLE.");
            }
            return;
        }
        if (_player is null)
        {
            cable.Dispose();
            Start();
            return;
        }
        if (currentId is not null && cableId is not null && !string.Equals(currentId, cableId, StringComparison.Ordinal))
        {
            TelMicLog.Info("Silnik audio: zmieniło się urządzenie CABLE Input — restartuję odtwarzanie.");
            Stop(); // Stop().dispose'uje też _device — nie dispose'ujemy drugi raz tutaj
            cable.Dispose();
            Start();
        }
        else
        {
            cable.Dispose();
        }
      }
      catch (Exception ex)
      {
        // Timer odświeżania (UI) nie może wywracać aplikacji przy chwilowej awarii COM/WASAPI.
        TelMicLog.Warn($"Silnik audio: odświeżanie urządzenia nie powiodło się ({ex.Message}).");
      }
    }

    public void Stop()
    {
        lock (_gate)
        {
            try { _player?.Stop(); } catch { }
            try { _player?.Dispose(); } catch { }
            _player = null;
            try { _device?.Dispose(); } catch { }
            _device = null;
            CurrentDeviceName = null;
        }
    }

    public void Dispose()
    {
        Stop();
        _cipher?.Dispose();
        _decoder.Dispose();
    }

    // ---------- IWaveProvider ----------
    public int Read(Span<byte> buffer)
    {
        if (buffer.Length == 0) return 0;
        lock (_gate)
        {
            var fmt = _format;
            var blockAlign = Math.Max(1, fmt.BlockAlign);
            var outFrames = buffer.Length / blockAlign;
            if (outFrames == 0) return 0;

            PullFramesFromJitter();

            var step = (Protocol.SampleRate / (double)Math.Max(1, fmt.SampleRate)) / _drift.Ratio;
            var isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat;
            var bits = fmt.BitsPerSample;

            double sumSq = 0;
            var consumed = 0;
            var levelCount = 0;

            for (var i = 0; i < outFrames; i++)
            {
                float sample = 0f;
                var idx = (int)_fracPos;
                if (idx >= 1 && QueueCount > idx + 1)
                {
                    var s0 = QueueAt(idx);
                    var s1 = QueueAt(idx + 1);
                    var frac = _fracPos - idx;
                    var v = s0 + (s1 - s0) * frac;
                    sample = (float)(v / 32768.0);
                    sumSq += (double)sample * sample;
                    levelCount++;
                    consumed = idx;
                    _fracPos -= idx;
                }
                else if (QueueCount >= 2 && idx == 0)
                {
                    var s0 = QueueAt(0);
                    var s1 = QueueAt(1);
                    var v = s0 + (s1 - s0) * _fracPos;
                    sample = (float)(v / 32768.0);
                    sumSq += (double)sample * sample;
                    levelCount++;
                    consumed = 0;
                }
                _fracPos += step;

                float outSample = Muted ? 0f : SoftLimit(sample * (float)Gain);
                WriteSample(buffer, i * blockAlign, fmt.Channels, isFloat, bits, outSample);
            }

            if (consumed > 0)
            {
                _qHead += consumed;
                if (_qHead > 16384)
                {
                    _queue.RemoveRange(0, _qHead);
                    _qHead = 0;
                }
            }

            // poziom (RMS) z wygenerowanych próbek, raportowanie co ok. 100 ms
            var nowTicks = _clock.ElapsedTicks;
            if (levelCount > 0)
            {
                var rms = Math.Sqrt(sumSq / levelCount);
                _levelSmooth = (float)(_levelSmooth * 0.6 + rms * 0.4);
            }
            if (nowTicks - _lastLevelTicks > Stopwatch.Frequency / 10)
            {
                _lastLevelTicks = nowTicks;
                _levelSmooth *= 0.92f;
                LevelChanged?.Invoke(_levelSmooth * (float)Math.Abs(Gain));
            }
            return outFrames * blockAlign;
        }
    }

    /// <summary>Miękki limiter wyjściowy: kolano tanh powyżej 0.8 — wzmocnienie nie ścina głośnych
    /// sylab w ostre przestery (poprzednio twardy clamp przy gain &gt; 100%).</summary>
    private static float SoftLimit(float x)
    {
        const float t = 0.8f;
        var ax = Math.Abs(x);
        if (ax <= t) return x;
        var y = t + (1f - t) * (float)Math.Tanh((ax - t) / (1f - t));
        y = Math.Min(y, 0.98f);
        return x < 0f ? -y : y;
    }

    private static void WriteSample(Span<byte> dest, int offset, int channels, bool isFloat, int bits, float v)
    {
        // VB-CABLE bywa float albo PCM 16/24/32-bit zależnie od ustawień Windows —
        // zapisujemy dokładnie tyle bajtów, ile ma format urządzenia (inaczej dźwięk jest zniekształcony/uszkodzony).
        var bytes = isFloat ? 4 : Math.Max(1, bits / 8);
        for (var ch = 0; ch < channels; ch++)
        {
            var o = offset + ch * bytes;
            if (o + bytes > dest.Length) return;
            if (isFloat)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(dest.Slice(o, 4), v);
            }
            else if (bytes >= 4)
            {
                var s32 = (int)Math.Clamp(v * int.MaxValue, int.MinValue, int.MaxValue);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(dest.Slice(o, 4), s32);
            }
            else if (bytes == 3)
            {
                var s24 = (int)Math.Clamp(v * 8388607f, -8388608f, 8388607f);
                dest[o] = (byte)s24;
                dest[o + 1] = (byte)(s24 >> 8);
                dest[o + 2] = (byte)(s24 >> 16);
            }
            else
            {
                var s = (short)Math.Clamp(v * short.MaxValue, short.MinValue, short.MaxValue);
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(dest.Slice(o, 2), s);
            }
        }
    }

    private int QueueCount => _queue.Count - _qHead;
    private short QueueAt(int i) => _queue[_qHead + i];

    private void PullFramesFromJitter()
    {
        // Dociągnij ramki, które są już „należne” wg harmonogramu bufora.
        var frames = _jitter.Tick(ClockSamples());
        if (frames.Count == 0)
        {
            // jeszcze nie pora na kolejną ramkę albo bufor pusty — cisza w tej porcji
            return;
        }
        var pcm = new short[Protocol.FrameSamples];
        foreach (var f in frames)
        {
            DecodeFrameInto(f, pcm);
            _queue.AddRange(pcm);
        }
        // zabezpieczenie przed przepełnieniem (np. po zawieszeniu systemu)
        while (QueueCount > Protocol.SampleRate * 2)
        {
            var drop = Math.Min(QueueCount, Protocol.FrameSamples);
            _qHead += drop;
            TelMicLog.Warn("Silnik audio: przepełnienie kolejki PCM — odrzucam najstarszą ramkę.");
        }
    }

    private void DecodeFrameInto(JitterFrame f, short[] pcm)
    {
        Array.Clear(pcm);
        try
        {
            switch (f.Status)
            {
                case FrameStatus.Ok:
                    if (f.Data is { Length: > 0 })
                    {
                        _decoder.Decode(f.Data.AsSpan(), pcm.AsSpan(), Protocol.FrameSamples, false);
                    }
                    break;
                case FrameStatus.Dtx:
                    // cisza intencjonalna — pcm już wyzerowane
                    break;
                case FrameStatus.Plc:
                    if (f.Fec is { Length: > 0 })
                    {
                        // FEC: pakiet następny niesie odtworzenie tej ramki
                        _decoder.Decode(f.Fec.AsSpan(), pcm.AsSpan(), Protocol.FrameSamples, true);
                    }
                    else
                    {
                        // PLC: dekoder bez danych (concealment) wygładza ubytek
                        _decoder.Decode(ReadOnlySpan<byte>.Empty, pcm.AsSpan(), Protocol.FrameSamples, false);
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            var now = _clock.ElapsedTicks;
            if (now - _lastDecodeWarnTicks > Stopwatch.Frequency) // max 1 wpis/s — ramki lecą 50/s
            {
                _lastDecodeWarnTicks = now;
                TelMicLog.Warn($"Dekoder Opus: błąd ramki ({ex.Message}) — cisza.");
            }
            Array.Clear(pcm);
        }
    }
}
