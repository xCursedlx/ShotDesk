using System.Text.Json;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Исправления по ревью (этапы 2 и 3): рация, подписи, время, восстановление, журнал.</summary>
public class ReviewFixesTests
{
    sealed class Fake : IRecognizer, IChatReader
    {
        int _counter = 860;
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default)
        {
            _counter += 60;
            return Task.FromResult(new FrameAnalysis(Array.Empty<string>(), true, true, _counter, null, true));
        }
        public IReadOnlyList<TextLine> Chat = new List<TextLine>();
        public Task<IReadOnlyList<TextLine>> ReadChatAsync(byte[] png, CancellationToken ct = default) => Task.FromResult(Chat);
    }

    static async Task<HadOutcome> RunRadio(string stepLabel, IReadOnlyList<TextLine>? chat = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sdrf_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = Path.Combine(dir, "root"), Department = Department.HAD };
            var store = new ScheduleStore(Path.Combine(dir, "schedule.json"), s);
            var t = DateTime.Parse("2026-12-03 16:20");
            var e = store.StartHad(HadKind.Radio, t);
            var p = store.AddHadPerson(e, "Lina Moss", t);
            var steps = HadSteps.For(HadKind.Radio);
            store.SetHadStep(e, steps.ToList().IndexOf(stepLabel), t);
            var rec = new Fake();
            if (chat != null) rec.Chat = chat;
            var pipe = new ShotPipeline(s, new AppState(), rec, store);
            var r = await pipe.ProcessAsync(new byte[] { 1 }, Place.City, t.AddMinutes(2));
            if (chat == null) Assert.False(r.Plan.IsReview, r.Plan.ReviewReason);
            else Assert.True(r.Plan.IsReview, "ответ в скобках уходит «На проверку»");
            return store.Data.HadEvents[0].People[0].Outcome;
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Radio_step_10_20_marks_person_answered_even_if_chat_not_recognized()
    {
        Assert.Equal(HadOutcome.Answered, await RunRadio("10-20"));
        Assert.Equal(HadOutcome.Answered, await RunRadio("10-4"));
    }

    [Fact]
    public async Task Radio_step_answer_alone_does_not_change_status()
    {
        Assert.Equal(HadOutcome.Pending, await RunRadio("Ответ"));
    }

    [Fact]
    public async Task Radio_ooc_reply_is_not_counted_as_answer()
    {
        var chat = new List<TextLine> { new("[14:31:26] [Фракция] [PM] Фельдшер Lina Moss #100002: (( Я ))", 130) };
        Assert.Equal(HadOutcome.Pending, await RunRadio("10-20", chat));
    }

    [Fact]
    public void Time_range_shows_end_date_when_event_crosses_midnight()
    {
        var a = DateTime.Parse("2026-12-02 17:49");
        Assert.Equal("02.12 17:49–19:00", TimeText.Range(a, DateTime.Parse("2026-12-02 19:00")));
        Assert.Equal("02.12 17:49 – 03.12 17:21", TimeText.Range(a, DateTime.Parse("2026-12-03 17:21")));
    }

    [Fact]
    public void Had_caption_keeps_dashes_inside_the_step()
    {
        var s = new Settings();
        Assert.Equal("Рация · 10-20", HadNaming.Caption("Рация-10-20", s));
        Assert.Equal("Рация · Ответ 10-20", HadNaming.Caption("Рация-Ответ-10-20", s));
        Assert.Equal("Рация · Запрос отчёта", HadNaming.Caption("Рация-Запрос-отчёта", s));
        Assert.Equal("Рация · Онлайн", HadNaming.Caption("Рация-Онлайн", s));
    }

    [Fact]
    public void Restore_picks_route_by_majority_of_places_in_file_names()
    {
        var s = new Settings();
        string F(string place, int i) => $"2026-12-01_18-0{i}-00_Прогулы-Вызов_{place}.png";
        var files = new[] { F(s.PlaceNames[Place.SandyShores], 1), F(s.PlaceNames[Place.SandyShores], 2), F(s.PlaceNames[Place.City], 3) };
        Assert.Equal(HadRoute.SandyShores, ScheduleStore.RouteByMajority(files, s));
        Assert.Equal(HadRoute.LosSantos, ScheduleStore.RouteByMajority(new[] { "без_места.png" }, s));
    }

    [Fact]
    public void Computed_properties_are_not_saved_to_schedule_json()
    {
        var e = new HadEvent { Name = "Рация_02.12_17-49", Kind = HadKind.Radio, StartMsk = DateTime.Parse("2026-12-02 17:49") };
        e.People.Add(new HadPerson { Name = "Lina Moss" });
        var json = JsonSerializer.Serialize(e);
        Assert.False(json.Contains("EffectiveEnd"), json);
        Assert.False(json.Contains("CurrentPerson"), json);
        Assert.Equal("Lina Moss", JsonSerializer.Deserialize<HadEvent>(json)!.People[0].Name);
    }

    [Fact]
    public void Daily_backup_includes_review_reasons()
    {
        Assert.Contains("review.json", BackupService.Files);
    }

    [Fact]
    public void Schedule_shows_only_this_week_by_default_and_groups_had_by_kind()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sdsch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = Path.Combine(dir, "root"), Department = Department.HAD };
            var store = new ScheduleStore(Path.Combine(dir, "schedule.json"), s);
            var now = DateTime.Parse("2026-12-03 18:00");
            var old = DateTime.Parse("2026-11-25 18:00");
            var r = store.StartHad(HadKind.Radio, old); r.EndedAtMsk = old.AddMinutes(30);
            var a1 = store.StartHad(HadKind.Absence, now.AddHours(-3), HadRoute.LosSantos); a1.EndedAtMsk = now.AddHours(-2);
            var vm = new ShotDesk.ViewModels.ScheduleVM(s, store, new AppState(), () => now);
            Assert.Single(vm.HadEvents);
            Assert.Single(vm.HadAbsence);
            Assert.Empty(vm.HadRadio);
            vm.OnlyThisWeek = false;
            Assert.Equal(2, vm.HadEvents.Count);
            Assert.Single(vm.HadRadio);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
