using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TelMic.Windows;

/// <summary>Wynik wykrywania narzędzi do zbudowania APK (Java 21 + Android SDK).</summary>
public sealed class ToolchainStatus
{
    public string? JavaHome { get; set; }
    public int JavaMajor { get; set; }
    public string? SdkRoot { get; set; }
    public List<string> MissingSdkParts { get; set; } = new();
    public bool JavaOk => JavaHome is not null;
    public bool SdkOk => SdkRoot is not null && MissingSdkParts.Count == 0;
    public bool AllOk => JavaOk && SdkOk;
}

/// <summary>
/// Buduje APK aplikacji na telefon z tego samego projektu (Gradle wrapper)
/// i udostępnia go w sieci lokalnej do pobrania kodem QR. Całkowicie lokalnie
/// i za darmo: telefon pobiera plik bezpośrednio z tego komputera (LAN),
/// bez chmury i kont. Brakujące narzędzia (Java 21, Android SDK) pobiera sam.
/// </summary>
public static class ApkBuilder
{
    public const int DownloadPort = 52343;
    public const string RequiredNdk = "27.2.12479018";
    public const string RequiredCmake = "3.22.1";

    private static readonly string[] SdkPackages =
    {
        "platforms;android-37.0", "build-tools;37.0.0", "platform-tools",
        $"ndk;{RequiredNdk}", $"cmake;{RequiredCmake}",
    };

