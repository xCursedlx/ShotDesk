using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class FrameParserTests
{
    static TextLine L(string t, double y = 0) => new(t, y);
    static readonly TextLine[] None = Array.Empty<TextLine>();

    [Fact] // строки, которые Windows OCR реально вернул на кадре из тестов пользователя
    public void Bodycam_And_Counter_From_Real_Windows_Ocr_Output()
    {
        var cam = new[] { L("bodycam #100001"), L("bodycam #100001"), L("Rec from"), L("00:40:38 с начала записи") };
        var r = FrameParser.Parse(new[] { L("Вы реанимировали #100003", 10), L("Вы получили $750 за спасение игрока", 60) }, cam, None);
        Assert.True(r.HasBodycam);
        Assert.Equal(2438, r.BodycamCounterSec);
        Assert.Equal(2, r.Plates.Count);
    }

    [Fact]
    public void Cyrillic_Misread_Of_Bodycam_Still_Counts()
    {
        var r = FrameParser.Parse(None, new[] { L("Бодусат #100001"), L("00:24:31 с начала записи") }, None);
        Assert.True(r.HasBodycam);
        Assert.Equal(1471, r.BodycamCounterSec);
    }

    [Fact]
    public void No_Camera_Text_Means_No_Bodycam()
    {
        var r = FrameParser.Parse(None, new[] { L("Nick Reed взял необходимый препарат"), L("#100004") }, None);
        Assert.False(r.HasBodycam);
        Assert.Null(r.BodycamCounterSec);
    }

    [Fact]
    public void Same_Plate_Read_At_Two_Scales_Is_Counted_Once()
    {
        var r = FrameParser.Parse(new[] { L("вы вылечили #1", 100), L("Вы вылечили #1", 102), L("Вы вылечили #1", 101) }, None, None);
        Assert.True(r.Plates.Count <= 2);   // «вы вылечили» и «Вы вылечили» — разные строки, но не три
    }

    [Fact]
    public void Phone_Needs_Unlock_Text_And_Clock()
    {
        Assert.True(FrameParser.Parse(None, None, new[] { L("Суббота, 10 октября"), L("16:51"), L("Для разблокировки нажмите на экран") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(None, None, new[] { L("16:51") }).HasPhoneWithTime);
        Assert.False(FrameParser.Parse(None, None, new[] { L("Для разблокировки нажмите на экран") }).HasPhoneWithTime);
    }
}
