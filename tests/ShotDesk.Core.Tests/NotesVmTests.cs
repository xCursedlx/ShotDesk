using System.Text;
using ShotDesk.Core;
using ShotDesk.ViewModels;
using Xunit;

namespace ShotDesk.Core.Tests;

public sealed class NotesVmTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-notesvm-" + Guid.NewGuid().ToString("N")[..8]);
    DateTime _now = new(2026, 11, 18, 14, 20, 0);
    NoteStore _store;
    NotesVM _vm;

    public NotesVmTests()
    {
        _store = new NoteStore(Path.Combine(_dir, "Notes"), () => _now);
        _vm = new NotesVM(_store, () => _now);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void NoteTimeLabels()
    {
        var now = new DateTime(2026, 11, 18, 14, 0, 0);
        Assert.Equal("09:05", NoteTime.Format(new DateTime(2026, 11, 18, 9, 5, 0), now));
        Assert.Equal("вчера", NoteTime.Format(new DateTime(2026, 11, 17, 23, 0, 0), now));
        Assert.StartsWith("3 ", NoteTime.Format(new DateTime(2026, 3, 3), now));
        Assert.Equal("03.03.2025", NoteTime.Format(new DateTime(2025, 3, 3), now));
    }

    [Fact]
    public void ListSectionsFollowStore()
    {
        Assert.True(_vm.IsEmpty);
        var f = _vm.NewFolder("Рация");
        _store.CreateNote(f.Id, "В папке");
        var loose = _store.CreateNote(null, "Отдельно");
        _store.SetPinned(loose.Id, true);
        Assert.False(_vm.IsEmpty);
        Assert.Equal("Отдельно", _vm.PinnedRows.Single().Title);
        Assert.Equal("В папке", _vm.Folders.Single().Notes.Single().Title);
        Assert.Equal("1", _vm.Folders.Single().CountText);
        Assert.False(_vm.HasLoose);
        Assert.False(_vm.ShowLooseHeader);
        _store.CreateNote(null, "Ещё");
        Assert.True(_vm.ShowLooseHeader);
    }

    [Fact]
    public void RowObjectsAreKeptBetweenRefreshes()
    {
        var n = _store.CreateNote(null, "A");
        var row = _vm.LooseRows.Single();
        _store.Rename(n.Id, "B");
        Assert.Same(row, _vm.LooseRows.Single());
        Assert.Equal("B", row.Title);
    }

    [Fact]
    public void NewEmptyNoteIsDiscardedOnBack()
    {
        var n = _vm.NewNote(null);
        Assert.True(_vm.IsEditorOpen);
        Assert.True(_vm.IsNewNote);
        _vm.CloseEditor(contentEmpty: true);
        Assert.False(_vm.IsEditorOpen);
        Assert.Null(_store.Get(n.Id));
        Assert.Empty(_store.TrashNotes);   // пустая уходит насовсем, не в корзину
    }

    [Fact]
    public void NoteWithTextOrTitleIsKept()
    {
        var n = _vm.NewNote(null);
        _vm.SaveContent(Encoding.UTF8.GetBytes("x"), "текст");
        _vm.CloseEditor(contentEmpty: false);
        Assert.NotNull(_store.Get(n.Id));

        var t = _vm.NewNote(null);
        _vm.EditorTitle = "Только заголовок";
        _vm.CloseEditor(contentEmpty: true);
        Assert.Equal("Только заголовок", _store.Get(t.Id)!.Title);
    }

    [Fact]
    public void ExistingEmptyNoteIsNotDiscarded()
    {
        var n = _store.CreateNote(null, "");
        _vm.Open(n.Id);
        _vm.CloseEditor(contentEmpty: true);
        Assert.NotNull(_store.Get(n.Id));
    }

    [Fact]
    public void OpeningAnotherNoteSavesThePrevious()
    {
        var a = _store.CreateNote(null, "A");
        var b = _store.CreateNote(null, "B");
        int closing = 0;
        NoteMeta? opened = null;
        _vm.EditorClosing += () => closing++;
        _vm.EditorOpening += n => opened = n;
        _vm.Open(a.Id);
        _vm.EditorTitle = "A2";
        _vm.Open(b.Id);
        Assert.Equal(1, closing);
        Assert.Equal("A2", _store.Get(a.Id)!.Title);
        Assert.Equal(b.Id, opened!.Id);
        Assert.True(_vm.Current!.IsCurrent);
        Assert.False(_vm.LooseRows.First(r => r.Id == a.Id).IsCurrent);
    }

    [Fact]
    public void DeleteShowsUndoAndRestores()
    {
        var n = _store.CreateNote(null, "Удаляемая");
        _vm.Open(n.Id);
        _vm.DeleteCurrentCommand.Execute(null);
        Assert.False(_vm.IsEditorOpen);
        Assert.True(_vm.HasUndo);
        Assert.Contains("Удаляемая", _vm.UndoText);
        _vm.UndoCommand.Execute(null);
        Assert.False(_vm.HasUndo);
        Assert.NotNull(_store.Get(n.Id));
    }

    [Fact]
    public void UndoExpiresOnlyForItsOwnToken()
    {
        var a = _store.CreateNote(null, "A");
        var b = _store.CreateNote(null, "B");
        _vm.Delete(a.Id);
        var first = _vm.UndoToken;
        _vm.Delete(b.Id);
        _vm.HideUndo(first);   // таймер первого сообщения не прячет второе
        Assert.True(_vm.HasUndo);
        _vm.HideUndo(_vm.UndoToken);
        Assert.False(_vm.HasUndo);
    }

    [Fact]
    public void DeleteFolderUndoBringsNotesBack()
    {
        var f = _vm.NewFolder("Папка");
        _store.CreateNote(f.Id, "1");
        _store.CreateNote(f.Id, "2");
        _vm.DeleteFolderCommand.Execute(f);
        Assert.Contains("2 заметки", _vm.UndoText);
        Assert.Empty(_vm.Folders);
        _vm.UndoCommand.Execute(null);
        Assert.Equal(2, _vm.Folders.Single().Notes.Count);
    }

    [Fact]
    public void InlineFolderRename()
    {
        _vm.NewFolderCommand.Execute(null);
        var f = _vm.Folders.Single();
        Assert.True(f.IsEditing);
        f.EditName = "Брифинги";
        _vm.EndRename(f, commit: true);
        Assert.Equal("Брифинги", _vm.Folders.Single().Name);
        _vm.BeginRename(f);
        f.EditName = "Иное";
        _vm.EndRename(f, commit: false);
        Assert.Equal("Брифинги", f.Name);
    }

    [Fact]
    public void CollapseIsRemembered()
    {
        var f = _vm.NewFolder("A");
        _vm.ToggleFolderCommand.Execute(f);
        Assert.True(f.Collapsed);
        Assert.True(new NotesVM(new NoteStore(Path.Combine(_dir, "Notes")), () => _now).Folders.Single().Collapsed);
        _vm.NewNote(f.Id);   // новая заметка в свёрнутой папке разворачивает её
        Assert.False(f.Collapsed);
    }

    [Fact]
    public void SearchListsHitsAndClears()
    {
        var a = _store.CreateNote(null, "Коды рации");
        _store.SaveContent(a.Id, Array.Empty<byte>(), "10-4 принято");
        _store.CreateNote(null, "Другое");
        _vm.Query = "10-4";
        Assert.True(_vm.IsSearching);
        Assert.Equal(a.Id, _vm.Hits.Single().Row.Id);
        _vm.Query = "нет такого";
        Assert.True(_vm.NothingFound);
        _vm.ClearSearchCommand.Execute(null);
        Assert.False(_vm.IsSearching);
        Assert.Empty(_vm.Hits);
    }

    [Fact]
    public void PinFromEditorAndMoveToFolder()
    {
        var f = _vm.NewFolder("Цель");
        var n = _store.CreateNote(null, "N");
        _vm.Open(n.Id);
        _vm.TogglePinCurrentCommand.Execute(null);
        Assert.True(_vm.CurrentPinned);
        Assert.Single(_vm.PinnedRows);
        _vm.TogglePinCurrentCommand.Execute(null);
        _vm.MoveTo(n.Id, f.Id);
        Assert.Equal("N", _vm.Folders.Single().Notes.Single().Title);
        Assert.Equal(new[] { "Без папки", "Цель" }, _vm.MoveTargets.Select(t => t.Name));
        Assert.Contains("Цель", _vm.CurrentInfo);
    }

    // ───── размещение окна ─────

    static readonly RectD Screen1 = new(0, 0, 1920, 1040);
    static readonly RectD Screen2 = new(1920, 0, 2560, 1560);

    [Fact]
    public void FirstPlacementNextToMainWindow()
    {
        var main = new RectD(200, 100, 1200, 800);
        var r = NotesLayout.FirstPlacement(main, new[] { Screen1 });
        Assert.Equal(1408, r.X);
        Assert.Equal(800, r.H);
        Assert.Equal(400, r.W);

        var wide = new RectD(400, 100, 1400, 800);   // справа не влезает — слева нет места тоже
        var r2 = NotesLayout.FirstPlacement(wide, new[] { Screen1 });
        Assert.True(r2.Right <= Screen1.Right);

        var right = new RectD(500, 100, 1400, 800);
        Assert.Equal(92, NotesLayout.FirstPlacement(right, new[] { Screen1 }).X);   // слева от главного
    }

    [Fact]
    public void RestoreKeepsSecondMonitorAndFallsBackWhenItIsGone()
    {
        var saved = new WindowBounds(new RectD(3000, 200, 420, 900));
        Assert.Equal(new RectD(3000, 200, 420, 900), NotesLayout.Restore(saved, new[] { Screen1, Screen2 }, null));

        // второй монитор отключили — окно не теряется за краем
        var r = NotesLayout.Restore(saved, new[] { Screen1 }, new RectD(100, 100, 1000, 700));
        Assert.True(r.X >= 0 && r.Right <= 1920);
    }

    [Fact]
    public void RestoreShrinksToSmallerScreenAndStaysPortrait()
    {
        var saved = new WindowBounds(new RectD(100, 50, 900, 1400));
        var r = NotesLayout.Restore(saved, new[] { Screen1 }, null);
        Assert.True(r.Bottom <= 1040);
        Assert.True(r.W <= r.H * NotesLayout.MaxAspect);
        Assert.Equal(NotesLayout.MinWidth, NotesLayout.MaxWidthFor(100));
    }

    [Fact]
    public void NotesWindowStateRoundTrip()
    {
        var path = Path.Combine(_dir, "notes-window.json");
        Assert.Null(NotesUiState.Load(path).Bounds);
        new NotesUiState { Bounds = new WindowBounds(new RectD(10, 20, 400, 700)), Open = true }.Save(path);
        var back = NotesUiState.Load(path);
        Assert.Equal(700, back.Bounds!.Height);
        Assert.True(back.Open);
    }
}

