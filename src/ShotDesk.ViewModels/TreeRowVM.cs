using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public enum RowKind { Folder, AllReview }

/// <summary>Строка плоского дерева папок (раскрытие считает MainViewModel).</summary>
public sealed class TreeRowVM : ObservableObject
{
    bool _expanded;

    public override string ToString() => Name;

    public TreeRowVM(RowKind kind, string name, string path, int count, int depth, bool isReview, bool hasChildren, bool expanded)
    {
        Kind = kind; Name = name; Path = path; Count = count; Depth = depth;
        IsReview = isReview; HasChildren = hasChildren; _expanded = expanded;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    /// <summary>Номер оттенка действия для цветной точки (−1: без точки).</summary>
    public int HueIndex { get; set; } = -1;
    public RowKind Kind { get; }
    public string Name { get; }
    public string Path { get; }
    public int Count { get; }
    public int Depth { get; }
    public bool IsReview { get; }
    /// <summary>Папка недели: для неё доступен недельный отчёт в облако.</summary>
    public bool IsWeek => Kind == RowKind.Folder && LibraryScanner.IsWeekFolder(Name);
    public bool HasChildren { get; }
    public ICommand ToggleCommand { get; }

    /// <summary>Подпись: недели показываются как 12.10–18.10.2026 (год только в интерфейсе).</summary>
    public string Title => LibraryScanner.IsWeekFolder(Name) ? LibraryScanner.WeekTitle(Path) : Name;
    public double Indent => Depth * 16;
    public string Glyph => !HasChildren ? "" : IsExpanded ? "▾" : "▸";
    public bool ShowBadge => IsReview && Count > 0;
    public bool ShowPlainCount => !ShowBadge;
    public string CountText => Count.ToString();

    public event Action<TreeRowVM>? ExpandedChanged;

    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (!Set(ref _expanded, value)) return;
            Raise(nameof(Glyph));
            ExpandedChanged?.Invoke(this);
        }
    }
}
