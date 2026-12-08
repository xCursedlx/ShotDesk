using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Яндекс Диск через REST API. Токен берёт у CloudSession перед каждым запросом.</summary>
public sealed class YandexDiskProvider : ICloudProvider
{
    const string Api = "https://cloud-api.yandex.net/v1/disk";
    readonly HttpClient _http;
    readonly Func<CancellationToken, Task<string>> _token;

    public YandexDiskProvider(HttpClient http, Func<CancellationToken, Task<string>> accessToken)
    { _http = http; _token = accessToken; }

    /// <summary>Паузы между проверками файла после загрузки, пока он не появился на Диске (тесты ставят пустой список).</summary>
    public TimeSpan[] VerifyDelays { get; set; } = { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) };

    public string Name => "Яндекс Диск";

    static string Q(string s) => Uri.EscapeDataString(s);
    public static string Norm(string p)
    {
        p = (p ?? "").Replace('\\', '/').Trim();
        if (!p.StartsWith("/")) p = "/" + p;
        while (p.Contains("//")) p = p.Replace("//", "/");
        if (p.Length > 1) p = p.TrimEnd('/');
        return "disk:" + p;
    }

    async Task<HttpResponseMessage> SendAsync(HttpMethod m, string url, CancellationToken ct, bool auth = true)
    {
        var req = new HttpRequestMessage(m, url);
        if (auth) req.Headers.Authorization = new AuthenticationHeaderValue("OAuth", await _token(ct).ConfigureAwait(false));
        try { return await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new CloudException(CloudErrorKind.Network, "таймаут", null, ex); }
    }

    static async Task<string> Body(HttpResponseMessage r, CancellationToken ct)
    { try { return await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false); } catch (HttpRequestException) { return ""; } }

    /// <summary>Превращает неуспешный ответ в CloudException.</summary>
    static async Task<CloudException> Fail(HttpResponseMessage r, CancellationToken ct)
    {
        var body = await Body(r, ct).ConfigureAwait(false);
        string desc = "";
        try { using var d = JsonDocument.Parse(body); if (d.RootElement.TryGetProperty("message", out var m)) desc = m.GetString() ?? ""; } catch (JsonException) { }
        var code = (int)r.StatusCode;
        var kind = code switch
        {
            401 => CloudErrorKind.NotSignedIn,
            403 => CloudErrorKind.Forbidden,
            404 => CloudErrorKind.NotFound,
            409 => CloudErrorKind.Conflict,
            413 => CloudErrorKind.TooLarge,
            423 => CloudErrorKind.Locked,
            429 => CloudErrorKind.RateLimited,
            507 => CloudErrorKind.NoSpace,
            >= 500 => CloudErrorKind.Server,
            _ => CloudErrorKind.Other,
        };
        return new CloudException(kind, kind == CloudErrorKind.Other ? $"HTTP {code} {desc}".Trim() : null, code);
    }

    public async Task<CloudAccount> GetAccountAsync(CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, Api + "/?fields=total_space,used_space,user.login", ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        try
        {
            using var d = JsonDocument.Parse(await Body(r, ct).ConfigureAwait(false));
            var root = d.RootElement;
            var login = root.TryGetProperty("user", out var u) && u.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "";
            long total = root.TryGetProperty("total_space", out var t) ? t.GetInt64() : 0;
            long used = root.TryGetProperty("used_space", out var us) ? us.GetInt64() : 0;
            return new CloudAccount(login, total, used);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new CloudException(CloudErrorKind.Other, "непонятный ответ диска", null, ex); }
    }

    public async Task EnsureFolderAsync(string remoteDir, CancellationToken ct)
    {
        var parts = Norm(remoteDir).Substring("disk:".Length).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var cur = "";
        foreach (var p in parts)
        {
            cur += "/" + p;
            using var r = await SendAsync(HttpMethod.Put, Api + "/resources?path=" + Q("disk:" + cur), ct).ConfigureAwait(false);
            if (r.IsSuccessStatusCode || r.StatusCode == HttpStatusCode.Conflict) continue;   // 409 — уже есть
            throw await Fail(r, ct).ConfigureAwait(false);
        }
    }

    public async Task<CloudFileInfo?> GetInfoAsync(string remotePath, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Get, Api + "/resources?path=" + Q(Norm(remotePath)) + "&fields=name,size,md5,public_url,type", ct).ConfigureAwait(false);
        if (r.StatusCode == HttpStatusCode.NotFound) return null;
        if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        try
        {
            using var d = JsonDocument.Parse(await Body(r, ct).ConfigureAwait(false));
            var e = d.RootElement;
            bool dir = e.TryGetProperty("type", out var ty) && ty.GetString() == "dir";
            long size = e.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
            string? md5 = e.TryGetProperty("md5", out var m) ? m.GetString() : null;
            string? pub = e.TryGetProperty("public_url", out var pu) ? pu.GetString() : null;
            return new CloudFileInfo(remotePath, dir, size, md5, pub);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new CloudException(CloudErrorKind.Other, "непонятный ответ диска", null, ex); }
    }

    public async Task UploadFileAsync(string localPath, string remotePath, CancellationToken ct, Action<long>? onBytes = null)
    {
        var fi = new FileInfo(localPath);
        if (!fi.Exists) throw new CloudException(CloudErrorKind.NotFound, "локальный файл " + Path.GetFileName(localPath));
        var path = Norm(remotePath);

        // не перезаписываем: если уже есть — конфликт (вызывающий решит, это тот же файл или нет)
        using (var r0 = await SendAsync(HttpMethod.Get, Api + "/resources/upload?path=" + Q(path) + "&overwrite=false", ct).ConfigureAwait(false))
        {
            if (!r0.IsSuccessStatusCode) throw await Fail(r0, ct).ConfigureAwait(false);
            string href;
            try { using var d = JsonDocument.Parse(await Body(r0, ct).ConfigureAwait(false)); href = d.RootElement.GetProperty("href").GetString() ?? ""; }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException) { throw new CloudException(CloudErrorKind.Other, "нет адреса загрузки", null, ex); }

            bool ok = false;
            try
            {
                using var put = new HttpRequestMessage(HttpMethod.Put, href) { Content = new ProgressFileContent(localPath, fi.Length, onBytes) };
                using var pr = await _http.SendAsync(put, ct).ConfigureAwait(false);
                if (!pr.IsSuccessStatusCode) throw await Fail(pr, ct).ConfigureAwait(false);
                ok = true;
            }
            catch (HttpRequestException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
            catch (IOException ex) { throw new CloudException(CloudErrorKind.Network, ex.Message, null, ex); }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new CloudException(CloudErrorKind.Network, "таймаут", null, ex); }
            finally
            {
                if (!ok) await TryDeletePartialAsync(path).ConfigureAwait(false);
            }
        }

        // проверка: файл в облаке есть, размер (и md5, если облако его вернуло) совпадает.
        // Яндекс может ответить «принято» (202), а файл появится на Диске чуть позже: ждём, а не удаляем.
        // Ошибка связи на проверке файл не трогает: следующий проход увидит его по имени и размеру.
        CloudFileInfo? info = null;
        for (int i = 0; ; i++)
        {
            info = await GetInfoAsync(remotePath, ct).ConfigureAwait(false);
            if (info != null || i >= VerifyDelays.Length) break;
            await Task.Delay(VerifyDelays[i], ct).ConfigureAwait(false);
        }
        if (info == null) throw new CloudException(CloudErrorKind.Network, "файл пока не появился в облаке, проверю при повторе");
        if (info.Size != fi.Length || !FileHash.SameOrUnknown(info.Md5, localPath))
        {
            await TryDeletePartialAsync(path).ConfigureAwait(false);
            throw new CloudException(CloudErrorKind.Network, "файл загрузился не полностью, будет повтор");
        }
    }

    /// <summary>Убирает недогруженный файл, ошибки удаления не маскируют исходную.</summary>
    async Task TryDeletePartialAsync(string normPath)
    {
        try
        {
            using var r = await SendAsync(HttpMethod.Delete, Api + "/resources?path=" + Q(normPath) + "&permanently=true", CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is CloudException or HttpRequestException)
        { AppLog.Write("Облако: недогруженный файл не удалён: " + ex.Message); }
    }

    public async Task<string> PublishAsync(string remotePath, CancellationToken ct)
    {
        var path = Norm(remotePath);
        using (var r = await SendAsync(HttpMethod.Put, Api + "/resources/publish?path=" + Q(path), ct).ConfigureAwait(false))
            if (!r.IsSuccessStatusCode) throw await Fail(r, ct).ConfigureAwait(false);
        var info = await GetInfoAsync(remotePath, ct).ConfigureAwait(false);
        if (string.IsNullOrEmpty(info?.PublicUrl)) throw new CloudException(CloudErrorKind.Other, "облако не вернуло ссылку");
        return info!.PublicUrl!;
    }

    public async Task UnpublishAsync(string remotePath, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Put, Api + "/resources/unpublish?path=" + Q(Norm(remotePath)), ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode && r.StatusCode != HttpStatusCode.NotFound) throw await Fail(r, ct).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string remotePath, CancellationToken ct)
    {
        using var r = await SendAsync(HttpMethod.Delete, Api + "/resources?path=" + Q(Norm(remotePath)) + "&permanently=true", ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode && r.StatusCode != HttpStatusCode.NotFound) throw await Fail(r, ct).ConfigureAwait(false);
    }
}

