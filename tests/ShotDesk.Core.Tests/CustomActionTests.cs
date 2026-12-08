using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class CustomActionTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "shotdesk_act_" + Guid.NewGuid().ToString("N"));
    public CustomActionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static Settings WithCustom(Action<ActionDef> tune)
    {
        var s = new Settings();
        var d = new ActionDef { Id = "Surgery", Folder = "Операции", Label = "Операция" };
        tune(d);
        s.Actions.Add(d);
        s.PlateRules.Add(new PlateRule { Text = "Вы прооперировали", Action = d.Kind });
        return s;
    }

    static PlacementResult Plan(Settings s, string time, Place place, string plate) =>
        new PlacementPlanner(s).Plan(new PlacementRequest(new FrameAnalysis(new[] { plate }, true, false), place, DateTime.Parse(time), 7));

    [Fact]
    public void Custom_action_without_shift_and_with_own_place_folders()
    {
        var s = WithCustom(d => d.PlaceFolders = new() { [Place.Paleto] = "Север", [Place.SandyShores] = "Север" });
        var r = Plan(s, "2026-10-14 17:04:00", Place.Paleto, "Вы прооперировали #12");
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "Операции", "Север"), r.Directories[0]);
        Assert.Contains("_Операция_Палето-Бэй.png", r.FileName);
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "Операции", "Город"),
            Plan(s, "2026-10-14 17:04:00", Place.City, "Вы прооперировали #12").Directories[0]);
    }

    [Fact]
    public void Custom_action_with_shift_and_no_place_level()
    {
        var s = WithCustom(d => { d.SplitByShift = true; d.SplitByPlace = false; });
        var day = Plan(s, "2026-10-14 17:04:00", Place.City, "Вы прооперировали");
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "Операции", "День"), day.Directories[0]);
        var night = Plan(s, "2026-10-14 23:30:00", Place.City, "Вы прооперировали");
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "Операции", "Ночь"), night.Directories[0]);
    }

    [Fact]
    public void Defaults_keep_old_layout_for_builtin_actions()
    {
        var s = new Settings();
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "ПМП", "День", "Загород"),
            Plan(s, "2026-10-14 17:04:00", Place.Paleto, "Вы реанимировали").Directories[0]);
        Assert.Equal(Path.Combine("12.10_18.10", "Ранг_07", "Таблетки", "Сэнди-Шорс"),
            Plan(s, "2026-10-14 17:04:00", Place.SandyShores, "Вы вылечили").Directories[0]);
    }

    [Fact]
    public void Settings_with_custom_actions_survive_save_and_load()
    {
        var s = WithCustom(d => { d.SplitByShift = true; d.PlaceFolders = new() { [Place.City] = "Центр" }; });
        var path = Path.Combine(_dir, "s.json");
        s.Save(path);
        var back = Settings.Load(path);
        Assert.Equal(5, back.Actions.Count);
        Assert.Equal("Центр", back.PlaceFolderOf(new ActionKind("Surgery"), Place.City));
        Assert.True(back.SplitsByShift(new ActionKind("Surgery")));
        Assert.Equal(new ActionKind("Surgery"), back.PlateRules.Last().Action);
        Assert.Equal(ActionKind.Pill, back.PlateRules[0].Action);
    }

    [Fact]
    public void Old_settings_file_with_enum_rules_still_loads()
    {
        var path = Path.Combine(_dir, "old.json");
        File.WriteAllText(path, "{ \"PlateRules\": [ { \"Text\": \"Вы вылечили\", \"Action\": \"Pill\" } ], \"ActionFolders\": { \"Pill\": \"Таблетки\" } }");
        var s = Settings.Load(path);
        Assert.Equal(ActionKind.Pill, s.PlateRules[0].Action);
        Assert.Equal(4, s.Actions.Count);
    }

    [Fact]
    public void Meta_reader_finds_custom_action_by_folder_and_shift()
    {
        var s = WithCustom(d => d.SplitByShift = true);
        var root = Path.Combine(_dir, "root");
        var f = Path.Combine(root, "12.10_18.10", "Ранг_07", "Операции", "Ночь", "Город", "2026-10-14_23-30-00_Операция_Город.png");
        var m = ShotMetaReader.Read(root, f, s);
        Assert.Equal(new ActionKind("Surgery"), m.Action);
        Assert.Equal(Shift.Night, m.FolderShift);
    }

    [Fact]
    public void Mover_uses_custom_label_and_folder()
    {
        var s = WithCustom(d => d.PlaceFolders = new() { [Place.SandyShores] = "Загород" });
        var root = Path.Combine(_dir, "root");
        s.RootFolder = root;
        var src = Path.Combine(root, "12.10_18.10", "На проверку", "2026-10-14_17-04-00_Проверка_Сэнди-Шорс.png");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!); File.WriteAllBytes(src, new byte[] { 1 });
        var mv = new MoveService(s, Path.Combine(_dir, "journal.json"));
        var plan = mv.Plan(src, new MoveDraft("12.10_18.10", 7, new ActionKind("Surgery"), Place.SandyShores, null));
        Assert.True(plan.CanMove);
        Assert.EndsWith(Path.Combine("Операции", "Загород", "2026-10-14_17-04-00_Операция_Сэнди-Шорс.png"), plan.DestPath!);
        Assert.Single(plan.Notes);
    }

    [Fact]
    public void Settings_vm_adds_action_and_validates()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null);
        Assert.Equal(4, vm.Actions.Count);
        vm.AddActionCommand.Execute(null);
        Assert.Equal(5, vm.Actions.Count);
        var a = vm.Actions.Last();
        a.Label = "Допрос"; a.Folder = "Допросы"; a.SplitByShift = true;
        vm.AddRuleCommand.Execute(null);
        var rule = vm.Rules.Last(); rule.Text = "Вы допросили"; rule.Action = a.Kind;
        Assert.True(vm.TrySave(), vm.Error);
        Assert.Equal("Допросы", s.FolderOf(new ActionKind(a.Id)));
        Assert.True(s.SplitsByShift(new ActionKind(a.Id)));
        Assert.Equal(5, s.Actions.Count);
    }

    [Fact]
    public void Settings_vm_rejects_bad_action_names_and_used_removal()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        var vm = new SettingsVM(s, Path.Combine(_dir, "settings.json"), null);
        vm.Actions[0].Label = "А_Б";
        Assert.Contains("_", vm.Validate());
        vm.Actions[0].Label = "Таблетка";
        vm.Actions[1].Folder = vm.Actions[0].Folder;
        Assert.Contains("одна и та же папка", vm.Validate());
        vm.Actions[1].Folder = "Дежурства";
        Assert.Contains("служебной", vm.Validate());
        vm.Actions[1].Folder = "Вакцины";
        Assert.Equal("", vm.Validate());

        vm.RemoveActionCommand.Execute(vm.Actions[0]);            // у таблеток есть плашка
        Assert.Equal(4, vm.Actions.Count);
        Assert.Contains("используется", vm.Error);
    }
}
