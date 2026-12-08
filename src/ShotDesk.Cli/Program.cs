using System.Globalization;
using ShotDesk.Core;
using ShotDesk.Platform;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Dpi.Enable();

var positional = new List<string>();
var opt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
for (int i = 0; i < args.Length; i++)
{
    if (args[i].StartsWith("--"))
        opt[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--") ? args[++i] : "true";
    else
        positional.Add(args[i]);
}

// Подпись обновлений не требует настроек и данных программы
if (positional.Count > 0 && positional[0].Equals("sign-keygen", StringComparison.OrdinalIgnoreCase))
{
    if (!opt.TryGetValue("out", out var keyFile) || keyFile == "true")
    { Console.WriteLine("Использование: sign-keygen --out <файл закрытого ключа>"); return 1; }
    if (File.Exists(keyFile)) { Console.WriteLine("Файл уже существует, ключ не перезаписан: " + keyFile); return 1; }
    var (priv, pub) = UpdateVerifier.NewKey();
    File.WriteAllText(keyFile, priv);
    Console.WriteLine("Закрытый ключ записан в: " + keyFile + "  (хранить вне репозитория и держать резервную копию)");
    Console.WriteLine("Открытый ключ (вставить в UpdateTrust.PublicKey):");
    Console.WriteLine(pub);
    return 0;
}
if (positional.Count > 0 && positional[0].Equals("sign", StringComparison.OrdinalIgnoreCase))
{
    if (!opt.TryGetValue("key", out var keyPath) || !opt.TryGetValue("file", out var setup) || !opt.TryGetValue("version", out var ver))
    { Console.WriteLine("Использование: sign --key <файл ключа> --file <установщик.exe> --version <x.y.z>"); return 1; }
    if (!Version.TryParse(ver, out var sv)) { Console.WriteLine("Неверная версия: " + ver); return 1; }
    var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(setup)));
    var sig = UpdateVerifier.Sign(File.ReadAllText(keyPath), sv, hash);
    Console.WriteLine(hash + " " + sig);   // «сумма подпись» одной строкой
    return 0;
}

var dataDir = opt.GetValueOrDefault("data") ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShotDesk");
var settingsPath = Path.Combine(dataDir, "settings.json");
var statePath = Path.Combine(dataDir, "state.json");
AppLog.Directory = Path.Combine(dataDir, "logs");

var settings = Settings.LoadOrCreate(settingsPath);
if (opt.TryGetValue("root", out var rootOpt)) settings.RootFolder = rootOpt;
if (opt.TryGetValue("rank", out var rankOpt)) settings.Rank = int.Parse(rankOpt, CultureInfo.InvariantCulture);
if (opt.ContainsKey("any-window")) settings.OnlyWhenGameFocused = false;
var state = AppState.Load(statePath);
var schedule = new ScheduleStore(Path.Combine(dataDir, "schedule.json"), settings);

