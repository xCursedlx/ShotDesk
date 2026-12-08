using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: перенос, удаление и отмена. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- перенос, удаление, отмена ---------------------------------------

    void OpenTransfer()
    {
        var t = _selectedFile;
        if (t == null) { StatusText = "Сначала выберите скриншот."; return; }
        _panelHidden = false;
        var sg = _mover.Suggest(t.Path);
        var draft = sg.Draft;
        var origins = new Dictionary<string, string>(sg.Origins);
        if (draft.Action == null && _plateAction != null)
        {
            draft = draft with { Action = _plateAction };
            origins["Действие"] = "по плашке";
        }
        var weeks = _tree.Children.Where(c => LibraryScanner.IsWeekFolder(c.Name)).Select(c => c.Name).ToList();
        var group = _selectedFiles.Count > 1 ? _selectedFiles.Select(f => f.Path).ToList() : null;
        var vm = new TransferVM(_mover, _s, t.Path, draft, origins, weeks, group);
        vm.ConfirmGroup = q => Confirm == null || Confirm(q);
        vm.Closed += OnTransferClosed;
        vm.ResolveDuplicate = p =>
        {
            if (DuplicateGuard.Resolve(_mover, _trash, p, Confirm, out var m)) return true;
            StatusText = m; return false;
        };
        Transfer = vm;
    }

    void OnTransferClosed(string? dest)
    {
        var group = Transfer is { IsGroup: true } g ? g : null;
        Transfer = null;
        if (group != null)
        {
            if (group.GroupMoved == 0 && group.GroupError == null) { StatusText = "Перенос отменён."; return; }
            StatusText = GroupResultText(group.GroupMoved, group.Paths.Count,
                "по выбранному пути", group.GroupError is { } e ? e + "." : null);
            if (group.GroupMoved > 0) Refresh();
            return;
        }
        if (dest == null) { StatusText = "Перенос отменён."; return; }
        StatusText = "Перенесено: " + string.Join(" / ",
            Path.GetRelativePath(_s.RootFolder, dest).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries));
        Refresh();
    }

    void DeleteSelected()
    {
        if (IsPageOpen) return;   // страница поверх окна: клавиша относится к ней, а не к кадру под ней
        // выделено несколько кадров: удаляются все (Ctrl/Shift+щелчок, рамка, Ctrl+A); иначе только выбранный
        var targets = _selectedFiles.Count > 1 ? _selectedFiles.ToList()
            : _selectedFile != null ? new List<ThumbVM> { _selectedFile } : new List<ThumbVM>();
        if (targets.Count == 0) { StatusText = "Сначала выберите скриншот."; return; }
        var question = targets.Count == 1
            ? $"Переместить в корзину файл {targets[0].FileName}?"
            : $"Переместить в корзину {Plural(targets.Count, "кадр", "кадра", "кадров")}?";
        if (Confirm != null && !Confirm(question)) return;
        int done = 0; string? lastError = null;
        foreach (var t in targets)
        {
            try { _trash.Delete(t.Path); done++; }
            catch (Exception ex)
            {
                AppLog.Write("Удаление: " + ex);
                lastError = ex.Message;
            }
        }
        StatusText = targets.Count == 1
            ? (done == 1 ? "Перемещено в корзину: " + targets[0].FileName : "Не удалось удалить: " + lastError)
            : lastError == null
                ? "Перемещено в корзину: " + Plural(done, "кадр", "кадра", "кадров")
                : $"В корзину перемещено {done} из {targets.Count}. Не удалось удалить: {lastError}";
        if (done > 0) Refresh();
    }

    void UndoMove()
    {
        try
        {
            var back = _mover.UndoLast();
            StatusText = back == null ? "Отменять нечего."
                : _mover.LastUndoCount > 1 ? "Возвращено: " + Plural(_mover.LastUndoCount, "кадр", "кадра", "кадров")
                : "Возвращено: " + Path.GetFileName(back);
            if (back != null) Refresh();
        }
        catch (Exception ex)
        {
            StatusText = "Не удалось отменить: " + ex.Message;
        }
    }

    public static string Plural(int n, string one, string few, string many)
    {
        int m100 = n % 100, m10 = n % 10;
        var word = m100 is >= 11 and <= 14 ? many : m10 == 1 ? one : m10 is >= 2 and <= 4 ? few : many;
        return $"{n} {word}";
    }
}
