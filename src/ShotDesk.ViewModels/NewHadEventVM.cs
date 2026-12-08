using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Окно «Новая проверка» (рация, прогулы, предметы): время начала и, для прогулов, маршрут. Оформлено так же, как окна брифинга и дежурства.</summary>
public sealed class NewHadEventVM : ObservableObject
{
    readonly Settings _s;
    readonly ScheduleStore _store;
    readonly AppState _state;
    readonly Func<DateTime> _now;
    string _date, _time, _createError = "";
    HadRoute _route = HadRoute.LosSantos;

    public NewHadEventVM(Settings s, ScheduleStore store, AppState state, Func<DateTime> now, HadKind kind)
    {
        _s = s; _store = store; _state = state; _now = now; Kind = kind;
        var n = now();
        _date = DateInput.FormatDate(n);
        _time = DateInput.FormatTime(n);
        Routes = new List<Choice<HadRoute>>
        {
            new("Лос-Сантос", HadRoute.LosSantos), new("Сэнди-Шорс", HadRoute.SandyShores), new("Палето", HadRoute.Paleto),
        };
        var minute = new DateTime(n.Year, n.Month, n.Day, n.Hour, n.Minute, 0);
        var half = QuickTimes.NextHalfHour(n);
        QuickStarts = new List<Choice<DateTime>>
        {
            new($"Сейчас {minute:HH:mm}", minute),
            new($"Через 10 мин {minute.AddMinutes(10):HH:mm}", minute.AddMinutes(10)),
            new($"Ближайшие полчаса {half:HH:mm}", half),
        };
        SetStartCommand = new RelayCommand<Choice<DateTime>>(c =>
        {
            if (c == null) return;
            DateText = DateInput.FormatDate(c.Value);
            TimeText = DateInput.FormatTime(c.Value);
        });
        NowCommand = new RelayCommand(() => { var t = _now(); DateText = DateInput.FormatDate(t); TimeText = DateInput.FormatTime(t); });
        CreateCommand = new RelayCommand(Create, () => CanCreate);
        CancelCommand = new RelayCommand(() => Closed?.Invoke(null));
    }

    public HadKind Kind { get; }
    public event Action<HadEvent?>? Closed;

    public string WindowTitle => Kind switch
    {
        HadKind.Radio => "Новая проверка рации",
        HadKind.Absence => "Новая проверка на прогулы",
        _ => "Новая проверка предметов",
    };
    public string ConfirmText => "Начать";

    public bool ShowRoute => Kind == HadKind.Absence;
    public IReadOnlyList<Choice<HadRoute>> Routes { get; }
    public HadRoute SelectedRoute
    {
        get => _route;
        set { if (Set(ref _route, value)) { Raise(nameof(InfoText)); Raise(nameof(InfoSub)); } }
    }
    public IReadOnlyList<Choice<DateTime>> QuickStarts { get; }
    public ICommand SetStartCommand { get; }
    public ICommand NowCommand { get; }
    public ICommand CreateCommand { get; }
    public ICommand CancelCommand { get; }

    public string DateText { get => _date; set { if (Set(ref _date, value)) Changed(); } }
    public string TimeText { get => _time; set { if (Set(ref _time, value)) Changed(); } }

    /// <summary>Что нужно в этой проверке (счётчик кадров для прогулов, правила для рации и предметов).</summary>
    public string InfoText => Kind switch
    {
        HadKind.Absence => $"Нужно кадров: {HadSteps.AbsenceShots(_route)}. Таймера нет: событие идёт, пока вы его не завершите. Кадры до времени начала не принимаются.",
        HadKind.Radio => $"Вызов сотрудников по рации: до {HadRules.RadioMaxPeople} человек в отчёте, у каждого своя папка кадров.",
        _ => "Сообщение сотруднику: кадр сообщения или карточки.",
    };
    public string InfoSub => Kind switch
    {
        HadKind.Absence => "Требования к кадру: плашка бодикамеры и телефон с временем.",
        HadKind.Radio => "Ответ ищется в фракционном чате по имени. Ответ в скобках (( )) не засчитывается.",
        _ => "Телефон и бодикамера не требуются.",
    };

    public string FolderName => Start is { } st ? TimeRules.HadFolderName(Kind, st, _s) : "";
    public string WeekText => Start is { } st
        ? $"Папка создаётся в папке недели {TimeRules.WeekFolder(st, _state.ForcedMonday).Replace('_', '–')}."
        : "";
    DateTime? Start => DateInput.TryParse(_date, _time, _now(), out var v) ? v : null;

    public string Error
    {
        get
        {
            if (_createError.Length > 0) return _createError;
            if (Start is not { } st) return "Введите дату (например 10.11.2026 или 1011) и время (например 15:30 или 1530).";
            var now = _now();
            // Проверка бронируется заранее: время может быть и в будущем. Откат считается от выбранного времени начала.
            var wait = HadRules.EventWait(Kind, _store.Data.HadEvents, st > now ? st : now);
            if (wait > TimeSpan.Zero)
                return $"Пока рано: следующую такую проверку можно начать через {(int)wait.TotalMinutes} мин {wait.Seconds} с.";
            return "";
        }
    }
    public bool HasError => Error.Length > 0;
    public bool CanCreate => Error.Length == 0;

    public void NormalizeInputs()
    {
        if (DateInput.TryParseDate(_date, _now(), out var d)) DateText = DateInput.FormatDate(d);
        if (DateInput.TryParseTime(_time, out var t)) TimeText = DateInput.FormatTime(DateTime.Today + t);
    }

    void Changed()
    {
        _createError = "";
        foreach (var n in new[] { nameof(FolderName), nameof(WeekText), nameof(Error), nameof(HasError), nameof(CanCreate) }) Raise(n);
        ((RelayCommand)CreateCommand).RaiseCanExecuteChanged();
    }

    void Create()
    {
        if (Start is not { } st || !CanCreate) return;
        try
        {
            var e = _store.StartHad(Kind, st, Kind == HadKind.Absence ? _route : null, _state.ForcedMonday);
            Closed?.Invoke(e);
        }
        catch (InvalidOperationException ex)
        {
            _createError = ex.Message;
            foreach (var n in new[] { nameof(Error), nameof(HasError), nameof(CanCreate) }) Raise(n);
            ((RelayCommand)CreateCommand).RaiseCanExecuteChanged();
        }
    }
}
