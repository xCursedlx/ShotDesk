using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed partial class MainViewModel
{
    CloudSync? _sync;
    /// <summary>Какие папки снимали галочкой в окне выкладки; задаёт приложение при запуске.</summary>
    public CloudSelectionMemory? CloudMemory { get; set; }
    /// <summary>Выкладка в облако; задаёт приложение при запуске.</summary>
    public CloudSync? Sync
    {
        get => _sync;
        set
        {
            _sync = value;
            if (value == null) return;
            value.Status += text => PostStatus(text);
            value.Changed += () => PostUi(() => { Raise(nameof(CloudRunning)); Raise(nameof(CloudButtonText)); });
            value.LinksReady += text => PostUi(() => CloudLinksReady?.Invoke(text));
        }
    }

    /// <summary>Ссылки на выложенные папки (строки «имя — ссылка»): окно кладёт их в буфер обмена.</summary>
    public event Action<string>? CloudLinksReady;

    /// <summary>Ставит кадры папки (с вложенными) в очередь выкладки в облако.</summary>
    public void UploadFolderToCloud(TreeRowVM row, bool publish = false)
    {
        if (Sync == null) { ShowStatus("Облако недоступно в этой сборке."); return; }
        if (row.Kind != RowKind.Folder) return;
        Sync.UploadFolder(row.Path, publish);
    }

    /// <summary>Недельный отчёт: таблетки, вакцины, ПМП и справки недели (если справки заведены в настройках) уходят в папку «dd.mm - dd.mm».</summary>
    public void UploadWeekReportToCloud(TreeRowVM row, bool publish = false)
    {
        if (Sync == null) { ShowStatus("Облако недоступно в этой сборке."); return; }
        if (row.Kind != RowKind.Folder || !LibraryScanner.IsWeekFolder(row.Name)) { ShowStatus("Недельный отчёт выкладывается с папки недели (30.11–06.12)."); return; }
        var (actions, tops) = CloudReportPlan.Folders(_s);
        Sync.UploadWeekReport(row.Path, actions, publish, tops);
    }

    /// <summary>Окно «Выложить в облако» для папки из дерева: у недели есть выбор «только недельный отчёт».</summary>
    public void OpenCloudUpload(TreeRowVM row)
    {
        if (Sync == null) { ShowStatus("Облако недоступно в этой сборке."); return; }
        if (row.Kind != RowKind.Folder) return;
        bool week = row.IsWeek;
        var vm = new CloudUploadVM(week ? CloudUploadKind.Week : CloudUploadKind.Folder, "Выложить в облако",
            week ? $"Неделя {row.Title}: кадры будут лежать в папке с датами недели." : $"Папка «{row.Name}» целиком, со всем, что внутри.");
        vm.ReportText = "Недельный отчёт: " + CloudReportPlan.Describe(_s) + ". Состав — в Настройках → Облако.";
        try { vm.SetTree(UploadScan.Scan(row.Path), Sync.PreviewDestination(row.Path), CloudMemory, new[] { _s.ReviewFolder, _s.IncomingFolder }); }
        catch (Exception ex) { AppLog.Write("Облако: не удалось прочитать папку для выбора: " + ex.Message); }   // без дерева выкладывается вся папка
        vm.Confirmed += (_, reportOnly, link) =>
        {
            if (week && reportOnly) UploadWeekReportToCloud(row, link); else UploadFolderToCloud(row, link);
        };
        vm.SelectionConfirmed += (paths, link) => Sync?.UploadSelection(paths, link);
        ShowCloudUpload(vm);
    }

    /// <summary>Окно «Выложить в облако» для выбранных кадров: спрашивает название папки.</summary>
    public void OpenCloudUpload(IReadOnlyList<ThumbVM> shots)
    {
        if (Sync == null) { ShowStatus("Облако недоступно в этой сборке."); return; }
        if (shots.Count == 0) return;
        var paths = shots.Select(s => s.Path).ToList();
        var vm = new CloudUploadVM(CloudUploadKind.Files, "Выложить в облако",
            shots.Count == 1 ? "Выбран 1 кадр. Он попадёт в папку с этим названием." : $"Выбрано кадров: {shots.Count}. Все попадут в папку с этим названием.",
            "Кадры " + _now.ToString("dd.MM HH:mm"));
        vm.Confirmed += (name, _, link) => Sync?.UploadFiles(paths, name ?? "", link);
        ShowCloudUpload(vm);
    }

    void ShowCloudUpload(CloudUploadVM vm)
    {
        if (_page != null) return;
        vm.CloseRequested += () => PageClosed(vm);
        ShowPage(vm, compact: true, maxWidth: 560);
    }

    public void ResumeCloud() => Sync?.Resume();

    public bool CloudAvailable => _sync != null;
    /// <summary>Классический стиль: облако в строке состояния — кнопка страницы «Облако»; новый — только состояние (раздел на рейке).</summary>
    public bool ShowCloudChip => CloudAvailable && IsClassicStyle;
    public bool ShowCloudText => CloudAvailable && IsNewStyle;
    public bool CloudRunning => _sync?.Running == true;
    /// <summary>Новый стиль: в строке состояния облако только подписано — какое подключено («Яндекс Диск» / «Google Диск»);
    /// ход выкладки и так виден в строке сообщений, а страница «Облако» — на рейке.</summary>
    public string CloudInfoText => "☁ " + (_sync?.CloudName ?? "Облако");
    public string CloudButtonText => CloudRunning ? "☁ Выкладка идёт — открыть список" : "☁ " + (_sync?.CloudName ?? "Облако") + ": выложенное и ссылки";
    ICommand? _openCloud, _cancelCloud;
    public ICommand OpenCloudCommand => _openCloud ??= new RelayCommand(OpenCloud);
    /// <summary>Отмена выкладки из строки состояния: всё невыложенное убирается из очереди, подтверждение не нужно (ничего не удаляется).</summary>
    public ICommand CancelCloudCommand => _cancelCloud ??= new RelayCommand(() => _sync?.Cancel());

    public event Action<CloudVM>? CloudRequested;
    void OpenCloud()
    {
        if (_sync == null || _page is CloudVM) return;
        var vm = new CloudVM(_sync);
        vm.CloseRequested += () => { vm.Detach(); PageClosed(vm); };
        CloudRequested?.Invoke(vm);
        ShowPage(vm, compact: true, maxWidth: 860);
        if (_sync.Cloud.Session.SignedIn && _sync.Registry.Snapshot().Count > 0) _ = vm.CheckAsync();   // сразу сверяем с Диском: что уже удалено
    }

    void PostStatus(string text) => PostUi(() => ShowStatus(text));

    void PostUi(Action act)
    {
        var ctx = _uiContext;
        if (ctx != null) ctx.Post(_ => act(), null); else act();
    }
}