public sealed class MainWindowStateTests
{
    static readonly RectD S1 = new(0, 0, 1920, 1040);
    static readonly RectD S2 = new(1920, 0, 2560, 1560);

    [Fact]
    public void KeepsPlaceOnSecondMonitor()
    {
        var saved = new WindowBounds(new RectD(2100, 100, 1500, 950));
        Assert.Equal(new RectD(2100, 100, 1500, 950), MainWindowState.Fit(saved, new[] { S1, S2 }, 1280, 720));
    }

    [Fact]
    public void MonitorGoneOrNothingSaved()
    {
        Assert.Null(MainWindowState.Fit(new WindowBounds(new RectD(2100, 100, 1500, 950)), new[] { S1 }, 1280, 720));
        Assert.Null(MainWindowState.Fit(null, new[] { S1 }, 1280, 720));
    }

    [Fact]
    public void ShrinksIntoSmallerScreen()
    {
        var r = MainWindowState.Fit(new WindowBounds(new RectD(100, 50, 2400, 1500)), new[] { S1 }, 1280, 720)!.Value;
        Assert.Equal(new RectD(0, 0, 1920, 1040), r);
    }

    [Fact]
    public void RoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), "sd-mw-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        try
        {
            new MainWindowState { Bounds = new WindowBounds(new RectD(1, 2, 1300, 800)), Maximized = true }.Save(path);
            var s = MainWindowState.Load(path);
            Assert.True(s.Maximized);
            Assert.Equal(1300, s.Bounds!.Width);
        }
        finally { try { File.Delete(path); File.Delete(path + ".bak"); } catch { } }
    }
}

