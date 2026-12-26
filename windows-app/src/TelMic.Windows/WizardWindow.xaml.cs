using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace TelMic.Windows;

/// <summary>Kreator pierwszego uruchomienia: sprawdza 5 rzeczy i dla każdej pokazuje naprawę po polsku.</summary>
public partial class WizardWindow : Window
{
    private readonly string _fingerprint;
    private readonly Func<string?> _currentAdbPath;
    private readonly List<Action> _refreshers = new();

    private sealed record RowUi(TextBlock Status, TextBlock Hint);

    public WizardWindow(string fingerprint, string? adbPath)
    {
        InitializeComponent();
        _fingerprint = fingerprint;
        _currentAdbPath = () => DiagTools.FindAdb(App.Settings.AdbPath);
        Build();
    }

    private void Build()
    {
        RowsPanel.Children.Clear();
        _refreshers.Clear();
        AddDriverRow();
        AddFirewallRow();
        AddNetworkProfileRow();
        AddMicPermissionRow();
        AddAdbRow();
        RefreshAll();
    }

    private RowUi AddRow(string title, string description)
    {
        var border = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x10, 0x1A, 0x2C)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x26, 0x36, 0x4F)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16),
            Margin = new Thickness(0, 0, 0, 12),
        };
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 15 });
        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
        var hint = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xBD, 0xBD, 0xBD)), Margin = new Thickness(0, 4, 0, 0) };
        panel.Children.Add(status);
        panel.Children.Add(hint);
        border.Child = panel;
        RowsPanel.Children.Add(border);
        return new RowUi(status, hint);
    }

    private static System.Windows.Controls.Button ActionButton(string text, Action onClick)
    {
        var b = new System.Windows.Controls.Button { Content = text, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(12, 6, 12, 6), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        b.Click += (_, _) => onClick();
        return b;
    }

    private static void SetStatus(RowUi row, bool ok, string okText, string failText)
    {
        row.Status.Text = (ok ? "● " : "○ ") + (ok ? okText : failText);
        row.Status.Foreground = new SolidColorBrush(ok ? System.Windows.Media.Color.FromRgb(0x81, 0xC7, 0x84) : System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
    }

    private void AddDriverRow()
    {
        var row = AddRow("1. Sterownik wirtualnego mikrofonu (VB-CABLE)",
            "TelMic gra dźwięk na urządzenie „CABLE Input”, a programy nagrywają z „CABLE Output”. To produkt firmy VB-Audio (donationware) — jeśli działa Ci dobrze, wesprzyj twórców dobrowolną darowizną na vb-audio.com. Instalator TelMic może uruchomić instalator VB-CABLE za Twoją zgodą; czasem potrzebny jest restart komputera. Domyślne głośniki i mikrofon się nie zmienią.");
        var panel = (StackPanel)((Border)RowsPanel.Children[^1]).Child!;
        panel.Children.Add(ActionButton("Otwórz stronę VB-CABLE (pobierz i zainstaluj)", () =>
        {
            OpenUrl("https://vb-audio.com/Cable/");
        }));
        void Refresh()
        {
            var present = DiagTools.CableInputPresent(out var detail);
            SetStatus(row, present,
                $"Wykryto: {detail}.",
                "Nie wykryto urządzenia „CABLE Input”. Pobierz pakiet VB-CABLE z oficjalnej strony VB-Audio, uruchom instalator (jako administrator), zainstaluj sterownik i — jeśli system poprosi — zrestartuj komputer. Potem kliknij „Sprawdź ponownie”.");
        }
        _refreshers.Add(Refresh);
    }

    private void AddFirewallRow()
    {
        var row = AddRow("2. Zapora Windows",
            "Reguły „TelMic — mikrofon …” muszą przepuszczać połączenia tylko w sieciach prywatnych (porty 52341 TCP i 52342 UDP). Dodanie reguły wymaga potwierdzenia administratora (UAC).");
        var panel = (StackPanel)((Border)RowsPanel.Children[^1]).Child!;
        panel.Children.Add(ActionButton("Dodaj regułę zapory (poprosi o zgodę administratora)", () =>
        {
            var ok = DiagTools.AddFirewallRulesViaUac();
            RefreshAll();
            System.Windows.MessageBox.Show(this,
                ok ? "Reguła zapory dodana dla sieci prywatnych." : "Nie udało się dodać reguły. Możesz zrobić to ręcznie w „Zaporze systemu Windows z zabezpieczeniami zaawansowanymi”: reguła przychodząca dla TelMic.exe, porty TCP 52341 i UDP 52342, profil „Prywatny”.",
                "TelMic", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }));
        void Refresh()
        {
            var tcp = DiagTools.FirewallRuleExists(DiagTools.FirewallRuleTcp);
            var udp = DiagTools.FirewallRuleExists(DiagTools.FirewallRuleUdp);
            SetStatus(row, tcp && udp,
                "Reguły zapory są obecne (TCP i UDP, sieci prywatne).",
                $"Brakuje reguły: TCP {(tcp ? "jest" : "BRAK")}, UDP {(udp ? "jest" : "BRAK")}. Kliknij przycisk poniżej — Windows poprosi o uprawnienia administratora.");
        }
        _refreshers.Add(Refresh);
    }

    private void AddNetworkProfileRow()
    {
        var row = AddRow("3. Profil sieci",
            "Sieć oznaczona jako „Publiczna” jest przez zaporę traktowana ostrzej. Jeśli łączysz się po Wi-Fi z własnego routera, ustaw profil „Prywatny”: Ustawienia → Sieć i internet → Wi-Fi/Ethernet → wybierz sieć → „Typ profilu sieci: Prywatny”.");
        void Refresh()
        {
            var profile = DiagTools.GetNetworkProfile();
            var isPrivate = profile is not null && profile.Contains("Private", StringComparison.OrdinalIgnoreCase);
            SetStatus(row, isPrivate,
                $"Profil sieci: {profile} — dobrze.",
                profile is null
                    ? "Nie udało się odczytać profilu sieci. Jeśli telefon nie łączy się po Wi-Fi, sprawdź, czy sieć nie jest „Publiczna”."
                    : $"Profil sieci: {profile}. Zmień go na „Prywatny” (patrz opis powyżej), inaczej zapora może blokować połączenia.");
            if (profile is null) row.Status.Text += " (nie udało się odczytać)";
        }
        _refreshers.Add(Refresh);
    }

    private void AddMicPermissionRow()
    {
        var row = AddRow("4. Zgoda Windows na mikrofon (aplikacje klasyczne)",
            "Aplikacje biurkowe (jak TelMic) potrzebują osobnej zgody: Ustawienia → Prywatność i zabezpieczenia → Mikrofon → „Zezwól aplikacjom klasycznym na dostęp do mikrofonu”. Bez tego Discord/Teams mogą nie widzieć dźwięku z CABLE Output.");
        var panel = (StackPanel)((Border)RowsPanel.Children[^1]).Child!;
        panel.Children.Add(ActionButton("Otwórz ustawienia mikrofonu", () => OpenUrl("ms-settings:privacy-microphone")));
        void Refresh()
        {
            var allowed = DiagTools.DesktopMicAllowed();
            SetStatus(row, allowed != false,
                allowed == true ? "Aplikacje klasyczne mają dostęp do mikrofonu." : "Nie udało się odczytać ustawienia — sprawdź ręcznie (opis powyżej).",
                "Aplikacje klasyczne NIE mają zgody na mikrofon. Włącz ją w ustawieniach (przycisk poniżej), inaczej programy nie usłyszą CABLE Output.");
        }
        _refreshers.Add(Refresh);
    }

    private void AddAdbRow()
    {
        var row = AddRow("5. ADB (połączenie kablem USB)",
            "Przez kabel telefon łączy się poleceniem `adb reverse`. Narzędzie ADB pobieramy z oficjalnej strony Google dopiero po akceptacji licencji Android SDK (poniżej). Binarek nie dołączamy bez sprawdzenia licencji. Po pobraniu włącz na telefonie debugowanie USB i zaznacz „Zawsze zezwalaj na ten komputer”.");
        var panel = (StackPanel)((Border)RowsPanel.Children[^1]).Child!;

        var license = new System.Windows.Controls.CheckBox
        {
            Content = "Akceptuję licencję Android SDK i pobieram platform-tools z dl.google.com",
            Foreground = System.Windows.Media.Brushes.White,
            Margin = new Thickness(0, 10, 0, 0),
        };
        panel.Children.Add(license);
        var button = ActionButton("Pobierz ADB (platform-tools)", () => _ = DownloadAdbAsync(row));
        button.IsEnabled = false;
        license.Checked += (_, _) => button.IsEnabled = true;
        license.Unchecked += (_, _) => button.IsEnabled = false;
        panel.Children.Add(button);

        void Refresh()
        {
            var adb = _currentAdbPath();
            SetStatus(row, adb is not null,
                $"Znaleziono: {adb}",
                "Nie znaleziono adb.exe. Zaznacz zgodę powyżej i kliknij pobieranie — albo zainstaluj platform-tools ręcznie i umieść adb.exe w PATH.");
        }
        _refreshers.Add(Refresh);
    }

    private async Task DownloadAdbAsync(RowUi row)
    {
        try
        {
            row.Status.Text = "● Pobieram platform-tools z dl.google.com …";
            var url = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
            Directory.CreateDirectory(AppPaths.DataDir);
            var zipPath = Path.Combine(AppPaths.DataDir, "platform-tools-latest-windows.zip");
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            var bytes = await http.GetByteArrayAsync(url);
            await File.WriteAllBytesAsync(zipPath, bytes);
            // Zip z platform-tools zawiera folder „platform-tools” w korzeniu — rozpakowujemy
            // do katalogu danych, żeby adb.exe trafił w AppPaths.AdbExe
            // (%LocalAppData%\TelMic\platform-tools\adb.exe), a nie o poziom za głęboko.
            ZipFile.ExtractToDirectory(zipPath, AppPaths.DataDir, overwriteFiles: true);
            try { File.Delete(zipPath); } catch { }
            App.Settings.AdbPath = AppPaths.AdbExe;
            App.Settings.Save();
            App.Adb.SetPathAndRestart(AppPaths.AdbExe);
            TelMicLog.Info($"ADB pobrane z oficjalnego źródła Google: {AppPaths.AdbExe}");
            RefreshAll();
        }
        catch (Exception ex)
        {
            row.Status.Text = "○ Pobieranie ADB nie powiodło się: " + ex.Message;
            TelMicLog.Warn($"Pobieranie ADB: {ex.Message}");
        }
    }

    private void RefreshAll()
    {
        foreach (var r in _refreshers) r();
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshAll();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Nie udało się otworzyć {url}: {ex.Message}");
        }
    }
}
