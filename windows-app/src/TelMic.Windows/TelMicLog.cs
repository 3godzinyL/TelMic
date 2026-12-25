using System.IO;

namespace TelMic.Windows;

/// <summary>Prosty, bezpieczny wątkowo dziennik PL. Plik: %LocalAppData%\TelMic\telmic.log (rotacja &gt;1 MB).</summary>
public static class TelMicLog
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                if (File.Exists(AppPaths.LogFile) && new FileInfo(AppPaths.LogFile).Length > 1_000_000)
                    File.Move(AppPaths.LogFile, AppPaths.LogFile + ".1", overwrite: true);
                File.AppendAllText(AppPaths.LogFile, line + Environment.NewLine);
            }
            catch
            {
                // dziennik nie może wywracać aplikacji
            }
        }
        DebugWrite(line);
    }

    [System.Diagnostics.Conditional("DEBUG")]
    private static void DebugWrite(string line) => System.Diagnostics.Debug.WriteLine(line);

    public static string ReadTail(int maxChars = 20000)
    {
        try
        {
            if (!File.Exists(AppPaths.LogFile)) return "";
            var text = File.ReadAllText(AppPaths.LogFile);
            return text.Length <= maxChars ? text : text[^maxChars..];
        }
        catch { return ""; }
    }
}
