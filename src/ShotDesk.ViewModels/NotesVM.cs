using System.Collections.ObjectModel;
using System.Globalization;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Подпись времени изменения заметки: «14:20», «вчера», «12 нояб.», «12.11.2025».</summary>
public static class NoteTime
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Format(DateTime t, DateTime now)
    {
        if (t.Date == now.Date) return t.ToString("HH:mm", Ru);
        if (t.Date == now.Date.AddDays(-1)) return "вчера";
        if (t.Year == now.Year) return t.ToString("d MMM", Ru).TrimEnd('.') + ".";
        return t.ToString("dd.MM.yyyy", Ru);
    }
}

/// <summary>Строка заметки в списке.</summary>
public sealed class NoteRowVM : ObservableObject
{
    public string Id { get; }
    public NoteRowVM(string id) { Id = id; }

    string _title = "", _preview = "", _time = "";
    bool _pinned, _isCurrent;
    string? _folderId;

    public string Title { get => _title; set => Set(ref _title, value); }
    public string Preview { get => _preview; set { if (Set(ref _preview, value)) Raise(nameof(HasPreview)); } }
    public bool HasPreview => _preview.Length > 0;
    public string Time { get => _time; set => Set(ref _time, value); }
    public bool Pinned { get => _pinned; set => Set(ref _pinned, value); }
    public string? FolderId { get => _folderId; set => Set(ref _folderId, value); }
    /// <summary>Открыта в редакторе (подсвечивается в списке).</summary>
    public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
}

/// <summary>Папка в списке со своими заметками.</summary>
public sealed class NoteFolderVM : ObservableObject
{
    public string Id { get; }
    public NoteFolderVM(string id) { Id = id; }
    public ObservableCollection<NoteRowVM> Notes { get; } = new();

    string _name = "", _editName = "";
    bool _collapsed, _isEditing;

    public string Name { get => _name; set => Set(ref _name, value); }
    public bool Collapsed { get => _collapsed; set { if (Set(ref _collapsed, value)) Raise(nameof(Expanded)); } }
    public bool Expanded => !_collapsed;
    public int Count => Notes.Count;
    public string CountText => Notes.Count == 0 ? "пусто" : Notes.Count.ToString(CultureInfo.InvariantCulture);
    internal void RaiseCount() { Raise(nameof(Count)); Raise(nameof(CountText)); }

    /// <summary>Название редактируется прямо в списке.</summary>
    public bool IsEditing { get => _isEditing; set => Set(ref _isEditing, value); }
    public string EditName { get => _editName; set => Set(ref _editName, value); }
}

/// <summary>Найденная заметка.</summary>
public sealed record NoteHitVM(NoteRowVM Row, string Snippet);

/// <summary>Куда можно перенести заметку (пункт меню «Переместить в папку»).</summary>
public sealed record NoteMoveTarget(string? FolderId, string Name);

/// <summary>
/// Окно заметок: список (закреплённые, папки, без папки), поиск, открытая заметка, отмена удаления.
/// Содержимое заметки (FlowDocument) живёт во View — сюда приходят только готовые байты и простой текст.
/// </summary>
public sealed partial class NotesVM : ObservableObject
{
    readonly NoteStore _store;
    readonly Func<DateTime> _now;
    readonly Dictionary<string, NoteRowVM> _rows = new();
    readonly Dictionary<string, NoteFolderVM> _folders = new();

    public NoteStore Store => _store;
    public ObservableCollection<NoteRowVM> PinnedRows { get; } = new();
    public ObservableCollection<NoteFolderVM> Folders { get; } = new();
    public ObservableCollection<NoteRowVM> LooseRows { get; } = new();
    public ObservableCollection<NoteHitVM> Hits { get; } = new();

