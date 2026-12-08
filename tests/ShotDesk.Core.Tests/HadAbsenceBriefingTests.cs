using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Проверку на прогулы забыли завершить, а начался свой брифинг: кадры окна брифинга — в брифинг.</summary>
public class HadAbsenceBriefingTests
{
    sealed class Frame : IRecognizer
    {
        public bool Phone;
        int _counter = 860;
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default)
        {
            _counter += 60;   // камера пишет: счётчик идёт вместе с часами
            return Task.FromResult(new FrameAnalysis(Array.Empty<string>(), true, Phone, _counter, null, true));
        }
    }

    [Fact]
    public async Task Briefing_window_wins_over_unfinished_absence_check()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sdabs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var s = new Settings { RootFolder = Path.Combine(dir, "root"), Department = Department.HAD };
            var store = new ScheduleStore(Path.Combine(dir, "schedule.json"), s);
            var start = DateTime.Parse("2026-11-18 18:00");
            store.StartHad(HadKind.Absence, start.AddMinutes(-45), HadRoute.LosSantos);   // не завершена
            var b = store.AddBriefing(start, 30); b.Role = BriefingRole.Organizer;
            var rec = new Frame();
            var pipe = new ShotPipeline(s, new AppState(), rec, store);

            // планшет с таблицей (без телефона) — раньше уходил «На проверку»
            var tablet = await pipe.ProcessAsync(new byte[] { 1 }, Place.City, start.AddMinutes(-15));
            Assert.False(tablet.Plan.IsReview, tablet.Plan.ReviewReason);
            Assert.Contains(tablet.Plan.Directories, d => d.Contains(s.BriefingFolder));

            // объявление в /f (телефон и камера есть) — раньше уходило в прогулы
            rec.Phone = true;
            var announce = await pipe.ProcessAsync(new byte[] { 2 }, Place.City, start.AddMinutes(-14));
            Assert.Contains(announce.Plan.Directories, d => d.Contains(s.BriefingFolder));
            Assert.DoesNotContain(announce.Plan.Directories, d => d.Contains(s.HadFolderOf(HadKind.Absence)));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Los_Santos_route_needs_20_shots()
    {
        Assert.Equal(20, HadSteps.AbsenceShots(HadRoute.LosSantos));
        Assert.Equal(12, HadSteps.AbsenceShots(HadRoute.SandyShores));
        Assert.Equal(12, HadSteps.AbsenceShots(HadRoute.Paleto));
    }
}
