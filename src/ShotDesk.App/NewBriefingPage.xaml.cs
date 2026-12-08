using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Форма «Брифинг»: страница главного окна.</summary>
public partial class NewBriefingPage : UserControl
{
    bool _pillPlaced;
    readonly RectangleGeometry _clip = new() { RadiusX = 15, RadiusY = 15 };

    public NewBriefingPage()
    {
        InitializeComponent();
        PillText.Clip = _clip;
        RoleList.SelectionChanged += (_, _) => PlacePill(true);
        RoleList.SizeChanged += (_, _) => PlacePill(false);
        Loaded += (_, _) => PlacePill(false);
    }

    void Field_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is NewBriefingVM vm) vm.NormalizeInputs();
    }

    /// <summary>Плашка выбранной роли переезжает плавно, как в отчёте.</summary>
    void PlacePill(bool animate)
    {
        int idx = RoleList.SelectedIndex;
        if (idx < 0 || RoleList.ItemContainerGenerator.ContainerFromIndex(idx) is not FrameworkElement item) return;
        RoleList.UpdateLayout();
        if (item.ActualWidth <= 0 || !item.IsLoaded) return;
        var p = item.TransformToAncestor(SegHost).Transform(new Point(0, 0));
        double w = item.ActualWidth, h = item.ActualHeight;
        var main = Window.GetWindow(this)?.DataContext as MainViewModel;
        bool anim = animate && _pillPlaced && main is { AnimationsEnabled: true };
        Pill.Visibility = Visibility.Visible;
        _pillPlaced = true;
        var fromMargin = Pill.Margin; var fromWidth = Pill.Width;
        var fromRect = _clip.Rect;
        Pill.BeginAnimation(MarginProperty, null); Pill.BeginAnimation(WidthProperty, null); _clip.BeginAnimation(RectangleGeometry.RectProperty, null);
        if (!anim)
        {
            Pill.Margin = new Thickness(p.X, p.Y, 0, 0); Pill.Width = w; Pill.Height = h;
            _clip.Rect = new Rect(p.X, p.Y, w, h);
            return;
        }
        var d = TimeSpan.FromMilliseconds(300 * main!.AnimationScale);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        Pill.Height = h;
        Pill.BeginAnimation(MarginProperty, new ThicknessAnimation(fromMargin, new Thickness(p.X, p.Y, 0, 0), d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        _clip.BeginAnimation(RectangleGeometry.RectProperty, new RectAnimation(fromRect, new Rect(p.X, p.Y, w, h), d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
        Pill.BeginAnimation(WidthProperty, new DoubleAnimation(fromWidth, w, d) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });
    }
}
