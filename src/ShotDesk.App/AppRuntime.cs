using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using ShotDesk.Core;
using ShotDesk.Platform;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Фоновая работа приложения: клавиши и съёмка, напоминания дежурства, проверка бодикамеры.</summary>
public sealed class AppRuntime : IDisposable
{
    readonly Settings _s;
    readonly ScheduleStore _schedule;
    readonly MainViewModel _vm;
    readonly WinOcrRecognizer? _ocr;
    readonly MskClock _clock;
    readonly ScreenCapturer _capturer = new();
    readonly OverlayHost _overlay;
    readonly DutyReminderEngine _reminders;
    readonly PsedCheckReminderEngine _psedChecks = new();
    readonly NoticeEngine _notices;
    CameraVerdict? _lastVerdict;
    readonly ShotPipeline? _pipeline;
    readonly List<DutyPanelVM> _panels = new();
    readonly CancellationTokenSource _cts = new();
    readonly Dictionary<int, Place> _places = new();
    HotkeyHost? _hotkeys;
    readonly DiskWatcher _disk;
    DateTime _nextMaintenance = DateTime.MinValue;
    /// <summary>Режим «Не мешать» (общий для трея и карточек).</summary>
    public QuietMode Quiet { get; } = new();
    /// <summary>Последний вердикт монитора бодикамеры (для значка в трее).</summary>
    public CameraVerdict? LastVerdict => _lastVerdict;
    /// <summary>Резервные копии настроек и расписания; задаётся при запуске.</summary>
    public BackupService? Backup { get; set; }
    DispatcherTimer? _timer;
    DateTime _lastTickError = DateTime.MinValue;

    public AppRuntime(Settings s, AppState state, ScheduleStore schedule, MainViewModel vm, WinOcrRecognizer? ocr, MskClock clock)
    {
        _s = s; _schedule = schedule; _vm = vm; _ocr = ocr; _clock = clock;
        _overlay = new OverlayHost(s) { Quiet = () => Quiet.IsActive(clock.Now), GameFocused = () => { try { return _capturer.GameInFocus(s.GameProcessName); } catch { return false; } } };
        if (vm.Sync != null)
        {
            vm.Sync.AbsenceName = () => s.AbsenceFolder;
            // идущее событие не выкладывается: его имя в облаке (время конца «Прогулов») ещё может измениться
            vm.Sync.EventTimes = name => _schedule?.ScheduledEventTimes(name, _clock.Now);
            vm.Sync.IsEventRunning = dir => _schedule != null && _schedule.RunningHad(_clock.Now).Any(e => string.Equals(e.Name, System.IO.Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase));
        }
        if (vm.Sync != null) vm.Sync.MayUpload = () => { if (!s.CloudOnlyWhenGameIdle) return true; try { return !_capturer.GameInFocus(s.GameProcessName); } catch { return true; } };
        _overlay.AreaProvider = GameScreenArea;
        _overlay.CardsChanged = RefreshHud;
        _overlay.CardFailed = r => TrayBalloon?.Invoke(r.Title, (r.Line1 + " " + r.Line2).Trim());
        _disk = new DiskWatcher(s);
        _reminders = new DutyReminderEngine(s);
        _notices = new NoticeEngine(s);
        if (ocr != null) _pipeline = new ShotPipeline(s, state, ocr, schedule);
    }

    public void TrackPanel(DutyPanelVM panel) => _panels.Add(panel);
    public void UntrackPanel(DutyPanelVM panel) => _panels.Remove(panel);

    public void Start()
    {
        if (_pipeline == null)
        {
            _vm.SetStatus("Нет русского распознавания Windows OCR: съёмка и проверка камеры отключены.");
        }
        else
        {
            RegisterHotkeys();
            _ = CameraLoopAsync(_cts.Token);
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            // Сбой одного такта не должен превращаться в окно ошибки каждую секунду: пишем в журнал не чаще раза в минуту.
            try { OnTick(); }
            catch (Exception ex)
            {
                if (DateTime.UtcNow - _lastTickError > TimeSpan.FromMinutes(1))
                {
                    _lastTickError = DateTime.UtcNow;
                    AppLog.Write("Сбой секундного такта: " + ex);
                }
            }
        };
        _timer.Start();
    }

    // Клавиши без Ctrl/Alt/Shift заняли бы клавишу во всех программах, поэтому они держатся только пока игра в фокусе.
    readonly Dictionary<int, string> _bareKeys = new();
    // Клавиши шага событий HAD (id → смещение шага); занимаются так же, как клавиши без модификаторов.
    readonly Dictionary<int, int> _stepKeys = new();
    readonly HashSet<int> _bareOn = new();
    DispatcherTimer? _bareTimer;

    const int HudKeyId = 1003;

