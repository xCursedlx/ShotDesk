using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Разделы «Напоминания» и «Действия и баллы»: поле-счётчик, плашки в карточках действий, возврат цен.</summary>
public sealed class SettingsRemindActionsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-ra-" + Guid.NewGuid().ToString("N"));
    public SettingsRemindActionsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    SettingsVM Vm(Settings? s = null) =>
        new(s ?? new Settings { RootFolder = Path.Combine(_dir, "root") }, Path.Combine(_dir, "settings.json"), null);

    [Theory]
    [InlineData(5, 1, 1, 60, 6)]
    [InlineData(1, -1, 1, 60, 1)]
    [InlineData(60, 5, 1, 60, 60)]
    [InlineData(0, -5, 0, 3600, 0)]
    [InlineData(int.MaxValue, 5, 0, 100, 100)]
    public void Stepper_stays_in_range(int value, int delta, int min, int max, int expected) =>
        Assert.Equal(expected, NumberSteps.Next(value, delta, min, max));

    [Theory]
    [InlineData(0, 1, 2)]    // 0 или 2..260: единицы не бывает
    [InlineData(2, -1, 0)]
    [InlineData(2, 1, 3)]
    [InlineData(0, -1, 0)]
    public void Stepper_jumps_over_the_forbidden_gap(int value, int delta, int expected) =>
        Assert.Equal(expected, NumberSteps.Next(value, delta, 0, 260, 2));

    [Fact]
    public void Every_plate_sits_in_the_card_of_its_action()
    {
        var vm = Vm();
        Assert.All(vm.Actions, a => Assert.All(a.Plates, r => Assert.Equal(a.Id, r.Action.Id)));
        Assert.Equal(vm.Rules.Count, vm.Actions.Sum(a => a.Plates.Count) + vm.OrphanRules.Count);
        Assert.False(vm.HasChanges);
        vm.Actions[0].IsExpanded = true;                       // раскрыть карточку — не изменение
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public void Plate_can_be_added_moved_and_removed_from_cards()
    {
        var vm = Vm();
        var from = vm.Actions[0]; var to = vm.Actions[1];
        var before = from.Plates.Count;
        vm.AddPlateCommand.Execute(from);
        var plate = from.Plates.Last();
        Assert.Equal(before + 1, from.Plates.Count);
        Assert.Same(plate, vm.Rules.Last());
        plate.Action = to.Kind;
        Assert.DoesNotContain(plate, from.Plates);
        Assert.Contains(plate, to.Plates);
        Assert.True(to.IsExpanded);
        Assert.Contains($"плашек: {to.Plates.Count}", to.Summary);
        vm.RemoveRuleCommand.Execute(plate);
        Assert.DoesNotContain(plate, to.Plates);
    }

    [Fact]
    public void Plate_of_unknown_action_is_not_hidden()
    {
        var s = new Settings { RootFolder = Path.Combine(_dir, "root") };
        s.PlateRules.Add(new PlateRule { Text = "Вы что-то сделали", Action = new ActionKind("gone") });
        var vm = Vm(s);
        Assert.True(vm.HasOrphanRules);
        Assert.Equal("Вы что-то сделали", Assert.Single(vm.OrphanRules).Text);
        vm.OrphanRules[0].Action = vm.Actions[0].Kind;
        Assert.False(vm.HasOrphanRules);
    }

    [Fact]
    public void New_action_opens_its_card()
    {
        var vm = Vm();
        vm.AddActionCommand.Execute(null);
        Assert.True(vm.Actions.Last().IsExpanded);
        Assert.Contains("плашек нет", vm.Actions.Last().Summary);
    }

    [Fact]
    public void Price_table_shows_every_price_exactly_once()
    {
        var vm = Vm();
        foreach (var profile in vm.Points.Profiles)
        {
            var shown = profile.Lines.SelectMany(l => new[] { l.City, l.Sandy, l.Paleto }).Concat(profile.Singles).ToList();
            Assert.Equal(profile.Rows.Count, shown.Count);
            Assert.Equal(profile.Rows.Count, shown.Distinct().Count());
            Assert.Equal(3, profile.PlaceHeaders.Count);
            Assert.NotEmpty(profile.Lines);
            Assert.All(profile.Lines, l => Assert.Equal($"{l.Title} · {profile.PlaceHeaders[1]}", l.Sandy.Title));
        }
    }

    [Fact]
    public void Standard_prices_come_back_only_after_yes()
    {
        var vm = Vm();
        var row = vm.Points.Selected!.Rows[0];
        var standard = row.Value;
        row.Value = standard + 7;
        var answer = false;
        vm.ConfirmFunc = _ => answer;
        vm.Points.ResetCommand.Execute(null);
        Assert.Equal(standard + 7, vm.Points.Selected!.Rows[0].Value);
        answer = true;
        vm.Points.ResetCommand.Execute(null);
        Assert.Equal(standard, vm.Points.Selected!.Rows[0].Value);
    }
}