    public NotesVM(NoteStore store, Func<DateTime>? now = null)
    {
        _store = store;
        _now = now ?? (() => DateTime.Now);
        _store.Changed += Refresh;

        NewNoteCommand = new RelayCommand(() => NewNote(null));
        NewNoteInFolderCommand = new RelayCommand<NoteFolderVM>(f => NewNote(f?.Id));
        NewFolderCommand = new RelayCommand(NewFolder);
        OpenCommand = new RelayCommand<NoteRowVM>(r => { if (r != null) Open(r.Id); });
        OpenHitCommand = new RelayCommand<NoteHitVM>(h => { if (h != null) Open(h.Row.Id); });
        BackCommand = new RelayCommand(() => CloseEditor());
        TogglePinCommand = new RelayCommand<NoteRowVM>(r => { if (r != null) TogglePin(r.Id); });
        TogglePinCurrentCommand = new RelayCommand(() => { if (Current != null) TogglePin(Current.Id); }, () => Current != null);
        DeleteCommand = new RelayCommand<NoteRowVM>(r => { if (r != null) Delete(r.Id); });
        DeleteCurrentCommand = new RelayCommand(() => { if (Current != null) Delete(Current.Id); }, () => Current != null);
        ToggleFolderCommand = new RelayCommand<NoteFolderVM>(f => { if (f != null) SetCollapsed(f, !f.Collapsed); });
        RenameFolderCommand = new RelayCommand<NoteFolderVM>(f => { if (f != null) BeginRename(f); });
        DeleteFolderCommand = new RelayCommand<NoteFolderVM>(f => { if (f != null) DeleteFolder(f.Id); });
        UndoCommand = new RelayCommand(Undo, () => _undo != null);
        ClearSearchCommand = new RelayCommand(() => Query = "");
        Refresh();
    }

    public RelayCommand NewNoteCommand { get; }
    public RelayCommand<NoteFolderVM> NewNoteInFolderCommand { get; }
    public RelayCommand NewFolderCommand { get; }
    public RelayCommand<NoteRowVM> OpenCommand { get; }
    public RelayCommand<NoteHitVM> OpenHitCommand { get; }
    public RelayCommand BackCommand { get; }
    public RelayCommand<NoteRowVM> TogglePinCommand { get; }
    public RelayCommand TogglePinCurrentCommand { get; }
    public RelayCommand<NoteRowVM> DeleteCommand { get; }
    public RelayCommand DeleteCurrentCommand { get; }
    public RelayCommand<NoteFolderVM> ToggleFolderCommand { get; }
    public RelayCommand<NoteFolderVM> RenameFolderCommand { get; }
    public RelayCommand<NoteFolderVM> DeleteFolderCommand { get; }
    public RelayCommand UndoCommand { get; }
    public RelayCommand ClearSearchCommand { get; }

    // ───────────── список ─────────────

    public bool HasPinned => PinnedRows.Count > 0;
    public bool HasFolders => Folders.Count > 0;
    public bool HasLoose => LooseRows.Count > 0;
    /// <summary>Заголовок «Без папки» нужен, только когда есть и папки, и заметки вне их.</summary>
    public bool ShowLooseHeader => HasFolders && HasLoose;
    public bool IsEmpty => !HasPinned && !HasFolders && !HasLoose;

    /// <summary>Перечитывает список из хранилища, сохраняя объекты строк (иначе анимации и выделение сбрасывались бы).</summary>
    public void Refresh()
    {
        var now = _now();
        var alive = new HashSet<string>();
        NoteRowVM Row(NoteMeta n)
        {
            alive.Add(n.Id);
            if (!_rows.TryGetValue(n.Id, out var r)) _rows[n.Id] = r = new NoteRowVM(n.Id);
            r.Title = n.DisplayTitle;
            r.Preview = _store.Preview(n.Id);
            r.Time = NoteTime.Format(n.Modified, now);
            r.Pinned = n.Pinned;
            r.FolderId = n.FolderId;
            r.IsCurrent = Current?.Id == n.Id;
            return r;
        }

        Sync(PinnedRows, _store.Pinned.Select(Row).ToList());
        Sync(LooseRows, _store.InFolder(null).Select(Row).ToList());

        var folders = new List<NoteFolderVM>();
        foreach (var f in _store.Folders)
        {
            if (!_folders.TryGetValue(f.Id, out var fv)) _folders[f.Id] = fv = new NoteFolderVM(f.Id);
            fv.Name = f.Name;
            fv.Collapsed = f.Collapsed;
            Sync(fv.Notes, _store.InFolder(f.Id).Select(Row).ToList());
            fv.RaiseCount();
            folders.Add(fv);
        }
        Sync(Folders, folders);
        foreach (var gone in _folders.Keys.Except(folders.Select(f => f.Id)).ToList()) _folders.Remove(gone);
        foreach (var gone in _rows.Keys.Where(id => !alive.Contains(id)).ToList()) _rows.Remove(gone);

        if (Current != null && !alive.Contains(Current.Id)) SetCurrent(null);
        if (IsSearching) RunSearch();
        Raise(nameof(HasPinned)); Raise(nameof(HasFolders)); Raise(nameof(HasLoose));
        Raise(nameof(ShowLooseHeader)); Raise(nameof(IsEmpty)); Raise(nameof(MoveTargets));
    }