    void RegisterHotkeys()
    {
        _bareTimer?.Stop(); _bareTimer = null;
        _bareKeys.Clear(); _bareOn.Clear(); _stepKeys.Clear(); _bareWarned = false;
        var failed = new List<string>();
        try
        {
            _hotkeys = new HotkeyHost();
            _places.Clear();
            int id = 1;
            foreach (var (place, combo) in _s.Hotkeys)
            {
                if (string.IsNullOrWhiteSpace(combo)) { id++; continue; }   // клавиша очищена: это место снимается только кнопкой или меню
                _places[id] = place;
                if (HotkeyParser.IsBare(combo)) _bareKeys[id] = combo;
                else
                {
                    try { _hotkeys.Register(id, combo); }
                    catch (Exception ex) { failed.Add(ex.Message); AppLog.Write("Горячие клавиши: " + ex.Message); }
                }
                id++;
            }
            if (_s.Department == Department.HAD)
            {
                foreach (var (sid, combo, delta) in new[] { (1001, _s.HadStepPrevKey, -1), (1002, _s.HadStepNextKey, 1) })
                {
                    if (string.IsNullOrWhiteSpace(combo)) continue;
                    try { HotkeyParser.Parse(combo); }
                    catch (Exception ex) { AppLog.Write("Клавиша шага: " + ex.Message); continue; }
                    _stepKeys[sid] = delta;
                    if (HotkeyParser.IsBare(combo)) _bareKeys[sid] = combo;
                    else
                    {
                        try { _hotkeys.Register(sid, combo); }
                        catch (Exception ex) { failed.Add(ex.Message); AppLog.Write("Горячие клавиши: " + ex.Message); }
                    }
                }
            }
            if (_s.HudOn && !string.IsNullOrWhiteSpace(_s.HudHotkey))
            {
                var hk = _s.HudHotkey.Trim();
                try
                {
                    HotkeyParser.Parse(hk);
                    if (HotkeyParser.IsBare(hk)) _bareKeys[HudKeyId] = hk;
                    else _hotkeys.Register(HudKeyId, hk);
                }
                catch (Exception ex) { failed.Add(ex.Message); AppLog.Write("Клавиша плашки: " + ex.Message); }
            }
            _hotkeys.Pressed += hid =>
            {
                if (hid == HudKeyId) ToggleHud();
                else if (_places.TryGetValue(hid, out var pl)) OnHotkey(pl);
                else if (_stepKeys.TryGetValue(hid, out var delta)) OnStepKey(delta);
            };
        }
        catch (Exception ex)
        {
            AppLog.Write("Горячие клавиши: " + ex.Message);
            _vm.SetStatus(ex.Message);
        }
        if (failed.Count > 0) _vm.SetStatus(failed[0]);

        if (_bareKeys.Count > 0)
        {
            _bareTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _bareTimer.Tick += (_, _) => { try { SyncBareKeys(); } catch (Exception ex) { AppLog.Write("Клавиши без модификаторов: " + ex.Message); } };
            _bareTimer.Start();
            SyncBareKeys();
        }
    }

    bool _bareWarned;
    /// <summary>Занимает клавиши без модификаторов, пока игра в фокусе, и отпускает, когда фокус ушёл.</summary>
    void SyncBareKeys()
    {
        if (_hotkeys == null) return;
        bool want;
        try { want = !_s.OnlyWhenGameFocused || _capturer.GameInFocus(_s.GameProcessName); }
        catch { want = false; }
        foreach (var (id, combo) in _bareKeys)
        {
            if (want && !_bareOn.Contains(id))
            {
                try { _hotkeys.Register(id, combo); _bareOn.Add(id); }
                catch (Exception ex)
                {
                    if (!_bareWarned) { _bareWarned = true; AppLog.Write("Горячие клавиши: " + ex.Message); _vm.SetStatus(ex.Message); }
                }
            }
            else if (!want && _bareOn.Remove(id)) _hotkeys.Unregister(id);
        }
    }

    /// <summary>Применяет изменённые в настройках сочетания клавиш без перезапуска.</summary>
    public void ReloadHotkeys()
    {
        if (_pipeline == null) return;
        _hotkeys?.Dispose();
        _hotkeys = null;
        RegisterHotkeys();
    }

    // ---- съёмка ----------------------------------------------------------

    readonly RecognitionHealth _health = new();
    readonly SemaphoreSlim _shotQueue = new(1, 1);

    readonly HashSet<string> _hadNotified = new();

    /// <summary>Карточки HAD: повторный вызов через 3 минуты после «Не ответил» и объявление брифинга за 20 минут.</summary>
    readonly Dictionary<HadKind, bool> _hadWaiting = new();

    bool _hadPrimed;

