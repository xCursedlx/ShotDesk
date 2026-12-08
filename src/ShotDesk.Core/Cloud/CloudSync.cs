namespace ShotDesk.Core;

/// <summary>Выкладка папок в облако: ставит файлы в очередь и гоняет фоновый обход, пока очередь не опустеет, не встанет на паузу или её не отменят.</summary>
public sealed class CloudSync
{
    public static readonly string[] Ext = { ".png", ".jpg", ".jpeg", ".webp" };
    readonly CloudController _cloud;
    readonly UploadQueue _q;
    readonly CloudRegistry _reg;
    readonly CloudNames _names;
    readonly Func<string> _localRoot;
    readonly Func<TimeSpan, CancellationToken, Task>? _delay;
    readonly Func<DateTime> _utcNow;
    CancellationTokenSource? _cts;
    Task? _run;
    readonly object _gate = new();
    readonly HashSet<string> _publish = new(StringComparer.Ordinal);
    bool _cancelAll, _active, _restart;
    string _lastStatus = "";

    public CloudSync(CloudController cloud, UploadQueue queue, CloudRegistry registry, Func<string> localRoot,
                     Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTime>? utcNow = null, CloudNames? names = null)
    { _cloud = cloud; _q = queue; _reg = registry; _localRoot = localRoot; _delay = delay; _utcNow = utcNow ?? (() => DateTime.UtcNow); _names = names ?? new CloudNames(); }

    public UploadQueue Queue => _q;
    public CloudRegistry Registry => _reg;
    public CloudController Cloud => _cloud;
    /// <summary>Сколько файлов ждёт выкладки в очереди текущего облака.</summary>
    public int Pending => _q.Pending;
    public bool Running { get { lock (_gate) return _active; } }
    public string LastStatus => _lastStatus;
    /// <summary>Короткие сообщения для строки состояния; приходят из фонового потока.</summary>
    public event Action<string>? Status;
    /// <summary>Ссылки на выложенные папки (по одной на строку, только адреса), когда всё выложено и опубликовано.</summary>
    public event Action<string>? LinksReady;
    /// <summary>Что-то изменилось (ход выкладки, реестр): страница «Облако» перерисовывается.</summary>
    public event Action? Changed;

    /// <summary>Условие «можно грузить сейчас»; null — всегда можно.</summary>
    public Func<bool>? MayUpload { get; set; }

    /// <summary>Имя активного облака («Яндекс Диск», «Google Drive»); тексты начинаются с него, чтобы после смены облака было ясно, куда идут кадры.</summary>
    public string CloudName => _cloud.Provider.Name;
    void Say(string text)
    {
        if (text.StartsWith("Облако:", StringComparison.Ordinal)) text = CloudName + text.Substring("Облако".Length);
        _lastStatus = text; Status?.Invoke(text); Changed?.Invoke();
    }

