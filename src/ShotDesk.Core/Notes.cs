using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShotDesk.Core;

/// <summary>Папка заметок (один уровень, без вложенности).</summary>
public sealed class NoteFolder
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Order { get; set; }
    /// <summary>Свёрнута ли папка в списке (запоминается между запусками).</summary>
    public bool Collapsed { get; set; }
}

/// <summary>Сведения о заметке. Содержимое (форматированный текст с картинками) хранится отдельно, в content.bin.</summary>
public sealed class NoteMeta
{
    public string Id { get; set; } = "";
    /// <summary>null — заметка без папки.</summary>
    public string? FolderId { get; set; }
    public string Title { get; set; } = "";
    public bool Pinned { get; set; }
    /// <summary>Порядок внутри папки (меньше — выше).</summary>
    public int Order { get; set; }
    /// <summary>Порядок в разделе «Закреплённые».</summary>
    public int PinOrder { get; set; }
    public DateTime Created { get; set; }
    public DateTime Modified { get; set; }
    /// <summary>Формат содержимого: «xamlpkg» — FlowDocument WPF с картинками внутри.</summary>
    public string Format { get; set; } = NoteStore.ContentFormat;
    /// <summary>Когда удалена (только для корзины).</summary>
    public DateTime? DeletedAt { get; set; }
    /// <summary>Удалена вместе с папкой — восстановится вместе с ней.</summary>
    public string? DeletedWithFolder { get; set; }

    [JsonIgnore] public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "Без названия" : Title.Trim();
}

/// <summary>Результат поиска: заметка и кусок текста вокруг найденного.</summary>
public sealed record NoteHit(NoteMeta Note, string Snippet, bool InTitle);

sealed class NoteFoldersFile
{
    public int Version { get; set; } = 1;
    public List<NoteFolder> Folders { get; set; } = new();
    /// <summary>Удалённые папки (в корзине): восстанавливаются вместе со своими заметками.</summary>
    public List<NoteFolder> Trash { get; set; } = new();
    public Dictionary<string, DateTime> TrashDeletedAt { get; set; } = new();
}

/// <summary>
/// Хранилище заметок. Раскладка на диске (корень — %AppData%\ShotDesk\Notes):
/// <code>
/// folders.json            — папки и их порядок
/// items\&lt;id&gt;\meta.json    — заголовок, папка, закреп, порядок, даты
/// items\&lt;id&gt;\content.bin  — форматированный текст с картинками
/// items\&lt;id&gt;\text.txt     — простой текст (для поиска и превью)
/// trash\&lt;id&gt;\...          — удалённые заметки (30 дней)
/// </code>
/// Каждый файл пишется через временный с подменой. Порча одного файла задевает одну заметку,
/// а потеря folders.json — только названия папок (заметки находятся по своим meta.json).
/// </summary>
public sealed class NoteStore
{
    public const string ContentFormat = "xamlpkg";
    public static readonly TimeSpan TrashKeep = TimeSpan.FromDays(30);
    public const int MaxTitle = 200;
    public const int MaxFolderName = 80;

    readonly object _gate = new();
    readonly Func<DateTime> _now;
    readonly Dictionary<string, NoteMeta> _notes = new();
    readonly Dictionary<string, NoteMeta> _trash = new();
    readonly Dictionary<string, string> _text = new();
    NoteFoldersFile _folders = new();

    public string Root { get; }
    string ItemsDir => Path.Combine(Root, "items");
    string TrashDir => Path.Combine(Root, "trash");
    string FoldersPath => Path.Combine(Root, "folders.json");

    /// <summary>Растёт при каждом изменении: по нему видно, что пора делать резервную копию.</summary>
    public long Revision { get; private set; }
    public event Action? Changed;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public NoteStore(string root, Func<DateTime>? now = null)
    {
        Root = Path.GetFullPath(root);
        _now = now ?? (() => DateTime.Now);
        Load();
    }

    // ───────────── чтение ─────────────

