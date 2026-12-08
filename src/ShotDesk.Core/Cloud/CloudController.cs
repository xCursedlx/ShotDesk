namespace ShotDesk.Core;

/// <summary>Какое облако работает. Выбирается в настройках; смена применяется после перезапуска, у каждого облака свои очередь, ссылки и вход.</summary>
public enum CloudKind { Yandex, Google }

/// <summary>Облако приложения: вход, токены, провайдер. Живёт всё время работы программы; client_id и корневая папка берутся из настроек.</summary>
public sealed class CloudController
{
    public CloudKind Kind { get; }
    public string DefaultClientId { get; }
    public string DefaultClientSecret { get; }
    string _clientId = "", _secret = "";
    /// <summary>Секрет приложения Google (для приложений на компьютере он не секретный); у Яндекса не используется.</summary>
    public string ClientSecret { get => _secret.Trim().Length > 0 ? _secret.Trim() : DefaultClientSecret; set => _secret = value ?? ""; }
    public string ClientId { get => _clientId.Trim().Length > 0 ? _clientId.Trim() : DefaultClientId; set => _clientId = value ?? ""; }
    public string RootFolder { get; set; } = "/EMS";
    public CloudSession Session { get; }
    public ICloudProvider Provider { get; }

    public CloudController(HttpClient http, TokenStore store, string defaultClientId = "", CloudKind kind = CloudKind.Yandex, string defaultClientSecret = "")
    {
        Kind = kind;
        DefaultClientId = (defaultClientId ?? "").Trim();
        DefaultClientSecret = (defaultClientSecret ?? "").Trim();
        Session = new CloudSession(http, store, () => ClientId, flow: kind == CloudKind.Google ? new GoogleOAuthFlow(() => ClientSecret) : null);
        Provider = kind == CloudKind.Google
            ? new GoogleDriveProvider(http, Session.GetAccessTokenAsync)
            : new YandexDiskProvider(http, Session.GetAccessTokenAsync);
    }

    /// <summary>Берёт из настроек вход и корневую папку для работающего облака.</summary>
    public void Apply(Settings s)
    {
        if (Kind == CloudKind.Google) { ClientId = s.CloudGoogleClientId; ClientSecret = s.CloudGoogleClientSecret; }
        else ClientId = s.CloudClientId;
        RootFolder = s.CloudRootFolder;
    }

    /// <summary>Облако по значению из настроек; всё незнакомое — Яндекс Диск.</summary>
    public static CloudKind KindOf(string? setting) => string.Equals((setting ?? "").Trim(), "google", StringComparison.OrdinalIgnoreCase) ? CloudKind.Google : CloudKind.Yandex;

    /// <summary>Читает client_id и секрет Google из файла (первая и вторая непустые строки).</summary>
    public static (string Id, string Secret) ReadGoogleClientFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return ("", "");
            var lines = File.ReadLines(path).Select(l => l.Trim()).Where(l => l.Length > 0).Take(2).ToList();
            return (lines.Count > 0 ? lines[0] : "", lines.Count > 1 ? lines[1] : "");
        }
        catch (IOException) { return ("", ""); }
        catch (UnauthorizedAccessException) { return ("", ""); }
    }

    /// <summary>Читает client_id из файла (первая непустая строка), если он есть.</summary>
    public static string ReadClientIdFile(string path)
    {
        try { return File.Exists(path) ? File.ReadLines(path).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "" : ""; }
        catch (IOException) { return ""; }
        catch (UnauthorizedAccessException) { return ""; }
    }
}
