using System.IO;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows;
using TelMic.Windows.Audio;
using TelMic.Windows.Server;

namespace TelMic.Windows;

/// <summary>
/// TelMic — telefon jako mikrofon komputera. Jedna instancja; startuje serwer,
/// ADB, monitor sesji mikrofonu i obsługę sieci/zasilania. Bez kont, chmury i telemetrii.
/// </summary>
public partial class App : System.Windows.Application
{
    private Mutex? _mutex;
    private AdbService? _adb;
    private CaptureSessionMonitor? _captureMonitor;
    private TelMicServer? _server;
    private AudioEngine? _engine;

    public static AppSettings Settings { get; private set; } = new();
    public static TelMicServer Server => ((App)Current)._server!;
    public static AdbService Adb => ((App)Current)._adb!;
    public static MainWindow MainUi => (MainWindow)Current.MainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        InstallCrashHandlers();
        try
        {
            OnStartupInternal(e);
        }
        catch (Exception ex)
        {
            ReportCrash("start aplikacji", ex);
            Shutdown(1);
        }
    }

    private void OnStartupInternal(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Jedna instancja: drugie uruchomienie tylko pokazuje główne okno pierwszego procesu.
        var createdNew = true;
        _mutex = new Mutex(true, @"Local\TelMic.SingleInstance", out createdNew);
        if (!createdNew)
        {
            try { using var ev = EventWaitHandle.OpenExisting(@"Local\TelMic.ShowWindow"); ev.Set(); } catch { }
            System.Windows.MessageBox.Show("TelMic już działa (sprawdź zasobnik systemowy przy zegarze).",
                "TelMic — mikrofon z telefonu", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TelMic.ShowWindow");
        _ = Task.Run(() =>
        {
            while (showEvent.WaitOne())
            {
                try
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (MainWindow is MainWindow mw) mw.ShowFromTray();
                    });
                }
                catch (Exception) { /* dispatcher zamykany przy wyjściu — nie wywracamy procesu */ }
            }
        });

        DirectorySetup();
        Settings = AppSettings.Load();
        TelMicLog.Info($"TelMic startuje (wersja {typeof(App).Assembly.GetName().Version}).");

        var vault = new DpapiVault();
        var cert = CertificateGen.LoadOrCreate(vault);

        _engine = new AudioEngine
        {
            Gain = (float)Settings.Gain,
            Muted = Settings.Muted,
        };
        _server = new TelMicServer(Settings, vault, cert, _engine);

        var window = new MainWindow(Settings, _server);
        MainWindow = window;
        window.Show();

        _server.Start();

        _adb = new AdbService(DiagTools.FindAdb(Settings.AdbPath));
        _adb.Notice += msg => { TelMicLog.Warn(msg); window.ShowNotice(msg); /* ShowNotice sam pilnuje wątku UI */ };
        _adb.Start();

        _captureMonitor = new CaptureSessionMonitor();
        _captureMonitor.MicInUseChanged += inUse => _server.SetMicInUse(inUse);
        _server.SetMicInUse(_captureMonitor.PollOnce());
        _captureMonitor.Start();

        // Odświeżanie urządzenia audio (zniknięcie/podmiana CABLE) co 3 s.
        var deviceTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        deviceTimer.Tick += (_, _) => _engine.RefreshDevice();
        deviceTimer.Start();

        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            TelMicLog.Info("Wykryto zmianę sieci — ogłaszam mDNS od nowa.");
            _server.ReannounceMdns();
        };

        Microsoft.Win32.SystemEvents.PowerModeChanged += (_, args) =>
        {
            if (args.Mode == Microsoft.Win32.PowerModes.Resume)
            {
                TelMicLog.Info("Komputer wybudzony — odnawiam mDNS i reverse ADB.");
                _server.ReannounceMdns();
                _ = _adb.RefreshAllAsync();
                _engine.RefreshDevice();
            }
        };

        if (!Settings.FirstRunDone)
        {
            window.OpenWizard();
            Settings.FirstRunDone = true;
            Settings.Save();
        }
    }

    // ---------- Dziennik awarii: „nie włącza się” ma pokazać przyczynę ----------

    private void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            WriteCrashLog("UnhandledException", args.ExceptionObject as Exception);
        };
        DispatcherUnhandledException += (_, args) =>
        {
            // Logujemy i PRZEŻYWAMY błąd wątku UI (np. chwilowa awaria urządzenia audio
            // w timerze) zamiast zamykać całą aplikację przy pierwszym wyjątku.
            WriteCrashLog("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };
    }

    private void ReportCrash(string where, Exception ex)
    {
        var log = WriteCrashLog(where, ex);
        try
        {
            System.Windows.MessageBox.Show(
                $"TelMic nie uruchomił się.\n\n{ex.Message}\n\nSzczegóły zapisano w:\n{log}",
                "TelMic — błąd uruchamiania", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception) { }
    }

    private static string WriteCrashLog(string where, Exception? ex)
    {
        var path = Path.Combine(AppPaths.DataDir, "crash.log");
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllText(path,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}:{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception) { }
        try { TelMicLog.Warn($"AWARIA ({where}): {ex?.Message}"); } catch (Exception) { }
        return path;
    }

    private static void DirectorySetup()
    {
        try { System.IO.Directory.CreateDirectory(AppPaths.DataDir); } catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _captureMonitor?.Dispose();
            _adb?.Dispose();
            _server?.Dispose();
            _engine?.Dispose();
            Settings.Save();
        }
        catch { }
        TelMicLog.Info("TelMic zakończony.");
        base.OnExit(e);
    }
}