    public static IEnumerable<string> ImagesIn(string folder)
    {
        if (!Directory.Exists(folder)) return Array.Empty<string>();
        return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => Ext.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);
    }

    static readonly System.Text.RegularExpressions.Regex ShotTime = new(@"^(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})_");
    static readonly System.Text.RegularExpressions.Regex TopName = new(@"^(.+) (\d{2}\.\d{2}) (\d{2}:\d{2})$");

    /// <summary>
    /// Имя папки события в облаке. Для «Прогулов» к времени начала добавляется время конца: по последнему кадру события.
    /// Имя закрепляется при первой выкладке: если в событие потом добавят кадры, они лягут в ту же папку.
    /// </summary>
    string EventTop(string eventDir, string defaultTop, bool pin = true, HashSet<string>? running = null)
    {
        var m = TopName.Match(defaultTop);
        var key = Path.GetRelativePath(_localRoot(), eventDir).Replace('\\', '/');
        // дежурство и брифинг: конец берётся из расписания (дежурство засчитывается как час), пока идут — не выкладываются
        if (m.Success && SafeTimes(eventDir) is { } sched)
        {
            if (_names.Get(key) is { } pinnedSched) return pinnedSched;
            if (sched.Running) { running?.Add(eventDir); return defaultTop; }
            var named = $"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value}-{sched.End:HH:mm}";
            if (pin) _names.Set(key, named);
            return named;
        }
        var absence = AbsenceName?.Invoke();
        if (string.IsNullOrWhiteSpace(absence)) absence = "Прогулы";
        if (!m.Success || !string.Equals(m.Groups[1].Value, absence, StringComparison.OrdinalIgnoreCase)) return defaultTop;
        if (_names.Get(key) is { } pinned) return pinned;
        // пока событие идёт, время конца не известно: имя не закрепляем и кадры не выкладываем (при просмотре «Куда» показывается обычное имя)
        try { if (IsEventRunning?.Invoke(eventDir) == true) { running?.Add(eventDir); return defaultTop; } }
        catch (Exception ex) { AppLog.Write("Облако: не удалось узнать, идёт ли событие: " + ex.Message); }
        string? last = null;   // «2026-12-02_12-51-33» сортируется как строка, в том числе через полночь
        foreach (var f in ImagesIn(eventDir))
            if (ShotTime.Match(Path.GetFileName(f)) is { Success: true } t && (last == null || string.CompareOrdinal(t.Groups[1].Value, last) > 0)) last = t.Groups[1].Value;
        var end = last == null ? null : last.Substring(11, 2) + ":" + last.Substring(14, 2);   // ЧЧ:мм последнего кадра, время МСК из имени файла
        var name = end != null && end != m.Groups[3].Value ? $"{m.Groups[1].Value} {m.Groups[2].Value} {m.Groups[3].Value}-{end}" : defaultTop;
        if (end != null && pin) _names.Set(key, name);   // закрепляем, только когда есть кадры с временем; иначе посчитаем при следующей выкладке
        return name;
    }

    /// <summary>Идёт ли событие прямо сейчас (по расписанию): его имя ещё может измениться, поэтому оно не выкладывается. Задаёт приложение.</summary>
    public Func<string, bool>? IsEventRunning { get; set; }
    /// <summary>Дежурство или брифинг по папке события: (конец по расписанию, идёт ли ещё); null — не из расписания. Имя папки получает время конца.</summary>
    public Func<string, (DateTime End, bool Running)?>? EventTimes { get; set; }
    /// <summary>Название папки прогулов из настроек (по умолчанию «Прогулы»).</summary>
    public Func<string>? AbsenceName { get; set; }

    (DateTime End, bool Running)? SafeTimes(string dir)
    {
        try { return EventTimes?.Invoke(Path.GetFileName(dir)); }
        catch (Exception ex) { AppLog.Write("Облако: расписание не прочитано: " + ex.Message); return null; }
    }

    /// <summary>Имя папки события считается один раз на папку (иначе для каждого кадра пришлось бы заново перебирать кадры события).</summary>
    Func<string, string, string> CachedEventTop(bool pin, HashSet<string>? running = null)
    {
        var cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        return (dir, top) => cache.TryGetValue(dir, out var v) ? v : cache[dir] = EventTop(dir, top, pin, running);
    }

    /// <summary>Убирает кадры идущих событий; note — пояснение для строки состояния.</summary>
    List<(string Local, string Remote)> WithoutRunning(List<(string Local, string Remote)> files, HashSet<string> running, out string note)
    {
        note = "";
        if (running.Count == 0) return files;
        var dirs = running.Select(d => Path.GetFullPath(d).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).ToList();
        var kept = files.Where(f => !dirs.Any(d => Path.GetFullPath(f.Local).StartsWith(d, StringComparison.OrdinalIgnoreCase))).ToList();
        note = "Не выложено, пока идёт: " + string.Join(", ", running.Select(d => Path.GetFileName(d))) + " (выложите после завершения: имя папки должно быть окончательным).";
        return kept;
    }

    /// <summary>Куда в облаке лягут кадры папки: одна папка («/EMS/Прогулы 02.12 12:28-12:51») или несколько. Имя событий при этом не закрепляется.</summary>
    public string PreviewDestination(string folder)
    {
        var root = _localRoot(); var et = CachedEventTop(false);
        var tops = ImagesIn(folder).Select(f => RemotePaths.TopOf(_cloud.RootFolder, RemotePaths.For(_cloud.RootFolder, root, f, et))).Distinct(StringComparer.Ordinal).Take(3).ToList();
        return tops.Count switch { 0 => "", 1 => tops[0], _ => "несколько папок в " + (string.IsNullOrEmpty(_cloud.RootFolder?.Trim('/')) ? "корне Диска" : "/" + _cloud.RootFolder.Trim('/')) };
    }

    /// <summary>Ставит в очередь все кадры папки и запускает выкладку. Возвращает, сколько добавлено, или -1, если нет входа.</summary>
    public int UploadFolder(string folder, bool publish = false) => UploadSelection(ImagesIn(folder), publish, "Облако: в этой папке нет кадров для выкладки.");

    /// <summary>Выкладывает выбранные кадры в их обычные места облака (как при выкладке всей папки). Возвращает число добавленных, 0 — нечего выкладывать, -1 — нет входа.</summary>
    public int UploadSelection(IEnumerable<string> localFiles, bool publish = false, string emptyMessage = "Облако: не выбрано ни одного кадра.")
    {
        if (!_cloud.Session.SignedIn) { Say("Облако: сначала войдите (Настройки → Облако)."); return -1; }
        var root = _localRoot(); var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var et = CachedEventTop(true, running);
        var files = localFiles.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Select(f => (Local: f, Remote: RemotePaths.For(_cloud.RootFolder, root, f, et))).ToList();
        var waiting = files.Count;
        files = WithoutRunning(files, running, out var note);
        if (files.Count == 0) { Say(waiting == 0 ? emptyMessage : "Облако: " + note); return 0; }
        var added = _q.Add(files.Select(f => (f.Local, f.Remote)));
        if (publish) lock (_gate) foreach (var f in files) _publish.Add(RemotePaths.TopOf(_cloud.RootFolder, f.Remote));
        Say((added == 0 ? $"Облако: эти кадры уже в очереди или выложены (осталось {_q.Pending})." : $"Облако: в очередь добавлено {added}, начинаю выкладку.") + (note.Length > 0 ? " " + note : ""));
        Start();
        return added;
    }

    /// <summary>Кадры недельного отчёта: из папок действий всех рангов недели и, если включены, из папок недели (работа отдела, брифинги, дежурства).</summary>
    public static List<string> ReportFiles(string weekDir, IEnumerable<string> actionFolders, IEnumerable<string>? topFolders = null)
    {
        var res = new List<string>();
        if (!Directory.Exists(weekDir)) return res;
        var names = actionFolders.Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rank in Directory.EnumerateDirectories(weekDir).Where(d => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), @"^Ранг_\d{1,2}$")))
            foreach (var act in Directory.EnumerateDirectories(rank).Where(d => names.Contains(Path.GetFileName(d))))
                res.AddRange(ImagesIn(act));
        var tops = (topFolders ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var top in Directory.EnumerateDirectories(weekDir).Where(d => tops.Contains(Path.GetFileName(d))))
            res.AddRange(ImagesIn(top));
        return res;
    }

    /// <summary>Выкладывает недельный отчёт в папку «dd.mm - dd.mm» облака. Возвращает число добавленных кадров, 0 — кадров нет, -1 — нет входа.</summary>
    public int UploadWeekReport(string weekDir, IEnumerable<string> actionFolders, bool publish = false, IEnumerable<string>? topFolders = null)
    {
        if (!_cloud.Session.SignedIn) { Say("Облако: сначала войдите (Настройки → Облако)."); return -1; }
        var tops = (topFolders ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => Path.GetFullPath(Path.Combine(weekDir, n)).TrimEnd('\\', '/') + Path.DirectorySeparatorChar).ToList();
        var root = _localRoot(); var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var et = CachedEventTop(true, running);
        // кадры из папок недели (работа отдела, брифинги, дежурства) кладутся туда же, куда и при выкладке папки: так одно событие не окажется в облаке дважды
        var files = ReportFiles(weekDir, actionFolders, topFolders).Select(f => (Local: f, Remote: tops.Any(t => Path.GetFullPath(f).StartsWith(t, StringComparison.OrdinalIgnoreCase))
            ? RemotePaths.For(_cloud.RootFolder, root, f, et) : RemotePaths.ForReport(_cloud.RootFolder, weekDir, f))).ToList();
        var waiting = files.Count;
        files = WithoutRunning(files, running, out var note);
        if (files.Count == 0) { Say(waiting == 0 ? "Облако: в этой неделе нет кадров для недельного отчёта (состав — Настройки → Облако)." : "Облако: " + note); return 0; }
        var added = _q.Add(files);
        if (publish) lock (_gate) foreach (var f in files) _publish.Add(RemotePaths.TopOf(_cloud.RootFolder, f.Remote));
        Say((added == 0 ? $"Облако: недельный отчёт уже выложен или в очереди (осталось {_q.Pending})." : $"Облако: недельный отчёт, в очередь добавлено {added}, начинаю выкладку.") + (note.Length > 0 ? " " + note : ""));
        Start();
        return added;
    }

    /// <summary>Выкладывает выбранные кадры в папку облака с заданным именем. Возвращает число добавленных, 0 — нечего выкладывать, -1 — нет входа или имя негодное.</summary>
    public int UploadFiles(IEnumerable<string> localFiles, string folderName, bool publish = false)
    {
        if (!_cloud.Session.SignedIn) { Say("Облако: сначала войдите (Настройки → Облако)."); return -1; }
        var name = RemotePaths.CleanFolderName(folderName);
        if (name == null) { Say("Облако: имя папки не подходит (нельзя \\ / * ? \" < > |)."); return -1; }
        var files = localFiles.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();   // порядок выделения не влияет на имена в облаке
        if (files.Count == 0) { Say("Облако: выбранных кадров нет на компьютере."); return 0; }
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pairs = new List<(string Local, string Remote)>();
        foreach (var f in files)
        {
            var fn = Path.GetFileName(f); var stem = Path.GetFileNameWithoutExtension(fn); var ext = Path.GetExtension(fn);
            for (int i = 2; !used.Add(fn); i++) fn = $"{stem} ({i}){ext}";   // одинаковые имена из разных папок не затирают друг друга
            pairs.Add((f, RemotePaths.ForCustom(_cloud.RootFolder, name, fn)));
        }
        var added = _q.Add(pairs);
        if (publish) lock (_gate) _publish.Add(RemotePaths.TopOf(_cloud.RootFolder, pairs[0].Remote));
        Say(added == 0 ? $"Облако: эти кадры уже в очереди или выложены (осталось {_q.Pending})." : $"Облако: в папку «{name}» добавлено кадров: {added}, начинаю выкладку.");
        Start();
        return added;
    }

    /// <summary>Продолжает выкладку после перезапуска программы или после паузы.</summary>
    public void Resume()
    {
        if (_q.Pending == 0 || !_cloud.Session.SignedIn) return;
        Say($"Облако: продолжаю выкладку, осталось {_q.Pending}.");
        Start();
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_active) { _restart = true; return; }   // идёт или заканчивается проход: после него очередь подхватят заново
            _active = true;
            _restart = false;
            _cancelAll = false;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            var mine = _cts;
            _run = Task.Run(() => RunAsync(mine, ct));
        }
    }

    /// <summary>Пауза: идущая загрузка прерывается, недогруженный файл удаляется, очередь остаётся — «Продолжить» подхватит.</summary>
    public void Pause() { lock (_gate) { _cancelAll = false; _cts?.Cancel(); } }

    /// <summary>Отмена: всё, что ещё не выложено, убирается из очереди. Выложенное остаётся в облаке и в реестре. Подтверждение не нужно: ничего не удаляется.</summary>
    public void Cancel()
    {
        lock (_gate) { _cancelAll = true; _cts?.Cancel(); _publish.Clear(); }
        // очередь чистим сразу, а не по окончании прохода: новая выкладка сразу после отмены не потеряется
        var n = _q.ClearUnfinished();
        Say(n > 0 ? $"Облако: выкладка отменена, из очереди убрано {n}. Уже выложенное осталось в облаке." : "Облако: очередь пуста.");
    }

    /// <summary>Для тестов и завершения программы: дождаться конца текущего прохода.</summary>
    public Task WhenIdle() { lock (_gate) return _run ?? Task.CompletedTask; }

    /// <summary>Коротко, чтобы влезало в строку состояния: «☁ 12/40 · 85/310 МБ · 2,4 МБ/с · ~1 мин».</summary>
    public static string ProgressText(UploadProgress p, (DateTime T, long B) first, DateTime now)
    {
        var file = Math.Min(p.RunDone + 1, Math.Max(1, p.RunTotal));
        var done = CloudMessages.Bytes(p.BytesDone); var total = CloudMessages.Bytes(p.BytesTotal);
        var unit = total.Substring(total.LastIndexOf(' ') + 1);
        if (done.EndsWith(" " + unit)) done = done.Substring(0, done.Length - unit.Length - 1);   // «85/310 МБ», а не «85 МБ/310 МБ»
        var text = $"☁ {file}/{p.RunTotal} · {done}/{total}";
        var secs = (now - first.T).TotalSeconds;
        if (secs >= 1.5 && p.BytesDone > first.B)
        {
            var speed = (p.BytesDone - first.B) / secs;
            text += " · " + CloudMessages.Bytes((long)speed) + "/с";
            var left = (p.BytesTotal - p.BytesDone) / speed;
            if (left >= 5) text += " · " + (left < 90 ? $"~{(int)Math.Round(left)} с" : $"~{(int)Math.Round(left / 60)} мин");
        }
        return text;
    }

    /// <summary>Записывает в реестр папки, выложенные целиком (все файлы папки в очереди выполнены).</summary>
    void UpdateRegistry(IReadOnlyList<UploadItem> snap)
    {
        foreach (var g in snap.GroupBy(i => RemotePaths.TopOf(_cloud.RootFolder, i.Remote)))
        {
            var items = g.ToList();
            if (items.Any(i => i.State != UploadState.Done)) continue;
            _reg.Upsert(g.Key, items.Count, items.Sum(i => i.Size), _utcNow());
        }
    }

    /// <summary>Открывает по ссылке папки, которые просили опубликовать, если в них всё выложено.</summary>
    async Task PublishRequestedAsync(IReadOnlyList<UploadItem> snap, CancellationToken ct)
    {
        List<string> tops;
        lock (_gate) { tops = _publish.OrderBy(t => t, StringComparer.Ordinal).ToList(); _publish.Clear(); }
        if (tops.Count == 0) return;
        var lines = new List<string>(); var skipped = new List<string>();
        foreach (var top in tops)
        {
            var name = top.Substring(top.LastIndexOf('/') + 1);
            var inside = snap.Where(i => RemotePaths.TopOf(_cloud.RootFolder, i.Remote) == top).ToList();
            if (inside.Any(i => i.State != UploadState.Done)) { skipped.Add(name); continue; }
            try
            {
                var url = await _cloud.Provider.PublishAsync(top, ct).ConfigureAwait(false);
                _reg.SetUrl(top, url);
                lines.Add(url);
            }
            catch (CloudException ex) { skipped.Add(name + " (" + ex.Message + ")"); }
        }
        if (lines.Count > 0) LinksReady?.Invoke(string.Join(Environment.NewLine, lines));
        if (skipped.Count > 0) Say("Облако: ссылки не созданы для: " + string.Join("; ", skipped) + ". Выложите недостающее и повторите.");
    }

    /// <summary>Создаёт ссылку для папки из реестра (если её нет) и отдаёт саму ссылку.</summary>
    public async Task<string?> PublishEntryAsync(string top, CancellationToken ct = default)
    {
        try
        {
            var url = await _cloud.Provider.PublishAsync(top, ct).ConfigureAwait(false);
            _reg.SetUrl(top, url); Changed?.Invoke();
            return url;
        }
        catch (CloudException ex)
        {
            if (ex.Kind == CloudErrorKind.NotFound) _reg.SetPresence(top, CloudPresence.Missing, null, _utcNow());
            Say("Облако: " + (ex.Kind == CloudErrorKind.NotFound ? "папки больше нет в облаке." : ex.Message));
            return null;
        }
    }

    /// <summary>Сверяет реестр с облаком: что ещё лежит на Диске, что удалили, у чего есть ссылка. Возвращает число пропавших или -1, если проверить не удалось.</summary>
    public async Task<int> CheckRegistryAsync(CancellationToken ct = default)
    {
        if (!_cloud.Session.SignedIn) { Say("Облако: сначала войдите (Настройки → Облако)."); return -1; }
        int missing = 0;
        try
        {
            foreach (var e in _reg.Snapshot())
            {
                ct.ThrowIfCancellationRequested();
                var info = await _cloud.Provider.GetInfoAsync(e.Top, ct).ConfigureAwait(false);
                if (info == null) { _reg.SetPresence(e.Top, CloudPresence.Missing, null, _utcNow()); missing++; }
                else _reg.SetPresence(e.Top, CloudPresence.Present, info.PublicUrl, _utcNow());
            }
        }
        catch (CloudException ex) { Say("Облако: проверка не удалась. " + ex.Message); return -1; }
        catch (OperationCanceledException) { return missing; }
        Changed?.Invoke();
        return missing;
    }

    async Task RunAsync(CancellationTokenSource mine, CancellationToken ct)
    {
        try
        {
            var up = new CloudUploader(_cloud.Provider, _q, _delay) { MayUpload = () => MayUpload?.Invoke() ?? true };
            DateTime last = DateTime.MinValue;
            var samples = new Queue<(DateTime T, long B)>();
            up.Progress += p =>
            {
                if (p.Message != null) { Say("Облако: " + p.Message); return; }
                if (p.Current == null) return;
                var now = DateTime.UtcNow;
                if ((now - last).TotalMilliseconds < 600) return;   // не частим со строкой состояния
                last = now;
                samples.Enqueue((now, p.BytesDone));
                while (samples.Count > 1 && (now - samples.Peek().T).TotalSeconds > 6) samples.Dequeue();
                Say(ProgressText(p, samples.Peek(), now));
            };
            UploadRunEnd end;
            for (;;)
            {
                end = await up.RunAsync(ct).ConfigureAwait(false);
                if (end != UploadRunEnd.Finished) break;
                var mid = _q.Snapshot();
                UpdateRegistry(mid);
                await PublishRequestedAsync(mid, ct).ConfigureAwait(false);
                // пока шли публикация и запись в реестр, могли добавить ещё папки: «готово» не говорим, идём дальше
                if (ct.IsCancellationRequested) { end = UploadRunEnd.Cancelled; break; }   // отмена или пауза, пока шла публикация
                lock (_gate) { if (_q.Pending == 0) { _active = false; break; } }
            }
            switch (end)
            {
                case UploadRunEnd.Finished:
                    var snap = _q.Snapshot();
                    var already = snap.Count(i => i.State == UploadState.Done && i.AlreadyThere);
                    var done = snap.Count(i => i.State == UploadState.Done);
                    var failed = snap.Count(i => i.State == UploadState.Failed);
                    Say($"Облако: готово. Выложено {done}" + (already > 0 ? $" (из них уже было в облаке: {already})" : "") +
                        (failed > 0 ? $", с ошибкой: {failed}" : "") + ".");
                    _q.ClearDone();   // сведения о выложенном остались в реестре
                    break;
                case UploadRunEnd.Paused:
                    Say($"Облако: пауза. {up.PauseReason} Осталось в очереди: {_q.Pending}.");
                    break;
                case UploadRunEnd.Cancelled:
                    if (!_cancelAll)   // при отмене сообщение уже сказал Cancel()
                        Say($"Облако: пауза, осталось {_q.Pending}. Нажмите «Продолжить» на странице «Облако».");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // отмена или пауза пришли во время публикации ссылок
            if (!_cancelAll)
                Say($"Облако: пауза, осталось {_q.Pending}. Нажмите «Продолжить» на странице «Облако».");
        }
        catch (Exception ex)
        {
            AppLog.Write("Облако: выкладка упала: " + ex);
            Say("Облако: сбой выкладки: " + ex.Message);
        }
        finally
        {
            bool again = false;
            lock (_gate)
            {
                if (ReferenceEquals(_cts, mine)) { _active = false; again = _restart && _q.Pending > 0; _restart = false; }
            }
            Changed?.Invoke();
            if (again) Start();   // за время паузы или завершения добавили кадры
        }
    }
}
