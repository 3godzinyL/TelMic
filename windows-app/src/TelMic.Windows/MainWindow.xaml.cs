using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using TelMic.Windows.Server;
using TelMic.Core;

namespace TelMic.Windows;

/// <summary>Główne okno TelMic (WPF): status, poziom, wzmocnienie, wyciszenie, ustawienia, QR, diagnostyka.</summary>
public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0xB001;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;

    private readonly AppSettings _settings;
    private readonly TelMicServer _server;
    private TrayIcon? _tray;
    private readonly ApkDownloadServer _apkServer = new();
    private HwndSource? _source;
    private bool _closingToTrayPending;
    private float _lastLevel = -1f;
    private bool _syncingUi;

    public MainWindow(AppSettings settings, TelMicServer server)
    {
        _settings = settings;
        InitializeComponent();
        _server = server;

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath))
            {
                using var exeIcon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                using var bmp = exeIcon?.ToBitmap();
                if (bmp is not null)
                    Icon = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                        bmp.GetHbitmap(), IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            }
        }
        catch (Exception) { }
        _tray = new TrayIcon();
        _tray.OpenRequested += () => Dispatcher.Invoke(ShowFromTray);
        _tray.ToggleMuteRequested += () => Dispatcher.Invoke(() => SetMutedUi(!_settings.Muted));
        _tray.ToggleAlwaysRequested += () => Dispatcher.Invoke(() =>
        {
            AlwaysTransmitCheck.IsChecked = !(_settings.AlwaysTransmit);
        });
        _tray.WizardRequested += () => Dispatcher.Invoke(OpenWizard);
        _tray.DiagnosticsRequested += () => Dispatcher.Invoke(ExportDiagnostics);
        _tray.ExitRequested += () => Dispatcher.Invoke(() =>
        {
            _closingToTrayPending = true;
            System.Windows.Application.Current.Shutdown();
        });
        _tray?.Refresh(_settings.Muted, _settings.AlwaysTransmit);

        _server.SessionChanged += snap => Dispatcher.BeginInvoke(() => UpdateSessionUi(snap));
        _server.PairingCodeShown += code => Dispatcher.BeginInvoke(() =>
        {
            PairCodeText.Text = code;
            PairingPanel.Visibility = Visibility.Visible;
            SetStatus("Parowanie…", Colors.Goldenrod, "Porównaj kod z telefonem i kliknij na telefonie „Sparuj”.");
            ShowFromTray();
        });
        _server.PairingCompleted += () => Dispatcher.BeginInvoke(() =>
        {
            PairingPanel.Visibility = Visibility.Collapsed;
            ShowNotice("Sparowano! Od teraz telefon łączy się automatycznie.");
        });
        _server.Notice += msg => Dispatcher.BeginInvoke(() => ShowNotice(msg));
        _server.Engine.LevelChanged += level => Dispatcher.BeginInvoke(() =>
        {
            if (Math.Abs(level - _lastLevel) < 0.005f) return;
            _lastLevel = level;
            var pct = Math.Clamp(level * 100, 0, 100);
            LevelBar.Value = pct;
            LevelText.Text = $"{pct:0}%";
            LevelBar.Foreground = new SolidColorBrush(_settings.Muted ? Colors.Gray : Colors.LimeGreen);
        });
        _server.Engine.DeviceProblem += msg => Dispatcher.BeginInvoke(() => ShowNotice(msg));

        GainSlider.ValueChanged += (_, _) =>
        {
            if (_syncingUi) return;
            _settings.Gain = GainSlider.Value / 100.0;
            _settings.Save();
            _server.SetGain(_settings.Gain);
            GainText.Text = $"{GainSlider.Value:0}%";
        };

        _syncingUi = true;
        AlwaysTransmitCheck.IsChecked = _settings.AlwaysTransmit;
        TrayCheck.IsChecked = _settings.MinimizeToTray;
        AutostartCheck.IsChecked = StartupManager.IsEnabled();
        GainSlider.Value = Math.Clamp(_settings.Gain * 100, 50, 200);
        GainText.Text = $"{GainSlider.Value:0}%";
        BitrateCombo.SelectedIndex = _settings.Bitrate >= 64000 ? 1 : 0;
        _syncingUi = false;

        UpdateMuteButton();
        RefreshQrAndIps();
        RefreshRecentPhones();
        _ = RefreshToolchainAsync();

        var statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        statsTimer.Tick += (_, _) =>
        {
            if (_server.CurrentSession is not null)
            {
                LatencyText.Text = $"{_server.Engine.EstimatedLatencyMs} ms";
                StatsText.Text = $"Pakietów audio: {_server.Engine.PacketsReceived} • ramki PLC: {_server.Engine.PlcFrames} • odzyskane z FEC: {_server.Engine.FecRecovered} • cisza DTX: {_server.Engine.DtxFrames}";
            }
            else
            {
                StatsText.Text = "";
            }
        };
        statsTimer.Start();

        SourceInitialized += (_, _) =>
        {
            var helper = new WindowInteropHelper(this);
            _source = HwndSource.FromHwnd(helper.Handle);
            _source?.AddHook(WndProc);
            // Globalny skrót wyciszenia: Ctrl+Alt+M
            RegisterHotKey(helper.Handle, HotkeyId, ModControl | ModAlt, (int)'M');
        };
        Closed += (_, _) =>
        {
            if (_source is not null)
            {
                UnregisterHotKey(_source.Handle, HotkeyId);
                _source.RemoveHook(WndProc);
            }
        };
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, int vk);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            SetMutedUi(!_settings.Muted);
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ShowNotice(string message)
    {
        // ADB i inne wątki tła zgłaszają tu komunikaty — WPF wolno dotykać tylko z wątku UI.
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowNotice(message));
            return;
        }
        NoticeText.Text = message;
        TelMicLog.Info(message);
    }

    public void OpenWizard()
    {
        var wizard = new WizardWindow(_server.Fingerprint, App.Adb.AdbPath);
        wizard.Owner = this;
        wizard.ShowDialog();
        RefreshQrAndIps();
    }

    private void SetStatus(string text, System.Windows.Media.Color lamp, string? phone = null)
    {
        StatusText.Text = text;
        Lamp.Fill = new SolidColorBrush(lamp);
        if (phone is not null) PhoneText.Text = phone;
    }

    private void UpdateSessionUi(PhoneSessionSnapshot? snap)
    {
        try { RefreshRecentPhones(); }
        catch (Exception ex) { TelMicLog.Warn($"Lista ostatnich telefonów: {ex.Message}"); }
        if (snap is null)
        {
            PairingPanel.Visibility = Visibility.Collapsed;
            SetStatus("Niepołączony", Colors.Gray, "Czekam na telefon…");
            TransportText.Text = "—";
            LatencyText.Text = "—";
            BatteryText.Text = "—";
            DisconnectButton.IsEnabled = false;
            return;
        }
        DisconnectButton.IsEnabled = true;
        TransportText.Text = snap.IsLoopback ? "Kabel USB" : "Wi-Fi";
        BatteryText.Text = snap.BatteryPercent >= 0 ? $"{snap.BatteryPercent}%" : "—";
        if (!snap.Authenticated)
        {
            SetStatus("Parowanie…", Colors.Goldenrod, $"Telefon „{snap.PhoneName}” ({snap.RemoteAddress})");
        }
        else if (snap.TransmitRequested)
        {
            SetStatus(_settings.Muted ? "Wyciszony — mikrofon gotowy" : "Nadaję — mów do telefonu",
                _settings.Muted ? Colors.Red : Colors.LimeGreen,
                $"Telefon „{snap.PhoneName}” połączony ({snap.RemoteAddress})");
        }
        else
        {
            SetStatus("Połączony (czuwanie)", Colors.DodgerBlue,
                $"Telefon „{snap.PhoneName}” połączony ({snap.RemoteAddress}). Nadawanie ruszy, gdy program użyje mikrofonu.");
        }
        if (snap.Authenticated) PairingPanel.Visibility = Visibility.Collapsed;
    }

    private void UpdateMuteButton()
    {
        MuteButton.Content = _settings.Muted ? "Odcisz (Ctrl+Alt+M)" : "Wycisz (Ctrl+Alt+M)";
        try { MuteButton.Style = (Style)FindResource(_settings.Muted ? "DangerButton" : "PrimaryButton"); } catch (Exception) { }
        _tray?.Refresh(_settings.Muted, _settings.AlwaysTransmit);
    }

    private void SetMutedUi(bool muted)
    {
        _settings.Muted = muted;
        _settings.Save();
        _server.SetMuted(muted);
        UpdateMuteButton();
        TelMicLog.Info(muted ? "Wyciszenie włączone." : "Wyciszenie wyłączone.");
        UpdateSessionUi(_server.CurrentSession);
    }

    private void RefreshQrAndIps()
    {
        try
        {
            QrImage.Source = QrImageMaker.CreateBitmapSource(_server.QrPayload());
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Kod QR niedostępny: {ex.Message}");
        }
        var ips = DiagTools.GetLocalIpv4();
        IpText.Text = ips.Count > 0 ? string.Join("\n", ips.Select(ip => ip.ToString())) : "— (brak adresu IPv4)";
    }

    /// <summary>Lista ostatnich telefonów: nazwa, adres, czas. Klik kopiuję adres IP do schowka.</summary>
    private void RefreshRecentPhones()
    {
        RecentList.Children.Clear();
        var list = _settings.RecentPhones;
        if (list is null)
        {
            RecentEmptyText.Visibility = Visibility.Visible;
            return;
        }
        RecentEmptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var r in list)
        {
            var nameBlock = new TextBlock { Text = r.Name, FontSize = 15, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White };
            var addrBlock = new TextBlock
            {
                Text = $"{r.Address} • {(r.Transport == "usb" ? "Kabel USB" : "Wi-Fi")} • kliknij, aby skopiować adres",
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9F, 0xB3, 0xC8)),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                Margin = new Thickness(0, 2, 0, 0),
            };
            var left = new StackPanel();
            left.Children.Add(nameBlock);
            left.Children.Add(addrBlock);
            var timeBlock = new TextBlock
            {
                Text = FormatRecentTime(r.LastSeen),
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2D, 0xD4, 0xBF)),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(timeBlock, Dock.Right);
            var dock = new DockPanel();
            dock.Children.Add(timeBlock);
            dock.Children.Add(left);
            var card = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x0B, 0x15, 0x26)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x2F, 0x4A)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 8),
                Child = dock,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            card.MouseLeftButtonDown += (_, _) =>
            {
                try
                {
                    System.Windows.Clipboard.SetText(r.Address);
                    ShowNotice($"Skopiowano adres telefonu {r.Address} — wklej go w aplikacji telefonu (Ustawienia → adres ręczny).");
                }
                catch (Exception ex)
                {
                    ShowNotice($"Nie udało się skopiować adresu: {ex.Message}");
                }
            };
            RecentList.Children.Add(card);
        }
    }

    private static string FormatRecentTime(DateTime last)
    {
        var diff = DateTime.Now - last;
        if (diff.TotalSeconds < 60) return "przed chwilą";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes} min temu";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours} godz. temu";
        if (diff.TotalDays < 7) return $"{(int)diff.TotalDays} dni temu";
        return last.ToString("dd.MM.yyyy HH:mm");
    }

    private void ClearRecent_Click(object sender, RoutedEventArgs e)
    {
        _settings.ClearRecentPhones();
        RefreshRecentPhones();
        ShowNotice("Wyczyszczono listę ostatnich telefonów.");
    }

    /// <summary>Aktualizuje status Javy/SDK w panelu APK (wywoływane też po pobraniu narzędzi).</summary>
    private void RefreshToolchainUi(ToolchainStatus st)
    {
        var green = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x81, 0xC7, 0x84));
        var orange = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
        if (st.JavaOk)
        {
            JavaStatusText.Foreground = green;
            JavaStatusText.Text = $"Java {st.JavaMajor}: wykryto ({st.JavaHome})";
        }
        else
        {
            JavaStatusText.Foreground = orange;
            JavaStatusText.Text = st.JavaMajor > 0
                ? $"Java: znaleziona wersja {st.JavaMajor} — potrzebna 21 (pobierz poniżej)"
                : "Java 21: BRAK — kliknij „Pobierz brakujące narzędzia”";
        }
        if (st.SdkOk)
        {
            SdkStatusText.Foreground = green;
            SdkStatusText.Text = $"Android SDK: kompletne ({st.SdkRoot})";
        }
        else
        {
            SdkStatusText.Foreground = orange;
            var miss = st.MissingSdkParts.Count > 0 ? string.Join(", ", st.MissingSdkParts) : "niekompletne";
            SdkStatusText.Text = $"Android SDK: brakuje ({miss}) — kliknij „Pobierz brakujące narzędzia”";
        }
    }

    private async Task RefreshToolchainAsync()
    {
        try
        {
            var st = await Task.Run(() => ApkBuilder.DetectToolchain());
            Dispatcher.BeginInvoke(() => RefreshToolchainUi(st));
        }
        catch (Exception ex)
        {
            TelMicLog.Warn($"Wykrywanie narzędzi: {ex.Message}");
        }
    }

    /// <summary>Pobiera brakującą Javę 21/Android SDK (jeśli trzeba) i odświeża statusy w UI.</summary>
    private async Task<ToolchainStatus> EnsureToolchainWithUiAsync()
    {
        var progress = new Progress<string>(line =>
        {
            if (!string.IsNullOrWhiteSpace(line))
                BuildApkStatus.Text = line.Length > 220 ? line[..220] + "…" : line;
        });
        BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9F, 0xB3, 0xC8));
        BuildApkStatus.Text = "Sprawdzam narzędzia (Java 21, Android SDK)…";
        BuildApkProgress.Visibility = Visibility.Visible;
        try
        {
            var st = await Task.Run(() => ApkBuilder.EnsureToolchainAsync(progress, CancellationToken.None));
            RefreshToolchainUi(st);
            return st;
        }
        finally
        {
            BuildApkProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void EnsureTools_Click(object sender, RoutedEventArgs e)
    {
        EnsureToolsButton.IsEnabled = false;
        BuildApkButton.IsEnabled = false;
        try
        {
            var st = await EnsureToolchainWithUiAsync();
            if (st.AllOk)
            {
                BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x81, 0xC7, 0x84));
                BuildApkStatus.Text = "Narzędzia kompletne: Java 21 i Android SDK są gotowe. Możesz zbudować APK.";
            }
            else
            {
                BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
                BuildApkStatus.Text = "Narzędzia nadal niekompletne — zobacz statusy powyżej i spróbuj ponownie (potrzebny internet).";
            }
        }
        catch (Exception ex)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie udało się pobrać narzędzi: " + ex.Message;
            TelMicLog.Warn($"Pobieranie narzędzi: {ex}");
        }
        finally
        {
            EnsureToolsButton.IsEnabled = true;
            BuildApkButton.IsEnabled = true;
        }
    }

    /// <summary>Kompiluje APK z projektu i pokazuje kod QR do pobrania na telefon (LAN).</summary>
    private async void BuildApkButton_Click(object sender, RoutedEventArgs e)
    {
        var root = ApkBuilder.FindProjectRoot();
        if (root is null)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie znaleziono folderu projektu (android-app/gradlew.bat). Uruchom TelMic z rozpakowanej paczki projektu " +
                "(folder release/TelMic-Windows jest częścią projektu) albo wgraj gotowy TelMic.apk z głównego folderu projektu — bez budowania.";
            ShowNotice("Nie znaleziono projektu do zbudowania APK.");
            return;
        }

        EnsureToolsButton.IsEnabled = false;
        try
        {
            var tst = await EnsureToolchainWithUiAsync();
            if (!tst.AllOk)
                throw new InvalidOperationException("Po pobieraniu narzędzia nadal są niekompletne (Java/SDK). Sprawdź statusy w panelu.");
        }
        catch (Exception ex)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie udało się przygotować narzędzi: " + ex.Message;
            TelMicLog.Warn($"Przygotowanie narzędzi przed budowaniem APK: {ex}");
            EnsureToolsButton.IsEnabled = true;
            return;
        }

        BuildApkButton.IsEnabled = false;
        BuildApkProgress.Visibility = Visibility.Visible;
        BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x9F, 0xB3, 0xC8));
        BuildApkStatus.Text = "Kompiluję APK… pierwsze budowanie pobiera Gradle i zależności — może potrwać kilka minut.";
        var progress = new Progress<string>(line =>
        {
            if (!string.IsNullOrWhiteSpace(line))
                BuildApkStatus.Text = "Budowanie: " + (line.Length > 180 ? line[..180] + "…" : line);
        });
        try
        {
            var apk = await Task.Run(() => ApkBuilder.BuildApkAsync(root, progress, CancellationToken.None));
            ShareApkFile(apk, built: true);
        }
        catch (Exception ex)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie udało się zbudować APK: " + ex.Message;
            TelMicLog.Warn($"Budowanie APK: {ex}");
        }
        finally
        {
            BuildApkButton.IsEnabled = true;
            EnsureToolsButton.IsEnabled = true;
            BuildApkProgress.Visibility = Visibility.Collapsed;
        }
    }

    private void StopApkServer_Click(object sender, RoutedEventArgs e)
    {
        _apkServer.Stop();
        SetApkSharingUi(false);
        BuildApkStatus.Text = "Udostępnianie zatrzymane — kod QR już nie działa.";
    }

    /// <summary>Pokaż kod QR gotowego TelMic.apk (bez kompilacji) albo — gdy go brak — powiedz, gdzie go szukać.</summary>
    private void ShareApkButton_Click(object sender, RoutedEventArgs e)
    {
        var apk = FindExistingApk();
        if (apk is null)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie znaleziono gotowego pliku TelMic.apk (szukam w folderze projektu, obok programu i w %LocalAppData%\\TelMic). " +
                "Kliknij „Zbuduj APK” poniżej — TelMic skompiluje go sam i pokaże kod QR.";
            ShowNotice("Brak gotowego TelMic.apk — użyj przycisku budowania.");
            return;
        }
        try { ShareApkFile(apk, built: false); }
        catch (Exception ex)
        {
            BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xB7, 0x4D));
            BuildApkStatus.Text = "Nie udało się udostępnić APK: " + ex.Message;
            TelMicLog.Warn($"Udostępnianie gotowego APK: {ex}");
        }
    }

    /// <summary>Uruchamia serwer pobierania APK i pokazuje kod QR (wspólne dla „gotowe” i „świeżo zbudowane”).</summary>
    private void ShareApkFile(string apk, bool built)
    {
        var ips = DiagTools.GetLocalIpv4();
        if (ips.Count == 0)
            throw new InvalidOperationException("Brak adresu IPv4 tego komputera w sieci lokalnej — podłącz Wi-Fi albo kabel Ethernet.");
        _apkServer.Start(apk);
        var url = _apkServer.UrlFor(ips[0]);
        try { ApkQrImage.Source = QrImageMaker.CreateBitmapSource(url); }
        catch (Exception ex) { TelMicLog.Warn($"Kod QR APK niedostępny: {ex.Message}"); }
        ApkUrlText.Text = url;
        SetApkSharingUi(true);
        BuildApkStatus.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x81, 0xC7, 0x84));
        BuildApkStatus.Text = (built
            ? "APK zbudowany i udostępniony. Zeskanuj kod APARATEM telefonu, aby pobrać aplikację."
            : "Udostępniam gotowy TelMic.apk. Zeskanuj kod APARATEM telefonu, aby pobrać aplikację.")
            + " Jeśli pobieranie nie ruszy, pozwól TelMic w zaporze Windows na ruch prywatny (port 52343) i sprawdź, czy telefon jest w tej samej sieci Wi-Fi.";
        ShowNotice("Kod QR do pobrania APK jest w panelu „Aplikacja na telefon”.");
    }

    private void SetApkSharingUi(bool sharing)
    {
        ApkQrPanel.Visibility = sharing ? Visibility.Visible : Visibility.Collapsed;
        StopApkServerButton.Visibility = sharing ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(EnsureToolsButton, sharing ? 1 : 2);
    }

    /// <summary>Szuka gotowego TelMic.apk: folder projektu, w górę od exe, folder danych aplikacji.</summary>
    private static string? FindExistingApk()
    {
        var candidates = new List<string>();
        void Add(string? p) { if (!string.IsNullOrWhiteSpace(p) && !candidates.Contains(p)) candidates.Add(p); }
        var root = ApkBuilder.FindProjectRoot();
        if (root is not null) Add(Path.Combine(root, "TelMic.apk"));
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
            Add(Path.Combine(dir.FullName, "TelMic.apk"));
        Add(Path.Combine(Directory.GetCurrentDirectory(), "TelMic.apk"));
        Add(Path.Combine(AppPaths.DataDir, "TelMic.apk"));
        foreach (var c in candidates)
        {
            try { if (File.Exists(c) && new FileInfo(c).Length > 1_000_000) return c; }
            catch (Exception) { }
        }
        return null;
    }

    private void MuteButton_Click(object sender, RoutedEventArgs e) => SetMutedUi(!_settings.Muted);

    private void DisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        _server.DisconnectPhone();
        ShowNotice("Odłączono telefon.");
    }

    private void AlwaysTransmit_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || AlwaysTransmitCheck.IsChecked is null) return;
        _settings.AlwaysTransmit = AlwaysTransmitCheck.IsChecked.Value;
        _settings.Save();
        _server.RefreshTransmitLogic();
        UpdateMuteButton();
    }

    private void Autostart_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || AutostartCheck.IsChecked is null) return;
        _settings.StartWithWindows = AutostartCheck.IsChecked.Value;
        try
        {
            StartupManager.Set(_settings.StartWithWindows);
            _settings.Save();
        }
        catch (Exception ex)
        {
            ShowNotice($"Nie udało się zmienić autostartu: {ex.Message}");
        }
    }

    private void Tray_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingUi || TrayCheck.IsChecked is null) return;
        _settings.MinimizeToTray = TrayCheck.IsChecked.Value;
        _settings.Save();
    }

    private void BitrateCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi) return;
        if (BitrateCombo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag?.ToString(), out var bitrate))
        {
            _server.SetBitrate(bitrate);
            ShowNotice(bitrate >= 64000
                ? "Jakość wyższa (64 kb/s) — przy słabym Wi-Fi może przerywać."
                : "Jakość standardowa (32 kb/s).");
        }
    }

    private void WizardButton_Click(object sender, RoutedEventArgs e) => OpenWizard();

    private void ExportDiagnostics()
    {
        try
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var path = DiagTools.ExportDiagnostics(folder, _server.Fingerprint, DiagTools.FindAdb(_settings.AdbPath));
            ShowNotice($"Zapisano diagnostykę: {path}");
            _tray?.ShowBalloon("TelMic", "Pakiet diagnostyczny zapisany w folderze Dokumenty (TelMic-diagnostyka.zip).");
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(this, $"Nie udało się zapisać diagnostyki:\n{ex.Message}", "TelMic", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void DiagButton_Click(object sender, RoutedEventArgs e) => ExportDiagnostics();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        // Przy awarii w konstruktorze (np. XAML) _tray może jeszcze nie istnieć — nie blokuj zamykania.
        if (_tray is null) return;
        if (_closingToTrayPending) return;
        if (_settings.MinimizeToTray && IsVisible)
        {
            // Zamknięcie okna tylko chowa aplikację do zasobnika (serwer działa dalej).
            e.Cancel = true;
            Hide();
            _tray?.ShowBalloon("TelMic", "TelMic działa dalej w zasobniku. Kliknij ikonę, aby wrócić.");
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _apkServer.Dispose();
        _tray?.Dispose();
        base.OnClosed(e);
    }
}