    public IReadOnlyList<NoteFolder> Folders { get { lock (_gate) return _folders.Folders.OrderBy(f => f.Order).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); } }

    public IReadOnlyList<NoteMeta> Pinned { get { lock (_gate) return _notes.Values.Where(n => n.Pinned).OrderBy(n => n.PinOrder).ThenByDescending(n => n.Modified).ToList(); } }

    /// <summary>Незакреплённые заметки папки (null — без папки).</summary>
    public IReadOnlyList<NoteMeta> InFolder(string? folderId)
    {
        lock (_gate) return _notes.Values.Where(n => !n.Pinned && n.FolderId == folderId)
            .OrderBy(n => n.Order).ThenByDescending(n => n.Modified).ToList();
    }

    public IReadOnlyList<NoteMeta> All { get { lock (_gate) return _notes.Values.ToList(); } }
    public IReadOnlyList<NoteMeta> TrashNotes { get { lock (_gate) return _trash.Values.OrderByDescending(n => n.DeletedAt).ToList(); } }
    public IReadOnlyList<NoteFolder> TrashFolders { get { lock (_gate) return _folders.Trash.ToList(); } }

    public NoteMeta? Get(string id) { lock (_gate) return _notes.GetValueOrDefault(id); }
    public NoteFolder? GetFolder(string id) { lock (_gate) return _folders.Folders.FirstOrDefault(f => f.Id == id); }

    public string GetText(string id) { lock (_gate) return _text.GetValueOrDefault(id) ?? ""; }

    /// <summary>У заметки есть файл содержимого (если он есть, но не читается — заметку нельзя перезаписывать пустой).</summary>
    public bool HasContent(string id) => File.Exists(Path.Combine(ItemsDir, id, "content.bin"));

    /// <summary>Содержимое заметки или null, если его ещё нет (новая пустая заметка).</summary>
    public byte[]? ReadContent(string id)
    {
        var p = Path.Combine(ItemsDir, id, "content.bin");
        if (!File.Exists(p)) return null;
        try { return File.ReadAllBytes(p); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            AppLog.Write($"Заметки: не прочитано содержимое {id}: {e.Message}");
            return null;
        }
    }

    // ───────────── папки ─────────────

    public NoteFolder CreateFolder(string name)
    {
        lock (_gate)
        {
            var f = new NoteFolder
            {
                Id = NewId(),
                Name = UniqueFolderName(CleanName(name, MaxFolderName, "Новая папка")),
                Order = _folders.Folders.Count == 0 ? 0 : _folders.Folders.Max(x => x.Order) + 1,
            };
            _folders.Folders.Add(f);
            SaveFolders();
            return f;
        }
    }

    public void RenameFolder(string id, string name)
    {
        lock (_gate)
        {
            var f = _folders.Folders.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Папка не найдена");
            var clean = CleanName(name, MaxFolderName, f.Name);
            if (clean == f.Name) return;
            f.Name = UniqueFolderName(clean, id);
            SaveFolders();
        }
    }

    public void SetFolderCollapsed(string id, bool collapsed)
    {
        lock (_gate)
        {
            var f = _folders.Folders.FirstOrDefault(x => x.Id == id);
            if (f == null || f.Collapsed == collapsed) return;
            f.Collapsed = collapsed;
            SaveFolders(bump: false);   // свернуть папку — не изменение данных, копию из-за этого не делаем
        }
    }

    /// <summary>Ставит папку на место <paramref name="index"/> среди папок.</summary>
    public void MoveFolder(string id, int index)
    {
        lock (_gate)
        {
            var list = _folders.Folders.OrderBy(f => f.Order).ToList();
            var f = list.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Папка не найдена");
            list.Remove(f);
            list.Insert(Math.Clamp(index, 0, list.Count), f);
            for (int i = 0; i < list.Count; i++) list[i].Order = i;
            SaveFolders();
        }
    }

    /// <summary>Удаляет папку в корзину вместе со всеми её заметками (закреплёнными тоже).</summary>
    public void DeleteFolder(string id)
    {
        lock (_gate)
        {
            var f = _folders.Folders.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Папка не найдена");
            foreach (var n in _notes.Values.Where(n => n.FolderId == id).ToList()) TrashNote(n, withFolder: id);
            _folders.Folders.Remove(f);
            _folders.Trash.RemoveAll(x => x.Id == id);
            _folders.Trash.Add(f);
            _folders.TrashDeletedAt[id] = _now();
            SaveFolders();
        }
    }

    /// <summary>Возвращает папку из корзины с заметками, удалёнными вместе с ней.</summary>
    public void RestoreFolder(string id)
    {
        lock (_gate)
        {
            var f = _folders.Trash.FirstOrDefault(x => x.Id == id) ?? throw new KeyNotFoundException("Папки нет в корзине");
            _folders.Trash.Remove(f);
            _folders.TrashDeletedAt.Remove(id);
            f.Name = UniqueFolderName(f.Name, id);
            _folders.Folders.Add(f);
            foreach (var n in _trash.Values.Where(n => n.DeletedWithFolder == id).ToList()) UntrashNote(n);
            SaveFolders();
        }
    }

    // ───────────── заметки ─────────────

    /// <summary>Новая пустая заметка — первой в папке.</summary>
    public NoteMeta CreateNote(string? folderId, string title = "")
    {
        lock (_gate)
        {
            if (folderId != null && _folders.Folders.All(f => f.Id != folderId)) folderId = null;
            var siblings = _notes.Values.Where(n => !n.Pinned && n.FolderId == folderId).ToList();
            var now = _now();
            var n = new NoteMeta
            {
                Id = NewId(), FolderId = folderId, Title = CleanName(title, MaxTitle, ""),
                Order = siblings.Count == 0 ? 0 : siblings.Min(x => x.Order) - 1,
                Created = now, Modified = now,
            };
            _notes[n.Id] = n;
            _text[n.Id] = "";
            SaveMeta(n);
            return n;
        }
    }

    public void Rename(string id, string title)
    {
        lock (_gate)
        {
            var n = Need(id);
            var clean = CleanName(title, MaxTitle, "");
            if (clean == n.Title) return;
            n.Title = clean;
            n.Modified = _now();
            SaveMeta(n);
        }
    }

    /// <summary>Сохраняет содержимое (автосохранение). <paramref name="plainText"/> — тот же текст без форматирования.</summary>
    public void SaveContent(string id, byte[] content, string plainText)
    {
        lock (_gate)
        {
            var n = Need(id);
            var dir = Path.Combine(ItemsDir, id);
            SafeFile.WriteAllBytes(Path.Combine(dir, "content.bin"), content);
            SafeFile.WriteAllText(Path.Combine(dir, "text.txt"), plainText ?? "");
            _text[id] = plainText ?? "";
            n.Modified = _now();
            n.Format = ContentFormat;
            SaveMeta(n);
        }
    }

    public void SetPinned(string id, bool pinned)
    {
        lock (_gate)
        {
            var n = Need(id);
            if (n.Pinned == pinned) return;
            n.Pinned = pinned;
            if (pinned)
            {
                var pins = _notes.Values.Where(x => x.Pinned && x.Id != id).ToList();
                n.PinOrder = pins.Count == 0 ? 0 : pins.Min(x => x.PinOrder) - 1;   // новая закреплённая — сверху
            }
            else
            {
                var sib = _notes.Values.Where(x => !x.Pinned && x.FolderId == n.FolderId && x.Id != id).ToList();
                n.Order = sib.Count == 0 ? 0 : sib.Min(x => x.Order) - 1;
            }
            SaveMeta(n);
        }
    }

    /// <summary>Переносит заметку в папку (null — без папки) на место <paramref name="index"/>; -1 — в начало.</summary>
    public void MoveNote(string id, string? folderId, int index = -1)
    {
        lock (_gate)
        {
            var n = Need(id);
            if (folderId != null && _folders.Folders.All(f => f.Id != folderId)) throw new KeyNotFoundException("Папка не найдена");
            n.FolderId = folderId;
            if (n.Pinned) { SaveMeta(n); return; }   // закреплённая остаётся наверху, папка вступит в силу после открепления
            var list = _notes.Values.Where(x => !x.Pinned && x.FolderId == folderId && x.Id != id)
                .OrderBy(x => x.Order).ThenByDescending(x => x.Modified).ToList();
            list.Insert(index < 0 ? 0 : Math.Min(index, list.Count), n);
            Reorder(list, (x, i) => x.Order = i);
        }
    }

    /// <summary>Меняет порядок закреплённых: заметка встаёт на место <paramref name="index"/>.</summary>
    public void MovePinned(string id, int index)
    {
        lock (_gate)
        {
            var n = Need(id);
            if (!n.Pinned) return;
            var list = _notes.Values.Where(x => x.Pinned && x.Id != id).OrderBy(x => x.PinOrder).ThenByDescending(x => x.Modified).ToList();
            list.Insert(Math.Clamp(index, 0, list.Count), n);
            Reorder(list, (x, i) => x.PinOrder = i);
        }
    }

    /// <summary>Удаляет заметку в корзину (её можно сразу вернуть через <see cref="Restore"/>).</summary>
    public void Delete(string id)
    {
        lock (_gate) TrashNote(Need(id), withFolder: null);
    }

    /// <summary>Убирает пустую заметку насовсем, без корзины (новая заметка, в которую ничего не написали).</summary>
    public void Discard(string id)
    {
        lock (_gate)
        {
            if (!_notes.Remove(id)) return;
            _text.Remove(id);
            try { Directory.Delete(Path.Combine(ItemsDir, id), true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write($"Заметки: не удалена пустая {id}: {e.Message}"); }
            Bump();
        }
    }

    /// <summary>Возвращает заметку из корзины. Если её папки уже нет — она окажется без папки.</summary>
    public void Restore(string id)
    {
        lock (_gate)
        {
            var n = _trash.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Заметки нет в корзине");
            UntrashNote(n);
        }
    }

    /// <summary>Окончательно удаляет из корзины всё старше 30 дней.</summary>
    public int PurgeTrash()
    {
        lock (_gate)
        {
            var limit = _now() - TrashKeep;
            int count = 0;
            foreach (var n in _trash.Values.Where(n => (n.DeletedAt ?? DateTime.MinValue) < limit).ToList())
            {
                try { Directory.Delete(Path.Combine(TrashDir, n.Id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                _trash.Remove(n.Id);
                count++;
            }
            var oldFolders = _folders.Trash.Where(f => _folders.TrashDeletedAt.GetValueOrDefault(f.Id) < limit
                                                       && _trash.Values.All(n => n.DeletedWithFolder != f.Id)).ToList();
            foreach (var f in oldFolders) { _folders.Trash.Remove(f); _folders.TrashDeletedAt.Remove(f.Id); }
            if (oldFolders.Count > 0) SaveFolders(bump: false);
            return count;
        }
    }

    // ───────────── поиск ─────────────

    /// <summary>Ищет по заголовку и тексту без учёта регистра; совпадения в заголовке идут первыми.</summary>
    public IReadOnlyList<NoteHit> Search(string query, int max = 100)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) return Array.Empty<NoteHit>();
        var cmp = StringComparison.CurrentCultureIgnoreCase;
        var hits = new List<NoteHit>();
        lock (_gate)
        {
            foreach (var n in _notes.Values)
            {
                var text = _text.GetValueOrDefault(n.Id) ?? "";
                bool inTitle = n.Title.Contains(query, cmp);
                int at = text.IndexOf(query, cmp);
                if (!inTitle && at < 0) continue;
                hits.Add(new NoteHit(n, Snippet(text, at, query.Length), inTitle));
            }
        }
        return hits.OrderByDescending(h => h.InTitle).ThenByDescending(h => h.Note.Pinned).ThenByDescending(h => h.Note.Modified).Take(max).ToList();
    }

    /// <summary>Превью: первая непустая строка текста (до 120 знаков).</summary>
    public string Preview(string id)
    {
        var t = GetText(id);
        foreach (var line in t.Split('\n'))
        {
            var s = line.Trim();
            if (s.Length > 0) return s.Length > 120 ? s[..120] + "…" : s;
        }
        return "";
    }

    static string Snippet(string text, int at, int len)
    {
        if (at < 0) return FirstLine(text);
        int from = Math.Max(0, at - 30), to = Math.Min(text.Length, at + len + 60);
        var s = text[from..to].Replace('\r', ' ').Replace('\n', ' ').Trim();
        return (from > 0 ? "…" : "") + s + (to < text.Length ? "…" : "");
    }

    static string FirstLine(string text)
    {
        var s = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return s.Length > 90 ? s[..90] + "…" : s;
    }

    // ───────────── служебное ─────────────

    /// <summary>Отпечаток всех данных: если он не изменился, новая резервная копия не нужна.</summary>
    public string Fingerprint()
    {
        lock (_gate)
        {
            var sb = new StringBuilder();
            foreach (var f in _folders.Folders.OrderBy(f => f.Id, StringComparer.Ordinal)) sb.Append(f.Id).Append('|').Append(f.Name).Append('|').Append(f.Order).Append('\n');
            foreach (var n in _notes.Values.OrderBy(n => n.Id, StringComparer.Ordinal))
                sb.Append(n.Id).Append('|').Append(n.FolderId).Append('|').Append(n.Title).Append('|').Append(n.Pinned).Append('|')
                  .Append(n.Order).Append('|').Append(n.PinOrder).Append('|').Append(n.Modified.Ticks).Append('\n');
            sb.Append("trash:").Append(_trash.Count);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        }
    }

    public bool IsEmpty { get { lock (_gate) return _notes.Count == 0 && _folders.Folders.Count == 0; } }

    /// <summary>Перечитывает всё с диска (после восстановления из копии или импорта).</summary>
    public void Reload()
    {
        lock (_gate) Load();
        Bump();
    }

    void Load()
    {
        _notes.Clear(); _trash.Clear(); _text.Clear();
        Directory.CreateDirectory(ItemsDir);
        _folders = DataRecovery.Load(FoldersPath, t => JsonSerializer.Deserialize<NoteFoldersFile>(t, Json), "Папки заметок (folders.json)") ?? new NoteFoldersFile();
        _folders.Folders ??= new(); _folders.Trash ??= new(); _folders.TrashDeletedAt ??= new();
        _folders.Folders.RemoveAll(f => string.IsNullOrWhiteSpace(f.Id));
        foreach (var n in LoadDir(ItemsDir))
        {
            _notes[n.Id] = n;
            _text[n.Id] = ReadText(Path.Combine(ItemsDir, n.Id));
        }
        if (Directory.Exists(TrashDir)) foreach (var n in LoadDir(TrashDir)) _trash[n.Id] = n;

        // Заметка ссылается на папку, которой нет в folders.json (файл потерян или повреждён):
        // папку восстанавливаем под временным именем, чтобы заметки не рассыпались.
        bool fix = false;
        foreach (var fid in _notes.Values.Select(n => n.FolderId).Where(id => id != null).Distinct().ToList())
        {
            if (_folders.Folders.Any(f => f.Id == fid)) continue;
            var trashed = _folders.Trash.FirstOrDefault(f => f.Id == fid);
            if (trashed != null) { _folders.Trash.Remove(trashed); _folders.Folders.Add(trashed); }
            else _folders.Folders.Add(new NoteFolder { Id = fid!, Name = UniqueFolderName("Восстановленная папка"), Order = _folders.Folders.Count });
            fix = true;
        }
        if (fix) SaveFolders(bump: false);
    }

    IEnumerable<NoteMeta> LoadDir(string dir)
    {
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var id = Path.GetFileName(d);
            if (!IsValidId(id)) continue;
            var meta = DataRecovery.Load(Path.Combine(d, "meta.json"), t => JsonSerializer.Deserialize<NoteMeta>(t, Json), $"Заметка {id}");
            if (meta == null)
            {
                // meta.json потерян, но текст есть — заметку не теряем
                if (!File.Exists(Path.Combine(d, "content.bin")) && !File.Exists(Path.Combine(d, "text.txt"))) continue;
                var when = Directory.GetLastWriteTime(d);
                meta = new NoteMeta { Title = "Восстановленная заметка", Created = when, Modified = when };
            }
            meta.Id = id;
            meta.Title ??= "";
            yield return meta;
        }
    }

    static string ReadText(string dir)
    {
        var p = Path.Combine(dir, "text.txt");
        try { return File.Exists(p) ? File.ReadAllText(p) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    NoteMeta Need(string id) => _notes.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Заметка не найдена");

    void TrashNote(NoteMeta n, string? withFolder)
    {
        var from = Path.Combine(ItemsDir, n.Id);
        var to = Path.Combine(TrashDir, n.Id);
        Directory.CreateDirectory(TrashDir);
        if (Directory.Exists(to)) Directory.Delete(to, true);
        if (Directory.Exists(from)) Directory.Move(from, to);
        _notes.Remove(n.Id);
        _text.Remove(n.Id);
        n.DeletedAt = _now();
        n.DeletedWithFolder = withFolder;
        WriteMeta(to, n);
        _trash[n.Id] = n;
        Bump();
    }

    void UntrashNote(NoteMeta n)
    {
        var from = Path.Combine(TrashDir, n.Id);
        var to = Path.Combine(ItemsDir, n.Id);
        if (Directory.Exists(to)) Directory.Delete(to, true);
        if (Directory.Exists(from)) Directory.Move(from, to);
        _trash.Remove(n.Id);
        n.DeletedAt = null;
        n.DeletedWithFolder = null;
        if (n.FolderId != null && _folders.Folders.All(f => f.Id != n.FolderId)) n.FolderId = null;
        _notes[n.Id] = n;
        _text[n.Id] = ReadText(to);
        SaveMeta(n);
    }

    void Reorder(List<NoteMeta> list, Action<NoteMeta, int> set)
    {
        for (int i = 0; i < list.Count; i++) { set(list[i], i); WriteMeta(Path.Combine(ItemsDir, list[i].Id), list[i]); }
        Bump();
    }

    void SaveMeta(NoteMeta n) { WriteMeta(Path.Combine(ItemsDir, n.Id), n); Bump(); }

    static void WriteMeta(string dir, NoteMeta n) => SafeFile.WriteAllText(Path.Combine(dir, "meta.json"), JsonSerializer.Serialize(n, Json));

    void SaveFolders(bool bump = true)
    {
        SafeFile.WriteAllText(FoldersPath, JsonSerializer.Serialize(_folders, Json));
        if (bump) Bump();
    }

    void Bump()
    {
        Revision++;
        Changed?.Invoke();
    }

    string UniqueFolderName(string name, string? exceptId = null)
    {
        bool Taken(string s) => _folders.Folders.Any(f => f.Id != exceptId && string.Equals(f.Name, s, StringComparison.CurrentCultureIgnoreCase));
        if (!Taken(name)) return name;
        for (int i = 2; ; i++) if (!Taken($"{name} ({i})")) return $"{name} ({i})";
    }

    internal static string CleanName(string? s, int max, string fallback)
    {
        var t = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (t.Length == 0) return fallback;
        return t.Length > max ? t[..max].TrimEnd() : t;
    }

    internal static string NewId() => Guid.NewGuid().ToString("N")[..12];
    internal static bool IsValidId(string id) => id.Length is >= 6 and <= 40 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    // ───────────── импорт и экспорт папки ─────────────

    internal sealed class Manifest
    {
        public string Format { get; set; } = "";
        public int Version { get; set; }
        public string Folder { get; set; } = "";
        public DateTime Exported { get; set; }
        public List<ManifestNote> Notes { get; set; } = new();
    }

    internal sealed class ManifestNote
    {
        public string File { get; set; } = "";
        public string Title { get; set; } = "";
        public int Order { get; set; }
        public DateTime Created { get; set; }
        public DateTime Modified { get; set; }
        public string Format { get; set; } = ContentFormat;
    }

    public const string ExportFormat = "shotdesk-notes";
    public const string ExportExtension = ".sdnotes";
    const long MaxImportBytes = 512L * 1024 * 1024;
    const int MaxImportNotes = 5000;

    /// <summary>Сохраняет папку (null — заметки без папки) в один файл .sdnotes; закреплённые из этой папки тоже входят.</summary>
    public int ExportFolder(string? folderId, string targetFile)
    {
        List<NoteMeta> notes;
        string name;
        lock (_gate)
        {
            name = folderId == null ? "Без папки" : (GetFolder(folderId)?.Name ?? throw new KeyNotFoundException("Папка не найдена"));
            notes = _notes.Values.Where(n => n.FolderId == folderId).OrderBy(n => n.Pinned ? 0 : 1).ThenBy(n => n.Pinned ? n.PinOrder : n.Order).ToList();
        }
        var manifest = new Manifest { Format = ExportFormat, Version = 1, Folder = name, Exported = _now() };
        var tmp = targetFile + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                int i = 0;
                foreach (var n in notes)
                {
                    var key = $"n{++i:D4}";
                    manifest.Notes.Add(new ManifestNote { File = key, Title = n.Title, Order = i, Created = n.Created, Modified = n.Modified, Format = n.Format });
                    var content = ReadContent(n.Id);
                    if (content != null) Put(zip, key + "/content.bin", content);
                    Put(zip, key + "/text.txt", Encoding.UTF8.GetBytes(GetText(n.Id)));
                }
                Put(zip, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, Json));
            }
            if (File.Exists(targetFile)) File.Delete(targetFile);
            File.Move(tmp, targetFile);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
        return notes.Count;
    }

    static void Put(ZipArchive zip, string name, byte[] data)
    {
        using var s = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        s.Write(data);
    }

    /// <summary>
    /// Загружает папку из .sdnotes как новую папку (при совпадении имени — «Имя (2)»). Заметки получают новые id,
    /// закреп не переносится. Битый или чужой файл — <see cref="InvalidDataException"/> с понятным текстом.
    /// </summary>
    public NoteFolder ImportFolder(string sourceFile)
    {
        Manifest manifest;
        var payload = new List<(ManifestNote Note, byte[]? Content, string Text)>();
        try
        {
            ZipArchive zipOpen;
            try { zipOpen = ZipFile.OpenRead(sourceFile); }
            catch (InvalidDataException) { throw new InvalidDataException("Это не файл заметок ShotDesk или он повреждён."); }
            using var zip = zipOpen;
            if (zip.Entries.Count > MaxImportNotes * 3 + 1) throw new InvalidDataException("В файле слишком много записей.");
            long total = zip.Entries.Sum(e => e.Length);
            if (total > MaxImportBytes) throw new InvalidDataException("Файл слишком большой (больше 512 МБ после распаковки).");
            var m = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Это не файл заметок ShotDesk: нет manifest.json.");
            manifest = JsonSerializer.Deserialize<Manifest>(ReadEntry(m), Json) ?? throw new InvalidDataException("Пустой manifest.json.");
            if (manifest.Format != ExportFormat) throw new InvalidDataException("Это не файл заметок ShotDesk.");
            if (manifest.Version > 1) throw new InvalidDataException("Файл сделан более новой версией ShotDesk — обновите программу.");
            if (manifest.Notes.Count > MaxImportNotes) throw new InvalidDataException("В файле слишком много заметок.");
            foreach (var mn in manifest.Notes)
            {
                if (mn.File.Length is < 2 or > 20 || !mn.File.All(char.IsAsciiLetterOrDigit)) throw new InvalidDataException("Повреждённый список заметок в файле.");
                var c = zip.GetEntry(mn.File + "/content.bin");
                var t = zip.GetEntry(mn.File + "/text.txt");
                payload.Add((mn, c == null ? null : ReadEntry(c), t == null ? "" : Encoding.UTF8.GetString(ReadEntry(t))));
            }
        }
        catch (Exception e) when (e is JsonException or InvalidDataException)
        {
            throw e as InvalidDataException ?? new InvalidDataException("Файл заметок повреждён: " + e.Message);
        }

        lock (_gate)
        {
            var folder = CreateFolder(manifest.Folder);
            int order = 0;
            foreach (var (mn, content, text) in payload)
            {
                var n = new NoteMeta
                {
                    Id = NewId(), FolderId = folder.Id, Title = CleanName(mn.Title, MaxTitle, ""), Order = order++,
                    Created = mn.Created == default ? _now() : mn.Created, Modified = mn.Modified == default ? _now() : mn.Modified,
                    Format = string.IsNullOrEmpty(mn.Format) ? ContentFormat : mn.Format,
                };
                var dir = Path.Combine(ItemsDir, n.Id);
                if (content != null) SafeFile.WriteAllBytes(Path.Combine(dir, "content.bin"), content);
                SafeFile.WriteAllText(Path.Combine(dir, "text.txt"), text);
                WriteMeta(dir, n);
                _notes[n.Id] = n;
                _text[n.Id] = text;
            }
            Bump();
            return folder;
        }
    }

    static byte[] ReadEntry(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        long left = MaxImportBytes;
        int r;
        while ((r = s.Read(buf, 0, buf.Length)) > 0)
        {
            left -= r;
            if (left < 0) throw new InvalidDataException("Файл слишком большой.");
            ms.Write(buf, 0, r);
        }
        return ms.ToArray();
    }
}