    /// <summary>Карточка HAD: срок показа берётся из настроек вида карточки, иначе из самой карточки.</summary>
    void ShowHad(Reminder r) => _overlay.Show(r, r.Ttl);

    /// <summary>Напоминания о проверках гос. структур: только когда процесс игры запущен.</summary>
    void PsedCheckReminders(DateTime now)
    {
        if (_schedule == null) return;
        bool running;
        try { running = _capturer.FindGameWindow(_s.GameProcessName) != IntPtr.Zero; } catch { running = false; }
        foreach (var r in _psedChecks.Update(now, _schedule.PsedChecksSnapshot(), running)) _overlay.Show(r, r.Ttl);
    }

    void HadReminders(DateTime now)
    {
        // события дописываются фоновой обработкой кадров — читаем их под тем же замком
        lock (_schedule.Gate) HadRemindersLocked(now);
    }

    void HadRemindersLocked(DateTime now)
    {
        // При запуске всё, что уже наступило (пауза закончилась, пора звать повторно), молча отмечается как показанное:
        // карточка о прошедшем событии при открытии программы только мешает.
        bool quiet = !_hadPrimed;
        _hadPrimed = true;

        // Откат между проверками закончился: можно начинать следующую.
        foreach (var kind in new[] { HadKind.Radio, HadKind.Absence })
        {
            var wait = HadRules.EventWait(kind, _schedule.Data.HadEvents, now);
            if (wait > TimeSpan.Zero) { _hadWaiting[kind] = true; continue; }
            if (_hadWaiting.GetValueOrDefault(kind))
            {
                _hadWaiting[kind] = false;
                ShowHad(Reminders.Had(ReminderKind.HadCooldown, "Откат закончился", _s.HadLabelOf(kind), "Новую проверку можно начинать", 15));
            }
        }
        // Забронированные проверки на прогулы: напоминание за 5 минут до начала.
        foreach (var e in _schedule.Data.HadEvents.Where(e => e.Kind == HadKind.Absence && e.EndedAtMsk == null && e.StartMsk > now && e.StartMsk - now <= TimeSpan.FromMinutes(5)))
            if (_hadNotified.Add($"a|{e.Name}|{e.StartMsk:O}"))
                ShowHad(Reminders.Had(ReminderKind.HadAbsence, "Скоро проверка на прогулы", $"Начало в {e.StartMsk:HH:mm}", "Кадры принимаются со времени начала", 30));

        foreach (var ev in _schedule.RunningHad(now).Where(x => x.Kind == HadKind.Radio))
        {
            var free = HadRules.RadioNextCallAt(ev);
            if (ev.People.Any(p => p.DoneMsk != null) && now >= free && _hadNotified.Add($"n|{ev.Name}|{free:O}") && !quiet)
                ShowHad(Reminders.Had(ReminderKind.HadPause, "Пауза закончилась", "Можно вызывать следующего сотрудника", "После круга предыдущего прошло 5 минут", 15));

            foreach (var p in ev.People)
            {
                // Регламент: нет ответа — через 3 минуты зовём ещё раз (до трёх вызовов), затем взыскание по п. 6.4.
                var f = HadRules.FollowUp(p, now);
                if (f.Step == HadRules.RadioStep.None || f.Wait > TimeSpan.Zero) continue;
                if (HadRules.AnswerInProgress(ev, p)) continue;   // уже на шаге «Ответ» и дальше: сотрудник ответил, звать ещё раз не нужно
                if (!_hadNotified.Add($"f|{ev.Name}|{p.Name}|{p.StartedMsk:O}|{p.Calls}")) continue;
                if (quiet) continue;
                if (f.Step == HadRules.RadioStep.CallAgain)
                    ShowHad(Reminders.Had(ReminderKind.HadRepeat, "Повторный вызов", p.Name, $"Ответа нет 3 минуты: позовите ещё раз ({f.Call} из {HadRules.RadioMaxCalls}), кадр на шаге «Вызов»", 20));
                else
                    ShowHad(Reminders.Had(ReminderKind.HadRepeat, "Нет ответа после 3 вызовов", p.Name, "Выдайте взыскание по п. 6.4 Устава", 30));
            }
        }

        foreach (var b in _schedule.Data.Briefings)
        {
            if (b.Role != BriefingRole.Organizer || now >= b.StartMsk || now < b.StartMsk.AddMinutes(-_s.HadBriefingLeadMin)) continue;
            if (_hadNotified.Add($"b|{b.Name}|{b.StartMsk:O}"))
            {
                ShowHad(Reminders.Had(ReminderKind.HadBriefing, "Скоро брифинг", $"{b.Name}: начало в {b.StartMsk:HH:mm}", $"Через {Math.Max(1, (int)Math.Round((b.StartMsk - now).TotalMinutes))} мин: подготовьте всё и объявите сбор в /f", 30));
                if (_schedule.RunningHad(now).Any(x => x.Kind == HadKind.Absence))
                    ShowHad(Reminders.Had(ReminderKind.HadAbsence, "Проверка на прогулы не завершена", "Завершите её на странице «Работа отдела»",
                        "Пока идёт окно брифинга, кадры идут в брифинг, но после него снова попадут в прогулы", 30));
            }
        }
    }

