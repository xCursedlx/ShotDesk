using System.Globalization;

namespace ShotDesk.Core;

public enum TrackVerdict
{
    /// <summary>Сверить не с чем (первое чтение) или между чтениями слишком мало времени.</summary>
    Unknown,
    /// <summary>Счётчик идёт как реальное время (или запись началась заново).</summary>
    On,
    /// <summary>Счётчик не сдвинулся с прошлого чтения: камера выключена.</summary>
    Stalled,
    /// <summary>Счётчик сдвинулся, но заметно отстал от часов: часть времени камера не писала.</summary>
    Lagging,
}

public sealed record TrackResult(TrackVerdict Verdict, int LostSec = 0, int PrevCounterSec = 0, DateTime? PrevAtMsk = null)
{
    public string Reason => Verdict switch
    {
        TrackVerdict.Stalled => "бодикамера выключена: счётчик не идёт",
        TrackVerdict.Lagging => $"бодикамера выключалась: счётчик отстал на {Format(LostSec)}",
        _ => "",
    };

    static string Format(int sec) => sec >= 120 ? $"{sec / 60} мин" : $"{sec} с";
}

/// <summary>
/// Помнит последнее показание счётчика плашки бодикамеры и сверяет с ним следующее.
/// Счётчик «чч:мм:сс с начала записи» идёт со скоростью реального времени, пока камера пишет:
/// за N секунд он вырастает на те же N. Не вырос — камера выключена; вырос заметно меньше — выключалась;
/// стал меньше прошлого — началась новая запись, значит, сейчас камера включена.
/// Ничего не ждёт: показания приходят от снимков и от проверок монитора.
/// </summary>
public sealed class CameraTracker
{
    /// <summary>Меньше этого между показаниями «стоит на месте» ещё ничего не значит (счётчик считает целыми секундами).</summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromSeconds(8);

    readonly object _gate = new();
    DateTime? _at;
    int _counter;

    /// <summary>Допустимое отставание счётчика от часов: распознавание и момент нажатия клавиши дают ошибку в секунду-две.</summary>
    public static double Tolerance(double elapsedSec) => Math.Max(15, elapsedSec * 0.03);

    /// <summary>Сверяет показание с прошлым и запоминает его как новое прошлое.</summary>
    public TrackResult Observe(DateTime nowMsk, int counterSec)
    {
        lock (_gate)
        {
            var result = Judge(nowMsk, counterSec);
            _at = nowMsk;
            _counter = counterSec;
            return result;
        }
    }

    /// <summary>Только запоминает показание (проверки монитора судят сами).</summary>
    public void Record(DateTime nowMsk, int counterSec)
    {
        lock (_gate)
        {
            _at = nowMsk;
            _counter = counterSec;
        }
    }

    public void Reset()
    {
        lock (_gate) { _at = null; }
    }

    TrackResult Judge(DateTime now, int counter)
    {
        if (_at is not { } prevAt) return new TrackResult(TrackVerdict.Unknown);
        double elapsed = (now - prevAt).TotalSeconds;
        if (elapsed <= 0) return new TrackResult(TrackVerdict.Unknown);                      // часы переведены: сверять нельзя
        if (counter < _counter) return new TrackResult(TrackVerdict.On);                    // новая запись

        double advanced = counter - _counter;
        if (elapsed < MinGap.TotalSeconds) return new TrackResult(advanced > 0 ? TrackVerdict.On : TrackVerdict.Unknown);
        if (advanced <= 1) return new TrackResult(TrackVerdict.Stalled, (int)Math.Round(elapsed), _counter, prevAt);

        double lost = elapsed - advanced;
        return lost > Tolerance(elapsed)
            ? new TrackResult(TrackVerdict.Lagging, (int)Math.Round(lost), _counter, prevAt)
            : new TrackResult(TrackVerdict.On);
    }

    public static string Describe(int counterSec) => TimeSpan.FromSeconds(counterSec).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
}
