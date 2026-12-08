using System.Text.Json;

namespace ShotDesk.Core;

public enum UploadState { Pending, Done, Failed }

public sealed class UploadItem
{
    public string Local { get; set; } = "";
    public string Remote { get; set; } = "";
    public long Size { get; set; }
    public UploadState State { get; set; }
    public int Attempts { get; set; }
    public string Error { get; set; } = "";
    /// <summary>Файл уже лежал в облаке с тем же размером: повторно не загружали.</summary>
    public bool AlreadyThere { get; set; }
}

/// <summary>
/// Где в облаке лежит файл. Раскладка как у человека руками:
/// каждое событие (папка «Прогулы_02.12_12-28») — отдельная папка «Прогулы 02.12 12:28» прямо в корне облака (у неё своя ссылка);
/// всё остальное из недели (ранги, документы) — в папке недельного отчёта «30.11 - 06.12».
/// Путь зависит только от файла, поэтому повторная выкладка не плодит дубли.
/// </summary>
public static class RemotePaths
{
    static readonly System.Text.RegularExpressions.Regex EventDir = new(@"^(.+)_(\d{2})\.(\d{2})_(\d{2})-(\d{2})$");
    static readonly System.Text.RegularExpressions.Regex WeekDir = new(@"^(\d{2})\.(\d{2})_(\d{2})\.(\d{2})$");

    static string Prefix(string cloudRoot) { var r = cloudRoot.Trim().Trim('/'); return r.Length == 0 ? "" : "/" + r; }

    /// <param name="eventTop">Позволяет задать своё имя папки события: получает полный путь папки события и обычное имя, возвращает итоговое.</param>
    public static string For(string cloudRoot, string localRoot, string localPath, Func<string, string, string>? eventTop = null)
    {
        var rel = Path.GetRelativePath(localRoot, localPath);
        if (rel.StartsWith("..") || Path.IsPathRooted(rel)) rel = Path.GetFileName(localPath);   // файл вне папки скриншотов — в корень облака
        var parts = rel.Replace('\\', '/').Split('/');
        var prefix = Prefix(cloudRoot);
        // событие: папка с датой и временем в имени (не сам файл)
        for (int i = 0; i < parts.Length - 1; i++)
        {
            var m = EventDir.Match(parts[i]);
            if (!m.Success) continue;
            var top = $"{m.Groups[1].Value} {m.Groups[2].Value}.{m.Groups[3].Value} {m.Groups[4].Value}:{m.Groups[5].Value}";
            if (eventTop != null) top = eventTop(Path.Combine(new[] { localRoot }.Concat(parts.Take(i + 1)).ToArray()), top);
            return prefix + "/" + top + (i + 1 < parts.Length ? "/" + string.Join("/", parts.Skip(i + 1)) : "");
        }
        if (parts.Length > 1 && WeekDir.Match(parts[0]) is { Success: true } w)
            parts[0] = $"{w.Groups[1].Value}.{w.Groups[2].Value} - {w.Groups[3].Value}.{w.Groups[4].Value}";   // папка недельного отчёта
        return prefix + "/" + string.Join("/", parts);
    }

    /// <summary>
    /// Недельный отчёт: «Неделя/Ранг_10/Таблетки/Город/кадр» → «{корень}/30.11 - 06.12/Таблетки/Город/кадр» (уровень ранга в отчёте не нужен).
    /// </summary>
    public static string ForReport(string cloudRoot, string weekDir, string localPath)
    {
        var rel = Path.GetRelativePath(weekDir, localPath).Replace('\\', '/');
        var parts = rel.Split('/').ToList();
        if (parts.Count > 1 && System.Text.RegularExpressions.Regex.IsMatch(parts[0], @"^Ранг_\d{1,2}$")) parts.RemoveAt(0);
        var name = Path.GetFileName(weekDir.TrimEnd('\\', '/'));
        var label = WeekDir.Match(name) is { Success: true } w ? $"{w.Groups[1].Value}.{w.Groups[2].Value} - {w.Groups[3].Value}.{w.Groups[4].Value}" : name;
        return Prefix(cloudRoot) + "/" + label + "/" + string.Join("/", parts);
    }

