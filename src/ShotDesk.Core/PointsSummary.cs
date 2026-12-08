namespace ShotDesk.Core;

/// <summary>Короткая сводка недели для блока в главном окне: те же числа, что в отчёте.</summary>
public sealed record PointsSummary(
    string Week, int Total, int Goal, double GoalFraction, string GoalText, bool GoalReached,
    string DepartmentCode, IReadOnlyList<ChecklistItem> Checklist, int ChecklistDone, int ReviewCount)
{
    /// <summary>Сколько невыполненных пунктов нормы показывать в блоке; остальные сворачиваются в «и ещё N».</summary>
    public const int MaxPending = 4;

    public bool HasChecklist => Checklist.Count > 0;
    public bool NormDone => Checklist.Count > 0 && ChecklistDone == Checklist.Count;
    public IReadOnlyList<ChecklistItem> Pending => Checklist.Where(c => !c.Done).Take(MaxPending).ToList();
    /// <summary>Все невыполненные пункты нормы (полоса нового стиля показывает их целиком).</summary>
    public IReadOnlyList<ChecklistItem> AllPending => Checklist.Where(c => !c.Done).ToList();
    public int MorePending => Math.Max(0, Checklist.Count(c => !c.Done) - MaxPending);

    /// <summary>Считает сводку текущей недели по профилю отдела (как открытый по умолчанию отчёт).</summary>
    public static PointsSummary Compute(Settings s, AppState state, ScheduleStore? schedule, DateTime nowMsk)
    {
        var week = TimeRules.WeekFolder(nowMsk, state.ForcedMonday);
        var profile = PointTable.ForDepartment(s) ?? PointTable.Active(s) ?? new PointProfile();
        var data = schedule?.Data ?? new ScheduleData();
        WeekReport r;
        lock (schedule?.Gate ?? new object())
            r = WeekReportBuilder.Build(s, profile, week, data, state, nowMsk);
        var (f, text, reached) = PointsGoal.Describe(r.Total, s.WeeklyPointsGoal);
        return new PointsSummary(week, r.Total, s.WeeklyPointsGoal, f, text, reached,
            r.DepartmentCode, r.Checklist.ToList(), r.Checklist.Count(c => c.Done), r.ReviewCount);
    }
}
