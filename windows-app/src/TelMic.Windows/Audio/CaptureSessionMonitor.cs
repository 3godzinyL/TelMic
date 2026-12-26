using NAudio.CoreAudioApi;
using AudioSessionState = NAudio.CoreAudioApi.Interfaces.AudioSessionState;

namespace TelMic.Windows.Audio;

/// <summary>
/// Wykrywa, czy jakiś program aktywnie używa mikrofonu „CABLE Output”
/// (sesje WASAPI urządzenia nagrywającego). Dzięki temu PC wysyła telefonowi
/// START tylko, gdy trzeba (oszczędzanie baterii), a STOP — po kilku sekundach bezczynności.
/// Odpytuje co 1 s (tani odczyt sesji); to nie jest „odpytywanie telefonu w pętli”.
/// </summary>
public sealed class CaptureSessionMonitor : IDisposable
{
    private System.Threading.Timer? _timer;
    private volatile bool _last;
    private readonly int _ownPid = Environment.ProcessId;
    private bool _errorLogged;

    /// <summary>Zgłaszane tylko przy zmianie stanu (true = ktoś nagrywa przez CABLE Output).</summary>
    public event Action<bool>? MicInUseChanged;

    public bool MicInUse => _last;

    public void Start()
    {
        _timer?.Dispose();
        _timer = new System.Threading.Timer(_ => Poll(), null, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
    }

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    public void Dispose() => Stop();

    /// <summary>Jednorazowy odczyt stanu (też do diagnostyki). Nigdy nie rzuca — błąd COM nie może wywracać startu aplikacji.</summary>
    public bool PollOnce()
    {
        try { return PollInternal(); }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Monitor sesji CABLE Output: odczyt startowy nie powiódł się ({ex.Message}).");
            return false;
        }
    }

    private void Poll()
    {
        try
        {
            var now = PollInternal();
            if (now != _last)
            {
                _last = now;
                TelMicLog.Info($"CABLE Output: mikrofon {(now ? "UŻYWANY przez program" : "wolny")}.");
                MicInUseChanged?.Invoke(now);
            }
        }
        catch (Exception ex)
        {
            if (!_errorLogged)
            {
                TelMicLog.Warn($"Monitor sesji CABLE Output niedostępny ({ex.Message}). Bez tego telefon dostanie START tylko przy opcji „Zawsze nadawaj”.");
                _errorLogged = true;
            }
        }
    }

    private bool PollInternal()
    {
        using var enumerator = new MMDeviceEnumerator();
        MMDevice? cable = null;
        foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
        {
            if (dev.FriendlyName.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
            {
                cable = dev;
                break;
            }
        }
        if (cable is null) return false;
        using (cable)
        {
            var sessions = cable.AudioSessionManager;
            sessions.RefreshSessions();
            var collection = sessions.Sessions;
            for (var i = 0; i < collection.Count; i++)
            {
                using var session = collection[i];
                if (session.IsSystemSoundsSession) continue;
                if (session.GetProcessID == _ownPid) continue;
                if (session.State == AudioSessionState.AudioSessionStateActive)
                    return true;
            }
        }
        return false;
    }
}
