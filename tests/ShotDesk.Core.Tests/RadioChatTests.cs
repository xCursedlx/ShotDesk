using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public class RadioChatTests
{
    // Строки OCR, как их выдаёт Windows OCR для чата: длинное сообщение переносится на вторую строку.
    static List<TextLine> Chat(params string[] rows) => rows.Select((t, i) => new TextLine(t, 130 + i * 40)).ToList();

    [Fact]
    public void Ooc_Reply_In_Double_Brackets_Is_Found_And_Flagged()
    {
        var lines = Chat(
            "[14:31:13] [Фракция] [HAD] Врач высшей категории",
            "Max Orlov #100001: Liron Vale, на связь.",
            "[14:31:13] Max Orlov сказал что-то по рации",
            "[14:31:26] [Фракция] [PM] Фельдшер Liron Vale",
            "#100002: (( Я ))");
        var r = RadioChat.Latest(lines, "Liron Vale");
        Assert.Equal(RadioReplyKind.OutOfCharacter, r.Kind);
    }

    [Fact]
    public void In_Character_Reply_Is_Accepted()
    {
        var lines = Chat(
            "[14:31:57] [Фракция] [HAD] Врач высшей категории",
            "Max Orlov #100001: Liron Vale, ваше 10-20?",
            "[14:34:10] [Фракция] [PM] Фельдшер Liron Vale #100002: 10-20 больница",
            "[14:34:51] [Фракция] [HAD] Врач высшей категории",
            "Max Orlov #100001: 10-4");
        var r = RadioChat.Latest(lines, "Liron Vale");
        Assert.Equal(RadioReplyKind.InCharacter, r.Kind);
        Assert.Equal("10-20 больница", r.Text);
    }

    [Fact]
    public void Caller_Line_Mentioning_The_Name_Is_Not_An_Answer()
    {
        var lines = Chat(
            "[14:31:13] [Фракция] [HAD] Врач высшей категории",
            "Max Orlov #100001: Liron Vale, на связь.");
        Assert.Equal(RadioReplyKind.None, RadioChat.Latest(lines, "Liron Vale").Kind);
    }

    [Fact]
    public void Latest_Message_Of_The_Person_Wins()
    {
        var lines = Chat(
            "[14:31:26] [Фракция] [PM] Фельдшер Liron Vale #100002: (( Я ))",
            "[14:33:41] [Фракция] [PM] Фельдшер Liron Vale #100002: на связи");
        Assert.Equal(RadioReplyKind.InCharacter, RadioChat.Latest(lines, "Liron Vale").Kind);
    }

    [Fact]
    public void Ocr_Slips_In_The_Name_Are_Tolerated()
    {
        var lines = Chat("[14:33:41] [Фракция] [PM] Фельдшер Llron Vale #100002: на связи");   // I прочитана как l
        Assert.Equal(RadioReplyKind.InCharacter, RadioChat.Latest(lines, "Liron Vale").Kind);
        var other = Chat("[14:33:41] [Фракция] [PM] Фельдшер Lirus Stone #100002: на связи");
        Assert.Equal(RadioReplyKind.None, RadioChat.Latest(other, "Liron Vale").Kind);
    }

    [Fact]
    public void Same_Line_Read_At_Two_Scales_Counts_Once()
    {
        var lines = new List<TextLine>
        {
            new("[14:31:26] [Фракция] [PM] Фельдшер Liron Vale", 200), new("[14:31:26] [Фракция] [PM] Фельдшер Liron Vale", 203),
            new("#100002: (( Я ))", 240), new("#100002: (( Я ))", 242),
        };
        Assert.Single(RadioChat.Messages(lines));
    }

    [Fact]
    public void Chat_Is_Read_Only_On_Answer_Steps()
    {
        Assert.False(HadSteps.ReadsChat(HadKind.Radio, "Онлайн"));
        Assert.False(HadSteps.ReadsChat(HadKind.Radio, "Вызов"));
        Assert.True(HadSteps.ReadsChat(HadKind.Radio, "Ответ"));
        Assert.False(HadSteps.ReadsChat(HadKind.Absence, "Место"));
    }

    [Fact]
    public void Pending_Call_Gets_Repeat_Reminder_After_Three_Minutes()
    {
        var p = new HadPerson { Name = "Аня", StartedMsk = new DateTime(2026, 11, 10, 20, 0, 0) };
        Assert.Equal(TimeSpan.FromMinutes(2), HadRules.PendingRepeatWait(p, p.StartedMsk.AddMinutes(1)));
        Assert.Equal(TimeSpan.Zero, HadRules.PendingRepeatWait(p, p.StartedMsk.AddMinutes(4)));
        p.Outcome = HadOutcome.Answered;
        Assert.Null(HadRules.PendingRepeatWait(p, p.StartedMsk.AddMinutes(4)));
    }

    [Fact]
    public void Frame_Belongs_To_The_Person_Named_In_The_Latest_Chat_Message()
    {
        var names = new[] { "Аня Орлова", "Liron Vale" };
        // последним звали Liron Vale: кадр в его папку, хотя «текущий» сотрудник другой
        var lines = Chat(
            "[14:30:00] [Фракция] [PM] Фельдшер Аня Орлова #111111: на связи",
            "[14:31:13] [Фракция] [HAD] Врач высшей категории",
            "Max Orlov #100001: Liron Vale, на связь.");
        Assert.Equal("Liron Vale", RadioChat.LatestPerson(lines, names));
        // ответил Liron, потом написала Аня
        var later = Chat(
            "[14:31:26] [Фракция] [PM] Фельдшер Liron Vale #100002: на связи",
            "[14:32:00] [Фракция] [PM] Фельдшер Аня Орлова #111111: 10-4");
        Assert.Equal("Аня Орлова", RadioChat.LatestPerson(later, names));
        Assert.Null(RadioChat.LatestPerson(Chat("[14:31:00] Обычная строка без автора"), names));
    }

    [Fact]
    public void Next_Call_Is_Five_Minutes_After_Ten_Four()
    {
        var e = new HadEvent { Kind = HadKind.Radio, StartMsk = new DateTime(2026, 11, 10, 20, 0, 0) };
        var a = new HadPerson { Name = "Аня", StartedMsk = e.StartMsk };
        e.People.Add(a);
        Assert.Equal(DateTime.MinValue, HadRules.RadioNextCallAt(e));                   // круг ещё не пройден: паузы нет
        a.DoneMsk = e.StartMsk.AddMinutes(4);
        Assert.Equal(e.StartMsk.AddMinutes(9), HadRules.RadioNextCallAt(e));            // 5 минут после круга
        a.LastCallMsk = e.StartMsk;
        Assert.Equal(HadRules.RadioStep.None, HadRules.FollowUp(a, e.StartMsk.AddMinutes(30)).Step);   // круг пройден: повторные вызовы не нужны
    }
}
