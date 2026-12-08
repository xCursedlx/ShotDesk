using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>
/// Google Drive через REST API v3 с узким доступом drive.file. В Drive нет путей, есть папки с идентификаторами и допускаются
/// одинаковые имена, поэтому путь превращается в цепочку «найти или создать папку», а найденные идентификаторы кэшируются.
/// Существующий файл с тем же именем не перезаписывается (Conflict), как и на Яндекс Диске.
/// </summary>
public sealed class GoogleDriveProvider : ICloudProvider
{
    const string Api = "https://www.googleapis.com/drive/v3";
    const string UploadApi = "https://www.googleapis.com/upload/drive/v3/files";
    const string FolderMime = "application/vnd.google-apps.folder";
    const string Fields = "id,name,mimeType,size,md5Checksum,webViewLink,permissions(type,role)";

    /// <summary>Сколько живёт запомненный идентификатор папки: если её удалили или убрали в корзину, программа заметит это не позже чем через это время.</summary>
    public static readonly TimeSpan CacheLife = TimeSpan.FromMinutes(10);
    /// <summary>Через сколько секунд после последней сверки папка из кэша перепроверяется (не в корзине ли).</summary>
    public static readonly TimeSpan RecheckAfter = TimeSpan.FromSeconds(30);

    readonly HttpClient _http;
    readonly Func<CancellationToken, Task<string>> _token;
    readonly Func<DateTime> _now;
    readonly Dictionary<string, (string Id, DateTime At)> _ids = new(StringComparer.Ordinal);
    readonly SemaphoreSlim _folders = new(1, 1);   // одновременные загрузки не должны создать две одинаковые папки

    public GoogleDriveProvider(HttpClient http, Func<CancellationToken, Task<string>> accessToken, Func<DateTime>? utcNow = null)
    { _http = http; _token = accessToken; _now = utcNow ?? (() => DateTime.UtcNow); }

    public string Name => "Google Drive";

    // ───────── низкий уровень