var cmd = positional.Count > 0 ? positional[0].ToLowerInvariant() : "run";
switch (cmd)
{
    case "info":
        Console.WriteLine($"Настройки:        {settingsPath}");
        Console.WriteLine($"Состояние:        {statePath}");
        Console.WriteLine($"Журнал:           {AppLog.Directory}");
        Console.WriteLine($"Корневая папка:   {settings.RootFolder}");
        Console.WriteLine($"Ранг:             {settings.Rank}");
        Console.WriteLine($"Процесс игры:     {settings.GameProcessName}");
        foreach (var (pl, combo) in settings.Hotkeys) Console.WriteLine($"Клавиша {settings.PlaceNames[pl],-11}: {combo}");
        Console.WriteLine($"Принудительная неделя с: {state.ForcedWeekMonday ?? "нет"}");
        return 0;

    case "new-week":
    {
        if (opt.ContainsKey("undo"))
        {
            state.ClearForcedWeek();
            state.Save(statePath);
            Console.WriteLine("Досрочная неделя отменена: скриншоты идут в неделю по календарю.");
            return 0;
        }
        var clock = new MskClock();
        await clock.SyncAsync();
        state.StartNewWeek(clock.Now);
        state.Save(statePath);
        Console.WriteLine($"Новая неделя началась досрочно: все следующие снимки идут в неделю с понедельника {state.ForcedWeekMonday}.");
        return 0;
    }

    case "tree":
    {
        var tree = LibraryScanner.Scan(settings.RootFolder, settings);
        PrintTree(tree, "");
        Console.WriteLine($"Все на проверку: {LibraryScanner.ReviewFiles(settings.RootFolder, settings).Count}");
        return 0;
    }

    case "suggest":
    {
        if (positional.Count < 2) { Console.WriteLine("Использование: suggest <файл.png>"); return 1; }
        var sg = new MoveService(settings, Path.Combine(dataDir, "journal.json")).Suggest(positional[1]);
        Console.WriteLine($"Неделя:   {sg.Draft.Week}  ({sg.Origins["Неделя"]})");
        Console.WriteLine($"Ранг:     {sg.Draft.Rank}  ({sg.Origins["Ранг"]})");
        Console.WriteLine($"Действие: {(sg.Draft.Action == null ? "?" : settings.LabelOf(sg.Draft.Action.Value))}  ({sg.Origins["Действие"]})");
        Console.WriteLine($"Место:    {(sg.Draft.Place == null ? "?" : settings.PlaceNames[sg.Draft.Place.Value])}  ({sg.Origins["Место"]})");
        Console.WriteLine($"Смена:    {(sg.Draft.Shift == Shift.Day ? settings.DayName : settings.NightName)}  ({sg.Origins["Смена"]})");
        return 0;
    }

    case "move":
    {
        if (positional.Count < 2)
        {
            Console.WriteLine("Использование: move <файл.png> [--week 12.10_18.10] [--to-rank 7] [--action pill|vaccine|pmp] [--place city|sandy|paleto] [--shift day|night] [--apply]");
            return 1;
        }
        var mover = new MoveService(settings, Path.Combine(dataDir, "journal.json"));
        var d = mover.Suggest(positional[1]).Draft;
        d = d with
        {
            Week = opt.GetValueOrDefault("week") ?? d.Week,
            Rank = opt.TryGetValue("to-rank", out var tr) ? int.Parse(tr, CultureInfo.InvariantCulture) : d.Rank,
            Action = ParseAction(settings, opt.GetValueOrDefault("action")) ?? d.Action,
            Place = ParsePlace(opt.GetValueOrDefault("place")) ?? d.Place,
            Shift = ParseShift(opt.GetValueOrDefault("shift")) ?? d.Shift,
        };
        var plan = mover.Plan(positional[1], d);
        if (!plan.CanMove) { Console.WriteLine("Нельзя перенести: " + plan.Error); return 1; }
        Console.WriteLine("Итоговый путь: " + plan.DestPath);
        foreach (var n in plan.Notes) Console.WriteLine("  · " + n);
        if (!opt.ContainsKey("apply")) { Console.WriteLine("Пробный запуск. Чтобы перенести, добавьте --apply."); return 0; }
        Console.WriteLine("Перенесено: " + mover.Execute(plan));
        return 0;
    }

    case "undo":
    {
        var back = new MoveService(settings, Path.Combine(dataDir, "journal.json")).UndoLast();
        Console.WriteLine(back == null ? "Отменять нечего." : "Возвращено: " + back);
        return 0;
    }

    case "dups":
    {
        var groups = DuplicateFinder.Find(settings.RootFolder, settings);
        if (groups.Count == 0) Console.WriteLine("Дубликатов нет.");
        foreach (var g in groups)
        {
            Console.WriteLine($"Одинаковых файлов: {g.Count}");
            foreach (var f in g) Console.WriteLine("  " + f);
        }
        return 0;
    }

    case "delete":
    {
        if (positional.Count < 2) { Console.WriteLine("Использование: delete <файл.png>"); return 1; }
        new RecycleBinTrash().Delete(positional[1]);
        Console.WriteLine("Перемещено в корзину: " + positional[1]);
        return 0;
    }

    case "import":
    {
        if (positional.Count < 2)
        {
            Console.WriteLine("Использование: import <папка_со_скриншотами> [--place city|sandy|paleto] [--recursive]");
            return 1;
        }
        var recognizer = WinOcrRecognizer.TryCreate(settings);
        if (recognizer == null) { PrintNoOcr(); return 2; }
        var imp = new ImportService(new ShotPipeline(settings, state, recognizer, schedule), Path.Combine(dataDir, "imported.json"));
        var rep = await imp.ImportAsync(positional[1], ParsePlace(opt.GetValueOrDefault("place")) ?? Place.City,
            opt.ContainsKey("recursive"), Console.WriteLine);
        Console.WriteLine($"Импорт завершён: всего {rep.Total}, разложено {rep.Placed}, на проверку {rep.Review}, пропущено {rep.Skipped}, ошибок {rep.Failed}.");
        return 0;
    }

    case "briefing":
        return await BriefingAsync();

    case "duty":
        return await DutyAsync();

    case "place":
        return await PlaceAsync();

    case "camera":
        return await CameraAsync();

    case "run":
        return await RunAsync();

    default:
        Console.WriteLine("Команды:\n" +
            "  run                         ждать горячие клавиши и снимать окно игры\n" +
            "  place <кадр.png> --key 7|8|9 --time \"2026-10-14 18:49\"\n" +
            "                              разложить готовый кадр (время МСК задаётся вручную)\n" +
            "  new-week [--undo]           начать новую неделю досрочно / отменить досрочную\n" +
            "  briefing add [--start \"2026-10-17 17:30\"|now] [--minutes 60] | briefing list\n" +
            "  duty add --start .. (--end .. | --hours 2) [--interval 10] [--tolerance 4]\n" +
            "  duty list | status | pause [--from ..] [--to ..] | resume | end   (добавьте --name <папка>, если нужно не текущее)\n" +
            "  camera simulate [on|off|noplate|unreadable|restart|frozen-then-moves]   прогнать монитор камеры на заготовке\n" +
            "  camera check <кадр1.png> [кадр2.png [кадр3.png]] [--cropped]   разобрать готовые кадры как последовательные проверки\n" +
            "  tree                        дерево папок со счётчиками\n" +
            "  suggest <файл.png>          что программа предлагает для переноса\n" +
            "  move <файл.png> [--week ..] [--to-rank N] [--action ..] [--place ..] [--shift ..] [--apply]\n" +
            "  undo                        отменить последний перенос\n" +
            "  dups                        найти одинаковые файлы\n" +
            "  delete <файл.png>           в корзину\n" +
            "  import <папка> [--place ..] [--recursive]   импорт старых скриншотов\n" +
            "  info                        показать пути и настройки\n" +
            "Общие параметры: --root <папка> --rank <1-14> --data <папка настроек> --any-window");
        return 1;
}

