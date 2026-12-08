using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

/// <summary>Найденная новая версия. DownloadUrl может быть временной ссылкой (Яндекс Диск), поэтому перед скачиванием проверка повторяется.</summary>
public sealed record UpdateInfo(Version Version, string DownloadUrl, string Notes = "", string? Sha256 = null, string PageUrl = "", string? Signature = null);

/// <summary>Итог проверки одного источника: найденная версия (если новее) или причина сбоя. Order — позиция источника в списке (меньше — важнее).</summary>
public sealed record SourceResult(int Order, string Source, UpdateInfo? Info, Exception? Error);

/// <summary>Обновить не получилось ни из одного источника. Сообщение перечисляет причину по каждому: «На Яндекс Диске не получилось: …».</summary>
public sealed class UpdateFailedException : Exception
{
    public UpdateFailedException(IEnumerable<SourceResult> failed) : base(Compose(failed)) { }

    static string Compose(IEnumerable<SourceResult> failed) =>
        string.Join("\n", failed.OrderBy(f => f.Order).Select(f => $"{UpdateSources.Place(f.Source)} не получилось: {UpdateSources.Reason(f.Error)}"));
}

/// <summary>
/// Проверка обновлений. Источник (Settings.UpdateSource) может быть:
/// 1) репозиторий GitHub: «owner/repo» или ссылка на него (берётся последний релиз, файл *.exe из его вложений);
/// 2) публичная папка или файл Яндекс Диска (в папке ищется ShotDesk_Setup_x.y.z.exe и необязательный version.json);
/// 3) папка на компьютере или в сети с файлами ShotDesk_Setup_x.y.z.exe (например, синхронизируемая папка Яндекс Диска);
/// 4) прямая ссылка на version.json: {"version":"1.3.0","url":"...","notes":"...","sha256":"..."}.
/// </summary>
public static class UpdateChecker
{
    static readonly Regex SetupName = new(@"^ShotDesk_Setup_(\d+\.\d+\.\d+(?:\.\d+)?)\.exe$", RegexOptions.IgnoreCase);
    static readonly Regex GitHubShort = new(@"^(?:https?://github\.com/)?(?<o>[\w.-]+)/(?<r>[\w.-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase);

    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().TrimStart('v', 'V');
        var m = Regex.Match(t, @"^\d+(\.\d+){1,3}");
        return m.Success && Version.TryParse(m.Value, out version!);
    }

