using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using NAudio.CoreAudioApi;

namespace TelMic.Windows;

/// <summary>Narzędzia diagnostyczne dla kreatora i eksportu logów (wszystkie komunikaty po polsku).</summary>
public static class DiagTools
{
    public const string FirewallRuleTcp = "TelMic — mikrofon sterowanie (TCP)";
    public const string FirewallRuleUdp = "TelMic — mikrofon dźwięk (UDP)";

    public static List<IPAddress> GetLocalIpv4()
    {
        var result = new List<IPAddress>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        result.Add(addr.Address);
                }
            }
        }
        catch { }
        var preferred = result
            .OrderBy(a => IsPrivate(a) ? 0 : 1)
            .ThenBy(a => a.ToString())
            .ToList();
        return preferred;
    }

    public static bool IsPrivate(IPAddress ip)
    {
        if (ip.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    /// <summary>Czy wykryto urządzenie odtwarzania „CABLE Input” (sterownik VB-CABLE).</summary>
    public static bool CableInputPresent(out string detail)
    {
        detail = "";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                if (dev.FriendlyName.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                {
                    detail = dev.FriendlyName;
                    return true;
                }
            }
        }
        catch (Exception ex) { detail = ex.Message; }
        return false;
    }

    /// <summary>Czy wykryto urządzenie nagrywania „CABLE Output”.</summary>
    public static bool CableOutputPresent(out string detail)
    {
        detail = "";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                if (dev.FriendlyName.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase))
                {
                    detail = dev.FriendlyName;
                    return true;
                }
            }
        }
        catch (Exception ex) { detail = ex.Message; }
        return false;
    }

    public static List<string> ListAudioDevices()
    {
        var lines = new List<string>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                lines.Add($"Odtwarzanie: {dev.FriendlyName}");
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                lines.Add($"Nagrywanie: {dev.FriendlyName}");
        }
        catch (Exception ex) { lines.Add($"Błąd listy urządzeń: {ex.Message}"); }
        return lines;
    }

    public static string? FindAdb(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        if (File.Exists(AppPaths.AdbExe)) return AppPaths.AdbExe;
        // PATH (Windows przeszukuje PATH przy starcie procesu o tej nazwie)
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir.Trim(), "adb.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>Sprawdza regułę zapory po nazwie (netsh). Zwraca true, gdy reguła istnieje.</summary>
    public static bool FirewallRuleExists(string ruleName)
    {
        var output = RunProcess("netsh", $"advfirewall firewall show rule name=\"{ruleName}\"", timeoutMs: 8000);
        return output is not null && output.Contains("Enabled:", StringComparison.OrdinalIgnoreCase)
            || output is not null && output.Contains("Zasada", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Dodaje reguły zapory dla sieci prywatnych (wymaga potwierdzenia UAC — wołane z kreatora).</summary>
    public static bool AddFirewallRulesViaUac()
    {
        try
        {
            var args = $"advfirewall firewall add rule name=\"{FirewallRuleTcp}\" dir=in action=allow protocol=TCP localport={TelMic.Core.Protocol.ControlPort} profile=private enable=yes";
            var psi = new ProcessStartInfo("netsh", args) { UseShellExecute = true, Verb = "runas" };
            using var p = Process.Start(psi);
            p?.WaitForExit(120_000);
            var args2 = $"advfirewall firewall add rule name=\"{FirewallRuleUdp}\" dir=in action=allow protocol=UDP localport={TelMic.Core.Protocol.AudioPort} profile=private enable=yes";
            var psi2 = new ProcessStartInfo("netsh", args2) { UseShellExecute = true, Verb = "runas" };
            using var p2 = Process.Start(psi2);
            p2?.WaitForExit(120_000);
            return FirewallRuleExists(FirewallRuleTcp);
        }
        catch
        {
            return false; // użytkownik odmówił UAC albo brak uprawnień
        }
    }

    /// <summary>Profil sieci wg PowerShell (Private/Public/DomainAuthenticated) — null, gdy nie udało się odczytać.</summary>
    public static string? GetNetworkProfile()
    {
        var output = RunProcess("powershell.exe",
            "-NoProfile -Command \"(Get-NetConnectionProfile | Select-Object -First 1).NetworkCategory\"",
            timeoutMs: 15000);
        var t = output?.Trim().Split('\n').Select(s => s.Trim()).FirstOrDefault(s => s.Length > 0);
        return string.IsNullOrWhiteSpace(t) ? null : t;
    }

    /// <summary>Zgoda Windows na mikrofon dla aplikacji klasycznych (rejestr CapabilityAccessManager).</summary>
    public static bool? DesktopMicAllowed()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone");
            var v = key?.GetValue("Value") as string;
            if (v is null) return null;
            return v.Contains("Allow", StringComparison.OrdinalIgnoreCase);
        }
        catch { return null; }
    }

    public static string? RunProcess(string file, string arguments, int timeoutMs = 10000)
    {
        try
        {
            var psi = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return null;
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            return sb.ToString();
        }
        catch { return null; }
    }

    /// <summary>Eksportuje pakiet diagnostyczny (ZIP z raportem tekstowym i dziennikiem) w wybranym folderze.</summary>
    public static string ExportDiagnostics(string folder, string fingerprint, string? adbPath)
    {
        Directory.CreateDirectory(folder);
        var sb = new StringBuilder();
        sb.AppendLine("TelMic — pakiet diagnostyczny");
        sb.AppendLine($"Data: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Wersja aplikacji: {typeof(DiagTools).Assembly.GetName().Version}");
        sb.AppendLine($"System: {Environment.OSVersion} ({Environment.OSVersion.VersionString})");
        sb.AppendLine($".NET: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Nazwa komputera: {Environment.MachineName}");
        sb.AppendLine($"Odcisk certyfikatu TLS: {fingerprint}");
        sb.AppendLine();
        sb.AppendLine("== Urządzenia audio ==");
        foreach (var l in ListAudioDevices()) sb.AppendLine(l);
        sb.AppendLine(CableInputPresent(out var ci) ? $"VB-CABLE (odtwarzanie): {ci}" : "VB-CABLE: NIE WYKRYTO urządzenia CABLE Input");
        sb.AppendLine(CableOutputPresent(out var co) ? $"VB-CABLE (nagrywanie): {co}" : "VB-CABLE: NIE WYKRYTO urządzenia CABLE Output");
        sb.AppendLine();
        sb.AppendLine("== Sieć ==");
        foreach (var ip in GetLocalIpv4()) sb.AppendLine($"Adres IPv4: {ip}");
        sb.AppendLine($"Profil sieci: {GetNetworkProfile() ?? "nie udało się odczytać"}");
        sb.AppendLine($"Reguła zapory TCP: {(FirewallRuleExists(FirewallRuleTcp) ? "jest" : "BRAK")}");
        sb.AppendLine($"Reguła zapory UDP: {(FirewallRuleExists(FirewallRuleUdp) ? "jest" : "BRAK")}");
        sb.AppendLine($"Zgoda na mikrofon (aplikacje klasyczne): {DesktopMicAllowed() switch { true => "dozwolona", false => "ZABLOKOWANA", null => "nieznana" }}");
        sb.AppendLine();
        sb.AppendLine("== ADB ==");
        sb.AppendLine(adbPath is null ? "adb: NIE ZNALEZIONO" : $"adb: {adbPath}");
        if (adbPath is not null)
        {
            sb.AppendLine(RunProcess(adbPath, "version", 8000)?.Trim());
            sb.AppendLine(RunProcess(adbPath, "devices -l", 8000)?.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("== Dziennik TelMic (ogon) ==");
        sb.AppendLine(TelMicLog.ReadTail(40000));

        var zipPath = Path.Combine(folder, "TelMic-diagnostyka.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("diagnostyka.txt");
            using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
            sw.Write(sb.ToString());
            if (File.Exists(AppPaths.LogFile))
                zip.CreateEntryFromFile(AppPaths.LogFile, "telmic.log");
        }
        TelMicLog.Info($"Wyeksportowano diagnostykę: {zipPath}");
        return zipPath;
    }
}
