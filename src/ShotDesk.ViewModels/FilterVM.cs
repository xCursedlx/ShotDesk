using System.Globalization;
using System.Windows.Input;

namespace ShotDesk.ViewModels;

/// <summary>Окно «Фильтр по дате и времени»: поля «с» и «по» (МСК), проверка ввода, кнопки «Применить», «Отмена», «Сбросить».</summary>
public sealed class FilterVM : ObservableObject
{
    static readonly string[] DateFormats = { "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "dd.MM", "d.M" };
    static readonly string[] TimeFormats = { "hh\\:mm", "h\\:mm", "hh\\:mm\\:ss" };

    string _fromDate = "", _fromTime = "", _toDate = "", _toTime = "", _error = "";
    DateTime _today = DateTime.Today;

    public FilterVM()
    {
        ApplyCommand = new RelayCommand(Apply);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
        // «Сбросить» возвращает поля к шаблону по умолчанию: сегодняшний день целиком (окно остаётся открытым)
        ResetCommand = new RelayCommand(() => Fill(_today.Date, _today.Date.AddHours(23).AddMinutes(59)));
        TodayCommand = ResetCommand;
        FromDateMinus = new RelayCommand(() => ShiftDate(true, -1)); FromDatePlus = new RelayCommand(() => ShiftDate(true, 1));
        ToDateMinus = new RelayCommand(() => ShiftDate(false, -1)); ToDatePlus = new RelayCommand(() => ShiftDate(false, 1));
        FromTimeMinus = new RelayCommand(() => ShiftTime(true, -1)); FromTimePlus = new RelayCommand(() => ShiftTime(true, 1));
        ToTimeMinus = new RelayCommand(() => ShiftTime(false, -1)); ToTimePlus = new RelayCommand(() => ShiftTime(false, 1));
        YesterdayCommand = new RelayCommand(() => Fill(_today.Date.AddDays(-1), _today.Date.AddDays(-1).AddHours(23).AddMinutes(59)));
    }

    public string FromDate { get => _fromDate; set { if (Set(ref _fromDate, value)) Error = ""; } }
    public string FromTime { get => _fromTime; set { if (Set(ref _fromTime, value)) Error = ""; } }
    public string ToDate { get => _toDate; set { if (Set(ref _toDate, value)) Error = ""; } }
    public string ToTime { get => _toTime; set { if (Set(ref _toTime, value)) Error = ""; } }
    public string Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;

    public ICommand ApplyCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ResetCommand { get; }
    public ICommand TodayCommand { get; }
    public ICommand YesterdayCommand { get; }
    // кнопки «−» и «+» по краям полей: у даты шаг в день, у времени в час
    public ICommand FromDateMinus { get; }
    public ICommand FromDatePlus { get; }
    public ICommand ToDateMinus { get; }
    public ICommand ToDatePlus { get; }
    public ICommand FromTimeMinus { get; }
    public ICommand FromTimePlus { get; }
    public ICommand ToTimeMinus { get; }
    public ICommand ToTimePlus { get; }

    /// <summary>Период принят: с, по (включительно).</summary>
    public event Action<DateTime, DateTime>? Applied;
    public event Action? Cancelled;

    /// <summary>Открытие окна: текущий период фильтра, а если его нет, то сегодняшний день целиком.</summary>
    public void Open(DateTime nowMsk, DateTime? from, DateTime? to)
    {
        _today = nowMsk;
        Fill(from ?? nowMsk.Date, to ?? nowMsk.Date.AddHours(23).AddMinutes(59));
    }

    void Fill(DateTime from, DateTime to)
    {
        FromDate = from.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        FromTime = from.ToString("HH:mm", CultureInfo.InvariantCulture);
        ToDate = to.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        ToTime = to.ToString("HH:mm", CultureInfo.InvariantCulture);
        Error = "";
    }

    void Apply()
    {
        if (!TryBuild(out var from, out var to, out var msg)) { Error = msg; return; }
        Applied?.Invoke(from, to);
    }

    /// <summary>Разбор полей. «По» включает всю минуту (до :59). Год в дате можно не писать.</summary>
    public bool TryBuild(out DateTime from, out DateTime to, out string error)
    {
        from = to = default; error = "";
        if (!TryOne(FromDate, FromTime, "с", out from, out error)) return false;
        if (!TryOne(ToDate, ToTime, "по", out to, out error)) return false;
        to = to.AddSeconds(59);
        if (to < from) { error = "Конец периода раньше начала."; return false; }
        return true;
    }

    bool TryDate(string text, out DateTime d)
    {
        text = text.Trim();
        if (!DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) return false;
        if (text.Count(c => c == '.') == 1) d = new DateTime(_today.Year, d.Month, d.Day);   // год не указан: берём текущий
        d = d.Date;
        return true;
    }

    static bool TryTime(string text, out TimeSpan t) =>
        TimeSpan.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, out t) && t >= TimeSpan.Zero && t < TimeSpan.FromDays(1);

    bool TryOne(string date, string time, string which, out DateTime result, out string error)
    {
        result = default; error = "";
        if (!TryDate(date, out var d))
        { error = $"Дата «{which}»: введите день.месяц.год, например 30.10.2026."; return false; }
        if (!TryTime(time, out var t))
        { error = $"Время «{which}»: введите часы:минуты, например 20:15."; return false; }
        result = d + new TimeSpan(t.Hours, t.Minutes, 0);
        return true;
    }

    void ShiftDate(bool from, int days)
    {
        if (!TryDate(from ? FromDate : ToDate, out var d)) d = _today.Date;
        var s = d.AddDays(days).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        if (from) FromDate = s; else ToDate = s;
    }

    void ShiftTime(bool from, int hours)
    {
        if (!TryTime(from ? FromTime : ToTime, out var t)) t = TimeSpan.Zero;
        var s = $"{(t.Hours + hours + 24) % 24:00}:{t.Minutes:00}";       // по кругу в пределах суток, дату не трогаем
        if (from) FromTime = s; else ToTime = s;
    }
}
