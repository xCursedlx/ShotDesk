using System;
using System.IO;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;
public class PhoneAndPrepFrameTests
{
    [Fact]
    public void Four_part_version_is_newer_than_three_part()
    {
        Assert.True(UpdateChecker.TryParseVersion("1.5.4.1", out var v));
        Assert.True(v > new Version(1, 5, 4));
        Assert.True(UpdateChecker.TryParseVersion("v1.5.5", out var w));
        Assert.True(w > v);
    }
}

public class PrepFrameTests
{
    static PlacementResult Plan(bool bodycam, bool beforeStart, bool hasList = true)
    {
        var s = new Settings { Department = Department.HAD };
        var folders = hasList ? new[] { new FolderRef("09.11-15.11", "Брифинг_11.11_12-30") } : null;
        return new PlacementPlanner(s).Plan(new PlacementRequest(new FrameAnalysis(Array.Empty<string>(), bodycam, false),
            Place.City, new DateTime(2026, 11, 11, 12, 11, 26), 9, null, null, null, 0, null, folders, beforeStart));
    }

    [Fact]
    public void Prep_tablet_shot_without_bodycam_goes_to_briefing()
    {
        var p = Plan(bodycam: false, beforeStart: true);
        Assert.False(p.IsReview);
        Assert.Contains("Брифинг_11.11_12-30", p.Directories[0]);
    }

    [Fact]
    public void After_start_shot_without_bodycam_still_goes_to_review()
        => Assert.True(Plan(bodycam: false, beforeStart: false).IsReview);

    [Fact]
    public void Prep_window_without_any_briefing_goes_to_review()
        => Assert.True(Plan(bodycam: false, beforeStart: false, hasList: false).IsReview);

    sealed class NoDotFake : IRecognizer
    {
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) =>
            Task.FromResult(new FrameAnalysis(Array.Empty<string>(), true, false, 860, null, false));   // плашка есть, индикатора нет (закрыт планшетом)
    }

    /// <summary>Подготовка к брифингу: планшет закрывает индикатор записи, кадр не должен уходить «На проверку» как «камера выключена».</summary>
    [Fact]
    public async Task Briefing_prep_frame_with_hidden_rec_dot_is_not_sent_to_review()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd101_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = Path.Combine(dir, "root"), Department = Department.HAD, VerifyBodycamRunning = true, VerifyRecordingDot = true };
            var store = new ScheduleStore(Path.Combine(dir, "schedule.json"), s);
            var start = DateTime.Parse("2026-11-11 12:30");
            var b = store.AddBriefing(start, 30); b.Role = BriefingRole.Organizer;
            var pipe = new ShotPipeline(s, new AppState(), new NoDotFake(), store);

            var r = await pipe.ProcessAsync(new byte[] { 1, 2, 3 }, Place.City, start.AddMinutes(-19));
            Assert.False(r.Plan.IsReview, r.Plan.ReviewReason);

            // после начала брифинга индикатор снова должен быть виден
            var r2 = await pipe.ProcessAsync(new byte[] { 1, 2, 3 }, Place.City, start.AddMinutes(5));
            Assert.True(r2.Plan.IsReview);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>Телефон узнаётся по времени и дате экрана блокировки, даже если мелкая надпись «Для разблокировки…» не прочиталась.</summary>
    [Fact]
    public void Phone_is_recognised_by_lock_screen_date_and_clock()
    {
        static TextLine L(string s) => new(s, 0);
        var none = Array.Empty<TextLine>();
        Assert.True(FrameParser.Parse(none, none, new[] { L("Среда, 11 ноября"), L("15:12") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(none, none, new[] { L("15:12") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(none, none, new[] { L("Среда, 11 ноября") }).HasPhoneWithTime);
    }

    /// <summary>Яркие обои: слово «Пятница» потеряно, надпись разблокировки не прочитана; остались «20 ноября» и «16:50».</summary>
    [Fact]
    public void Phone_is_recognised_when_weekday_is_lost_on_bright_wallpaper()
    {
        static TextLine L(string s) => new(s, 0);
        var none = Array.Empty<TextLine>();
        Assert.True(FrameParser.Parse(none, none, new[] { L("а, 20 ноября"), L("16:50"), L("Подробнее"), L("К колесу") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(none, none, new[] { L("20 ноября") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(none, none, new[] { L("00:55 ОСТАЛОСЬ"), L("К колесу") }).HasPhoneWithTime);
    }

    [Fact]
    public void Radio_circle_has_answer_step_after_10_20()
    {
        var steps = HadSteps.For(HadKind.Radio);
        Assert.Equal(new[] { "Онлайн", "Вызов", "Ответ", "10-20", "Ответ 10-20", "10-4", "Запрос отчёта" }, steps);
        Assert.True(HadSteps.ReadsChat(HadKind.Radio, "Ответ 10-20"));
        Assert.True(HadSteps.NeedsPhone(HadKind.Radio, "Ответ 10-20"));
    }

    /// <summary>Реальный случай: OCR прочитал время «17:13» как «17013», но дата и «для разблокировки» прочитаны.</summary>
    [Fact]
    public void Phone_is_recognised_when_ocr_reads_clock_colon_as_zero()
    {
        static TextLine L(string s) => new(s, 0);
        var none = Array.Empty<TextLine>();
        var real = new[] { L("б"), L("Вылечить"), L("Среда, 11 ноября"), L("17013"), L("Солнечно, 120"), L("для разблокировки"), L("нажмите на экран") };
        Assert.True(FrameParser.Parse(none, none, real).HasPhoneWithTime);
        Assert.True(FrameParser.Parse(none, none, new[] { L("Среда, 11 ноября"), L("нажмите на экран") }).HasPhoneWithTime);
        Assert.True(FrameParser.Parse(none, none, new[] { L("17.13"), L("для разблокировки") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(none, none, new[] { L("Вылечить"), L("5"), L("Таблетка") }).HasPhoneWithTime);
    }
}
