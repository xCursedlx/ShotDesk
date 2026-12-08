namespace ShotDesk.Core;

/// <summary>
/// Подготовка зоны телефона для распознавания: на экране блокировки время, дата и «Для разблокировки…» белые,
/// а обои бывают любыми (яркие, пёстрые). Оставляем только почти белые пиксели чёрным по белому — обои исчезают.
/// </summary>
public static class PhoneTextMask
{
    /// <summary>BGRA-буфер: пиксель, у которого все каналы не ниже порога, становится чёрным, остальные белыми. Меняет буфер на месте.</summary>
    public static void Apply(byte[] bgra, int threshold)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            bool text = bgra[i] >= threshold && bgra[i + 1] >= threshold && bgra[i + 2] >= threshold;
            byte v = text ? (byte)0 : (byte)255;
            bgra[i] = v; bgra[i + 1] = v; bgra[i + 2] = v; bgra[i + 3] = 255;
        }
    }
}