void PrintTree(FolderNode n, string indent)
{
    Console.WriteLine($"{indent}{n.Name} ({n.Count}){(n.IsReview ? "  <- на проверку" : "")}");
    foreach (var c in n.Children) PrintTree(c, indent + "  ");
}

static Place? ParsePlace(string? v) => v?.ToLowerInvariant() switch
{
    null => null,
    "city" or "город" or "7" => Place.City,
    "sandy" or "сэнди-шорс" or "8" => Place.SandyShores,
    "paleto" or "палето-бэй" or "9" => Place.Paleto,
    _ => throw new ArgumentException($"Неизвестное место: {v}"),
};

static ActionKind? ParseAction(Settings s, string? v)
{
    if (v == null) return null;
    var low = v.ToLowerInvariant();
    var hit = s.Actions.FirstOrDefault(a => a.Id.ToLowerInvariant() == low || a.Label.ToLowerInvariant() == low || a.Folder.ToLowerInvariant() == low);
    if (hit != null) return hit.Kind;
    throw new ArgumentException($"Неизвестное действие: {v}. Доступны: {string.Join(", ", s.Actions.Select(a => a.Label))}");
}

static Shift? ParseShift(string? v) => v?.ToLowerInvariant() switch
{
    null => null,
    "day" or "день" => Shift.Day,
    "night" or "ночь" => Shift.Night,
    _ => throw new ArgumentException($"Неизвестная смена: {v}"),
};

DateTime ParseTime(string v) => DateTime.ParseExact(v, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" },
    CultureInfo.InvariantCulture, DateTimeStyles.None);

async Task<DateTime> NowAsync()
{
    if (opt.TryGetValue("now", out var n)) return ParseTime(n);   // для проверок: время МСК можно задать вручную
    var clock = new MskClock();
    await clock.SyncAsync();
    return clock.Now;
}

async Task<DateTime> StartAsync() =>
    !opt.TryGetValue("start", out var v) || v == "now" ? await NowAsync() : ParseTime(v);

