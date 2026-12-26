namespace TelMic.Core;

public enum FrameStatus { Ok, Plc, Dtx }

/// <summary>Jedna ramka po buforze jittera. Data=null dla PLC/DTX (wtedy odtwórz ciszę/FEC).</summary>
public sealed record JitterFrame(long RtpTs, byte[]? Data, byte Flags, FrameStatus Status, byte[]? Fec = null);

/// <summary>
/// Adaptacyjny bufor jittera — wierny port algorytmu z protocol/reference (Python).
/// Działa w czasie „próbek telefonu"; dryf zegarów koryguje osobny DriftController
/// (w aplikacji Windows jego współczynnik trafia do resamplera przed WASAPI).
/// </summary>
public sealed class JitterBuffer
{
    private readonly int _frame;
    private readonly long _minDelay;
    private readonly long _maxDelay;
    private readonly long _safety;

    private readonly Dictionary<long, (byte[] Data, byte Flags)> _buf = new();
    private long? _rtp0;
    private long _arrival0;
    private long? _nextRtp;

    public double Target { get; private set; }
    public double MaxRecentDelay { get; private set; }
    public int PlcCount { get; private set; }
    public int FecCount { get; private set; }
    public int DtxCount { get; private set; }
    public int Underflow { get; private set; }
    public int Buffered => _buf.Count;
    public long MaxDelaySamples => _maxDelay;

    public JitterBuffer(int sampleRate = Protocol.SampleRate, int minDelayMs = 20,
                        int startDelayMs = 60, int maxDelayMs = 200)
    {
        _frame = Protocol.FrameSamples;
        _minDelay = (long)(minDelayMs / 1000.0 * sampleRate);
        _maxDelay = (long)(maxDelayMs / 1000.0 * sampleRate);
        _safety = (long)(20 / 1000.0 * sampleRate);
        Target = startDelayMs / 1000.0 * sampleRate;
        MaxRecentDelay = Target;
    }

    public void Push(long rtpTs, byte[] data, byte flags, long arrivalLocal)
    {
        // Spóźnione/ponownie uporządkowane pakiety sprzed głowy odtwarzania nigdy nie zostaną
        // użyte — usuwamy je, żeby bufor nie rósł bez końca i nie mylił detekcji luk.
        if (_nextRtp is not null)
        {
            foreach (var stale in _buf.Keys.Where(k => k < _nextRtp.Value).ToList())
                _buf.Remove(stale);
            if (rtpTs < _nextRtp.Value) return;
        }
        _rtp0 ??= rtpTs;
        if (_buf.Count == 0 && _nextRtp is null) _arrival0 = arrivalLocal - (rtpTs - _rtp0.Value);
        if (_nextRtp is null && _buf.Count == 0)
        {
            // pierwsze przybycie ustawia kotwicę czasu
            _arrival0 = arrivalLocal - rtpTs;
            _rtp0 = rtpTs;
        }
        _buf[rtpTs] = (data, flags);

        long expected = _arrival0 + (rtpTs - _rtp0.Value);
        long delay = arrivalLocal - expected; // + późno / - wcześnie (bez wpływu dryfu)
        if (delay > 0)
        {
            MaxRecentDelay = Math.Max(MaxRecentDelay * 0.999 + delay * 0.001, delay);
        }
        else
        {
            MaxRecentDelay = Math.Max(_minDelay, MaxRecentDelay * 0.999);
        }
        double desired = Math.Min(_maxDelay, Math.Max(_minDelay, MaxRecentDelay + _safety));
        Target += (desired - Target) * 0.1;
    }

    public double PlayoutTime(long rtpTs) => _arrival0 + (rtpTs - (_rtp0 ?? 0)) + Target;

    private long? NextBufferedAfter(long after)
    {
        long? best = null;
        foreach (var k in _buf.Keys)
            if (k > after && (best is null || k < best.Value)) best = k;
        return best;
    }

    private bool HasLater() => _nextRtp is null ? _buf.Count > 0 : _buf.Keys.Any(k => k > _nextRtp.Value);

    /// <summary>Zwraca ramki, które należy teraz odtworzyć (localNow w próbkach lokalnego zegara).</summary>
    public List<JitterFrame> Tick(long localNow)
    {
        var output = new List<JitterFrame>();
        if (_nextRtp is null)
        {
            if (_buf.Count == 0) return output;
            _nextRtp = _buf.Keys.Min();
        }
        while (true)
        {
            long rtp = _nextRtp.Value;
            double pt = PlayoutTime(rtp);
            if (pt > localNow) break;

            if (_buf.TryGetValue(rtp, out var item))
            {
                _buf.Remove(rtp);
                if ((item.Flags & Protocol.FlagDtx) != 0)
                {
                    DtxCount++;
                    output.Add(new JitterFrame(rtp, null, item.Flags, FrameStatus.Dtx));
                }
                else
                {
                    output.Add(new JitterFrame(rtp, item.Data, item.Flags, FrameStatus.Ok));
                }
                _nextRtp = rtp + _frame;
            }
            else
            {
                // Brak pakietu: zgubiony albo jeszcze nie dotarł.
                double grace = Target + _frame * 2;
                if (pt + grace <= localNow || HasLater())
                {
                    var fecKey = NextBufferedAfter(rtp);
                    var fec = fecKey is not null ? _buf[fecKey.Value].Data : null;
                    PlcCount++;
                    if (fec is not null) FecCount++;
                    output.Add(new JitterFrame(rtp, null, 0, FrameStatus.Plc, fec));
                    _nextRtp = rtp + _frame;
                    Underflow++; // licznik „dogrywanych zapasowo" ramek — metryka jakości
                }
                else
                {
                    break;
                }
            }
        }
        return output;
    }

    public void Reset()
    {
        _buf.Clear();
        _rtp0 = null;
        _nextRtp = null;
        PlcCount = FecCount = DtxCount = Underflow = 0;
    }
}

/// <summary>
/// Estymator dryfu zegarów telefonu i karty dźwiękowej PC.
/// Zwrócony współczynnik (próbki wyjściowe / wejściowe) aplikuje resampler tuż przed WASAPI.
/// Dodatni dryf (zegar telefonu szybszy) ⇒ współczynnik &lt; 1.
/// Zakres ograniczony do ±500 ppm dla stabilności.
/// </summary>
public sealed class DriftController
{
    private readonly int _frame;
    private readonly double _k;
    private readonly double _minR;
    private readonly double _maxR;
    private long? _prevArrival;

    public double Drift { get; private set; }
    public double Ratio { get; private set; } = 1.0;

    public DriftController(int frame = Protocol.FrameSamples, double k = 0.01,
                           double minR = 0.9995, double maxR = 1.0005)
    {
        _frame = frame;
        _k = k;
        _minR = minR;
        _maxR = maxR;
    }

    public double Update(long arrivalLocal)
    {
        if (_prevArrival is null)
        {
            _prevArrival = arrivalLocal;
            return Ratio;
        }
        long dt = arrivalLocal - _prevArrival.Value;
        _prevArrival = arrivalLocal;
        if (dt <= 0) return Ratio;
        double frac = _frame / (double)dt - 1.0; // >0, gdy telefon szybszy
        Drift += _k * (frac - Drift);
        Ratio = Math.Clamp(1.0 / (1.0 + Drift), _minR, _maxR);
        return Ratio;
    }
}
