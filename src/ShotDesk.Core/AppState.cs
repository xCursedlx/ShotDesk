using System.Globalization;
using System.Text.Json;

namespace ShotDesk.Core;

/// <summary>Изменяемое состояние программы (не настройки): принудительная неделя.</summary>
public sealed class AppState
{
    /// <summary>Понедельник недели, начатой кнопкой раньше срока (гггг-мм-дд).</summary>
    public string? ForcedWeekMonday { get; set; }

    /// <summary>Вводимое вручную для отчёта: неделя → пункт → число (количество или сумма баллов).</summary>
    public Dictionary<string, Dictionary<string, int>> ManualPoints { get; set; } = new();

    public int GetManual(string week, string id) =>
        ManualPoints.TryGetValue(week, out var d) && d.TryGetValue(id, out var v) ? v : 0;

    public void SetManual(string week, string id, int value)
    {
        if (!ManualPoints.TryGetValue(week, out var d)) ManualPoints[week] = d = new();
        if (value == 0) d.Remove(id); else d[id] = value;
    }

    /// <summary>Недели, за которые недельный отчёт сдан (папка недели, например 09.11_15.11).</summary>
    public List<string> WeeklyReportsSent { get; set; } = new();
    public bool IsWeeklySent(string week) => WeeklyReportsSent.Contains(week);
    public void SetWeeklySent(string week, bool sent)
    {
        WeeklyReportsSent.RemoveAll(w => w == week);
        if (sent) WeeklyReportsSent.Add(week);
    }

    public DateTime? ForcedMonday =>
        DateTime.TryParseExact(ForcedWeekMonday, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : null;

    /// <summary>«Новая неделя»: все следующие скриншоты идут в неделю после текущей.</summary>
    public void StartNewWeek(DateTime nowMsk) =>
        ForcedWeekMonday = TimeRules.MondayOf(nowMsk).AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Отмена досрочной недели: скриншоты снова идут в неделю по календарю.</summary>
    public void ClearForcedWeek() => ForcedWeekMonday = null;

    /// <summary>Досрочная неделя действует, пока календарь не дошёл до её понедельника.</summary>
    public bool IsForcedActive(DateTime nowMsk) => ForcedMonday is { } f && f.Date > TimeRules.MondayOf(nowMsk);

    public static AppState Load(string path) =>
        DataRecovery.LoadJson<AppState>(path, "Состояние (state.json)") ?? new AppState();

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, JsonDefaults.Options));
    }
}
