using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Папка в дереве окна выкладки: галочка с тремя состояниями и счётчики кадров и размера.</summary>
public sealed class UploadNode : ObservableObject
{
    readonly ScanNode _scan;
    readonly Action _changed;
    bool _self = true;   // свои кадры папки (не во вложенных) выбраны
    bool? _state = true;

    public UploadNode(ScanNode scan, UploadNode? parent, Action changed)
    {
        _scan = scan; Parent = parent; _changed = changed;
        foreach (var c in scan.Children) Children.Add(new UploadNode(c, this, changed));
    }

    public UploadNode? Parent { get; }
    /// <summary>Путь от выкладываемой папки через «/»: «Ранг_10/Вакцины/Город». Одноимённые папки в разных местах различаются.</summary>
    public string RelPath => Parent == null ? "" : (Parent.RelPath.Length == 0 ? Name : Parent.RelPath + "/" + Name);
    public int Depth => Parent == null ? 0 : Parent.Depth + 1;
    public double Indent => Depth * 20;
    public List<UploadNode> Children { get; } = new();
    public string Name => _scan.Name;
    public string Path => _scan.Path;
    public int OwnFiles => _scan.Files.Count;
    public int TotalFiles => _scan.TotalFiles;
    public long TotalBytes => _scan.TotalBytes;
    public int SelectedFiles => (_self ? OwnFiles : 0) + Children.Sum(c => c.SelectedFiles);
    public long SelectedBytes => (_self ? _scan.Files.Sum(f => f.Size) : 0) + Children.Sum(c => c.SelectedBytes);
    public string Counters => $"{TotalFiles} {Plural(TotalFiles, "кадр", "кадра", "кадров")} · {CloudMessages.Bytes(TotalBytes)}";

    /// <summary>true — выбрано всё, null — часть, false — ничего. Нажатие всегда даёт «всё» или «ничего»: частичное состояние ставится только выбором вложенных папок.</summary>
    public bool? IsChecked
    {
        get => _state;
        set { SetAll(value == true); _changed(); }
    }

    public IEnumerable<string> SelectedPaths()
    {
        if (_self) foreach (var f in _scan.Files) yield return f.Path;
        foreach (var c in Children) foreach (var p in c.SelectedPaths()) yield return p;
    }

    /// <summary>Ставит папку и всё внутри в «выбрано» или «не выбрано».</summary>
    public void SetAll(bool on)
    {
        _self = on;
        foreach (var c in Children) c.SetAll(on);
        Refresh();
    }

    /// <summary>Пересчитывает состояние галочки по вложенным и сообщает наверх.</summary>
    internal void Refresh()
    {
        var kids = Children;
        bool all = (_self || OwnFiles == 0) && kids.All(c => c._state == true);
        bool none = (!_self || OwnFiles == 0) && kids.All(c => c._state == false);
        bool? st = all ? true : none ? false : null;
        _state = st;
        Raise(nameof(IsChecked));
        Raise(nameof(SelectedFiles));
        Parent?.Refresh();
    }

    /// <summary>Все папки дерева, начиная с этой.</summary>
    public IEnumerable<UploadNode> Walk() { yield return this; foreach (var c in Children) foreach (var n in c.Walk()) yield return n; }

    static string Plural(int n, string one, string few, string many)
    {
        n = Math.Abs(n) % 100; var d = n % 10;
        return n is > 10 and < 20 ? many : d == 1 ? one : d is >= 2 and <= 4 ? few : many;
    }
}