    static string Q(string s) => Uri.EscapeDataString(s);
    static string[] Parts(string p) => (p ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    static string Key(string[] parts, int n) => "/" + string.Join("/", parts.Take(n));
    static string Lit(string s) => "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, CancellationToken ct, HttpContent? content = null, Action<HttpRequestMessage>? tune = null)
    {
        var req = new HttpRequestMessage(m, url) { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await _token(ct).ConfigureAwait(false));
        tune?.Invoke(req);
        try { return await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new CloudException(CloudErrorKind.Network, "таймаут", null, ex); }
    }

    static async Task<string> Body(HttpResponseMessage r, CancellationToken ct)
    { try { return await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch (HttpRequestException) { return ""; } }

    static StringContent Json(object o) => new(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json");

    /// <summary>Превращает неуспешный ответ в CloudException; вид ошибки уточняется по полю reason.</summary>
    static async Task<CloudException> Fail(HttpResponseMessage r, CancellationToken ct)
    {
        var body = await Body(r, ct).ConfigureAwait(false);
        string desc = "", reason = "";
        try
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
            {
                if (e.TryGetProperty("message", out var m)) desc = m.GetString() ?? "";
                if (e.TryGetProperty("errors", out var es) && es.ValueKind == JsonValueKind.Array && es.GetArrayLength() > 0 && es[0].TryGetProperty("reason", out var rs))
                    reason = rs.GetString() ?? "";
            }
        }
        catch (JsonException) { }
        var code = (int)r.StatusCode;
        var kind = code switch
        {
            401 => CloudErrorKind.NotSignedIn,
            403 => reason switch
            {
                "storageQuotaExceeded" => CloudErrorKind.NoSpace,
                "rateLimitExceeded" or "userRateLimitExceeded" or "sharingRateLimitExceeded" => CloudErrorKind.RateLimited,
                "dailyLimitExceeded" or "quotaExceeded" => CloudErrorKind.Locked,
                _ => CloudErrorKind.Forbidden,
            },
            404 => CloudErrorKind.NotFound,
            409 => CloudErrorKind.Conflict,
            413 => CloudErrorKind.TooLarge,
            408 or 429 => CloudErrorKind.RateLimited,
            >= 500 => CloudErrorKind.Server,
            _ => CloudErrorKind.Other,
        };
        return new CloudException(kind, kind == CloudErrorKind.Other ? $"HTTP {code} {desc}".Trim() : null, code);
    }

    static JsonDocument Parse(string body)
    {
        try { return JsonDocument.Parse(body); }
        catch (JsonException ex) { throw new CloudException(CloudErrorKind.Other, "непонятный ответ Google Drive", null, ex); }
    }

    sealed record Entry(string Id, string Name, bool IsDir, long Size, string? Md5, string? Link, bool Shared);

    static Entry ToEntry(JsonElement e)
    {
        string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        long size = long.TryParse(S("size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sz) ? sz : 0;
        bool shared = false;
        if (e.TryGetProperty("permissions", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
                if (p.TryGetProperty("type", out var t) && t.GetString() == "anyone") shared = true;
        var md5 = S("md5Checksum");
        var link = S("webViewLink");
        return new Entry(S("id"), S("name"), S("mimeType") == FolderMime, size, md5.Length == 0 ? null : md5, link.Length == 0 ? null : link, shared);
    }

    // ───────── пути и папки

    async Task<List<Entry>> FindAsync(string parentId, string name, bool foldersOnly, CancellationToken ct)
    {
        var q = $"name = {Lit(name)} and {Lit(parentId)} in parents and trashed = false" + (foldersOnly ? $" and mimeType = '{FolderMime}'" : "");
        using var r = await SendAsync(HttpMethod.Get, $"{Api}/files?q={Q(q)}&fields={Q("files(" + Fields + ")")}&orderBy=createdTime&pageSize=10&spaces=drive", ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        using var d = Parse(await Body(r, ct).ConfigureAwait(false));
        var list = new List<Entry>();
        if (d.RootElement.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
            foreach (var f in fs.EnumerateArray()) list.Add(ToEntry(f));
        return list;
    }

    async Task<string> CreateFolderAsync(string parentId, string name, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Post, $"{Api}/files?fields=id", ct, Json(new { name, mimeType = FolderMime, parents = new[] { parentId } })).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        using var d = Parse(await Body(r, ct).ConfigureAwait(false));
        return d.RootElement.TryGetProperty("id", out var id) && !string.IsNullOrEmpty(id.GetString()) ? id.GetString()! : throw new CloudException(CloudErrorKind.Other, "Google Drive не вернул номер папки");
    }

    /// <summary>Папки уже нет или она в корзине (ошибка связи не считается: тогда доверяем кэшу).</summary>
    async Task<bool> IsGoneAsync(string id, CancellationToken ct)
    {
        try
        {
            using var r = await SendAsync(HttpMethod.Get, $"{Api}/files/{Q(id)}?fields=trashed", ct).ConfigureAwait(false);
            if (r.StatusCode == System.Net.HttpStatusCode.NotFound) return true;
            if (!r.IsSuccessStatusCode) return false;
            using var d = Parse(await Body(r, ct).ConfigureAwait(false));
            return d.RootElement.TryGetProperty("trashed", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.True;
        }
        catch (CloudException) { return false; }
        catch (HttpRequestException) { return false; }
    }

    /// <summary>Идентификатор папки по частям пути; create — создавать недостающие, иначе null, если какой-то нет.</summary>
    async Task<string?> ResolveDirAsync(string[] parts, bool create, CancellationToken ct)
    {
        await _folders.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string id = "root";
            for (int i = 0; i < parts.Length; i++)
            {
                var key = Key(parts, i + 1);
                if (_ids.TryGetValue(key, out var c) && _now() - c.At < CacheLife)
                {
                    // последнюю папку пути, давно не сверявшуюся, проверяем: её могли убрать в корзину (загрузки в неё тихо проходят)
                    if (i == parts.Length - 1 && _now() - c.At > RecheckAfter && await IsGoneAsync(c.Id, ct).ConfigureAwait(false)) _ids.Remove(key);
                    else { id = c.Id; continue; }
                }
                var found = (await FindAsync(id, parts[i], true, ct).ConfigureAwait(false)).FirstOrDefault();
                string? fid = found?.Id;
                if (fid == null)
                {
                    if (!create) return null;
                    fid = await CreateFolderAsync(id, parts[i], ct).ConfigureAwait(false);
                }
                _ids[key] = (fid, _now()); id = fid;
            }
            return id;
        }
        finally { _folders.Release(); }
    }

    async Task ForgetFoldersAsync() { await _folders.WaitAsync().ConfigureAwait(false); try { _ids.Clear(); } finally { _folders.Release(); } }

    /// <summary>Файл или папка по пути; null — нет такого.</summary>
    async Task<Entry?> EntryAsync(string remotePath, CancellationToken ct)
    {
        var parts = Parts(remotePath);
        if (parts.Length == 0) return new Entry("root", "", true, 0, null, null, false);
        var parent = await ResolveDirAsync(parts[..^1], false, ct).ConfigureAwait(false);
        if (parent == null) return null;
        return (await FindAsync(parent, parts[^1], false, ct).ConfigureAwait(false)).FirstOrDefault();
    }

    // ───────── ICloudProvider

    public async Task<CloudAccount> GetAccountAsync(CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, $"{Api}/about?fields={Q("user(emailAddress,displayName),storageQuota(limit,usage)")}", ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        using var d = Parse(await Body(r, ct).ConfigureAwait(false));
        var root = d.RootElement;
        string login = "";
        if (root.TryGetProperty("user", out var u))
            login = (u.TryGetProperty("emailAddress", out var em) ? em.GetString() : null) ?? (u.TryGetProperty("displayName", out var dn) ? dn.GetString() : null) ?? "";
        long total = 0, used = 0; bool limited = false;
        if (root.TryGetProperty("storageQuota", out var q))
        {
            if (q.TryGetProperty("usage", out var us) && long.TryParse(us.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uu)) used = uu;
            if (q.TryGetProperty("limit", out var lm) && long.TryParse(lm.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ll)) { total = ll; limited = true; }
        }
        if (!limited) total = used + 100L * 1024 * 1024 * 1024 * 1024;   // тариф без лимита (Workspace): показываем «много»
        return new CloudAccount(login, total, used);
    }

    public async Task EnsureFolderAsync(string remoteDir, CancellationToken ct)
    {
        try { await ResolveDirAsync(Parts(remoteDir), true, ct).ConfigureAwait(false); }
        catch (CloudException ex) when (ex.Kind == CloudErrorKind.NotFound) { await ForgetFoldersAsync().ConfigureAwait(false); await ResolveDirAsync(Parts(remoteDir), true, ct).ConfigureAwait(false); }
    }

    public async Task<CloudFileInfo?> GetInfoAsync(string remotePath, CancellationToken ct)
    {
        var e = await EntryAsync(remotePath, ct).ConfigureAwait(false);
        return e == null ? null : new CloudFileInfo(remotePath, e.IsDir, e.Size, e.Md5, e.Shared ? e.Link : null);
    }

    static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".txt" => "text/plain", ".json" => "application/json",
        _ => "application/octet-stream",
    };

    public async Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct, Action<long>? onBytes = null)
    {
        var fi = new FileInfo(localPath);
        if (!fi.Exists) throw new CloudException(CloudErrorKind.NotFound, "локальный файл " + Path.GetFileName(localPath));
        var parts = Parts(remotePath);
        if (parts.Length == 0) throw new CloudException(CloudErrorKind.Other, "пустой путь в облаке");
        var name = parts[^1];
        var mime = MimeOf(localPath);

        string? sessionUrl = null;
        for (int attempt = 0; sessionUrl == null; attempt++)
        {
            var parent = (await ResolveDirAsync(parts[..^1], true, ct).ConfigureAwait(false))!;
            // не перезаписываем: если уже есть — конфликт (вызывающий решит, это тот же файл или нет)
            if ((await FindAsync(parent, name, false, ct).ConfigureAwait(false)).Count > 0) throw new CloudException(CloudErrorKind.Conflict);

            using var start = await SendAsync(HttpMethod.Post, $"{UploadApi}?uploadType=resumable&fields={Q("id,size,md5Checksum")}", ct,
                Json(new { name, mimeType = mime, parents = new[] { parent } }),
                req => { req.Headers.TryAddWithoutValidation("X-Upload-Content-Type", mime); req.Headers.TryAddWithoutValidation("X-Upload-Content-Length", fi.Length.ToString(CultureInfo.InvariantCulture)); }).ConfigureAwait(false);
            if (start.StatusCode == System.Net.HttpStatusCode.NotFound && attempt == 0) { await ForgetFoldersAsync().ConfigureAwait(false); continue; }   // папку удалили за спиной у кэша
            if (!start.IsSuccessStatusCode) throw await Fail(start, ct).ConfigureAwait(false);
            sessionUrl = start.Headers.Location?.ToString();
            if (string.IsNullOrEmpty(sessionUrl)) throw new CloudException(CloudErrorKind.Other, "нет адреса загрузки");
        }

        Entry? made = null;
        try
        {
            // файл уходит одним PUT в открытую сессию; при обрыве загрузка начинается заново в новой сессии (для кадров в несколько МБ этого достаточно)
            using var content = new ProgressFileContent(localPath, fi.Length, onBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(mime);
            using var put = new HttpRequestMessage(HttpMethod.Put, sessionUrl) { Content = content };
            using var pr = await _http.SendAsync(put, ct).ConfigureAwait(false);
            if (!pr.IsSuccessStatusCode) throw await Fail(pr, ct).ConfigureAwait(false);
            try { using var d = Parse(await Body(pr, ct).ConfigureAwait(false)); made = ToEntry(d.RootElement); }
            catch (CloudException) { made = null; }   // загрузилось, но ответ непонятен: проверим по имени ниже
        }
        catch (HttpRequestException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
        catch (IOException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new CloudException(CloudErrorKind.Network, "таймаут", null, ex); }
        // незавершённая загрузка файла в Drive не создаёт, так что удалять при обрыве нечего

        if (made == null || made.Id.Length == 0)
        {
            var info = await GetInfoAsync(remotePath, ct).ConfigureAwait(false);
            if (info == null) throw new CloudException(CloudErrorKind.Network, "файл пока не появился в облаке, проверю при повторе");
            made = new Entry("", name, false, info.Size, info.Md5, null, false);
        }
        if (made.Size != fi.Length || !FileHash.SameOrUnknown(made.Md5, localPath))
        {
            if (made.Id.Length > 0) await TryDeleteAsync(made.Id).ConfigureAwait(false);
            throw new CloudException(CloudErrorKind.Network, "файл загрузился не полностью, будет повтор");
        }
    }

    async Task TryDeleteAsync(string id)
    {
        try { using var r = await SendAsync(HttpMethod.Delete, $"{Api}/files/{Q(id)}", CancellationToken.None).ConfigureAwait(false); }
        catch (CloudException ex) { AppLog.Write("Облако: недогруженный файл не удалён: " + ex.Message); }
    }

    public async Task<string> PublishAsync(string remotePath, CancellationToken ct)
    {
        var e = await EntryAsync(remotePath, ct).ConfigureAwait(false) ?? throw new CloudException(CloudErrorKind.NotFound);
        using (var r = await SendAsync(HttpMethod.Post, $"{Api}/files/{Q(e.Id)}/permissions?fields=id", ct, Json(new { role = "reader", type = "anyone" })).ConfigureAwait(false))
            if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        using var g = await SendAsync(HttpMethod.Get, $"{Api}/files/{Q(e.Id)}?fields=webViewLink", ct).ConfigureAwait(false);
        if (!g.IsSuccessStatusCode) throw await Fail(g, ct).ConfigureAwait(false);
        using var d = Parse(await Body(g, ct).ConfigureAwait(false));
        var link = d.RootElement.TryGetProperty("webViewLink", out var l) ? l.GetString() : null;
        return string.IsNullOrEmpty(link) ? throw new CloudException(CloudErrorKind.Other, "облако не вернуло ссылку") : link;
    }

    public async Task UnpublishAsync(string remotePath, CancellationToken ct)
    {
        var e = await EntryAsync(remotePath, ct).ConfigureAwait(false);
        if (e == null) return;
        using var l = await SendAsync(HttpMethod.Get, $"{Api}/files/{Q(e.Id)}/permissions?fields={Q("permissions(id,type)")}", ct).ConfigureAwait(false);
        if (!l.IsSuccessStatusCode) throw await Fail(l, ct).ConfigureAwait(false);
        using var d = Parse(await Body(l, ct).ConfigureAwait(false));
        if (!d.RootElement.TryGetProperty("permissions", out var ps) || ps.ValueKind != JsonValueKind.Array) return;
        foreach (var p in ps.EnumerateArray().ToList())
        {
            if (!p.TryGetProperty("type", out var t) || t.GetString() != "anyone") continue;
            var pid = p.TryGetProperty("id", out var i) ? i.GetString() : null;
            if (string.IsNullOrEmpty(pid)) continue;
            using var del = await SendAsync(HttpMethod.Delete, $"{Api}/files/{Q(e.Id)}/permissions/{Q(pid)}", ct).ConfigureAwait(false);
            if (!del.IsSuccessStatusCode && del.StatusCode != System.Net.HttpStatusCode.NotFound) throw await Fail(del, ct).ConfigureAwait(false);
        }
    }

    public async Task DeleteAsync(string remotePath, CancellationToken ct)
    {
        var e = await EntryAsync(remotePath, ct).ConfigureAwait(false);
        if (e == null || e.Id == "root") return;
        using var r = await SendAsync(HttpMethod.Delete, $"{Api}/files/{Q(e.Id)}", ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode && r.StatusCode != System.Net.HttpStatusCode.NotFound) throw await Fail(r, ct).ConfigureAwait(false);
        await ForgetFoldersAsync().ConfigureAwait(false);
    }
}
