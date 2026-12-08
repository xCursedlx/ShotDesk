namespace ShotDesk.Core;

/// <summary>
/// Красный индикатор записи на плашке бодикамеры. Пока камера пишет, он горит и пульсирует (от яркого к тёмно-красному);
/// у выключенной камеры его нет вовсе: на месте индикатора остаётся серый фон плашки.
/// </summary>
public static class RecDotDetector
{
    /// <summary>Сколько красных пикселей нужно, чтобы считать индикатор найденным (в реальном кадре их 150–180).</summary>
    public const int MinRedPixels = 12;

    /// <summary>
    /// Пиксель красный: яркий, красный заметно сильнее остальных каналов, а зелёный и синий почти равны (на тусклой фазе пульсации индикатор смешивается с серым фоном плашки: R≈100–150, G≈B≈45–60; порог взят с запасом, а серый фон R≈G≈B красным не считается).
    /// Тона кожи и оранжевого (G заметно больше B) за индикатор не считаются.
    /// </summary>
    public static bool IsRed(byte r, byte g, byte b) => r >= 85 && r - g >= 32 && r - b >= 32 && Math.Abs(g - b) <= 28;

    /// <summary>Пиксели в порядке B, G, R, A (формат Bgra8).</summary>
    public static bool HasDot(ReadOnlySpan<byte> bgra)
    {
        int n = 0;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
            if (IsRed(bgra[i + 2], bgra[i + 1], bgra[i])) n++;
        return n >= MinRedPixels;
    }
}
