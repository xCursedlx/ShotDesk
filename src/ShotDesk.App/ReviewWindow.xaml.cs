using System.Windows;

namespace ShotDesk.UI;

/// <summary>Отдельное окно разбора «На проверку»: вся работа на странице <see cref="ReviewPage"/>.</summary>
public partial class ReviewWindow : Window
{
    public ReviewWindow() { InitializeComponent(); WindowFit.ToWorkArea(this); }
}
