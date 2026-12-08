namespace ShotDesk.ViewModels;

/// <summary>Шаг поля-счётчика: новое значение в пределах от min до max.
/// floorAboveZero: между нулём и этим числом значений нет, шаг перепрыгивает их.</summary>
public static class NumberSteps
{
    public static int Next(int value, int delta, int min, int max, int floorAboveZero = 0)
    {
        var next = (int)Math.Clamp((long)value + delta, min, Math.Max(min, max));
        if (next > 0 && next < floorAboveZero) return delta > 0 ? floorAboveZero : 0;
        return next;
    }
}
