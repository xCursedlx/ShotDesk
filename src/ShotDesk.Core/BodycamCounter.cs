namespace ShotDesk.Core;

/// <summary>Состояние камеры по двум чтениям счётчика чч:мм:сс (раздел 9).</summary>
public static class BodycamCounter
{
    public static CameraState Evaluate(TimeSpan? first, TimeSpan? second)
    {
        if (first is null || second is null) return CameraState.Unknown; // прочитать не удалось — напоминания нет
        if (second > first) return CameraState.On;                       // счётчик идёт
        if (second < first) return CameraState.On;                       // началась новая запись
        return CameraState.Off;                                          // замер (в т.ч. 00:00:00 после входа)
    }
}
