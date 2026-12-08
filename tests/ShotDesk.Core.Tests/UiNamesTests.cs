using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public class UiNamesTests
{
    [Fact]
    public void Points_row_and_choice_have_readable_names()
    {
        Assert.Equal("Таблетки: 2 × 10", new PointsRowVM("Таблетки", "2 × 10").ToString());
        Assert.Equal("Итого", new PointsRowVM("Итого", "").ToString());
        Assert.Equal("Тёмная", new Choice<int>("Тёмная", 2).ToString());
    }

    [Fact]
    public void Day_bar_and_counter_have_readable_names()
    {
        var bar = new DayBarVM("Пт", "05.12", 773, 40, false, true);
        Assert.Equal("Пт 05.12: 773", bar.ToString());
        var c = new CounterInputVM("pill", "Таблетки", 10, 0, () => { });
        Assert.Equal("Таблетки", c.ToString());
    }
}
