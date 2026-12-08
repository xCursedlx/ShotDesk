using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: список файлов папки: загрузка, сортировка, выбранный кадр. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- файлы ------------------------------------------------------------

    /// <summary>Загружать список файлов в фоне (задаёт приложение; в тестах по умолчанию синхронно).</summary>
    public bool BackgroundLoading { get; set; }
    /// <summary>Последняя начатая загрузка списка: тест или приложение может дождаться её конца.</summary>
    public Task FilesLoading { get; private set; } = Task.CompletedTask;
    int _loadToken;
    bool _filesBusy;
    /// <summary>Идёт загрузка списка кадров: показывается «Загрузка…».</summary>
    public bool FilesBusy { get => _filesBusy; private set { if (Set(ref _filesBusy, value)) Raise(nameof(HasNoFiles)); } }

    List<ThumbVM> ReadFiles(TreeRowVM row)
    {
        IReadOnlyList<string> paths = row.Kind == RowKind.AllReview
            ? LibraryScanner.ReviewFiles(_s.RootFolder, _s)
            : EnumeratePngs(row.Path);
        IEnumerable<ThumbVM> all = ThumbVM.CollapseCopies(paths.Select(p => new ThumbVM(p, ShotMetaReader.Read(_s.RootFolder, p, _s), _s)));
        var from = FilterFrom; var to = FilterTo;
        if (from != null && to != null) all = all.Where(t => t.SortTime >= from && t.SortTime <= to);
        // сначала новые: из папки берутся FileLimit самых новых кадров, а выбранный порядок применяется уже к ним (ShowFiles)
        return SortThumbs(all, ThumbSort.Time, _s).ToList();
    }

    /// <summary>Все png в папке и подпапках; недоступные папки пропускаются, а не обрывают список.</summary>
    static List<string> EnumeratePngs(string folder)
    {
        if (!Directory.Exists(folder)) return new();
        return Directory.EnumerateFiles(folder, "*.png", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList();
    }

    void ShowFiles(TreeRowVM row, List<ThumbVM> items)
    {
        var shown = SortThumbs(items.Take(FileLimit), _thumbSort, _s).ToList();
        _shownRowPath = row.Path;
        // тот же набор кадров в том же порядке: ничего не перестраиваем, миниатюры остаются на месте
        bool unchanged = Files.Count == shown.Count && Files.Zip(shown).All(p => p.First.Path == p.Second.Path);
        if (!unchanged)
        {
            var keep = _selectedFile?.Path;
            _suspendSelection = true;
            try
            {
                Files.Clear();
                foreach (var t in shown) Files.Add(t);
            }
            finally { _suspendSelection = false; }
            // выбранный кадр остаётся выбранным, если он ещё в папке
            if (keep != null) SelectedFile = shown.FirstOrDefault(t => string.Equals(t.Path, keep, StringComparison.OrdinalIgnoreCase));
        }
        FolderTitle = row.Kind == RowKind.AllReview ? "Все на проверку" : TitleOf(row.Path);
        CountText = (items.Count > FileLimit
            ? $"{Plural(items.Count, "скриншот", "скриншота", "скриншотов")} (показаны {FileLimit} новейших)"
            : Plural(items.Count, "скриншот", "скриншота", "скриншотов")) + (HasFilter ? " · по фильтру" : "");
        Raise(nameof(HasNoFiles)); Raise(nameof(EmptyText)); Raise(nameof(EmptyHint));
    }

    void LoadFiles()
    {
        var token = ++_loadToken;
        var row = _selectedRow;
        // обновление той же папки (новый кадр, порядок): список не очищаем и «Загрузка…» не показываем, чтобы не мигало
        bool same = row != null && row.Path == _shownRowPath;
        if (!same)
        {
            _shownRowPath = null;
            Files.Clear();
            SelectedFile = null;
        }
        if (row == null)
        {
            FilesBusy = false;
            FolderTitle = "Выберите папку слева";
            CountText = "";
            Raise(nameof(HasNoFiles)); Raise(nameof(EmptyText)); Raise(nameof(EmptyHint));
            FilesLoading = Task.CompletedTask;
            return;
        }

        if (!BackgroundLoading)
        {
            FilesBusy = false;
            try { ShowFiles(row, ReadFiles(row)); }
            catch (Exception ex) { AppLog.Write("Список кадров: " + ex); ShowFiles(row, new()); StatusText = "Не удалось прочитать папку: " + ex.Message; }
            FilesLoading = Task.CompletedTask;
            return;
        }
        if (!same) ShowLoadingState(row);
        FilesLoading = LoadFilesAsync(row, token);
    }

    void ShowLoadingState(TreeRowVM row)
    {
        _shownRowPath = null;
        Files.Clear();
        SelectedFile = null;
        FilesBusy = true;
        FolderTitle = row.Kind == RowKind.AllReview ? "Все на проверку" : TitleOf(row.Path);
        CountText = "Загрузка…";
        Raise(nameof(HasNoFiles)); Raise(nameof(EmptyText)); Raise(nameof(EmptyHint));
    }

    /// <summary>Сколько мс показывать загрузку при переходе в другую папку, даже если список прочитан быстрее:
    /// иначе анимация загрузки мелькала бы незаметно.</summary>
    public int MinLoadingMs { get; set; } = 600;

    async Task LoadFilesAsync(TreeRowVM row, int token)
    {
        List<ThumbVM>? items = null; Exception? error = null;
        var started = DateTime.UtcNow;
        bool showedLoading = FilesBusy;
        try
        {
            items = await Task.Run(() => ReadFiles(row));
            if (showedLoading && MinLoadingMs > 0)
            {
                var rest = TimeSpan.FromMilliseconds(MinLoadingMs) - (DateTime.UtcNow - started);
                if (rest > TimeSpan.Zero) await Task.Delay(rest);
            }
        }
        catch (Exception ex) { error = ex; }
        if (token != _loadToken) return;                 // за это время выбрали другую папку
        FilesBusy = false;
        if (error != null)
        {
            AppLog.Write("Список кадров: " + error);
            ShowFiles(row, new());
            StatusText = "Не удалось прочитать папку: " + error.Message;
            return;
        }
        ShowFiles(row, items!);
    }

    /// <summary>Порядок миниатюр: по времени (новые сверху) либо по действию или месту, а внутри группы по времени.</summary>
    public static IEnumerable<ThumbVM> SortThumbs(IEnumerable<ThumbVM> items, ThumbSort mode, Settings s) => mode switch
    {
        // по действию: сначала действия в порядке настроек, затем кадры событий отдела, дежурств и брифингов без действия
        // (каждый вид отдельно: «Прогулы», «Рация»…), в конце — без действия; внутри группы новые сверху
        ThumbSort.Action => items.OrderBy(t => t.GroupAction is { } a ? ActionOrder(s, a) : t.ActionGroup.Length > 0 ? int.MaxValue - 1 : int.MaxValue)
                                 .ThenBy(t => t.ActionGroup, StringComparer.CurrentCulture).ThenByDescending(t => t.SortTime),
        // сначала новые, по действиям: порядок как у «Сначала новые»; сетка сама ставит заголовок там, где меняется действие
        // (12 кадров «Прогулы», 2 «Таблетка», 1 «ПМП», снова 4 «Прогулы»…)
        ThumbSort.ActionRecent => items.OrderByDescending(t => t.SortTime),
        ThumbSort.Place => items.OrderBy(t => t.Meta.Place is { } p ? (int)p : int.MaxValue).ThenByDescending(t => t.SortTime),
        _ => items.OrderByDescending(t => t.SortTime),
    };

    static int ActionOrder(Settings s, ActionKind a)
    {
        var i = s.Actions.FindIndex(x => x.Kind == a);
        return i < 0 ? int.MaxValue - 1 : i;
    }

    public static IReadOnlyList<Choice<ThumbSort>> SortChoices { get; } = new List<Choice<ThumbSort>>
    {
        new("Сначала новые", ThumbSort.Time),
        new("Сначала новые, по действиям", ThumbSort.ActionRecent),
        new("По действию", ThumbSort.Action),
        new("По месту", ThumbSort.Place),
    };

    /// <summary>Деление сетки на группы с заголовками: в новом стиле по дням (список всегда «сначала новые»), в классическом — без групп.</summary>
    public string ThumbGroupMode => ThumbGroups.For(_thumbSort);

    /// <summary>Подпись кнопки порядка в шапке сетки: «Сначала новые», «По действию», «По месту».</summary>
    public string ThumbSortText => SortChoices.FirstOrDefault(c => c.Value == _thumbSort)?.Label ?? SortChoices[0].Label;

    // Порядок кадров выбирается кнопкой на время работы и не сохраняется: каждый запуск начинается со «Сначала новые»
    // (старое значение ThumbSort в настройках больше ни на что не влияет).
    ThumbSort _thumbSort = ThumbSort.Time;

    public ThumbSort ThumbSortMode
    {
        get => _thumbSort;
        set
        {
            if (_thumbSort == value) return;
            _thumbSort = value;
            Raise();
            Raise(nameof(ThumbGroupMode));
            Raise(nameof(ThumbSortText));
            LoadFiles();
        }
    }

    string TitleOf(string folder)
    {
        var rel = Path.GetRelativePath(_s.RootFolder, folder);
        return string.Join(" / ", rel.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => LibraryScanner.IsWeekFolder(p) ? p.Replace('_', '–') : p));
    }

    void ShowDetails()
    {
        _plateAction = null;
        var t = _selectedFile;
        if (t == null)
        {
            ActionText = ShiftText = PlaceText = TimeText = CameraText = PlateText = PhoneText = "";
            ActionName = ""; ActionHue = ActionPalette.None;
            return;
        }
        var m = t.Meta;
        // кадр события HAD: вместо «не определено» — событие и шаг («Рация · 10-4»)
        var hadCaption = m.Action == null && m.Kind == ShotKind.Had
            && ShotMetaReader.ParseName(System.IO.Path.GetFileName(t.Path), _s).Label is { } hl ? HadNaming.Caption(hl, _s) : null;
        ActionText = m.Action != null
            ? $"{_s.LabelOf(m.Action.Value)} ({(m.Kind == ShotKind.Action ? "по папке" : "по имени файла")})"
            : hadCaption != null ? hadCaption + " (по имени файла)" : "не определено";
        ActionName = m.Action != null ? _s.LabelOf(m.Action.Value) : hadCaption ?? "не определено";
        ActionHue = hadCaption != null ? ActionPalette.DutyHue : ActionPalette.HueOf(_s, m.Action);
        ShiftText = m.Action is { } ak && _s.SplitsByShift(ak)
            ? (TimeRules.ShiftOf(t.SortTime, _s) == Shift.Day ? _s.DayName : _s.NightName) + " (по времени МСК)"
            : "—";
        PlaceText = m.Place != null ? _s.PlaceNames[m.Place.Value] : "не определено";
        TimeText = t.SortTime.ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture);
        CameraText = PlateText = PhoneText = "…";
    }

    /// <summary>Пауза перед распознаванием выбранного кадра (мс): при быстром листании распознаётся только последний.</summary>
    public int AnalyzeDelayMs { get; set; } = 250;

    bool TryCachedAnalysis(string path, out FrameAnalysis frame)
    {
        frame = null!;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (_analysisCache)
                if (_analysisCache.TryGetValue(path, out var c) && c.Stamp == stamp) { frame = c.Frame; return true; }
        }
        catch { }
        return false;
    }

    void StoreAnalysis(string path, FrameAnalysis frame)
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(path);
            lock (_analysisCache)
            {
                if (_analysisCache.Count >= 64) _analysisCache.Clear();
                _analysisCache[path] = (stamp, frame);
            }
        }
        catch { }
    }

    async Task AnalyzeAsync(ThumbVM t)
    {
        if (_recognizer == null)
        {
            CameraText = "Камера ?"; PlateText = "Плашка ?"; PhoneText = "Телефон ?";
            return;
        }
        try
        {
            if (!TryCachedAnalysis(t.Path, out var frame))
            {
                // листание кадров: распознаём только тот, на котором остановились
                if (AnalyzeDelayMs > 0)
                {
                    await Task.Delay(AnalyzeDelayMs);
                    if (!ReferenceEquals(_selectedFile, t)) return;
                }
                var bytes = await Task.Run(() => File.ReadAllBytes(t.Path));
                frame = await _recognizer.AnalyzeAsync(bytes);
                StoreAnalysis(t.Path, frame);
            }
            if (!ReferenceEquals(_selectedFile, t)) return;
            _plateAction = _plates.PickBottom(frame.Plates);
            CameraText = frame.HasBodycam ? "Камера ✓" : "Камера —";
            PlateText = _plateAction != null ? "Плашка ✓" : "Плашка —";
            PhoneText = frame.HasPhoneWithTime ? "Телефон ✓" : "Телефон —";
            if (_plateAction != null && _transfer is { } open && string.Equals(open.FilePath, t.Path, StringComparison.OrdinalIgnoreCase))
                open.SuggestAction(_plateAction.Value);
            if (t.Meta.Action == null && _plateAction != null)
            {
                ActionText = $"{_s.LabelOf(_plateAction.Value)} (по плашке)";
                ActionName = _s.LabelOf(_plateAction.Value); ActionHue = ActionPalette.HueOf(_s, _plateAction);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Анализ кадра в проводнике: " + ex);
            if (ReferenceEquals(_selectedFile, t)) { CameraText = "Камера ?"; PlateText = "Плашка ?"; PhoneText = "Телефон ?"; }
        }
    }
}