/// <summary>Резервная копия заметок (одна точка восстановления).</summary>
public sealed record NoteBackup(string Path, DateTime Time, long Bytes, string Reason);

/// <summary>
/// Резервные копии заметок: zip всей папки Notes в Notes-backups. Делается при запуске и каждые 30 минут,
/// если что-то изменилось. Хранятся последние 20 копий и по одной (последней) за каждый из 14 дней.
/// </summary>
public sealed class NoteBackups
{
    public const int KeepLast = 20;
    public const int KeepDays = 14;
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    readonly NoteStore _store;
    readonly Func<DateTime> _now;
    readonly object _io = new();   // копия по таймеру идёт в фоне — не пересекаться с восстановлением и ручной копией
    public string Dir { get; }
    string StampPath => Path.Combine(Dir, "last.txt");

    public NoteBackups(NoteStore store, string dir, Func<DateTime>? now = null)
    {
        _store = store;
        Dir = Path.GetFullPath(dir);
        _now = now ?? (() => DateTime.Now);
    }

    public DateTime? LastTime => List().FirstOrDefault()?.Time;

    /// <summary>Делает копию, если данные изменились с прошлой копии. Вернёт путь или null, если копия не понадобилась.</summary>
    public string? MakeIfChanged(string reason = "auto")
    {
        lock (_io)
        {
            if (_store.IsEmpty && List().Count == 0) return null;
            if (ReadStamp() == _store.Fingerprint()) return null;
            return Make(reason);
        }
    }

