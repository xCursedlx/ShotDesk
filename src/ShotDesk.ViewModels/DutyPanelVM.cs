using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed class SlotCellVM
{
    public SlotCellVM(string time, string state, string tooltip) { TimeText = time; State = state; Tooltip = tooltip; }
    public string TimeText { get; }
    /// <summary>ok, miss, pause, next, future — для цвета ячейки.</summary>
    public string State { get; }
    public string Tooltip { get; }
    public string Glyph => State switch { "ok" => "✓", "miss" => "✕", "pause" => "‖", _ => "" };
}

/// <summary>Окно дежурства: шкала слотов, следующий скриншот, итоги, пауза и завершение.</summary>
public sealed class DutyPanelVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly Duty _duty;
    DateTime _now;
    string _title = "", _nextTime = "", _nextDetail = "", _accepted = "", _missed = "", _pauseInfo = "", _regrid = "", _pauseButton = "Пауза";
    bool _finished;

    readonly Func<string, bool> _confirm;
    readonly Action<string>? _report;

    public DutyPanelVM(Settings s, ScheduleStore store, Duty duty, DateTime now, Func<string, bool>? confirm = null, Action<string>? report = null)
    {
        _report = report;
        _s = s; _store = store; _duty = duty; _now = now;
        _confirm = confirm ?? (_ => true);
        PauseResumeCommand = new RelayCommand(TogglePause, () => !_finished && _now >= _duty.StartMsk);
        EndCommand = new RelayCommand(End, () => !_finished);
        Refresh(now);
    }

    public ObservableCollection<SlotCellVM> Cells { get; } = new();
    public ICommand PauseResumeCommand { get; }
    public ICommand EndCommand { get; }

    public string Title { get => _title; private set => Set(ref _title, value); }
    public string NextTime { get => _nextTime; private set => Set(ref _nextTime, value); }
    public string NextDetail { get => _nextDetail; private set => Set(ref _nextDetail, value); }
    public string AcceptedText { get => _accepted; private set => Set(ref _accepted, value); }
    public string MissedText { get => _missed; private set => Set(ref _missed, value); }
    public string PauseInfo { get => _pauseInfo; private set => Set(ref _pauseInfo, value); }
    public string RegridNote { get => _regrid; private set => Set(ref _regrid, value); }
    public string PauseButtonText { get => _pauseButton; private set => Set(ref _pauseButton, value); }
    public string Requirements => RequirementsText;
    public const string RequirementsText = "нужны бодикамера и телефон с временем";
    public bool NotStarted => _now < _duty.StartMsk;
    public string EndButtonText => NotStarted ? "Отменить дежурство" : "Завершить";
    /// <summary>Окну пора закрыться (дежурство отменено и убрано из расписания).</summary>
    public event Action? CloseRequested;
    ICommand? _close;
    public ICommand CloseCommand => _close ??= new RelayCommand(() => CloseRequested?.Invoke());
    public bool IsFinished { get => _finished; private set => Set(ref _finished, value); }

    public void Refresh(DateTime now)
    {
        _now = now;
        var shots = DutyScheduler.ShotTimes(_s.RootFolder, _s, _duty);
        var p = DutyScheduler.Build(_duty, now, shots);
        IsFinished = now > _duty.EffectiveEndAt(now) || _duty.EndedAtMsk is { } e && e <= now;

        Title = $"Дежурство {_duty.StartMsk:dd.MM}, {_duty.StartMsk:HH:mm}–{_duty.EffectiveEndAt(now):HH:mm}";
        Cells.Clear();
        foreach (var sl in p.Slots)
        {
            var isNext = p.Next != null && sl.Time == p.Next.Time && !IsFinished;
            var state = sl.State switch
            {
                SlotState.Accepted => "ok",
                SlotState.Missed => "miss",
                SlotState.Paused => "pause",
                _ => isNext ? "next" : "future",
            };
            var tip = sl.State == SlotState.Accepted ? $"принят в {sl.ShotTime:HH:mm:ss}" : state switch
            {
                "miss" => "пропуск",
                "pause" => "пауза",
                _ => "впереди",
            };
            Cells.Add(new SlotCellVM(sl.Time.ToString("HH:mm", CultureInfo.InvariantCulture), state, tip));
        }

        var tol = TimeSpan.FromMinutes(_duty.ToleranceMin);
        if (p.Next != null && !IsFinished)
        {
            NextTime = p.Next.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
            NextDetail = $"допуск {(p.Next.Time - tol):HH:mm}–{(p.Next.Time + tol):HH:mm}";
        }
        else
        {
            NextTime = "—";
            NextDetail = IsFinished ? "дежурство завершено" : "слоты закончились";
        }

        AcceptedText = $"Принято {p.Accepted} из {p.Total}";
        var missed = p.Slots.Where(x => x.State == SlotState.Missed).Select(x => x.Time.ToString("HH:mm", CultureInfo.InvariantCulture)).ToList();
        MissedText = missed.Count == 0 ? "Пропусков нет" : $"Пропущено {missed.Count}: {string.Join(", ", missed)}";

        var spans = _duty.Pauses.OrderBy(x => x.From)
            .Select(x => $"{x.From:HH:mm}–{(x.To is { } t ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : "…")}").ToList();
        PauseInfo = spans.Count == 0 ? "" : "Пауза " + string.Join(", ", spans);
        var lastClosed = _duty.Pauses.Where(x => x.To != null).OrderBy(x => x.To).LastOrDefault();
        RegridNote = lastClosed?.To is { } to ? $"Сетка после паузы пересчитана от {to:HH:mm}" : "";
        PauseButtonText = _duty.IsPausedAt(now) ? "Продолжить" : "Пауза";
        Raise(nameof(NotStarted)); Raise(nameof(EndButtonText));
        ((RelayCommand)PauseResumeCommand).RaiseCanExecuteChanged();
        ((RelayCommand)EndCommand).RaiseCanExecuteChanged();
    }

    void TogglePause()
    {
        try { if (_duty.IsPausedAt(_now)) _store.Resume(_duty, _now); else _store.Pause(_duty, _now); }
        catch (Exception ex)
        {
            AppLog.Write("Пауза дежурства: " + ex);
            _report?.Invoke("Не удалось изменить паузу: " + ex.Message);
        }
        Refresh(_now);
    }

    void End()
    {
        var notStarted = NotStarted;
        var ask = notStarted
            ? $"Убрать дежурство {_duty.Name} из расписания? Оно ещё не началось."
            : $"Завершить дежурство {_duty.Name} сейчас? Папка и скриншоты останутся.";
        if (!_confirm(ask)) return;
        try
        {
            if (_store.End(_duty, _now) == EndResult.Cancelled) { CloseRequested?.Invoke(); return; }
        }
        catch (Exception ex)
        {
            AppLog.Write("Завершение дежурства: " + ex);
            _report?.Invoke("Не удалось завершить дежурство: " + ex.Message);
        }
        Refresh(_now);
    }
}
