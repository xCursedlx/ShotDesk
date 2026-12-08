using System.Security.Cryptography;
using System.Text;

namespace ShotDesk.Core;

/// <summary>
/// Открытый ключ автора обновлений. Пустой — подписи не проверяются (контрольная сумма всё равно обязательна).
/// Ключ создаётся командой «ShotDesk.Cli sign-keygen»; приватную часть хранить вне репозитория.
/// </summary>
public static class UpdateTrust
{
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEZVVAYduRhxpg2EyRshbkuSVnK6n2VNOnf20gKjEe1TWD/Env/DPued7z6WOYSikA+GtJmzGwbWjEBgREAb/5vg==";
}

/// <summary>Подпись установщика: ECDSA P-256 + SHA-256 над строкой «ShotDesk-update|версия|SHA256».</summary>
public static class UpdateVerifier
{
    public static string Message(Version v, string sha256Hex) =>
        $"ShotDesk-update|{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}|{sha256Hex.Trim().ToUpperInvariant()}";

    /// <summary>Новый ключ: (закрытый PKCS#8, открытый SPKI), оба в base64.</summary>
    public static (string Private, string Public) NewKey()
    {
        using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(k.ExportPkcs8PrivateKey()), Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()));
    }

    public static string Sign(string privateKeyBase64, Version v, string sha256Hex)
    {
        using var k = ECDsa.Create();
        k.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyBase64.Trim()), out _);
        return Convert.ToBase64String(k.SignData(Encoding.UTF8.GetBytes(Message(v, sha256Hex)), HashAlgorithmName.SHA256));
    }

    public static bool Verify(string publicKeyBase64, Version v, string sha256Hex, string signatureBase64)
    {
        try
        {
            using var k = ECDsa.Create();
            k.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64.Trim()), out _);
            return k.VerifyData(Encoding.UTF8.GetBytes(Message(v, sha256Hex)),
                Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException) { return false; }
    }
}
