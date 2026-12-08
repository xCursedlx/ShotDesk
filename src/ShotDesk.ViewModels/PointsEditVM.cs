using System.Collections.ObjectModel;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed class PointRowVM : ObservableObject
{
    int _value;
    public PointRowVM(string key, string title, int value) { Key = key; Title = title; _value = value; }
    public string Key { get; }
    public string Title { get; }
    public int Value { get => _value; set => Set(ref _value, value); }
}

public sealed class CounterRowVM : ObservableObject
{
    string _title; int _points;
    public CounterRowVM(string id, string title, int points) { Id = id; _title = title; _points = points; }
    public string Id { get; }
    public string Title { get => _title; set => Set(ref _title, value); }
    public int Points { get => _points; set => Set(ref _points, value); }
}

/// <summary>Строка таблицы цен: одно действие (или смена) и цены по трём местам.</summary>
public sealed record PriceLineVM(string Title, PointRowVM City, PointRowVM Sandy, PointRowVM Paleto);

/// <summary>Правка одного профиля: цены автоматических строк и ручные счётчики.</summary>
public sealed class PointProfileVM
{
    readonly PointProfile _orig;
    public PointProfileVM(PointProfile p, Settings s)
    {
        _orig = p; Name = p.Name;
        var hidden = s.Actions.Where(a => !s.IsActionShown(a.Kind)).Select(a => $"act:{a.Id}:").ToList();
        foreach (var r in PointTable.Rows(s))
            if (!hidden.Any(h => r.Key.StartsWith(h, StringComparison.Ordinal))) Rows.Add(new PointRowVM(r.Key, r.Title, p.ValueOf(r.Key)));
        foreach (var c in p.Counters) Counters.Add(new CounterRowVM(c.Id, c.Title, c.Points));
        BuildTable(s);
    }

    /// <summary>Названия мест — заголовки столбцов таблицы цен.</summary>
    public IReadOnlyList<string> PlaceHeaders { get; private set; } = Array.Empty<string>();
    /// <summary>Цены, которые зависят от места: те же строки, что в Rows, по три в ряд.</summary>
    public List<PriceLineVM> Lines { get; } = new();
    /// <summary>Остальные цены (без места).</summary>
    public List<PointRowVM> Singles { get; } = new();

    void BuildTable(Settings s)
    {
        var places = Enum.GetValues<Place>();
        PlaceHeaders = places.Select(p => s.PlaceNames[p]).ToList();
        var order = new List<string>();
        var cells = new Dictionary<string, PointRowVM?[]>();
        foreach (var row in Rows)
        {
            var at = Array.FindIndex(places, p => row.Title.EndsWith(" · " + s.PlaceNames[p], StringComparison.Ordinal));
            if (at < 0) { Singles.Add(row); continue; }
            var title = row.Title[..^(s.PlaceNames[places[at]].Length + 3)];
            if (!cells.TryGetValue(title, out var line)) { cells[title] = line = new PointRowVM?[places.Length]; order.Add(title); }
            line[at] = row;
        }
        foreach (var title in order)
        {
            var c = cells[title];
            if (c.All(x => x != null)) Lines.Add(new PriceLineVM(title, c[0]!, c[1]!, c[2]!));
            else Singles.AddRange(c.OfType<PointRowVM>());   // неполный ряд не прячем
        }
    }
    public string Name { get; }
    public ObservableCollection<PointRowVM> Rows { get; } = new();
    public ObservableCollection<CounterRowVM> Counters { get; } = new();

    public string? Validate()
    {
        if (Rows.Any(r => r.Value < 0) || Counters.Any(c => c.Points < 0)) return $"Профиль «{Name}»: баллы не могут быть отрицательными.";
        if (Counters.Any(c => string.IsNullOrWhiteSpace(c.Title))) return $"Профиль «{Name}»: у одной из ручных строк нет названия.";
        return null;
    }

    public PointProfile ToProfile()
    {
        var values = new Dictionary<string, int>(_orig.Values);      // цены от удалённых действий не теряем
        foreach (var r in Rows) values[r.Key] = r.Value;
        return new PointProfile
        {
            Name = Name, Values = values,
            Counters = Counters.Select(c => new PointCounter { Id = c.Id, Title = c.Title.Trim(), Points = c.Points }).ToList(),
        };
    }
}

/// <summary>Раздел настроек «Баллы».</summary>
public sealed class PointsEditVM : ObservableObject
{
    PointProfileVM? _selected;
    Settings _s;
    string _active = "";
    int _nextCounter = 1;

    public PointsEditVM(Settings s)
    {
        _s = s;
        ResetCommand = new RelayCommand(ResetToDefaults);
        AddCounterCommand = new RelayCommand(AddCounter, () => _selected != null);
        RemoveCounterCommand = new RelayCommand<CounterRowVM>(c => { if (c != null) _selected?.Counters.Remove(c); });
        Load(s);
    }

    public ObservableCollection<PointProfileVM> Profiles { get; } = new();
    public PointProfileVM? Selected { get => _selected; set { if (Set(ref _selected, value)) ((RelayCommand)AddCounterCommand).RaiseCanExecuteChanged(); } }
    /// <summary>Профиль, по которому считается отчёт.</summary>
    public string ActiveName { get => _active; set => Set(ref _active, value); }
    /// <summary>Вернуть стандартные цены (по таблицам баллов) для обоих профилей; применится после «Сохранить».</summary>
    public System.Windows.Input.ICommand ResetCommand { get; }
    /// <summary>Спрашивает перед возвратом стандартных цен; не задано: без вопроса.</summary>
    public Func<bool>? ConfirmReset { get; set; }
    public System.Windows.Input.ICommand AddCounterCommand { get; }
    public System.Windows.Input.ICommand RemoveCounterCommand { get; }

    public void Load(Settings s)
    {
        Profiles.Clear();
        foreach (var p in s.PointProfiles) Profiles.Add(new PointProfileVM(p, s));
        ActiveName = s.ActivePointProfile;
        Selected = Profiles.FirstOrDefault(p => p.Name == s.ActivePointProfile) ?? Profiles.FirstOrDefault();
    }

    void ResetToDefaults()
    {
        if (ConfirmReset?.Invoke() == false) return;
        var wasActive = _active;
        Profiles.Clear();
        var defaults = PointTable.Defaults();
        if (_s.Department == Department.HAD) defaults.AddRange(PointTable.HadDefaults());
        if (_s.Department == Department.PSED) defaults.AddRange(PointTable.PsedDefaults());
        if (_s.Department == Department.DI) defaults.AddRange(PointTable.DiDefaults());
        foreach (var p in defaults) Profiles.Add(new PointProfileVM(p, _s));
        ActiveName = Profiles.Any(p => p.Name == wasActive) ? wasActive : PointTable.Medium;
        Selected = Profiles.FirstOrDefault(p => p.Name == ActiveName) ?? Profiles.FirstOrDefault();
    }

    void AddCounter()
    {
        if (_selected == null) return;
        string id;
        do { id = "c" + (_nextCounter++); } while (_selected.Counters.Any(c => c.Id == id));
        _selected.Counters.Add(new CounterRowVM(id, "Новая строка", 1));
    }

    public string? Validate() => Profiles.Select(p => p.Validate()).FirstOrDefault(e => e != null);

    public void Apply(Settings d)
    {
        d.PointProfiles = Profiles.Select(p => p.ToProfile()).ToList();
        d.ActivePointProfile = Profiles.Any(p => p.Name == _active) ? _active : (Profiles.FirstOrDefault()?.Name ?? PointTable.Medium);
    }
}
