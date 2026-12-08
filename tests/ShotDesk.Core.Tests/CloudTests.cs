using System.Net;
using System.Text;
using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class CloudTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-cloud-" + Guid.NewGuid().ToString("N"));
    public CloudTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class XorProtector : ITokenProtector
    {
        public byte[] Protect(byte[] d) => d.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] d) => Protect(d);
    }

    sealed class FakeHandler : HttpMessageHandler
    {
        public readonly List<(HttpMethod M, string Url, string? Auth)> Calls = new();
        public Func<HttpRequestMessage, HttpResponseMessage> Fn = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Calls.Add((r.Method, r.RequestUri!.ToString(), r.Headers.Authorization?.ToString()));
            return Task.FromResult(Fn(r));
        }
    }

    static HttpResponseMessage Json(HttpStatusCode c, string j) => new(c) { Content = new StringContent(j, Encoding.UTF8, "application/json") };

    [Fact]
    public void Pkce_matches_rfc7636_vector()
        => Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", YandexOAuth.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));

    [Fact]
    public void Verifier_is_long_and_url_safe()
    {
        var v = YandexOAuth.NewVerifier();
        Assert.InRange(v.Length, 43, 128);
        Assert.DoesNotContain('+', v); Assert.DoesNotContain('/', v); Assert.DoesNotContain('=', v);
    }

    [Fact]
    public void Authorize_url_has_pkce_and_client()
    {
        var u = YandexOAuth.AuthorizeUrl("abc", "CH", "ST");
        Assert.Contains("client_id=abc", u); Assert.Contains("code_challenge=CH", u); Assert.Contains("code_challenge_method=S256", u);
        Assert.Contains(Uri.EscapeDataString(YandexOAuth.RedirectUri), u);
    }

    [Fact]
    public void TokenStore_roundtrip_is_not_plain_text_and_survives_garbage()
    {
        var p = Path.Combine(_dir, "t.bin");
        var s = new TokenStore(p, new XorProtector());
        Assert.Null(s.Load());
        var t = new CloudTokens("ACCESS-SECRET", "REFRESH", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        s.Save(t);
        Assert.DoesNotContain("ACCESS-SECRET", File.ReadAllText(p));
        Assert.Equal(t, s.Load());
        File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
        Assert.Null(s.Load());
        s.Clear(); Assert.False(File.Exists(p));
    }

    CloudSession Session(FakeHandler h, DateTime now, out TokenStore store)
    {
        store = new TokenStore(Path.Combine(_dir, "tok.bin"), new XorProtector());
        return new CloudSession(new HttpClient(h), store, () => "cid", () => now) { LoopbackPortToUse = 0 };
    }

    [Fact]
    public async Task SignIn_exchanges_code_and_saves_tokens()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        string? form = null;
        var h = new FakeHandler { Fn = r => { form = r.Content!.ReadAsStringAsync().Result; return Json(HttpStatusCode.OK, "{\"access_token\":\"A1\",\"refresh_token\":\"R1\",\"expires_in\":3600}"); } };
        var s = Session(h, now, out var store);
        var url = s.BeginSignIn();
        Assert.Contains("client_id=cid", url);
        await s.CompleteSignInAsync(" 1234567 ", default);
        Assert.Contains("grant_type=authorization_code", form); Assert.Contains("code=1234567", form); Assert.Contains("code_verifier=", form);
        var t = store.Load()!;
        Assert.Equal("A1", t.AccessToken); Assert.Equal("R1", t.RefreshToken); Assert.Equal(now.AddHours(1), t.ExpiresAtUtc);
        Assert.True(s.SignedIn);
    }

    [Fact]
    public async Task SignIn_without_begin_or_empty_code_fails()
    {
        var s = Session(new FakeHandler(), DateTime.UtcNow, out _);
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.CompleteSignInAsync("1", default));
        s.BeginSignIn();
        var ex = await Assert.ThrowsAsync<CloudException>(() => s.CompleteSignInAsync("  ", default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
    }

    [Fact]
    public async Task Bad_code_is_NotSignedIn()
    {
        var h = new FakeHandler { Fn = _ => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\",\"error_description\":\"Code has expired\"}") };
        var s = Session(h, DateTime.UtcNow, out _);
        s.BeginSignIn();
        var ex = await Assert.ThrowsAsync<CloudException>(() => s.CompleteSignInAsync("x", default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
    }

    [Fact]
    public async Task Fresh_token_is_returned_without_network()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var h = new FakeHandler();
        var s = Session(h, now, out var store);
        store.Save(new CloudTokens("A", "R", now.AddHours(1)));
        Assert.Equal("A", await s.GetAccessTokenAsync(default));
        Assert.Empty(h.Calls);
    }

    [Fact]
    public async Task Expiring_token_is_refreshed_and_keeps_refresh_when_not_returned()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var h = new FakeHandler { Fn = _ => Json(HttpStatusCode.OK, "{\"access_token\":\"A2\",\"expires_in\":7200}") };
        var s = Session(h, now, out var store);
        store.Save(new CloudTokens("A", "R", now.AddMinutes(2)));
        Assert.Equal("A2", await s.GetAccessTokenAsync(default));
        var t = store.Load()!;
        Assert.Equal("R", t.RefreshToken); Assert.Equal(now.AddHours(2), t.ExpiresAtUtc);
    }

    [Fact]
    public async Task Refresh_rejected_clears_tokens()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var h = new FakeHandler { Fn = _ => Json(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}") };
        var s = Session(h, now, out var store);
        store.Save(new CloudTokens("A", "R", now.AddMinutes(-1)));
        var ex = await Assert.ThrowsAsync<CloudException>(() => s.GetAccessTokenAsync(default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
        Assert.False(s.SignedIn);
    }

    [Fact]
    public async Task Refresh_offline_uses_still_valid_token()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
        var h = new FakeHandler { Fn = _ => throw new HttpRequestException("offline") };
        var s = Session(h, now, out var store);
        store.Save(new CloudTokens("A", "R", now.AddMinutes(2)));
        Assert.Equal("A", await s.GetAccessTokenAsync(default));
        Assert.True(s.SignedIn);
    }

    [Fact]
    public async Task No_tokens_means_NotSignedIn()
    {
        var s = Session(new FakeHandler(), DateTime.UtcNow, out _);
        var ex = await Assert.ThrowsAsync<CloudException>(() => s.GetAccessTokenAsync(default));
        Assert.Equal(CloudErrorKind.NotSignedIn, ex.Kind);
    }

    static YandexDiskProvider Disk(FakeHandler h) => new(new HttpClient(h), _ => Task.FromResult("TOK")) { VerifyDelays = new[] { TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero } };

    [Fact]
    public async Task Account_parsed_and_auth_header_sent()
    {
        var h = new FakeHandler { Fn = _ => Json(HttpStatusCode.OK, "{\"total_space\":10737418240,\"used_space\":2147483648,\"user\":{\"login\":\"ivan\"}}") };
        var a = await Disk(h).GetAccountAsync(default);
        Assert.Equal("ivan", a.Login); Assert.Equal(8L * 1024 * 1024 * 1024, a.FreeBytes);
        Assert.Equal("OAuth TOK", h.Calls[0].Auth);
    }

    [Fact]
    public async Task EnsureFolder_creates_each_level_and_ignores_409()
    {
        var h = new FakeHandler { Fn = r => new HttpResponseMessage(r.RequestUri!.ToString().EndsWith("ShotDesk") ? HttpStatusCode.Conflict : HttpStatusCode.Created) };
        await Disk(h).EnsureFolderAsync("/ShotDesk/30.11_06.12", default);
        Assert.Equal(2, h.Calls.Count);
        Assert.All(h.Calls, c => Assert.Equal(HttpMethod.Put, c.M));
        Assert.Contains(Uri.EscapeDataString("disk:/ShotDesk/30.11_06.12"), h.Calls[1].Url);
    }

    [Fact]
    public async Task GetInfo_404_is_null_and_file_parsed()
    {
        var h = new FakeHandler();
        Assert.Null(await Disk(h).GetInfoAsync("/a.png", default));
        h.Fn = _ => Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":123,\"md5\":\"abc\"}");
        var i = (await Disk(h).GetInfoAsync("/a.png", default))!;
        Assert.False(i.IsDirectory); Assert.Equal(123, i.Size); Assert.Equal("abc", i.Md5);
    }

    [Theory]
    [InlineData(401, CloudErrorKind.NotSignedIn)]
    [InlineData(403, CloudErrorKind.Forbidden)]
    [InlineData(409, CloudErrorKind.Conflict)]
    [InlineData(413, CloudErrorKind.TooLarge)]
    [InlineData(423, CloudErrorKind.Locked)]
    [InlineData(429, CloudErrorKind.RateLimited)]
    [InlineData(507, CloudErrorKind.NoSpace)]
    [InlineData(503, CloudErrorKind.Server)]
    public async Task Http_statuses_map_to_kinds(int code, CloudErrorKind kind)
    {
        var h = new FakeHandler { Fn = _ => Json((HttpStatusCode)code, "{\"message\":\"x\"}") };
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).GetAccountAsync(default));
        Assert.Equal(kind, ex.Kind);
    }

    [Fact]
    public void Error_flags_drive_queue_behaviour()
    {
        Assert.True(new CloudException(CloudErrorKind.Network).Retryable);
        Assert.True(new CloudException(CloudErrorKind.RateLimited).Retryable);
        Assert.False(new CloudException(CloudErrorKind.TooLarge).Retryable);
        Assert.True(new CloudException(CloudErrorKind.NoSpace).StopsQueue);
        Assert.False(new CloudException(CloudErrorKind.TooLarge).StopsQueue);
        Assert.Contains("Настройки", new CloudException(CloudErrorKind.NotSignedIn).Message);
    }

    string MakeFile(int size)
    {
        var p = Path.Combine(_dir, "a.png"); File.WriteAllBytes(p, new byte[size]); return p;
    }

    [Fact]
    public async Task Upload_puts_file_and_verifies_size()
    {
        var local = MakeFile(500);
        var h = new FakeHandler();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
            if (r.Method == HttpMethod.Put) return new HttpResponseMessage(HttpStatusCode.Created);
            return Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":500}");
        };
        await Disk(h).UploadFileAsync(local, "/ShotDesk/a.png", default);
        Assert.Contains(h.Calls, c => c.Url.Contains("overwrite=false"));
        var put = h.Calls.First(c => c.Url == "https://up.example/put");
        Assert.Null(put.Auth);   // токен не уходит на сервер загрузки
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Upload_existing_file_is_conflict_and_nothing_deleted()
    {
        var local = MakeFile(10);
        var h = new FakeHandler { Fn = _ => Json(HttpStatusCode.Conflict, "{}") };
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.Equal(CloudErrorKind.Conflict, ex.Kind);
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Upload_507_deletes_partial_and_reports_no_space()
    {
        var local = MakeFile(10);
        var h = new FakeHandler();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
            if (r.Method == HttpMethod.Put) return new HttpResponseMessage((HttpStatusCode)507);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.Equal(CloudErrorKind.NoSpace, ex.Kind); Assert.True(ex.StopsQueue);
        Assert.Contains(h.Calls, c => c.M == HttpMethod.Delete && c.Url.Contains("permanently=true"));
    }

    [Fact]
    public async Task Upload_network_drop_deletes_partial()
    {
        var local = MakeFile(10);
        var h = new FakeHandler();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
            if (r.Method == HttpMethod.Put) throw new HttpRequestException("reset");
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        };
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.True(ex.Retryable);
        Assert.Contains(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Upload_size_mismatch_deletes_and_retries_later()
    {
        var local = MakeFile(500);
        var h = new FakeHandler();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
            if (r.Method == HttpMethod.Put && u.StartsWith("https://up.example")) return new HttpResponseMessage(HttpStatusCode.Accepted);
            if (r.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
            return Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":300}");
        };
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.True(ex.Retryable);
        Assert.Contains(h.Calls, c => c.M == HttpMethod.Delete);
    }

    HttpResponseMessage UploadRoute(HttpRequestMessage r, Func<HttpResponseMessage> info)
    {
        var u = r.RequestUri!.ToString();
        if (u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
        if (r.Method == HttpMethod.Put && u.StartsWith("https://up.example")) return new HttpResponseMessage(HttpStatusCode.Accepted);
        if (r.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
        return info();
    }

    [Fact]
    public async Task Upload_accepted_but_not_yet_on_disk_waits_and_does_not_delete()
    {
        var local = MakeFile(500);
        int polls = 0;
        var h = new FakeHandler();
        h.Fn = r => UploadRoute(r, () => ++polls < 3 ? Json(HttpStatusCode.NotFound, "{}") : Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":500}"));
        await Disk(h).UploadFileAsync(local, "/a.png", default);
        Assert.Equal(3, polls);
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Upload_never_appearing_is_retryable_and_nothing_deleted()
    {
        var local = MakeFile(500);
        var h = new FakeHandler();
        h.Fn = r => UploadRoute(r, () => Json(HttpStatusCode.NotFound, "{}"));
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.True(ex.Retryable);
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Network_error_while_verifying_does_not_delete_uploaded_file()
    {
        var local = MakeFile(500);
        var h = new FakeHandler();
        h.Fn = r => UploadRoute(r, () => throw new HttpRequestException("reset"));
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.True(ex.Retryable);
        Assert.DoesNotContain(h.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Upload_md5_mismatch_with_same_size_deletes_and_retries()
    {
        var local = MakeFile(500);
        var h = new FakeHandler();
        h.Fn = r => UploadRoute(r, () => Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":500,\"md5\":\"00000000000000000000000000000000\"}"));
        var ex = await Assert.ThrowsAsync<CloudException>(() => Disk(h).UploadFileAsync(local, "/a.png", default));
        Assert.True(ex.Retryable);
        Assert.Contains(h.Calls, c => c.M == HttpMethod.Delete);
        // верный md5 — всё в порядке
        var h2 = new FakeHandler();
        h2.Fn = r => UploadRoute(r, () => Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":500,\"md5\":\"" + FileHash.Md5(local) + "\"}"));
        await Disk(h2).UploadFileAsync(local, "/a.png", default);
        Assert.DoesNotContain(h2.Calls, c => c.M == HttpMethod.Delete);
    }

    [Fact]
    public async Task Publish_returns_public_url()
    {
        var h = new FakeHandler();
        h.Fn = r => r.Method == HttpMethod.Put ? Json(HttpStatusCode.OK, "{}") : Json(HttpStatusCode.OK, "{\"type\":\"dir\",\"public_url\":\"https://yadi.sk/d/xyz\"}");
        Assert.Equal("https://yadi.sk/d/xyz", await Disk(h).PublishAsync("/ShotDesk/w", default));
    }

    [Fact]
    public async Task Delete_missing_is_not_an_error()
    {
        var h = new FakeHandler();
        await Disk(h).DeleteAsync("/gone", default);
        await Disk(h).UnpublishAsync("/gone", default);
    }

    [Fact]
    public void Norm_makes_disk_paths()
    {
        Assert.Equal("disk:/ShotDesk/a b", YandexDiskProvider.Norm("ShotDesk\\a b/"));
        Assert.Equal("disk:/x", YandexDiskProvider.Norm("//x"));
    }

    [Fact]
    public void Bytes_formatting_is_russian()
    {
        Assert.Equal("512 Б", CloudMessages.Bytes(512));
        Assert.Equal("1,5 КБ", CloudMessages.Bytes(1536));
        Assert.Equal("7,4 ГБ", CloudMessages.Bytes((long)(7.4 * 1024 * 1024 * 1024)));
    }

    [Fact]
    public async Task Check_reports_summary_on_success_and_message_on_failure()
    {
        var h = new FakeHandler();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (r.Method == HttpMethod.Get && u.Contains("resources/upload")) return Json(HttpStatusCode.OK, "{\"href\":\"https://up.example/put\"}");
            if (r.Method == HttpMethod.Put && u.StartsWith("https://up.example")) return new HttpResponseMessage(HttpStatusCode.Created);
            if (r.Method == HttpMethod.Put) return new HttpResponseMessage(HttpStatusCode.Created);
            if (r.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (u.Contains("resources?")) return Json(HttpStatusCode.OK, "{\"type\":\"file\",\"size\":14}");
            return Json(HttpStatusCode.OK, "{\"total_space\":10737418240,\"used_space\":0,\"user\":{\"login\":\"ivan\"}}");
        };
        var ok = await CloudCheck.RunAsync(Disk(h), "/ShotDesk");
        Assert.True(ok.Ok, ok.Text);
        Assert.Contains("аккаунт ivan", ok.Text); Assert.Contains("свободно 10 ГБ", ok.Text);

        var bad = new FakeHandler { Fn = _ => Json(HttpStatusCode.Unauthorized, "{}") };
        var r2 = await CloudCheck.RunAsync(Disk(bad), "/ShotDesk");
        Assert.False(r2.Ok); Assert.StartsWith("✗", r2.Text); Assert.Contains("Войти", r2.Text);
    }
}

public class CloudSettingsVmTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-cloudvm-" + Guid.NewGuid().ToString("N"));
    public CloudSettingsVmTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class Xor : ITokenProtector
    {
        public byte[] Protect(byte[] d) => d.Select(b => (byte)(b ^ 0x11)).ToArray();
        public byte[] Unprotect(byte[] d) => Protect(d);
    }
    sealed class H : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Fn = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(Fn(r));
    }
    static HttpResponseMessage Json(string j) => new(HttpStatusCode.OK) { Content = new StringContent(j, Encoding.UTF8, "application/json") };

    [Fact]
    public void Client_id_field_is_hidden_only_when_the_id_is_built_into_the_installer()
    {
        var (own, _, _) = Make(new H());
        Assert.True(own.CloudNeedsClientId); Assert.False(own.CloudReady);
        var (friend, _, _) = Make(new H(), "baked-in");
        Assert.False(friend.CloudNeedsClientId); Assert.True(friend.CloudReady); Assert.True(friend.CanSignIn);
    }

    [Fact]
    public void Report_composition_defaults_to_actions_only_and_is_saved()
    {
        var (vm, _, s) = Make(new H());
        Assert.All(vm.ReportActions, r => Assert.True(r.IsOn));
        Assert.All(vm.ReportDept.Concat(vm.ReportOther), r => Assert.False(r.IsOn));
        Assert.Equal(new[] { "Таблетки", "Вакцины", "ПМП", "Справки" }, vm.ReportActions.Select(r => r.Title).Take(4).ToArray());
        Assert.Equal(new[] { "Рация", "Прогулы", "Предметы" }, vm.ReportDept.Select(r => r.Title).ToArray());
        Assert.Equal(new[] { "Брифинги", "Дежурства" }, vm.ReportOther.Select(r => r.Title).ToArray());
        vm.ReportActions.First(r => r.Title == "Вакцины").IsOn = false;
        vm.ReportDept.First(r => r.Title == "Прогулы").IsOn = true;
        Assert.True(vm.TrySave());
        var again = Settings.LoadOrCreate(Path.Combine(_dir, "settings.json"));
        var (actions, tops) = CloudReportPlan.Folders(again);
        Assert.DoesNotContain("Вакцины", actions);
        Assert.Contains("Таблетки", actions);
        Assert.Equal(new[] { "Прогулы" }, tops.ToArray());
    }

    (SettingsVM vm, CloudController cloud, Settings s) Make(H h, string defaultId = "")
    {
        var s = new Settings { RootFolder = _dir };
        var cloud = new CloudController(new HttpClient(h), new TokenStore(Path.Combine(_dir, "t.bin"), new Xor()), defaultId);
        cloud.Session.LoopbackPortToUse = 0;   // свободный порт: тесты идут параллельно
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null) { Cloud = cloud };
        return (vm, cloud, s);
    }

    [Fact]
    public void Sign_in_needs_client_id_from_settings_or_file()
    {
        var (vm, _, _) = Make(new H());
        Assert.False(vm.CanSignIn);
        vm.CloudClientId = "abc";
        Assert.True(vm.CanSignIn);
        var (vm2, _, _) = Make(new H(), "from-file");
        Assert.True(vm2.CanSignIn);
    }

    [Fact]
    public void SignIn_opens_yandex_page_and_waits_for_code_when_port_is_busy()
    {
        var (vm, cloud, _) = Make(new H());
        using var busy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        busy.Start();
        cloud.Session.LoopbackPortToUse = ((System.Net.IPEndPoint)busy.LocalEndpoint).Port;
        vm.CloudClientId = "abc";
        string? opened = null; vm.OpenUrlAction = u => opened = u;
        vm.CloudSignInCommand.Execute(null);
        Assert.StartsWith("https://oauth.yandex.ru/authorize", opened);
        Assert.Contains("client_id=abc", opened);
        Assert.Contains(Uri.EscapeDataString(YandexOAuth.RedirectUri), opened);
        Assert.False(cloud.Session.LoopbackActive);
        Assert.True(vm.CloudWaitingCode);
        Assert.False(vm.CanCompleteCloud);
        vm.CloudCode = "123";
        Assert.True(vm.CanCompleteCloud);
    }

    [Fact]
    public async Task Full_flow_sign_in_then_check()
    {
        var h = new H();
        h.Fn = r =>
        {
            var u = r.RequestUri!.ToString();
            if (u.StartsWith("https://oauth.yandex.ru/token")) return Json("{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3600}");
            if (r.Method == HttpMethod.Get && u.Contains("resources/upload")) return Json("{\"href\":\"https://up.example/p\"}");
            if (r.Method == HttpMethod.Put) return new HttpResponseMessage(HttpStatusCode.Created);
            if (r.Method == HttpMethod.Delete) return new HttpResponseMessage(HttpStatusCode.NoContent);
            if (u.Contains("resources?")) return Json("{\"type\":\"file\",\"size\":14}");
            return Json("{\"total_space\":8589934592,\"used_space\":1073741824,\"user\":{\"login\":\"ivan\"}}");
        };
        var (vm, cloud, _) = Make(h);
        vm.CloudClientId = "abc"; vm.CloudRootFolder = "/MyShots";
        vm.CloudSignInCommand.Execute(null);
        vm.CloudCode = "777";
        vm.CloudCompleteCommand.Execute(null);
        for (int i = 0; i < 100 && !vm.CloudSignedIn; i++) await Task.Delay(20);
        Assert.True(vm.CloudSignedIn);
        Assert.False(vm.CloudWaitingCode);
        Assert.False(vm.CanSignIn);   // уже вошли: кнопка «Войти» неактивна
        for (int i = 0; i < 100 && vm.CloudAccountText != "Подключено: ivan"; i++) await Task.Delay(20);
        Assert.Equal("Подключено: ivan", vm.CloudAccountText);
        vm.CloudCheckCommand.Execute(null);
        for (int i = 0; i < 200 && !vm.CloudStatus.StartsWith("✓") && !vm.CloudStatus.StartsWith("✗"); i++) await Task.Delay(20);
        Assert.StartsWith("✓", vm.CloudStatus);
        Assert.Contains("папка MyShots", vm.CloudStatus);
        Assert.Contains("свободно 7 ГБ", vm.CloudStatus);
        Assert.Equal("/MyShots", cloud.RootFolder);
    }

    [Fact]
    public void SignOut_clears_login()
    {
        var (vm, cloud, _) = Make(new H());
        new TokenStore(Path.Combine(_dir, "t.bin"), new Xor()).Save(new CloudTokens("A", "R", DateTime.UtcNow.AddHours(1)));
        vm.CloudClientId = "abc";
        Assert.True(vm.CloudSignedIn);
        Assert.False(vm.CanSignIn);   // уже вошли
        vm.CloudSignOutCommand.Execute(null);
        Assert.True(vm.CanSignIn);    // вышли: войти снова можно
        Assert.Equal("Вход не выполнен.", vm.CloudAccountText);
        Assert.False(vm.CloudSignedIn);
        Assert.False(cloud.Session.SignedIn);
    }

    [Fact]
    public void Settings_are_saved_and_bad_folder_falls_back()
    {
        var (vm, _, s) = Make(new H());
        vm.CloudClientId = "  my-id "; vm.CloudRootFolder = "bad*folder";
        Assert.True(vm.TrySave());
        Assert.Equal("my-id", s.CloudClientId);
        var again = Settings.LoadOrCreate(Path.Combine(_dir, "settings.json"));
        Assert.Equal("my-id", again.CloudClientId);
        Assert.Equal("/EMS", again.CloudRootFolder);
    }

    [Fact]
    public void Client_id_file_is_read_and_missing_file_is_empty()
    {
        var p = Path.Combine(_dir, "cloud-client.txt");
        Assert.Equal("", CloudController.ReadClientIdFile(p));
        File.WriteAllText(p, "\n  abc123  \nother");
        Assert.Equal("abc123", CloudController.ReadClientIdFile(p));
    }

    [Fact]
    public async Task Loopback_sign_in_completes_after_browser_returns()
    {
        var h = new H { Fn = _ => Json("{\"access_token\":\"A\",\"refresh_token\":\"R\",\"expires_in\":3600}") };
        var (vm, cloud, _) = Make(h);
        vm.CloudClientId = "abc";
        string? opened = null; vm.OpenUrlAction = u => opened = u;
        vm.CloudSignInCommand.Execute(null);
        Assert.True(cloud.Session.LoopbackActive);
        Assert.False(vm.CloudWaitingCode);
        var q = System.Web.HttpUtility.ParseQueryString(new Uri(opened!).Query);
        var redirect = q["redirect_uri"]!;
        Assert.StartsWith("http://127.0.0.1:", redirect);
        var state = q["state"]!;
        using var http = new HttpClient();
        await http.GetAsync(new Uri(redirect).GetLeftPart(UriPartial.Authority) + "/favicon.ico");   // постороннее не мешает
        var resp = await http.GetAsync(redirect + "?code=555&state=" + state);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        // вход считается выполненным, когда сохранён токен; текст статуса выставляется чуть позже, поэтому ждём оба
        for (int i = 0; i < 300 && !(vm.CloudSignedIn && vm.CloudStatus.StartsWith("✓")); i++) await Task.Delay(20);
        Assert.True(vm.CloudSignedIn);
        Assert.StartsWith("✓", vm.CloudStatus);
        Assert.False(cloud.Session.LoopbackActive);
    }

    [Fact]
    public async Task Loopback_wrong_state_or_denied_is_rejected()
    {
        var (vm, cloud, _) = Make(new H());
        vm.CloudClientId = "abc";
        string? opened = null; vm.OpenUrlAction = u => opened = u;
        vm.CloudSignInCommand.Execute(null);
        var redirect = System.Web.HttpUtility.ParseQueryString(new Uri(opened!).Query)["redirect_uri"]!;
        using var http = new HttpClient();
        await http.GetAsync(redirect + "?code=1&state=WRONG");
        for (int i = 0; i < 200 && !vm.CloudStatus.StartsWith("✗"); i++) await Task.Delay(20);
        Assert.StartsWith("✗", vm.CloudStatus);
        Assert.False(vm.CloudSignedIn);

        vm.CloudSignInCommand.Execute(null);
        var r2 = System.Web.HttpUtility.ParseQueryString(new Uri(opened!).Query)["redirect_uri"]!;
        await http.GetAsync(r2 + "?error=access_denied");
        for (int i = 0; i < 200 && !vm.CloudStatus.Contains("не разрешён"); i++) await Task.Delay(20);
        Assert.Contains("не разрешён", vm.CloudStatus);
    }

    [Fact]
    public async Task New_sign_in_cancels_previous_wait_quietly()
    {
        var (vm, cloud, _) = Make(new H());
        vm.CloudClientId = "abc";
        vm.OpenUrlAction = _ => { };
        vm.CloudSignInCommand.Execute(null);
        vm.CloudSignInCommand.Execute(null);   // второй вход закрывает первый слушатель
        await Task.Delay(100);
        Assert.True(cloud.Session.LoopbackActive);
        Assert.DoesNotContain("✗", vm.CloudStatus);
    }
}