async Task<int> BriefingAsync()
{
    var sub = positional.Count > 1 ? positional[1].ToLowerInvariant() : "list";
    if (sub == "add")
    {
        var start = await StartAsync();
        var minutes = int.Parse(opt.GetValueOrDefault("minutes") ?? "60", CultureInfo.InvariantCulture);
        var b = schedule.AddBriefing(start, minutes, state.ForcedMonday);
        Console.WriteLine($"Брифинг создан: {b.Name}");
        Console.WriteLine($"  окно {b.StartMsk:dd.MM HH:mm}–{b.EndMsk:HH:mm} МСК, папка {Path.Combine(b.Week, settings.BriefingFolderIn(b.Week), b.Name)}");
        Console.WriteLine("  Скриншоты с плашкой действия и бодикамерой в это время остаются в обычных папках и копируются сюда.");
        return 0;
    }
    var now = await NowAsync();
    if (schedule.Data.Briefings.Count == 0) Console.WriteLine("Брифингов нет.");
    foreach (var b in schedule.Data.Briefings)
        Console.WriteLine($"{b.Name}  {b.StartMsk:dd.MM HH:mm}–{b.EndMsk:HH:mm}  {(now < b.StartMsk ? "впереди" : now <= b.EndMsk ? "идёт" : "прошёл")}");
    return 0;
}

Duty? PickDuty(DateTime now)
{
    if (opt.TryGetValue("name", out var name)) return schedule.Data.Duties.FirstOrDefault(d => d.Name == name);
    return schedule.ActiveDuty(now) ?? schedule.Data.Duties.LastOrDefault();
}

async Task<int> DutyAsync()
{
    var sub = positional.Count > 1 ? positional[1].ToLowerInvariant() : "status";
    var now = await NowAsync();

    if (sub == "add")
    {
        var start = await StartAsync();
        DateTime end;
        if (opt.TryGetValue("end", out var e)) end = ParseTime(e);
        else if (opt.TryGetValue("hours", out var h)) end = start.AddHours(double.Parse(h, CultureInfo.InvariantCulture));
        else { Console.WriteLine("Укажите конец: --end \"2026-10-10 18:50\" или --hours 2"); return 1; }
        var d = schedule.AddDuty(start, end,
            int.Parse(opt.GetValueOrDefault("interval") ?? "10", CultureInfo.InvariantCulture),
            int.Parse(opt.GetValueOrDefault("tolerance") ?? "4", CultureInfo.InvariantCulture),
            true, state.ForcedMonday);
        var p = DutyScheduler.Build(d, now, Array.Empty<DateTime>());
        Console.WriteLine($"Дежурство создано: {d.Name}  ({d.StartMsk:dd.MM HH:mm}–{d.EndMsk:HH:mm} МСК)");
        Console.WriteLine($"  слотов: {p.Total}, первый в {p.Slots.FirstOrDefault()?.Time:HH:mm}; допуск ±{d.ToleranceMin} мин");
        Console.WriteLine("  Два стартовых скриншота (холл и стойка) положите вручную из «На проверку».");
        return 0;
    }

    if (sub == "list")
    {
        if (schedule.Data.Duties.Count == 0) Console.WriteLine("Дежурств нет.");
        foreach (var d in schedule.Data.Duties)
            Console.WriteLine($"{d.Name}  {d.StartMsk:dd.MM HH:mm}–{d.EffectiveEnd:HH:mm}  " +
                (now < d.StartMsk ? "впереди" : now <= d.EffectiveEnd ? (d.IsPausedAt(now) ? "на паузе" : "идёт") : "завершено"));
        return 0;
    }

    var duty = PickDuty(now);
    if (duty == null) { Console.WriteLine("Дежурств нет."); return 1; }

    switch (sub)
    {
        case "pause":
        {
            var from = opt.TryGetValue("from", out var f) ? ParseTime(f) : now;
            if (opt.TryGetValue("to", out var t)) schedule.AddPause(duty, from, ParseTime(t));
            else schedule.Pause(duty, from);
            Console.WriteLine($"Пауза отмечена: {duty.Name} с {from:HH:mm}.");
            return 0;
        }
        case "resume":
            schedule.Resume(duty, now);
            Console.WriteLine($"Дежурство продолжено в {now:HH:mm}: сетка слотов пересчитана от этого момента.");
            return 0;
        case "end":
            schedule.End(duty, now);
            Console.WriteLine($"Дежурство завершено в {now:HH:mm}.");
            return 0;
        case "status":
        default:
        {
            var prog = DutyScheduler.Build(duty, now, DutyScheduler.ShotTimes(settings.RootFolder, settings, duty));
            Console.WriteLine($"{duty.Name}  {duty.StartMsk:dd.MM HH:mm}–{duty.EffectiveEnd:HH:mm}  (допуск ±{duty.ToleranceMin} мин)");
            foreach (var sl in prog.Slots)
            {
                var mark = sl.State switch
                {
                    SlotState.Accepted => $"принят ({sl.ShotTime:HH:mm:ss})",
                    SlotState.Missed => "пропуск",
                    SlotState.Paused => "пауза",
                    _ => "впереди",
                };
                Console.WriteLine($"  {sl.Time:HH:mm}  {mark}");
            }
            Console.WriteLine($"Принято {prog.Accepted} из {prog.Total}" + (prog.Next != null
                ? $"; следующий в {prog.Next.Time:HH:mm} (окно {prog.Next.Time.AddMinutes(-duty.ToleranceMin):HH:mm}–{prog.Next.Time.AddMinutes(duty.ToleranceMin):HH:mm})" : ""));
            return 0;
        }
    }
}

