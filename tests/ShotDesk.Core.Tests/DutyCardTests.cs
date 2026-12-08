using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class DutyCardTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_dc_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    readonly ScheduleStore _store;
    static readonly DateTime Now = DateTime.Parse("2026-10-15 20:14:30");
    public DutyCardTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        _store = new ScheduleStore(Path.Combine(_dir, "schedule.json"), _s);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Without_duty_card_is_idle()
    {
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.False(c.HasDuty);
        Assert.True(c.NoDuty);
        Assert.Equal("—", c.Remaining);
        Assert.Empty(c.Cells);
        Assert.False(string.IsNullOrEmpty(c.SubText));
    }

    [Fact]
    public void Active_duty_shows_remaining_end_place_and_slots()
    {
        _store.AddDuty(DateTime.Parse("2026-10-15 19:00:00"), DateTime.Parse("2026-10-15 21:00:00"), 10, 4, true, null, Place.SandyShores);
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.True(c.HasDuty);
        Assert.Equal("0:45:30", c.Remaining);
        Assert.Equal("осталось · до 21:00", c.SubText);
        Assert.Equal("Сэнди-Шорс", c.PlaceText);
        Assert.False(c.IsNightShift);
        Assert.Equal(12, c.Cells.Count);
        Assert.Single(c.Cells.Where(x => x.State == "next"));
        Assert.Equal("через 6 мин", c.NextText);       // слот 20:20, до него 5,5 мин, округляется вверх
    }

    [Fact]
    public void Idle_card_without_duties_says_so()
    {
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.Equal("Сейчас не идёт", c.IdleTitle);
        Assert.Equal("Дежурств ещё не было", c.IdleDetail);
    }

    [Fact]
    public void Idle_card_shows_the_latest_duty()
    {
        _store.AddDuty(DateTime.Parse("2026-10-15 15:00:00"), DateTime.Parse("2026-10-15 16:00:00"), 10, 4, true, null, Place.SandyShores);
        _store.AddDuty(DateTime.Parse("2026-10-13 12:00:00"), DateTime.Parse("2026-10-13 13:00:00"));
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.Equal("Сейчас не идёт", c.IdleTitle);
        Assert.Equal("Последнее: сегодня 15:00–16:00 · Сэнди-Шорс · принято 0 из 6", c.IdleDetail);
    }

    [Fact]
    public void Idle_card_shows_a_duty_of_a_past_week_by_date()
    {
        _store.AddDuty(DateTime.Parse("2026-10-08 12:00:00"), DateTime.Parse("2026-10-08 13:00:00"));
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.Equal("Последнее: 08.10 12:00–13:00 · Город · принято 0 из 6", c.IdleDetail);
    }

    [Theory]
    [InlineData("2026-10-15 21:00:00", "Начнётся в 21:00", "через 46 мин · Город")]
    [InlineData("2026-10-16 13:00:00", "Начнётся завтра в 13:00", "через 16 ч 46 мин · Город")]
    [InlineData("2026-10-18 13:00:00", "Начнётся 18.10 в 13:00", "через 64 ч 46 мин · Город")]
    public void Idle_card_prefers_the_planned_duty(string start, string title, string detail)
    {
        _store.AddDuty(DateTime.Parse("2026-10-15 15:00:00"), DateTime.Parse("2026-10-15 16:00:00"));
        var from = DateTime.Parse(start);
        _store.AddDuty(from, from.AddHours(1));
        var c = new DutyCardVM(_s, _store);
        c.Update(Now);
        Assert.Equal(title, c.IdleTitle);
        Assert.Equal(detail, c.IdleDetail);
    }

    [Fact]
    public void Arc_matches_fraction_and_clamps()
    {
        var (a0, x0, y0) = DutyCardVM.Arc(0);
        Assert.Equal(20, x0); Assert.Equal(104, y0);
        var (a, x, y) = DutyCardVM.Arc(0.5);
        Assert.Equal(110, x, 1); Assert.Equal(14, y, 1);
        Assert.StartsWith("M20,104 A90,90 0 0 1 110,14", a);
        var (_, x1, y1) = DutyCardVM.Arc(1.7);
        Assert.Equal(200, x1, 1); Assert.Equal(104, y1, 1);
        Assert.Equal("1:05:09", DutyCardVM.Hms(TimeSpan.FromSeconds(3909)));
        Assert.Equal("0:00:00", DutyCardVM.Hms(TimeSpan.FromSeconds(-5)));
    }

    [Fact]
    public void Night_duty_and_pause_are_marked()
    {
        var night = DateTime.Parse("2026-10-15 23:30:00");
        var d = _store.AddDuty(DateTime.Parse("2026-10-15 23:00:00"), DateTime.Parse("2026-10-16 01:00:00"));
        var c = new DutyCardVM(_s, _store);
        c.Update(night);
        Assert.True(c.IsNightShift);
        _store.Pause(d, night);
        c.Update(night);
        Assert.True(c.IsPaused);
        Assert.Equal("пауза", c.NextText);
        Assert.StartsWith("пауза · до", c.SubText);
    }

    [Fact]
    public void Action_hues_are_stable_and_custom_ones_cycle()
    {
        _s.Actions.Add(new ActionDef { Id = "Quiz", Folder = "Допросы", Label = "Допрос" });
        _s.Actions.Add(new ActionDef { Id = "Tow", Folder = "Эвакуация", Label = "Эвакуация" });
        _s.Actions.Add(new ActionDef { Id = "Fix", Folder = "Ремонт", Label = "Ремонт" });
        Assert.Equal(0, ActionPalette.HueOf(_s, ActionKind.Pill));
        Assert.Equal(1, ActionPalette.HueOf(_s, ActionKind.Vaccine));
        Assert.Equal(2, ActionPalette.HueOf(_s, ActionKind.Pmp));
        Assert.Equal(3, ActionPalette.HueOf(_s, ActionKind.Cert));
        Assert.Equal(4, ActionPalette.HueOf(_s, new ActionKind("Quiz")));
        Assert.Equal(5, ActionPalette.HueOf(_s, new ActionKind("Tow")));
        Assert.Equal(4, ActionPalette.HueOf(_s, new ActionKind("Fix")));
        Assert.Equal(ActionPalette.None, ActionPalette.HueOf(_s, null));
        Assert.Equal(2, ActionPalette.HueOfFolder(_s, "ПМП"));
        Assert.Equal(ActionPalette.None, ActionPalette.HueOfFolder(_s, "Документы"));
    }

    [Fact]
    public void Thumb_caption_and_hue_come_from_file()
    {
        var f = Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "Таблетки", "Город", "2026-10-14_17-05-00_Таблетка_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 1 });
        var t = new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s), _s);
        Assert.Equal("Таблетка · Город", t.Caption);
        Assert.Equal(0, t.HueIndex);
        Assert.True(t.HasCaption);
        var plain = new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s));
        Assert.Equal("", plain.Caption);
    }

    ThumbVM Thumb(string name, string action, string place)
    {
        var f = Path.Combine(_s.RootFolder, "12.10_18.10", "Ранг_07", "x", name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 1 });
        return new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s), _s);
    }

    [Fact]
    public void Thumbs_sort_by_time_action_and_place()
    {
        var a = Thumb("2026-10-14_17-05-00_Таблетка_Город.png", "", "");
        var b = Thumb("2026-10-14_18-05-00_Вакцина_Палето-Бэй.png", "", "");
        var c = Thumb("2026-10-14_19-05-00_Таблетка_Сэнди-Шорс.png", "", "");
        var all = new[] { a, b, c };
        Assert.Equal(new[] { c, b, a }, MainViewModel.SortThumbs(all, ThumbSort.Time, _s));
        var byAction = MainViewModel.SortThumbs(all, ThumbSort.Action, _s).ToList();
        Assert.Equal(byAction[0].Meta.Action, byAction[1].Meta.Action);   // одинаковые действия идут рядом
        Assert.True(byAction[0].SortTime > byAction[1].SortTime);        // внутри группы новые сверху
        var byPlace = MainViewModel.SortThumbs(all, ThumbSort.Place, _s).ToList();
        Assert.Equal(a, byPlace[0]);                                      // Город идёт первым
    }
}
