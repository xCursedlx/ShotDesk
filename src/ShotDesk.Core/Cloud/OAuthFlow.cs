using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Особенности входа конкретного облака: адреса, параметры запросов, проверка выданных прав.</summary>
public interface IOAuthFlow
{
    /// <summary>Как называть облако в сообщениях о входе («Яндекса», «Google»).</summary>
    string ProviderName { get; }
    /// <summary>Можно ли завершить вход кодом, вставленным вручную (у Google такого способа нет, только возврат на локальный адрес).</summary>
    bool AllowsManualCode { get; }
    string AuthorizeUrl(string clientId, string challenge, string state, string? redirectUri);
    Task<CloudTokens> ExchangeAsync(HttpClient http, string clientId, string code, string verifier, string? redirectUri, DateTime nowUtc, CancellationToken ct);
    Task<CloudTokens> RefreshAsync(HttpClient http, string clientId, string refreshToken, DateTime nowUtc, CancellationToken ct);
}

public sealed class YandexOAuthFlow : IOAuthFlow
{
    public string ProviderName => "Яндекса";
    public bool AllowsManualCode => true;
    public string AuthorizeUrl(string clientId, string challenge, string state, string? redirectUri) => YandexOAuth.AuthorizeUrl(clientId, challenge, state, redirectUri);
    public Task<CloudTokens> ExchangeAsync(HttpClient http, string clientId, string code, string verifier, string? redirectUri, DateTime nowUtc, CancellationToken ct) =>
        YandexOAuth.ExchangeAsync(http, clientId, code, verifier, nowUtc, ct);
    public Task<CloudTokens> RefreshAsync(HttpClient http, string clientId, string refreshToken, DateTime nowUtc, CancellationToken ct) =>
        YandexOAuth.RefreshAsync(http, clientId, refreshToken, nowUtc, ct);
}

/// <summary>
/// Вход в Google по коду с PKCE. Для приложений на компьютере Google всё равно требует client_secret, но он не считается секретным
/// (его можно зашить в установщик). Доступ узкий: drive.file, программа видит только созданные ею файлы и папки.
/// </summary>
public sealed class GoogleOAuthFlow : IOAuthFlow
{
    public const string AuthorizeUrlBase = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenUrl = "https://oauth2.googleapis.com/token";
    public const string Scope = "https://www.googleapis.com/auth/drive.file";

    readonly Func<string> _secret;
    public GoogleOAuthFlow(Func<string>? clientSecret = null) { _secret = clientSecret ?? (() => ""); }

    public string ProviderName => "Google";
    public bool AllowsManualCode => false;

    public string AuthorizeUrl(string clientId, string challenge, string state, string? redirectUri) =>
        $"{AuthorizeUrlBase}?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri ?? "")}" +
        $"&scope={Uri.EscapeDataString(Scope)}&code_challenge={challenge}&code_challenge_method=S256&state={state}&access_type=offline&prompt=consent";

    Dictionary<string, string> Form(string grant, string clientId)
    {
        var f = new Dictionary<string, string> { ["grant_type"] = grant, ["client_id"] = clientId };
        var secret = (_secret() ?? "").Trim();
        if (secret.Length > 0) f["client_secret"] = secret;
        return f;
    }

    public Task<CloudTokens> ExchangeAsync(HttpClient http, string clientId, string code, string verifier, string? redirectUri, DateTime nowUtc, CancellationToken ct)
    {
        var f = Form("authorization_code", clientId);
        f["code"] = code.Trim(); f["code_verifier"] = verifier; f["redirect_uri"] = redirectUri ?? "";
        return YandexOAuth.PostAsync(http, TokenUrl, f, null, nowUtc, ct, "Google", r =>
        {
            // человек мог снять галочку доступа к Диску на странице согласия: без неё токен бесполезен
            if (r.TryGetProperty("scope", out var sc) && sc.ValueKind == JsonValueKind.String &&
                !(sc.GetString() ?? "").Split(' ').Contains(Scope))
                throw new CloudException(CloudErrorKind.NotSignedIn, "не выдан доступ к Google Drive: при входе оставьте отмеченным доступ к файлам, созданным ShotDesk");
            if (!r.TryGetProperty("refresh_token", out var rt) || string.IsNullOrEmpty(rt.GetString()))
                throw new CloudException(CloudErrorKind.NotSignedIn, "Google не выдал постоянный доступ, повторите вход");
        });
    }

    public Task<CloudTokens> RefreshAsync(HttpClient http, string clientId, string refreshToken, DateTime nowUtc, CancellationToken ct)
    {
        var f = Form("refresh_token", clientId);
        f["refresh_token"] = refreshToken;
        return YandexOAuth.PostAsync(http, TokenUrl, f, refreshToken, nowUtc, ct, "Google");
    }
}
