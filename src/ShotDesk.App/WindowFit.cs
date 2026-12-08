using System;
using System.Windows;

namespace ShotDesk.UI;

/// <summary>
/// Подгоняет размеры окна под рабочую область экрана: на мониторах 1366×768 и на масштабе 125–150% заданные размеры
/// (1400×860, минимум 1280×720) больше экрана, и нижняя часть окна, а с ней и кнопки, оказывались бы за краем.
/// </summary>
public static class WindowFit
{
    /// <summary>
    /// Сколько пикселей в одной единице WPF для окон программы. Берётся у самого WPF (а не у Windows), поэтому совпадает
    /// с тем, как программа видит координаты окон, и после смены масштаба в Windows на ходу.
    /// </summary>
    public static double PxPerDip()
    {
        var w = Application.Current?.MainWindow;
        if (w != null && PresentationSource.FromVisual(w)?.CompositionTarget is { } ct) return ct.TransformToDevice.M11;
        foreach (Window any in Application.Current?.Windows ?? new WindowCollection())
            if (PresentationSource.FromVisual(any)?.CompositionTarget is { } c) return c.TransformToDevice.M11;
        return System.Windows.Media.VisualTreeHelper.GetDpi(new System.Windows.Controls.Border()).DpiScaleX;
    }

    static List<ShotDesk.Core.RectD>? _areas;
    static bool _hooked;

    /// <summary>
    /// Рабочие области всех мониторов в единицах WPF; основной монитор первым. Запоминаются (их спрашивают на каждом кадре,
    /// пока двигают окна) и пересчитываются, когда меняются мониторы, разрешение или панель задач.
    /// </summary>
    public static List<ShotDesk.Core.RectD> WorkAreas()
    {
        if (!_hooked)
        {
            _hooked = true;
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => _areas = null;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, _) => _areas = null;
        }
        if (_areas != null) return _areas;
        double k = PxPerDip();
        _areas = System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.Primary)
            .Select(s => new ShotDesk.Core.RectD(s.WorkingArea.X / k, s.WorkingArea.Y / k, s.WorkingArea.Width / k, s.WorkingArea.Height / k)).ToList();
        return _areas;
    }

    public static void ToWorkArea(Window w)
    {
        var wa = SystemParameters.WorkArea;                       // в единицах WPF: с учётом масштаба
        double maxW = Math.Max(480, wa.Width - 16), maxH = Math.Max(360, wa.Height - 16);
        if (!double.IsNaN(w.MinWidth) && w.MinWidth > maxW) w.MinWidth = maxW;
        if (!double.IsNaN(w.MinHeight) && w.MinHeight > maxH) w.MinHeight = maxH;
        if (!double.IsNaN(w.Width) && w.Width > maxW) w.Width = maxW;
        if (!double.IsNaN(w.Height) && w.Height > maxH) w.Height = maxH;
        if (w.SizeToContent != SizeToContent.Manual || double.IsNaN(w.Height))
            w.MaxHeight = Math.Min(double.IsInfinity(w.MaxHeight) ? maxH : w.MaxHeight, maxH);
    }
}
