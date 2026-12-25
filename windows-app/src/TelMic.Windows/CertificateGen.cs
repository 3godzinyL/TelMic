using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using TelMic.Core;

namespace TelMic.Windows;

/// <summary>
/// Samopodpisany certyfikat serwera TLS. Generowany raz i zapisywany (PFX pod DPAPI).
/// Telefon przypina jego odcisk SHA-256 podczas parowania (pinning) — patrz PROTOCOL.md.
/// </summary>
public static class CertificateGen
{
    public static X509Certificate2 LoadOrCreate(DpapiVault vault)
    {
        var pfx = vault.LoadCertPfx();
        if (pfx is not null)
        {
            try
            {
                var cert = X509CertificateLoader.LoadPkcs12(pfx, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
                TelMicLog.Info("Wczytano certyfikat TLS z magazynu DPAPI.");
                return cert;
            }
            catch (Exception ex)
            {
                TelMicLog.Warn($"Certyfikat w magazynie jest nieczytelny — generuję nowy ({ex.Message}). Telefon sparuje ponownie.");
            }
        }

        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest(
            new X500DistinguishedName("CN=TelMic"),
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false)); // serverAuth

        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddDnsName("telmic-pc.local");
        foreach (var ip in DiagTools.GetLocalIpv4())
            san.AddIpAddress(ip);
        req.CertificateExtensions.Add(san.Build());

        var notBefore = DateTimeOffset.UtcNow.AddDays(-2);
        var notAfter = DateTimeOffset.UtcNow.AddYears(20);
        var serial = CryptoUtil.RandomBytes(8);
        var created = req.CreateSelfSigned(notBefore, notAfter);
        // CertificateRequest z podanym numerem seryjnym wymaga nadpisania — CreateSelfSigned losuje własny; to akceptowalne.
        var cert2 = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx, (string?)null),
            (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
        vault.SaveCertPfx(cert2.Export(X509ContentType.Pfx, (string?)null));
        TelMicLog.Info($"Wygenerowano certyfikat TLS. Odcisk SHA-256: {Fingerprint(cert2)}");
        return cert2;
    }

    public static string Fingerprint(X509Certificate2 cert) =>
        CryptoUtil.FingerprintHex(cert.GetRawCertData());
}
