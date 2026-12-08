using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

/// <summary>Ошибки, найденные при общей проверке заметок.</summary>
public sealed class NotesReviewTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-notesrev-" + Guid.NewGuid().ToString("N")[..8]);
    DateTime _now = new(2026, 11, 19, 10, 0, 0);
    readonly NoteStore _store;
    readonly NoteBackups _backups;
    readonly NotesVM _vm;

    public NotesReviewTests()
    {
        _store = new NoteStore(Path.Combine(_dir, "Notes"), () => _now);
        _backups = new NoteBackups(_store, Path.Combine(_dir, "Notes-backups"), () => _now);
        _vm = new NotesVM(_store, () => _now) { Backups = _backups };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void ManualBackupIsNotRepeatedByAuto()
    {
        _store.CreateNote(null, "A");
        _backups.Make("manual");
        _now = _now.AddHours(1);
        Assert.Null(_backups.MakeIfChanged());   // данные те же — вторая копия не нужна
        Assert.Single(_backups.List());
    }

    [Fact]
    public void DeletingFolderOfOpenNoteSavesTypedText()
    {
        var f = _vm.NewFolder("Папка");
        var n = _store.CreateNote(f.Id, "Заметка");
        _vm.Open(n.Id);
        _vm.EditorClosing += () => _vm.SaveContent(new byte[] { 1, 2, 3 }, "набранный текст");
        _vm.DeleteFolder(f.Id);
        Assert.False(_vm.IsEditorOpen);
        _vm.UndoCommand.Execute(null);
        Assert.Equal("набранный текст", _store.GetText(n.Id));
    }

    [Fact]
    public void FailedUndoDoesNotThrow()
    {
        var n = _store.CreateNote(null, "A");
        string? failed = null;
        _vm.UndoFailed += t => failed = t;
        _vm.Delete(n.Id);
        _store.PurgeTrash();
        _now = _now.AddDays(40);
        _store.PurgeTrash();   // корзину вычистили — вернуть нечего
        _vm.UndoCommand.Execute(null);
        Assert.NotNull(failed);
    }

    [Fact]
    public void NotAZipGivesRussianMessage()
    {
        var file = Path.Combine(_dir, "bad.sdnotes");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(file, "hello");
        var ex = Assert.Throws<InvalidDataException>(() => _store.ImportFolder(file));
        Assert.Contains("не файл заметок", ex.Message);
    }
}