    /// <summary>Приводит коллекцию к нужному порядку минимальными изменениями (вставка, удаление, перестановка).</summary>
    static void Sync<T>(ObservableCollection<T> col, IReadOnlyList<T> want) where T : class
    {
        var keep = new HashSet<T>(want);
        for (int i = col.Count - 1; i >= 0; i--) if (!keep.Contains(col[i])) col.RemoveAt(i);
        for (int i = 0; i < want.Count; i++)
        {
            var at = col.IndexOf(want[i]);
            if (at == i) continue;
            if (at < 0) col.Insert(i, want[i]);
            else col.Move(at, i);
        }
    }

    public IReadOnlyList<NoteMoveTarget> MoveTargets =>
        new[] { new NoteMoveTarget(null, "Без папки") }.Concat(_store.Folders.Select(f => new NoteMoveTarget(f.Id, f.Name))).ToList();

    public void MoveTo(string noteId, string? folderId)
    {
        var n = _store.Get(noteId);
        if (n == null || n.FolderId == folderId) return;
        _store.MoveNote(noteId, folderId);
        if (n.FolderId != null && _folders.TryGetValue(n.FolderId, out var f) && f.Collapsed) SetCollapsed(f, false);   // пусть будет видно, куда ушла
    }

    // ───────────── перетаскивание ─────────────

    /// <summary>
    /// Заметку бросили на строку другой заметки: встаёт перед ней (или после, <paramref name="after"/>) в том же списке.
    /// Попала в «Закреплённые» — закрепляется; в папку или «Без папки» — открепляется и переезжает туда.
    /// </summary>
    public void DropOnRow(string draggedId, string targetId, bool after)
    {
        if (draggedId == targetId) return;
        var target = _store.Get(targetId);
        if (target == null || _store.Get(draggedId) == null) return;
        var list = target.Pinned ? _store.Pinned : _store.InFolder(target.FolderId);
        var ids = list.Select(n => n.Id).Where(id => id != draggedId).ToList();   // место считаем в списке без перетаскиваемой
        int index = ids.IndexOf(targetId) + (after ? 1 : 0);
        Place(draggedId, target.Pinned, target.FolderId, index);
    }

    /// <summary>Заметку бросили на заголовок папки: встаёт первой в папке, папка раскрывается.</summary>
    public void DropOnFolder(string draggedId, string? folderId) => Place(draggedId, false, folderId, 0);

    /// <summary>Бросили на пустое место списка: в конец «Без папки».</summary>
    public void DropAtEnd(string draggedId) => Place(draggedId, false, null, int.MaxValue);

    void Place(string id, bool pinned, string? folderId, int index)
    {
        var n = _store.Get(id);
        if (n == null) return;
        if (folderId != null && _store.GetFolder(folderId) == null) return;
        if (pinned)
        {
            if (!n.Pinned) _store.SetPinned(id, true);
            _store.MovePinned(id, index);
        }
        else
        {
            if (n.Pinned) _store.SetPinned(id, false);
            _store.MoveNote(id, folderId, index);
            if (folderId != null && _folders.TryGetValue(folderId, out var f) && f.Collapsed) SetCollapsed(f, false);
        }
        Raise(nameof(CurrentPinned)); Raise(nameof(CurrentInfo));
    }

    // ───────────── поиск ─────────────

    string _query = "";
    public string Query
    {
        get => _query;
        set
        {
            if (!Set(ref _query, value ?? "")) return;
            Raise(nameof(IsSearching));
            RunSearch();
        }
    }
    public bool IsSearching => _query.Trim().Length > 0;
    public bool NothingFound => IsSearching && Hits.Count == 0;

