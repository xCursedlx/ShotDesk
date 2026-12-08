using System.Collections.ObjectModel;
using System.Globalization;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Карточка дежурства в главном окне: циферблат, остаток времени, точки проверок.</summary>
public sealed class DutyCardVM : ObservableObject
{
    const double Cx = 110, Cy = 104, R = 90;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    readonly Settings _s;
    readonly ScheduleStore? _store;
    bool _has, _night, _paused;
    string _remaining = "—", _sub = "дежурства нет", _place = "", _next = "—", _done = "—", _idle = "";
    string _arc = "M20,104 L20,104";
    double _knobX = 20, _knobY = 104;

    public DutyCardVM(Settings s, ScheduleStore? store) { _s = s; _store = store; }

    public ObservableCollection<SlotCellVM> Cells { get; } = new();

    public bool HasDuty { get => _has; private set { if (Set(ref _has, value)) Raise(nameof(NoDuty)); } }
    public bool NoDuty => !_has;
    /// <summary>Смена этого дежурства ночная (значок луны).</summary>
    public bool IsNightShift { get => _night; private set { if (Set(ref _night, value)) Raise(nameof(IsDayShift)); } }
    public bool IsDayShift => !_night;
    public bool IsPaused { get => _paused; private set => Set(ref _paused, value); }
    public string Remaining { get => _remaining; private set => Set(ref _remaining, value); }
    public string SubText { get => _sub; private set => Set(ref _sub, value); }
    public string PlaceText { get => _place; private set => Set(ref _place, value); }
    public string NextText { get => _next; private set => Set(ref _next, value); }
    public string DoneText { get => _done; private set => Set(ref _done, value); }
    public string IdleText { get => _idle; private set => Set(ref _idle, value); }

    // ---- карточка нового стиля, когда дежурство не идёт ----
    string _idleTitle = "Сейчас не идёт", _idleDetail = "";
    /// <summary>«Сейчас не идёт» или «Начнётся в 20:00».</summary>
    public string IdleTitle { get => _idleTitle; private set => Set(ref _idleTitle, value); }
    /// <summary>Сколько осталось до запланированного или чем кончилось последнее дежурство.</summary>
    public string IdleDetail { get => _idleDetail; private set => Set(ref _idleDetail, value); }
    /// <summary>Данные дуги прогресса для Path.Data (холст 220×122).</summary>
    public string ProgressArc { get => _arc; private set => Set(ref _arc, value); }
    double _fraction;
    /// <summary>Доля прошедшего времени дежурства (0–1): полоска в компактной карточке нового стиля.</summary>
    public double Fraction { get => _fraction; private set => Set(ref _fraction, value); }
    public double KnobX { get => _knobX; private set { if (Set(ref _knobX, value)) Raise(nameof(KnobLeft)); } }
    public double KnobY { get => _knobY; private set { if (Set(ref _knobY, value)) Raise(nameof(KnobTop)); } }
    /// <summary>Положение ручки на холсте (левый верхний угол круга 18×18).</summary>
    public double KnobLeft => _knobX - 9;
    public double KnobTop => _knobY - 9;