    /// <summary>Szuka folderu projektu (z android-app/gradlew.bat) idąc w górę od exe.</summary>
    public static string? FindProjectRoot()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Directory.GetCurrentDirectory() })
        {
            var dir = new DirectoryInfo(start);
            for (var i = 0; i < 10 && dir is not null; i++, dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "android-app", "gradlew.bat")) ||
                    File.Exists(Path.Combine(dir.FullName, "scripts", "build-android.ps1")))
                    return dir.FullName;
            }
        }
        return null;
    }

    // ---------- Wykrywanie narzędzi ----------

    public static ToolchainStatus DetectToolchain()
    {
        var st = new ToolchainStatus { JavaHome = FindJavaHome(out var major) };
        st.JavaMajor = major;
        st.SdkRoot = FindSdkRoot(st.MissingSdkParts);
        return st;
    }

    private static string? FindJavaHome(out int major)
    {
        major = 0;
        var homes = new List<string>();
        void Add(string? h)
        {
            if (!string.IsNullOrWhiteSpace(h) && Directory.Exists(h) && !homes.Contains(h)) homes.Add(h);
        }
        void AddPattern(string pattern)
        {
            try { foreach (var d in Directory.GetDirectories(pattern)) Add(d); } catch (Exception) { }
        }
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Environment.GetEnvironmentVariable("JAVA_HOME"));
        Add(Path.Combine(lad, "TelMic", "jdk-21"));
        AddPattern(Path.Combine(pf, "Microsoft", "jdk-21*"));
        AddPattern(Path.Combine(pf, "Eclipse Adoptium", "jdk-21*"));
        AddPattern(Path.Combine(pf, "Java", "jdk-21*"));
        AddPattern(Path.Combine(pf86, "Java", "jdk-21*"));
        Add(Path.Combine(pf, "Android", "Android Studio", "jbr"));
        AddPattern(Path.Combine(pf, "JetBrains", "*", "jbr"));
        AddPattern(Path.Combine(pf, "Java", "jdk-*"));

        string? fallback = null;
        var fallbackMajor = 0;
        foreach (var home in homes)
        {
            if (!File.Exists(Path.Combine(home, "bin", "javac.exe"))) continue;
            var v = JavaMajorVersion(home);
            if (v >= 21) { major = v; return home; }
            if (v > fallbackMajor) { fallback = home; fallbackMajor = v; }
        }
        major = fallbackMajor;
        return null; // jest Java, ale za stara — traktujemy jak brak wymaganej
    }

    private static int JavaMajorVersion(string javaHome)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(javaHome, "bin", "java.exe"),
                Arguments = "-version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return 0;
            var text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            var m = Regex.Match(text, "version \"(\\d+)");
            return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : 0;
        }
        catch (Exception) { return 0; }
    }

    private static string? FindSdkRoot(List<string> missing)
    {
        var roots = new List<string>();
        void Add(string? r)
        {
            if (!string.IsNullOrWhiteSpace(r) && Directory.Exists(r) && !roots.Contains(r)) roots.Add(r);
        }
        var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"));
        Add(Environment.GetEnvironmentVariable("ANDROID_HOME"));
        Add(Path.Combine(lad, "Android", "Sdk"));
        Add(Path.Combine(lad, "TelMic", "android-sdk"));

        string? best = null;
        var bestScore = -1;
        List<string>? bestMissing = null;
        foreach (var root in roots)
        {
            var miss = MissingSdkParts(root);
            var score = 5 - miss.Count;
            if (score > bestScore) { best = root; bestScore = score; bestMissing = miss; }
        }
        if (bestMissing is not null) missing.AddRange(bestMissing);
        if (best is null)
            missing.AddRange(new[] { "cmdline-tools", "platforma Android 37", "build-tools 37", "NDK 27.2", "CMake 3.22.1" });
        return best;
    }

    private static List<string> MissingSdkParts(string root)
    {
        var miss = new List<string>();
        if (!File.Exists(Path.Combine(root, "cmdline-tools", "latest", "bin", "sdkmanager.bat")))
            miss.Add("cmdline-tools");
        if (!Directory.Exists(Path.Combine(root, "platforms", "android-37.0")) &&
            !Directory.Exists(Path.Combine(root, "platforms", "android-37")))
            miss.Add("platforma Android 37");
        if (!Directory.Exists(Path.Combine(root, "build-tools", "37.0.0")))
            miss.Add("build-tools 37");
        if (!Directory.Exists(Path.Combine(root, "ndk", RequiredNdk)))
            miss.Add("NDK 27.2");
        if (!Directory.Exists(Path.Combine(root, "cmake", RequiredCmake)))
            miss.Add("CMake 3.22.1");
        return miss;
    }

    // ---------- Pobieranie brakujących narzędzi ----------

    /// <summary>Wykrywa Javę 21 i Android SDK; brakujące pobiera i instaluje lokalnie.</summary>
    public static async Task<ToolchainStatus> EnsureToolchainAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var st = DetectToolchain();

        if (!st.JavaOk)
        {
            progress?.Report("Nie wykryto Javy 21 — pobieram Microsoft OpenJDK 21 (ok. 200 MB, tylko raz)…");
            var zip = Path.Combine(Path.GetTempPath(), "telmic-jdk21.zip");
            await DownloadAsync("https://aka.ms/download-jdk/microsoft-jdk-21-windows-x64.zip", zip, progress, "JDK 21", ct);
            var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var extractDir = Path.Combine(lad, "TelMic", "jdk-extract");
            var destHome = Path.Combine(lad, "TelMic", "jdk-21");
            DeleteDir(extractDir);
            ExtractZip(zip, extractDir);
            var found = Directory.GetDirectories(extractDir)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "bin", "javac.exe")));
            if (found is null)
                throw new InvalidOperationException("Pobrany JDK 21 nie zawiera bin\\javac.exe — spróbuj ponownie albo zainstaluj JDK 21 ręcznie.");
            DeleteDir(destHome);
            Directory.CreateDirectory(Path.GetDirectoryName(destHome)!);
            Directory.Move(found, destHome);
            DeleteDir(extractDir);
            try { File.Delete(zip); } catch (Exception) { }
            progress?.Report("Java 21 zainstalowana lokalnie (TelMic\\jdk-21).");
            st = DetectToolchain();
        }

        if (!st.SdkOk)
        {
            var lad = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var sdkRoot = st.SdkRoot ?? Path.Combine(lad, "TelMic", "android-sdk");
            Directory.CreateDirectory(sdkRoot);
            progress?.Report($"Brakuje w Android SDK: {string.Join(", ", st.MissingSdkParts)}. Pobieram narzędzia Google…");

            var sdkmanager = Path.Combine(sdkRoot, "cmdline-tools", "latest", "bin", "sdkmanager.bat");
            if (!File.Exists(sdkmanager))
            {
                var zip = Path.Combine(Path.GetTempPath(), "telmic-cmdtools.zip");
                var urls = new[]
                {
                    "https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip",
                    "https://dl.google.com/android/repository/commandlinetools-win-12266719_latest.zip",
                    "https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip",
                };
                var ok = false;
                foreach (var u in urls)
                {
                    try
                    {
                        progress?.Report("Pobieram Android command-line tools…");
                        await DownloadAsync(u, zip, progress, "cmdline-tools", ct);
                        ok = true; break;
                    }
                    catch (Exception ex)
                    {
                        TelMicLog.Warn($"cmdline-tools z {u}: {ex.Message}");
                    }
                }
                if (!ok)
                    throw new InvalidOperationException("Nie udało się pobrać Android command-line tools z serwerów Google. Sprawdź internet albo zainstaluj Android Studio.");
                var extractDir = Path.Combine(Path.GetTempPath(), "telmic-cmdtools-extract");
                DeleteDir(extractDir);
                ExtractZip(zip, extractDir);
                var src = Directory.Exists(Path.Combine(extractDir, "cmdline-tools"))
                    ? Path.Combine(extractDir, "cmdline-tools")
                    : extractDir;
                var destLatest = Path.Combine(sdkRoot, "cmdline-tools", "latest");
                DeleteDir(destLatest);
                Directory.CreateDirectory(Path.Combine(sdkRoot, "cmdline-tools"));
                Directory.Move(src, destLatest);
                DeleteDir(extractDir);
                try { File.Delete(zip); } catch (Exception) { }
            }

            progress?.Report("Akceptuję licencje Android SDK i instaluję pakiety (platforma 37, NDK, CMake) — to może potrwać kilka minut…");
            var env = new Dictionary<string, string>();
            if (st.JavaHome is not null)
            {
                env["JAVA_HOME"] = st.JavaHome;
                env["PATH"] = Path.Combine(st.JavaHome, "bin") + ";" + Environment.GetEnvironmentVariable("PATH");
            }
            var licExit = await RunProcessAsync(sdkmanager,
                $"--sdk_root=\"{sdkRoot}\" --licenses", sdkRoot, env, acceptYes: true, progress, ct);
            if (licExit != 0)
                TelMicLog.Warn($"sdkmanager --licenses zakończył się kodem {licExit} (kontynuuję instalację pakietów).");
            var args = $"--sdk_root=\"{sdkRoot}\" " + string.Join(" ", SdkPackages.Select(p => $"\"{p}\""));
            var exit = await RunProcessAsync(sdkmanager, args, sdkRoot, env, acceptYes: false, progress, ct);
            if (exit != 0)
                throw new InvalidOperationException($"Instalacja pakietów Android SDK nie powiodła się (kod {exit}). Szczegóły w dzienniku TelMic.");
            progress?.Report("Android SDK gotowe lokalnie.");
            st = DetectToolchain();
        }
        return st;
    }

    private static async Task DownloadAsync(string url, string dest, IProgress<string>? progress, string label, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1;
        await using var file = File.Create(dest);
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[81920];
        long done = 0;
        var lastReport = DateTime.UtcNow;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
            done += read;
            if (DateTime.UtcNow - lastReport > TimeSpan.FromSeconds(2))
            {
                lastReport = DateTime.UtcNow;
                progress?.Report(total > 0
                    ? $"{label}: pobieranie… {(int)(done * 100 / total)}%"
                    : $"{label}: pobieranie… {done / 1024 / 1024} MB");
            }
        }
        await file.FlushAsync(ct);
    }

    private static void ExtractZip(string zipPath, string destDir)
    {
        Directory.CreateDirectory(destDir);
        using var arch = ZipFile.OpenRead(zipPath);
        foreach (var entry in arch.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(destDir, entry.FullName));
            if (!target.StartsWith(Path.GetFullPath(destDir), StringComparison.OrdinalIgnoreCase))
                continue; // ochrona przed zip-slip
            if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static void DeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (Exception) { }
    }

    private static async Task<int> RunProcessAsync(string fileName, string arguments, string workingDir,
        Dictionary<string, string> env, bool acceptYes, IProgress<string>? progress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = acceptYes,
            CreateNoWindow = true,
        };
        foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
        using var process = new Process { StartInfo = psi };
        process.Start();
        if (acceptYes)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    while (!process.HasExited)
                    {
                        await process.StandardInput.WriteLineAsync("y");
                        await process.StandardInput.FlushAsync();
                        await Task.Delay(200);
                    }
                }
                catch (Exception) { }
            }, ct);
        }
        var t1 = PumpAsync(process.StandardOutput, null, progress, ct);
        var t2 = PumpAsync(process.StandardError, null, progress, ct);
        while (!process.HasExited)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(250, ct);
        }
        await Task.WhenAll(t1, t2);
        return process.ExitCode;
    }

    // ---------- Budowanie APK ----------

    /// <summary>Kompiluje assembleDebug i kopiuje świeży APK do folderu danych aplikacji.</summary>
    public static async Task<string> BuildApkAsync(string projectRoot, IProgress<string>? progress, CancellationToken ct)
    {
        var appDir = Path.Combine(projectRoot, "android-app");
        var gradlew = Path.Combine(appDir, "gradlew.bat");
        if (!File.Exists(gradlew))
            throw new InvalidOperationException(
                "Brak android-app\\gradlew.bat. Uruchom najpierw ZBUDUJ-TELEFON-APK.bat " +
                "(wygeneruje wrapper Gradle), albo używaj gotowego TelMic.apk z folderu głównego projektu.");

        var st = DetectToolchain();
        EnsureLocalProperties(appDir, st.SdkRoot);

        var psi = new ProcessStartInfo
        {
            FileName = gradlew,
            Arguments = "assembleDebug",
            WorkingDirectory = appDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (st.JavaHome is not null)
        {
            psi.Environment["JAVA_HOME"] = st.JavaHome;
            psi.Environment["PATH"] = Path.Combine(st.JavaHome, "bin") + ";" +
                Environment.GetEnvironmentVariable("PATH");
        }
        if (st.SdkRoot is not null)
            psi.Environment["ANDROID_SDK_ROOT"] = st.SdkRoot;

        var logPath = Path.Combine(AppPaths.DataDir, "apk-build.log");
        Directory.CreateDirectory(AppPaths.DataDir);
        await using var log = new StreamWriter(logPath, append: false);

        using var process = new Process { StartInfo = psi };
        process.Start();
        var outTask = PumpAsync(process.StandardOutput, log, progress, ct);
        var errTask = PumpAsync(process.StandardError, log, progress, ct);
        try
        {
            while (!process.HasExited)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(250, ct);
            }
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception) { }
            throw;
        }
        await Task.WhenAll(outTask, errTask);
        await log.FlushAsync(ct);

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"Budowanie APK nie powiodło się (kod {process.ExitCode}). Szczegóły: {logPath}. " +
                "Najczęstsze przyczyny: brak Javy 21 (JDK), brak Android SDK/NDK albo brak internetu przy pierwszym pobieraniu zależności.");

        var candidates = new[]
        {
            Path.Combine(appDir, "app", "build", "outputs", "apk", "debug", "app-debug.apk"),
            Path.Combine(projectRoot, "dist", "app-debug.apk"),
            Path.Combine(projectRoot, "TelMic.apk"),
        };
        var apk = candidates.FirstOrDefault(File.Exists)
            ?? throw new InvalidOperationException("Budowanie zgłosiło sukces, ale nie znaleziono pliku APK.");

        var dest = Path.Combine(AppPaths.DataDir, "TelMic.apk");
        File.Copy(apk, dest, overwrite: true);
        try { File.Copy(dest, Path.Combine(projectRoot, "TelMic.apk"), overwrite: true); }
        catch (Exception) { /* tylko wygoda — nie blokuje pobierania */ }
        TelMicLog.Info($"Zbudowano APK: {dest} ({new FileInfo(dest).Length / 1024 / 1024} MB)");
        return dest;
    }

    private static async Task PumpAsync(StreamReader reader, StreamWriter? log, IProgress<string>? progress, CancellationToken ct)
    {
        string? line;
        while ((line = await reader.ReadLineAsync(ct)) is not null)
        {
            if (log is not null) await log.WriteLineAsync(line);
            if (!string.IsNullOrWhiteSpace(line)) progress?.Report(line.Trim());
        }
    }

    private static void EnsureLocalProperties(string appDir, string? sdkRoot)
    {
        var props = Path.Combine(appDir, "local.properties");
        // Istniejący, ale nieprawidłowy sdk.dir (np. po ręcznej instalacji) naprawiamy —
        // inaczej Gradle pada z „SDK location not found” mimo dobrego SDK obok.
        if (File.Exists(props))
        {
            try
            {
                var line = File.ReadAllLines(props).FirstOrDefault(l => l.StartsWith("sdk.dir="));
                var existing = line?["sdk.dir=".Length..].Trim();
                if (!string.IsNullOrWhiteSpace(existing) && Directory.Exists(existing)) return;
            }
            catch (Exception) { }
        }
        var sdk = sdkRoot
            ?? Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT")
            ?? Environment.GetEnvironmentVariable("ANDROID_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");
        if (!Directory.Exists(sdk)) return;
        File.WriteAllText(props, "sdk.dir=" + sdk.Replace("\\", "/") + Environment.NewLine, Encoding.ASCII);
    }
}

