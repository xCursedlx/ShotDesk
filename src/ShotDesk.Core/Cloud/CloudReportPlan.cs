namespace ShotDesk.Core;

/// <summary>Один пункт состава недельного отчёта: что именно из недели уходит в облако.</summary>
public sealed record ReportItem(string Key, string Title, string Group, bool Default, string? ActionFolder, string? TopFolder);

/// <summary>Состав недельного отчёта: какие действия и какие папки недели выкладываются. Выбор хранится в настройках, по умолчанию — только обычные действия.</summary>
public static class CloudReportPlan
{
    public const string GroupActions = "Обычные действия";
    public const string GroupDept = "Работа отдела";
    public const string GroupOther = "Брифинги и дежурства";

    public const string ActionPrefix = "action:";

    /// <summary>Все пункты, которые можно включить: действия из настроек, работа отдела, брифинги, дежурства.</summary>
    public static List<ReportItem> Items(Settings s)
    {
        var list = new List<ReportItem>();
        foreach (var a in s.ShownActions().Where(a => !string.IsNullOrWhiteSpace(a.Folder)))
            list.Add(new ReportItem(ActionPrefix + a.Id, a.Folder, GroupActions, true, a.Folder, null));
        list.Add(new ReportItem("top:radio", s.RadioFolder, GroupDept, false, null, s.RadioFolder));
        list.Add(new ReportItem("top:absence", s.AbsenceFolder, GroupDept, false, null, s.AbsenceFolder));
        list.Add(new ReportItem("top:items", s.ItemsFolder, GroupDept, false, null, s.ItemsFolder));
        list.Add(new ReportItem("top:briefing", s.BriefingFolder, GroupOther, false, null, s.BriefingFolder));
        list.Add(new ReportItem("top:duty", s.DutyFolder, GroupOther, false, null, s.DutyFolder));
        return list;
    }

    public static bool IsOn(Settings s, ReportItem item) =>
        s.CloudReport != null && s.CloudReport.TryGetValue(item.Key, out var on) ? on : item.Default;

    /// <summary>Папки действий (внутри рангов) и папки недели, которые войдут в отчёт. Брифинги ищутся и под прежним написанием.</summary>
    public static (List<string> Actions, List<string> Tops) Folders(Settings s)
    {
        var actions = new List<string>(); var tops = new List<string>();
        foreach (var it in Items(s).Where(i => IsOn(s, i)))
        {
            if (it.ActionFolder != null) actions.Add(it.ActionFolder);
            else if (it.TopFolder != null)
            {
                tops.Add(it.TopFolder);
                if (it.Key == "top:briefing" && s.BriefingFolder == "Брифинги") tops.Add(Settings.LegacyBriefingFolder);   // прежнее написание папки
            }
        }
        return (actions.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), tops.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Короткое описание состава для окна выкладки: «Таблетки, Вакцины, ПМП, Справки».</summary>
    public static string Describe(Settings s) =>
        string.Join(", ", Items(s).Where(i => IsOn(s, i)).Select(i => i.Title)) is { Length: > 0 } t ? t : "ничего не включено";
}
