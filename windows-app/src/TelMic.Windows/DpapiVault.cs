using System.IO;
using System.Security.Cryptography;

namespace TelMic.Windows;

/// <summary>
/// Magazyn sekretów chroniony DPAPI (ten sam użytkownik/komputer — bez chmury i kont).
/// Trzyma: wspólny sekret parowania telefonu oraz plik PFX certyfikatu TLS (też pod DPAPI).
/// </summary>
public sealed class DpapiVault
{
    public bool HasSharedSecret => File.Exists(AppPaths.SecretFile);

    public byte[]? LoadSharedSecret() => LoadProtected(AppPaths.SecretFile);

    public void SaveSharedSecret(byte[] secret) => SaveProtected(AppPaths.SecretFile, secret);

    public void ClearSharedSecret()
    {
        try { File.Delete(AppPaths.SecretFile); } catch { }
    }

    public byte[]? LoadCertPfx() => LoadProtected(AppPaths.CertFile);

    public void SaveCertPfx(byte[] pfx) => SaveProtected(AppPaths.CertFile, pfx);

    private static byte[]? LoadProtected(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var cipher = File.ReadAllBytes(path);
            return ProtectedData.Unprotect(cipher, null, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex)
        {
            TelMicLog.Error($"DPAPI: nie udało się odczytać {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    private static void SaveProtected(string path, byte[] plain)
    {
        Directory.CreateDirectory(AppPaths.DataDir);
        var cipher = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, cipher);
    }
}