/// <summary>Содержимое запроса из файла с отчётом о переданных байтах.</summary>
sealed class ProgressFileContent : HttpContent
{
    readonly string _path; readonly long _len; readonly Action<long>? _on;
    public ProgressFileContent(string path, long len, Action<long>? on) { _path = path; _len = len; _on = on; }
    protected override async Task SerializeToStreamAsync(Stream stream, System.Net.TransportContext? context)
    {
        await using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var buf = new byte[81920]; int n;
        while ((n = await fs.ReadAsync(buf.AsMemory()).ConfigureAwait(false)) > 0)
        {
            await stream.WriteAsync(buf.AsMemory(0, n)).ConfigureAwait(false);
            _on?.Invoke(n);
        }
    }
    protected override bool TryComputeLength(out long length) { length = _len; return true; }
}

/// <summary>Пошаговая проверка подключения с понятным итогом.</summary>
public static class CloudCheck
{
    public sealed record Result(bool Ok, string Text);

    public static async Task<Result> RunAsync(ICloudProvider cloud, string rootFolder, Func<DateTime>? clock = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var acc = await cloud.GetAccountAsync(ct).ConfigureAwait(false);
            await cloud.EnsureFolderAsync(rootFolder, ct).ConfigureAwait(false);

            // боевой тест: маленький файл туда и обратно
            var tmp = Path.Combine(Path.GetTempPath(), "shotdesk-check-" + Guid.NewGuid().ToString("N") + ".txt");
            var remote = rootFolder.TrimEnd('/') + "/.shotdesk-check-" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".txt";
            File.WriteAllText(tmp, "ShotDesk check");
            try
            {
                await cloud.UploadFileAsync(tmp, remote, ct).ConfigureAwait(false);
                await cloud.DeleteAsync(remote, ct).ConfigureAwait(false);
            }
            finally { try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }

            sw.Stop();
            return new Result(true, $"✓ Всё работает: {cloud.Name}, аккаунт {acc.Login}, {(rootFolder.Trim('/').Length == 0 ? "корень Диска" : "папка " + rootFolder.Trim('/'))}, свободно {CloudMessages.Bytes(acc.FreeBytes)}, тест {sw.Elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture).Replace('.', ',')} с");
        }
        catch (CloudException ex) { return new Result(false, "✗ " + ex.Message); }
        catch (OperationCanceledException) { return new Result(false, "✗ Проверка прервана."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return new Result(false, "✗ Не удалось подготовить тестовый файл: " + ex.Message); }
    }
}