async Task<int> CameraAsync()
{
    var sub = positional.Count > 1 ? positional[1].ToLowerInvariant() : "";
    if (sub == "simulate")
    {
        var names = positional.Count > 2 ? new[] { positional[2] } : CameraScenarios.Names;
        foreach (var name in names)
        {
            var script = CameraScenarios.Get(name);
            var res = await CameraCheckRunner.RunAsync(() => Array.Empty<byte>(), new ScriptedReader(script),
                _ => Task.CompletedTask, DateTime.Now, "сценарий " + name);
            Console.WriteLine($"{name,-18} {CameraCheckLog.VerdictText(res.Verdict),-26} {CameraCheckLog.ReadingsText(res.Readings)}");
        }
        return 0;
    }
    if (sub == "check")
    {
        var files = positional.Skip(2).ToList();
        // папка вместо списка: берутся все PNG по имени
        if (files.Count == 1 && Directory.Exists(files[0]))
            files = Directory.GetFiles(files[0], "*.png").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(3).ToList();
        var missing = files.Where(f => !File.Exists(f)).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine("Не найден файл: " + string.Join(", ", missing));
            Console.WriteLine("Укажите настоящие имена кадров (список: Get-ChildItem C:\\ShotDesk\\frames) или папку.");
            return 1;
        }
        if (files.Count == 0) { Console.WriteLine("Использование: camera check <кадр1.png> [кадр2.png [кадр3.png]] [--cropped]"); return 1; }
        var recognizer = WinOcrRecognizer.TryCreate(settings);
        if (recognizer == null) { PrintNoOcr(); return 2; }
        var readings = new List<CameraReading>();
        foreach (var f in files)
        {
            var png = File.ReadAllBytes(f);
            var zone = opt.ContainsKey("cropped") ? png : ScreenCapturer.CropZone(png, settings.BodycamZone);
            var r = await recognizer.ReadAsync(zone);
            readings.Add(r);
            Console.WriteLine($"{Path.GetFileName(f),-40} {CameraCheckLog.ReadingsText(new[] { r })}");
        }
        var verdict = CameraMonitorLogic.Decide(readings);
        Console.WriteLine(verdict == null
            ? "Для вывода нужен ещё один кадр (камера выглядит выключенной только после трёх одинаковых показаний)."
            : "Вывод: " + CameraCheckLog.VerdictText(verdict.Value));
        return 0;
    }
    Console.WriteLine("Использование: camera simulate [сценарий] | camera check <кадры> [--cropped]");
    return 1;
}

async Task<int> PlaceAsync()
{
    if (positional.Count < 2 || !opt.ContainsKey("key") || !opt.ContainsKey("time"))
    {
        Console.WriteLine("Использование: place <кадр.png> --key 7|8|9 --time \"2026-10-14 18:49\"");
        return 1;
    }
    var place = opt["key"] switch
    {
        "7" => Place.City,
        "8" => Place.SandyShores,
        "9" => Place.Paleto,
        _ => throw new ArgumentException("--key должен быть 7, 8 или 9"),
    };
    var taken = DateTime.ParseExact(opt["time"], new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" },
        CultureInfo.InvariantCulture, DateTimeStyles.None);
    var recognizer = WinOcrRecognizer.TryCreate(settings);
    if (recognizer == null) { PrintNoOcr(); return 2; }

    var pipeline = new ShotPipeline(settings, state, recognizer, schedule);
    var res = await pipeline.ProcessAsync(File.ReadAllBytes(positional[1]), place, taken);
    Console.WriteLine(res.Plan.Summary);
    foreach (var p in res.SavedPaths) Console.WriteLine("  -> " + p);
    return 0;
}

