using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class PasteKeysTests
{
    const int V = 0x56, Insert = 0x2D, C = 0x43;

    [Fact]
    public void CtrlV_and_ShiftInsert_are_paste()
    {
        var k = new PasteKeys();
        Assert.True(k.IsPaste(V, true, ctrl: true, shift: false));
        Assert.True(k.IsPaste(Insert, true, ctrl: false, shift: true));
    }

    [Fact]
    public void Other_keys_and_keys_without_modifier_are_not_paste()
    {
        var k = new PasteKeys();
        Assert.False(k.IsPaste(C, true, ctrl: true, shift: false));
        Assert.False(k.IsPaste(V, true, ctrl: false, shift: false));
        Assert.False(k.IsPaste(Insert, true, ctrl: true, shift: false));
    }

    [Fact]
    public void Held_key_counts_once_until_released()
    {
        var k = new PasteKeys();
        Assert.True(k.IsPaste(V, true, true, false));
        Assert.False(k.IsPaste(V, true, true, false));
        Assert.False(k.IsPaste(V, false, true, false));
        Assert.True(k.IsPaste(V, true, true, false));
    }

    [Fact]
    public void V_typed_then_held_with_Ctrl_is_not_paste()
    {
        var k = new PasteKeys();
        Assert.False(k.IsPaste(V, true, false, false));
        Assert.False(k.IsPaste(V, true, true, false));
    }
}