    /// <summary>Срабатывает по таймеру: не чаще раза в 30 минут и только при изменениях.</summary>
    public string? Tick()
    {
        var last = LastTime;
        if (last != null && _now() - last.Value < Interval) return null;
        return MakeIfChanged();
    }

    /// <summary>Делает копию в любом случае.</summary>
    public string Make(string reason = "manual")
    {
        lock (_io) return MakeLocked(reason);
    }

    string MakeLocked(string reason)
    {
        var fp = _store.Fingerprint();   // до копирования: изменения во время копии попадут в следующую
        Directory.CreateDirectory(Dir);
        var t = _now();
        var name = $"notes-{t:yyyyMMdd-HHmmss}-{Safe(reason)}.zip";
        var path = Path.Combine(Dir, name);
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(Dir, $"notes-{t:yyyyMMdd-HHmmss}-{Safe(reason)}-{i}.zip");
        var tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(_store.Root, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(_store.Root, file).Replace('\\', '/');
                    if (rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || rel.Contains(".bad-", StringComparison.Ordinal)) continue;
                    try
                    {
                        using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        using var dst = zip.CreateEntry(rel, CompressionLevel.Fastest).Open();
                        src.CopyTo(dst);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write($"Копия заметок: пропущен {rel}: {e.Message}"); }
                }
            }
            File.Move(tmp, path);
        }
        catch { try { File.Delete(tmp); } catch { } throw; }
        WriteStamp(fp);   // и ручная копия считается: следующая автоматическая не повторит те же данные
        Prune();
        return path;
    }

    static string Safe(string s) => new string(s.Where(char.IsAsciiLetterOrDigit).Take(20).ToArray()) is { Length: > 0 } r ? r : "auto";

    /// <summary>Копии, новые первыми.</summary>
    public IReadOnlyList<NoteBackup> List()
    {
        if (!Directory.Exists(Dir)) return Array.Empty<NoteBackup>();
        var list = new List<NoteBackup>();
        foreach (var f in Directory.EnumerateFiles(Dir, "notes-*.zip"))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            var parts = name.Split('-');
            if (parts.Length < 3 || !DateTime.TryParseExact(parts[1] + parts[2], "yyyyMMddHHmmss", null, System.Globalization.DateTimeStyles.None, out var t)) continue;
            long len = 0;
            try { len = new FileInfo(f).Length; } catch { }
            list.Add(new NoteBackup(f, t, len, parts.Length > 3 ? parts[3] : "auto"));
        }
        return list.OrderByDescending(b => b.Time).ThenByDescending(b => b.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>Оставляет последние 20 копий и по одной за каждый из последних 14 дней.</summary>
    public int Prune()
    {
        var all = List();
        var keep = new HashSet<string>(all.Take(KeepLast).Select(b => b.Path));
        var today = _now().Date;
        foreach (var day in all.Where(b => b.Time.Date > today.AddDays(-KeepDays)).GroupBy(b => b.Time.Date))
            keep.Add(day.First().Path);
        int removed = 0;
        // недописанные копии (программу закрыли посреди упаковки) — убрать, чтобы не копились
        try
        {
            foreach (var tmp in Directory.EnumerateFiles(Dir, "notes-*.tmp"))
                if (File.GetLastWriteTime(tmp) < _now().AddHours(-1)) File.Delete(tmp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var b in all.Where(b => !keep.Contains(b.Path)))
        {
            try { File.Delete(b.Path); removed++; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    /// <summary>
    /// Восстанавливает заметки из копии. Перед этим текущее состояние сохраняется отдельной копией
    /// («before-restore»), так что восстановление тоже можно отменить.
    /// Вернёт путь этой копии (null, если заметок не было и копировать было нечего).
    /// </summary>
    public string? Restore(string backupPath)
    {
        lock (_io) return RestoreLocked(backupPath);
    }

    string? RestoreLocked(string backupPath)
    {
        // проверяем архив до того, как трогать текущие данные
        using (var check = ZipFile.OpenRead(backupPath))
        {
            foreach (var e in check.Entries)
            {
                var full = Path.GetFullPath(Path.Combine(_store.Root, e.FullName));
                if (!full.StartsWith(_store.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Копия повреждена: путь вне папки заметок.");
            }
        }
        var parent = Path.GetDirectoryName(_store.Root)!;
        var staging = Path.Combine(parent, "Notes.restore-" + Guid.NewGuid().ToString("N")[..8]);
        var old = Path.Combine(parent, "Notes.old-" + Guid.NewGuid().ToString("N")[..8]);
        // сначала распаковываем: копия «перед восстановлением» может вытеснить старый архив при чистке
        ZipFile.ExtractToDirectory(backupPath, staging);
        string? before = null;
        try { if (!_store.IsEmpty || _store.TrashNotes.Count > 0) before = MakeLocked("beforerestore"); }
        catch { try { Directory.Delete(staging, true); } catch { } throw; }
        try
        {
            if (Directory.Exists(_store.Root)) Directory.Move(_store.Root, old);
            Directory.Move(staging, _store.Root);
        }
        catch
        {
            // вернуть как было
            if (!Directory.Exists(_store.Root) && Directory.Exists(old)) Directory.Move(old, _store.Root);
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            throw;
        }
        try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        _store.Reload();
        WriteStamp(_store.Fingerprint());
        return before;
    }

    string? ReadStamp()
    {
        try { return File.Exists(StampPath) ? File.ReadAllText(StampPath).Trim() : null; } catch { return null; }
    }

    void WriteStamp(string fp)
    {
        try { SafeFile.WriteAllText(StampPath, fp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
