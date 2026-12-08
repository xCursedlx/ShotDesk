using System.IO.Compression;
using System.Text;
using ShotDesk.Core;
using Xunit;

namespace ShotDesk.Core.Tests;

public sealed class NotesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-notes-" + Guid.NewGuid().ToString("N")[..8]);
    DateTime _now = new(2026, 11, 18, 10, 0, 0);
    string Root => Path.Combine(_dir, "Notes");
    string BackupDir => Path.Combine(_dir, "Notes-backups");

    NoteStore Open() => new(Root, () => _now);
    static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void NotesSurviveRestart()
    {
        var s = Open();
        var f = s.CreateFolder("Брифинги");
        var n = s.CreateNote(f.Id, "Подготовка");
        s.SaveContent(n.Id, B("rich"), "Стол бронирования\nБодикамера");

        var s2 = Open();
        var n2 = s2.Get(n.Id)!;
        Assert.Equal("Подготовка", n2.Title);
        Assert.Equal(f.Id, n2.FolderId);
        Assert.Equal("rich", Encoding.UTF8.GetString(s2.ReadContent(n.Id)!));
        Assert.Equal("Стол бронирования", s2.Preview(n.Id));
        Assert.Single(s2.Folders);
    }

    [Fact]
    public void NewNoteGoesOnTopOfFolder()
    {
        var s = Open();
        var a = s.CreateNote(null, "A");
        _now = _now.AddMinutes(1);
        var b = s.CreateNote(null, "B");
        Assert.Equal(new[] { "B", "A" }, s.InFolder(null).Select(n => n.Title));
        s.MoveNote(a.Id, null, 0);
        Assert.Equal(new[] { "A", "B" }, s.InFolder(null).Select(n => n.Title));
        Assert.Equal(new[] { "A", "B" }, Open().InFolder(null).Select(n => n.Title));
    }

    [Fact]
    public void PinnedLeaveFolderListAndKeepOwnOrder()
    {
        var s = Open();
        var f = s.CreateFolder("Папка");
        var a = s.CreateNote(f.Id, "A");
        var b = s.CreateNote(f.Id, "B");
        s.SetPinned(a.Id, true);
        s.SetPinned(b.Id, true);
        Assert.Empty(s.InFolder(f.Id));
        Assert.Equal(new[] { "B", "A" }, s.Pinned.Select(n => n.Title));   // новая закреплённая сверху
        s.MovePinned(a.Id, 0);
        Assert.Equal(new[] { "A", "B" }, Open().Pinned.Select(n => n.Title));
        s.SetPinned(a.Id, false);
        Assert.Equal("A", s.InFolder(f.Id).Single().Title);
        Assert.Equal(f.Id, s.Get(a.Id)!.FolderId);
    }

    [Fact]
    public void FolderNamesAreUniqueAndCleaned()
    {
        var s = Open();
        var a = s.CreateFolder("Рация");
        var b = s.CreateFolder("рация");
        var c = s.CreateFolder("   ");
        Assert.Equal("рация (2)", b.Name);
        Assert.Equal("Новая папка", c.Name);
        s.RenameFolder(c.Id, "Рация");
        Assert.Equal("Рация (3)", s.GetFolder(c.Id)!.Name);
        s.RenameFolder(a.Id, "Рация");   // своё же имя — без суффикса
        Assert.Equal("Рация", s.GetFolder(a.Id)!.Name);
        Assert.Equal(NoteStore.MaxFolderName, s.CreateFolder(new string('x', 500)).Name.Length);
    }

    [Fact]
    public void FolderOrderAndCollapse()
    {
        var s = Open();
        var a = s.CreateFolder("A"); var b = s.CreateFolder("B"); var c = s.CreateFolder("C");
        s.MoveFolder(c.Id, 0);
        Assert.Equal(new[] { "C", "A", "B" }, s.Folders.Select(f => f.Name));
        var rev = s.Revision;
        s.SetFolderCollapsed(a.Id, true);
        Assert.Equal(rev, s.Revision);   // сворачивание — не изменение данных
        Assert.True(Open().GetFolder(a.Id)!.Collapsed);
    }

    [Fact]
    public void DeleteAndUndoNote()
    {
        var s = Open();
        var n = s.CreateNote(null, "Удалить");
        s.SaveContent(n.Id, B("x"), "текст");
        s.Delete(n.Id);
        Assert.Null(s.Get(n.Id));
        Assert.Single(s.TrashNotes);
        Assert.Empty(Open().All);
        s.Restore(n.Id);
        Assert.Equal("текст", Open().GetText(n.Id));
        Assert.Empty(s.TrashNotes);
    }

    [Fact]
    public void DeleteFolderTakesNotesAndRestoresTogether()
    {
        var s = Open();
        var f = s.CreateFolder("HAD");
        var a = s.CreateNote(f.Id, "A");
        var b = s.CreateNote(f.Id, "B");
        s.SetPinned(b.Id, true);
        var other = s.CreateNote(null, "Отдельно");
        s.Delete(other.Id);
        s.DeleteFolder(f.Id);
        Assert.Empty(s.Folders);
        Assert.Empty(s.All);
        s.RestoreFolder(f.Id);
        Assert.Equal(new[] { "A", "B" }, s.All.Select(n => n.Title).OrderBy(x => x));
        Assert.Single(s.TrashNotes);   // заметка, удалённая отдельно, не вернулась вместе с папкой
        Assert.True(s.Get(b.Id)!.Pinned);
    }

    [Fact]
    public void RestoredNoteWithoutFolderLandsInRoot()
    {
        var s = Open();
        var f = s.CreateFolder("Временная");
        var n = s.CreateNote(f.Id, "N");
        s.Delete(n.Id);
        s.DeleteFolder(f.Id);
        s.Restore(n.Id);
        Assert.Null(s.Get(n.Id)!.FolderId);
    }

    [Fact]
    public void TrashPurgedAfter30Days()
    {
        var s = Open();
        var n = s.CreateNote(null, "N");
        s.Delete(n.Id);
        _now = _now.AddDays(29);
        Assert.Equal(0, s.PurgeTrash());
        _now = _now.AddDays(2);
        Assert.Equal(1, s.PurgeTrash());
        Assert.Empty(Open().TrashNotes);
        Assert.False(Directory.Exists(Path.Combine(Root, "trash", n.Id)));
    }

    [Fact]
    public void SearchFindsTitleFirstWithSnippet()
    {
        var s = Open();
        var a = s.CreateNote(null, "Прочее");
        s.SaveContent(a.Id, B(""), "длинный текст до слова Бодикамера и после него");
        var b = s.CreateNote(null, "Бодикамера: проверка");
        var hits = s.Search("бодикамера");
        Assert.Equal(new[] { b.Id, a.Id }, hits.Select(h => h.Note.Id));
        Assert.Contains("Бодикамера", hits[1].Snippet);
        Assert.Empty(s.Search("  "));
    }

    [Fact]
    public void LostFoldersFileDoesNotLoseNotes()
    {
        var s = Open();
        var f = s.CreateFolder("Важное");
        var n = s.CreateNote(f.Id, "N");
        File.Delete(Path.Combine(Root, "folders.json"));
        File.Delete(Path.Combine(Root, "folders.json.bak"));
        var s2 = Open();
        Assert.Equal(f.Id, s2.Get(n.Id)!.FolderId);
        Assert.Equal("Восстановленная папка", s2.GetFolder(f.Id)!.Name);
    }

    [Fact]
    public void CorruptMetaKeepsNote()
    {
        var s = Open();
        var n = s.CreateNote(null, "N");
        s.SaveContent(n.Id, B("rich"), "текст");
        var meta = Path.Combine(Root, "items", n.Id, "meta.json");
        File.WriteAllText(meta, "{ битый");
        File.Delete(meta + ".bak");
        var s2 = Open();
        Assert.Equal("Восстановленная заметка", s2.Get(n.Id)!.Title);
        Assert.Equal("текст", s2.GetText(n.Id));
    }

    [Fact]
    public void ExportImportFolderRoundTrip()
    {
        var s = Open();
        var f = s.CreateFolder("Рация");
        var a = s.CreateNote(f.Id, "Позывные");
        s.SaveContent(a.Id, new byte[] { 1, 2, 3 }, "текст A");
        var b = s.CreateNote(f.Id, "Коды");
        s.SetPinned(b.Id, true);
        s.CreateNote(null, "Чужая");
        var file = Path.Combine(_dir, "export" + NoteStore.ExportExtension);
        Assert.Equal(2, s.ExportFolder(f.Id, file));

        var imported = s.ImportFolder(file);
        Assert.Equal("Рация (2)", imported.Name);
        var notes = s.InFolder(imported.Id);
        Assert.Equal(new[] { "Коды", "Позывные" }, notes.Select(n => n.Title));   // закреплённые первыми, закреп не переносится
        var copy = notes.Single(n => n.Title == "Позывные");
        Assert.NotEqual(a.Id, copy.Id);
        Assert.Equal(new byte[] { 1, 2, 3 }, s.ReadContent(copy.Id));
        Assert.Equal("текст A", s.GetText(copy.Id));
    }

    [Fact]
    public void ExportRootNotes()
    {
        var s = Open();
        s.CreateNote(null, "Без папки");
        var file = Path.Combine(_dir, "root.sdnotes");
        Assert.Equal(1, s.ExportFolder(null, file));
        Assert.Equal("Без папки", s.GetFolder(s.ImportFolder(file).Id)!.Name);
    }

    [Fact]
    public void ImportRejectsForeignFiles()
    {
        var s = Open();
        Directory.CreateDirectory(_dir);
        var junk = Path.Combine(_dir, "junk.sdnotes");
        File.WriteAllText(junk, "не архив");
        Assert.ThrowsAny<Exception>(() => s.ImportFolder(junk));

        var foreign = Path.Combine(_dir, "foreign.sdnotes");
        using (var zip = ZipFile.Open(foreign, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            w.Write("{\"Format\":\"другое\",\"Version\":1}");
        var e = Assert.Throws<InvalidDataException>(() => s.ImportFolder(foreign));
        Assert.Contains("не файл заметок", e.Message);

        var evil = Path.Combine(_dir, "evil.sdnotes");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry("manifest.json").Open()))
            w.Write("{\"Format\":\"shotdesk-notes\",\"Version\":1,\"Folder\":\"x\",\"Notes\":[{\"File\":\"../../x\"}]}");
        Assert.Throws<InvalidDataException>(() => s.ImportFolder(evil));
        Assert.Empty(s.Folders);   // при ошибке ничего не создано
    }

    [Fact]
    public void BackupOnlyWhenChanged()
    {
        var s = Open();
        var bk = new NoteBackups(s, BackupDir, () => _now);
        Assert.Null(bk.MakeIfChanged());   // пусто — копировать нечего
        var n = s.CreateNote(null, "N");
        Assert.NotNull(bk.MakeIfChanged("startup"));
        _now = _now.AddSeconds(1);
        Assert.Null(bk.MakeIfChanged());
        s.Rename(n.Id, "N2");
        _now = _now.AddMinutes(10);
        Assert.Null(bk.Tick());   // ещё не прошло 30 минут
        _now = _now.AddMinutes(25);
        Assert.NotNull(bk.Tick());
        Assert.Equal(2, bk.List().Count);
        Assert.Equal("startup", bk.List().Last().Reason);
    }

    [Fact]
    public void BackupRetentionKeeps20AndOnePerDay()
    {
        var s = Open();
        s.CreateNote(null, "N");
        var bk = new NoteBackups(s, BackupDir, () => _now);
        var start = _now;
        // 10 дней по 5 копий в день
        for (int d = 0; d < 10; d++)
            for (int i = 0; i < 5; i++)
            {
                _now = start.AddDays(d).AddHours(i);
                bk.Make();
            }
        var list = bk.List();
        // последние 20 (4 дня) + по одной за 6 более ранних дней
        Assert.Equal(26, list.Count);
        Assert.Equal(10, list.Select(b => b.Time.Date).Distinct().Count());

        _now = start.AddDays(30);
        bk.Make();
        Assert.Equal(20, bk.List().Count);   // дни старше 14 уходят, остаются последние 20
    }

    [Fact]
    public void RestoreFromBackupAndUndo()
    {
        var s = Open();
        var bk = new NoteBackups(s, BackupDir, () => _now);
        var n = s.CreateNote(null, "Старое");
        s.SaveContent(n.Id, B("v1"), "версия 1");
        var first = bk.Make();
        _now = _now.AddMinutes(1);
        s.SaveContent(n.Id, B("v2"), "версия 2");
        s.CreateNote(null, "Новая");

        bk.Restore(first);
        Assert.Single(s.All);
        Assert.Equal("версия 1", s.GetText(n.Id));
        Assert.Equal("v1", Encoding.UTF8.GetString(s.ReadContent(n.Id)!));
        var undo = bk.List().First(b => b.Reason == "beforerestore");
        bk.Restore(undo.Path);
        Assert.Equal(2, s.All.Count);
        Assert.Equal("версия 2", s.GetText(n.Id));
        Assert.DoesNotContain(Directory.GetDirectories(_dir), d => Path.GetFileName(d).StartsWith("Notes.", StringComparison.Ordinal));   // временные папки убраны
    }

    [Fact]
    public void RestoreRejectsEscapingPaths()
    {
        var s = Open();
        s.CreateNote(null, "N");
        var bk = new NoteBackups(s, BackupDir, () => _now);
        Directory.CreateDirectory(BackupDir);
        var evil = Path.Combine(BackupDir, "notes-20261118-100000-auto.zip");
        using (var zip = ZipFile.Open(evil, ZipArchiveMode.Create))
            zip.CreateEntry("../outside.txt");
        Assert.Throws<InvalidDataException>(() => bk.Restore(evil));
        Assert.Single(s.All);
    }

    [Fact]
    public void ChangedEventAndRevision()
    {
        var s = Open();
        int fired = 0;
        s.Changed += () => fired++;
        var n = s.CreateNote(null);
        s.Rename(n.Id, "x");
        s.Rename(n.Id, "x");   // то же имя — без изменения
        Assert.Equal(2, fired);
        Assert.Equal("Без названия", s.CreateNote(null).DisplayTitle);
    }

    [Fact]
    public void DiscardRemovesWithoutTrashAndHasContent()
    {
        var s = Open();
        var n = s.CreateNote(null);
        Assert.False(s.HasContent(n.Id));
        s.SaveContent(n.Id, B("x"), "");
        Assert.True(s.HasContent(n.Id));
        s.Discard(n.Id);
        Assert.Null(s.Get(n.Id));
        Assert.Empty(s.TrashNotes);
        Assert.False(Directory.Exists(Path.Combine(Root, "items", n.Id)));
    }
}
