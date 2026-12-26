using System.IO;
using System.Linq;
using System.Text.Json;

namespace TelMic.Windows;

/// <summary>Ustawienia aplikacji (plik JSON w %LocalAppData%\TelMic\settings.json).</summary>
public sealed class AppSettings
{
    private readonly object _saveGate = new();
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AlwaysTransmit { get; set; }
    public double Gain { get; set; } = 1.0;
    public bool Muted { get; set; }
    public int Bitrate { get; set; } = 32000;
    public string? AdbPath { get; set; }
    public bool FirstRunDone { get; set; }
    /// <summary>Ostatnie telefony (do szybkiego rozpoznania na liście w oknie głównym).</summary>
    public List<RecentPhone> RecentPhones { get; set; } = new();

    /// <summary>Dopisz/odśwież telefon na liście ostatnich (maks. 5) i zapisz ustawienia.</summary>
    public void RecordRecentPhone(string name, string address, string transport)
    {
        try
        {
            RecentPhones ??= new List<RecentPhone>();
            RecentPhones.RemoveAll(r =>
                string.Equals(r.Address, address, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.Transport, transport, StringComparison.OrdinalIgnoreCase));
            RecentPhones.Insert(0, new RecentPhone
            {
                Name = string.IsNullOrWhiteSpace(name) ? "Telefon" : name.Trim(),
                Address = address ?? "",
                Transport = transport ?? "wifi",
                LastSeen = DateTime.Now,
            });
            if (RecentPhones.Count > 5) RecentPhones = RecentPhones.Take(5).ToList();
            Save();
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Nie udało się zapisać ostatniego telefonu: {ex.Message}");
        }
    }

    public void ClearRecentPhones()
    {
        RecentPhones ??= new List<RecentPhone>();
        RecentPhones.Clear();
        Save();
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string FilePath => Path.Combine(AppPaths.DataDir, "settings.json");

    public void Save()
    {
        // Zapisują stąd wątki sieciowe i UI naraz — jeden zapis na raz i bez rzucania:
        // awaria pliku ustawień nie może wywracać aplikacji (np. zatrzymany zapis przy przeciągnięciu suwaka).
        lock (_saveGate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, json);
                File.Move(tmp, FilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                TelMicLog.Warn($"Nie udało się zapisać ustawień: {ex.Message}");
            }
        }
    }

    public static AppSettings Load()
    {
        try
        {
            var path = Path.Combine(AppPaths.DataDir, "settings.json");
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
                if (loaded is not null)
                {
                    loaded.RecentPhones = loaded.RecentPhones?.Where(r => r is not null).ToList() ?? new List<RecentPhone>();
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Nie udało się wczytać ustawień: {ex.Message}");
        }
        return new AppSettings();
    }
}

/// <summary>Wpis na liście ostatnich telefonów w oknie głównym.</summary>
public sealed class RecentPhone
{
    public string Name { get; set; } = "Telefon";
    public string Address { get; set; } = "";
    public string Transport { get; set; } = "wifi"; // wifi | usb
    public DateTime LastSeen { get; set; }
}

public static class AppPaths
{
    public static string DataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelMic");
    public static string LogFile => Path.Combine(DataDir, "telmic.log");
    public static string SecretFile => Path.Combine(DataDir, "secret.dpapi");
    public static string CertFile => Path.Combine(DataDir, "cert.pfx.dpapi");
    public static string PlatformToolsDir => Path.Combine(DataDir, "platform-tools");
    public static string AdbExe => Path.Combine(PlatformToolsDir, "adb.exe");
}
