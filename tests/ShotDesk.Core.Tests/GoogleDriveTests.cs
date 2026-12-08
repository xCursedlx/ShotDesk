using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class GoogleDriveTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-gdrive-" + Guid.NewGuid().ToString("N"));
    public GoogleDriveTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class XorProtector : ITokenProtector
    {
        public byte[] Protect(byte[] d) => d.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] d) => Protect(d);
    }

    /// <summary>Игрушечный Google Drive в памяти: папки, файлы, права «по ссылке», возобновляемая загрузка.</summary>
    sealed class FakeDrive : HttpMessageHandler
    {
        public sealed class Item
        {
            public string Id = "", Name = "", Parent = "", Mime = ""; public long Size; public string Md5 = ""; public bool Shared; public bool Trashed;
            public bool IsDir => Mime == "application/vnd.google-apps.folder";
        }
        public readonly List<Item> Items = new();
        public readonly List<string> Calls = new();
        public readonly List<string> Queries = new();
        public Func<HttpRequestMessage, HttpResponseMessage?>? Override;
        public long WrongSizeBy;                       // сколько байт «потерять» при загрузке
        public int NotFoundOnSessionStart;             // сколько раз ответить 404 на начало загрузки
        public long? QuotaLimit = 15L * 1024 * 1024 * 1024; public long QuotaUsage = 1000;
        int _seq; readonly Dictionary<string, (string Name, string Parent, string Mime)> _sessions = new();

        static HttpResponseMessage Js(HttpStatusCode c, object o) => new(c) { Content = new StringContent(JsonSerializer.Serialize(o), Encoding.UTF8, "application/json") };
        string NewId() => "id" + (++_seq);
        public Item Folder(string name, string parent = "root") { var i = new Item { Id = NewId(), Name = name, Parent = parent, Mime = "application/vnd.google-apps.folder" }; Items.Add(i); return i; }

        object Dto(Item i) => new Dictionary<string, object?>
        {
            ["id"] = i.Id, ["name"] = i.Name, ["mimeType"] = i.Mime,
            ["size"] = i.IsDir ? null : i.Size.ToString(), ["md5Checksum"] = i.IsDir ? null : i.Md5,
            ["webViewLink"] = (i.IsDir ? "https://drive.google.com/drive/folders/" : "https://drive.google.com/file/d/") + i.Id,
            ["permissions"] = i.Shared ? new[] { new { type = "user", role = "owner" }, new { type = "anyone", role = "reader" } } : new[] { new { type = "user", role = "owner" } },
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var url = r.RequestUri!.ToString();
            Calls.Add(r.Method + " " + url);
            if (Override?.Invoke(r) is { } o) return Task.FromResult(o);
            if (r.Headers.Authorization?.Scheme != "Bearer" && !url.StartsWith("https://upload.test/")) return Task.FromResult(Js(HttpStatusCode.Unauthorized, new { error = new { message = "no auth" } }));
            var path = r.RequestUri.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(r.RequestUri.Query);

            if (r.RequestUri.Host == "upload.test" && r.Method == HttpMethod.Put)
            {
                var sid = path.Substring("/session/".Length);
                var bytes = r.Content!.ReadAsByteArrayAsync().Result;
                var s = _sessions[sid];
                var it = new Item { Id = NewId(), Name = s.Name, Parent = s.Parent, Mime = s.Mime, Size = bytes.Length - WrongSizeBy, Md5 = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant() };
                Items.Add(it);
                return Task.FromResult(Js(HttpStatusCode.OK, new { id = it.Id, size = it.Size.ToString(), md5Checksum = it.Md5 }));
            }
            if (path == "/upload/drive/v3/files" && r.Method == HttpMethod.Post)
            {
                if (NotFoundOnSessionStart > 0) { NotFoundOnSessionStart--; return Task.FromResult(Js(HttpStatusCode.NotFound, new { error = new { code = 404, message = "File not found" } })); }
                using var d = JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result);
                var sid = "s" + (++_seq);
                _sessions[sid] = (d.RootElement.GetProperty("name").GetString()!, d.RootElement.GetProperty("parents")[0].GetString()!, d.RootElement.GetProperty("mimeType").GetString()!);
                var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                resp.Headers.Location = new Uri("https://upload.test/session/" + sid);
                return Task.FromResult(resp);
            }
            if (path == "/drive/v3/about")
                return Task.FromResult(Js(HttpStatusCode.OK, new { user = new { emailAddress = "me@gmail.com", displayName = "Me" }, storageQuota = QuotaLimit == null ? (object)new { usage = QuotaUsage.ToString() } : new { limit = QuotaLimit.Value.ToString(), usage = QuotaUsage.ToString() } }));
            if (path == "/drive/v3/files" && r.Method == HttpMethod.Get)
            {
                var q = query["q"]!; Queries.Add(q);
                var m = Regex.Match(q, @"^name = '((?:\\.|[^'\\])*)' and '([^']+)' in parents and trashed = false(?: and mimeType = '([^']+)')?$");
                Assert.True(m.Success, "неожиданный запрос: " + q);
                var name = Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1");
                var hits = Items.Where(i => !i.Trashed && i.Name == name && i.Parent == m.Groups[2].Value && (!m.Groups[3].Success || i.Mime == m.Groups[3].Value)).Select(Dto).ToList();
                return Task.FromResult(Js(HttpStatusCode.OK, new { files = hits }));
            }
            if (path == "/drive/v3/files" && r.Method == HttpMethod.Post)
            {
                using var d = JsonDocument.Parse(r.Content!.ReadAsStringAsync().Result);
                var it = new Item { Id = NewId(), Name = d.RootElement.GetProperty("name").GetString()!, Parent = d.RootElement.GetProperty("parents")[0].GetString()!, Mime = d.RootElement.GetProperty("mimeType").GetString()! };
                Items.Add(it);
                return Task.FromResult(Js(HttpStatusCode.OK, new { id = it.Id }));
            }
            var pm = Regex.Match(path, @"^/drive/v3/files/([^/]+)(/permissions(?:/([^/]+))?)?$");
            if (pm.Success)
            {
                var it = Items.FirstOrDefault(i => i.Id == pm.Groups[1].Value);
                if (it == null) return Task.FromResult(Js(HttpStatusCode.NotFound, new { error = new { code = 404, message = "not found" } }));
                if (pm.Groups[2].Success)
                {
                    if (r.Method == HttpMethod.Post) { it.Shared = true; return Task.FromResult(Js(HttpStatusCode.OK, new { id = "anyoneWithLink" })); }
                    if (r.Method == HttpMethod.Get) return Task.FromResult(Js(HttpStatusCode.OK, new { permissions = it.Shared ? new[] { new { id = "ownerId", type = "user" }, new { id = "anyoneWithLink", type = "anyone" } } : new[] { new { id = "ownerId", type = "user" } } }));
                    if (r.Method == HttpMethod.Delete) { Assert.Equal("anyoneWithLink", pm.Groups[3].Value); it.Shared = false; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
                }
                else
                {
                    if (r.Method == HttpMethod.Get) return Task.FromResult(Js(HttpStatusCode.OK, new { webViewLink = ((Dictionary<string, object?>)Dto(it))["webViewLink"], trashed = it.Trashed }));
                    if (r.Method == HttpMethod.Delete) { Items.RemoveAll(i => i.Id == it.Id || i.Parent == it.Id); return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)); }
                }
            }
            return Task.FromResult(Js(HttpStatusCode.BadRequest, new { error = new { code = 400, message = "не смоделировано: " + r.Method + " " + url } }));
        }
    }

    (GoogleDriveProvider P, FakeDrive D) Make(Func<DateTime>? now = null)
    {
        var d = new FakeDrive();
        return (new GoogleDriveProvider(new HttpClient(d), _ => Task.FromResult("TOKEN"), now), d);
    }

    string Local(string name, int size = 2048, byte fill = 7)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllBytes(p, Enumerable.Repeat(fill, size).ToArray());
        return p;
    }

    [Fact]
    public async Task EnsureFolder_creates_chain_once_and_reuses_it()
    {
        var (p, d) = Make();
        await p.EnsureFolderAsync("/EMS/30.11 - 06.12/Таблетки", default);
        Assert.Equal(3, d.Items.Count(i => i.IsDir));
        var before = d.Items.Count;
        await p.EnsureFolderAsync("/EMS/30.11 - 06.12/Таблетки", default);
        await p.EnsureFolderAsync("EMS\\30.11 - 06.12", default);
        Assert.Equal(before, d.Items.Count);
    }

    [Fact]
    public async Task Parallel_uploads_into_new_folder_make_one_folder()
    {
        var (p, d) = Make();
        var files = Enumerable.Range(0, 6).Select(i => Local($"f{i}.png", 100 + i, (byte)i)).ToList();
        await Task.WhenAll(files.Select((f, i) => p.UploadFileAsync(f, $"/EMS/Прогулы 04.12 16:26-16:35/{i}.png", default)));
        Assert.Equal(2, d.Items.Count(i => i.IsDir));
        Assert.Equal(6, d.Items.Count(i => !i.IsDir));
    }

    [Fact]
    public async Task Existing_unrelated_folder_with_same_name_in_another_parent_is_not_reused()
    {
        var (p, d) = Make();
        var other = d.Folder("EMS");
        d.Folder("Прогулы", other.Id);
        await p.EnsureFolderAsync("/Другая/Прогулы", default);
        Assert.Equal(4, d.Items.Count(i => i.IsDir));
    }

    [Fact]
    public async Task Upload_puts_file_in_right_folder_and_checks_size_and_md5()
    {
        var (p, d) = Make();
        var f = Local("a.png", 5000);
        var progress = 0L;
        await p.UploadFileAsync(f, "/EMS/Дежурство 04.12/a.png", default, n => progress += n);
        var item = d.Items.Single(i => !i.IsDir);
        Assert.Equal("a.png", item.Name); Assert.Equal(5000, item.Size); Assert.Equal("image/png", item.Mime);
        Assert.Equal(item.Parent, d.Items.Single(i => i.Name == "Дежурство 04.12").Id);
        Assert.Equal(5000, progress);
        var info = await p.GetInfoAsync("/EMS/Дежурство 04.12/a.png", default);
        Assert.NotNull(info); Assert.False(info!.IsDirectory); Assert.Equal(5000, info.Size); Assert.Equal(FileHash.Md5(f), info.Md5); Assert.Null(info.PublicUrl);
    }

    [Fact]
    public async Task Upload_does_not_overwrite_existing_file()
    {
        var (p, d) = Make();
        await p.UploadFileAsync(Local("a.png"), "/EMS/a.png", default);
        var ex = await Assert.ThrowsAsync<CloudException>(() => p.UploadFileAsync(Local("a.png", 10), "/EMS/a.png", default));
        Assert.Equal(CloudErrorKind.Conflict, ex.Kind);
        Assert.Equal(1, d.Items.Count(i => !i.IsDir));
    }

    [Fact]
    public async Task Short_upload_is_removed_and_reported_as_retryable()
    {
        var (p, d) = Make();
        d.WrongSizeBy = 1;
        var ex = await Assert.ThrowsAsync<CloudException>(() => p.UploadFileAsync(Local("a.png"), "/EMS/a.png", default));
        Assert.Equal(CloudErrorKind.Network, ex.Kind); Assert.True(ex.Retryable);
        Assert.DoesNotContain(d.Items, i => !i.IsDir);
    }

    [Fact]
    public async Task Names_with_apostrophes_are_escaped_in_queries()
    {
        var (p, d) = Make();
        await p.UploadFileAsync(Local("a.png"), "/EMS/Дом 'Петрова'/o'k.png", default);
        Assert.Contains(d.Items, i => i.Name == "Дом 'Петрова'");
        Assert.Contains(d.Items, i => i.Name == "o'k.png");
        Assert.All(d.Queries, q => Assert.False(Regex.IsMatch(q, @"[^\\]'[А-Яа-я]+'[^ ]"), q));
    }

    [Fact]
    public async Task Missing_folder_is_not_created_by_GetInfo_and_returns_null()
    {
        var (p, d) = Make();
        Assert.Null(await p.GetInfoAsync("/EMS/нет/файла.png", default));
        Assert.Empty(d.Items);
        var root = await p.GetInfoAsync("/", default);
        Assert.True(root!.IsDirectory);
    }

    [Fact]
    public async Task Publish_returns_link_and_Unpublish_removes_it()
    {
        var (p, d) = Make();
        await p.UploadFileAsync(Local("a.png"), "/EMS/Событие/a.png", default);
        var url = await p.PublishAsync("/EMS/Событие", default);
        Assert.StartsWith("https://drive.google.com/drive/folders/", url);
        Assert.Equal(url, (await p.GetInfoAsync("/EMS/Событие", default))!.PublicUrl);
        await p.UnpublishAsync("/EMS/Событие", default);
        Assert.Null((await p.GetInfoAsync("/EMS/Событие", default))!.PublicUrl);
        await p.UnpublishAsync("/EMS/нет", default);   // нет такой папки — не ошибка
    }

    [Fact]
    public async Task Publish_of_missing_path_is_NotFound()
    {
        var (p, _) = Make();
        var ex = await Assert.ThrowsAsync<CloudException>(() => p.PublishAsync("/EMS/нет", default));
        Assert.Equal(CloudErrorKind.NotFound, ex.Kind);
    }

    [Fact]
    public async Task Delete_removes_folder_with_content_and_missing_is_fine()
    {
        var (p, d) = Make();
        await p.UploadFileAsync(Local("a.png"), "/EMS/Событие/a.png", default);
        await p.DeleteAsync("/EMS/Событие", default);
        Assert.Null(await p.GetInfoAsync("/EMS/Событие", default));
        Assert.DoesNotContain(d.Items, i => i.Name == "a.png");
        await p.DeleteAsync("/EMS/Событие", default);
        await p.DeleteAsync("/", default);   // корень не удаляется
    }

    [Fact]
    public async Task Folder_deleted_behind_our_back_is_recreated_after_404_on_upload_start()
    {
        var (p, d) = Make();
        await p.UploadFileAsync(Local("a.png"), "/EMS/Событие/a.png", default);
        d.NotFoundOnSessionStart = 1;
        d.Items.Clear();   // пользователь удалил всё в браузере, а у нас в кэше старые номера
        await p.UploadFileAsync(Local("b.png"), "/EMS/Событие/b.png", default);
        Assert.Equal(2, d.Items.Count(i => i.IsDir));
        Assert.Equal(1, d.Items.Count(i => i.Name == "b.png"));
    }

    [Fact]
    public async Task Folder_cache_expires()
    {
        var t = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var (p, d) = Make(() => t);
        await p.EnsureFolderAsync("/EMS/Событие", default);
        d.Calls.Clear();
        await p.EnsureFolderAsync("/EMS/Событие", default);
        Assert.Empty(d.Calls);                                   // в пределах срока — без запросов
        t = t.Add(GoogleDriveProvider.CacheLife).AddSeconds(1);
        await p.EnsureFolderAsync("/EMS/Событие", default);
        Assert.True(d.Calls.Count > 0);                                // срок вышел — проверили заново
        Assert.Equal(2, d.Items.Count(i => i.IsDir));            // и не создали второй раз
    }

    [Fact]
    public async Task Cached_folder_moved_to_trash_is_recreated()
    {
        var t = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        var (p, d) = Make(() => t);
        await p.EnsureFolderAsync("/EMS/Событие", default);
        var leaf = d.Items.First(i => i.Name == "Событие");
        leaf.Trashed = true;                                          // папку убрали в корзину, кэш ещё жив
        t = t.Add(GoogleDriveProvider.RecheckAfter).AddSeconds(1);
        await p.EnsureFolderAsync("/EMS/Событие", default);
        Assert.Equal(1, d.Items.Count(i => i.Name == "Событие" && !i.Trashed));   // создана новая, а не взята из корзины
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "", CloudErrorKind.NotSignedIn)]
    [InlineData(HttpStatusCode.Forbidden, "storageQuotaExceeded", CloudErrorKind.NoSpace)]
    [InlineData(HttpStatusCode.Forbidden, "userRateLimitExceeded", CloudErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.Forbidden, "dailyLimitExceeded", CloudErrorKind.Locked)]
    [InlineData(HttpStatusCode.Forbidden, "insufficientPermissions", CloudErrorKind.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests, "", CloudErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, "", CloudErrorKind.Server)]
    public async Task Errors_are_mapped_to_kinds(HttpStatusCode code, string reason, CloudErrorKind kind)
    {
        var (p, d) = Make();
        d.Override = _ => new HttpResponseMessage(code) { Content = new StringContent(JsonSerializer.Serialize(new { error = new { code = (int)code, message = "m", errors = new[] { new { reason } } } }), Encoding.UTF8, "application/json") };
        var ex = await Assert.ThrowsAsync<CloudException>(() => p.GetAccountAsync(default));
        Assert.Equal(kind, ex.Kind);
    }

    [Fact]
    public async Task NoSpace_and_NotSignedIn_stop_the_queue()
    {
        Assert.True(new CloudException(CloudErrorKind.NoSpace).StopsQueue);
        Assert.True(new CloudException(CloudErrorKind.NotSignedIn).StopsQueue);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Account_shows_email_and_quota_and_handles_unlimited()
    {
        var (p, d) = Make();
        var a = await p.GetAccountAsync(default);
        Assert.Equal("me@gmail.com", a.Login); Assert.Equal(15L * 1024 * 1024 * 1024, a.TotalBytes); Assert.Equal(1000, a.UsedBytes);
        d.QuotaLimit = null;
        var u = await p.GetAccountAsync(default);
        Assert.True(u.FreeBytes > 1L << 40);
    }

    [Fact]
    public async Task Connection_check_works_on_google_and_leaves_no_test_file()
    {
        var (p, d) = Make();
        var r = await CloudCheck.RunAsync(p, "/EMS");
        Assert.True(r.Ok, r.Text);
        Assert.Contains("Google Drive", r.Text); Assert.Contains("me@gmail.com", r.Text);
        Assert.DoesNotContain(d.Items, i => !i.IsDir);
    }

    // ───────── вход

    [Fact]
    public void Google_authorize_url_asks_narrow_scope_offline_and_pkce()
    {
        var f = new GoogleOAuthFlow();
        var u = f.AuthorizeUrl("cid.apps.googleusercontent.com", "CH", "ST", "http://127.0.0.1:5555/callback");
        Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", u);
        Assert.Contains("scope=" + Uri.EscapeDataString("https://www.googleapis.com/auth/drive.file"), u);
        Assert.Contains("access_type=offline", u); Assert.Contains("prompt=consent", u);
        Assert.Contains("code_challenge=CH", u); Assert.Contains("code_challenge_method=S256", u);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:5555/callback"), u);
        Assert.DoesNotContain("auth/drive&", u + "&");   // широкого доступа нет
    }

    sealed class TokenHandler : HttpMessageHandler
    {
        public string? Form; public string? Url; public Func<string> Reply = () => "{}"; public HttpStatusCode Code = HttpStatusCode.OK;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Url = r.RequestUri!.ToString(); Form = r.Content!.ReadAsStringAsync().Result;
            return Task.FromResult(new HttpResponseMessage(Code) { Content = new StringContent(Reply(), Encoding.UTF8, "application/json") });
        }
    }

    static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Google_exchange_sends_secret_redirect_and_verifier()
    {
        var h = new TokenHandler { Reply = () => "{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3599,\"scope\":\"https://www.googleapis.com/auth/drive.file\"}" };
        var t = await new GoogleOAuthFlow(() => " SEC ").ExchangeAsync(new HttpClient(h), "cid", " code1 ", "VER", "http://127.0.0.1:5555/callback", Now, default);
        Assert.Equal("https://oauth2.googleapis.com/token", h.Url);
        Assert.Contains("client_secret=SEC", h.Form); Assert.Contains("code=code1", h.Form); Assert.Contains("code_verifier=VER", h.Form);
        Assert.Contains("redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:5555/callback"), h.Form); Assert.Contains("grant_type=authorization_code", h.Form);
        Assert.Equal("A", t.AccessToken); Assert.Equal("R", t.RefreshToken); Assert.Equal(Now.AddSeconds(3599), t.ExpiresAtUtc);
    }

    [Fact]
    public async Task Google_exchange_rejects_token_without_drive_scope()
    {
        var h = new TokenHandler { Reply = () => "{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3599,\"scope\":\"openid\"}" };
        var ex = await Assert.ThrowsAsync<CloudException>(() => new GoogleOAuthFlow().ExchangeAsync(new HttpClient(h), "cid", "c", "v", "http://127.0.0.1:1/callback", Now, default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind); Assert.Contains("доступ", ex.Message);
    }

    [Fact]
    public async Task Google_exchange_without_refresh_token_asks_to_sign_in_again()
    {
        var h = new TokenHandler { Reply = () => "{\"access_token\":\"A\",\"expires_in\":3599,\"scope\":\"https://www.googleapis.com/auth/drive.file\"}" };
        var ex = await Assert.ThrowsAsync<CloudException>(() => new GoogleOAuthFlow().ExchangeAsync(new HttpClient(h), "cid", "c", "v", "http://127.0.0.1:1/callback", Now, default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
    }

    [Fact]
    public async Task Google_refresh_keeps_old_refresh_token_and_sends_secret()
    {
        var h = new TokenHandler { Reply = () => "{\"access_token\":\"A2\",\"expires_in\":3599}" };
        var t = await new GoogleOAuthFlow(() => "SEC").RefreshAsync(new HttpClient(h), "cid", "OLD", Now, default);
        Assert.Contains("grant_type=refresh_token", h.Form); Assert.Contains("client_secret=SEC", h.Form); Assert.Contains("refresh_token=OLD", h.Form);
        Assert.Equal("A2", t.AccessToken); Assert.Equal("OLD", t.RefreshToken);
    }

    [Fact]
    public async Task Google_revoked_or_expired_refresh_means_sign_in_again()
    {
        var h = new TokenHandler { Code = HttpStatusCode.BadRequest, Reply = () => "{\"error\":\"invalid_grant\",\"error_description\":\"Token has been expired or revoked.\"}" };
        var store = new TokenStore(Path.Combine(_dir, "g.bin"), new XorProtector());
        store.Save(new CloudTokens("old", "REV", Now.AddMinutes(-1)));
        var s = new CloudSession(new HttpClient(h), store, () => "cid", () => Now, new GoogleOAuthFlow());
        var ex = await Assert.ThrowsAsync<CloudException>(() => s.GetAccessTokenAsync(default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
        Assert.False(s.SignedIn);
    }

    [Fact]
    public void Google_session_uses_loopback_on_any_port_and_has_no_manual_code()
    {
        var store = new TokenStore(Path.Combine(_dir, "g.bin"), new XorProtector());
        var s = new CloudSession(new HttpClient(new TokenHandler()), store, () => "cid", () => Now, new GoogleOAuthFlow());
        Assert.True(s.NeedsLoopback);
        var url = s.BeginSignIn();
        Assert.True(s.LoopbackActive);
        Assert.Contains(Uri.EscapeDataString("http://127.0.0.1:"), url);
        Assert.Contains(Uri.EscapeDataString("/callback"), url);
        s.SignOut();
    }

    [Fact]
    public void Google_sign_in_fails_clearly_when_loopback_port_cannot_be_opened()
    {
        var busy = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        busy.Start();
        try
        {
            var port = ((IPEndPoint)busy.LocalEndpoint).Port;
            var store = new TokenStore(Path.Combine(_dir, "g.bin"), new XorProtector());
            var s = new CloudSession(new HttpClient(new TokenHandler()), store, () => "cid", () => Now, new GoogleOAuthFlow()) { LoopbackPortToUse = port };
            var ex = Assert.Throws<CloudException>(() => s.BeginSignIn());
            Assert.Contains("порт", ex.Message);
        }
        finally { busy.Stop(); }
    }

    [Fact]
    public void Yandex_session_still_defaults_to_its_fixed_loopback_port_and_manual_code()
    {
        var store = new TokenStore(Path.Combine(_dir, "y.bin"), new XorProtector());
        var s = new CloudSession(new HttpClient(new TokenHandler()), store, () => "cid", () => Now);
        Assert.False(s.NeedsLoopback);
        Assert.Equal(CloudSession.LoopbackPort, s.LoopbackPortToUse);
    }

    // ───────── выбор облака и настройки

    [Fact]
    public void Controller_builds_the_chosen_provider_and_keeps_client_per_kind()
    {
        var store = new TokenStore(Path.Combine(_dir, "c.bin"), new XorProtector());
        var y = new CloudController(new HttpClient(), store, "yid");
        Assert.Equal(CloudKind.Yandex, y.Kind); Assert.IsType<YandexDiskProvider>(y.Provider);
        var g = new CloudController(new HttpClient(), store, "gid", CloudKind.Google, "gsec");
        Assert.Equal(CloudKind.Google, g.Kind); Assert.IsType<GoogleDriveProvider>(g.Provider); Assert.Equal("Google Drive", g.Provider.Name);
        Assert.Equal("gid", g.ClientId); Assert.Equal("gsec", g.ClientSecret);

        var s = new Settings { CloudClientId = "my-yandex", CloudGoogleClientId = "my-google", CloudGoogleClientSecret = "my-secret", CloudRootFolder = "/X" };
        g.Apply(s); y.Apply(s);
        Assert.Equal("my-google", g.ClientId); Assert.Equal("my-secret", g.ClientSecret); Assert.Equal("/X", g.RootFolder);
        Assert.Equal("my-yandex", y.ClientId);
        g.Apply(new Settings());   // пусто в настройках — берутся встроенные
        Assert.Equal("gid", g.ClientId); Assert.Equal("gsec", g.ClientSecret);
    }

    [Theory]
    [InlineData("google", CloudKind.Google)]
    [InlineData(" Google ", CloudKind.Google)]
    [InlineData("yandex", CloudKind.Yandex)]
    [InlineData("", CloudKind.Yandex)]
    [InlineData(null, CloudKind.Yandex)]
    [InlineData("dropbox", CloudKind.Yandex)]
    public void Provider_setting_maps_unknown_values_to_yandex(string? value, CloudKind expected)
        => Assert.Equal(expected, CloudController.KindOf(value));

    [Fact]
    public void Settings_normalize_provider_and_trim_google_client()
    {
        var s = new Settings { CloudProvider = "что-то", CloudGoogleClientId = "  id  ", CloudGoogleClientSecret = " s " };
        s.EnsureLimits();
        Assert.Equal("yandex", s.CloudProvider); Assert.Equal("id", s.CloudGoogleClientId); Assert.Equal("s", s.CloudGoogleClientSecret);
        s.CloudProvider = "GOOGLE"; s.EnsureLimits();
        Assert.Equal("google", s.CloudProvider);
        Assert.Equal("yandex", new Settings().CloudProvider);
    }

    [Fact]
    public void Google_client_file_reads_id_and_secret_and_tolerates_missing_or_short_file()
    {
        var p = Path.Combine(_dir, "cloud-google.txt");
        Assert.Equal(("", ""), CloudController.ReadGoogleClientFile(p));
        File.WriteAllText(p, "\r\n  abc.apps.googleusercontent.com \r\n\r\n GOCSPX-xyz \r\nлишнее\r\n");
        Assert.Equal(("abc.apps.googleusercontent.com", "GOCSPX-xyz"), CloudController.ReadGoogleClientFile(p));
        File.WriteAllText(p, "only-id");
        Assert.Equal(("only-id", ""), CloudController.ReadGoogleClientFile(p));
    }
}
