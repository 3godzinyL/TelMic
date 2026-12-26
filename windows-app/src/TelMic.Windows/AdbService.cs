using System.Diagnostics;
using TelMic.Core;

namespace TelMic.Windows;

/// <summary>
/// Obsługa ADB: śledzi urządzenia poleceniem `adb track-devices` i po każdym
/// podłączeniu autoryzowanym urządzeniu ustawia `adb reverse tcp:52341`.
/// Telefon łączy się wtedy z 127.0.0.1 (bez uprawnienia ACCESS_LOCAL_NETWORK).
/// Stany unauthorized/offline zgłaszamy po ludzku w UI.
/// </summary>
public sealed class AdbService : IDisposable
{
    private CancellationTokenSource _cts = new();
    private readonly Dictionary<string, string> _devices = new();
    private readonly object _devicesGate = new();
    private Task? _loop;
    private Process? _trackProc;
    private volatile bool _running;

    public string? AdbPath { get; set; }
    public event Action<string>? Notice; // komunikat PL do UI/logu

    public AdbService(string? adbPath) => AdbPath = adbPath;

    public void Start()
    {
        if (_running) return;
        if (_cts.IsCancellationRequested) _cts = new CancellationTokenSource(); // po Stop() poprzedni token jest martwy
        if (string.IsNullOrWhiteSpace(AdbPath))
        {
            TelMicLog.Warn("ADB nie znaleziono — tryb kabla niedostępny. Pobierz platform-tools w kreatorze pierwszego uruchomienia.");
            return;
        }
        _running = true;
        _loop = Task.Run(() => TrackLoopAsync(_cts.Token));
    }

    /// <summary>Zmienia ścieżkę adb (np. po pobraniu w kreatorze) i uruchamia śledzenie od nowa.</summary>
    public void SetPathAndRestart(string? path)
    {
        AdbPath = path;
        if (_running) { Stop(); _running = false; }
        Start();
    }

    public void Stop()
    {
        _running = false;
        try { _cts.Cancel(); } catch { }
        try { _trackProc?.Kill(); } catch { }
    }

    public void Dispose() => Stop();

    /// <summary>Ponownie ustawia reverse dla wszystkich urządzeń (np. po wybudzeniu komputera).</summary>
    public Task RefreshAllAsync() => EnsureReverseForAllAsync(CancellationToken.None);

    private async Task TrackLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // Najpierw jednorazowe ustawienie reverse dla już podłączonych urządzeń
                // (track-devices zgłasza dopiero zmiany).
                await EnsureReverseForAllAsync(ct);

                var psi = new ProcessStartInfo(AdbPath!, "track-devices")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi);
                if (proc is null) throw new InvalidOperationException("nie udało się uruchomić adb");
                _trackProc = proc;
                TelMicLog.Info("ADB: śledzenie urządzeń (track-devices) aktywne.");
                while (!ct.IsCancellationRequested && !proc.HasExited)
                {
                    var line = await proc.StandardOutput.ReadLineAsync(ct);
                    if (line is null) break;
                    HandleDeviceLine(line);
                }
                if (!ct.IsCancellationRequested)
                    TelMicLog.Warn("ADB: proces track-devices zakończony — ponawiam za 2 s.");
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                TelMicLog.Warn($"ADB: błąd ({ex.Message}) — ponawiam za 3 s.");
            }
            try { await Task.Delay(3000, ct); } catch (OperationCanceledException) { break; }
        }
    }

    private Task EnsureReverseForAllAsync(CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            var output = await RunAdbAsync("devices", ct);
            if (string.IsNullOrWhiteSpace(output)) return;
            foreach (var rawLine in output.Split('\n'))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal)) continue;
                HandleDeviceLine(line.Split(' ')[0] + "\t" + ExtractState(line));
            }
        }, ct);
    }

    private static string ExtractState(string devicesLine)
    {
        foreach (var s in new[] { "unauthorized", "offline", "device" })
            if (devicesLine.Contains("\t" + s) || devicesLine.Contains(" " + s)) return s;
        return "unknown";
    }

    private void HandleDeviceLine(string line)
    {
        var parts = line.Split('\t');
        if (parts.Length < 2) return;
        var serial = parts[0].Trim();
        var state = parts[1].Trim();
        if (serial.Length == 0) return;

        string? previous;
        lock (_devicesGate)
        {
            previous = _devices.TryGetValue(serial, out var p) ? p : null;
            _devices[serial] = state;
        }
        if (previous == state && state == "device") return; // reverse już ustawiony

        switch (state)
        {
            case "device":
                TelMicLog.Info($"ADB: urządzenie {serial} autoryzowane — ustawiam reverse tcp:{Protocol.ControlPort}.");
                _ = ReverseAsync(serial);
                break;
            case "unauthorized":
                TelMicLog.Warn($"ADB: urządzenie {serial} czeka na autoryzację na telefonie (zaznacz „Zawsze zezwalaj”).");
                Notice?.Invoke("Telefon czeka na zgodę debugowania USB — odblokuj telefon i zaznacz „Zawsze zezwalaj na ten komputer”.");
                break;
            case "offline":
                TelMicLog.Warn($"ADB: urządzenie {serial} jest offline (odłącz i podłącz kabel ponownie).");
                Notice?.Invoke("Telefon USB jest w stanie „offline”. Odłącz i podłącz kabel jeszcze raz.");
                break;
        }
    }

    /// <summary>Ustawia przekierowanie portu sterowania. Audio przez kabel leci tym samym połączeniem TCP (CONFIG transport=tcp).</summary>
    public async Task ReverseAsync(string serial)
    {
        var output = await RunAdbAsync($"-s {serial} reverse tcp:{Protocol.ControlPort} tcp:{Protocol.ControlPort}", CancellationToken.None);
        if (output is not null && output.Contains("error", StringComparison.OrdinalIgnoreCase))
            TelMicLog.Warn($"ADB reverse dla {serial}: {output.Trim()}");
        else
            TelMicLog.Info($"ADB reverse tcp:{Protocol.ControlPort} ustawione dla {serial}.");
    }

    private async Task<string?> RunAdbAsync(string arguments, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo(AdbPath!, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return null;
            var outTask = proc.StandardOutput.ReadToEndAsync(ct);
            var errTask = proc.StandardError.ReadToEndAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(10000);
            await proc.WaitForExitAsync(timeout.Token);
            return (await outTask) + (await errTask);
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"ADB ({arguments}): {ex.Message}");
            return null;
        }
    }
}