public sealed class NotesDragTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sd-notesdnd-" + Guid.NewGuid().ToString("N")[..8]);
    readonly NoteStore _s;
    readonly NotesVM _vm;
    public NotesDragTests() { _s = new NoteStore(Path.Combine(_dir, "Notes")); _vm = new NotesVM(_s); }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string[] Loose() => _vm.LooseRows.Select(r => r.Title).ToArray();
    NoteMeta Make(string title, string? folder = null)
    {
        var n = _s.CreateNote(folder, title);
        _s.MoveNote(n.Id, folder, int.MaxValue);   // по порядку создания: A, B, C…
        return n;
    }

    [Fact]
    public void ReorderDownAndUpInSameList()
    {
        var a = Make("A"); var b = Make("B"); var c = Make("C");
        Assert.Equal(new[] { "A", "B", "C" }, Loose());
        _vm.DropOnRow(a.Id, c.Id, after: true);     // A под C
        Assert.Equal(new[] { "B", "C", "A" }, Loose());
        _vm.DropOnRow(a.Id, b.Id, after: false);    // A над B
        Assert.Equal(new[] { "A", "B", "C" }, Loose());
        _vm.DropOnRow(c.Id, b.Id, after: false);    // C между A и B
        Assert.Equal(new[] { "A", "C", "B" }, Loose());
        _vm.DropOnRow(b.Id, b.Id, after: true);     // на себя — ничего
        Assert.Equal(new[] { "A", "C", "B" }, Loose());
    }

    [Fact]
    public void DropIntoFolderRowAndHeader()
    {
        var f = _vm.NewFolder("Папка");
        var x = Make("X", f.Id); var y = Make("Y", f.Id);
        var a = Make("A");
        _vm.DropOnRow(a.Id, y.Id, after: false);
        Assert.Equal(new[] { "X", "A", "Y" }, f.Notes.Select(r => r.Title));
        Assert.Empty(_vm.LooseRows);

        var b = Make("B");
        _vm.SetCollapsed(f, true);
        _vm.DropOnFolder(b.Id, f.Id);
        Assert.Equal("B", f.Notes.First().Title);
        Assert.False(f.Collapsed);   // папка раскрылась, видно, куда ушла
    }

    [Fact]
    public void DragToPinnedAndBack()
    {
        var p1 = Make("P1"); _s.SetPinned(p1.Id, true);
        var a = Make("A");
        _vm.DropOnRow(a.Id, p1.Id, after: true);
        Assert.Equal(new[] { "P1", "A" }, _vm.PinnedRows.Select(r => r.Title));
        var b = Make("B");
        _vm.DropOnRow(a.Id, b.Id, after: true);   // из закреплённых обратно в список
        Assert.False(_s.Get(a.Id)!.Pinned);
        Assert.Equal(new[] { "B", "A" }, Loose());
    }

    [Fact]
    public void DropAtEndGoesToLooseBottom()
    {
        var f = _vm.NewFolder("Папка");
        var a = Make("A"); var x = Make("X", f.Id);
        _vm.DropAtEnd(x.Id);
        Assert.Equal(new[] { "A", "X" }, Loose());
        Assert.Empty(f.Notes);
    }
}