    /// <summary>Новая версия или null, если обновлений нет или источник не задан. Ошибки сети выбрасываются, их показывает вызывающий.</summary>
    public static async Task<UpdateInfo?> CheckAsync(HttpClient http, string? source, Version current, CancellationToken ct = default)
    {
        source = source?.Trim();
        if (string.IsNullOrEmpty(source)) return null;

        UpdateInfo? found;
        if (Directory.Exists(source)) found = FromFolder(source);
        else if (IsYandex(source)) found = await FromYandexAsync(http, source, ct);
        else if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase) && source.Contains("github.com", StringComparison.OrdinalIgnoreCase)
                 && !source.Contains("raw.githubusercontent", StringComparison.OrdinalIgnoreCase) && GitHubShort.IsMatch(source))
            found = await FromGitHubAsync(http, source, ct);
        else if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase)) found = ParseManifest(await http.GetStringAsync(source, ct), source);
        else if (GitHubShort.IsMatch(source)) found = await FromGitHubAsync(http, source, ct);
        else throw new InvalidOperationException("Не удалось понять источник обновлений. Укажите репозиторий GitHub, ссылку на папку Яндекс Диска, папку на диске или ссылку на version.json.");

        return found != null && found.Version > current ? found : null;
    }

    /// <summary>Проверка каждого источника отдельно (параллельно): результат или причина сбоя, в порядке источников.</summary>
    public static async Task<IReadOnlyList<SourceResult>> CheckAllAsync(HttpClient http, IEnumerable<string> sources, Version current, CancellationToken ct = default)
    {
        var list = sources.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
        var tasks = list.Select(async (src, i) =>
        {
            try { return new SourceResult(i, src, await CheckAsync(http, src, current, ct), null); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested) { return new SourceResult(i, src, null, ex); }
        }).ToList();
        return await Task.WhenAll(tasks);
    }

    /// <summary>
    /// Проверяет сразу несколько источников (например, Яндекс Диск и GitHub) и берёт самую новую версию.
    /// Если один источник недоступен, остальные всё равно учитываются; ошибка выбрасывается, только когда не ответил ни один,
    /// и в ней перечислены причины по каждому источнику.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAnyAsync(HttpClient http, IEnumerable<string> sources, Version current, CancellationToken ct = default)
    {
        var results = await CheckAllAsync(http, sources, current, ct);
        if (results.Count == 0) return null;
        var best = results.Where(r => r.Info != null).Select(r => r.Info!).OrderByDescending(i => i.Version).FirstOrDefault();
        if (best != null) return best;
        if (results.All(r => r.Error != null)) throw new UpdateFailedException(results);
        return null;
    }

    // ---- GitHub --------------------------------------------------------------

    public static async Task<UpdateInfo?> FromGitHubAsync(HttpClient http, string source, CancellationToken ct)
    {
        var m = GitHubShort.Match(source);
        var url = $"https://api.github.com/repos/{m.Groups["o"].Value}/{m.Groups["r"].Value}/releases/latest";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd("ShotDesk-updater");
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var resp = await http.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) throw new InvalidOperationException("релиз не найден (или репозиторий закрытый)");
        resp.EnsureSuccessStatusCode();
        var info = ParseGitHubRelease(await resp.Content.ReadAsStringAsync(ct), out var manifestUrl);
        // К релизу прикладывается version.json: контрольная сумма и подпись установщика.
        if (info != null && manifestUrl != null)
        {
            try
            {
                if (ParseManifest(await http.GetStringAsync(manifestUrl, ct), "", requireUrl: false) is { } man && man.Version == info.Version)
                    info = info with { Sha256 = man.Sha256, Signature = man.Signature };
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLog.Write("version.json релиза не прочитан: " + ex.Message);   // без суммы установка будет отклонена
            }
        }
        return info;
    }

    public static UpdateInfo? ParseGitHubRelease(string json) => ParseGitHubRelease(json, out _);

    public static UpdateInfo? ParseGitHubRelease(string json, out string? manifestUrl)
    {
        manifestUrl = null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!TryParseVersion(root.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null, out var v)) return null;
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : "";
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        string? asset = null;
        bool setupFound = false;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                if (name.Equals("version.json", StringComparison.OrdinalIgnoreCase))
                    manifestUrl = a.TryGetProperty("browser_download_url", out var mu) ? mu.GetString() : null;
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (setupFound) continue;
                asset = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                if (name.Contains("Setup", StringComparison.OrdinalIgnoreCase)) setupFound = true;
            }
        return new UpdateInfo(v, asset ?? page, notes, null, page);
    }

    // ---- version.json ----------------------------------------------------------

    public static UpdateInfo? ParseManifest(string json, string pageUrl = "", bool requireUrl = true)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? Str(string n) => r.TryGetProperty(n, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        if (!TryParseVersion(Str("version"), out var v)) return null;
        var url = Str("url") ?? "";
        if (url.Length == 0 && requireUrl) return null;
        return new UpdateInfo(v, url, Str("notes") ?? "", Str("sha256"), pageUrl, Str("signature"));
    }

    // ---- папка на диске ---------------------------------------------------------

    public static UpdateInfo? FromFolder(string folder)
    {
        UpdateInfo? best = null;
        foreach (var f in Directory.EnumerateFiles(folder, "ShotDesk_Setup_*.exe"))
        {
            var m = SetupName.Match(Path.GetFileName(f));
            if (!m.Success || !Version.TryParse(m.Groups[1].Value, out var v)) continue;
            if (best == null || v > best.Version) best = new UpdateInfo(v, f, ReadNotes(folder), null, folder);
        }
        // version.json рядом (если он про ту же версию) даёт сумму и подпись: тогда они проверяются.
        if (best != null)
            try
            {
                var p = Path.Combine(folder, "version.json");
                if (File.Exists(p) && ParseManifest(File.ReadAllText(p), "", requireUrl: false) is { } man && man.Version == best.Version)
                    best = best with { Sha256 = man.Sha256, Signature = man.Signature };
            }
            catch { /* необязательный файл */ }
        return best;
    }

    static string ReadNotes(string folder)
    {
        try
        {
            var p = Path.Combine(folder, "version.json");
            if (!File.Exists(p)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            return doc.RootElement.TryGetProperty("notes", out var n) ? n.GetString() ?? "" : "";
        }
        catch { return ""; }
    }

    // ---- Яндекс Диск ------------------------------------------------------------

    public static bool IsYandex(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) &&
        (u.Host.Equals("yadi.sk", StringComparison.OrdinalIgnoreCase) || u.Host.Contains("disk.yandex.", StringComparison.OrdinalIgnoreCase) || u.Host.Contains("disk.360.yandex.", StringComparison.OrdinalIgnoreCase));

    /// <summary>Публичная ссылка на файл или папку (disk.yandex.ru/d/..., /i/..., yadi.sk), а не временная прямая ссылка downloader.disk.yandex.*.</summary>
    public static bool IsYandexPublicLink(string s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && IsYandex(s) && !u.Host.StartsWith("downloader.", StringComparison.OrdinalIgnoreCase)
        && (u.Host.Equals("yadi.sk", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.StartsWith("/d/") || u.AbsolutePath.StartsWith("/i/"));

    const string YaApi = "https://cloud-api.yandex.net/v1/disk/public/resources";

    static async Task<UpdateInfo?> FromYandexAsync(HttpClient http, string link, CancellationToken ct)
    {
        var json = await http.GetStringAsync($"{YaApi}?public_key={Uri.EscapeDataString(link)}&limit=200", ct);
        var byName = ParseYandexListing(json, out var manifestUrl);
        // Рядом может лежать version.json: описание изменений и контрольная сумма. Ссылку на файл он может не содержать:
        // на Яндекс Диске её заранее не знаешь, тогда берём файл установщика из этой же папки.
        if (manifestUrl != null && ParseManifest(await http.GetStringAsync(manifestUrl, ct), "", requireUrl: false) is { } man)
            return MergeYandex(man, byName);
        return byName;
    }

    /// <summary>Объединяет version.json (описание, сумма) с файлом установщика из той же папки Яндекс Диска.</summary>
    public static UpdateInfo? MergeYandex(UpdateInfo manifest, UpdateInfo? byName)
    {
        if (manifest.DownloadUrl.Length > 0) return manifest;                       // в манифесте есть своя ссылка
        if (byName == null) return null;                                              // описание есть, а файла нет
        if (byName.Version > manifest.Version) return byName;                         // файл новее манифеста: манифест забыли обновить
        return byName with { Notes = manifest.Notes, Sha256 = manifest.Version == byName.Version ? manifest.Sha256 : null, Signature = manifest.Version == byName.Version ? manifest.Signature : null };
    }

    /// <summary>
    /// Разбор ответа API Яндекс Диска. Возвращает самый новый ShotDesk_Setup_x.y.z.exe по имени файла
    /// и, если есть, временную ссылку на version.json.
    /// </summary>
    public static UpdateInfo? ParseYandexListing(string json, out string? manifestUrl)
    {
        manifestUrl = null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var items = new List<JsonElement>();
        if (root.TryGetProperty("_embedded", out var emb) && emb.TryGetProperty("items", out var arr)) items.AddRange(arr.EnumerateArray());
        else items.Add(root);   // ссылка на один файл
        UpdateInfo? best = null;
        foreach (var it in items)
        {
            var name = it.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var file = it.TryGetProperty("file", out var f) ? f.GetString() : null;
            if (file == null) continue;
            if (name.Equals("version.json", StringComparison.OrdinalIgnoreCase)) { manifestUrl = file; continue; }
            var m = SetupName.Match(name);
            if (m.Success && Version.TryParse(m.Groups[1].Value, out var v) && (best == null || v > best.Version))
                best = new UpdateInfo(v, file, "", null, "");
        }
        return best;
    }
}

/// <summary>Откуда программа берёт обновления: настройка пользователя, а если она пуста, адрес, зашитый в установщик (update-source.txt рядом с программой).</summary>
public static class UpdateSources
{
    public const string FileName = "update-source.txt";

    /// <summary>Публичные релизы на GitHub: запасной источник, если основной (Яндекс Диск) не ответил или файл не скачался.</summary>
    public const string FallbackGitHub = "xCursedlx/shotdesk-releases";

    /// <summary>Список источников с запасным GitHub в конце (если GitHub в списке уже есть, ничего не добавляется).</summary>
    public static IReadOnlyList<string> WithFallback(IEnumerable<string> sources)
    {
        var list = sources.ToList();
        bool hasGitHub = list.Any(x => Place(x) == "На GitHub");
        if (!hasGitHub && list.Count > 0) list.Add(FallbackGitHub);
        return list;
    }

    /// <summary>«На Яндекс Диске», «На GitHub» или «В источнике …»: для сообщений об ошибке.</summary>
    public static string Place(string source)
    {
        if (UpdateChecker.IsYandex(source)) return "На Яндекс Диске";
        if (!Directory.Exists(source) && (source.Contains("github.com", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(source, @"^[\w.-]+/[\w.-]+$"))
            && !source.Contains("raw.githubusercontent", StringComparison.OrdinalIgnoreCase)) return "На GitHub";
        return $"В источнике «{source}»";
    }

    /// <summary>Причина сбоя человеческим языком.</summary>
    public static string Reason(Exception? ex)
    {
        switch (ex)
        {
            case null: return "причина неизвестна";
            case UpdateFailedException u: return u.Message;
            case TaskCanceledException or TimeoutException: return "сервер не ответил вовремя";
            case HttpRequestException h when h.StatusCode is { } code: return $"сервер ответил ошибкой {(int)code} ({code})";
            case HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException: return "нет связи с сервером (проверьте интернет)";
            case HttpRequestException: return "нет связи с сервером";
            default:
                var m = ex.Message.Trim();
                return m.Length == 0 ? ex.GetType().Name : char.ToLowerInvariant(m[0]) + m[1..].TrimEnd('.');
        }
    }

    /// <summary>Источников может быть несколько: через «;» или с новой строки.</summary>
    public static IReadOnlyList<string> Split(string? text) =>
        (text ?? "").Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.Trim('\uFEFF', ' '))
            .Where(t => t.Length > 0 && !t.StartsWith('#')).ToList();

    /// <summary>Источники одной строкой через «;»: настройка пользователя, а если она пуста, файл update-source.txt рядом с программой.</summary>
    public static string Effective(Settings s, string? baseDir = null)
    {
        if (!string.IsNullOrWhiteSpace(s.UpdateSource)) return string.Join(";", Split(s.UpdateSource));
        try
        {
            var p = Path.Combine(baseDir ?? AppContext.BaseDirectory, FileName);
            if (!File.Exists(p)) return "";
            return string.Join(";", Split(File.ReadAllText(p)));
        }
        catch { return ""; }
    }
}

/// <summary>Скачивание установщика с проверкой контрольной суммы (если она известна).</summary>
public static class UpdateDownloader
{
    /// <summary>
    /// Качает версию <paramref name="version"/> из первого источника, где это получилось: сначала основной (Яндекс Диск), затем запасные (GitHub).
    /// Если не вышло нигде, выбрасывает UpdateFailedException с причиной по каждому источнику.
    /// </summary>
    public static async Task<(string File, UpdateInfo Info)> DownloadFirstAsync(
        HttpClient http, IReadOnlyList<SourceResult> results, Version version, string folder, CancellationToken ct = default, string? publicKey = null,
        Action<long, long?>? progress = null)
    {
        var failed = new List<SourceResult>(results.Where(r => r.Error != null));
        foreach (var r in results.Where(r => r.Error == null).OrderBy(r => r.Order))
        {
            if (r.Info == null || r.Info.Version != version)
            {
                var have = r.Info == null ? "версии " + version + " там нет" : $"там лежит версия {r.Info.Version}, а нужна {version}";
                failed.Add(r with { Error = new InvalidOperationException(have) });
                continue;
            }
            try { return (await DownloadAsync(http, r.Info, folder, ct, publicKey, progress), r.Info); }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                AppLog.Write($"Скачивание из «{r.Source}» не удалось: {ex.Message}");
                failed.Add(r with { Error = ex });
            }
        }
        throw new UpdateFailedException(failed);
    }

    /// <summary>Сколько можно ждать данных от сервера, прежде чем считать скачивание зависшим.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(45);

    /// <param name="progress">Сколько байт скачано и сколько всего (если сервер сообщил размер); вызывается из потока скачивания.</param>
    /// <param name="stall">Через сколько без данных скачивание считается зависшим (по умолчанию StallTimeout).</param>
    public static async Task<string> DownloadAsync(HttpClient http, UpdateInfo info, string folder, CancellationToken ct = default, string? publicKey = null,
        Action<long, long?>? progress = null, TimeSpan? stall = null)
    {
        publicKey ??= UpdateTrust.PublicKey;
        Directory.CreateDirectory(folder);
        // Остатки прошлых попыток убираем (запущенный установщик занят, его пропускаем) и качаем под новым именем:
        // так занятый или проверяемый антивирусом старый файл не мешает.
        foreach (var old in Directory.EnumerateFiles(folder, "ShotDesk_Setup_*.exe"))
            try { File.Delete(old); } catch { }
        var target = Path.Combine(folder, $"ShotDesk_Setup_{info.Version}_{Guid.NewGuid().ToString("N")[..6]}.exe");

        var url = info.DownloadUrl;
        if (UpdateChecker.IsYandexPublicLink(url))   // публичная ссылка на файл: получаем прямую (временная прямая ссылка качается как есть)
        {
            using var doc = JsonDocument.Parse(await http.GetStringAsync(
                $"https://cloud-api.yandex.net/v1/disk/public/resources/download?public_key={Uri.EscapeDataString(url)}", ct));
            url = doc.RootElement.GetProperty("href").GetString() ?? url;
        }

        try
        {
            if (File.Exists(url)) File.Copy(url, target, true);          // папка на диске или в сети
            else
            {
                using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(target);
                // Копируем сами, а не CopyToAsync: без данных дольше stall считаем скачивание зависшим (иначе страница висела бы вечно), и видно ход скачивания.
                var limit = stall ?? StallTimeout;
                long? total = resp.Content.Headers.ContentLength;
                var buf = new byte[81920];
                long done = 0;
                while (true)
                {
                    int n;
                    using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        cts.CancelAfter(limit);
                        try { n = await src.ReadAsync(buf, cts.Token); }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        { throw new TimeoutException($"Скачивание остановилось: сервер не присылает данные уже {limit.TotalSeconds:0} с."); }
                    }
                    if (n == 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    progress?.Invoke(done, total);
                }
            }
        }
        catch
        {
            try { File.Delete(target); } catch { }   // обрыв связи: недокачанный файл не оставляем
            throw;
        }

        // Правило: из сети установщик принимается только с контрольной суммой и (если в программу зашит ключ) верной подписью.
        // Файл из папки на компьютере или в сети без суммы разрешён: источник выбрал сам пользователь.
        bool local = File.Exists(info.DownloadUrl);
        string actual;
        await using (var fs = File.OpenRead(target))   // файл закрываем до удаления: Windows не удаляет открытый
            actual = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
        void Reject(string why)
        {
            try { File.Delete(target); } catch { }
            throw new InvalidDataException(why);
        }
        if (string.IsNullOrWhiteSpace(info.Sha256))
        {
            if (!local) Reject("Источник обновления не сообщил контрольную сумму установщика, поэтому проверить файл нельзя. Установка отменена.");
        }
        else if (!actual.Equals(info.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
            Reject("Контрольная сумма скачанного файла не совпала: файл повреждён или подменён. Установка отменена.");

        if (!string.IsNullOrEmpty(publicKey))
        {
            if (string.IsNullOrWhiteSpace(info.Signature))
            {
                if (!local) Reject("Обновление не подписано автором. Установка отменена.");
            }
            else if (!UpdateVerifier.Verify(publicKey, info.Version, actual, info.Signature))
                Reject("Подпись обновления не подошла: файл мог быть подменён. Установка отменена.");
        }
        return target;
    }
}