    void RunSearch()
    {
        Hits.Clear();
        if (IsSearching)
            foreach (var h in _store.Search(_query))
                if (_rows.TryGetValue(h.Note.Id, out var r)) Hits.Add(new NoteHitVM(r, h.Snippet.Length > 0 ? h.Snippet : r.Preview));
        Raise(nameof(NothingFound));
    }

    // ───────────── папки ─────────────

    public NoteFolderVM NewFolder(string name)
    {
        var f = _store.CreateFolder(name);
        return _folders[f.Id];
    }

    void NewFolder()
    {
        if (IsSearching) Query = "";   // иначе папка создалась бы за результатами поиска, и поле имени было бы не видно
        var f = NewFolder("Новая папка");
        BeginRename(f);
    }

    /// <summary>Папка, которой сейчас вводят имя (или null).</summary>
    public NoteFolderVM? EditingFolder => Folders.FirstOrDefault(f => f.IsEditing);

    public void BeginRename(NoteFolderVM f)
    {
        foreach (var other in Folders) other.IsEditing = false;
        f.EditName = f.Name;
        f.IsEditing = true;
    }

    /// <summary>Конец переименования: Enter или уход фокуса — сохранить, Esc — отменить.</summary>
    public void EndRename(NoteFolderVM f, bool commit)
    {
        if (!f.IsEditing) return;
        f.IsEditing = false;
        if (commit && _store.GetFolder(f.Id) != null) _store.RenameFolder(f.Id, f.EditName);
    }

    public void SetCollapsed(NoteFolderVM f, bool collapsed)
    {
        f.Collapsed = collapsed;
        _store.SetFolderCollapsed(f.Id, collapsed);
    }

    public void DeleteFolder(string id)
    {
        var f = _store.GetFolder(id);
        if (f == null) return;
        int count = _store.All.Count(n => n.FolderId == id);
        // открытая заметка из этой папки: сначала сохранить набранное, иначе последние секунды текста пропали бы
        if (_current != null && _store.Get(_current.Id)?.FolderId == id) CloseEditor();
        _store.DeleteFolder(id);
        ShowUndo(count == 0 ? $"Папка «{f.Name}» удалена" : $"Папка «{f.Name}» удалена ({count} {Plural(count)})", () => _store.RestoreFolder(id));
    }

    static string Plural(int n) => (n % 10, n % 100) switch
    {
        (1, not 11) => "заметка",
        (2 or 3 or 4, < 12 or > 14) => "заметки",
        _ => "заметок",
    };

    // ───────────── заметки ─────────────

    public NoteMeta NewNote(string? folderId)
    {
        if (IsSearching) Query = "";
        if (folderId != null && _folders.TryGetValue(folderId, out var f) && f.Collapsed) SetCollapsed(f, false);
        var n = _store.CreateNote(folderId);
        Open(n.Id);
        IsNewNote = true;
        return n;
    }

    public void TogglePin(string id)
    {
        var n = _store.Get(id);
        if (n != null) _store.SetPinned(id, !n.Pinned);
        Raise(nameof(CurrentPinned));
    }

    public void Delete(string id)
    {
        var n = _store.Get(id);
        if (n == null) return;
        bool wasOpen = Current?.Id == id;
        if (wasOpen) { EditorClosing?.Invoke(); SetCurrent(null); }
        _store.Delete(id);
        ShowUndo($"Заметка «{n.DisplayTitle}» удалена", () => _store.Restore(id));
    }

    // ───────────── открытая заметка ─────────────

    NoteRowVM? _current;
    string _editorTitle = "";
    bool _titleDirty;

    public NoteRowVM? Current => _current;
    public bool IsEditorOpen => _current != null;
    /// <summary>Только что созданная — при выходе без текста удаляется насовсем.</summary>
    public bool IsNewNote { get; private set; }
    public bool CurrentPinned => _current != null && (_store.Get(_current.Id)?.Pinned ?? false);
    public string CurrentInfo => _current == null || _store.Get(_current.Id) is not { } n ? ""
        : "Изменено " + NoteTime.Format(n.Modified, _now()) + (n.FolderId != null && _store.GetFolder(n.FolderId) is { } f ? " · " + f.Name : "");

