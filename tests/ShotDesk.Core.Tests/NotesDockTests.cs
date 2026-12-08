using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public sealed class NotesDockTests
{
    static readonly RectD Wa = new(0, 0, 1920, 1040);
    static readonly RectD Main = new(400, 100, 1000, 800);   // справа свободно 520, слева 400

    [Fact]
    public void CandidateNearEdges()
    {
        Assert.Equal(DockSide.Right, NotesDock.Candidate(new RectD(1415, 150, 400, 700), Main));
        Assert.Equal(DockSide.Left, NotesDock.Candidate(new RectD(0, 150, 390, 700), Main));
        Assert.Equal(DockSide.Bottom, NotesDock.Candidate(new RectD(500, 915, 400, 120), Main));
        Assert.Equal(DockSide.Top, NotesDock.Candidate(new RectD(500, -20, 400, 110), Main));
        Assert.Equal(DockSide.None, NotesDock.Candidate(new RectD(1500, 150, 400, 700), Main));      // далеко
        Assert.Equal(DockSide.None, NotesDock.Candidate(new RectD(1410, 920, 400, 100), Main));      // у правого края, но ниже главного
    }

    [Fact]
    public void PlaceSidesAndStrip()
    {
        Assert.Equal(new RectD(1406, 100, 400, 800), NotesDock.Place(DockSide.Right, Main, 400, 700, 300, false));   // вровень с главным
        Assert.Equal(new RectD(-6, 100, 400, 800), NotesDock.Place(DockSide.Left, Main, 400, 700, 300, false));
        Assert.Equal(new RectD(400, 906, 1000, 300), NotesDock.Place(DockSide.Bottom, Main, 400, 700, 300, false));
        Assert.Equal(new RectD(1406, 100, NotesDock.StripSize, 800), NotesDock.Place(DockSide.Right, Main, 400, 700, 300, true));
        Assert.Equal(new RectD(400, 100 - 6 - 28, 1000, 28), NotesDock.Place(DockSide.Top, Main, 400, 700, 300, true));
    }

    [Fact]
    public void TeleportsWhenNoRoomAndReturnsWithMargin()
    {
        // справа место есть
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, Main, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Right, p.Side);
        // главное окно уехало вправо: справа не влезает — на левую сторону
        var moved = new RectD(800, 100, 1000, 800);
        p = NotesDock.Resolve(DockSide.Right, DockSide.Right, moved, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Left, p.Side);
        Assert.False(p.Overlap);
        // вернулось почти назад: справа влезает, но без запаса 40 — остаёмся слева
        var almost = new RectD(500, 100, 1000, 800);   // справа 1506+400 = 1906 ≤ 1920, запас 14
        Assert.Equal(DockSide.Left, NotesDock.Resolve(DockSide.Right, DockSide.Left, almost, 400, 700, 300, false, Wa).Side);
        // с запасом — назад
        Assert.Equal(DockSide.Right, NotesDock.Resolve(DockSide.Right, DockSide.Left, Main, 400, 700, 300, false, Wa).Side);
    }

    [Fact]
    public void NoRoomForWindowFoldsIntoStrip()
    {
        // по бокам по 150 — меньше минимальной ширины: заметки сами в полоску, у своей стороны
        var main = new RectD(150, 100, 1620, 800);
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa);
        Assert.True(p.AutoStrip);
        Assert.False(p.Overlap);
        Assert.Equal(DockSide.Right, p.Side);
        Assert.Equal(NotesDock.StripSize, p.Rect.W);
        Assert.Equal(800, p.Rect.H);
    }

    [Fact]
    public void AutoStripExpandsOnlyWithMargin()
    {
        // справа ровно 350: места хватает, но из своей полоски окно разворачивается только с запасом
        var main = new RectD(200, 100, 1364, 800);
        Assert.False(NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa).AutoStrip);
        Assert.True(NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa, autoStripped: true).AutoStrip);
    }

    [Fact]
    public void FullscreenMainGetsStripOverItsEdge()
    {
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, Wa, 400, 700, 300, false, Wa);
        Assert.True(p.Overlap);
        Assert.True(p.AutoStrip);
        Assert.Equal(NotesDock.StripSize, p.Rect.W);
        Assert.Equal(Wa.Right, p.Rect.Right);
        Assert.Equal(NotesDock.TabLength, p.Rect.H);                                  // короткий ярлычок по центру,
        Assert.Equal(Wa.Y + (Wa.H - NotesDock.TabLength) / 2, p.Rect.Y, 3);           // а не во всю кромку
        var d = NotesDock.Drawer(DockSide.Right, Wa, 400, 300, Wa);
        Assert.Equal(Wa.Right, d.Right);
        Assert.Equal(400, d.W);
    }

    [Fact]
    public void ShrinksWhenNeitherSideHasFullRoom()
    {
        // справа 340, слева 360 — целиком (400) не влезает нигде: своя сторона, но уже
        var main = new RectD(366, 100, 1208, 800);
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Right, p.Side);
        Assert.False(p.Overlap);
        Assert.Equal(1920 - (1574 + 6), p.Rect.W, 3);
        // слева целиком влезает — сначала перенос, а не сужение
        var main2 = new RectD(420, 100, 1200, 800);   // справа 294 (< 300), слева 414
        Assert.Equal(DockSide.Left, NotesDock.Resolve(DockSide.Right, DockSide.Right, main2, 400, 700, 300, false, Wa).Side);
    }

    [Fact]
    public void WideHeightIsLimitedToScreenShare()
    {
        var main = new RectD(400, 60, 1000, 400);
        var p = NotesDock.Resolve(DockSide.Bottom, DockSide.Bottom, main, 400, 700, 900, false, Wa);
        Assert.Equal(DockSide.Bottom, p.Side);
        Assert.Equal(Math.Round(1040 * NotesDock.WideMaxScreenShare, 3), Math.Round(p.Rect.H, 3));
    }

    [Fact]
    public void FieldReachesFurtherThanSnap()
    {
        var (side, dist) = NotesDock.Nearest(new RectD(1500, 150, 400, 700), Main, NotesDock.FieldDistance);
        Assert.Equal(DockSide.Right, side);
        Assert.Equal(94, dist, 3);
        Assert.Equal(DockSide.None, NotesDock.Candidate(new RectD(1500, 150, 400, 700), Main));
        Assert.Equal(DockSide.None, NotesDock.Nearest(new RectD(700, 300, 400, 400), Main, 500).Side);   // над главным — не стыковка
    }

    [Fact]
    public void StaysFlushWithMainEvenOffScreen()
    {
        var low = new RectD(400, 500, 1000, 700);   // главное уходит за низ экрана — заметки вместе с ним
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, low, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Right, p.Side);
        Assert.Equal(low.Y, p.Rect.Y);
        Assert.Equal(low.Bottom, p.Rect.Bottom);
    }

    [Fact]
    public void StripNeverTeleports()
    {
        var atEdge = new RectD(900, 100, 1010, 800);   // справа 10 — полоске (34) мало
        var p = NotesDock.Resolve(DockSide.Right, DockSide.Right, atEdge, 400, 700, 300, true, Wa);
        Assert.Equal(DockSide.Right, p.Side);
        Assert.True(p.Overlap);
        Assert.Equal(Wa.Right, p.Rect.Right);   // поверх кромки главного окна
    }

    [Fact]
    public void DraggedToSideSticksToIt()
    {
        var main = new RectD(800, 100, 1000, 800);   // справа 114, слева 794
        var normal = NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Left, normal.Side);
        var stuck = NotesDock.Resolve(DockSide.Right, DockSide.Right, main, 400, 700, 300, false, Wa, stick: true);
        Assert.Equal(DockSide.Right, stuck.Side);
        Assert.True(stuck.AutoStrip);
    }

    [Fact]
    public void WideTopBottomTeleport()
    {
        var nearTop = new RectD(400, 50, 1000, 600);
        var p = NotesDock.Resolve(DockSide.Top, DockSide.Top, nearTop, 400, 700, 300, false, Wa);
        Assert.Equal(DockSide.Bottom, p.Side);
        Assert.Equal(1000, p.Rect.W);
        Assert.True(NotesDock.IsWide(p.Side));
    }

    [Fact]
    public void ResistanceThenRelease()
    {
        var (dx, dy, rel) = NotesDock.Resist(9, 0);
        Assert.False(rel);
        Assert.Equal(3, dx);
        Assert.Equal(0, dy);
        Assert.False(NotesDock.Resist(12, 12).Released);
        Assert.True(NotesDock.Resist(36, 36).Released);
        Assert.Equal(DockSide.Left, NotesDock.Opposite(DockSide.Right));
        Assert.Equal(DockSide.Top, NotesDock.Opposite(DockSide.Bottom));
    }

    [Fact]
    public void StateKeepsDock()
    {
        var path = Path.Combine(Path.GetTempPath(), "sd-dock-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            new NotesUiState { Dock = DockSide.Bottom, Strip = true, PortraitWidth = 380, PortraitHeight = 800, WideHeight = 260 }.Save(path);
            var s = NotesUiState.Load(path);
            Assert.Equal(DockSide.Bottom, s.Dock);
            Assert.True(s.Strip);
            Assert.Equal(260, s.WideHeight);
            Assert.Equal(NotesDock.WideDefaultHeight, new NotesUiState().WideHeight);
        }
        finally { try { File.Delete(path); File.Delete(path + ".bak"); } catch { } }
    }
}
