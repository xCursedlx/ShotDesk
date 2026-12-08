using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Строка нормы отдела в блоке баллов главного окна.</summary>
public sealed record PointsRowVM(string Title, string Text)
{
    /// <summary>Имя строки для экранного диктора и автотестов.</summary>
    public override string ToString() => string.IsNullOrEmpty(Text) ? Title : Title + ": " + Text;

    /// <summary>Короткое имя для метки в полосе нового стиля: до двоеточия или скобки
    /// («Рация: человек в отчётах (2 отчёта по 3)» → «Рация»).</summary>
    public string Short
    {
        get
        {
            var t = Title;
            var cut = t.IndexOfAny(new[] { ':', '(' });
            return (cut > 0 ? t[..cut] : t).Trim();
        }
    }
}

public sealed partial class MainViewModel
{
    PointsSummary? _points;
    bool _pointsCollapsed;

    /// <summary>Последняя посчитанная сводка недели (null — ещё не считалась или блок выключен).</summary>
    public PointsSummary? Points => _points;

    /// <summary>Блок баллов показан в главном окне (настройка «Показывать баллы в главном окне»).</summary>
    public bool ShowPointsBlock => _s.ShowPointsBlock && _points != null;
    /// <summary>Классический стиль: баллы карточкой в левой колонке; новый — в полосе над кадрами.</summary>
    public bool ShowPointsInColumn => ShowPointsBlock && IsClassicStyle;
    public bool ShowPointsStrip => ShowPointsBlock && IsNewStyle;
    public bool PointsExpanded => ShowPointsBlock && !_pointsCollapsed;
    public bool HasPointsRows => PointsExpanded && PointsRows.Count > 0;
    /// <summary>Есть невыполненные пункты нормы (метки в полосе нового стиля, независимо от свёрнутого блока).</summary>
    public bool HasPointsMissing => _points != null && PointsMissing.Count > 0;
    public bool HasPointsGoal => _points != null && _points.GoalText.Length > 0;
    public string PointsTotalText => _points == null ? "" : _points.Total.ToString(CultureInfo.InvariantCulture);
    public string PointsGoalText => _points?.GoalText ?? "";
    public double PointsGoalFraction => _points?.GoalFraction ?? 0;
    public bool PointsGoalReached => _points?.GoalReached ?? false;
    public string PointsTitle => _points == null ? "БАЛЛЫ" : "БАЛЛЫ · " + (_points.HasChecklist ? _points.DepartmentCode : "неделя");
    public string PointsCollapseGlyph => _pointsCollapsed ? "▾" : "▴";
    public string PointsNormText => _points is not { HasChecklist: true } p ? "" :
        p.NormDone ? "Норма выполнена ✓" : $"Норма: {p.ChecklistDone} из {p.Checklist.Count}";
    public bool HasPointsNorm => PointsNormText.Length > 0;
    public ObservableCollection<PointsRowVM> PointsRows { get; } = new();
    /// <summary>Все невыполненные пункты нормы для полосы нового стиля (без ограничения «и ещё N»).</summary>
    public ObservableCollection<PointsRowVM> PointsMissing { get; } = new();
    public ICommand TogglePointsCommand => _togglePoints ??= new RelayCommand(TogglePoints);
    ICommand? _togglePoints;

    void TogglePoints()
    {
        _pointsCollapsed = !_pointsCollapsed;
        _s.PointsBlockCollapsed = _pointsCollapsed;
        TrySave(() => _s.Save(_settingsPath), "блок баллов");
        RaisePoints();
    }

    /// <summary>Пересчитывает сводку недели (тот же расчёт, что в отчёте); ошибка расчёта не должна ломать главное окно.</summary>
    public void RecomputePoints()
    {
        _pointsCollapsed = _s.PointsBlockCollapsed;
        if (!_s.ShowPointsBlock) { if (_points != null) { _points = null; PointsRows.Clear(); PointsMissing.Clear(); RaisePoints(); } else { Raise(nameof(ShowPointsBlock)); Raise(nameof(ShowPointsInColumn)); Raise(nameof(ShowPointsStrip)); } return; }
        try
        {
            var p = PointsSummary.Compute(_s, _state, _schedule, _now);
            _points = p;
            PointsRows.Clear();
            PointsMissing.Clear();
            if (p.HasChecklist && !p.NormDone)
            {
                foreach (var c in p.Pending) PointsRows.Add(new PointsRowVM(c.Title, c.Text));
                if (p.MorePending > 0) PointsRows.Add(new PointsRowVM($"и ещё {p.MorePending}", ""));
                foreach (var c in p.AllPending) PointsMissing.Add(new PointsRowVM(c.Title, c.Text));
            }
        }
        catch (Exception ex) { AppLog.Write("Блок баллов: расчёт: " + ex.Message); }   // остаётся прежнее значение
        RaisePoints();
    }

    void RaisePoints()
    {
        foreach (var n in new[] { nameof(Points), nameof(ShowPointsBlock), nameof(HasPointsMissing), nameof(ShowPointsInColumn), nameof(ShowPointsStrip), nameof(PointsExpanded), nameof(HasPointsRows), nameof(HasPointsGoal), nameof(PointsTotalText),
                     nameof(PointsGoalText), nameof(PointsGoalFraction), nameof(PointsGoalReached), nameof(PointsTitle), nameof(PointsCollapseGlyph), nameof(PointsNormText), nameof(HasPointsNorm) })
            Raise(n);
    }
}
