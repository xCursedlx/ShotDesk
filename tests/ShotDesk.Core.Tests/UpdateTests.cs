using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class UpdateTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_up_" + Guid.NewGuid().ToString("N"));
    public UpdateTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class Fake : HttpMessageHandler
    {
        public Dictionary<string, string> Pages = new();
        public Dictionary<string, byte[]> Files = new();
        public List<string> Requested = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.ToString();
            Requested.Add(url);
            if (Pages.TryGetValue(url, out var p)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(p) });
            if (Files.TryGetValue(url, out var f)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(f) });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    static readonly Version Cur = new(1, 2, 0);

    [Fact]
    public void Versions_are_parsed_with_v_prefix_and_compared()
    {
        Assert.True(UpdateChecker.TryParseVersion("v1.3.0", out var v));
        Assert.Equal(new Version(1, 3, 0), v);
        Assert.True(UpdateChecker.TryParseVersion("1.10.2-beta", out var b));
        Assert.Equal(new Version(1, 10, 2), b);
        Assert.False(UpdateChecker.TryParseVersion("новая", out _));
        Assert.True(new Version(1, 10, 0) > new Version(1, 9, 0));   // не сравнение строк
    }

    [Fact]
    public async Task Github_release_gives_exe_asset_and_ignores_same_or_older()
    {
        var json = """
        {"tag_name":"v1.3.0","html_url":"https://github.com/o/r/releases/tag/v1.3.0","body":"Новое",
         "assets":[{"name":"source.zip","browser_download_url":"https://x/s.zip"},{"name":"ShotDesk_Setup_1.3.0.exe","browser_download_url":"https://x/setup.exe"}]}
        """;
        var h = new Fake(); h.Pages["https://api.github.com/repos/o/r/releases/latest"] = json;
        using var http = new HttpClient(h);
        var info = await UpdateChecker.CheckAsync(http, "o/r", Cur);
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 3, 0), info!.Version);
        Assert.Equal("https://x/setup.exe", info.DownloadUrl);
        Assert.Equal("Новое", info.Notes);
        Assert.Null(await UpdateChecker.CheckAsync(http, "https://github.com/o/r", new Version(1, 3, 0)));   // такая же версия
        Assert.Null(await UpdateChecker.CheckAsync(http, "", Cur));                                            // источник не задан
    }

    [Fact]
    public async Task Manifest_link_and_local_folder_work()
    {
        var h = new Fake(); h.Pages["https://example.com/version.json"] = """{"version":"1.4.0","url":"https://example.com/s.exe","notes":"n","sha256":"AB"}""";
        using var http = new HttpClient(h);
        var m = await UpdateChecker.CheckAsync(http, "https://example.com/version.json", Cur);
        Assert.Equal("https://example.com/s.exe", m!.DownloadUrl);
        Assert.Equal("AB", m.Sha256);

        File.WriteAllText(Path.Combine(_dir, "ShotDesk_Setup_1.2.0.exe"), "a");
        File.WriteAllText(Path.Combine(_dir, "ShotDesk_Setup_1.10.0.exe"), "b");
        File.WriteAllText(Path.Combine(_dir, "ShotDesk_Setup_1.9.0.exe"), "c");
        var f = await UpdateChecker.CheckAsync(http, _dir, Cur);
        Assert.Equal(new Version(1, 10, 0), f!.Version);
        Assert.EndsWith("ShotDesk_Setup_1.10.0.exe", f.DownloadUrl);
    }

    [Fact]
    public async Task Yandex_folder_picks_newest_setup_by_file_name_and_prefers_manifest_notes()
    {
        var link = "https://disk.yandex.ru/d/abc123";
        var api = "https://cloud-api.yandex.net/v1/disk/public/resources?public_key=" + Uri.EscapeDataString(link) + "&limit=200";
        var listing = """
        {"_embedded":{"items":[
          {"name":"ShotDesk_Setup_1.2.0.exe","file":"https://dl/120"},
          {"name":"ShotDesk_Setup_1.3.1.exe","file":"https://dl/131"},
          {"name":"readme.txt","file":"https://dl/readme"}]}}
        """;
        var h = new Fake(); h.Pages[api] = listing;
        using var http = new HttpClient(h);
        var info = await UpdateChecker.CheckAsync(http, link, Cur);
        Assert.Equal(new Version(1, 3, 1), info!.Version);
        Assert.Equal("https://dl/131", info.DownloadUrl);

        h.Pages[api] = listing.Replace("""{"name":"readme.txt","file":"https://dl/readme"}""", """{"name":"version.json","file":"https://dl/vj"}""");
        h.Pages["https://dl/vj"] = """{"version":"1.3.1","url":"https://dl/131","notes":"Что нового"}""";
        var withManifest = await UpdateChecker.CheckAsync(http, link, Cur);
        Assert.Equal("Что нового", withManifest!.Notes);
    }

    sealed class HangStream : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
    sealed class HangHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new HangStream()) });
    }

    [Fact]
    public async Task Download_reports_progress_and_gives_up_when_server_stalls()
    {
        var bytes = new byte[300_000];
        new Random(1).NextBytes(bytes);
        var h = new Fake(); h.Files["https://x/s.exe"] = bytes;
        using var http = new HttpClient(h);
        var info = new UpdateInfo(new Version(1, 3, 0), "https://x/s.exe", "", Convert.ToHexString(SHA256.HashData(bytes)));
        long last = 0; long? tot = null; int calls = 0;
        var path = await UpdateDownloader.DownloadAsync(http, info, _dir, default, "", (d, t) => { last = d; tot = t; calls++; });
        Assert.Equal(bytes.Length, last);
        Assert.Equal(bytes.Length, tot);
        Assert.True(calls >= 2);
        Assert.Equal(bytes, File.ReadAllBytes(path));

        using var hang = new HttpClient(new HangHandler());
        var ex = await Assert.ThrowsAsync<TimeoutException>(() =>
            UpdateDownloader.DownloadAsync(hang, new UpdateInfo(new Version(1, 4, 0), "https://x/h.exe", "", "00"), Path.Combine(_dir, "h"), default, "", null, TimeSpan.FromMilliseconds(300)));
        Assert.Contains("остановилось", ex.Message);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_dir, "h")));    // недокачанный файл не остаётся
    }

    [Fact]
    public async Task Download_verifies_checksum_and_deletes_bad_file()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        var h = new Fake(); h.Files["https://x/s.exe"] = bytes;
        using var http = new HttpClient(h);
        var good = new UpdateInfo(new Version(1, 3, 0), "https://x/s.exe", "", Convert.ToHexString(SHA256.HashData(bytes)));
        var path = await UpdateDownloader.DownloadAsync(http, good, _dir, default, "");
        Assert.Equal(bytes, File.ReadAllBytes(path));

        var bad = good with { Sha256 = "00" };
        var failed = false;
        try { await UpdateDownloader.DownloadAsync(http, bad, _dir, default, ""); }
        catch (InvalidDataException) { failed = true; }
        Assert.True(failed);
        Assert.Empty(Directory.GetFiles(_dir, "ShotDesk_Setup_*.exe"));   // повреждённый файл не остаётся

        var local = Path.Combine(_dir, "src.exe"); File.WriteAllBytes(local, bytes);
        var copied = await UpdateDownloader.DownloadAsync(http, new UpdateInfo(new Version(1, 5, 0), local), Path.Combine(_dir, "out"));
        Assert.Equal(bytes, File.ReadAllBytes(copied));
    }
    [Fact]
    public async Task Yandex_manifest_without_url_takes_installer_from_same_folder()
    {
        var link = "https://disk.yandex.ru/d/zzz";
        var api = "https://cloud-api.yandex.net/v1/disk/public/resources?public_key=" + Uri.EscapeDataString(link) + "&limit=200";
        var h = new Fake();
        h.Pages[api] = """
        {"_embedded":{"items":[
          {"name":"ShotDesk_Setup_1.3.1.exe","file":"https://dl/131"},
          {"name":"version.json","file":"https://dl/vj"}]}}
        """;
        h.Pages["https://dl/vj"] = """{"version":"1.3.1","notes":"Описание","sha256":"CAFE"}""";
        using var http = new HttpClient(h);
        var info = await UpdateChecker.CheckAsync(http, link, Cur);
        Assert.Equal("https://dl/131", info!.DownloadUrl);
        Assert.Equal("Описание", info.Notes);
        Assert.Equal("CAFE", info.Sha256);

        // манифест забыли обновить: файл новее, сумма из чужого манифеста не применяется
        h.Pages["https://dl/vj"] = """{"version":"1.3.0","notes":"старое","sha256":"CAFE"}""";
        var stale = await UpdateChecker.CheckAsync(http, link, Cur);
        Assert.Equal(new Version(1, 3, 1), stale!.Version);
        Assert.Null(stale.Sha256);
    }

    [Fact]
    public void Embedded_update_source_is_used_only_when_user_has_none()
    {
        File.WriteAllText(Path.Combine(_dir, UpdateSources.FileName), "\uFEFF# комментарий\r\n\r\nhttps://disk.yandex.ru/d/abc\r\n");
        var s = new Settings();
        Assert.Equal("https://disk.yandex.ru/d/abc", UpdateSources.Effective(s, _dir));
        s.UpdateSource = " o/r ";
        Assert.Equal("o/r", UpdateSources.Effective(s, _dir));
        Assert.Equal("", UpdateSources.Effective(new Settings(), Path.Combine(_dir, "нет")));
    }

    [Fact]
    public void Tight_zone_is_converted_into_the_cropped_zone_frame()
    {
        var outer = new Zone(0.00, 0.40, 0.36, 0.86);
        var tight = new Zone(0.00, 0.715, 0.22, 0.815).RelativeTo(outer);
        Assert.Equal(0.0, tight.X0, 3);
        Assert.Equal((0.715 - 0.40) / 0.46, tight.Y0, 3);
        Assert.Equal(0.22 / 0.36, tight.X1, 3);
        Assert.Equal((0.815 - 0.40) / 0.46, tight.Y1, 3);
        var clipped = new Zone(0.0, 0.1, 0.5, 0.95).RelativeTo(outer);   // выходит за внешнюю зону: обрезаем
        Assert.Equal(0.0, clipped.Y0, 3);
        Assert.Equal(1.0, clipped.X1, 3);
        Assert.Equal(1.0, clipped.Y1, 3);
    }
    [Fact]
    public async Task Several_sources_take_newest_and_survive_one_failing()
    {
        var link = "https://disk.yandex.ru/d/two";
        var api = "https://cloud-api.yandex.net/v1/disk/public/resources?public_key=" + Uri.EscapeDataString(link) + "&limit=200";
        var h = new Fake();
        h.Pages[api] = """{"_embedded":{"items":[{"name":"ShotDesk_Setup_1.4.0.exe","file":"https://dl/140"}]}}""";
        h.Pages["https://api.github.com/repos/o/r/releases/latest"] =
            """{"tag_name":"v1.3.5","assets":[{"name":"ShotDesk_Setup_1.3.5.exe","browser_download_url":"https://gh/135"}]}""";
        using var http = new HttpClient(h);

        var best = await UpdateChecker.CheckAnyAsync(http, UpdateSources.Split("o/r; " + link), Cur);
        Assert.Equal(new Version(1, 4, 0), best!.Version);                    // Яндекс новее GitHub

        h.Pages.Remove(api);                                                   // Яндекс не отвечает (404): GitHub всё равно работает
        var onlyGh = await UpdateChecker.CheckAnyAsync(http, UpdateSources.Split("o/r;" + link), Cur);
        Assert.Equal(new Version(1, 3, 5), onlyGh!.Version);

        var dead = new Fake();
        using var http2 = new HttpClient(dead);
        var failed = false;
        try { await UpdateChecker.CheckAnyAsync(http2, UpdateSources.Split("o/r;" + link), Cur); }
        catch (Exception) { failed = true; }
        Assert.True(failed);                                                   // не ответил ни один: это ошибка, а не «обновлений нет»

        Assert.Null(await UpdateChecker.CheckAnyAsync(http, Array.Empty<string>(), Cur));
    }

    [Fact]
    public void Sources_are_split_by_semicolon_or_newline_and_comments_are_ignored()
    {
        Assert.Equal(new[] { "o/r", "https://disk.yandex.ru/d/x", @"D:\My Folder" },
            UpdateSources.Split("# комментарий\r\no/r;\r\n https://disk.yandex.ru/d/x ;D:\\My Folder\n"));
        File.WriteAllText(Path.Combine(_dir, UpdateSources.FileName), "o/r\r\nhttps://disk.yandex.ru/d/x\r\n");
        Assert.Equal("o/r;https://disk.yandex.ru/d/x", UpdateSources.Effective(new Settings(), _dir));
    }

    [Fact]
    public void Yandex_public_link_vs_direct_download_link()
    {
        Assert.True(UpdateChecker.IsYandexPublicLink("https://disk.yandex.ru/d/B-35LQ4nrX_vjA"));
        Assert.True(UpdateChecker.IsYandexPublicLink("https://yadi.sk/i/abc"));
        Assert.False(UpdateChecker.IsYandexPublicLink("https://downloader.disk.yandex.ru/disk/abc?token=1"));
        Assert.False(UpdateChecker.IsYandexPublicLink("https://github.com/x/y/releases/download/v1/a.exe"));
    }

    [Fact]
    public void Fallback_github_is_added_once_and_only_when_missing()
    {
        var ya = "https://disk.yandex.ru/d/x";
        Assert.Equal(new[] { ya, UpdateSources.FallbackGitHub }, UpdateSources.WithFallback(new[] { ya }));
        Assert.Equal(new[] { ya, "o/r" }, UpdateSources.WithFallback(new[] { ya, "o/r" }));
        Assert.Equal(new[] { "https://github.com/o/r", ya }, UpdateSources.WithFallback(new[] { "https://github.com/o/r", ya }));
        Assert.Empty(UpdateSources.WithFallback(Array.Empty<string>()));
    }

    [Fact]
    public async Task Download_falls_back_to_github_and_reports_both_reasons_when_both_fail()
    {
        var link = "https://disk.yandex.ru/d/fb";
        var api = "https://cloud-api.yandex.net/v1/disk/public/resources?public_key=" + Uri.EscapeDataString(link) + "&limit=200";
        var h = new Fake();
        h.Pages[api] = """{"_embedded":{"items":[{"name":"ShotDesk_Setup_1.5.1.exe","file":"https://dl/ya151"}]}}""";
        h.Pages["https://api.github.com/repos/o/r/releases/latest"] =
            """{"tag_name":"v1.5.1","assets":[{"name":"ShotDesk_Setup_1.5.1.exe","browser_download_url":"https://gh/151"}]}""";
        using var http = new HttpClient(h);
        var results = await UpdateChecker.CheckAllAsync(http, new[] { link, "o/r" }, new Version(0, 0, 0));
        Assert.Equal(2, results.Count);
        Assert.Equal(link, results[0].Source);                                   // порядок источников сохраняется

        // обе ссылки на файлы не открываются: ошибка с причиной по каждому источнику
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() =>
            UpdateDownloader.DownloadFirstAsync(http, results, new Version(1, 5, 1), _dir, default, ""));
        Assert.Contains("На Яндекс Диске не получилось", ex.Message);
        Assert.Contains("На GitHub не получилось", ex.Message);
        Assert.True(ex.Message.IndexOf("Яндекс", StringComparison.Ordinal) < ex.Message.IndexOf("GitHub", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_check_of_one_source_is_named_in_the_error()
    {
        var dead = new Fake();
        using var http = new HttpClient(dead);
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() =>
            UpdateChecker.CheckAnyAsync(http, new[] { "https://disk.yandex.ru/d/none", "o/r" }, Cur));
        Assert.Contains("На Яндекс Диске не получилось", ex.Message);
        Assert.Contains("На GitHub не получилось", ex.Message);
    }
}
