using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShotDesk.Core;

/// <summary>Поля панели «Перенос». Null — значение не определено, его нужно выбрать вручную.</summary>
public sealed record MoveDraft(string? Week, int? Rank, ActionKind? Action, Place? Place, Shift? Shift);

/// <summary>Предложенный черновик и пояснение, откуда взято каждое поле.</summary>
public sealed record MoveSuggestion(MoveDraft Draft, IReadOnlyDictionary<string, string> Origins);

public sealed record MovePlan(string SourcePath, string? DestPath, IReadOnlyList<string> Notes, string? Error, bool IsAction = false)
{
    public bool CanMove => Error == null && DestPath != null;
}

public sealed record JournalEntry(string From, string To, DateTime AtUtc, IReadOnlyList<string>? Copies = null, string? Batch = null);

/// <summary>Предложение значений, расчёт итогового пути, физический перенос и отмена последнего переноса.</summary>
public sealed class MoveService
{
    readonly Settings _s;
    readonly string _root;
    readonly string _journalPath;
    readonly PlacementPlanner _planner;
    readonly ScheduleStore? _schedule;

    public MoveService(Settings s, string journalPath, ScheduleStore? schedule = null)
    {
        _schedule = schedule;
        _s = s;
        _root = s.RootFolder;
        _journalPath = journalPath;
        _planner = new PlacementPlanner(s);
    }

    public MoveSuggestion Suggest(string filePath)
    {
        var m = ShotMetaReader.Read(_root, filePath, _s);
        var origins = new Dictionary<string, string>();
        var time = m.Time ?? FileTimeMsk(filePath);

        string? week = m.Week;
        if (week != null) origins["Неделя"] = "из папки"; else { week = TimeRules.WeekFolder(time); origins["Неделя"] = "по времени снимка"; }

        int? rank = m.Rank;
        if (rank != null) origins["Ранг"] = "из папки"; else { rank = _s.Rank; origins["Ранг"] = "из настроек"; }

        ActionKind? act = m.Action;
        if (act != null) origins["Действие"] = m.Kind == ShotKind.Action ? "из папки" : "из имени файла";
        else origins["Действие"] = "не определено — выберите";

        Place? place = m.Place;
        if (place != null) origins["Место"] = "из имени файла"; else origins["Место"] = "не определено — выберите";

        Shift? shift = m.FolderShift;
        if (shift != null) origins["Смена"] = "из папки";
        else { shift = TimeRules.ShiftOf(time, _s, rank ?? _s.Rank, act); origins["Смена"] = "по времени снимка"; }

        return new(new MoveDraft(week, rank, act, place, shift), origins);
    }

