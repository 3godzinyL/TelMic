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
        var entries = new List<(IPAddress Ip, bool HasGateway, bool Virtual)>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue; // VPN/tunele nie nadają się na adres LAN
                var props = ni.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g =>
                    g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                var name = (ni.Name + " " + ni.Description).ToLowerInvariant();
                var virtualCard = name.Contains("vmware") || name.Contains("virtualbox")
                    || name.Contains("hyper-v") || name.Contains("vethernet") || name.Contains("tap")
                    || name.Contains("wintun") || name.Contains("#");
                foreach (var addr in props.UnicastAddresses)
                {
                    if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                        entries.Add((addr.Address, hasGateway, virtualCard));
                }
            }
        }
        catch { }
        var result = entries.Select(e => e.Ip).ToList();
        // Adresy link-local (169.254.x.x — martwe karty) pokazujemy tylko, gdy nie ma innych.
        var routable = entries.Where(e => !IsLinkLocal(e.Ip)).ToList();
        var src = routable.Count > 0 ? routable : entries;
        // Kolejność: najpierw karty z bramą domyślną (prawdziwy LAN), potem 192.168,
        // 172.16/12, CGNAT, 10.x, na końcu karty wirtualne (VMware/VPN) — one często mylone są z LAN.
        return src.GroupBy(e => e.Ip.ToString())
            .Select(g => g.First())
            .OrderByDescending(e => e.HasGateway)
            .ThenBy(e => AddressPriority(e.Ip))
            .ThenBy(e => e.Virtual)
            .ThenBy(e => e.Ip.ToString())
            .Select(e => e.Ip)
            .ToList();
    }

    private static bool IsLinkLocal(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && b[0] == 169 && b[1] == 254;
    }

    private static int AddressPriority(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return 9;
        if (b[0] == 192 && b[1] == 168) return 0;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return 1;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return 2;
        if (b[0] == 10) return 3;
        return 4;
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

    /// <summary>Nazwy pozostałych reguł zapory (jak w instalatorze).</summary>
    public const string FirewallRuleApk = "TelMic — pobieranie APK (TCP)";
    public const string FirewallRuleMdns = "TelMic — mDNS (UDP)";

    /// <summary>Dodaje WSZYSTKIE reguły zapory (sterowanie, dźwięk, pobieranie APK, mDNS) — JEDNO okno UAC.</summary>
    public static bool AddFirewallRulesViaUac()
    {
        try
        {
            var cmds = string.Join(" & ", new[]
            {
                $"netsh advfirewall firewall add rule name=\"{FirewallRuleTcp}\" dir=in action=allow protocol=TCP localport={TelMic.Core.Protocol.ControlPort} profile=private,domainauthenticated enable=yes",
                $"netsh advfirewall firewall add rule name=\"{FirewallRuleUdp}\" dir=in action=allow protocol=UDP localport={TelMic.Core.Protocol.AudioPort} profile=private,domainauthenticated enable=yes",
                $"netsh advfirewall firewall add rule name=\"{FirewallRuleApk}\" dir=in action=allow protocol=TCP localport=52343 profile=private,domainauthenticated enable=yes",
                $"netsh advfirewall firewall add rule name=\"{FirewallRuleMdns}\" dir=in action=allow protocol=UDP localport=5353 profile=private,domainauthenticated enable=yes",
            });
            var psi = new ProcessStartInfo("cmd.exe", "/c " + cmds) { UseShellExecute = true, Verb = "runas", CreateNoWindow = true };
            using var p = Process.Start(psi);
            p?.WaitForExit(120_000);
            return FirewallRuleExists(FirewallRuleTcp) && FirewallRuleExists(FirewallRuleUdp);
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
