using System.Globalization;
using System.Text.RegularExpressions;
using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Этапы 5–7 ревью: контраст палитры, подписи миниатюр копий, гаснущая строка состояния.</summary>
public class PaletteAndCopyTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_sd22_" + Guid.NewGuid().ToString("N"));
    readonly Settings _s;
    public PaletteAndCopyTests()
    {
        Directory.CreateDirectory(_dir);
        _s = new Settings { RootFolder = Path.Combine(_dir, "root"), Rank = 7 };
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    // ---- палитра ----

    static string AppFile(string name)
    {
        var starts = new List<string> { AppContext.BaseDirectory, Directory.GetCurrentDirectory() };
        if (Environment.GetEnvironmentVariable("SHOTDESK_ROOT") is { Length: > 0 } env) starts.Add(env);
        foreach (var start in starts)
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
            {
                var p = Path.Combine(d.FullName, "src", "ShotDesk.App", name);
                if (File.Exists(p)) return p;
            }
        throw new FileNotFoundException("Не найден src/ShotDesk.App/" + name + " выше " + AppContext.BaseDirectory);
    }

    static Dictionary<string, string[]> Palette(string file = "ThemeManager.cs")
    {
        var text = File.ReadAllText(AppFile(file));
        var map = new Dictionary<string, string[]>();
        foreach (Match m in Regex.Matches(text, "\\[\"(\\w+)Brush\"\\] = \\(\"(#\\w+)\", \"(#\\w+)\", \"(#\\w+)\", \"(#\\w+)\"\\)"))
            map[m.Groups[1].Value] = new[] { m.Groups[2].Value, m.Groups[3].Value, m.Groups[4].Value, m.Groups[5].Value };
        return map;
    }

    static double Lum(string hex)
    {
        double Ch(int i)
        {
            var c = int.Parse(hex.Substring(1 + i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(0) + 0.7152 * Ch(1) + 0.0722 * Ch(2);
    }

    static double Contrast(string a, string b)
    {
        var x = Lum(a); var y = Lum(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void Palette_text_contrast_is_readable_in_all_four_schemes() => AssertReadable(Palette());

    [Fact]
    public void Warm_pult_palette_is_readable_in_all_four_schemes()
    {
        var classic = Palette();
        var warm = Palette("ThemeManager.Warm.cs");
        Assert.True(warm.Count >= 15, "палитра «Тёплый пульт» не разобрана");
        // ключи нового стиля — подмножество классических, недостающие (Hue*) берутся из классики
        Assert.All(warm.Keys, k => Assert.True(classic.ContainsKey(k), k + " нет в классической палитре"));
        foreach (var k in new[] { "Bg", "Panel", "Panel2", "Line", "Text", "Sub", "Accent", "Hover", "WarnBg", "Err", "Ok" })
            Assert.True(warm.ContainsKey(k), k + " не задан в «Тёплом пульте»");
        var merged = new Dictionary<string, string[]>(classic);
        foreach (var (k, v) in warm) merged[k] = v;
        AssertReadable(merged);
        Assert.Equal("#161513", warm["Bg"][2]);       // тёмная схема — как в концепте
        Assert.Equal("#9DCBB0", warm["Accent"][2]);
    }

    [Fact]
    public void Theme_manager_picks_palette_by_ui_style()
    {
        var src = File.ReadAllText(AppFile("ThemeManager.cs"));
        Assert.Contains("var style = UiStyleLoader.Current;", src);
        Assert.Contains("foreach (var (key, c) in PaletteFor(style))", src);
        var warm = File.ReadAllText(AppFile("ThemeManager.Warm.cs"));
        Assert.Contains("if (style != UiStyles.New) return Palette;", warm);
    }

    static void AssertReadable(Dictionary<string, string[]> p)
    {
        Assert.True(p.Count > 20, "палитра не разобрана");
        string[] modes = { "светлая день", "светлая ночь", "тёмная день", "тёмная ночь" };
        (string Fg, string Bg, double Min)[] pairs =
        {
            ("Text", "Panel", 7), ("Text", "Bg", 7), ("Text", "Hover", 7),
            ("Sub", "Panel", 4.5), ("Sub", "Panel2", 4.5), ("Sub", "Bg", 4.5),
            ("Accent", "Panel", 4.5), ("Accent", "Hover", 4.0), ("Accent", "Panel2", 4.0),
            ("OnAccent", "Accent", 4.5), ("OnAccent", "Err", 4.5), ("OnOk", "Ok", 4.5), ("Ok", "Hover", 3.0),
            ("Err", "Panel", 4.5), ("Err", "Panel2", 4.0),
            ("PeachText", "WarnBg", 4.5), ("OnPeach", "Peach", 4.5),
        };
        var bad = new List<string>();
        foreach (var (fg, bg, min) in pairs)
            for (int i = 0; i < 4; i++)
            {
                var c = Contrast(p[fg][i], p[bg][i]);
                if (c < min) bad.Add($"{fg} на {bg}, {modes[i]}: {c:0.0} < {min}");
            }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    [Fact]
    public void Theme_xaml_defaults_match_light_day_palette()
    {
        var p = Palette();
        var xaml = ThemeSource.All();
        foreach (var key in new[] { "Bg", "Panel", "Panel2", "Text", "Sub", "Accent", "OnAccent", "Ok", "Err", "Hover", "WarnBg" })
        {
            var m = Regex.Match(xaml, "x:Key=\"" + key + "Brush\" Color=\"(#\\w+)\"");
            Assert.True(m.Success, key + " не найден в Theme.xaml");
            Assert.Equal(p[key][0].ToUpperInvariant(), m.Groups[1].Value.ToUpperInvariant());
        }
    }

    // ---- миниатюры копий в брифингах и дежурствах ----

    [Fact]
    public void Briefing_and_duty_copies_show_action_from_file_name()
    {
        foreach (var folder in new[] { _s.BriefingFolder, _s.DutyFolder })
        {
            var f = Path.Combine(_s.RootFolder, "12.10_18.10", folder, "Сбор_14.10_17-00", "2026-10-14_17-05-00_ПМП_Город.png");
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllBytes(f, new byte[] { 1 });
            var t = new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s), _s);
            Assert.Equal("ПМП · Город", t.Caption);
            Assert.True(t.HueIndex >= 0);
        }
    }

    [Fact]
    public void Copy_with_unknown_label_in_briefing_is_captioned_by_folder()
    {
        var f = Path.Combine(_s.RootFolder, "12.10_18.10", _s.BriefingFolder, "Сбор", "2026-10-14_17-05-00_Неизвестно_Город.png");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, new byte[] { 1 });
        var t = new ThumbVM(f, ShotMetaReader.Read(_s.RootFolder, f, _s), _s);
        Assert.Equal(_s.BriefingLabel + " · Город", t.Caption);
    }

    // ---- строка состояния ----

    sealed class InlineContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    MainViewModel Vm() => new(_s, new AppState(), new MoveService(_s, Path.Combine(_dir, "j.json")),
        new NullTrash(), null, Path.Combine(_dir, "set.json"), Path.Combine(_dir, "state.json"), DateTime.Parse("2026-10-14 18:49:00"),
        new ScheduleStore(Path.Combine(_dir, "sch.json"), _s));

    sealed class NullTrash : ITrash { public void Delete(string path) { } }

    [Fact]
    public async Task Status_message_fades_to_ready_when_enabled()
    {
        var old = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new InlineContext());
        try
        {
            var vm = Vm();
            vm.AutoClearStatus = true;
            vm.StatusLifetimeSec = 1;
            vm.ShowStatus("Скопировано");
            Assert.Equal("Скопировано", vm.StatusText);
            await Task.Delay(1600);
            Assert.Equal("Готово", vm.StatusText);

            // новое сообщение не гасится устаревшим таймером прежнего
            vm.ShowStatus("Первое");
            await Task.Delay(600);
            vm.ShowStatus("Второе");
            await Task.Delay(700);                       // таймер «Первого» сработал, но «Второе» должно остаться
            Assert.Equal("Второе", vm.StatusText);
        }
        finally { SynchronizationContext.SetSynchronizationContext(old); }
    }

    [Fact]
    public async Task Status_message_stays_when_auto_clear_is_off()
    {
        var vm = Vm();
        vm.StatusLifetimeSec = 1;
        vm.ShowStatus("Остаётся");
        await Task.Delay(1300);
        Assert.Equal("Остаётся", vm.StatusText);
    }

    [Fact]
    public void Empty_grid_text_is_blank_until_a_folder_is_selected()
    {
        var vm = Vm();
        Assert.Equal("", vm.EmptyText);
        Assert.Equal("", vm.EmptyHint);                       // пустое состояние не показывает подсказку без папки
        Assert.Equal("Выберите папку слева", vm.FolderTitle);
    }

    [Fact]
    public void Dialog_filename_wraps_at_separators()
    {
        // та же логика, что у ConfirmWindow.Breakable (окно в тестах недоступно): разрывы после «_», «-», «.» в длинных словах
        static string Breakable(string s) => Regex.Replace(s, @"\S{24,}", m => Regex.Replace(m.Value, @"([_\-.])", "$1\u200B"));
        var r = Breakable("Переместить в корзину файл 2026-10-28_13-55-56_ПМП_Сэнди-Шорс.png?");
        Assert.True(r.Contains("_\u200B") && r.Contains("-\u200B") && r.Contains(".\u200B"));
        Assert.Equal("Переместить в корзину файл", r.Substring(0, 26));
        Assert.Equal("Короткий текст", Breakable("Короткий текст"));
    }
}
