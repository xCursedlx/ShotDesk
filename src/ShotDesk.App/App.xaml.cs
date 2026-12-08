using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using ShotDesk.Core;
using ShotDesk.Platform;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

public partial class App : Application
{
    readonly MskClock _clock = new();
    AppRuntime? _runtime;
    TrayIcon? _tray;
    MainWindow? _window;
    NotesVM? _notesVm;
    NotesWindow? _notesWindow;
    NoteBackups? _noteBackups;
    HotkeyHost? _notesKey;
    string _notesStatePath = "";
    string _mainStatePath = "";
    MainWindowState _mainState = new();
    System.Windows.Threading.DispatcherTimer? _mainPlaceTimer;
    Settings? _settings;
    UpdateFlow? _updates;
    Mutex? _instanceLock;
    EventWaitHandle? _showSignal;
    bool _exiting, _trayHintShown, _started;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Dpi.Enable();
        // Закрытием программы управляем сами: окно может прятаться в трей, а окно напоминаний не должно её удерживать.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            AppLog.Write("Аварийная ошибка" + (args.IsTerminating ? " (программа закрывается)" : "") + ": " + args.ExceptionObject);
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLog.Write("Необработанная ошибка фоновой задачи: " + args.Exception);
            args.SetObserved();
        };
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Write("Необработанная ошибка: " + args.Exception);
            args.Handled = true;
            Dialogs.Info("Произошла ошибка", args.Exception.Message + "\nПодробности в журнале (папка logs).");
            if (!_started)
            {
                // Запуск не удался: без окна и значка программа осталась бы невидимым процессом, блокирующим новый запуск.
                _exiting = true;
                Shutdown();
            }
        };

        // Полоса заголовка у всех окон в цветах темы; при смене дня и ночи перекрашивается сразу
        static (byte, byte, byte) Rgb(object? brush, byte r, byte g, byte b) =>
            brush is System.Windows.Media.SolidColorBrush sb ? (sb.Color.R, sb.Color.G, sb.Color.B) : (r, g, b);
        void PaintTitleBar(Window w)
        {
            if (w is OverlayWindow) return;
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            if (h == IntPtr.Zero) return;
            TitleBarTheme.Apply(h, Rgb(w.Background, 0xFB, 0xFA, 0xF7), Rgb(Resources["LineBrush"], 0xE0, 0xDA, 0xCC),
                Rgb(Resources["TextBrush"], 0x2B, 0x2A, 0x27), ThemeManager.IsDark);
        }
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Window w) PaintTitleBar(w);
        }));
        ThemeManager.Changed += _ => Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (Window w in Windows) PaintTitleBar(w);
        }), System.Windows.Threading.DispatcherPriority.Background);

        var opt = ParseArgs(e.Args);
        var dataDir = opt.GetValueOrDefault("data") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShotDesk");

        if (!AcquireSingleInstance(dataDir, opt.ContainsKey("restart")))
        {
            Shutdown();
            return;
        }
        var settingsPath = Path.Combine(dataDir, "settings.json");
        var statePath = Path.Combine(dataDir, "state.json");
        AppLog.Directory = Path.Combine(dataDir, "logs");

        var settings = Settings.LoadOrCreate(settingsPath);
        _settings = settings;
        Motion.Register();
        Motion.Configure(settings.AnimationsEnabled, Motion.Scale(settings.AnimationSpeed));
        UiStyleLoader.Apply(this, settings.UiStyle);   // до первого окна: стиль берётся при загрузке окон
        ThemeManager.Update(settings, _clock.Now);
        var devRoot = opt.TryGetValue("root", out var root);
        if (devRoot) settings.RootFolder = root!;

        // Первый запуск: мастер. С ключом --root (проверки разработчика), --tray и --skip-wizard он не показывается.
        if (!settings.FirstRunCompleted && !devRoot && !opt.ContainsKey("tray") && !opt.ContainsKey("skip-wizard"))
        {
            var wiz = new WizardVM(settings, settingsPath, new EnvironmentProbe(settings), new AutoStartAdapter());
            var ww = new WizardWindow { DataContext = wiz };
            wiz.Finished += () => ww.Close();
            wiz.InstallOcrRequested += async () =>
            {
                wiz.SetOcrInstalling(true);
                try
                {
                    await Task.Run(() =>
                    {
                        var psi = new ProcessStartInfo("powershell.exe",
                            "-NoProfile -ExecutionPolicy Bypass -Command \"Add-WindowsCapability -Online -Name 'Language.OCR~~~ru-RU~0.0.1.0'\"")
                        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                        using var p = Process.Start(psi);
                        p?.WaitForExit();
                    });
                }
                catch { /* отказ в запросе администратора: остаётся ручная проверка */ }
                wiz.SetOcrInstalling(false);
            };
            ww.ShowDialog();
            if (!settings.FirstRunCompleted) { Shutdown(); return; }   // окно закрыли, не закончив настройку
        }
        var state = AppState.Load(statePath);
        var schedule = new ScheduleStore(Path.Combine(dataDir, "schedule.json"), settings);
        var mover = new MoveService(settings, Path.Combine(dataDir, "journal.json"), schedule);

        var ocr = WinOcrRecognizer.TryCreate(settings);   // null без русского пакета OCR

        var vm = new MainViewModel(settings, state, mover, new RecycleBinTrash(), ocr,
            settingsPath, statePath, _clock.Now, schedule);
        vm.Confirm = Dialogs.Confirm;
        vm.ErrorReporter = text => Dialogs.Info("Не удалось выполнить действие", text);
        vm.BackgroundLoading = true;
        vm.AutoClearStatus = true;
        vm.PromptText = (title, hint, initial, validate) => Dialogs.PromptText(title, hint, initial, validate);
        vm.PickFolder = Dialogs.PickFolder;
        vm.PickBriefing = Dialogs.PickBriefing;
        vm.PickDuty = Dialogs.PickDuty;
        vm.PickHadEvent = Dialogs.PickHadEvent;
        vm.OpenCurrentWeek();   // вместо пустого экрана при запуске: сразу кадры текущей недели
        vm.OpenFileRequested += path =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Write("Не удалось открыть файл: " + ex.Message); }
        };

        vm.AutoStart = new AutoStartAdapter();
        vm.ReviewLog = new ReviewLog(Path.Combine(dataDir, "review.json"));
        vm.AppVersion = UpdateFlow.CurrentVersion() is { Revision: > 0 } cv ? cv.ToString(4) : UpdateFlow.CurrentVersion().ToString(3);
        // облако: токены шифруются DPAPI и лежат в данных программы; client_id — из настроек или из файла рядом с программой.
        // Работает одно облако, выбранное в настройках; у Яндекса прежние имена файлов состояния, у Google свои (cloud-google-*).
        var kind = CloudController.KindOf(settings.CloudProvider);
        var tag = kind == CloudKind.Google ? "cloud-google-" : "cloud-";
        var gFile = CloudController.ReadGoogleClientFile(Path.Combine(AppContext.BaseDirectory, "cloud-google.txt"));
        var cloud = new CloudController(
            new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(30) },
            new TokenStore(Path.Combine(dataDir, tag + "tokens.bin"), new DpapiProtector()),
            kind == CloudKind.Google ? gFile.Id : CloudController.ReadClientIdFile(Path.Combine(AppContext.BaseDirectory, "cloud-client.txt")),
            kind, kind == CloudKind.Google ? gFile.Secret : "");
        cloud.Apply(settings);
        vm.Cloud = cloud;
        vm.ActiveUiStyle = UiStyleLoader.Current;
        var sync = new CloudSync(cloud, new UploadQueue(Path.Combine(dataDir, tag + "queue.json")),
            new CloudRegistry(Path.Combine(dataDir, tag + "registry.json")), () => settings.RootFolder,
            names: new CloudNames(Path.Combine(dataDir, tag + "names.json")));
        vm.Sync = sync;
        vm.CloudMemory = new CloudSelectionMemory(Path.Combine(dataDir, tag + "selection.json"));
        vm.CloudRequested += cv =>
        {
            cv.CopyRequested += text =>
            {
                try { System.Windows.Clipboard.SetText(text); }
                catch (Exception ex) { Dialogs.Info("Не удалось скопировать", ex.Message); }
            };
            cv.OpenUrlRequested += url => vm.OpenUrl?.Invoke(url);
        };
        vm.CloudLinksReady += text =>
        {
            try { System.Windows.Clipboard.SetText(text); vm.ShowStatus("Облако: ссылка скопирована в буфер обмена."); }
            catch (Exception ex) { AppLog.Write("Облако: буфер обмена занят: " + ex.Message); vm.ShowStatus("Облако: папка открыта по ссылке, но буфер обмена занят. Ссылка: " + text); }
        };
        vm.OpenUrl = url =>
        {
            try { if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Write("Не удалось открыть ссылку: " + ex.Message); }
        };
        var window = new MainWindow { DataContext = vm, Title = "ShotDesk " + vm.AppVersion };
        MainWindow = window;
        _window = window;

        _runtime = new AppRuntime(settings, state, schedule, vm, ocr, _clock);

        vm.DutyPanelRequested += p =>
        {
            // панель дежурства открывается страницей; пока она открыта, рантайм обновляет её ячейки
            _runtime.TrackPanel(p);
            p.CloseRequested += () => { _runtime.UntrackPanel(p); vm.UpdateScheduleStatus(); };
        };

        vm.ReviewRequested += rv =>
        {
            var w = new ReviewWindow { DataContext = rv, Owner = window };
            rv.Closed += () => w.Close();
            w.Show();
        };
        vm.ReportRequested += rv =>
        {
            // отчёт открывается страницей в главном окне; здесь подключаем копирование и сохранение
            rv.CopyRequested += text =>
            {
                try { System.Windows.Clipboard.SetText(text); }
                catch (Exception ex) { Dialogs.Info("Не удалось скопировать", ex.Message); }
            };
            rv.SaveRequested += (text, name) =>
            {
                var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Сохранить отчёт", FileName = name, Filter = "Текст (*.txt)|*.txt" };
                if (dlg.ShowDialog(window) != true) return;
                try { File.WriteAllText(dlg.FileName, text, new System.Text.UTF8Encoding(true)); }
                catch (Exception ex) { Dialogs.Info("Не удалось сохранить", ex.Message); }
            };
        };
        vm.CheckCameraRequested = secs => _runtime.CheckCameraNow(secs);
        vm.HudPlaceRequested += svm => _runtime.BeginHudPlacement(svm);
        vm.TestCardRequested = key => _runtime.ShowTestCard(key);
        vm.ThemePreviewChanged += () => ThemeManager.Update(settings, _clock.Now, vm.ThemePreview);
        vm.SettingsApplied += r =>
        {
            Motion.Configure(settings.AnimationsEnabled, Motion.Scale(settings.AnimationSpeed));
            ThemeManager.Update(settings, _clock.Now);
            if (r.HotkeysChanged) { _runtime.ReloadHotkeys(); RegisterNotesHotkey(); }
            _runtime.RefreshHud();
            cloud.Apply(settings);
            if (r.RestartRequired &&
                Dialogs.Confirm(r.CloudProviderChanged ? "Перезапустить ShotDesk сейчас? Облако изменено, после перезапуска заработает выбранное."
                    : r.UiStyleChanged ? "Перезапустить ShotDesk сейчас? Стиль интерфейса изменён, после перезапуска окна откроются в выбранном стиле."
                    : "Перезапустить ShotDesk сейчас? Папка скриншотов изменена, после перезапуска она заработает везде."))
                Restart();
        };

        // Резервные копии, отчёт для разработчика
        _runtime.Backup = new BackupService(dataDir, settings);
        vm.BackupNowRequested = () => "Копия сделана: " + _runtime.Backup.Create(DateTime.Now);
        _updates = new UpdateFlow(vm, settings, settingsPath, opt.ContainsKey("tray"), Dispatcher, ExitApp, (title, text) => _tray?.Balloon(title, text));
        _updates.Configure();
        vm.ListBackupsRequested = () => _runtime.Backup.List();
        vm.RestoreBackupRequested = name =>
        {
            _runtime.Backup.Restore(name, DateTime.Now);
            Restart();   // при запуске программа заново читает восстановленные файлы
        };
        vm.CopyReportRequested = () =>
        {
            try { Clipboard.SetText(BuildReport(vm, ocr != null)); }
            catch (Exception ex) { Dialogs.Info("Не удалось скопировать", ex.Message); }
        };

        // Значок в трее и закрытие окна
        _tray = new TrayIcon();
        _runtime.TrayBalloon = (title, text) => _tray?.Balloon(title, text);
        _tray.OpenRequested += ShowMain;
        _tray.NotesRequested += () => ShowNotes(activate: true);
        _tray.NotesBackRequested += BringNotesBack;
        _tray.ExitRequested += ExitApp;
        _tray.NewDutyRequested += () => { ShowMain(); vm.NewDutyCommand.Execute(null); };
        _tray.NewBriefingRequested += () => { ShowMain(); vm.NewBriefingCommand.Execute(null); };
        _tray.ScheduleRequested += () => { ShowMain(); vm.OpenScheduleCommand.Execute(null); };
        _tray.CameraDiagRequested += () => { ShowMain(); vm.OpenCameraDiagCommand.Execute(null); };
        _tray.ReviewRequested += () => { ShowMain(); vm.OpenReviewCommand.Execute(null); };
        _tray.ReportRequested += () => { ShowMain(); vm.OpenReportCommand.Execute(null); };
        _tray.ReviewCount = () => vm.ReviewTotal;
        _tray.SettingsRequested += () => { ShowMain(); vm.OpenSettingsCommand.Execute(null); };
        _tray.CheckCameraRequested += () =>
        {
            _tray?.Balloon("Проверка бодикамеры", "Вернитесь в игру: проверка начнётся через 5 секунд.");
            _runtime.CheckCameraNow(5);
        };
        _tray.OpenFolderRequested += () =>
        {
            try
            {
                Directory.CreateDirectory(settings.RootFolder);
                Process.Start(new ProcessStartInfo(settings.RootFolder) { UseShellExecute = true });
            }
            catch (Exception ex) { AppLog.Write("Не удалось открыть папку: " + ex.Message); }
        };
        _tray.QuietChosen += minutes =>
        {
            if (minutes <= 0) _runtime.Quiet.Stop(); else _runtime.Quiet.Start(minutes, _clock.Now);
            UpdateTrayTooltip(vm);
        };
        _tray.SoundToggled += () =>
        {
            settings.SoundEnabled = !settings.SoundEnabled;
            try { settings.Save(settingsPath); } catch (Exception ex) { AppLog.Write("Не удалось сохранить настройки: " + ex.Message); }
        };
        _tray.RankChosen += n => vm.Rank = n;
        _tray.SoundOn = () => settings.SoundEnabled;
        _tray.CurrentRank = () => settings.Rank;
        _tray.QuietText = () => _runtime.Quiet.Text(_clock.Now);
        _tray.StatusLine = () => "ShotDesk " + vm.AppVersion + " · " + (_runtime.Quiet.Text(_clock.Now) ?? vm.CameraStatus);
        SetupNotes(dataDir, opt.ContainsKey("tray"));

        var tipTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        tipTimer.Tick += (_, _) => UpdateTrayTooltip(vm);
        tipTimer.Start();
        UpdateTrayTooltip(vm);

        window.Closing += (_, args) =>
        {
            if (_exiting) return;
            var behavior = settings.CloseBehavior;
            if (behavior == CloseBehavior.Ask)
            {
                var answer = Dialogs.AskClose();
                if (answer == null) { args.Cancel = true; return; }
                behavior = answer.Value.Choice;
                if (answer.Value.Remember)
                {
                    settings.CloseBehavior = behavior;
                    try { settings.Save(settingsPath); } catch (Exception ex) { AppLog.Write("Не удалось сохранить настройки: " + ex.Message); }
                }
            }
            if (behavior == CloseBehavior.Exit) { SaveNotesBeforeExit(); _exiting = true; Shutdown(); return; }
            args.Cancel = true;
            window.Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray?.Balloon("ShotDesk работает в трее", "Горячие клавиши и напоминания продолжают работать. Выход — правой кнопкой по значку.");
            }
        };

        RestoreMainPlacement(window, dataDir);
        if (!opt.ContainsKey("tray")) window.Show();
        window.Dispatcher.BeginInvoke(new Action(vm.ResumeCloud), DispatcherPriority.ApplicationIdle);   // недовыложенное с прошлого раза продолжается само
        _runtime.Start();
        _clock.DriftDetected += offset => Dispatcher.BeginInvoke(new Action(() =>
            _runtime?.ShowInfo("Часы компьютера спешат или отстают",
                $"Расхождение около {Math.Abs(offset.TotalMinutes):0.#} мин. Слоты дежурства и неделя считаются по точному времени из сети; включите автоматическую настройку времени в Windows.")));
        _ = _clock.RunSyncLoopAsync(CancellationToken.None);   // сверка времени МСК по сети в фоне, с повторами
        _started = true;
        try { if (AutoStart.RepairIfStale(Environment.ProcessPath ?? "")) AppLog.Write("Автозапуск указывал на несуществующий файл и исправлен."); }
        catch (Exception ex) { AppLog.Write("Проверка автозапуска: " + ex.Message); }

        // Что нашлось при запуске: повреждённые файлы данных и кадры, не разложенные до закрытия
        Dispatcher.BeginInvoke(new Action(() =>
        {
            var notes = DataRecovery.Notes.ToList();
            DataRecovery.ClearNotes();
            try
            {
                var left = IncomingRecovery.Scan(settings.RootFolder, settings);
                if (left.Count > 0)
                    notes.Add($"В папке «{settings.IncomingFolder}» остались кадры ({left.Count}): они не были разложены до закрытия программы. Разберите их через «Перенос» или «Импорт».");
            }
            catch (Exception ex) { AppLog.Write("Проверка папки обработки: " + ex.Message); }
            if (notes.Count > 0) Dialogs.Info("Проверка данных при запуске", string.Join("\n\n", notes));
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // Срок хранения скриншотов: после обновления и после мастера человек сам указывает, через сколько дней удалять кадры.
        // Пока он не ответил, ничего не удаляется. При запуске в трее (автозапуск) окно не выскакивает, только подсказка.
        if (!settings.RetentionConfirmed)
        {
            if (opt.ContainsKey("tray"))
                Dispatcher.BeginInvoke(new Action(() => _tray?.Balloon("Срок хранения скриншотов",
                    "Откройте ShotDesk и укажите, через сколько дней удалять старые скриншоты. Пока вы этого не сделали, ничего не удаляется.")),
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            else
                Dispatcher.BeginInvoke(new Action(() => AskRetention(settings, settingsPath, vm)), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    /// <summary>Окно «Через сколько недель удалять старые скриншоты?»: срок, предупреждение об удалении насовсем и подтверждение количества.</summary>
    void AskRetention(Settings settings, string settingsPath, MainViewModel vm)
    {
        if (settings.RetentionConfirmed || _runtime == null) return;
        int suggested = settings.KeepWeeks is >= 2 and <= 260 ? settings.KeepWeeks : 8;
        var answer = Dialogs.PromptText(
            "Через сколько недель удалять старые скриншоты?",
            "Папки недель будут удаляться с диска НАВСЕГДА, без корзины, когда с последнего дня недели пройдёт больше выбранного срока. Вернуть кадры будет нельзя. " +
            "Вместе с неделей удаляются кадры действий, дежурств и брифингов. Если в «На проверку» остались неразобранные кадры, неделя не удаляется, пока вы их не разберёте. " +
            "Ваши папки в корне не затрагиваются. По умолчанию — 8 недель; 0 — ничего не удалять. Срок можно изменить в настройках.",
            suggested.ToString(System.Globalization.CultureInfo.InvariantCulture),
            text => int.TryParse(text.Trim(), out var n) && (n == 0 || n is >= 2 and <= 260) ? null : "Введите число недель от 2 до 260 или 0, чтобы ничего не удалять.",
            "Сохранить");
        if (answer == null)
        {
            vm.SetStatus("Срок хранения скриншотов не задан: ничего не удаляется. Программа спросит снова при следующем запуске.");
            return;
        }
        int weeks = int.Parse(answer.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        if (weeks > 0)
        {
            var old = ScreenshotRetention.Expired(settings, _clock.Now, weeks);
            var go = old.Where(w => !w.Blocked).ToList();
            if (go.Count > 0 && !Dialogs.Confirm(
                    $"Удалить безвозвратно старые недели? Срок {weeks} нед. вышел у недель: {go.Count} (кадров: {go.Sum(w => w.Files)}): {string.Join(", ", go.Take(6).Select(w => w.Name))}{(go.Count > 6 ? "…" : "")}. " +
                    "Они будут удалены сразу и без корзины, а дальше программа будет удалять старые недели сама."))
            {
                vm.SetStatus("Срок хранения не сохранён: ничего не удалено. Программа спросит снова при следующем запуске.");
                return;
            }
        }
        settings.KeepWeeks = weeks;
        settings.RetentionConfirmed = true;
        try { settings.Save(settingsPath); }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить настройки: " + ex.Message); }
        if (weeks == 0) vm.SetStatus("Автоудаление скриншотов выключено.");
        else { vm.SetStatus($"Недели старше {weeks} нед. будут удаляться автоматически."); _runtime.RunRetention(); }
    }

    void UpdateTrayTooltip(MainViewModel vm)
    {
        var quiet = _runtime?.Quiet.Text(_clock.Now);
        _tray?.SetTooltip(quiet != null ? "ShotDesk · " + quiet : "ShotDesk · " + vm.CameraStatus);
        _tray?.SetState(quiet != null ? TrayState.Quiet
            : _runtime?.LastVerdict == CameraVerdict.Off ? TrayState.CameraOff : TrayState.Normal);
    }

    /// <summary>Текстовый отчёт для разработчика: без имени пользователя Windows и пути к его профилю.</summary>
    string BuildReport(MainViewModel vm, bool ocr)
    {
        IEnumerable<string> tail = Array.Empty<string>();
        try
        {
            var dir = AppLog.Directory;
            if (dir != null && Directory.Exists(dir))
            {
                var last = Directory.GetFiles(dir, "*.log").OrderBy(f => f, StringComparer.Ordinal).LastOrDefault();
                if (last != null)
                {
                    using var fs = new FileStream(last, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var sr = new StreamReader(fs);
                    tail = sr.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(80).ToList();
                }
            }
        }
        catch { /* отчёт без журнала лучше, чем без отчёта */ }

        var (w, h) = ScreenCapturer.ScreenSize();
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "?";
        return DiagnosticReport.Build(version, System.Runtime.InteropServices.RuntimeInformation.OSDescription, _settings!,
            $"{w}x{h}", ocr, _runtime?.FreeBytes(), tail,
            vm.CameraLog.Items.Select(CameraCheckLog.Describe).ToList(),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);
    }

    void ShowMain()
    {
        if (_window == null) return;
        bool wasHidden = !_window.IsVisible;
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
        // главное окно достали из трея — заметки появляются рядом (если так настроено)
        if (wasHidden && _settings?.NotesWithMain == true && _notesWindow?.IsVisible != true) ShowNotes(activate: false);
    }

    // ---- место главного окна ----

    void RestoreMainPlacement(MainWindow window, string dataDir)
    {
        _mainStatePath = Path.Combine(dataDir, "main-window.json");
        _mainState = MainWindowState.Load(_mainStatePath);
        if (MainWindowState.Fit(_mainState.Bounds, WindowFit.WorkAreas(), window.MinWidth, window.MinHeight) is { } r)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = r.X; window.Top = r.Y; window.Width = r.W; window.Height = r.H;
            if (_mainState.Maximized) window.WindowState = WindowState.Maximized;
        }
        _mainPlaceTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _mainPlaceTimer.Tick += (_, _) => { _mainPlaceTimer.Stop(); SaveMainPlacement(); };
        void Queue() { if (!window.IsVisible) return; _mainPlaceTimer.Stop(); _mainPlaceTimer.Start(); }
        window.LocationChanged += (_, _) => Queue();
        window.SizeChanged += (_, _) => Queue();
        window.StateChanged += (_, _) => Queue();
        window.IsVisibleChanged += (_, e) => { if (e.NewValue is false) SaveMainPlacement(); };
    }

    void SaveMainPlacement()
    {
        if (_window == null || _mainStatePath.Length == 0 || !_window.IsLoaded) return;
        var st = _window.WindowState;
        var r = st == WindowState.Normal ? new Rect(_window.Left, _window.Top, _window.ActualWidth, _window.ActualHeight) : _window.RestoreBounds;
        if (r.IsEmpty || r.Width <= 0 || r.Height <= 0 || double.IsInfinity(r.Width)) return;
        _mainState.Bounds = new WindowBounds(new RectD(r.X, r.Y, r.Width, r.Height));
        if (st != WindowState.Minimized) _mainState.Maximized = st == WindowState.Maximized;   // свёрнутое окно помнит, было ли развёрнуто
        _mainState.Save(_mainStatePath);
    }

    // ---- заметки ----

    /// <summary>Хранилище заметок, резервные копии (при запуске и раз в 30 минут при изменениях), повторное открытие окна.</summary>
    void SetupNotes(string dataDir, bool startedInTray)
    {
        try
        {
            var store = new NoteStore(Path.Combine(dataDir, "Notes"));
            _notesVm = new NotesVM(store);
            _noteBackups = new NoteBackups(store, Path.Combine(dataDir, "Notes-backups"));
            _notesVm.Backups = _noteBackups;
            _notesStatePath = Path.Combine(dataDir, "notes-window.json");
        }
        catch (Exception ex)
        {
            AppLog.Write("Заметки не загружены: " + ex);
            _notesVm = null;
            return;
        }
        // копии — в фоне: заметки с картинками весят десятки мегабайт, и окно не должно замирать на время упаковки
        var backups = _noteBackups!;
        var notesStore = _notesVm!.Store;
        void InBackground(Action work) => Task.Run(() =>
        {
            try { work(); }
            catch (Exception ex) { AppLog.Write("Резервная копия заметок не сделана: " + ex.Message); }
        });
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try { notesStore.PurgeTrash(); }
            catch (Exception ex) { AppLog.Write("Корзина заметок: " + ex.Message); }
            InBackground(() => backups.MakeIfChanged("startup"));
        }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
        timer.Tick += (_, _) => InBackground(() => backups.Tick());
        timer.Start();
        RegisterNotesHotkey();
        // окно заметок было открыто при выходе — открываем снова (при автозапуске в трей — нет, чтобы не выскакивало)
        // заметки открываются вместе с главным окном (настройка) или если были открыты при выходе;
        // при автозапуске в трей — нет, чтобы ничего не выскакивало
        if (!startedInTray && (_settings?.NotesWithMain == true || NotesUiState.Load(_notesStatePath).Open))
            Dispatcher.BeginInvoke(new Action(() => ShowNotes(activate: false)), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void ShowNotes() => ShowNotes(activate: true);

    /// <summary>Глобальная клавиша «показать/скрыть заметки» (своя, не зависит от съёмки и OCR).</summary>
    void RegisterNotesHotkey()
    {
        _notesKey?.Dispose();
        _notesKey = null;
        var combo = _settings?.NotesHotkey?.Trim();
        if (string.IsNullOrEmpty(combo) || _notesVm == null) return;
        try
        {
            if (HotkeyParser.IsBare(combo)) return;   // без модификатора заняла бы клавишу во всех программах
            _notesKey = new HotkeyHost();
            _notesKey.Register(1, combo);
            _notesKey.Pressed += _ => ToggleNotes();
        }
        catch (Exception ex)
        {
            _notesKey?.Dispose();
            _notesKey = null;
            AppLog.Write("Клавиша заметок: " + ex.Message);
            _tray?.Balloon("Клавиша заметок не работает", ex.Message);
        }
    }

    /// <summary>Кнопка заметок на главном окне: открыть, а если уже открыты — спрятать.</summary>
    public void ToggleNotesFromMain()
    {
        if (_notesVm == null) return;
        if (_notesWindow == null) { ShowNotes(activate: true); return; }
        _notesWindow.ToggleFromMain(_window);
    }

    /// <summary>По клавише: скрытые или неактивные заметки — показать и дать фокус; уже активные — спрятать.</summary>
    void ToggleNotes()
    {
        if (_notesVm == null) return;
        if (_notesWindow == null) { ShowNotes(activate: true); return; }
        _notesWindow.Toggle(_window);
    }

    /// <summary>Резервная кнопка: вернуть окно заметок на экран рядом с главным окном (из трея или правым щелчком по кнопке заметок).</summary>
    public void BringNotesBack()
    {
        if (_notesVm == null) { ShowNotes(activate: true); return; }
        if (_window is { IsVisible: false }) ShowMain();       // из трея: сначала главное окно, к нему и прилипнут заметки
        NotesWin();
        Dispatcher.BeginInvoke(new Action(() => _notesWindow?.BringBack(_window)), System.Windows.Threading.DispatcherPriority.Background);
    }

    void ShowNotes(bool activate)
    {
        if (_notesVm == null)
        {
            Dialogs.Info("Заметки недоступны", "Не удалось открыть папку заметок. Подробности — в журнале программы.");
            return;
        }
        NotesWin().ShowAnimated(_window, activate);
    }

    /// <summary>Окно заметок (создаётся один раз). Видно оно или нет — передаём главному окну: пункт «Заметки» на боковой панели подсвечен, пока окно открыто.</summary>
    NotesWindow NotesWin()
    {
        if (_notesWindow != null) return _notesWindow;
        _notesWindow = new NotesWindow(_notesVm!, _notesStatePath);
        _notesWindow.IsVisibleChanged += (_, e) => { if (_window?.DataContext is MainViewModel m) m.NotesShown = e.NewValue is true; };
        return _notesWindow;
    }

    void SaveNotesBeforeExit()
    {
        try { SaveMainPlacement(); } catch (Exception ex) { AppLog.Write("Главное окно при выходе: " + ex.Message); }
        try
        {
            _notesWindow?.PrepareExit();
            _noteBackups?.MakeIfChanged("exit");
        }
        catch (Exception ex) { AppLog.Write("Заметки при выходе: " + ex.Message); }
    }

    void ExitApp()
    {
        SaveNotesBeforeExit();
        _exiting = true;
        Shutdown();
    }

    /// <summary>Запускает новую копию и закрывает эту.</summary>
    void Restart()
    {
        try
        {
            var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
            foreach (var a in Environment.GetCommandLineArgs().Skip(1))
                if (!a.Equals("--tray", StringComparison.OrdinalIgnoreCase) && !a.Equals("--restart", StringComparison.OrdinalIgnoreCase))
                    psi.ArgumentList.Add(a);
            psi.ArgumentList.Add("--restart");
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            AppLog.Write("Перезапуск не удался: " + ex.Message);
            Dialogs.Info("Не удалось перезапустить", ex.Message + "\nЗакройте и откройте программу вручную.");
            return;
        }
        ExitApp();
    }

    /// <summary>Только одна копия на папку данных: иначе две копии спорят за горячие клавиши.</summary>
    bool AcquireSingleInstance(string dataDir, bool waitForPrevious)
    {
        var id = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(
            System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(dataDir).ToLowerInvariant())))[..12];
        _instanceLock = new Mutex(false, "ShotDesk.Instance." + id);
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "ShotDesk.Show." + id);

        bool owned;
        try { owned = _instanceLock.WaitOne(waitForPrevious ? TimeSpan.FromSeconds(8) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { owned = true; }   // прошлая копия завершилась аварийно

        if (!owned)
        {
            _showSignal.Set();   // просим уже запущенную копию показать окно
            return false;
        }

        var waiter = new Thread(() =>
        {
            while (_showSignal.WaitOne())
            {
                if (_exiting) return;
                Dispatcher.BeginInvoke(ShowMain);
            }
        }) { IsBackground = true, Name = "ShotDesk.ShowSignal" };
        waiter.Start();
        return true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_exiting) SaveNotesBeforeExit();   // выход не через меню (завершение сеанса Windows)
        _exiting = true;
        _runtime?.Dispose();
        _notesKey?.Dispose();
        _tray?.Dispose();
        try { _instanceLock?.ReleaseMutex(); } catch { }
        _instanceLock?.Dispose();
        base.OnExit(e);
    }

    static Dictionary<string, string> ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
            if (args[i].StartsWith("--"))
                d[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
        return d;
    }
}
