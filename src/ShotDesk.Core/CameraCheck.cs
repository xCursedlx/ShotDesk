using System.Globalization;

namespace ShotDesk.Core;

public sealed record CameraCheckResult(DateTime AtMsk, string Source, CameraVerdict Verdict, IReadOnlyList<CameraReading> Readings, string Note = "");

/// <summary>Одна проверка бодикамеры: до трёх кадров области плашки с паузой, решение по правилам ТЗ.</summary>
public static class CameraCheckRunner
{
    public static async Task<CameraCheckResult> RunAsync(
        Func<byte[]> grabZone, ICameraReader reader, Func<TimeSpan, Task> delay,
        DateTime nowMsk, string source, CancellationToken ct = default, TimeSpan? gap = null)
    {
        var readings = new List<CameraReading>();
        CameraVerdict? verdict = null;
        for (int i = 0; i < 3 && verdict == null; i++)
        {
            if (i > 0) await delay(gap ?? TimeSpan.FromSeconds(4));   // 3–5 секунд между кадрами
            readings.Add(await reader.ReadAsync(grabZone(), ct));
            verdict = CameraMonitorLogic.Decide(readings);
        }
        return new CameraCheckResult(nowMsk, source, verdict ?? CameraVerdict.Unknown, readings);
    }
}

/// <summary>Журнал последних проверок бодикамеры (в памяти): что прочитано и что решено.</summary>
public sealed class CameraCheckLog
{
    readonly List<CameraCheckResult> _items = new();
    public int Capacity { get; } = 60;
    public event Action<CameraCheckResult>? Added;

    public IReadOnlyList<CameraCheckResult> Items => _items;

    public void Add(CameraCheckResult r)
    {
        _items.Add(r);
        if (_items.Count > Capacity) _items.RemoveAt(0);
        Added?.Invoke(r);
    }

    public static string VerdictText(CameraVerdict v) => v switch
    {
        CameraVerdict.On => "камера включена",
        CameraVerdict.Off => "КАМЕРА ВЫКЛЮЧЕНА",
        CameraVerdict.NoPlate => "плашки нет (не на смене)",
        _ => "счётчик не прочитан",
    };

    public static string Counter(int sec) => TimeSpan.FromSeconds(sec).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    public static string ReadingsText(IReadOnlyList<CameraReading> readings) =>
        string.Join(" → ", readings.Select(r => !r.PlateFound ? "нет плашки" : r.CounterSec is { } s ? Counter(s) : "плашка есть, счётчик не читается"));

    public static string Describe(CameraCheckResult r) =>
        $"{r.AtMsk:HH:mm:ss} · {r.Source} · {VerdictText(r.Verdict)} · {ReadingsText(r.Readings)}" + (r.Note.Length > 0 ? " · " + r.Note : "");
}

/// <summary>Заготовленные последовательности прочтений: проверить логику монитора без игры.</summary>
public static class CameraScenarios
{
    public static readonly string[] Names = { "on", "off", "noplate", "unreadable", "restart", "frozen-then-moves" };

    public static IReadOnlyList<CameraReading> Get(string name) => name.ToLowerInvariant() switch
    {
        "on" => new[] { new CameraReading(true, 4412), new CameraReading(true, 4416) },
        "off" => new[] { new CameraReading(true, 4412), new CameraReading(true, 4412), new CameraReading(true, 4412) },
        "noplate" => new[] { new CameraReading(false, null) },
        "unreadable" => new[] { new CameraReading(true, null) },
        "restart" => new[] { new CameraReading(true, 4412), new CameraReading(true, 3) },          // счётчик уменьшился: новая запись
        "frozen-then-moves" => new[] { new CameraReading(true, 4412), new CameraReading(true, 4412), new CameraReading(true, 4419) },   // «зависла» и пошла
        _ => throw new ArgumentException("Неизвестный сценарий: " + name + ". Доступны: " + string.Join(", ", Names)),
    };
}
