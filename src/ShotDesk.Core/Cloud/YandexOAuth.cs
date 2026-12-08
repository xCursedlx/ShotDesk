using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Вход в Яндекс по коду с PKCE: секрет приложения не нужен, достаточно client_id.</summary>
public static class YandexOAuth
{
    /// <summary>Адрес возврата: страница Яндекса с кодом, который человек вставляет в программу (в приложении на oauth.yandex.ru отмечается «Подставить URL для разработки»).</summary>
    public const string RedirectUri = "https://oauth.yandex.ru/verification_code";
    public const string AuthorizeUrlBase = "https://oauth.yandex.ru/authorize";
    public const string TokenUrl = "https://oauth.yandex.ru/token";

    static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewVerifier() => B64Url(RandomNumberGenerator.GetBytes(48));
    public static string NewState() => B64Url(RandomNumberGenerator.GetBytes(12));
    public static string Challenge(string verifier) => B64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string AuthorizeUrl(string clientId, string challenge, string state, string? redirectUri = null) =>
        $"{AuthorizeUrlBase}?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirectUri ?? RedirectUri)}" +
        $"&code_challenge={challenge}&code_challenge_method=S256&state={state}&force_confirm=yes";

    public static Task<CloudTokens> ExchangeAsync(HttpClient http, string clientId, string code, string verifier, DateTime nowUtc, CancellationToken ct) =>
        PostAsync(http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code.Trim(), ["client_id"] = clientId, ["code_verifier"] = verifier,
        }, null, nowUtc, ct, "Яндекса");

    public static Task<CloudTokens> RefreshAsync(HttpClient http, string clientId, string refreshToken, DateTime nowUtc, CancellationToken ct) =>
        PostAsync(http, TokenUrl, new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken, ["client_id"] = clientId,
        }, refreshToken, nowUtc, ct, "Яндекса");

    /// <summary>Запрос к адресу токенов (общий для Яндекса и Google). check — доп. проверка ответа, например выданных прав.</summary>
    internal static async Task<CloudTokens> PostAsync(HttpClient http, string tokenUrl, Dictionary<string, string> form, string? oldRefresh, DateTime nowUtc, CancellationToken ct, string who, Action<JsonElement>? check = null)
    {
        HttpResponseMessage resp; string body;
        try
        {
            resp = await http.PostAsync(tokenUrl, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
            body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new CloudException(CloudErrorKind.Network, "таймаут", null, ex); }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                string err = "", desc = "";
                try { using var d = JsonDocument.Parse(body); err = d.RootElement.TryGetProperty("error", out var e) ? e.GetString() ?? "" : ""; desc = d.RootElement.TryGetProperty("error_description", out var ed) ? ed.GetString() ?? "" : ""; }
                catch (JsonException) { }
                if (err is "invalid_grant" or "invalid_request" or "invalid_client" or "unauthorized_client")
                    throw new CloudException(CloudErrorKind.NotSignedIn, string.IsNullOrEmpty(desc) ? err : desc, (int)resp.StatusCode);
                throw new CloudException((int)resp.StatusCode >= 500 ? CloudErrorKind.Server : CloudErrorKind.Other, $"{err} {desc}".Trim(), (int)resp.StatusCode);
            }
            try
            {
                using var d = JsonDocument.Parse(body);
                var r = d.RootElement;
                check?.Invoke(r);
                var access = r.GetProperty("access_token").GetString() ?? throw new JsonException("нет access_token");
                var refresh = r.TryGetProperty("refresh_token", out var rt) ? rt.GetString() : null;
                var secs = r.TryGetProperty("expires_in", out var ei) ? ei.GetInt64() : 3600;
                return new CloudTokens(access, string.IsNullOrEmpty(refresh) ? oldRefresh : refresh, nowUtc.AddSeconds(secs));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new CloudException(CloudErrorKind.Other, "непонятный ответ " + who, (int)resp.StatusCode, ex);
            }
        }
    }
}

/// <summary>Вход и токен: выдаёт действующий токен доступа, при необходимости обновляя его.</summary>
public sealed class CloudSession
{
    /// <summary>За сколько до конца срока токен обновляется заранее.</summary>
    public static readonly TimeSpan RefreshAhead = TimeSpan.FromMinutes(5);

    readonly HttpClient _http;
    readonly TokenStore _store;
    readonly Func<string> _clientId;
    readonly Func<DateTime> _utcNow;
    readonly IOAuthFlow _flow;
    readonly SemaphoreSlim _lock = new(1, 1);
    string? _verifier, _state, _redirect;
    LoopbackCapture? _loop;

    /// <summary>Фиксированный локальный адрес возврата; он добавлен в приложение на oauth.yandex.ru.</summary>
    public const int LoopbackPort = 53682;
    public const string LoopbackPath = "/callback";
    public static string LoopbackRedirect => $"http://127.0.0.1:{LoopbackPort}{LoopbackPath}";
    /// <summary>Порт для возврата из браузера (в тестах подставляется свободный).</summary>
    public int LoopbackPortToUse { get; set; }
    /// <summary>Вход завершится сам после «Разрешить» в браузере; иначе нужен ручной ввод кода.</summary>
    public bool LoopbackActive => _loop != null;