    public MovePlan Plan(string filePath, MoveDraft d)
    {
        var notes = new List<string>();
        if (d.Week == null) return Fail(filePath, "Не выбрана неделя.");
        if (d.Rank is not (>= 1 and <= 14)) return Fail(filePath, "Ранг должен быть от 1 до 14.");
        if (d.Action == null) return Fail(filePath, "Не выбрано действие.");
        if (d.Place == null) return Fail(filePath, "Не выбрано место.");

        var m = ShotMetaReader.Read(_root, filePath, _s);
        var time = m.Time ?? FileTimeMsk(filePath);

        Shift shift;
        var act = d.Action.Value;
        if (_s.SplitsByShift(act))
            shift = d.Shift ?? TimeRules.ShiftOf(time, _s, d.Rank ?? _s.Rank, act);
        else
        {
            shift = TimeRules.ShiftOf(time, _s);
            if (d.Shift != null) notes.Add($"У действия «{_s.LabelOf(act)}» нет смены: поле игнорируется.");
        }
        if (!_s.SplitsByPlace(act))
            notes.Add($"У действия «{_s.LabelOf(act)}» нет деления по месту: файл ляжет прямо в папку действия.");
        else if (_s.PlaceFolderOf(act, d.Place!.Value) != _s.PlaceNames[d.Place!.Value])
            notes.Add($"{_s.PlaceNames[d.Place!.Value]} сохранится как «{_s.PlaceFolderOf(act, d.Place!.Value)}».");

        var dir = _planner.ActionDirectory(d.Week, d.Action.Value, d.Rank!.Value, d.Place!.Value, shift);
        var name = $"{time.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_{_s.LabelOf(d.Action.Value)}_{_s.PlaceNames[d.Place!.Value]}.png";
        var dest = Path.Combine(_root, dir, name);
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, notes, null, IsAction: true);
    }

    /// <summary>Перенос в свою папку в корне (например, «Документы»): имя файла не меняется.</summary>
    public MovePlan PlanToFolder(string filePath, string folderName)
    {
        var err = CustomFolders.Validate(folderName, _s);
        if (err != null) return Fail(filePath, err);
        var dest = Path.Combine(_root, folderName.Trim(), Path.GetFileName(filePath));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>Перенос кадра в любую существующую папку внутри корня (перетаскивание в дерево): имя файла не меняется.</summary>
    public MovePlan PlanToPath(string filePath, string folderPath)
    {
        var root = Path.GetFullPath(_root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var dir = Path.GetFullPath(folderPath);
        if (!(dir + Path.DirectorySeparatorChar).StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir))
            return Fail(filePath, "Папка не найдена или лежит вне корневой папки.");
        var dest = Path.Combine(dir, Path.GetFileName(filePath));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>Папки событий отдела HAD (рация, прогулы, инвентарь), новые первыми: у событий с сотрудниками отдельно папка каждого.</summary>
    public IReadOnlyList<(string Label, string Dir)> HadTargets() => HadTargetsWithKind().Select(t => (t.Label, t.Dir)).ToList();

    List<(string Label, string Dir, HadKind Kind)> HadTargetsWithKind()
    {
        var list = new List<(string, string, HadKind)>();
        if (_schedule == null) return list;
        lock (_schedule.Gate)
            foreach (var e in _schedule.Data.HadEvents.OrderByDescending(x => x.StartMsk))
            {
                var dir = HadFinish.EventDir(_s, e);
                if (e.People.Count == 0) { list.Add((e.Name, dir, e.Kind)); continue; }
                foreach (var p in e.People) { var pd = HadNaming.PersonDir(e, p); list.Add(($"{e.Name} / {pd}", Path.Combine(dir, pd), e.Kind)); }
            }
        return list;
    }

    /// <summary>
    /// Имя кадра при переносе в брифинг, дежурство или событие: кадр «На проверку» («…_Проверка_Город.png») получает подпись
    /// того, куда его положили («…_Брифинг_Город.png»), — как если бы программа разложила его туда сама.
    /// Остальные имена (с действием, свои) не меняются.
    /// </summary>
    public string RetargetName(string fileName, string label)
    {
        var (time, oldLabel, place) = ShotMetaReader.ParseName(fileName, _s);
        if (time == null || place == null || oldLabel != "Проверка") return fileName;
        return $"{time.Value.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_{label}_{_s.PlaceNames[place.Value]}{Path.GetExtension(fileName)}";
    }

    /// <summary>Перенос кадра в папку события отдела (подпись из HadTargets): кадр «На проверку» получает подпись события.</summary>
    public MovePlan PlanToHad(string filePath, string label)
    {
        var t = HadTargetsWithKind().FirstOrDefault(x => x.Label == label);
        if (t.Dir == null) return Fail(filePath, "Событие не найдено.");
        var dest = Path.Combine(t.Dir, RetargetName(Path.GetFileName(filePath), HadNaming.StepFile(_s.HadLabelOf(t.Kind))));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>Брифинги из расписания, новые первыми. Пусто, если расписания нет.</summary>
    public IReadOnlyList<Briefing> Briefings() =>
        _schedule == null ? new List<Briefing>() : _schedule.Data.Briefings.OrderByDescending(b => b.StartMsk).ToList();

    /// <summary>Время кадра (МСК): из имени файла, иначе по времени изменения файла.</summary>
    public DateTime ShotTime(string filePath) => ShotMetaReader.Read(_root, filePath, _s).Time ?? FileTimeMsk(filePath);

    /// <summary>Брифинги, которые шли в момент снимка кадра.</summary>
    public IReadOnlyList<Briefing> BriefingsAt(string filePath) =>
        _schedule == null ? new List<Briefing>() : BriefingsAtTime(ShotTime(filePath));

    IReadOnlyList<Briefing> BriefingsAtTime(DateTime t) =>
        _s.Department == Department.HAD ? _schedule!.BriefingsInPrep(t) : _schedule!.ActiveBriefings(t);

    /// <summary>Перенос кадра в папку брифинга (например, из «На проверку»): «Проверка» в имени меняется на «Брифинг».</summary>
    public MovePlan PlanToBriefing(string filePath, string briefingName)
    {
        var b = Briefings().FirstOrDefault(x => x.Name == briefingName);
        if (b == null) return Fail(filePath, "Брифинг не найден.");
        var dest = Path.Combine(_root, b.Week, _s.BriefingFolderIn(b.Week), b.Name, RetargetName(Path.GetFileName(filePath), _s.BriefingLabel));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>Дежурства из расписания, новые первыми. Пусто, если расписания нет.</summary>
    public IReadOnlyList<Duty> Duties() =>
        _schedule == null ? new List<Duty>() : _schedule.Data.Duties.OrderByDescending(d => d.StartMsk).ToList();

    /// <summary>Дежурства, которые шли в момент снимка кадра (включая последние минуты окна последнего слота).</summary>
    public IReadOnlyList<Duty> DutiesAt(string filePath)
    {
        if (_schedule == null) return new List<Duty>();
        var t = ShotTime(filePath);
        return _schedule.Data.Duties.Where(d => d.IsActiveAt(t) || d.IsClosingAt(t)).OrderByDescending(d => d.StartMsk).ToList();
    }

    /// <summary>Перенос кадра в папку дежурства (например, из «На проверку»): «Проверка» в имени меняется на «Дежурство».</summary>
    public MovePlan PlanToDuty(string filePath, string dutyName)
    {
        var d = Duties().FirstOrDefault(x => x.Name == dutyName);
        if (d == null) return Fail(filePath, "Дежурство не найдено.");
        var dest = Path.Combine(_root, d.Week, _s.DutyFolder, d.Name, RetargetName(Path.GetFileName(filePath), _s.DutyLabel));
        if (string.Equals(Path.GetFullPath(dest), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
            return Fail(filePath, "Файл уже лежит в этой папке.");
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>Возврат кадра в «На проверку» той недели, где он лежал (или по времени снимка).</summary>
    public MovePlan PlanReturnToReview(string filePath)
    {
        var m = ShotMetaReader.Read(_root, filePath, _s);
        if (m.Kind == ShotKind.Review) return Fail(filePath, "Кадр уже в папке «На проверку».");
        var time = m.Time ?? FileTimeMsk(filePath);
        var week = m.Week ?? TimeRules.WeekFolder(time);
        // действие в имени сохраняем: в конец добавляется «_Проверка», тогда по имени видно, откуда кадр
        var stem = Path.GetFileNameWithoutExtension(filePath);
        var (_, label, _) = ShotMetaReader.ParseName(Path.GetFileName(filePath), _s);
        bool hasAction = label != null && _s.Actions.Any(a => a.Label == label);
        var name = hasAction ? (ViaReview(stem) ? Path.GetFileName(filePath) : stem + "_Проверка" + Path.GetExtension(filePath))
            : m.Time != null && m.Place != null
            ? $"{time.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}_Проверка_{_s.PlaceNames[m.Place.Value]}.png"
            : Path.GetFileName(filePath);
        var dest = Path.Combine(_root, week, _s.ReviewFolder, name);
        return new MovePlan(filePath, dest, Array.Empty<string>(), null);
    }

    /// <summary>В имени после места есть «_Проверка»: кадр побывал в «На проверку» и действие по нему не подтверждено.</summary>
    public static bool ViaReview(string stem) => stem.Split('_').Skip(4).Contains("Проверка");

    static readonly Regex TimeKey = new(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}");
    /// <summary>Время снимка из имени файла («2026-10-28_13-58-21»): один кадр — одна секунда.</summary>
    public static string? KeyOf(string fileName) { var m = TimeKey.Match(fileName); return m.Success ? m.Value : null; }

    /// <summary>Файл в папке назначения, который уже содержит этот же кадр (то же время в имени или то же имя).</summary>
    public string? FindDuplicate(MovePlan plan)
    {
        if (!plan.CanMove) return null;
        var dir = Path.GetDirectoryName(plan.DestPath!)!;
        if (!Directory.Exists(dir)) return null;
        var key = KeyOf(Path.GetFileName(plan.SourcePath)) ?? KeyOf(Path.GetFileName(plan.DestPath!));
        var src = Path.GetFullPath(plan.SourcePath);
        foreach (var f in Directory.EnumerateFiles(dir))
        {
            if (string.Equals(Path.GetFullPath(f), src, StringComparison.OrdinalIgnoreCase)) continue;
            var n = Path.GetFileName(f);
            if (string.Equals(n, Path.GetFileName(plan.DestPath!), StringComparison.OrdinalIgnoreCase)
                || (key != null && KeyOf(n) == key)) return f;
        }
        return null;
    }

    /// <summary>
    /// О найденном дубле: какое действие указано в его имени и лежит ли этот кадр в папке этого действия.
    /// Нужно, чтобы предупредить: после замены кадр останется только в брифинге или дежурстве и без действия.
    /// </summary>
    public (string? ActionLabel, bool InActionFolder) InspectDuplicate(string dupPath)
    {
        var name = Path.GetFileName(dupPath);
        var (_, label, _) = ShotMetaReader.ParseName(name, _s);
        if (ViaReview(Path.GetFileNameWithoutExtension(name))) return (null, false);
        var act = label == null ? null : _s.Actions.Where(a => a.Label == label).Select(a => (ActionKind?)a.Kind).FirstOrDefault();
        if (act == null) return (null, false);
        var meta = ShotMetaReader.Read(_root, dupPath, _s);
        if (meta.Kind == ShotKind.Action || meta.Week == null) return (label, true);
        var key = KeyOf(name);
        var weekDir = Path.Combine(_root, meta.Week);
        if (key == null || !Directory.Exists(weekDir)) return (label, true);
        foreach (var f in Directory.EnumerateFiles(weekDir, "*.png", SearchOption.AllDirectories))
        {
            if (KeyOf(Path.GetFileName(f)) != key) continue;
            var m = ShotMetaReader.Read(_root, f, _s);
            if (m.Kind == ShotKind.Action && m.Action == act) return (label, true);
        }
        return (label, false);
    }

    /// <summary>Переносит файл. Кадры одного группового переноса получают общий <paramref name="batch"/>: «Отменить» возвращает их все сразу.</summary>
    public string Execute(MovePlan plan, string? batch = null)
    {
        if (!plan.CanMove) throw new InvalidOperationException(plan.Error ?? "Перенос невозможен.");
        Directory.CreateDirectory(Path.GetDirectoryName(plan.DestPath!)!);
        var dest = PathUtil.Unique(plan.DestPath!);
        File.Move(plan.SourcePath, dest);
        // Файл уже перенесён; сбой копирования в брифинг или записи журнала не должен терять запись об этом.
        var copies = new List<string>();
        if (plan.IsAction)
            try { copies = CopyToBriefings(dest); }
            catch (Exception ex) { AppLog.Write($"Копии в брифинг для {dest}: {ex.Message}"); }
        try
        {
            var journal = LoadJournal();
            journal.Add(new JournalEntry(plan.SourcePath, dest, DateTime.UtcNow, copies.Count > 0 ? copies : null, batch));
            if (journal.Count > MaxJournal) journal.RemoveRange(0, journal.Count - MaxJournal);
            SaveJournal(journal);
        }
        catch (Exception ex) { AppLog.Write($"Журнал переносов не записан: {ex.Message}"); }
        AppLog.Write($"Перенос: {plan.SourcePath} -> {dest}");
        return dest;
    }

    /// <summary>
    /// Кадр, разобранный вручную в действие, во время брифинга копируется в папку этого брифинга
    /// так же, как при автоматической раскладке. Время берётся из имени файла.
    /// </summary>
    List<string> CopyToBriefings(string placedPath)
    {
        var made = new List<string>();
        if (_schedule == null || _s.Department == Department.HAD) return made;   // HAD: действия в папку брифинга не копируются
        var m = ShotMetaReader.Read(_root, placedPath, _s);
        var time = m.Time ?? FileTimeMsk(placedPath);
        foreach (var b in _schedule.ActiveBriefings(time))
        {
            var dir = Path.Combine(_root, b.Week, _s.BriefingFolderIn(b.Week), b.Name);
            var target = Path.Combine(dir, Path.GetFileName(placedPath));
            if (File.Exists(target)) continue;   // уже лежит (например, кадр уже копировался)
            if (Directory.Exists(dir) && Directory.EnumerateFiles(dir).Any(f => KeyOf(Path.GetFileName(f)) is { } k && k == KeyOf(Path.GetFileName(placedPath)))) continue;   // тот же кадр под другим именем
            Directory.CreateDirectory(dir);
            File.Copy(placedPath, target);
            made.Add(target);
        }
        return made;
    }

    /// <summary>Сколько кадров вернул последний вызов <see cref="UndoLast"/> (групповой перенос возвращается целиком).</summary>
    public int LastUndoCount { get; private set; }

    /// <summary>Возвращает последний перенос на прежнее место (групповой — все его кадры). Результат — путь последнего возвращённого файла; null — отменять нечего.</summary>
    public string? UndoLast()
    {
        LastUndoCount = 0;
        var journal = LoadJournal();
        if (journal.Count == 0) return null;
        var batch = journal[^1].Batch;
        string? back = null, missing = null;
        bool first = true;
        while (journal.Count > 0 && (first || (batch != null && journal[^1].Batch == batch)))
        {
            first = false;
            var last = journal[^1];
            if (!File.Exists(last.To))
            {
                // Запись больше не отменить: убираем её, чтобы не блокировать отмену предыдущих переносов.
                journal.RemoveAt(journal.Count - 1);
                missing ??= last.To;
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(last.From)!);
            back = PathUtil.Unique(last.From);
            File.Move(last.To, back);
            foreach (var c in last.Copies ?? Array.Empty<string>()) try { File.Delete(c); } catch { /* копия уже убрана */ }
            journal.RemoveAt(journal.Count - 1);
            LastUndoCount++;
            AppLog.Write($"Отмена переноса: {last.To} -> {back}");
        }
        SaveJournal(journal);
        if (LastUndoCount == 0 && missing != null) throw new FileNotFoundException("Перенесённый файл не найден: " + missing);
        return back;
    }

    /// <summary>Сколько кадров вернёт «Отменить перенос»: один, а для группового переноса — весь его набор.</summary>
    public int PeekUndoCount()
    {
        try
        {
            var j = LoadJournal();
            if (j.Count == 0) return 0;
            var batch = j[^1].Batch;
            if (batch == null) return 1;
            int n = 0;
            for (int i = j.Count - 1; i >= 0 && j[i].Batch == batch; i--) n++;
            return n;
        }
        catch { return 0; }
    }

    /// <summary>Имя файла, который вернёт «Отменить перенос». Null — отменять нечего.</summary>
    public string? PeekUndoName()
    {
        try { return LoadJournal() is { Count: > 0 } j ? Path.GetFileName(j[^1].To) : null; }
        catch { return null; }
    }

    static MovePlan Fail(string path, string error) => new(path, null, Array.Empty<string>(), error);

    // Время изменения файла в UTC плюс 3 часа (МСК), как в разделе 3 ТЗ.
    public static DateTime FileTimeMsk(string path) => File.GetLastWriteTimeUtc(path).AddHours(3);

    /// <summary>Сколько последних переносов хранит журнал отмены.</summary>
    public const int MaxJournal = 200;

    List<JournalEntry> LoadJournal() =>
        DataRecovery.LoadJson<List<JournalEntry>>(_journalPath, "Журнал переносов") ?? new();

    void SaveJournal(List<JournalEntry> j)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_journalPath))!);
        SafeFile.WriteAllText(_journalPath, JsonSerializer.Serialize(j, JsonDefaults.Options));
    }
}
