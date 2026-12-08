using System.Globalization;
using System.Text.Json;

namespace ShotDesk.Core;

public enum CloudErrorKind { NotSignedIn, NoSpace, TooLarge, Locked, RateLimited, Network, Forbidden, NotFound, Conflict, Server, Other }

/// <summary>Ошибка облака с понятным пользователю текстом (Message) и видом, по которому очередь решает, повторять ли.</summary>
public sealed class CloudException : Exception
{
    public CloudErrorKind Kind { get; }
    public int? Status { get; }
    public CloudException(CloudErrorKind kind, string? detail = null, int? status = null, Exception? inner = null)
        : base(CloudMessages.For(kind, detail), inner) { Kind = kind; Status = status; }
    /// <summary>Повтор имеет смысл: сеть, лимит запросов, сбой сервера.</summary>
    public bool Retryable => Kind is CloudErrorKind.Network or CloudErrorKind.RateLimited or CloudErrorKind.Server;
    /// <summary>Загрузку надо остановить целиком, а не пропускать файл: нет места, нет входа, облако закрыто.</summary>
    public bool StopsQueue => Kind is CloudErrorKind.NoSpace or CloudErrorKind.NotSignedIn or CloudErrorKind.Locked or CloudErrorKind.Forbidden;
}

public static class CloudMessages
{
    public static string For(CloudErrorKind kind, string? detail = null)
    {
        var text = kind switch
        {
            CloudErrorKind.NotSignedIn => "Вход в облако истёк или не выполнен. Откройте Настройки → Облако и нажмите «Войти».",
            CloudErrorKind.NoSpace => "На облачном диске не хватает места. Освободите место и повторите.",
            CloudErrorKind.TooLarge => "Файл больше допустимого размера для вашего тарифа облака.",
            CloudErrorKind.Locked => "Загрузка в облако сейчас недоступна: идут работы или исчерпан месячный лимит трафика.",
            CloudErrorKind.RateLimited => "Облако просит не торопиться (слишком много запросов). Повтор будет позже.",
            CloudErrorKind.Network => "Нет связи с облаком. Проверьте интернет.",
            CloudErrorKind.Forbidden => "Облако отказало в доступе. Войдите заново.",
            CloudErrorKind.NotFound => "Файл или папка в облаке не найдены.",
            CloudErrorKind.Conflict => "Такой файл или папка в облаке уже есть.",
            CloudErrorKind.Server => "Сбой на стороне облака. Повтор будет позже.",
            _ => "Ошибка облака.",
        };
        return string.IsNullOrWhiteSpace(detail) ? text : text + " (" + detail.Trim() + ")";
    }

    /// <summary>Размер по-русски: 7,4 ГБ, 512 КБ.</summary>
    public static string Bytes(long b)
    {
        string[] u = { "Б", "КБ", "МБ", "ГБ", "ТБ" };
        double v = b; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        var s = i == 0 ? ((long)v).ToString(CultureInfo.InvariantCulture) : v.ToString(v >= 100 ? "0" : "0.#", CultureInfo.InvariantCulture).Replace('.', ',');
        return s + " " + u[i];
    }
}

public sealed record CloudAccount(string Login, long TotalBytes, long UsedBytes)
{
    public long FreeBytes => Math.Max(0, TotalBytes - UsedBytes);
}

public sealed record CloudFileInfo(string Path, bool IsDirectory, long Size, string? Md5, string? PublicUrl);

/// <summary>Облачный диск. Пути удалённые, с «/» (например, /ShotDesk/30.11_06.12/Прогулы/a.png).</summary>
public interface ICloudProvider
{
    string Name { get; }
    Task<CloudAccount> GetAccountAsync(CancellationToken ct);
    /// <summary>Создаёт папку со всеми родителями; существующая — не ошибка.</summary>
    Task EnsureFolderAsync(string remoteDir, CancellationToken ct);
    /// <summary>Сведения о файле или папке; null — нет такого.</summary>
    Task<CloudFileInfo?> GetInfoAsync(string remotePath, CancellationToken ct);
    /// <summary>
    /// Загружает файл, не перезаписывая существующий (Conflict). После загрузки размер сверяется с облаком;
    /// при обрыве, нехватке места или несовпадении недогруженный файл удаляется, чтобы не осталось обрезка.
    /// </summary>
    Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct, Action<long>? onBytes = null);
    /// <summary>Открывает по ссылке и возвращает публичную ссылку (для папки — на всю папку).</summary>
    Task<string> PublishAsync(string remotePath, CancellationToken ct);
    Task UnpublishAsync(string remotePath, CancellationToken ct);
    Task DeleteAsync(string remotePath, CancellationToken ct);
}

public sealed record CloudTokens(string AccessToken, string? RefreshToken, DateTime ExpiresAtUtc);

/// <summary>Шифрование токенов (в приложении — DPAPI Windows; в тестах подставляется простая замена).</summary>
public interface ITokenProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

/// <summary>Файл с токенами, зашифрованный на этом компьютере и для этого пользователя.</summary>
public sealed class TokenStore
{
    readonly string _path;
    readonly ITokenProtector _p;
    public TokenStore(string path, ITokenProtector protector) { _path = path; _p = protector; }

    public CloudTokens? Load()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var json = _p.Unprotect(File.ReadAllBytes(_path));
            return JsonSerializer.Deserialize<CloudTokens>(json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or System.Security.Cryptography.CryptographicException)
        {
            AppLog.Write("Облако: токены не прочитаны, нужен новый вход: " + ex.Message);
            return null;
        }
    }

    public void Save(CloudTokens t)
    {
        var data = _p.Protect(JsonSerializer.SerializeToUtf8Bytes(t));
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, _path, overwrite: true);
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Облако: токены не удалены: " + ex.Message); }
    }
}

/// <summary>Хэш файла для сверки с облаком (Яндекс Диск отдаёт md5).</summary>
public static class FileHash
{
    public static string Md5(string path)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(md5.ComputeHash(fs)).ToLowerInvariant();
    }

    /// <summary>Облако не вернуло md5 (пусто) или он совпал.</summary>
    public static bool SameOrUnknown(string? cloudMd5, string localPath)
    {
        if (string.IsNullOrWhiteSpace(cloudMd5)) return true;
        try { return string.Equals(cloudMd5.Trim(), Md5(localPath), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }   // не прочитали — размер уже сошёлся, не придираемся
    }
}