public class CloudSyncTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-sync-" + Guid.NewGuid().ToString("N"));
    public CloudSyncTests() { Directory.CreateDirectory(Path.Combine(_dir, "Shots", "30.11_06.12", "Ранг_10")); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class Xor : ITokenProtector
    {
        public byte[] Protect(byte[] d) => d.Select(b => (byte)(b ^ 0x22)).ToArray();
        public byte[] Unprotect(byte[] d) => Protect(d);
    }
    sealed class FakeDisk : HttpMessageHandler
    {
        public Dictionary<string, long> Files = new();
        public List<string> Puts = new();
        public HashSet<string> Published = new();
        public bool BlockPuts;
        public List<string> Deleted = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            if (BlockPuts && r.RequestUri!.ToString().StartsWith("https://up.example/")) await Task.Delay(Timeout.Infinite, ct);
            return Send(r);
        }
        HttpResponseMessage Send(HttpRequestMessage r)
        {
            var u = r.RequestUri!.ToString();
            HttpResponseMessage J(string j) => new(HttpStatusCode.OK) { Content = new StringContent(j, Encoding.UTF8, "application/json") };
            if (u.StartsWith("https://up.example/"))
            { Files[Uri.UnescapeDataString(u.Substring("https://up.example/".Length))] = r.Content!.ReadAsByteArrayAsync().Result.Length; Puts.Add(u); return new HttpResponseMessage(HttpStatusCode.Created); }
            var path = System.Web.HttpUtility.ParseQueryString(r.RequestUri!.Query)["path"] ?? "";
            if (u.Contains("resources/upload")) return J("{\"href\":\"https://up.example/" + Uri.EscapeDataString(path) + "\"}");
            if (r.Method == HttpMethod.Delete) { Deleted.Add(path); Files.Remove(path); return new HttpResponseMessage(HttpStatusCode.NoContent); }
            if (u.Contains("resources/publish")) { Published.Add(path); return J("{}"); }
            if (r.Method == HttpMethod.Put) return new HttpResponseMessage(HttpStatusCode.Created);   // папка
            if (u.Contains("/resources?"))
            {
                if (Files.TryGetValue(path, out var s)) return J("{\"type\":\"file\",\"size\":" + s + "}");
                if (Files.Keys.Any(k => k.StartsWith(path + "/", StringComparison.Ordinal)))
                    return J("{\"type\":\"dir\"" + (Published.Contains(path) ? ",\"public_url\":\"https://yadi.sk/d/" + Published.Count + "\"" : "") + "}");
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            return J("{}");
        }
    }

    (CloudSync sync, FakeDisk disk, List<string> log) Make(bool signedIn)
    {
        var disk = new FakeDisk();
        var store = new TokenStore(Path.Combine(_dir, "tok.bin"), new Xor());
        if (signedIn) store.Save(new CloudTokens("A", "R", DateTime.UtcNow.AddHours(1)));
        var cloud = new CloudController(new HttpClient(disk), store, "cid") { RootFolder = "/ShotDesk" };
        var sync = new CloudSync(cloud, new UploadQueue(Path.Combine(_dir, "q.json")), new CloudRegistry(Path.Combine(_dir, "reg.json")), () => Path.Combine(_dir, "Shots"), (t, ct) => Task.CompletedTask);
        var log = new List<string>(); sync.Status += s => { lock (log) log.Add(s); };
        return (sync, disk, log);
    }

    static bool LogHas(List<string> log, string part) { lock (log) return log.Any(l => l.Contains(part)); }
    string Week() => "30.11 - 06.12";
    void Shot(string name, int size) => File.WriteAllBytes(Path.Combine(_dir, "Shots", "30.11_06.12", "Ранг_10", name), new byte[size]);

    [Fact]
    public async Task Folder_is_uploaded_with_same_structure_and_second_run_makes_no_duplicates()
    {
        Shot("a.png", 10); Shot("b.PNG", 20); File.WriteAllText(Path.Combine(_dir, "Shots", "30.11_06.12", "Ранг_10", "note.txt"), "x");
        var (sync, disk, log) = Make(true);
        Assert.Equal(2, sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12")));
        await sync.WhenIdle();
        Assert.Equal(2, disk.Puts.Count);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/" + Week() + "/Ранг_10/a.png"));
        Assert.Contains(log, l => l.StartsWith("Яндекс Диск: готово. Выложено 2"));

        sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12"));   // очередь после первой выкладки чистая, облако подскажет, что всё уже есть
        await sync.WhenIdle();
        Assert.Equal(2, disk.Puts.Count);
        Assert.Contains(log, l => l.Contains("уже было в облаке: 2"));
    }

    [Fact]
    public async Task Cloud_is_source_of_truth_after_queue_loss()
    {
        Shot("a.png", 10);
        var (sync, disk, log) = Make(true);
        disk.Files["disk:/ShotDesk/" + Week() + "/Ранг_10/a.png"] = 10;
        sync.UploadFolder(Path.Combine(_dir, "Shots"));
        await sync.WhenIdle();
        Assert.Empty(disk.Puts);
        Assert.Contains(log, l => l.Contains("уже было в облаке: 1"));
    }

    [Fact]
    public void Not_signed_in_asks_to_sign_in_and_adds_nothing()
    {
        Shot("a.png", 10);
        var (sync, _, log) = Make(false);
        Assert.Equal(-1, sync.UploadFolder(Path.Combine(_dir, "Shots")));
        Assert.Equal(0, sync.Queue.Total);
        Assert.Contains(log, l => l.Contains("сначала войдите"));
    }

    [Fact]
    public async Task Resume_continues_pending_queue()
    {
        Shot("a.png", 10);
        var (sync, disk, _) = Make(true);
        var remote = "/ShotDesk/" + Week() + "/Ранг_10/a.png";
        sync.Queue.Add(new[] { (Path.Combine(_dir, "Shots", "30.11_06.12", "Ранг_10", "a.png"), remote) });
        sync.Resume();
        await sync.WhenIdle();
        Assert.Single(disk.Puts);
    }

    [Fact]
    public async Task Event_folder_goes_to_root_and_publish_returns_link()
    {
        var ev = Path.Combine(_dir, "Shots", "30.11_06.12", "Прогулы", "Прогулы_02.12_12-28");
        Directory.CreateDirectory(ev);
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, log) = Make(true);
        var links = new List<string>(); sync.LinksReady += links.Add;
        sync.UploadFolder(ev, publish: true);
        await sync.WhenIdle();
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28/a.png"));
        Assert.Single(links);
        Assert.StartsWith("https://yadi.sk/", links[0]);
    }

    [Fact]
    public async Task Publish_after_everything_already_uploaded()
    {
        var ev = Path.Combine(_dir, "Shots", "30.11_06.12", "Прогулы", "Прогулы_02.12_12-28");
        Directory.CreateDirectory(ev);
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, log) = Make(true);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        var links = new List<string>(); sync.LinksReady += links.Add;
        sync.UploadFolder(ev, publish: true);   // кадры уже выложены, нужна только ссылка
        await sync.WhenIdle();
        Assert.Single(disk.Puts);
        Assert.Single(links);
    }

    [Fact]
    public async Task Week_report_can_include_department_briefing_and_duty_folders_and_skip_others()
    {
        Put("Ранг_10/Таблетки/a.png", 10); Put("Ранг_10/Брифинги/skip.png", 5);
        Put("Прогулы/Прогулы_02.12_12-28/p.png", 7); Put("Рация/Рация_02.12_17-49/r.png", 8); Put("Брифинги/b.png", 9); Put("Дежурства/d.png", 4);
        var s = new Settings { RootFolder = Path.Combine(_dir, "Shots") };
        // по умолчанию — только обычные действия
        var (acts0, tops0) = CloudReportPlan.Folders(s);
        Assert.Empty(tops0);
        Assert.Equal(new[] { "Таблетки", "Вакцины", "ПМП", "Справки" }.OrderBy(x => x), acts0.OrderBy(x => x));
        Assert.Equal("Таблетки, Вакцины, ПМП, Справки", CloudReportPlan.Describe(s));
        Assert.Single(CloudSync.ReportFiles(WeekDir(), acts0, tops0));
        s.CloudReport["top:absence"] = true; s.CloudReport["top:briefing"] = true; s.CloudReport["action:Vaccine"] = false;
        var (acts, tops) = CloudReportPlan.Folders(s);
        Assert.DoesNotContain("Вакцины", acts);
        Assert.Contains("Прогулы", tops); Assert.Contains("Брифинги", tops); Assert.DoesNotContain("Рация", tops); Assert.DoesNotContain("Дежурства", tops);
        var files = CloudSync.ReportFiles(WeekDir(), acts, tops).Select(Path.GetFileName).OrderBy(x => x).ToArray();
        Assert.Equal(new[] { "a.png", "b.png", "p.png" }, files);   // кадр из «Брифингов» внутри ранга в отчёт не входит
        var (sync, disk, _) = Make(true);
        sync.UploadWeekReport(WeekDir(), acts, false, tops);
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/Таблетки/a.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28/p.png"));   // событие в отчёте лежит там же, где при выкладке папки: дубля нет
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/Брифинги/b.png"));
        Assert.Equal(3, disk.Files.Count);
    }

    [Fact]
    public void Duty_and_briefing_names_get_scheduled_end_and_wait_while_running()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "Shots") };
        var store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), s);
        var start = new DateTime(2026, 12, 4, 17, 5, 0);
        var duty = store.AddDuty(start, start.AddHours(1));
        var brief = store.AddBriefing(new DateTime(2026, 12, 3, 19, 0, 0), 30);
        Assert.Equal("Дежурство_04.12_17-05", duty.Name);
        var dutyDir = Path.Combine(_dir, "Shots", duty.Week, "Дежурства", duty.Name);
        var briefDir = Path.Combine(_dir, "Shots", brief.Week, "Брифинги", brief.Name);
        Directory.CreateDirectory(dutyDir); Directory.CreateDirectory(briefDir);
        File.WriteAllBytes(Path.Combine(dutyDir, "d.png"), new byte[4]); File.WriteAllBytes(Path.Combine(briefDir, "b.png"), new byte[5]);
        var now = start.AddMinutes(30);   // дежурство идёт
        var (sync, disk, _) = Make(true);
        sync.EventTimes = n => store.ScheduledEventTimes(n, now);
        Assert.Equal(0, sync.UploadFolder(dutyDir));
        Assert.Empty(sync.Queue.Snapshot());
        now = start.AddHours(3);   // всё закончилось
        Assert.True(sync.UploadFolder(dutyDir) > 0);
        Assert.True(sync.UploadFolder(briefDir) > 0);
        var remotes = sync.Queue.Snapshot().Select(i => i.Remote).ToList();
        Assert.Contains("/ShotDesk/Дежурство 04.12 17:05-18:05/d.png", remotes);   // конец по расписанию, а не по кадрам
        Assert.Contains(remotes, r => r.StartsWith("/ShotDesk/Брифинг 03.12 19:00-19:30/"));
        // имя закреплено: если расписание потом изменят, папка в облаке прежняя
        now = start.AddHours(5);
        store.End(duty, start.AddMinutes(20));
        Assert.Equal("/ShotDesk/Дежурство 04.12 17:05-18:05", sync.PreviewDestination(dutyDir));
        Assert.Null(store.ScheduledEventTimes("нет такой", now));
    }

    string WeekDir() => Path.Combine(_dir, "Shots", "30.11_06.12");
    string Put(string rel, int size) { var p = Path.GetFullPath(Path.Combine(WeekDir(), rel));   // на Windows «/» в rel превращается в «\\», иначе пути не совпадут со сканом
        Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[size]); return p; }

    [Fact]
    public void Scan_counts_frames_and_skips_folders_without_frames()
    {
        Put("Ранг_10/Таблетки/a.png", 10); Put("Ранг_10/Таблетки/b.png", 20); Put("Ранг_10/Вакцины/c.png", 5); Put("Ранг_10/notes.txt", 99);
        Directory.CreateDirectory(Path.Combine(WeekDir(), "Пустая"));
        var root = UploadScan.Scan(WeekDir());
        Assert.Equal(3, root.TotalFiles);
        Assert.Equal(35, root.TotalBytes);
        Assert.Single(root.Children);   // «Пустая» без кадров не попала
        Assert.Equal(2, root.Children[0].Children.Count);
    }

    [Fact]
    public void Tree_checkboxes_have_three_states_and_selection_follows_them()
    {
        var a = Put("Ранг_10/Таблетки/a.png", 10); var b = Put("Ранг_10/Вакцины/b.png", 20); var c = Put("Ранг_11/Таблетки/c.png", 30);
        int changes = 0;
        var root = new UploadNode(UploadScan.Scan(WeekDir()), null, () => changes++);
        Assert.True(root.IsChecked);
        Assert.Equal(3, root.SelectedFiles);
        var r10 = root.Children.First(n => n.Name == "Ранг_10");
        var vac = r10.Children.First(n => n.Name == "Вакцины");
        vac.IsChecked = false;
        Assert.Null(r10.IsChecked);   // часть
        Assert.Null(root.IsChecked);
        Assert.Equal(2, root.SelectedFiles);
        Assert.Equal(40, root.SelectedBytes);
        Assert.DoesNotContain(b, root.SelectedPaths());
        // «null» от щелчка по трёхпозиционной галочке не оставляет частичного состояния: это «снять»
        r10.IsChecked = null;
        Assert.False(r10.IsChecked);
        Assert.Equal(new[] { c }, root.SelectedPaths().ToArray());
        r10.IsChecked = true;
        Assert.True(root.IsChecked);
        Assert.Equal(3, root.SelectedFiles);
        Assert.True(changes >= 3);
        Assert.Equal("1 кадр · " + CloudMessages.Bytes(20), vac.Counters);
    }

    [Fact]
    public void Folder_with_own_frames_and_subfolders_keeps_own_state()
    {
        Put("Ранг_10/own.png", 7); Put("Ранг_10/Таблетки/a.png", 3);
        var root = new UploadNode(UploadScan.Scan(WeekDir()), null, () => { });
        var r10 = root.Children[0];
        r10.Children[0].IsChecked = false;
        Assert.Null(r10.IsChecked);   // свои кадры выбраны, вложенная папка — нет
        Assert.Equal(1, r10.SelectedFiles);
        r10.IsChecked = false;
        Assert.Equal(0, root.SelectedFiles);
        Assert.False(root.IsChecked);
    }

    [Fact]
    public void Upload_dialog_remembers_unchecked_folders_by_name_and_refuses_empty_selection()
    {
        Put("Ранг_10/Таблетки/a.png", 10); Put("Ранг_10/Брифинги/b.png", 20);
        var memPath = Path.Combine(_dir, "sel.json");
        var mem = new CloudSelectionMemory(memPath);
        var vm = new CloudUploadVM(CloudUploadKind.Folder, "t", "s");
        vm.SetTree(UploadScan.Scan(WeekDir()), "/EMS/x", mem);
        Assert.True(vm.ShowTree); Assert.True(vm.HasDestination);
        IReadOnlyList<string>? got = null; vm.SelectionConfirmed += (p, _) => got = p;
        vm.Root!.Walk().First(n => n.Name == "Брифинги").IsChecked = false;
        vm.UploadCommand.Execute(null);
        Assert.NotNull(got); Assert.Single(got!); Assert.EndsWith("a.png", got![0]);
        // другая неделя: папка с тем же названием снова без галочки, запоминание пережило перезапуск
        var vm2 = new CloudUploadVM(CloudUploadKind.Folder, "t", "s");
        vm2.SetTree(UploadScan.Scan(WeekDir()), "", new CloudSelectionMemory(memPath));
        Assert.Equal("Ранг_10/Брифинги", vm2.Root!.Walk().First(n => n.Name == "Брифинги").RelPath);
        Assert.False(vm2.Root!.Walk().First(n => n.Name == "Брифинги").IsChecked);
        Assert.True(vm2.Root.Walk().First(n => n.Name == "Таблетки").IsChecked);
        // вернули галочку — запомнилось и это
        vm2.Root.Walk().First(n => n.Name == "Брифинги").IsChecked = true;
        vm2.UploadCommand.Execute(null);
        Assert.False(new CloudSelectionMemory(memPath).IsOff("Ранг_10/Брифинги"));
        // всё снято: выкладывать нечего
        var vm3 = new CloudUploadVM(CloudUploadKind.Folder, "t", "s");
        vm3.SetTree(UploadScan.Scan(WeekDir()), "", null);
        vm3.Root!.IsChecked = false;
        bool fired = false; vm3.SelectionConfirmed += (_, _) => fired = true;
        vm3.UploadCommand.Execute(null);
        Assert.False(fired); Assert.True(vm3.HasError); Assert.True(vm3.NothingSelected);
    }

    [Fact]
    public void Remembered_choice_is_by_path_so_same_named_folders_elsewhere_are_untouched_and_unsorted_folders_start_unchecked()
    {
        Put("Ранг_10/Вакцины/Город/a.png", 10); Put("Ранг_10/Таблетки/Город/b.png", 20); Put("На проверку/c.png", 5); Put("В обработке/d.png", 6);
        var mem = new CloudSelectionMemory(Path.Combine(_dir, "sel2.json"));
        var vm = new CloudUploadVM(CloudUploadKind.Folder, "t", "s");
        vm.SetTree(UploadScan.Scan(WeekDir()), "", mem, new[] { "На проверку", "В обработке" });
        Assert.False(vm.Root!.Walk().First(n => n.Name == "На проверку").IsChecked);
        Assert.False(vm.Root.Walk().First(n => n.Name == "В обработке").IsChecked);
        Assert.Equal(2, vm.Root.SelectedFiles);
        vm.Root.Walk().First(n => n.RelPath == "Ранг_10/Вакцины/Город").IsChecked = false;
        vm.UploadCommand.Execute(null);
        var vm2 = new CloudUploadVM(CloudUploadKind.Folder, "t", "s");
        vm2.SetTree(UploadScan.Scan(WeekDir()), "", new CloudSelectionMemory(Path.Combine(_dir, "sel2.json")), new[] { "На проверку", "В обработке" });
        Assert.False(vm2.Root!.Walk().First(n => n.RelPath == "Ранг_10/Вакцины/Город").IsChecked);
        Assert.True(vm2.Root.Walk().First(n => n.RelPath == "Ранг_10/Таблетки/Город").IsChecked);   // одноимённая «Город» в таблетках не затронута
        Assert.Contains(vm2.SelectedPaths(), p => p.EndsWith("b.png"));
        Assert.DoesNotContain(vm2.SelectedPaths(), p => p.EndsWith("a.png"));
    }

    [Fact]
    public async Task Running_walkout_event_is_not_uploaded_until_it_ends_and_name_is_not_pinned_meanwhile()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-28-10_Прогулы_Палето.png"), new byte[10]);
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-35-00_Прогулы_Палето.png"), new byte[11]);
        var week = Put("Ранг_10/Таблетки/a.png", 3);
        bool running = true;
        var (sync, disk, _) = Make(true);
        sync.IsEventRunning = d => running && Path.GetFileName(d) == Path.GetFileName(ev);
        Assert.Equal(0, sync.UploadFolder(ev));
        Assert.Empty(sync.Queue.Snapshot());
        Assert.Equal("/ShotDesk/Прогулы 02.12 12:28", sync.PreviewDestination(ev));   // пока идёт, конечного имени нет
        // отчёт недели: обычные кадры уходят, идущее событие ждёт
        var s = new Settings { RootFolder = Path.Combine(_dir, "Shots") }; s.CloudReport["top:absence"] = true;
        var (acts, tops) = CloudReportPlan.Folders(s);
        Assert.Equal(1, sync.UploadWeekReport(WeekDir(), acts, false, tops));
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-51-33_Прогулы_Палето.png"), new byte[12]);
        running = false;   // событие завершено
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28-12:51/2026-12-02_12-28-10_Прогулы_Палето.png"));
        Assert.DoesNotContain(disk.Files.Keys, k => k.Contains("12:28-12:35"));
    }

    [Fact]
    public void Walkout_folder_name_comes_from_settings_not_a_fixed_word()
    {
        var radio = Path.Combine(_dir, "Shots", "30.11_06.12", "Отсутствия", "Отсутствия_02.12_12-28");
        Directory.CreateDirectory(radio);
        File.WriteAllBytes(Path.Combine(radio, "2026-12-02_12-51-33_x.png"), new byte[4]);
        var (sync, _, _) = Make(true);
        sync.AbsenceName = () => "Отсутствия";
        Assert.Equal("/ShotDesk/Отсутствия 02.12 12:28-12:51", sync.PreviewDestination(radio));
    }

    [Fact]
    public void Week_dialog_shows_tree_only_when_report_only_is_off()
    {
        Put("Ранг_10/Таблетки/a.png", 10);
        var vm = new CloudUploadVM(CloudUploadKind.Week, "t", "s");
        vm.SetTree(UploadScan.Scan(WeekDir()), "", null);
        Assert.False(vm.ShowTree);
        vm.ReportOnly = false;
        Assert.True(vm.ShowTree);
    }

    [Fact]
    public async Task Selected_frames_go_to_their_usual_places_and_preview_does_not_pin_the_name()
    {
        var a = Put("Ранг_10/Таблетки/a.png", 10); Put("Ранг_10/Вакцины/b.png", 20);
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-28-10_Прогулы_Палето.png"), new byte[10]);
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-51-33_Прогулы_Палето.png"), new byte[11]);
        var (sync, disk, _) = Make(true);
        Assert.Equal("/ShotDesk/30.11 - 06.12", sync.PreviewDestination(Path.Combine(WeekDir(), "Ранг_10")));
        Assert.Equal("несколько папок в /ShotDesk", sync.PreviewDestination(WeekDir()));   // в неделе есть и событие со своей папкой
        Assert.Equal("/ShotDesk/Прогулы 02.12 12:28-12:51", sync.PreviewDestination(ev));
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-59-00_Прогулы_Палето.png"), new byte[12]);   // кадр после просмотра, но до выкладки
        sync.UploadSelection(new[] { a, Path.Combine(ev, "2026-12-02_12-28-10_Прогулы_Палето.png") });
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/Ранг_10/Таблетки/a.png"));
        Assert.DoesNotContain(disk.Files.Keys, k => k.EndsWith("Вакцины/b.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28-12:59/2026-12-02_12-28-10_Прогулы_Палето.png"));
        Assert.Equal(2, disk.Files.Count);
    }

    string EventDir() { var ev = Path.Combine(_dir, "Shots", "30.11_06.12", "Прогулы", "Прогулы_02.12_12-28"); Directory.CreateDirectory(ev); return ev; }

    [Fact]
    public async Task Folder_added_during_upload_is_not_left_behind_and_done_is_said_once()
    {
        Shot("a.png", 10);
        var (sync, disk, log) = Make(true);
        sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12"));
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "x.png"), new byte[20]);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.Equal(0, sync.Queue.Pending);
        Assert.Equal(2, disk.Puts.Count);
        Assert.Equal(1, log.Count(l => l.StartsWith("Яндекс Диск: готово")));
    }

    [Fact]
    public async Task Cancel_while_running_clears_queue_without_failure_message()
    {
        Shot("a.png", 10); Shot("b.png", 10);
        var (sync, disk, log) = Make(true);
        disk.BlockPuts = true;
        sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12"));
        for (int i = 0; i < 100 && !sync.Running; i++) await Task.Delay(10);
        sync.Cancel();
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.False(sync.Running);
        Assert.Equal(0, sync.Queue.Total);
        Assert.DoesNotContain(log, l => l.Contains("сбой"));
        // после отмены можно выкладывать снова
        disk.BlockPuts = false;
        Assert.Equal(2, sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12")));
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.Equal(0, sync.Queue.Pending);
    }

    [Fact]
    public async Task Week_report_takes_only_action_folders_and_drops_rank_level()
    {
        var week = Path.Combine(_dir, "Shots", "30.11_06.12");
        void F(string rel, int size) { var p = Path.Combine(week, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[size]); }
        F(Path.Combine("Ранг_10", "Таблетки", "Город", "a.png"), 10);
        F(Path.Combine("Ранг_10", "Таблетки", "Загород", "b.png"), 11);
        F(Path.Combine("Ранг_10", "Вакцины", "Город", "c.png"), 12);
        F(Path.Combine("Ранг_10", "ПМП", "День", "Город", "d.png"), 13);
        F(Path.Combine("Ранг_10", "ПМП", "Ночь", "Загород", "e.png"), 14);
        F(Path.Combine("Ранг_10", "Справки", "День", "Город", "f.png"), 15);
        F(Path.Combine("Ранг_10", "Рация", "g.png"), 16);                 // не отчёт
        F(Path.Combine("Прогулы", "Прогулы_02.12_12-28", "h.png"), 17);   // HAD, не отчёт
        F(Path.Combine("Бриффинги", "Б_04.12_20-30", "i.png"), 18);       // брифинг, не отчёт
        var (sync, disk, log) = Make(true);
        Assert.Equal(6, sync.UploadWeekReport(week, new[] { "Таблетки", "Вакцины", "ПМП", "Справки" }, publish: true));
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.Equal(6, disk.Files.Count(f => f.Key.EndsWith(".png")));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/Таблетки/Город/a.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/ПМП/Ночь/Загород/e.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/30.11 - 06.12/Справки/День/Город/f.png"));
        Assert.DoesNotContain(disk.Files.Keys, k => k.Contains("Рация") || k.Contains("Прогулы") || k.Contains("Бриффинги"));
        var e = sync.Registry.Snapshot();
        Assert.Single(e); Assert.Equal("30.11 - 06.12", e[0].Title); Assert.StartsWith("https://yadi.sk/", e[0].Url);
        // без справок (не заведены) — просто без них
        Assert.Equal(0, sync.UploadWeekReport(Path.Combine(_dir, "Shots", "нет"), new[] { "Таблетки" }));
    }

    [Fact]
    public async Task Selected_shots_go_to_named_folder_with_unique_names_and_link()
    {
        var d1 = Path.Combine(_dir, "a"); var d2 = Path.Combine(_dir, "b"); Directory.CreateDirectory(d1); Directory.CreateDirectory(d2);
        File.WriteAllBytes(Path.Combine(d1, "x.png"), new byte[10]); File.WriteAllBytes(Path.Combine(d2, "x.png"), new byte[20]);
        var (sync, disk, _) = Make(true);
        Assert.Equal(-1, sync.UploadFiles(new[] { Path.Combine(d1, "x.png") }, "плохо/имя"));
        Assert.Equal(2, sync.UploadFiles(new[] { Path.Combine(d1, "x.png"), Path.Combine(d2, "x.png") }, "Мои кадры", publish: true));
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Мои кадры/x.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Мои кадры/x (2).png"));
        var e = sync.Registry.Snapshot();
        Assert.Single(e); Assert.Equal("Мои кадры", e[0].Title); Assert.StartsWith("https://yadi.sk/", e[0].Url);
    }

    [Fact]
    public void Upload_dialog_validates_name_and_confirms()
    {
        var vm = new CloudUploadVM(CloudUploadKind.Files, "t", "s", "Кадры");
        string? name = null; bool closed = false, link = false;
        vm.Confirmed += (n, _, l) => { name = n; link = l; }; vm.CloseRequested += () => closed = true;
        vm.Name = "  ";
        vm.UploadCommand.Execute(null);
        Assert.True(vm.HasError); Assert.False(closed);
        vm.Name = " Мои кадры ";
        vm.UploadCommand.Execute(null);
        Assert.Equal("Мои кадры", name); Assert.True(closed); Assert.True(link);
        Assert.Null(RemotePaths.CleanFolderName("a|b")); Assert.Equal("ok", RemotePaths.CleanFolderName(" ok. "));
    }

    [Fact]
    public async Task Selected_shots_names_do_not_depend_on_selection_order()
    {
        var d1 = Path.Combine(_dir, "a"); var d2 = Path.Combine(_dir, "b"); Directory.CreateDirectory(d1); Directory.CreateDirectory(d2);
        File.WriteAllBytes(Path.Combine(d1, "x.png"), new byte[10]); File.WriteAllBytes(Path.Combine(d2, "x.png"), new byte[20]);
        var (s1, disk1, _) = Make(true);
        s1.UploadFiles(new[] { Path.Combine(d2, "x.png"), Path.Combine(d1, "x.png") }, "Н");   // выделили в обратном порядке
        await s1.WhenIdle();
        for (int i = 0; i < 50 && s1.Running; i++) await Task.Delay(20);
        // кадр из папки a (раньше по пути) всегда без номера
        Assert.Equal(10, disk1.Files["disk:/ShotDesk/Н/x.png"]);
        Assert.Equal(20, disk1.Files["disk:/ShotDesk/Н/x (2).png"]);
    }

    [Fact]
    public async Task New_upload_right_after_cancel_is_not_lost()
    {
        Shot("a.png", 10); Shot("b.png", 10);
        var (sync, disk, _) = Make(true);
        disk.BlockPuts = true;
        sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12"));
        for (int i = 0; i < 100 && !sync.Running; i++) await Task.Delay(10);
        await Task.Delay(100);
        sync.Cancel();
        disk.BlockPuts = false;
        Assert.Equal(2, sync.UploadFolder(Path.Combine(_dir, "Shots", "30.11_06.12")));
        for (int i = 0; i < 200 && (sync.Running || sync.Queue.Pending > 0); i++) await Task.Delay(20);
        Assert.Equal(0, sync.Queue.Pending);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/" + Week() + "/Ранг_10/a.png"));
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/" + Week() + "/Ранг_10/b.png"));
    }

    [Fact]
    public async Task Walkout_event_name_gets_end_time_and_stays_pinned_when_frames_are_added()
    {
        var ev = EventDir();   // Прогулы_02.12_12-28
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-28-10_Прогулы_Палето.png"), new byte[10]);
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-51-33_Прогулы_Палето.png"), new byte[11]);
        var (sync, disk, _) = Make(true);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28-12:51/2026-12-02_12-28-10_Прогулы_Палето.png"));
        // в событие добавили более поздний кадр: он ложится в ту же папку, а не в новую
        File.WriteAllBytes(Path.Combine(ev, "2026-12-02_12-55-00_Прогулы_Палето.png"), new byte[12]);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        for (int i = 0; i < 50 && sync.Running; i++) await Task.Delay(20);
        Assert.True(disk.Files.ContainsKey("disk:/ShotDesk/Прогулы 02.12 12:28-12:51/2026-12-02_12-55-00_Прогулы_Палето.png"));
        Assert.DoesNotContain(disk.Files.Keys, k => k.Contains("12:28-12:55"));
        Assert.Single(sync.Registry.Snapshot());
    }

    [Fact]
    public void Event_names_other_than_walkouts_and_frames_without_time_keep_plain_name()
    {
        var root = Path.Combine(_dir, "Shots");
        var radio = Path.Combine(root, "30.11_06.12", "Рация", "Рация_02.12_17-49");
        Directory.CreateDirectory(radio);
        File.WriteAllBytes(Path.Combine(radio, "2026-12-02_18-10-00_Рация_Город.png"), new byte[5]);
        var (sync, disk, _) = Make(true);
        sync.UploadFolder(radio);
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[5]);   // имя без времени
        sync.UploadFolder(ev);
        Assert.Contains(sync.Queue.Snapshot(), i => i.Remote == "/ShotDesk/Рация 02.12 17:49/2026-12-02_18-10-00_Рация_Город.png");
        Assert.Contains(sync.Queue.Snapshot(), i => i.Remote == "/ShotDesk/Прогулы 02.12 12:28/a.png");
    }

    [Fact]
    public async Task Finished_folder_lands_in_registry_and_queue_is_cleaned()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]); File.WriteAllBytes(Path.Combine(ev, "b.png"), new byte[30]);
        var (sync, _, _) = Make(true);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        var e = Assert.Single(sync.Registry.Snapshot());
        Assert.Equal("/ShotDesk/Прогулы 02.12 12:28", e.Top);
        Assert.Equal("Прогулы 02.12 12:28", e.Title);
        Assert.Equal(2, e.Files); Assert.Equal(40, e.Bytes);
        Assert.Equal(CloudPresence.Present, e.Presence);
        Assert.Equal(0, sync.Queue.Total);
    }

    [Fact]
    public async Task Registry_check_finds_folders_deleted_on_disk_and_links()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, _) = Make(true);
        sync.UploadFolder(ev, publish: true);
        await sync.WhenIdle();
        Assert.StartsWith("https://yadi.sk/", sync.Registry.Snapshot()[0].Url);

        Assert.Equal(0, await sync.CheckRegistryAsync());
        Assert.Equal(CloudPresence.Present, sync.Registry.Snapshot()[0].Presence);

        disk.Files.Clear();   // папку удалили на самом Диске
        Assert.Equal(1, await sync.CheckRegistryAsync());
        var e = sync.Registry.Snapshot()[0];
        Assert.Equal(CloudPresence.Missing, e.Presence); Assert.Equal("", e.Url);
        Assert.Equal(1, sync.Registry.RemoveMissing());
        Assert.Empty(sync.Registry.Snapshot());
    }

    [Fact]
    public async Task CloudVm_lists_rows_checks_and_removes_missing()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, _) = Make(true);
        sync.UploadFolder(ev, publish: true);
        await sync.WhenIdle();
        var vm = new CloudVM(sync);
        Assert.Single(vm.Rows);
        Assert.True(vm.Rows[0].HasUrl);
        string? copied = null; vm.CopyRequested += s => copied = s;
        vm.Rows[0].CopyLinkCommand.Execute(null);
        Assert.StartsWith("https://yadi.sk/", copied ?? "");

        disk.Files.Clear();
        await vm.CheckAsync();
        Assert.True(vm.Rows[0].IsMissing);
        Assert.True(vm.HasMissing);
        vm.RemoveMissingCommand.Execute(null);
        Assert.True(vm.IsEmpty);
        vm.Detach();
    }

    [Fact]
    public async Task Publish_entry_creates_link_and_missing_folder_is_reported()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, _) = Make(true);
        sync.UploadFolder(ev);
        await sync.WhenIdle();
        var text = await sync.PublishEntryAsync("/ShotDesk/Прогулы 02.12 12:28");
        Assert.StartsWith("https://yadi.sk/", text);
        disk.Files.Clear();
        Assert.Null(await sync.PublishEntryAsync("/ShotDesk/Прогулы 02.12 12:28"));
    }

    [Fact]
    public async Task Cancel_stops_current_upload_clears_queue_and_removes_partial()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]); File.WriteAllBytes(Path.Combine(ev, "b.png"), new byte[10]);
        var (sync, disk, log) = Make(true);
        disk.BlockPuts = true;
        sync.UploadFolder(ev);
        for (int i = 0; i < 200 && disk.Puts.Count == 0 && !LogHas(log, "файл 1"); i++) await Task.Delay(10);
        await Task.Delay(100);   // загрузка зависла на отправке
        sync.Cancel();
        await sync.WhenIdle();
        Assert.Equal(0, sync.Queue.Total);
        Assert.Empty(sync.Registry.Snapshot());
        Assert.Contains(log, l => l.Contains("выкладка отменена"));
        Assert.Contains(disk.Deleted, d => d.EndsWith("a.png"));   // недогруженный файл убран
    }

    [Fact]
    public async Task Pause_keeps_queue_and_resume_finishes()
    {
        var ev = EventDir();
        File.WriteAllBytes(Path.Combine(ev, "a.png"), new byte[10]);
        var (sync, disk, log) = Make(true);
        disk.BlockPuts = true;
        sync.UploadFolder(ev);
        await Task.Delay(150);
        sync.Pause();
        await sync.WhenIdle();
        Assert.Equal(1, sync.Queue.Pending);
        Assert.Contains(log, l => l.Contains("пауза"));
        disk.BlockPuts = false;
        sync.Resume();
        await sync.WhenIdle();
        Assert.Equal(0, sync.Queue.Pending);
        Assert.Single(sync.Registry.Snapshot());
    }

    [Fact]
    public void Cancel_when_idle_clears_leftovers()
    {
        var (sync, _, log) = Make(true);
        sync.Queue.Add(new[] { (Path.Combine(_dir, "x.png"), "/ShotDesk/x.png") });
        sync.Cancel();
        Assert.Equal(0, sync.Queue.Total);
        Assert.Contains(log, l => l.Contains("отменена"));
    }

    [Fact]
    public void Registry_persists_and_never_shrinks_counts()
    {
        var path = Path.Combine(_dir, "r2.json");
        var r = new CloudRegistry(path);
        r.Upsert("/R/a", 10, 1000, DateTime.UtcNow);
        r.Upsert("/R/a", 3, 300, DateTime.UtcNow);
        var again = new CloudRegistry(path).Snapshot();
        Assert.Equal(10, again[0].Files); Assert.Equal(1000, again[0].Bytes);
        File.WriteAllText(path, "garbage");
        Assert.Empty(new CloudRegistry(path).Snapshot());
    }
}
