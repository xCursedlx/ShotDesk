using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public sealed class NotesTransferVmTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-notesxfer-" + Guid.NewGuid().ToString("N")[..8]);
    DateTime _now = new(2026, 11, 19, 10, 0, 0);
    readonly NoteStore _store;
    readonly NotesVM _vm;

    public NotesTransferVmTests()
    {
        _store = new NoteStore(Path.Combine(_dir, "Notes"), () => _now);
        _vm = new NotesVM(_store, () => _now) { Backups = new NoteBackups(_store, Path.Combine(_dir, "Notes-backups"), () => _now) };
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void ExportImportRoundTripWithUndo()
    {
        var f = _vm.NewFolder("Рация");
        _store.CreateNote(f.Id, "Позывные");
        _store.CreateNote(f.Id, "Коды");
        var file = Path.Combine(_dir, _vm.ExportFileName(f.Id));
        Assert.EndsWith("Рация.sdnotes", file);
        var msg = _vm.ExportFolder(f.Id, file);
        Assert.Contains("2 заметки", msg);

        var imported = _vm.ImportFolder(file);
        Assert.NotNull(imported);
        Assert.Equal("Рация (2)", imported!.Name);
        Assert.Equal(2, imported.Notes.Count);
        Assert.True(_vm.HasUndo);
        Assert.Contains("Рация (2)", _vm.UndoText);
        _vm.UndoCommand.Execute(null);
        Assert.Single(_vm.Folders);
    }

    [Fact]
    public void ExportFileNameIsSafe()
    {
        var f = _vm.NewFolder("A/B:C");
        Assert.Equal("A_B_C.sdnotes", _vm.ExportFileName(f.Id));
        Assert.Equal("Заметки без папки.sdnotes", _vm.ExportFileName(null));
    }

    [Fact]
    public void BackupRowsAndRestoreUndo()
    {
        var n = _store.CreateNote(null, "Первая");
        Assert.Equal("Копия сделана", _vm.BackupNow());
        Assert.Single(_vm.BackupRows);
        var row = _vm.BackupRows[0];
        Assert.True(row.IsNewest);
        Assert.Equal("Сегодня", row.Day);
        Assert.Equal("10:00", row.Time);
        Assert.Equal("вручную", row.Reason);

        _now = _now.AddMinutes(5);
        _store.CreateNote(null, "Вторая");
        Assert.Equal(2, _store.All.Count);

        Assert.Null(_vm.RestoreBackup(row.Backup));
        Assert.Single(_store.All);
        Assert.True(_vm.HasUndo);
        Assert.Contains(_vm.BackupRows, r => r.Reason == "перед восстановлением");

        _now = _now.AddMinutes(1);
        _vm.UndoCommand.Execute(null);
        Assert.Equal(2, _store.All.Count);
    }

    [Fact]
    public void BackupLabels()
    {
        Assert.Equal("при запуске", NoteBackupRowVM.ReasonText("startup"));
        Assert.Equal("автоматически", NoteBackupRowVM.ReasonText("auto"));
        Assert.Equal("512 Б", NoteBackupRowVM.SizeText(512));
        Assert.Equal("3 КБ", NoteBackupRowVM.SizeText(3 * 1024 + 10));
        Assert.Equal("1,5 МБ", NoteBackupRowVM.SizeText(1536 * 1024));
    }
}
