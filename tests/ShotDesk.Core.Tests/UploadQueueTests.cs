using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class UploadQueueTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-upq-" + Guid.NewGuid().ToString("N"));
    readonly string _root;
    public UploadQueueTests() { _root = Path.Combine(_dir, "Shots"); Directory.CreateDirectory(_root); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string F(string rel, int size = 100)
    {
        var p = Path.Combine(_root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[size]);
        return p;
    }

    sealed class FakeCloud : ICloudProvider
    {
        public string Name => "fake";
        public Dictionary<string, long> Files = new();
        public Dictionary<string, string> Md5s = new();
        public List<string> Uploaded = new(), Folders = new();
        public Queue<CloudException> Fail = new();
        public Func<string, CloudException?>? FailFor;
        public Task<CloudAccount> GetAccountAsync(CancellationToken ct) => Task.FromResult(new CloudAccount("u", 100, 0));
        public Task EnsureFolderAsync(string d, CancellationToken ct) { Folders.Add(d); return Task.CompletedTask; }
        public Task<CloudFileInfo?> GetInfoAsync(string p, CancellationToken ct) => Task.FromResult<CloudFileInfo?>(Files.TryGetValue(p, out var s) ? new CloudFileInfo(p, false, s, Md5s.GetValueOrDefault(p), null) : null);
        public Task UploadFileAsync(string l, string r, CancellationToken ct, Action<long>? onBytes = null)
        {
            if (FailFor?.Invoke(r) is { } e) throw e;
            if (Fail.Count > 0) throw Fail.Dequeue();
            Files[r] = new FileInfo(l).Length; Uploaded.Add(r); onBytes?.Invoke(new FileInfo(l).Length); return Task.CompletedTask;
        }
        public Task<string> PublishAsync(string p, CancellationToken ct) => Task.FromResult("x");
        public Task UnpublishAsync(string p, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(string p, CancellationToken ct) => Task.CompletedTask;
    }

    UploadQueue Q() => new(Path.Combine(_dir, "q.json"));
    static Task NoDelay(TimeSpan t, CancellationToken ct) => Task.CompletedTask;

    [Fact]
    public void Remote_layout_events_at_root_and_week_report_folder()
    {
        string P(params string[] parts) => Path.Combine(new[] { _root }.Concat(parts).ToArray());
        // событие — отдельная папка в корне облака, дата dd.mm и время через двоеточие
        Assert.Equal("/ShotDesk/Прогулы 02.12 12:28/a.png", RemotePaths.For("/ShotDesk/", _root, P("30.11_06.12", "Прогулы", "Прогулы_02.12_12-28", "a.png")));
        Assert.Equal("/ShotDesk/Рация 02.12 17:49/01 Boris Lane/a.png", RemotePaths.For("/ShotDesk", _root, P("30.11_06.12", "Рация", "Рация_02.12_17-49", "01 Boris Lane", "a.png")));
        // обычные действия — в папке недели «30.11 - 06.12»
        Assert.Equal("/ShotDesk/30.11 - 06.12/Ранг_10/a.png", RemotePaths.For("/ShotDesk", _root, P("30.11_06.12", "Ранг_10", "a.png")));
        Assert.Equal("/ShotDesk/Документы/a.png", RemotePaths.For("/ShotDesk", _root, P("Документы", "a.png")));
        // корень Диска
        Assert.Equal("/Прогулы 02.12 12:28/a.png", RemotePaths.For("/", _root, P("30.11_06.12", "Прогулы", "Прогулы_02.12_12-28", "a.png")));
        Assert.Equal("/30.11 - 06.12/Ранг_10/a.png", RemotePaths.For("", _root, P("30.11_06.12", "Ранг_10", "a.png")));
        Assert.Equal("/ShotDesk/b.png", RemotePaths.For("/ShotDesk", _root, Path.Combine(_dir, "other", "b.png")));
        Assert.Equal("/ShotDesk/w", RemotePaths.DirOf("/ShotDesk/w/a.png"));
    }

    [Fact]
    public void Top_folder_of_remote_path()
    {
        Assert.Equal("/ShotDesk/Прогулы 02.12 12:28", RemotePaths.TopOf("/ShotDesk", "/ShotDesk/Прогулы 02.12 12:28/x/a.png"));
        Assert.Equal("/Прогулы 02.12 12:28", RemotePaths.TopOf("/", "/Прогулы 02.12 12:28/a.png"));
        Assert.Equal("/30.11 - 06.12", RemotePaths.TopOf("", "/30.11 - 06.12/Ранг_10/a.png"));
    }

    [Fact]
    public void Add_is_idempotent_and_persists()
    {
        var a = F("w/a.png");
        var q = Q();
        Assert.Equal(1, q.Add(new[] { (a, "/R/w/a.png") }));
        Assert.Equal(0, q.Add(new[] { (a, "/R/w/a.png") }));
        Assert.Equal(1, q.Total);
        var q2 = Q();
        Assert.Equal(1, q2.Pending);
    }

    [Fact]
    public void Corrupt_queue_file_starts_empty()
    {
        File.WriteAllText(Path.Combine(_dir, "q.json"), "{not json");
        Assert.Equal(0, Q().Total);
    }

    [Fact]
    public async Task Uploads_everything_and_creates_each_folder_once()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("w/a.png"), "/R/w/a.png"), (F("w/b.png"), "/R/w/b.png"), (F("w/x/c.png"), "/R/w/x/c.png") });
        var end = await new CloudUploader(c, q, NoDelay).RunAsync(default);
        Assert.Equal(UploadRunEnd.Finished, end);
        Assert.Equal(3, c.Uploaded.Count); Assert.Equal(3, q.Done); Assert.Equal(0, q.Pending);
        Assert.Equal(2, c.Folders.Count);
    }

    [Fact]
    public async Task Upload_waits_while_game_is_in_focus_and_continues_when_it_is_minimized()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("a.png", 10), "/R/a.png"), (F("b.png", 10), "/R/b.png") });
        int waits = 0; bool game = true; var msgs = new List<string>();
        Task Delay(TimeSpan t, CancellationToken ct) { if (++waits >= 3) game = false; return Task.CompletedTask; }
        var up = new CloudUploader(c, q, Delay) { MayUpload = () => !game };
        up.Progress += p => { if (p.Message != null) msgs.Add(p.Message); };
        var end = await up.RunAsync(default);
        Assert.Equal(UploadRunEnd.Finished, end);
        Assert.Equal(2, c.Uploaded.Count);
        Assert.Equal(3, waits);
        Assert.Equal(1, msgs.Count(m => m == CloudUploader.WaitingMessage));   // в строке состояния только один раз, а не каждые 3 с
    }

    [Fact]
    public async Task Waiting_for_game_can_be_cancelled_and_a_broken_check_does_not_block()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("a.png", 10), "/R/a.png") });
        using var cts = new CancellationTokenSource();
        Task Delay(TimeSpan t, CancellationToken ct) { cts.Cancel(); return Task.CompletedTask; }
        var up = new CloudUploader(c, q, Delay) { MayUpload = () => false };
        var end = await up.RunAsync(cts.Token);
        Assert.Equal(UploadRunEnd.Cancelled, end);
        Assert.Empty(c.Uploaded);
        var q2 = new UploadQueue(Path.Combine(_dir, "q3.json")); var c2 = new FakeCloud();
        q2.Add(new[] { (F("z.png", 10), "/R/z.png") });
        await new CloudUploader(c2, q2, NoDelay) { MayUpload = () => throw new InvalidOperationException("нет процесса") }.RunAsync(default);
        Assert.Single(c2.Uploaded);
    }

    [Fact]
    public async Task Already_uploaded_same_size_is_not_uploaded_again()
    {
        var q = Q(); var c = new FakeCloud();
        c.Files["/R/a.png"] = 100;
        q.Add(new[] { (F("a.png", 100), "/R/a.png") });
        await new CloudUploader(c, q, NoDelay).RunAsync(default);
        Assert.Empty(c.Uploaded);
        Assert.Equal(1, q.Done);
        Assert.True(q.Snapshot()[0].AlreadyThere);
    }

    [Fact]
    public async Task Same_size_but_different_md5_is_a_different_file()
    {
        var q = Q(); var c = new FakeCloud();
        c.Files["/R/a.png"] = 100; c.Md5s["/R/a.png"] = "00000000000000000000000000000000";
        q.Add(new[] { (F("a.png", 100), "/R/a.png") });
        await new CloudUploader(c, q, NoDelay).RunAsync(default);
        Assert.Empty(c.Uploaded);
        Assert.Equal(1, q.Failed);
        // тот же размер и тот же md5 — это тот же файл
        var q2 = new UploadQueue(Path.Combine(_dir, "q2.json")); var c2 = new FakeCloud();
        var local = F("b.png", 100);
        c2.Files["/R/b.png"] = 100; c2.Md5s["/R/b.png"] = FileHash.Md5(local).ToUpperInvariant();
        q2.Add(new[] { (local, "/R/b.png") });
        await new CloudUploader(c2, q2, NoDelay).RunAsync(default);
        Assert.Equal(1, q2.Done); Assert.True(q2.Snapshot()[0].AlreadyThere);
    }

    [Fact]
    public async Task Different_file_with_same_name_is_failed_not_overwritten()
    {
        var q = Q(); var c = new FakeCloud();
        c.Files["/R/a.png"] = 5;
        q.Add(new[] { (F("a.png", 100), "/R/a.png"), (F("b.png"), "/R/b.png") });
        await new CloudUploader(c, q, NoDelay).RunAsync(default);
        Assert.Equal(1, q.Failed); Assert.Equal(1, q.Done);
        Assert.Equal(5, c.Files["/R/a.png"]);
        Assert.Contains("другой файл", q.Snapshot().First(i => i.Remote == "/R/a.png").Error);
    }

    [Fact]
    public async Task Network_error_is_retried_then_succeeds()
    {
        var q = Q(); var c = new FakeCloud();
        c.Fail.Enqueue(new CloudException(CloudErrorKind.Network));
        c.Fail.Enqueue(new CloudException(CloudErrorKind.RateLimited));
        q.Add(new[] { (F("a.png"), "/R/a.png") });
        var waits = new List<TimeSpan>();
        var end = await new CloudUploader(c, q, (t, ct) => { waits.Add(t); return Task.CompletedTask; }).RunAsync(default);
        Assert.Equal(UploadRunEnd.Finished, end); Assert.Equal(1, q.Done);
        Assert.Equal(2, waits.Count); Assert.True(waits[1] > waits[0]);
    }

    [Fact]
    public async Task Network_down_for_long_pauses_queue_and_keeps_rest_pending()
    {
        var q = Q(); var c = new FakeCloud { FailFor = _ => new CloudException(CloudErrorKind.Network) };
        q.Add(new[] { (F("a.png"), "/R/a.png"), (F("b.png"), "/R/b.png") });
        var u = new CloudUploader(c, q, NoDelay);
        var end = await u.RunAsync(default);
        Assert.Equal(UploadRunEnd.Paused, end);
        Assert.Contains("интернет", u.PauseReason);
        Assert.Equal(1, q.Pending);   // второй файл не тронут
        c.FailFor = null;
        q.RetryFailed();
        Assert.Equal(UploadRunEnd.Finished, await u.RunAsync(default));
        Assert.Equal(2, q.Done);
    }

    [Fact]
    public async Task No_space_pauses_without_failing_the_file()
    {
        var q = Q(); var c = new FakeCloud { FailFor = _ => new CloudException(CloudErrorKind.NoSpace) };
        q.Add(new[] { (F("a.png"), "/R/a.png"), (F("b.png"), "/R/b.png") });
        var u = new CloudUploader(c, q, NoDelay);
        Assert.Equal(UploadRunEnd.Paused, await u.RunAsync(default));
        Assert.Contains("места", u.PauseReason);
        Assert.Equal(2, q.Pending); Assert.Equal(0, q.Failed);
        c.FailFor = null;
        Assert.Equal(UploadRunEnd.Finished, await u.RunAsync(default));
        Assert.Equal(2, q.Done);
    }

    [Fact]
    public async Task Too_large_file_fails_alone_and_others_continue()
    {
        var q = Q(); var c = new FakeCloud { FailFor = r => r.EndsWith("big.png") ? new CloudException(CloudErrorKind.TooLarge) : null };
        q.Add(new[] { (F("big.png"), "/R/big.png"), (F("ok.png"), "/R/ok.png") });
        Assert.Equal(UploadRunEnd.Finished, await new CloudUploader(c, q, NoDelay).RunAsync(default));
        Assert.Equal(1, q.Failed); Assert.Equal(1, q.Done);
    }

    [Fact]
    public async Task Missing_local_file_is_failed_quietly()
    {
        var q = Q(); var c = new FakeCloud();
        var a = F("a.png"); q.Add(new[] { (a, "/R/a.png") });
        File.Delete(a);
        Assert.Equal(UploadRunEnd.Finished, await new CloudUploader(c, q, NoDelay).RunAsync(default));
        Assert.Equal(1, q.Failed);
    }

    [Fact]
    public async Task Cancel_stops_and_keeps_queue()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("a.png"), "/R/a.png") });
        using var cts = new CancellationTokenSource(); cts.Cancel();
        Assert.Equal(UploadRunEnd.Cancelled, await new CloudUploader(c, q, NoDelay).RunAsync(cts.Token));
        Assert.Equal(1, q.Pending);
    }

    [Fact]
    public void Restart_resumes_pending_and_done_stays_done()
    {
        var q = Q();
        q.Add(new[] { (F("a.png"), "/R/a.png"), (F("b.png"), "/R/b.png") });
        q.Mark("/R/a.png", UploadState.Done);
        var again = Q();
        Assert.Equal(1, again.Done); Assert.Equal(1, again.Pending);
        again.ClearDone();
        Assert.Equal(1, again.Total);
    }

    [Fact]
    public async Task Progress_is_reported()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("a.png"), "/R/a.png") });
        var u = new CloudUploader(c, q, NoDelay);
        var seen = new List<UploadProgress>(); u.Progress += seen.Add;
        await u.RunAsync(default);
        Assert.Equal("a.png", seen[0].Current);
        Assert.Equal(1, seen[^1].Done);
    }

    [Fact]
    public async Task Byte_progress_counts_whole_run()
    {
        var q = Q(); var c = new FakeCloud();
        q.Add(new[] { (F("a.png", 100), "/R/a.png"), (F("b.png", 300), "/R/b.png") });
        var u = new CloudUploader(c, q, NoDelay);
        var seen = new List<UploadProgress>(); u.Progress += seen.Add;
        await u.RunAsync(default);
        Assert.All(seen.Where(p => p.Current != null), p => Assert.Equal(400, p.BytesTotal));
        Assert.Equal(400, seen.Max(p => p.BytesDone));
        Assert.Equal(2, seen.Max(p => p.RunDone));
        Assert.Equal(2, seen[0].RunTotal);
    }

    [Fact]
    public void Progress_text_is_compact_with_speed_and_eta()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 10, DateTimeKind.Utc);
        var p = new UploadProgress(40, 12, 0, 28, "a.png", null, 11, 40, 85L * 1024 * 1024, 310L * 1024 * 1024);
        var t = CloudSync.ProgressText(p, (now.AddSeconds(-5), 75L * 1024 * 1024), now);
        Assert.Equal("☁ 12/40 · 85/310 МБ · 2 МБ/с · ~2 мин", t);
        Assert.True(t.Length <= 45);
        var early = CloudSync.ProgressText(p, (now, 85L * 1024 * 1024), now);
        Assert.Equal("☁ 12/40 · 85/310 МБ", early);
    }
}
