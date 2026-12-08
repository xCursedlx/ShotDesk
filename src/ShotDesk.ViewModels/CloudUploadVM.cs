using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public enum CloudUploadKind { Folder, Week, Files }

/// <summary>Окно «Выложить в облако»: одна форма для папки, недели (недельный отчёт) и выбранных кадров.</summary>
public sealed class CloudUploadVM : ObservableObject
{
    string _name, _error = "";
    bool _reportOnly = true, _makeLink = true;

    UploadNode? _root;
    CloudSelectionMemory? _memory;
    string _destination = "";
    string _summary = "";

    public CloudUploadVM(CloudUploadKind kind, string title, string subtitle, string defaultName = "")
    {
        Kind = kind; Title = title; Subtitle = subtitle; _name = defaultName;
        UploadCommand = new RelayCommand(Submit);
        CancelCommand = new RelayCommand(() => CloseRequested?.Invoke());
    }

    public CloudUploadKind Kind { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public bool IsWeek => Kind == CloudUploadKind.Week;
    public bool IsFiles => Kind == CloudUploadKind.Files;
    /// <summary>Подпись переключателя недельного отчёта с текущим составом.</summary>
    public string ReportText { get; set; } = "Недельный отчёт: таблетки, вакцины, ПМП, справки";

    /// <summary>Только таблетки, вакцины, ПМП и справки (для недели).</summary>
    public bool ReportOnly { get => _reportOnly; set { if (Set(ref _reportOnly, value)) { Raise(nameof(ShowTree)); Raise(nameof(NothingSelected)); } } }
    /// <summary>Открыть выложенное по ссылке и скопировать её в буфер.</summary>
    public bool MakeLink { get => _makeLink; set => Set(ref _makeLink, value); }
    /// <summary>Название папки в облаке (для выбранных кадров).</summary>
    public string Name { get => _name; set { if (Set(ref _name, value)) Error = ""; } }
    public string Error { get => _error; private set { if (Set(ref _error, value)) Raise(nameof(HasError)); } }
    public bool HasError => _error.Length > 0;

    /// <summary>Дерево папок для выбора (для папки и недели). Корень — сама выкладываемая папка.</summary>
    public UploadNode? Root => _root;
    public IReadOnlyList<UploadNode> Tree => _root == null ? Array.Empty<UploadNode>() : _root.Walk().ToList();   // плоский список с отступами по глубине
    public bool HasTree => _root != null;
    /// <summary>Выбор вручную показывается всегда для папки и только при выключенном «недельном отчёте» для недели.</summary>
    public bool ShowTree => HasTree && !(IsWeek && _reportOnly);
    /// <summary>Куда в облаке лягут кадры: «/EMS/Прогулы 02.12 12:28-12:51».</summary>
    public string Destination { get => _destination; private set => Set(ref _destination, value); }
    public bool HasDestination => _destination.Length > 0;
    /// <summary>«Выбрано 38 из 52 кадров · 10,2 МБ».</summary>
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public bool NothingSelected => ShowTree && _root != null && _root.SelectedFiles == 0;

    /// <summary>Подключает дерево: scan — результат сканирования, memory — запомненные снятые папки.</summary>
    public void SetTree(ScanNode scan, string destination, CloudSelectionMemory? memory, IEnumerable<string>? offByDefault = null)
    {
        _memory = memory;
        _root = new UploadNode(scan, null, OnTreeChanged);
        // неразобранные кадры («На проверку», «В обработке») по умолчанию не выкладываются
        var off = (offByDefault ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var n in _root.Walk().Where(n => n.Parent != null && (off.Contains(n.Name) || (memory?.IsOff(n.RelPath) ?? false)))) n.SetAll(false);
        Destination = destination; Raise(nameof(HasDestination));
        Raise(nameof(Root)); Raise(nameof(Tree)); Raise(nameof(HasTree)); Raise(nameof(ShowTree));
        OnTreeChanged();
    }

    void OnTreeChanged()
    {
        if (_root == null) return;
        Summary = _root.SelectedFiles == _root.TotalFiles
            ? $"Выбрано всё: {_root.TotalFiles} · {CloudMessages.Bytes(_root.TotalBytes)}"
            : $"Выбрано {_root.SelectedFiles} из {_root.TotalFiles} · {CloudMessages.Bytes(_root.SelectedBytes)}";
        Raise(nameof(NothingSelected));
        if (Error.Length > 0) Error = "";
    }

    /// <summary>Только папки с таким именем остаются отмеченными (быстрый выбор вроде «только таблетки и вакцины»).</summary>
    public void SelectOnlyFolders(IEnumerable<string> names)
    {
        if (_root == null) return;
        var set = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Go(UploadNode n)
        {
            if (n.Parent != null && set.Contains(n.Name)) { n.SetAll(true); return; }
            n.SetAll(false);
            foreach (var c in n.Children) Go(c);
        }
        Go(_root);
        foreach (var n in _root.Walk()) n.Refresh();
        OnTreeChanged();
    }

    /// <summary>Кадры, которые пойдут в облако при выкладке из дерева.</summary>
    public List<string> SelectedPaths() => _root?.SelectedPaths().ToList() ?? new();

    public ICommand UploadCommand { get; }
    public ICommand CancelCommand { get; }
    public event Action? CloseRequested;
    /// <summary>Нажали «Выложить»: (название папки или null, только отчёт, со ссылкой).</summary>
    public event Action<string?, bool, bool>? Confirmed;
    /// <summary>Нажали «Выложить» при выборе из дерева: (выбранные кадры, со ссылкой).</summary>
    public event Action<IReadOnlyList<string>, bool>? SelectionConfirmed;

    void Submit()
    {
        string? name = null;
        if (IsFiles)
        {
            name = RemotePaths.CleanFolderName(_name);
            if (name == null) { Error = "Введите название папки. Нельзя знаки \\ / * ? \" < > |."; return; }
        }
        if (ShowTree && _root != null)
        {
            if (_root.SelectedFiles == 0) { Error = "Ничего не выбрано: отметьте хотя бы одну папку."; return; }
            if (_memory != null)
                foreach (var n in _root.Walk().Where(n => n.Parent != null && n.IsChecked != null && !(n.IsChecked == false && n.Parent.IsChecked == false))) _memory.Remember(n.RelPath, n.IsChecked == true);   // у снятой папки вложенные отдельно не запоминаем
            SelectionConfirmed?.Invoke(SelectedPaths(), _makeLink);
            CloseRequested?.Invoke();
            return;
        }
        Confirmed?.Invoke(name, _reportOnly, _makeLink);
        CloseRequested?.Invoke();
    }
}
