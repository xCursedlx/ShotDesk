using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: время, недели и дерево папок. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- время ------------------------------------------------------------

    public void Tick(DateTime nowMsk)
    {
        _now = nowMsk;
        ClockText = nowMsk.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + " МСК";
        WeekText = TimeRules.WeekFolder(nowMsk, _state.ForcedMonday).Replace('_', '–');
        NewWeekActive = _state.IsForcedActive(nowMsk);
        IsNight = TimeRules.ShiftOf(nowMsk, _s) == Shift.Night;
        if (nowMsk.Second % 5 == 0) UpdateScheduleStatus();
        if (nowMsk.Second % 30 == 0) RecomputePoints();   // страховка: расписание и ручные правки меняют баллы без новых кадров
        DutyCard.Update(nowMsk, nowMsk.Second % 5 == 0);
    }

    /// <summary>Кнопка недели: начать новую досрочно или вернуть текущую по календарю.</summary>
    void ToggleWeek()
    {
        if (_state.IsForcedActive(_now))
        {
            var current = TimeRules.WeekFolder(_now).Replace('_', '–');
            if (Confirm != null && !Confirm($"Вернуть текущую неделю {current}? Следующие скриншоты снова пойдут в неё.")) return;
            _state.ClearForcedWeek();
            Tick(_now);
            RecomputePoints();
            if (TrySave(() => _state.Save(_statePath), "неделю")) StatusText = $"Неделя возвращена: {WeekText}.";
            return;
        }
        if (Confirm != null && !Confirm("Начать новую неделю сейчас? Все следующие скриншоты пойдут в следующую неделю.")) return;
        _state.StartNewWeek(_now);
        Tick(_now);
        RecomputePoints();
        if (TrySave(() => _state.Save(_statePath), "неделю")) StatusText = $"Новая неделя: {WeekText}. Следующие скриншоты идут в неё.";
    }

    // ---- дерево -----------------------------------------------------------

    public void Refresh()
    {
        Raise(nameof(UndoText)); Raise(nameof(UndoTip));
        _tree = LibraryScanner.Scan(_s.RootFolder, _s);
        if (_expanded.Count == 0)
        {
            var current = Path.Combine(_s.RootFolder, TimeRules.WeekFolder(_now, _state.ForcedMonday));
            _expanded.Add(current);
        }
        ReviewTotal = LibraryScanner.ReviewFiles(_s.RootFolder, _s).Count;
        RebuildRows();
        RecomputePoints();
    }

    /// <summary>Открывает текущую неделю, если ничего не выбрано (при запуске вместо пустого экрана «Выберите папку слева»).</summary>
    public void OpenCurrentWeek()
    {
        if (_selectedRow != null) return;
        var current = Path.Combine(_s.RootFolder, TimeRules.WeekFolder(_now, _state.ForcedMonday));
        var row = Rows.FirstOrDefault(r => r.Kind != RowKind.AllReview && string.Equals(r.Path, current, StringComparison.OrdinalIgnoreCase));
        if (row != null) SelectedRow = row;
    }

    void RebuildRows()
    {
        var keepPath = _selectedRow?.Path;
        var rows = new List<TreeRowVM>();
        foreach (var child in _tree.Children.Where(c => !c.Name.StartsWith('_') && !(c.Name == _s.IncomingFolder && c.Count == 0)))
            Flatten(child, 0, rows);
        rows.Add(new TreeRowVM(RowKind.AllReview, "Все на проверку", ReviewRowPath, ReviewTotal, 0, true, false, false));

        _rebuilding = true;
        try
        {
            Rows.Clear();
            foreach (var r in rows) Rows.Add(r);
        }
        finally { _rebuilding = false; }

        var match = keepPath == null ? null : rows.FirstOrDefault(r => r.Path == keepPath);
        _selectedRow = null;
        SelectedRow = match;
        if (match == null) LoadFiles();
    }

    void Flatten(FolderNode n, int depth, List<TreeRowVM> acc)
    {
        var kids = n.Children.Where(c => !c.Name.StartsWith('_')).ToList();
        var row = new TreeRowVM(RowKind.Folder, n.Name, n.Path, n.Count, depth, n.IsReview, kids.Count > 0, _expanded.Contains(n.Path));
        row.HueIndex = ActionPalette.HueOfFolder(_s, n.Name);
        row.ExpandedChanged += OnRowExpanded;
        acc.Add(row);
        if (row.IsExpanded) foreach (var c in kids) Flatten(c, depth + 1, acc);
    }

    /// <summary>Раскрывает выбранную папку со всем вложенным; если выбрана не папка, то всё дерево.</summary>
    void ExpandAll()
    {
        var start = SelectedFolderNode() ?? _tree;
        foreach (var n in Descendants(start))
            if (n.Children.Count > 0) _expanded.Add(n.Path);
        RebuildRows();
        StatusText = ReferenceEquals(start, _tree) ? "Раскрыто всё дерево." : "Раскрыта папка целиком: " + start.Name;
    }

    /// <summary>Сворачивает всё дерево, оставляя видимой цепочку до выбранной папки.</summary>
    void CollapseAll()
    {
        _expanded.Clear();
        var keep = _selectedRow is { Kind: RowKind.Folder } ? _selectedRow.Path : null;
        if (keep != null)
        {
            var dir = Path.GetDirectoryName(keep);
            var root = Path.GetFullPath(_s.RootFolder).TrimEnd('\\', '/');
            while (!string.IsNullOrEmpty(dir) && Path.GetFullPath(dir).TrimEnd('\\', '/').Length > root.Length)
            {
                _expanded.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }
        RebuildRows();
        StatusText = "Дерево свёрнуто.";
    }

    FolderNode? SelectedFolderNode() =>
        _selectedRow is { Kind: RowKind.Folder } r ? Descendants(_tree).FirstOrDefault(n => n.Path == r.Path) : null;

    static IEnumerable<FolderNode> Descendants(FolderNode n)
    {
        yield return n;
        foreach (var c in n.Children.Where(c => !c.Name.StartsWith('_')))
            foreach (var d in Descendants(c)) yield return d;
    }

    void OnRowExpanded(TreeRowVM row)
    {
        if (row.IsExpanded) _expanded.Add(row.Path); else _expanded.Remove(row.Path);
        RebuildRows();
    }
}