    /// <summary>Выбранные кадры в своей папке облака: «{корень}/Название/кадр».</summary>
    public static string ForCustom(string cloudRoot, string folderName, string fileName) => Prefix(cloudRoot) + "/" + folderName + "/" + fileName;

    /// <summary>Имя папки для облака: без служебных знаков и пробелов по краям. null — имя пустое или негодное.</summary>
    public static string? CleanFolderName(string? name)
    {
        var s = (name ?? "").Trim().Trim('.');
        if (s.Length == 0 || s.IndexOfAny(new[] { '\\', '/', '*', '?', '"', '<', '>', '|' }) >= 0 || s.Length > 120) return null;
        return s;
    }

    public static string DirOf(string remote) { var i = remote.LastIndexOf('/'); return i <= 0 ? "/" : remote.Substring(0, i); }

    /// <summary>Верхняя папка под корнем облака, в которой лежит файл («Прогулы 02.12 12:28»).</summary>
    public static string TopOf(string cloudRoot, string remote)
    {
        var prefix = Prefix(cloudRoot);
        var rest = remote.StartsWith(prefix + "/", StringComparison.Ordinal) ? remote.Substring(prefix.Length + 1) : remote.TrimStart('/');
        var i = rest.IndexOf('/');
        return prefix + "/" + (i < 0 ? rest : rest.Substring(0, i));
    }
}

/// <summary>Очередь выкладки. Хранится в файле: выключили компьютер, закрыли программу — продолжится с того же места.</summary>
public sealed class UploadQueue
{
    readonly string _path;
    readonly object _gate = new();
    List<UploadItem> _items = new();

