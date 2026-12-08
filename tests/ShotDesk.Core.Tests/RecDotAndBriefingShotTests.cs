using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Красный индикатор бодикамеры при большой миникарте: плашка выше и шире обычной, поэтому ищем по строке заголовка.</summary>
public class RecDotAndBriefingShotTests
{
    const double H = 1600, Step = 0.0176 * 1600;
    static bool Near(double y) => y >= 780 && y <= 795;

    [Fact]
    public void Title_line_gives_dot_row_even_when_the_plate_sits_high()
    {
        var lines = new[]
        {
            new TextLine("bodycam #100001", 787), new TextLine("bodycam #100001", 788),
            new TextLine("Rec from 2026-10-29 18:16:44", 815), new TextLine("00:26:39 с начала записи", 843),
        };
        Assert.True(Near(FrameParser.BodycamTitleY(lines, Step)!.Value));
    }

    [Fact]
    public void Title_falls_back_to_rec_from_or_counter_line_when_header_is_misread()
    {
        var recOnly = new[] { new TextLine("Бодусат #100001 x", 787), new TextLine("Rec from 2026-10-29 18:16:44", 815) };
        Assert.True(Near(FrameParser.BodycamTitleY(recOnly, Step)!.Value));
        var counterOnly = new[] { new TextLine("00:26:39 с начала записи", 843) };
        Assert.True(Near(FrameParser.BodycamTitleY(counterOnly, Step)!.Value));
        Assert.Null(FrameParser.BodycamTitleY(new[] { new TextLine("Вы вылечили Jane Roe", 1500) }, Step));
    }

    [Fact]
    public void Skin_and_orange_tones_are_not_the_recording_dot()
    {
        Assert.False(RecDotDetector.IsRed(250, 200, 156));
        Assert.False(RecDotDetector.IsRed(192, 142, 106));
        Assert.False(RecDotDetector.IsRed(220, 140, 60));
        Assert.True(RecDotDetector.IsRed(237, 58, 58));
        Assert.True(RecDotDetector.IsRed(146, 53, 53));
    }

    [Fact]
    public void Dim_pulse_phase_is_still_the_recording_dot_but_gray_plate_is_not()
    {
        Assert.True(RecDotDetector.IsRed(105, 62, 60));     // тусклая фаза, смешанная с серым фоном
        Assert.True(RecDotDetector.IsRed(150, 54, 54));
        Assert.False(RecDotDetector.IsRed(76, 77, 77));     // серый фон плашки
        Assert.False(RecDotDetector.IsRed(100, 78, 76));    // слабый красноватый оттенок фона
    }

    [Fact]
    public void Dev_build_paths_are_recognised_and_installed_path_is_not()
    {
        Assert.True(DevBuild.IsDevPath(@"C:\ShotDesk\ShotDesk\src\ShotDesk.App\bin\Debug\net8.0-windows\ShotDesk.App.exe"));
        Assert.True(DevBuild.IsDevPath(@"C:\ShotDesk\ShotDesk\src\ShotDesk.App\bin\Release\net8.0-windows\ShotDesk.exe"));
        Assert.False(DevBuild.IsDevPath(@"C:\Users\a\AppData\Local\Programs\ShotDesk\ShotDesk.exe"));
        Assert.False(DevBuild.IsDevPath(""));
    }

    [Fact]
    public void Briefing_shots_without_action_plate_go_to_briefing_not_review()
    {
        var s = new Settings();
        var planner = new PlacementPlanner(s);
        var brief = new[] { new FolderRef("Неделя_1", "Брифинг_30.10_20-00") };
        var t = new DateTime(2026, 10, 30, 20, 10, 0);
        // отмена вызова: плашки действия нет, телефон закрыт
        var cancel = planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), true, false, null), Place.City, t, 9, ActiveBriefings: brief));
        Assert.Null(cancel.ReviewReason);
        Assert.Contains(Path.Combine("Неделя_1", s.BriefingFolder, "Брифинг_30.10_20-00"), cancel.Directories);
        // телефон без вызовов, дежурства нет
        var phone = planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), true, true, null), Place.City, t, 9, ActiveBriefings: brief));
        Assert.Null(phone.ReviewReason);
        // без брифинга по-прежнему на проверку; без плашки бодикамеры тоже
        Assert.NotNull(planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), true, false, null), Place.City, t, 9)).ReviewReason);
        Assert.NotNull(planner.Plan(new PlacementRequest(new FrameAnalysis(new List<string>(), false, false, null), Place.City, t, 9, ActiveBriefings: brief)).ReviewReason);
    }
}