    public static string Hms(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}";
    }

    public static (string Arc, double X, double Y) Arc(double fraction)
    {
        var f = Math.Clamp(fraction, 0, 1);
        var th = Math.PI * f;
        var x = Cx - R * Math.Cos(th);
        var y = Cy - R * Math.Sin(th);
        var start = $"M{Cx - R:0.#},{Cy:0.#}";
        if (f < 0.002) return (start + " L" + start[1..], Cx - R, Cy);
        return ($"{start} A{R:0.#},{R:0.#} 0 0 1 {x.ToString("0.##", Inv)},{y.ToString("0.##", Inv)}", x, y);
    }

    /// <param name="full">Пересчитать ещё и точки проверок (читает папку дежурства), а не только таймер.</param>
    public void Update(DateTime now, bool full = true)
    {
        var d = _store?.ActiveDuty(now);
        if (d == null)
        {
            if (HasDuty || full)
            {
                HasDuty = false; IsPaused = false; Cells.Clear();
                Remaining = "—"; PlaceText = ""; NextText = "—"; DoneText = "—";
                (ProgressArc, var x, var y) = Arc(0); KnobX = x; KnobY = y; Fraction = 0;
                SubText = _store == null ? "дежурства нет" : ScheduleStatus.Duty(_store, _s, now).Replace("Дежурство: ", "");
                IdleText = SubText;
                RefreshIdle(now);
            }
            return;
        }

        HasDuty = true;
        IsNightShift = TimeRules.ShiftOf(d.StartMsk, _s) == Shift.Night;
        PlaceText = _s.PlaceNames[d.Place];
        IsPaused = d.IsPausedAt(now);
        var end = d.EffectiveEndAt(now);
        Remaining = Hms(end - now);
        SubText = now > end ? "ждём последний скриншот" : (IsPaused ? "пауза · до " : "осталось · до ") + end.ToString("HH:mm", Inv);
        var total = (end - d.StartMsk).TotalSeconds;
        var frac = total <= 0 ? 0 : (now - d.StartMsk).TotalSeconds / total;
        var (arc, ax, ay) = Arc(frac);
        ProgressArc = arc; KnobX = ax; KnobY = ay; Fraction = Math.Clamp(frac, 0, 1);

        if (!full && Cells.Count > 0) { RefreshNext(d, now, null); return; }

        var p = DutyScheduler.Build(d, now, DutyScheduler.ShotTimes(_s.RootFolder, _s, d));
        Cells.Clear();
        foreach (var sl in p.Slots)
        {
            var isNext = p.Next != null && sl.Time == p.Next.Time;
            var state = sl.State switch
            {
                SlotState.Accepted => "ok",
                SlotState.Missed => "miss",
                SlotState.Paused => "pause",
                _ => isNext ? "next" : "future",
            };
            var tip = sl.State == SlotState.Accepted ? $"принят в {sl.ShotTime:HH:mm:ss}" : state switch
            {
                "miss" => "пропуск", "pause" => "пауза", "next" => "следующая проверка", _ => "впереди",
            };
            Cells.Add(new SlotCellVM(sl.Time.ToString("HH:mm", Inv), state, sl.Time.ToString("HH:mm", Inv) + " · " + tip));
        }
        DoneText = $"{p.Accepted} из {p.Total}";
        RefreshNext(d, now, p);
    }

    /// <summary>Что показать на пустой карточке: ближайшее запланированное, иначе последнее прошедшее (его же открывает окно дежурства).</summary>
    void RefreshIdle(DateTime now)
    {
        Duty? next = null, last = null;
        if (_store != null)
            lock (_store.Gate)
            {
                var all = _store.Data.Duties;
                next = all.Where(x => x.StartMsk > now).OrderBy(x => x.StartMsk).FirstOrDefault();
                last = all.Where(x => x.StartMsk <= now).OrderBy(x => x.StartMsk).LastOrDefault();
            }

        if (next != null)
        {
            var day = next.StartMsk.Date == now.Date ? "" : next.StartMsk.Date == now.Date.AddDays(1) ? "завтра " : next.StartMsk.ToString("dd.MM ", Inv);
            IdleTitle = $"Начнётся {day}в {next.StartMsk.ToString("HH:mm", Inv)}";
            IdleDetail = $"через {ScheduleStatus.FormatSpan(next.StartMsk - now)} · {_s.PlaceNames[next.Place]}";
            return;
        }

        IdleTitle = "Сейчас не идёт";
        if (last == null) { IdleDetail = "Дежурств ещё не было"; return; }
        var date = last.StartMsk.Date == now.Date ? "сегодня" : last.StartMsk.Date == now.Date.AddDays(-1) ? "вчера" : last.StartMsk.ToString("dd.MM", Inv);
        var p = DutyScheduler.Build(last, now, DutyScheduler.ShotTimes(_s.RootFolder, _s, last));
        IdleDetail = $"Последнее: {date} {last.StartMsk.ToString("HH:mm", Inv)}–{last.EffectiveEndAt(now).ToString("HH:mm", Inv)}" +
                     $" · {_s.PlaceNames[last.Place]} · принято {p.Accepted} из {p.Total}";
    }

    DutyProgress? _last;
    void RefreshNext(Duty d, DateTime now, DutyProgress? p)
    {
        if (p != null) _last = p;
        var next = _last?.Next;
        if (IsPaused) { NextText = "пауза"; return; }
        if (next == null) { NextText = "—"; return; }
        var mins = (int)Math.Ceiling((next.Time - now).TotalMinutes);
        NextText = mins <= 0 ? "сейчас" : mins < 60 ? $"через {mins} мин" : "в " + next.Time.ToString("HH:mm", Inv);
    }
}