async Task<int> RunAsync()
{
    var recognizer = WinOcrRecognizer.TryCreate(settings);
    if (recognizer == null) { PrintNoOcr(); return 2; }

    var clock = new MskClock();
    Console.WriteLine(await clock.SyncAsync()
        ? "Время МСК: сверено по сети."
        : "Время МСК: сеть недоступна, берутся системные часы (UTC + 3 ч).");

    var capturer = new ScreenCapturer();
    var pipeline = new ShotPipeline(settings, state, recognizer, schedule);

    var combos = new Dictionary<int, string>();
    var places = new Dictionary<int, Place>();
    int id = 1;
    foreach (var (pl, combo) in settings.Hotkeys)
    {
        combos[id] = combo;
        places[id] = pl;
        Console.WriteLine($"  {combo,-12} -> {settings.PlaceNames[pl]}");
        id++;
    }
    Console.WriteLine($"Корневая папка: {settings.RootFolder} · ранг {settings.Rank}");
    Console.WriteLine(settings.OnlyWhenGameFocused
        ? $"Клавиши работают, когда в фокусе процесс {settings.GameProcessName}. Нужен включённый NumLock. Выход: Ctrl+C."
        : "Клавиши работают в любом окне (--any-window). Нужен включённый NumLock. Выход: Ctrl+C.");

    var loop = new HotkeyLoop();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; loop.Stop(); };

    void OnHotkey(Place place)
    {
        var taken = clock.Now;
        if (settings.OnlyWhenGameFocused && !capturer.GameInFocus(settings.GameProcessName))
        {
            Console.WriteLine($"{taken:HH:mm:ss} клавиша проигнорирована: игра не в фокусе (процесс {settings.GameProcessName}).");
            return;
        }
        CaptureResult shot;
        try { shot = capturer.Capture(settings.GameProcessName); }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка захвата: " + ex);
            Console.WriteLine($"{taken:HH:mm:ss} ошибка захвата: {ex.Message}");
            return;
        }
        Console.WriteLine($"{taken:HH:mm:ss} снято: {shot.Source} {shot.Width}x{shot.Height}, {settings.PlaceNames[place]}, распознаю…");
        _ = Task.Run(async () =>
        {
            try
            {
                var r = await pipeline.ProcessAsync(shot.Png, place, taken);
                Console.WriteLine($"{taken:HH:mm:ss} {r.Plan.Summary}");
                foreach (var p in r.SavedPaths) Console.WriteLine("           -> " + p);
                try { Console.Beep(r.Plan.IsReview ? 400 : 880, 120); } catch { /* звук необязателен */ }
            }
            catch (Exception ex)
            {
                AppLog.Write("Ошибка обработки: " + ex);
                Console.WriteLine($"{taken:HH:mm:ss} ошибка обработки: {ex.Message}");
            }
        });
    }

    try
    {
        loop.Run(combos, hid => OnHotkey(places[hid]));
    }
    catch (Exception ex)
    {
        Console.WriteLine("Ошибка: " + ex.Message);
        return 3;
    }
    Console.WriteLine("Остановлено.");
    return 0;
}

void PrintNoOcr()
{
    Console.WriteLine("Нет русского движка распознавания Windows OCR. В PowerShell от администратора выполните:");
    Console.WriteLine("  Add-WindowsCapability -Online -Name \"Language.OCR~~~ru-RU~0.0.1.0\"");
}

// Читает заранее заданные прочтения по очереди (для проверки логики без игры).
sealed class ScriptedReader : ICameraReader
{
    readonly IReadOnlyList<CameraReading> _items;
    int _i;
    public ScriptedReader(IReadOnlyList<CameraReading> items) { _items = items; }
    public Task<CameraReading> ReadAsync(byte[] zonePng, CancellationToken ct = default) =>
        Task.FromResult(_items[Math.Min(_i++, _items.Count - 1)]);
}