    void OnStepKey(int delta)
    {
        var label = _vm.HadStepHotkey(delta);
        if (label != null)
        {
            // плашка уже показывает шаг: отдельная карточка только мешала бы (и перекрывала плашку)
            if (!(_s.HudOn && !_hudHidden))
                ShowHad(Reminders.Had(ReminderKind.HadStep, "Шаг: " + label, "Кадры подписываются этим шагом", "", 2));
            UpdateHud(_clock.Now, _lastDuty);      // плашка обновляется сразу, а шаг на секунду выделяется
            _hud?.FlashStep();
        }
        else
            _vm.SetStatus("Шаг не изменён: события HAD нет или это крайний шаг.");
    }

    DateTime? _lastIgnoredNotice;

    void OnHotkey(Place place)
    {
        var taken = _clock.Now;
        if (_pipeline == null) return;
        if (_s.OnlyWhenGameFocused && !_capturer.GameInFocus(_s.GameProcessName))
        {
            _vm.SetStatus($"{taken:HH:mm:ss} клавиша проигнорирована: игра не в фокусе (процесс {_s.GameProcessName}).");
            // строка состояния не видна, когда окно в трее: раз в 30 секунд говорим об этом всплывающей подсказкой
            if (_lastIgnoredNotice == null || (DateTime.UtcNow - _lastIgnoredNotice.Value).TotalSeconds >= 30)
            {
                _lastIgnoredNotice = DateTime.UtcNow;
                TrayBalloon?.Invoke("Кадр не снят", "Игра не в фокусе: сначала переключитесь на неё.");
            }
            return;
        }
        CaptureResult shot;
        try { shot = _capturer.Capture(_s.GameProcessName, _s.CaptureFullScreen); }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка захвата: " + ex);
            _vm.SetStatus("Ошибка захвата: " + ex.Message);
            return;
        }
        _vm.SetStatus($"{taken:HH:mm:ss} снято: {shot.Source} {shot.Width}x{shot.Height}, {_s.PlaceNames[place]}, распознаю…");