    /// <summary>Открывается заметка: View загружает её содержимое.</summary>
    public event Action<NoteMeta>? EditorOpening;
    /// <summary>Заметка закрывается: View сохраняет несохранённое (вызывает <see cref="SaveContent"/>).</summary>
    public event Action? EditorClosing;
    /// <summary>Содержимое сохранено (для короткой отметки «Сохранено»).</summary>
    public event Action? Saved;

    public string EditorTitle
    {
        get => _editorTitle;
        set { if (Set(ref _editorTitle, value ?? "")) _titleDirty = true; }
    }

    public void Open(string id)
    {
        var n = _store.Get(id);
        if (n == null) return;
        if (_current?.Id == id) return;
        if (_current != null) CloseEditor();
        if (!_rows.TryGetValue(id, out _)) Refresh();
        SetCurrent(_rows.GetValueOrDefault(id));
        IsNewNote = false;
        _editorTitle = n.Title;
        _titleDirty = false;
        Raise(nameof(EditorTitle));
        EditorOpening?.Invoke(n);
    }

    /// <summary>Закрыть редактор (кнопка «назад», Esc). <paramref name="contentEmpty"/> — в тексте ничего нет (сообщает View).</summary>
    public void CloseEditor(bool? contentEmpty = null)
    {
        if (_current == null) return;
        var id = _current.Id;
        EditorClosing?.Invoke();
        FlushTitle();
        bool empty = contentEmpty ?? (_store.GetText(id).Trim().Length == 0 && _store.ReadContent(id) == null);
        var n = _store.Get(id);
        SetCurrent(null);
        if (n != null && empty && string.IsNullOrWhiteSpace(n.Title) && IsNewNote) _store.Discard(id);
        IsNewNote = false;
    }

    public void FlushTitle()
    {
        if (!_titleDirty || _current == null) return;
        _titleDirty = false;
        if (_store.Get(_current.Id) != null) _store.Rename(_current.Id, _editorTitle);
    }

    /// <summary>Автосохранение содержимого открытой заметки.</summary>
    public void SaveContent(byte[] content, string plainText)
    {
        if (_current == null || _store.Get(_current.Id) == null) return;
        _store.SaveContent(_current.Id, content, plainText);
        if (plainText.Trim().Length > 0) IsNewNote = false;
        Raise(nameof(CurrentInfo));
        Saved?.Invoke();
    }

    void SetCurrent(NoteRowVM? r)
    {
        if (_current != null) _current.IsCurrent = false;
        _current = r;
        if (r != null) r.IsCurrent = true;
        Raise(nameof(Current)); Raise(nameof(IsEditorOpen)); Raise(nameof(CurrentPinned)); Raise(nameof(CurrentInfo));
        TogglePinCurrentCommand.RaiseCanExecuteChanged();
        DeleteCurrentCommand.RaiseCanExecuteChanged();
    }

    // ───────────── отмена удаления ─────────────

    Action? _undo;
    string _undoText = "";
    int _undoToken;

    public string UndoText => _undoText;
    public bool HasUndo => _undo != null;
    /// <summary>Меняется при каждом новом сообщении: по нему View перезапускает 5-секундный таймер.</summary>
    public int UndoToken => _undoToken;

    void ShowUndo(string text, Action undo)
    {
        _undo = undo;
        _undoText = text;
        _undoToken++;
        Raise(nameof(UndoText)); Raise(nameof(HasUndo)); Raise(nameof(UndoToken));
        UndoCommand.RaiseCanExecuteChanged();
    }

    void Undo()
    {
        var a = _undo;
        HideUndo(_undoToken);
        try { a?.Invoke(); }
        catch (Exception e) when (e is KeyNotFoundException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // вернуть уже нечего (например, заметки тем временем восстановили из копии) — сообщаем, а не падаем
            AppLog.Write("Заметки: отмена не удалась: " + e.Message);
            UndoFailed?.Invoke("Отменить не получилось: " + e.Message);
        }
    }

    /// <summary>Отмена не удалась — View показывает короткое сообщение.</summary>
    public event Action<string>? UndoFailed;

    /// <summary>Таймер вышел: сообщение прячется, если за это время не появилось новое.</summary>
    public void HideUndo(int token)
    {
        if (token != _undoToken || _undo == null) return;
        _undo = null;
        Raise(nameof(HasUndo));
        UndoCommand.RaiseCanExecuteChanged();
    }
}