    public CloudSession(HttpClient http, TokenStore store, Func<string> clientId, Func<DateTime>? utcNow = null, IOAuthFlow? flow = null)
    {
        _http = http; _store = store; _clientId = clientId; _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _flow = flow ?? new YandexOAuthFlow();
        LoopbackPortToUse = _flow.AllowsManualCode ? LoopbackPort : 0;   // Google принимает любой порт на 127.0.0.1, Яндекс — только добавленный в приложение
    }

    /// <summary>Без возврата из браузера войти нельзя (Google): ручной ввод кода не предлагается.</summary>
    public bool NeedsLoopback => !_flow.AllowsManualCode;

    public bool SignedIn => _store.Load() != null;

    /// <summary>Начинает вход: возвращает адрес страницы Яндекса, которую надо открыть в браузере.</summary>
    public string BeginSignIn()
    {
        var id = _clientId().Trim();
        if (id.Length == 0) throw new InvalidOperationException("Не задан client_id приложения " + _flow.ProviderName + ".");
        _verifier = YandexOAuth.NewVerifier(); _state = YandexOAuth.NewState();
        _loop?.Dispose();
        _loop = LoopbackCapture.TryStart(LoopbackPortToUse);   // порт занят — остаётся ручной ввод кода
        if (_loop == null && !_flow.AllowsManualCode) throw new CloudException(CloudErrorKind.Other, "не удалось открыть локальный порт для входа, закройте лишние программы и повторите");
        _redirect = _loop != null ? $"http://127.0.0.1:{_loop.Port}{LoopbackPath}" : null;
        return _flow.AuthorizeUrl(id, YandexOAuth.Challenge(_verifier), _state, _redirect);
    }

    /// <summary>Ждёт возврата из браузера и завершает вход. Новый вход или выход отменяют ожидание (OperationCanceledException).</summary>
    public async Task CompleteViaLoopbackAsync(CancellationToken ct, TimeSpan? timeout = null)
    {
        var cap = _loop ?? throw new InvalidOperationException("Возврат из браузера не включён.");
        var verifier = _verifier ?? throw new InvalidOperationException("Сначала нажмите «Войти».");
        var state = _state;
        try
        {
            var r = await cap.WaitAsync(LoopbackPath, timeout ?? TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
            if (r.Error != null) throw new CloudException(CloudErrorKind.NotSignedIn, "доступ не разрешён");
            if (r.State != state || string.IsNullOrEmpty(r.Code)) throw new CloudException(CloudErrorKind.NotSignedIn, "ответ не от этого входа, повторите вход");
            var t = await _flow.ExchangeAsync(_http, _clientId().Trim(), r.Code, verifier, _redirect, _utcNow(), ct).ConfigureAwait(false);
            _store.Save(t);
            if (ReferenceEquals(_loop, cap)) { _verifier = null; _state = null; }
        }
        finally { cap.Dispose(); if (ReferenceEquals(_loop, cap)) _loop = null; }
    }

    /// <summary>Завершает вход кодом, который показала страница Яндекса.</summary>
    public async Task CompleteSignInAsync(string code, CancellationToken ct)
    {
        if (_verifier == null) throw new InvalidOperationException("Сначала нажмите «Войти».");
        if (string.IsNullOrWhiteSpace(code)) throw new CloudException(CloudErrorKind.NotSignedIn, "код пуст");
        var t = await _flow.ExchangeAsync(_http, _clientId().Trim(), code, _verifier, _redirect, _utcNow(), ct).ConfigureAwait(false);
        _store.Save(t);
        _verifier = null; _state = null; _redirect = null;
        _loop?.Dispose(); _loop = null;
    }

    public void SignOut() { _store.Clear(); _verifier = null; _state = null; _loop?.Dispose(); _loop = null; }

    /// <summary>Действующий токен доступа. Нет входа или обновить не удалось — NotSignedIn; нет сети, но токен ещё жив — он же.</summary>
    public async Task<string> GetAccessTokenAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var t = _store.Load() ?? throw new CloudException(CloudErrorKind.NotSignedIn);
            var now = _utcNow();
            if (t.ExpiresAtUtc - now > RefreshAhead) return t.AccessToken;
            if (string.IsNullOrEmpty(t.RefreshToken))
            {
                if (t.ExpiresAtUtc > now) return t.AccessToken;
                _store.Clear(); throw new CloudException(CloudErrorKind.NotSignedIn);
            }
            try
            {
                var n = await _flow.RefreshAsync(_http, _clientId().Trim(), t.RefreshToken, now, ct).ConfigureAwait(false);
                _store.Save(n);
                return n.AccessToken;
            }
            catch (CloudException ex) when (ex.Kind == CloudErrorKind.NotSignedIn) { _store.Clear(); throw; }
            catch (CloudException) when (t.ExpiresAtUtc > now) { return t.AccessToken; }   // сети нет, но токен ещё действует
        }
        finally { _lock.Release(); }
    }
}
