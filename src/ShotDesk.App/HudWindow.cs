using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// Плашка поверх игры: что сейчас снимается. Постоянное маленькое окно на общей основе с карточками (OverlayNative):
/// не берёт фокус, пропускает клики, не видно в Alt+Tab. В режиме «Расставить» её можно перетащить мышью.
/// </summary>
public sealed class HudWindow : Window
{
    readonly Border _card = new() { CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 14, 9) };
    readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _line2 = new() { Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _second = new() { Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    readonly TextBlock _hint = new() { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    readonly Run _stepLabel = new("Шаг: "), _stepValue = new(), _rest = new();
    readonly DispatcherTimer _flash = new() { Interval = TimeSpan.FromSeconds(1) };
    HudCorner _corner = HudCorner.TopRight;
    double _x = 8, _y = 8, _fx = 1, _fy;
    Rect _area = SystemParameters.WorkArea;
    Rect? _avoid;
    bool _editing;
    Action<HudCorner, double, double, double, double>? _editDone;
    Point _dragStart;
    bool _dragging;

    public HudWindow()
    {
        OverlayNative.Configure(this);
        MaxWidth = 460;
        _card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        _card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.3, Color = Colors.Black };
        _card.Margin = new Thickness(6);
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _line2.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        _second.SetResourceReference(TextBlock.ForegroundProperty, "SubBrush");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        _line2.Inlines.Add(_stepLabel); _line2.Inlines.Add(_stepValue); _line2.Inlines.Add(_rest);
        var stack = new StackPanel();
        stack.Children.Add(_title); stack.Children.Add(_line2); stack.Children.Add(_second); stack.Children.Add(_hint);
        _card.Child = stack;
        Content = _card;
        SourceInitialized += (_, _) => OverlayNative.ApplyStyles(this, clickThrough: !_editing);
        SizeChanged += (_, _) => Reposition();
        _flash.Tick += (_, _) => { _flash.Stop(); ResetStepLook(); };
    }

    /// <summary>Размер и прозрачность из настроек.</summary>
    public void ApplyLook(HudSize size, int opacityPct)
    {
        bool compact = size == HudSize.Compact;
        _title.FontSize = compact ? 12 : 15;
        _line2.FontSize = compact ? 11 : 13;
        _second.FontSize = compact ? 10 : 11.5;
        _hint.FontSize = compact ? 10 : 12;
        _card.Padding = compact ? new Thickness(9, 5, 11, 6) : new Thickness(12, 8, 14, 9);
        Opacity = Math.Clamp(opacityPct, 40, 100) / 100.0;
    }

    public void SetPosition(HudCorner corner, double x, double y, double freeX = 1, double freeY = 0)
    {
        _corner = corner; _x = x; _y = y; _fx = freeX; _fy = freeY;
        Reposition();
    }

    /// <summary>Показывает содержимое; шаг (только у рации) выделяется отдельно.</summary>
    public void SetView(HudView v)
    {
        _title.Text = v.Main.Title;
        bool hasStep = v.Main.Step.Length > 0;
        _stepLabel.Text = hasStep ? "Шаг: " : "";
        _stepValue.Text = hasStep ? v.Main.Step : "";
        _rest.Text = hasStep && v.Main.Detail.Length > 0 ? " · " + v.Main.Detail : v.Main.Detail;
        _line2.Visibility = v.Main.Line2.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _second.Text = v.Second ?? "";
        _second.Visibility = v.Second == null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Смена шага клавишей: шаг на секунду выделяется акцентным цветом.</summary>
    public void FlashStep()
    {
        _stepValue.SetResourceReference(TextElement.ForegroundProperty, "AccentBrush");
        _stepValue.FontWeight = FontWeights.Bold;
        _flash.Stop(); _flash.Start();
    }

    void ResetStepLook()
    {
        _stepValue.ClearValue(TextElement.ForegroundProperty);
        _stepValue.ClearValue(TextElement.FontWeightProperty);
    }

    /// <summary>Показывает плашку в углу области игры; карточки в том же углу она обходит (встаёт под них).</summary>
    public void ShowIn(Rect area, Rect? avoid)
    {
        _area = area; _avoid = avoid;
        if (!IsVisible) Show();
        Reposition();
        try { OverlayNative.RaiseTopmost(this); }
        catch (Exception ex) { AppLog.Write("Плашка: не удалось поднять окно: " + ex.Message); }
    }

    void Reposition()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        bool right = _corner is HudCorner.TopRight or HudCorner.BottomRight;
        bool bottom = _corner is HudCorner.BottomLeft or HudCorner.BottomRight;
        double left = right ? _area.Right - w - _x : _area.Left + _x;
        double top = bottom ? _area.Bottom - h - _y : _area.Top + _y;
        if (_corner == HudCorner.Custom)
        {
            left = _area.Left + Math.Clamp(_fx, 0, 1) * Math.Max(0, _area.Width - w);
            top = _area.Top + Math.Clamp(_fy, 0, 1) * Math.Max(0, _area.Height - h);
        }
        // карточки напоминаний стоят в правом верхнем углу: плашка встаёт под них, а не поверх
        if (!_editing && _corner != HudCorner.Custom && _avoid is { } a && new Rect(left, top, w, h).IntersectsWith(a)) top = a.Bottom + 4;
        left = Math.Clamp(left, _area.Left, Math.Max(_area.Left, _area.Right - w));
        top = Math.Clamp(top, _area.Top, Math.Max(_area.Top, _area.Bottom - h));
        if (Math.Abs(Left - left) > 0.5) Left = left;
        if (Math.Abs(Top - top) > 0.5) Top = top;
    }

    // ---- режим «Расставить плашку» ----------------------------------------

    /// <summary>Плашка перестаёт пропускать клики: её можно перетащить. Двойной щелчок — готово, правый — отмена.</summary>
    public void BeginEdit(Rect area, Action<HudCorner, double, double, double, double> done)
    {
        _editing = true; _editDone = done; _area = area; _avoid = null;
        _hint.Text = "Перетащите плашку. Двойной щелчок — готово, правый — отмена.";
        _hint.Visibility = Visibility.Visible;
        Cursor = Cursors.SizeAll;
        if (!IsVisible) Show();
        OverlayNative.ApplyStyles(this, clickThrough: false);
        Reposition();
        try { OverlayNative.RaiseTopmost(this); } catch { }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (!_editing) { base.OnMouseLeftButtonDown(e); return; }
        if (e.ClickCount >= 2) { Finish(true); return; }
        _dragging = true; _dragStart = e.GetPosition(this);
        CaptureMouse();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_editing || !_dragging) { base.OnMouseMove(e); return; }
        var p = e.GetPosition(this);
        Left = Math.Clamp(Left + p.X - _dragStart.X, _area.Left, Math.Max(_area.Left, _area.Right - ActualWidth));
        Top = Math.Clamp(Top + p.Y - _dragStart.Y, _area.Top, Math.Max(_area.Top, _area.Bottom - ActualHeight));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_editing && _dragging) { _dragging = false; ReleaseMouseCapture(); }
        else base.OnMouseLeftButtonUp(e);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (_editing) Finish(false); else base.OnMouseRightButtonDown(e);
    }

    void Finish(bool accept)
    {
        var done = _editDone;
        _editing = false; _editDone = null; _dragging = false;
        ReleaseMouseCapture();
        if (accept && done != null)
        {
            // свободное место: доля свободной ширины и высоты экрана игры (не зависит от разрешения)
            double freeW = Math.Max(1, _area.Width - ActualWidth), freeH = Math.Max(1, _area.Height - ActualHeight);
            double fx = Math.Clamp((Left - _area.Left) / freeW, 0, 1), fy = Math.Clamp((Top - _area.Top) / freeH, 0, 1);
            done(HudCorner.Custom, 0, 0, Math.Round(fx, 4), Math.Round(fy, 4));
        }
        Close();
    }
}