    public UploadQueue(string path)
    {
        _path = path;
        try
        {
            if (File.Exists(_path))
                _items = JsonSerializer.Deserialize<List<UploadItem>>(File.ReadAllText(_path), JsonDefaults.Options) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { AppLog.Write("Очередь облака не прочитана, начата заново: " + ex.Message); _items = new(); }
    }

    public IReadOnlyList<UploadItem> Snapshot() { lock (_gate) return _items.Select(Copy).ToList(); }
    static UploadItem Copy(UploadItem i) => new() { Local = i.Local, Remote = i.Remote, Size = i.Size, State = i.State, Attempts = i.Attempts, Error = i.Error, AlreadyThere = i.AlreadyThere };

    public int Pending { get { lock (_gate) return _items.Count(i => i.State == UploadState.Pending); } }
    public int Done { get { lock (_gate) return _items.Count(i => i.State == UploadState.Done); } }
    public int Failed { get { lock (_gate) return _items.Count(i => i.State == UploadState.Failed); } }
    public int Total { get { lock (_gate) return _items.Count; } }

    /// <summary>Добавляет файлы; уже стоящие в очереди (по облачному пути) не дублируются, а ранее упавшие ставятся на повтор.</summary>
    public int Add(IEnumerable<(string Local, string Remote)> files)
    {
        int added = 0;
        lock (_gate)
        {
            var byRemote = _items.ToDictionary(i => i.Remote, StringComparer.Ordinal);
            foreach (var (local, remote) in files)
            {
                long size = 0;
                try { size = new FileInfo(local).Length; } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (byRemote.TryGetValue(remote, out var ex))
                {
                    if (ex.State == UploadState.Failed) { ex.State = UploadState.Pending; ex.Attempts = 0; ex.Error = ""; ex.Local = local; ex.Size = size; added++; }
                    else if (ex.State == UploadState.Done && ex.Size != size) { ex.State = UploadState.Pending; ex.Attempts = 0; ex.Local = local; ex.Size = size; added++; }
                    continue;
                }
                var it = new UploadItem { Local = local, Remote = remote, Size = size };
                _items.Add(it); byRemote[remote] = it; added++;
            }
            Save();
        }
        return added;
    }

    public UploadItem? NextPending() { lock (_gate) { var i = _items.FirstOrDefault(x => x.State == UploadState.Pending); return i == null ? null : Copy(i); } }

    public void Mark(string remote, UploadState state, string error = "", bool alreadyThere = false, bool countAttempt = false)
    {
        lock (_gate)
        {
            var i = _items.FirstOrDefault(x => x.Remote == remote);
            if (i == null) return;
            i.State = state; i.Error = error; i.AlreadyThere = alreadyThere;
            if (countAttempt) i.Attempts++;
            Save();
        }
    }

    /// <summary>Убирает завершённые записи (оставляет ожидающие и упавшие).</summary>
    public void ClearDone() { lock (_gate) { _items.RemoveAll(i => i.State == UploadState.Done); Save(); } }
    public void Clear() { lock (_gate) { _items.Clear(); Save(); } }
    /// <summary>Отмена: ожидающие и упавшие файлы убираются из очереди, уже выложенные остаются в облаке.</summary>
    public int ClearUnfinished() { lock (_gate) { var n = _items.RemoveAll(i => i.State != UploadState.Done); Save(); return n; } }
    public void RetryFailed() { lock (_gate) { foreach (var i in _items.Where(i => i.State == UploadState.Failed)) { i.State = UploadState.Pending; i.Attempts = 0; i.Error = ""; } Save(); } }

    void Save()
    {
        try { SafeFile.WriteAllText(_path, JsonSerializer.Serialize(_items, JsonDefaults.Options)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Очередь облака не сохранена: " + ex.Message); }
    }
}

/// <summary>Ход выкладки. Run* и Bytes* относятся к текущему запуску: сколько файлов и байт нужно было выложить и сколько уже ушло.</summary>
public sealed record UploadProgress(int Total, int Done, int Failed, int Pending, string? Current, string? Message, int RunDone = 0, int RunTotal = 0, long BytesDone = 0, long BytesTotal = 0);

public enum UploadRunEnd { Finished, Paused, Cancelled }

/// <summary>Выкладывает очередь по одному файлу. Нет места / вход истёк / облако закрыто — очередь встаёт на паузу, остальные ошибки файла не останавливают остальные.</summary>
public sealed class CloudUploader
{
    public const int MaxAttempts = 4;
    readonly ICloudProvider _cloud;
    readonly UploadQueue _q;
    readonly Func<TimeSpan, CancellationToken, Task> _delay;
    public string? PauseReason { get; private set; }
    public event Action<UploadProgress>? Progress;
    /// <summary>Можно ли сейчас грузить следующий файл (false — например, игра в фокусе). Проверяется перед каждым файлом.</summary>
    public Func<bool>? MayUpload { get; set; }
    /// <summary>Как часто проверять, что условие снова выполнено.</summary>
    public TimeSpan WaitStep { get; set; } = TimeSpan.FromSeconds(3);
    public const string WaitingMessage = "жду, пока игра свернута";

    public CloudUploader(ICloudProvider cloud, UploadQueue queue, Func<TimeSpan, CancellationToken, Task>? delay = null)
    { _cloud = cloud; _q = queue; _delay = delay ?? ((t, ct) => Task.Delay(t, ct)); }

    int _runDone, _runTotal; long _bytesDone, _bytesTotal, _curBytes;
    void Report(string? cur, string? msg) => Progress?.Invoke(new UploadProgress(_q.Total, _q.Done, _q.Failed, _q.Pending, cur, msg, _runDone, _runTotal, _bytesDone + _curBytes, _bytesTotal));

    bool SafeMay() { try { return MayUpload!(); } catch { return true; } }

    public async Task<UploadRunEnd> RunAsync(CancellationToken ct)
    {
        PauseReason = null;
        var pend = _q.Snapshot().Where(i => i.State == UploadState.Pending).ToList();
        _runTotal = pend.Count; _bytesTotal = pend.Sum(i => i.Size); _runDone = 0; _bytesDone = 0; _curBytes = 0;
        var madeFolders = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (_q.NextPending() is { } item)
            {
                ct.ThrowIfCancellationRequested();
                if (MayUpload != null)
                {
                    bool waited = false;
                    while (!SafeMay())
                    {
                        if (!waited) Report(null, WaitingMessage);   // один раз при входе в ожидание: строка состояния не перезаписывается каждые 3 с
                        waited = true;
                        await _delay(WaitStep, ct).ConfigureAwait(false);
                        ct.ThrowIfCancellationRequested();
                    }
                    if (waited) Report(null, "игра свёрнута, продолжаю");
                }
                // в очередь могли добавить ещё папки уже во время выкладки: счётчики растут вместе с ней
                var left = _q.Snapshot().Where(i => i.State == UploadState.Pending).ToList();
                if (_runDone + left.Count > _runTotal) _runTotal = _runDone + left.Count;
                var bt = _bytesDone + left.Sum(i => i.Size);
                if (bt > _bytesTotal) _bytesTotal = bt;
                Report(Path.GetFileName(item.Local), null);

                _curBytes = 0;
                if (!File.Exists(item.Local)) { _q.Mark(item.Remote, UploadState.Failed, "файла больше нет на компьютере"); _runDone++; _bytesDone += item.Size; continue; }

                try
                {
                    var dir = RemotePaths.DirOf(item.Remote);
                    if (madeFolders.Add(dir)) await _cloud.EnsureFolderAsync(dir, ct).ConfigureAwait(false);

                    // облако — источник правды: уже лежит с тем же размером → повторно не грузим
                    var info = await _cloud.GetInfoAsync(item.Remote, ct).ConfigureAwait(false);
                    long size = new FileInfo(item.Local).Length;
                    if (info != null)
                    {
                        if (!info.IsDirectory && info.Size == size && FileHash.SameOrUnknown(info.Md5, item.Local)) { _q.Mark(item.Remote, UploadState.Done, "", alreadyThere: true); _runDone++; _bytesDone += size; continue; }
                        _q.Mark(item.Remote, UploadState.Failed, "в облаке уже есть другой файл с таким именем");
                        _runDone++; _bytesDone += size;
                        continue;
                    }
                    await _cloud.UploadFileAsync(item.Local, item.Remote, ct, n => { _curBytes += n; Report(Path.GetFileName(item.Local), null); }).ConfigureAwait(false);
                    _q.Mark(item.Remote, UploadState.Done);
                    _runDone++; _bytesDone += size; _curBytes = 0;
                }
                catch (CloudException ex) when (ex.StopsQueue)
                {
                    PauseReason = ex.Message;
                    Report(null, ex.Message);
                    return UploadRunEnd.Paused;
                }
                catch (CloudException ex) when (ex.Retryable)
                {
                    ct.ThrowIfCancellationRequested();   // обрыв из-за отмены — не повод для повтора
                    madeFolders.Clear();   // после обрыва папки проверим заново
                    var attempts = item.Attempts + 1;
                    if (attempts >= MaxAttempts)
                    {
                        _q.Mark(item.Remote, UploadState.Failed, ex.Message, countAttempt: true);
                        PauseReason = ex.Message;   // связи нет надолго: не перебираем всю очередь
                        Report(null, ex.Message);
                        return UploadRunEnd.Paused;
                    }
                    _q.Mark(item.Remote, UploadState.Pending, ex.Message, countAttempt: true);
                    Report(Path.GetFileName(item.Local), ex.Message + " Повтор через несколько секунд.");
                    await _delay(TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, attempts) * 2)), ct).ConfigureAwait(false);
                }
                catch (CloudException ex)
                {
                    _q.Mark(item.Remote, UploadState.Failed, ex.Message);   // файл не принят (слишком большой и т.п.), остальные идут дальше
                    _runDone++; _bytesDone += item.Size;
                }
                catch (IOException ex)
                {
                    _q.Mark(item.Remote, UploadState.Failed, "файл не прочитан: " + ex.Message);
                    _runDone++; _bytesDone += item.Size;
                }
            }
        }
        catch (OperationCanceledException) { Report(null, "Выкладка остановлена."); return UploadRunEnd.Cancelled; }
        Report(null, null);
        return UploadRunEnd.Finished;
    }
}
