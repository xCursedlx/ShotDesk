using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PipelineTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "shotdesk_test_" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    sealed class Fake : IRecognizer
    {
        public Func<FrameAnalysis> Result = () => throw new InvalidOperationException("не задано");
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) => Task.FromResult(Result());
    }

    ShotPipeline Make(Fake f, AppState? st = null, bool recheck = false)
    {
        var s = new Settings { RootFolder = _root, Rank = 7, RecheckUnsureCameraShots = recheck };
        return new ShotPipeline(s, st ?? new AppState(), f);
    }

    [Fact]
    public async Task Accepted_Shot_Is_Saved_In_Place_And_Incoming_Is_Cleared()
    {
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false) };
        var r = await Make(f).ProcessAsync(new byte[] { 1, 2, 3 }, Place.City, DateTime.Parse("2026-10-14 18:49:00"));
        Assert.False(r.Plan.IsReview);
        Assert.Single(r.SavedPaths);
        Assert.EndsWith(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_18-49-00_Таблетка_Город.png"), r.SavedPaths[0]);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(r.SavedPaths[0]));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "В обработке")));
    }

    [Fact]
    public async Task Recognizer_Failure_Sends_Shot_To_Review_Not_Lost()
    {
        var f = new Fake();   // бросает исключение
        var r = await Make(f).ProcessAsync(new byte[] { 9 }, Place.City, DateTime.Parse("2026-10-14 18:49:00"));
        Assert.True(r.Plan.IsReview);
        Assert.Contains("На проверку", r.SavedPaths[0]);
        Assert.True(File.Exists(r.SavedPaths[0]));
    }

    [Fact]
    public async Task Counter_Lag_Alone_Does_Not_Send_Shot_To_Review()
    {
        var f = new Fake();
        var p = Make(f);
        var t0 = DateTime.Parse("2026-10-14 18:40:00");
        f.Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 100, null, true);
        await p.ProcessAsync(new byte[] { 1 }, Place.City, t0);
        f.Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 130, null, true);   // 540 с часов, +30 с счётчика
        var r = await p.ProcessAsync(new byte[] { 2 }, Place.City, t0.AddSeconds(540));
        Assert.False(r.Plan.IsReview);
        f.Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 130, null, true);   // а вот стоящий счётчик по-прежнему ловится
        var stuck = await p.ProcessAsync(new byte[] { 3 }, Place.City, t0.AddSeconds(600));
        Assert.True(stuck.Plan.IsReview);
    }

    [Fact]
    public async Task Same_Second_Twice_Does_Not_Overwrite()
    {
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false) };
        var p = Make(f);
        var t = DateTime.Parse("2026-10-14 18:49:00");
        var a = await p.ProcessAsync(new byte[] { 1 }, Place.City, t);
        var b = await p.ProcessAsync(new byte[] { 2 }, Place.City, t);
        Assert.NotEqual(a.SavedPaths[0], b.SavedPaths[0]);
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(a.SavedPaths[0]));
    }

    [Fact]
    public async Task New_Week_Button_Redirects_Sunday_Shots()
    {
        var st = new AppState();
        st.StartNewWeek(DateTime.Parse("2026-10-04 15:00:00"));
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false) };
        var r = await Make(f, st).ProcessAsync(new byte[] { 1 }, Place.City, DateTime.Parse("2026-10-04 15:30:00"));
        Assert.Contains("05.10_11.10", r.SavedPaths[0]);
    }

    static Task NoDelay(TimeSpan _) => Task.CompletedTask;

    [Fact]
    public async Task Frozen_Counter_Means_Camera_Off_And_Shot_Goes_To_Review()
    {
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 4412) };
        int looks = 0;
        var r = await Make(f, recheck: true).ProcessAsync(new byte[] { 1 }, Place.City, DateTime.Parse("2026-10-14 18:49:00"), default,
            () => { looks++; return Task.FromResult(new CameraReading(true, 4412)); }, NoDelay);
        Assert.True(r.Plan.IsReview);
        Assert.Contains("бодикамера выключена", r.Plan.ReviewReason);
        Assert.Equal(2, looks);                       // подтверждено третьим кадром
        Assert.Contains("На проверку", r.SavedPaths[0]);
    }

    [Fact]
    public async Task Running_Counter_Keeps_Shot_In_Place_And_Check_Can_Be_Disabled()
    {
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 4412) };
        var p = Make(f, recheck: true);
        int looks = 0;
        var ok = await p.ProcessAsync(new byte[] { 1 }, Place.City, DateTime.Parse("2026-10-14 18:49:00"), default,
            () => { looks++; return Task.FromResult(new CameraReading(true, 4416)); }, NoDelay);
        Assert.False(ok.Plan.IsReview);
        Assert.Equal(1, looks);                       // счётчик пошёл: хватило одного повторного чтения

        var s = new Settings { RootFolder = _root, Rank = 7, VerifyBodycamRunning = false };
        var off = await new ShotPipeline(s, new AppState(), f).ProcessAsync(new byte[] { 2 }, Place.City, DateTime.Parse("2026-10-14 19:49:00"), default,
            () => throw new InvalidOperationException("не должно вызываться"), NoDelay);
        Assert.False(off.Plan.IsReview);
    }
    // ---- сверка счётчика с прошлым показанием ----

    static FrameAnalysis Frame(int counter) => new(new[] { "Вы вылечили #1" }, true, false, counter);
    static CameraReading NotCalled() => throw new InvalidOperationException("повторное чтение не должно вызываться");

    [Fact]
    public async Task Counter_Is_Compared_With_Previous_Shot_Without_Waiting()
    {
        int sec = 0;
        var f = new Fake { Result = () => Frame(sec) };
        var p = Make(f);
        Func<Task<CameraReading>> never = () => Task.FromResult(NotCalled());
        var t0 = DateTime.Parse("2026-10-27 17:36:48");

        sec = 2768;   // первый снимок: сверить не с чем, принимается по плашке, ничего не ждём
        var a = await p.ProcessAsync(new byte[] { 1 }, Place.City, t0, default, never, _ => throw new InvalidOperationException("ждать нельзя"));
        Assert.False(a.Plan.IsReview);

        sec = 2777;   // +9 с, счётчик +9: идёт (числа из реального журнала)
        var b = await p.ProcessAsync(new byte[] { 2 }, Place.City, t0.AddSeconds(9), default, never, NoDelay);
        Assert.False(b.Plan.IsReview);

        sec = 2872;   // +96 с, +95: идёт
        var c = await p.ProcessAsync(new byte[] { 3 }, Place.City, t0.AddSeconds(105), default, never, NoDelay);
        Assert.False(c.Plan.IsReview);

        sec = 2872;   // +60 с, а счётчик стоит: камера выключена
        var d = await p.ProcessAsync(new byte[] { 4 }, Place.City, t0.AddSeconds(165), default, never, NoDelay);
        Assert.True(d.Plan.IsReview);
        Assert.Contains("бодикамера выключена", d.Plan.ReviewReason);
        Assert.Contains("На проверку", d.SavedPaths[0]);

        sec = 2872 + 40;   // +180 с, а счётчик вырос на 40: отставание кадр не отклоняет (счётчик мог замереть на лаге)
        var e = await p.ProcessAsync(new byte[] { 5 }, Place.City, t0.AddSeconds(345), default, never, NoDelay);
        Assert.False(e.Plan.IsReview);

        sec = 12;   // запись началась заново: камера включена
        var g = await p.ProcessAsync(new byte[] { 6 }, Place.City, t0.AddSeconds(400), default, never, NoDelay);
        Assert.False(g.Plan.IsReview);
    }

    [Fact]
    public async Task Monitor_Reading_Is_Used_As_Previous_Counter_And_Check_Can_Be_Disabled()
    {
        var f = new Fake { Result = () => Frame(4412) };
        var p = Make(f);
        var t0 = DateTime.Parse("2026-10-27 17:00:00");
        p.Tracker.Record(t0, 4412);   // проверка монитора увидела то же значение минутой раньше
        var r = await p.ProcessAsync(new byte[] { 1 }, Place.City, t0.AddSeconds(60), default, null, NoDelay);
        Assert.True(r.Plan.IsReview);

        var s = new Settings { RootFolder = _root, Rank = 7, VerifyBodycamRunning = false };
        var off = new ShotPipeline(s, new AppState(), f);
        off.Tracker.Record(t0, 4412);
        Assert.False((await off.ProcessAsync(new byte[] { 2 }, Place.City, t0.AddSeconds(60), default, null, NoDelay)).Plan.IsReview);
    }

    [Fact]
    public async Task Shot_without_red_dot_goes_to_review_even_if_counter_looks_fine()
    {
        var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 301, null, false) };
        var r = await Make(f).ProcessAsync(new byte[] { 1 }, Place.City, new DateTime(2026, 10, 27, 20, 5, 47));
        Assert.True(r.Plan.IsReview);
        Assert.Contains("индикатора", r.Plan.ReviewReason);
    }

    [Fact]
    public async Task Shot_with_red_dot_or_unknown_dot_is_not_rejected_by_dot()
    {
        foreach (bool? dot in new bool?[] { true, null })
        {
            var f = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 301, null, dot) };
            var r = await Make(f).ProcessAsync(new byte[] { 1 }, Place.City, new DateTime(2026, 10, 27, 20, 5, 47));
            Assert.False(r.Plan.IsReview);
        }
    }

    [Fact]
    public void Dot_detector_sees_bright_and_dim_dot_but_not_plate_background()
    {
        static byte[] Img(byte r, byte g, byte b, int redPx)
        {
            var a = new byte[400 * 4];
            for (int i = 0; i < 400; i++) { bool red = i < redPx; a[i * 4] = red ? b : (byte)54; a[i * 4 + 1] = red ? g : (byte)52; a[i * 4 + 2] = red ? r : (byte)49; a[i * 4 + 3] = 255; }
            return a;
        }
        Assert.True(RecDotDetector.HasDot(Img(237, 58, 58, 170)));    // яркая фаза
        Assert.True(RecDotDetector.HasDot(Img(146, 53, 53, 150)));    // самая тёмная фаза пульсации
        Assert.False(RecDotDetector.HasDot(Img(50, 52, 54, 400)));    // фон плашки (камера выключена)
        Assert.False(RecDotDetector.HasDot(Img(237, 58, 58, 3)));     // случайные пиксели
    }

    [Fact]
    public async Task Result_tells_whether_camera_was_seen_on_or_off()
    {
        var on = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 301, null, true) };
        Assert.True((await Make(on).ProcessAsync(new byte[] { 1 }, Place.City, new DateTime(2026, 10, 27, 20, 5, 47))).CameraOn == true);
        var off = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false, 301, null, false) };
        Assert.True((await Make(off).ProcessAsync(new byte[] { 1 }, Place.City, new DateTime(2026, 10, 27, 20, 5, 47))).CameraOn == false);
        var none = new Fake { Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, false, false) };
        Assert.Null((await Make(none).ProcessAsync(new byte[] { 1 }, Place.City, new DateTime(2026, 10, 27, 20, 5, 47))).CameraOn);
    }
}