/// <summary>
/// Minimalny serwer HTTP (TcpListener) serwujący wyłącznie jeden plik APK pod
/// adresem z losowym tokenem: http://&lt;IP&gt;:52343/apk/&lt;token&gt;/TelMic.apk
/// Telefon skanuje QR → pobiera → instaluje. Bez HttpListener — nie wymaga
/// rezerwacji URLACL ani uprawnień administratora.
/// </summary>
public sealed class ApkDownloadServer : IDisposable
{
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _apkPath = "";
    private string _token = "";

    public int Port { get; } = ApkBuilder.DownloadPort;
    public bool IsRunning => _listener is not null;
    public string Token => _token;

    public void Start(string apkPath)
    {
        TryAddFirewallRule();
        Stop();
        _apkPath = apkPath;
        _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, Port);
        _listener.Start();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        TelMicLog.Info($"Udostępnianie APK pod adresem z tokenem (port {Port}).");
    }

    public string UrlFor(IPAddress ip) => $"http://{ip}:{Port}/apk/{_token}/TelMic.apk";

    // Reguła zapory dla portu pobierania (wymaga uprawnień administratora — błąd ignorujemy,
    // użytkownik może zezwolić ręcznie na zapytaniu zapory lub w ustawieniach Windows).
    private void TryAddFirewallRule()
    {
        try
        {
            var psi = new ProcessStartInfo("netsh",
                "advfirewall firewall add rule name=\"TelMic APK download\" dir=in action=allow protocol=TCP localport=52343 profile=private enable=yes")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch (Exception) { }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch (Exception) { }
        try { _listener?.Stop(); } catch (Exception) { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
    }

    public void Dispose() => Stop();

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is not null)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(ct); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }
            _ = Task.Run(() => HandleAsync(client, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 15000;
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync(ct);
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(ct))) { }
                var parts = (requestLine ?? "").Split(' ');
                var path = parts.Length >= 2 ? parts[1] : "";
                var expected = $"/apk/{_token}/TelMic.apk";
                if (!string.Equals(path, expected, StringComparison.OrdinalIgnoreCase) || !File.Exists(_apkPath))
                {
                    var body = Encoding.UTF8.GetBytes("TelMic: nieprawidłowy adres pobierania APK.");
                    await WriteHeadersAsync(stream, "404 Not Found", "text/plain; charset=utf-8", body.Length, ct);
                    await stream.WriteAsync(body, ct);
                    return;
                }
                var info = new FileInfo(_apkPath);
                await WriteHeadersAsync(stream, "200 OK", "application/vnd.android.package-archive",
                    info.Length, ct, dispose: "attachment; filename=\"TelMic.apk\"");
                await using var file = File.OpenRead(_apkPath);
                await file.CopyToAsync(stream, 81920, ct);
                TelMicLog.Info("Telefon pobrał APK z tego komputera (kod QR).");
            }
            catch (Exception ex)
            {
                TelMicLog.Warn($"Serwer pobierania APK: {ex.Message}");
            }
        }
    }

    private static async Task WriteHeadersAsync(NetworkStream stream, string status, string contentType,
        long length, CancellationToken ct, string? dispose = null)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status}\r\n");
        sb.Append($"Content-Type: {contentType}\r\n");
        sb.Append($"Content-Length: {length}\r\n");
        if (dispose is not null) sb.Append($"Content-Disposition: {dispose}\r\n");
        sb.Append("Connection: close\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
    }
}