        _ = Task.Run(async () =>
        {
            // Кадры обрабатываются по одному: расписание, состояние и счётчик камеры не рассчитаны на параллельную работу.
            await _shotQueue.WaitAsync();
            try
            {
                Func<Task<CameraReading>>? lookAgain = null;
                if (_ocr != null)
                {
                    var reader = _ocr;
                    lookAgain = () => reader.ReadAsync(_capturer.CaptureZone(_s.GameProcessName, _s.BodycamZone, _s.CaptureFullScreen).Png);
                }
                var r = await _pipeline.ProcessAsync(shot.Png, place, taken, default, lookAgain);
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    var first = r.SavedPaths.FirstOrDefault();
                    // Снимок показал, что камера пишет: карточку «Бодикамера выключена» не держим до следующей проверки.
                    if (r.CameraOn == true && _lastVerdict == CameraVerdict.Off)
                    {
                        _overlay.Dismiss("camera");
                        _overlay.Show(Reminders.CameraOn(), Reminders.CameraOn().Ttl);
                        _lastVerdict = CameraVerdict.On;
                        _vm.SetCameraStatus("Бодикамера включена");
                    }
                    if (r.Plan.IsReview && first != null) _vm.ReviewLog.Set(System.IO.Path.GetFileName(first), r.Plan.ReviewReason!);
                    if (r.Plan.IsReview)
                        _overlay.Show(Reminders.Review(r.Plan.ReviewReason!, r.Plan.FileName), TimeSpan.FromSeconds(Math.Max(_s.ToastSeconds, 3)));
                    else
                    {
                        var rel = first == null || !_s.ShowSavedPath ? "" :
                            System.IO.Path.GetRelativePath(_s.RootFolder, System.IO.Path.GetDirectoryName(first)!);
                        var summary = r.Plan.Summary;
                        var lost = r.Plan.Directories.Count - r.SavedPaths.Count;
                        if (lost > 0) summary += $" · копий не записано: {lost}";
                        _overlay.Show(Reminders.Saved(summary, rel, first == null ? "" : System.IO.Path.GetFileName(first),
                            Math.Max(0, r.SavedPaths.Count - 1)), TimeSpan.FromSeconds(_s.ToastSeconds));
                    }
                    _vm.SetStatus($"{taken:HH:mm:ss} {r.Plan.Summary}");
                    if (_health.Record(r.NothingRecognized, shot.Width, shot.Height) is { } warning)
                    {
                        AppLog.Write("Предупреждение: " + warning);
                        _overlay.Show(Reminders.Info("Плашки не читаются", warning), TimeSpan.FromSeconds(20));
                    }
                    foreach (var saved in r.SavedPaths) _hudCounter.Saved(saved);
                    _vm.Refresh();
                    _vm.UpdateScheduleStatus();
                    UpdateHud(_clock.Now, _lastDuty);
                    foreach (var p in _panels) p.Refresh(_clock.Now);
                });
            }
            catch (Exception ex)
            {
                AppLog.Write("Ошибка обработки: " + ex);
                try
                {
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        _vm.SetStatus("Ошибка обработки: " + ex.Message);
                        // Окно может быть спрятано в трей: без карточки пользователь не узнает, что кадр не разложен.
                        _overlay.Show(Reminders.Info("Кадр не сохранён в папку", ex.Message,
                            $"Сырой кадр лежит в «{_s.IncomingFolder}»"), TimeSpan.FromSeconds(20));
                    });
                }
                catch (Exception inner) { AppLog.Write("Сообщение об ошибке не показано: " + inner.Message); }
            }
            finally { _shotQueue.Release(); }
        });
    }

    /// <summary>Уведомление из трея: запасной путь, если карточку поверх игры показать не вышло.</summary>
    public Action<string, string>? TrayBalloon { get; set; }

    /// <summary>Нейтральная карточка поверх игры (сообщение для пользователя).</summary>
    public void ShowInfo(string title, string text) => _overlay.Show(Reminders.Info(title, text), TimeSpan.FromSeconds(20));

    // ---- плашка поверх игры -----------------------------------------------

    readonly ShotCounter _hudCounter = new();
    HudWindow? _hud, _hudEdit;
    bool _hudHidden;
    DutyProgress? _lastDuty;
    System.Windows.Rect _hudArea; long _hudAreaTick;
    string _hudLastError = "";

    /// <summary>Клавиша «показать/спрятать плашку».</summary>
    void ToggleHud()
    {
        _hudHidden = !_hudHidden;
        _vm.SetStatus(_hudHidden ? "Плашка спрятана." : "Плашка показана.");
        UpdateHud(_clock.Now, _lastDuty);
    }

    /// <summary>Перерисовать плашку сразу (например, после смены настроек).</summary>
    public void RefreshHud() => UpdateHud(_clock.Now, _lastDuty);

    /// <summary>
    /// Плашка видна, только пока игра в фокусе, есть идущее событие, плашка включена и не стоит «Не мешать».
    /// Раз в секунду из такта; диск не читается (счётчики кадров в памяти), окно игры ищется не чаще раза в 5 секунд.
    /// </summary>
    void UpdateHud(DateTime now, DutyProgress? progress)
    {
        if (_hudEdit != null) { _hud?.Hide(); return; }       // идёт расстановка: обычная плашка не мешает
        try
        {
            HudView? view = null;
            if (_s.HudOn && !_hudHidden && !Quiet.IsActive(now))
                view = HudModel.Build(_s, _schedule, _hudCounter, now, progress);
            if (view != null)
            {
                bool focused;
                try { focused = _capturer.GameInFocus(_s.GameProcessName); } catch { focused = false; }
                if (!focused) view = null;
            }
            if (view == null) { if (_hud is { IsVisible: true }) _hud.Hide(); return; }
            _hud ??= new HudWindow();
            _hud.ApplyLook(_s.HudSize, _s.HudOpacityPct);
            _hud.SetPosition(_s.HudCorner, _s.HudOffsetX, _s.HudOffsetY, _s.HudFreeX, _s.HudFreeY);
            _hud.SetView(view);
            _hud.ShowIn(HudArea(), _overlay.VisibleBounds);
            _hudLastError = "";
        }
        catch (Exception ex)
        {
            if (ex.Message != _hudLastError) { _hudLastError = ex.Message; AppLog.Write("Плашка: " + ex); }
            try { _hud?.Hide(); } catch { }
        }
    }

    System.Windows.Rect HudArea()
    {
        var tick = Environment.TickCount64;
        if (_hudArea.IsEmpty || _hudArea.Width <= 0 || tick - _hudAreaTick > 5000) { _hudArea = GameScreenArea(); _hudAreaTick = tick; }
        return _hudArea;
    }

    /// <summary>Режим «Расставить плашку» из настроек: плашка с примером текста на экране игры, её тянут мышью; результат уходит в окно настроек.</summary>
    public void BeginHudPlacement(SettingsVM draft)
    {
        try
        {
            _hudEdit?.Close();
            _hud?.Hide();
            var w = new HudWindow();
            _hudEdit = w;
            w.ApplyLook(draft.HudSize, draft.HudOpacityPct);
            w.SetPosition(draft.HudCorner, draft.HudOffsetX, draft.HudOffsetY, draft.HudFreeX, draft.HudFreeY);
            w.SetView(new HudView(new HudLines(HudKind.Radio, "Рация · Имя Фамилия", "10-20", "вызов 1/3"), "Дежурство · Город · Принято 3 из 7"));
            w.Closed += (_, _) => { _hudEdit = null; UpdateHud(_clock.Now, _lastDuty); };
            w.BeginEdit(GameScreenArea(), (corner, x, y, fx, fy) => draft.SetHudPlacement(corner, x, y, fx, fy));
        }
        catch (Exception ex)
        {
            AppLog.Write("Расстановка плашки: " + ex);
            _hudEdit = null;
            _vm.SetStatus("Не удалось показать плашку для расстановки: " + ex.Message);
        }
    }

    /// <summary>Рабочая область экрана, на котором окно игры, в единицах WPF; основной экран, если игра не найдена.</summary>
    System.Windows.Rect GameScreenArea()
    {
        var h = _capturer.FindGameWindow(_s.GameProcessName);
        var screen = h == IntPtr.Zero ? System.Windows.Forms.Screen.PrimaryScreen : System.Windows.Forms.Screen.FromHandle(h);
        if (screen == null) return System.Windows.SystemParameters.WorkArea;
        var wa = screen.WorkingArea;   // пиксели; программа работает в системном масштабе, поэтому единицы WPF = пиксели / масштаб
        var src = System.Windows.PresentationSource.FromVisual(System.Windows.Application.Current.MainWindow);
        double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
        return new System.Windows.Rect(wa.Left * sx, wa.Top * sy, wa.Width * sx, wa.Height * sy);
    }

    // ---- секундный такт: часы, напоминания дежурства ---------------------

    void OnTick()
    {
        var now = _clock.Now;
        ThemeManager.Update(_s, now, _vm.ThemePreview);
        _vm.Tick(now);
        if (DateTime.UtcNow >= _nextMaintenance) { _nextMaintenance = DateTime.UtcNow.AddMinutes(30); RunMaintenance(); }
        if (now.Second % 5 == 0) foreach (var p in _panels.ToList()) p.Refresh(now);
        if (_vm.CurrentPage is HadWorkVM hadPage) hadPage.Refresh(now);
        if (_vm.CurrentPage is PsedChecksVM psedPage) psedPage.Refresh(now);
        if (_s.Department == Department.HAD) HadReminders(now);
        if (_s.Department == Department.PSED) PsedCheckReminders(now);

        var duty = _schedule.ActiveDuty(now);
        DutyProgress? progress = duty == null ? null
            : DutyScheduler.Build(duty, now, DutyScheduler.ShotTimes(_s.RootFolder, _s, duty));
        _lastDuty = progress;
        UpdateHud(now, progress);
        var update = _reminders.Update(now, duty, progress);
        foreach (var key in update.Dismiss) _overlay.Dismiss(key);
        foreach (var r in update.Show) _overlay.Show(r, null);

        if (now.Second % 5 == 0)
            foreach (var r in _notices.Update(now, _schedule.Data,
                         d => DutyScheduler.Build(d, now, DutyScheduler.ShotTimes(_s.RootFolder, _s, d))))
                _overlay.Show(r, r.Ttl);
    }

    // ---- обслуживание: копии и место на диске ------------------------------

    int _retentionBusy;
    string _blockedDialogKey = "", _blockedBalloonKey = "";

    /// <summary>
    /// Автоудаление старых недель (Retention): в фоне, чтобы большая папка не подвешивала окно.
    /// Работает только после того, как человек подтвердил срок хранения; без подтверждения ничего не удаляет.
    /// Неделя с неразобранными кадрами в «На проверку» не удаляется: об этом приложение напоминает.
    /// </summary>
    public void RunRetention()
    {
        if (!ScreenshotRetention.Enabled(_s)) return;
        if (Interlocked.Exchange(ref _retentionBusy, 1) == 1) return;
        var now = _clock.Now;
        _ = Task.Run(() =>
        {
            try
            {
                var r = ScreenshotRetention.Run(_s, now);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (r.WeeksDeleted > 0) { _vm.Refresh(); _vm.SetStatus($"Автоудаление: удалено недель {r.WeeksDeleted}, кадров {r.FilesDeleted}"); }
                    if (r.Blocked.Count > 0) NotifyBlockedWeeks(r.Blocked);
                }));
            }
            catch (Exception ex) { AppLog.Write("Автоудаление: " + ex); }
            finally { Interlocked.Exchange(ref _retentionBusy, 0); }
        });
    }

    /// <summary>Срок недели вышел, но в «На проверку» ещё есть кадры: окно в приложении (если оно открыто) или уведомление из трея.</summary>
    void NotifyBlockedWeeks(IReadOnlyList<RetentionWeek> blocked)
    {
        var key = string.Join("|", blocked.Select(w => w.Name + ":" + w.Review));
        var list = string.Join("\n", blocked.Select(w => $"• {w.Name}: в «{_s.ReviewFolder}» кадров {w.Review}"));
        if (System.Windows.Application.Current?.MainWindow is { IsVisible: true } && key != _blockedDialogKey)
        {
            _blockedDialogKey = key;
            ShotDesk.UI.Dialogs.Info("Пора удалить старую неделю",
                "Срок хранения недели вышел, но в «На проверку» ещё остались кадры. Разберите их (Ctrl+P): после этого неделя удалится сама.\n\n" + list);
        }
        else if (key != _blockedBalloonKey && key != _blockedDialogKey)
        {
            _blockedBalloonKey = key;
            TrayBalloon?.Invoke("Срок хранения недели вышел", "В «На проверку» остались кадры. Откройте ShotDesk и разберите их: после этого неделя удалится сама.");
        }
    }

    void RunMaintenance()
    {
        try
        {
            var gone = ScreenshotRetention.Enabled(_s) ? _schedule.PurgeOld(_clock.Now, _s.KeepWeeks * 7) : 0;
            if (gone > 0) AppLog.Write($"Из расписания убрано старых записей: {gone}");
        }
        catch (Exception ex) { AppLog.Write("Чистка расписания: " + ex.Message); }

        RunRetention();

        try { if (Backup?.RunIfDue(DateTime.Now) is { } dir) AppLog.Write("Резервная копия: " + dir); }
        catch (Exception ex) { AppLog.Write("Резервная копия не удалась: " + ex.Message); }

        if (FreeBytes() is { } free && _disk.ShouldWarn(free, DateTime.Now))
            _overlay.Show(Reminders.Info("Мало места на диске",
                DiskWatcher.Describe(free, DriveName()), "Освободите место или перенесите папку скриншотов"), TimeSpan.FromSeconds(12));
    }

    string DriveName()
    {
        try { return System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(_s.RootFolder)) ?? ""; } catch { return ""; }
    }

    /// <summary>Свободно байт на диске со скриншотами; null — не удалось узнать.</summary>
    public long? FreeBytes()
    {
        try { return new System.IO.DriveInfo(DriveName()).AvailableFreeSpace; } catch { return null; }
    }

    // ---- проверка бодикамеры ---------------------------------------------

    async Task CameraLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                double minutes;
                try { minutes = await CheckCameraOnceAsync(ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    // Разовый сбой (окно игры закрылось посреди снимка, OCR не ответил) не должен останавливать проверки насовсем.
                    AppLog.Write("Проверка бодикамеры не удалась, повтор через минуту: " + ex.Message);
                    minutes = 1;
                }
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(minutes, 0.25)), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Write("Проверка бодикамеры остановлена: " + ex); }
    }

    /// <summary>Одна проверка по расписанию. Возвращает, через сколько минут проверять снова.</summary>
    async Task<double> CheckCameraOnceAsync(CancellationToken ct)
    {
        if (_ocr == null) return 5;
        if (!_capturer.GameInFocus(_s.GameProcessName))
        {
            _vm.SetCameraStatus("Бодикамера: проверка только когда игра в фокусе");
            return 0.5;
        }
        var result = await RunCameraCheckAsync("авто", ct);
        return ApplyVerdict(result, manual: false);
    }

    Task<CameraCheckResult> RunCameraCheckAsync(string source, CancellationToken ct) =>
        CameraCheckRunner.RunAsync(
            () => _capturer.CaptureZone(_s.GameProcessName, _s.BodycamZone, _s.CaptureFullScreen).Png,
            _ocr!, d => Task.Delay(d, ct), _clock.Now, source, ct);

    /// <summary>Проверка по просьбе пользователя (окно «Бодикамера»): без требования фокуса игры, результат виден сразу.</summary>
    public async void CheckCameraNow(int delaySeconds)
    {
        if (_ocr == null) { _vm.SetStatus("Нет русского распознавания Windows OCR: проверка камеры недоступна."); return; }
        try
        {
            if (delaySeconds > 0) await Task.Delay(TimeSpan.FromSeconds(delaySeconds), _cts.Token);
            var inGame = _capturer.GameInFocus(_s.GameProcessName);
            var result = await RunCameraCheckAsync("вручную", _cts.Token);
            if (!inGame) result = result with { Note = "игра не в фокусе, снят экран" };
            ApplyVerdict(result, manual: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Write("Ручная проверка камеры: " + ex);
            _vm.SetStatus("Ошибка проверки камеры: " + ex.Message);
        }
    }

    /// <summary>Записывает результат в журнал и статус, показывает карточки. Возвращает паузу до следующей проверки (минуты).</summary>
    double ApplyVerdict(CameraCheckResult result, bool manual)
    {
        _vm.CameraLog.Add(result);
        AppLog.Write("Проверка камеры: " + CameraCheckLog.Describe(result));
        // Показание счётчика пригодится при сверке следующего снимка.
        if (result.Readings.Count > 0 && result.Readings[0].CounterSec is { } seen) _pipeline?.Tracker.Record(result.AtMsk, seen);
        var verdict = result.Verdict;

        if (verdict != CameraVerdict.Unknown)
        {
            if (CameraTransition.OnVerdict(_lastVerdict, verdict, _s) is { } ok) _overlay.Show(ok, ok.Ttl);
            _lastVerdict = verdict;
        }

        var next = _clock.Now.AddMinutes(_s.CameraCheckMinutes);   // время МСК, как на часах в окне
        switch (verdict)
        {
            case CameraVerdict.On:
                _overlay.Dismiss("camera");
                _vm.SetCameraStatus($"Бодикамера включена, проверка в {next:HH:mm}");
                if (manual) _overlay.Show(Reminders.Info("Проверка: камера включена", CameraCheckLog.ReadingsText(result.Readings)), TimeSpan.FromSeconds(6));
                return _s.CameraCheckMinutes;
            case CameraVerdict.Off:
                _overlay.Show(Reminders.CameraOff(_s.CameraRetryMinutes), null);
                _vm.SetCameraStatus("Бодикамера ВЫКЛЮЧЕНА — включите её в игре");
                return _s.CameraRetryMinutes;   // пока выключена, проверяем чаще: карточка исчезнет вскоре после включения
            case CameraVerdict.NoPlate:
                _overlay.Dismiss("camera");
                _vm.SetCameraStatus("Бодикамера: плашки нет (вы не на смене)");
                if (manual) _overlay.Show(Reminders.Info("Проверка: плашки бодикамеры нет", "Вы не на смене или плашку закрыло окно"), TimeSpan.FromSeconds(6));
                return _s.CameraCheckMinutes;
            default:
                _vm.SetCameraStatus("Бодикамера: счётчик не прочитан, повтор через минуту");
                if (manual) _overlay.Show(Reminders.Info("Проверка: счётчик не прочитан", "Плашку что-то закрывает или она нечитаема"), TimeSpan.FromSeconds(6));
                return _s.CameraRetryMinutes;
        }
    }

    /// <summary>Тестовая карточка: проверить внешний вид, место и звук выбранного события без игры.</summary>
    public void ShowTestCard(string key)
    {
        var d = new Duty { Name = "Дежурство_тест", StartMsk = _clock.Now.AddMinutes(5), EndMsk = _clock.Now.AddMinutes(65), Sound = true };
        var slot = new DutySlot(_clock.Now, SlotState.Missed, null);
        Reminder? r = key switch
        {
            "camera" => Reminders.CameraOff(_s.CameraCheckMinutes),
            "cameraon" => Reminders.CameraOn(),
            "duty" => new Reminder("test:duty", ReminderKind.Duty, $"Дежурство: скриншот в {_clock.Now:HH:mm}",
                $"Окно {_clock.Now.AddMinutes(-4):HH:mm}–{_clock.Now.AddMinutes(4):HH:mm}", "Нужны бодикамера и телефон", true),
            "soon" => Reminders.DutySoon(d, 5),
            "missed" => Reminders.SlotMissed(d, slot),
            "summary" => Reminders.DutySummary(d, 5, 6),
            "saved" => Reminders.Saved("ПМП · Ночь · Город", @"19.10_25.10\Ранг_09\ПМП\Ночь\Город", "2026-10-26_17-45-12_ПМП_Город.png"),
            "review" => Reminders.Review("нет плашки действия", "2026-10-26_17-45-12_Проверка_Город.png"),
            "info" => Reminders.Info("Пример подсказки", "Так выглядят сообщения программы"),
            _ => null,
        };
        if (r == null) return;
        // тестовая карточка живёт недолго, даже если у настоящей нет срока
        _overlay.Show(r with { Key = "test:" + key, Ttl = r.Ttl ?? TimeSpan.FromSeconds(6) }, r.Ttl ?? TimeSpan.FromSeconds(6));
    }

    public void Dispose()
    {
        _cts.Cancel();
        _timer?.Stop();
        _bareTimer?.Stop();
        _hotkeys?.Dispose();
        _overlay.Close();
        try { _hud?.Close(); _hudEdit?.Close(); } catch { }
    }
}
