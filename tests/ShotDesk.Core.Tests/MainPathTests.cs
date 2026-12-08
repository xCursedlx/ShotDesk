using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class MainPathTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_mp_" + Guid.NewGuid().ToString("N"));
    public MainPathTests() { Directory.CreateDirectory(_dir); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class Fake : IRecognizer
    {
        public Func<FrameAnalysis> Result = () => new FrameAnalysis(new[] { "Вы вылечили #1" }, true, false);
        public Task<FrameAnalysis> AnalyzeAsync(byte[] png, CancellationToken ct = default) => Task.FromResult(Result());
    }

    [Fact]
    public void Settings_with_missing_or_empty_place_names_are_completed_on_load()
    {
        var path = Path.Combine(_dir, "settings.json");
        File.WriteAllText(path, "{\"PlaceNames\":{\"City\":\"\"}}");
        var s = Settings.LoadOrCreate(path);
        foreach (var p in Enum.GetValues<Place>()) Assert.False(string.IsNullOrWhiteSpace(s.PlaceNames[p]));
        Assert.Equal("Город", s.PlaceNames[Place.City]);

        var planner = new PlacementPlanner(s);   // раскладка и «На проверку» больше не падают
        Assert.True(planner.PlanReview(DateTime.Parse("2026-10-14 18:49:00"), Place.Paleto, null, "x").IsReview);
    }

    [Fact]
    public async Task Pipeline_survives_two_shots_while_schedule_is_edited_in_parallel()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
        var schedule = new ScheduleStore(Path.Combine(_dir, "schedule.json"), s);
        var pipe = new ShotPipeline(s, new AppState(), new Fake(), schedule);
        var t0 = DateTime.Parse("2026-10-14 18:49:00");
        var stop = false;
        var editor = Task.Run(() =>
        {
            for (int i = 0; i < 150 && !stop; i++)
            {
                var b = schedule.AddBriefing(t0.AddMinutes(-5), 30);
                schedule.RemoveBriefing(b);
            }
        });
        var shots = Enumerable.Range(0, 20).Select(i =>
            Task.Run(() => pipe.ProcessAsync(new byte[] { (byte)i }, Place.City, t0.AddSeconds(i)))).ToArray();
        var results = await Task.WhenAll(shots);
        stop = true;
        await editor;
        Assert.Equal(20, results.Count(r => r.SavedPaths.Count >= 1));
        Assert.Empty(Directory.GetFiles(Path.Combine(s.RootFolder, s.IncomingFolder)));
    }
}
