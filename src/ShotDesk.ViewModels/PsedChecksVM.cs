using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Строка недели: проверка гос. структуры, переключатель «был» и ссылка на отчёт.</summary>
public sealed class PsedCheckRow : ObservableObject
{
    readonly Action<PsedCheckRow> _changed;
    bool _attended;
    string _link = "";
    string _state = "";
    public PsedCheckRow(PsedSlot slot, DateTime at, Action<PsedCheckRow> changed) { Slot = slot; At = at; _changed = changed; }
    public PsedSlot Slot { get; }
    public DateTime At { get; }
    public DateTime Date => At.Date;
    public string Org => Slot.Org;
    static readonly string[] Days = { "Воскресенье", "Понедельник", "Вторник", "Среда", "Четверг", "Пятница", "Суббота" };
    public string DayText => Days[(int)At.DayOfWeek];
    public string TimeText => At.ToString("HH:mm", CultureInfo.InvariantCulture) + " МСК";
    public string DateText => At.ToString("dd.MM", CultureInfo.InvariantCulture);
    public bool Attended { get => _attended; set { if (Set(ref _attended, value)) _changed(this); } }
    public string Link { get => _link; set { if (Set(ref _link, value ?? "")) _changed(this); } }
    /// <summary>«Скоро», «идёт», «прошла» — подсказка рядом со временем.</summary>
    public string State { get => _state; set => Set(ref _state, value); }
    public void Load(bool attended, string link) { _attended = attended; _link = link; Raise(nameof(Attended)); Raise(nameof(Link)); }
}

/// <summary>Меню «Проверки гос. структур» (PSED): недельное расписание с отметкой «был / не был».</summary>
public sealed class PsedChecksVM : ObservableObject
{
    readonly ScheduleStore _store;
    readonly Func<DateTime> _now;
    readonly Action? _changed;
    bool _loading;
    string _summary = "";

    public PsedChecksVM(ScheduleStore store, Func<DateTime> now, Action? changed = null)
    {
        _store = store; _now = now; _changed = changed;
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
        var monday = TimeRules.MondayOf(now());
        foreach (var slot in PsedChecks.Week) Rows.Add(new PsedCheckRow(slot, slot.At(monday), OnRowChanged));
        Reload();
        Refresh(now());
    }

    public ObservableCollection<PsedCheckRow> Rows { get; } = new();
    public ICommand CloseCommand { get; }
    public event Action? CloseRequested;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Hint => $"Время по МСК. Напоминания приходят за {string.Join(" и за ", PsedChecks.RemindBefore.OrderByDescending(x => x))} минут, пока запущена игра. Для нормы нужно проверок: {PsedChecks.Need} из {PsedChecks.Week.Length}.";

    void Reload()
    {
        _loading = true;
        try
        {
            var saved = _store.PsedChecksSnapshot();
            foreach (var r in Rows)
            {
                var c = saved.FirstOrDefault(x => x.Date.Date == r.Date && x.Org == r.Org);
                r.Load(c?.Attended ?? false, c?.Link ?? "");
            }
        }
        finally { _loading = false; }
    }

    void OnRowChanged(PsedCheckRow r)
    {
        if (_loading) return;
        _store.SetPsedCheck(r.Date, r.Org, r.Attended, r.Link);
        Refresh(_now());
        _changed?.Invoke();
    }

    /// <summary>Раз в секунду: состояния строк и итог недели.</summary>
    public void Refresh(DateTime now)
    {
        foreach (var r in Rows)
        {
            var m = (r.At - now).TotalMinutes;
            r.State = r.Attended ? "был" : m > 0 ? (m <= 30 ? $"через {(int)Math.Ceiling(m)} мин" : "") : m > -60 ? "идёт" : "прошла";
        }
        int n = Rows.Count(r => r.Attended);
        Summary = n >= PsedChecks.Need ? $"Отмечено {n} из {PsedChecks.Need} · норма выполнена" : $"Отмечено {n} из {PsedChecks.Need} · осталось {PsedChecks.Need - n}";
    }
}
