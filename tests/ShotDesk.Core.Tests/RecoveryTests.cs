using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class RecoveryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_rc_" + Guid.NewGuid().ToString("N"));
    public RecoveryTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    string P(string n) => Path.Combine(_dir, n);

    [Fact]
    public void SafeFile_writes_replaces_and_keeps_previous_as_bak_without_tmp()
    {
        SafeFile.WriteAllText(P("a.json"), "one");
        SafeFile.WriteAllText(P("a.json"), "two");
        Assert.Equal("two", File.ReadAllText(P("a.json")));
        Assert.Equal("one", File.ReadAllText(P("a.json.bak")));
        Assert.False(File.Exists(P("a.json.tmp")));
    }

    [Fact]
    public void Broken_settings_do_not_crash_and_are_set_aside()
    {
        File.WriteAllText(P("settings.json"), "{ это не json");
        var s = Settings.LoadOrCreate(P("settings.json"));
        Assert.NotNull(s);
        Assert.Single(Directory.GetFiles(_dir, "settings.json.bad-*"));
        Assert.NotNull(Settings.Load(P("settings.json")));   // заново записан рабочий файл
    }

    [Fact]
    public void Broken_file_falls_back_to_previous_version()
    {
        var st = new AppState { ForcedWeekMonday = "2026-10-26" };
        st.Save(P("state.json"));
        new AppState { ForcedWeekMonday = "2026-11-02" }.Save(P("state.json"));
        File.WriteAllText(P("state.json"), "{");
        var loaded = AppState.Load(P("state.json"));
        Assert.Equal("2026-10-26", loaded.ForcedWeekMonday);
        Assert.Single(Directory.GetFiles(_dir, "state.json.bad-*"));
    }

    [Fact]
    public void Broken_state_schedule_and_review_use_defaults()
    {
        File.WriteAllText(P("state.json"), "###");
        Assert.Null(AppState.Load(P("state.json")).ForcedWeekMonday);
        File.WriteAllText(P("schedule.json"), "###");
        var sch = new ScheduleStore(P("schedule.json"), new Settings());
        Assert.Empty(sch.Data.Duties);
        File.WriteAllText(P("review.json"), "###");
        Assert.Null(new ReviewLog(P("review.json")).Get("x.png"));
        Assert.Single(Directory.GetFiles(_dir, "state.json.bad-*"));
        Assert.Single(Directory.GetFiles(_dir, "schedule.json.bad-*"));
        Assert.Single(Directory.GetFiles(_dir, "review.json.bad-*"));
    }

    [Fact]
    public void Journal_is_capped_and_undo_without_file_drops_the_stale_entry()
    {
        var s = new Settings { RootFolder = P("root") };
        var mover = new MoveService(s, P("journal.json"));
        string? first = null;
        for (int i = 0; i < MoveService.MaxJournal + 5; i++)
        {
            var src = P($"src{i}.png"); File.WriteAllText(src, "x");
            var dest = Path.Combine(s.RootFolder, "dest", $"f{i}.png");
            var res = mover.Execute(new MovePlan(src, dest, Array.Empty<string>(), null));
            first ??= res;
        }
        var count = System.Text.Json.JsonDocument.Parse(File.ReadAllText(P("journal.json"))).RootElement.GetArrayLength();
        Assert.Equal(MoveService.MaxJournal, count);

        File.Delete(Path.Combine(s.RootFolder, "dest", $"f{MoveService.MaxJournal + 4}.png"));
        Assert.Throws<FileNotFoundException>(() => mover.UndoLast());
        var back = mover.UndoLast();   // запись не блокирует отмену предыдущего переноса
        Assert.NotNull(back);
    }

    [Fact]
    public void Execute_survives_broken_journal()
    {
        var s = new Settings { RootFolder = P("root") };
        File.WriteAllText(P("journal.json"), "[[[");
        var mover = new MoveService(s, P("journal.json"));
        var src = P("s.png"); File.WriteAllText(src, "x");
        var dest = mover.Execute(new MovePlan(src, Path.Combine(s.RootFolder, "d", "s.png"), Array.Empty<string>(), null));
        Assert.True(File.Exists(dest));
        Assert.NotNull(mover.UndoLast());
    }

    [Fact]
    public void FileStore_main_folder_failure_throws_extra_folder_failure_is_skipped_and_no_tmp_left()
    {
        var root = P("root"); Directory.CreateDirectory(root);
        var store = new FileStore(root, "В обработке");
        File.WriteAllText(Path.Combine(root, "blocked"), "файл вместо папки");
        var png = new byte[] { 1, 2, 3 };
        var okExtra = new PlacementResult(new[] { "Main", Path.Combine("blocked", "x") }, "a.png", null, "");
        var saved = store.Save(okExtra, png);
        Assert.Single(saved);
        Assert.True(File.Exists(Path.Combine(root, "Main", "a.png")));

        var badMain = new PlacementResult(new[] { Path.Combine("blocked", "x") }, "b.png", null, "");
        Assert.ThrowsAny<Exception>(() => store.Save(badMain, png));
        Assert.Empty(Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void IncomingRecovery_lists_leftover_frames_and_cleans_tmp()
    {
        var s = new Settings { RootFolder = P("root") };
        var inc = Path.Combine(s.RootFolder, s.IncomingFolder);
        Directory.CreateDirectory(inc);
        File.WriteAllText(Path.Combine(inc, "2026-10-28_10-00-00.png"), "x");
        File.WriteAllText(Path.Combine(inc, "2026-10-28_10-00-01.png.tmp"), "x");
        var left = IncomingRecovery.Scan(s.RootFolder, s);
        Assert.Single(left);
        Assert.Empty(Directory.GetFiles(inc, "*.tmp"));
        Assert.Empty(IncomingRecovery.Scan(P("nowhere"), s));
    }

    [Fact]
    public void Backup_restore_never_prunes_the_restored_copy_and_ignores_unfinished_dirs()
    {
        var s = new Settings { BackupKeepDays = 2 };
        File.WriteAllText(P("settings.json"), "{\"v\":1}");
        var b = new BackupService(_dir, s);
        var d1 = b.Create(DateTime.Parse("2026-10-20 10:00:00"));
        File.WriteAllText(P("settings.json"), "{\"v\":2}");
        b.Create(DateTime.Parse("2026-10-21 10:00:00"));
        Directory.CreateDirectory(Path.Combine(_dir, "backups", "2026-10-22_10-00.tmp"));   // недоделанная копия
        Assert.Equal(2, b.List().Count);
        b.Restore(Path.GetFileName(d1), DateTime.Parse("2026-10-22 12:00:00"));
        Assert.Equal("{\"v\":1}", File.ReadAllText(P("settings.json")));
        Assert.Contains(b.List(), i => i.Name == Path.GetFileName(d1));
        Assert.Contains(b.List(), i => i.Name.StartsWith("2026-10-22_12-00"));   // страховочная копия есть
    }

    [Fact]
    public void Custom_folder_rejects_windows_reserved_names()
    {
        var s = new Settings();
        foreach (var n in new[] { "con", "NUL", "com1", "Lpt9", "aux.txt" })
            Assert.NotNull(CustomFolders.Validate(n, s));
        Assert.Null(CustomFolders.Validate("Console", s));
    }

    // ---- обновления: контрольная сумма и подпись ----

    sealed class Fake : HttpMessageHandler
    {
        public byte[] Body = Array.Empty<byte>();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Body) });
    }

    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    [Fact]
    public async Task Network_update_without_checksum_is_refused_but_local_file_is_allowed()
    {
        var http = new HttpClient(new Fake { Body = new byte[] { 1, 2, 3 } });
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateDownloader.DownloadAsync(http, new UpdateInfo(new Version(1, 4, 0), "https://x/s.exe"), P("dl"), default, ""));
        Assert.Contains("контрольную сумму", ex.Message);
        Assert.Empty(Directory.GetFiles(P("dl"), "*.exe"));

        var local = P("ShotDesk_Setup_1.4.0.exe"); File.WriteAllBytes(local, new byte[] { 9 });
        var path = await UpdateDownloader.DownloadAsync(http, new UpdateInfo(new Version(1, 4, 0), local), P("dl2"), default, "");
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Signature_is_required_for_network_when_key_is_set_and_must_match()
    {
        var body = new byte[] { 5, 6, 7, 8 };
        var http = new HttpClient(new Fake { Body = body });
        var (priv, pub) = UpdateVerifier.NewKey();
        var v = new Version(1, 4, 0);
        var sig = UpdateVerifier.Sign(priv, v, Sha(body));

        var ok = await UpdateDownloader.DownloadAsync(http, new UpdateInfo(v, "https://x/s.exe", "", Sha(body), "", sig), P("ok"), default, pub);
        Assert.True(File.Exists(ok));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateDownloader.DownloadAsync(http, new UpdateInfo(v, "https://x/s.exe", "", Sha(body)), P("u"), default, pub));   // без подписи
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateDownloader.DownloadAsync(http, new UpdateInfo(new Version(1, 5, 0), "https://x/s.exe", "", Sha(body), "", sig), P("v"), default, pub));   // подпись другой версии
        var (_, otherPub) = UpdateVerifier.NewKey();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            UpdateDownloader.DownloadAsync(http, new UpdateInfo(v, "https://x/s.exe", "", Sha(body), "", sig), P("w"), default, otherPub));   // чужой ключ
    }

    [Fact]
    public void Manifest_carries_signature_and_folder_source_reads_neighbour_manifest()
    {
        var m = UpdateChecker.ParseManifest("{\"version\":\"1.4.0\",\"url\":\"u\",\"sha256\":\"AB\",\"signature\":\"SIG\"}");
        Assert.Equal("SIG", m!.Signature);
        var folder = P("feed"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "ShotDesk_Setup_1.4.0.exe"), "x");
        File.WriteAllText(Path.Combine(folder, "version.json"), "{\"version\":\"1.4.0\",\"sha256\":\"CD\",\"signature\":\"S2\"}");
        var info = UpdateChecker.FromFolder(folder)!;
        Assert.Equal("CD", info.Sha256);
        Assert.Equal("S2", info.Signature);
    }

    [Fact]
    public void Github_release_points_to_manifest_asset()
    {
        var json = "{\"tag_name\":\"v1.4.0\",\"html_url\":\"p\",\"assets\":[{\"name\":\"ShotDesk_Setup_1.4.0.exe\",\"browser_download_url\":\"https://g/s.exe\"},{\"name\":\"version.json\",\"browser_download_url\":\"https://g/version.json\"}]}";
        var info = UpdateChecker.ParseGitHubRelease(json, out var manifest);
        Assert.Equal("https://g/s.exe", info!.DownloadUrl);
        Assert.Equal("https://g/version.json", manifest);
    }
}
