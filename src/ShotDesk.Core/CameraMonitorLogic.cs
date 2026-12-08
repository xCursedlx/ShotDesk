namespace ShotDesk.Core;

/// <summary>Одно чтение области плашки бодикамеры: есть ли плашка и показание счётчика (секунды).</summary>
public sealed record CameraReading(bool PlateFound, int? CounterSec);

public enum CameraVerdict { NoPlate, On, Off, Unknown }

/// <summary>Читает область плашки бодикамеры из небольшого кадра (реализация в ShotDesk.Platform).</summary>
public interface ICameraReader
{
    Task<CameraReading> ReadAsync(byte[] zonePng, CancellationToken ct = default);
}

/// <summary>Решение монитора бодикамеры по двум–трём прочтениям (раздел 9 ТЗ).</summary>
public static class CameraMonitorLogic
{
    /// <summary>
    /// Возвращает вердикт или null, если нужен ещё один кадр.
    /// Нет плашки — напоминаний нет. Счётчик прочитать не удалось — Unknown (повтор через минуту).
    /// Счётчик вырос или уменьшился (новая запись) — включена. Не изменился — выключена,
    /// но только после подтверждения третьим кадром (защита от зависшей игры).
    /// </summary>
    public static CameraVerdict? Decide(IReadOnlyList<CameraReading> r)
    {
        if (r.Count == 0) return null;
        if (!r[0].PlateFound) return CameraVerdict.NoPlate;
        if (r[0].CounterSec is not { } a) return CameraVerdict.Unknown;
        if (r.Count == 1) return null;
        if (r[1].CounterSec is not { } b) return CameraVerdict.Unknown;
        if (b != a) return CameraVerdict.On;
        if (r.Count == 2) return null;
        if (r[2].CounterSec is not { } c) return CameraVerdict.Unknown;
        return c == b ? CameraVerdict.Off : CameraVerdict.On;
    }
}
