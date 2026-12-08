using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>Вопросы и сообщения: заголовок и пояснение выделяются из текста, подпись кнопки подбирается по глаголу.</summary>
public static class Dialogs
{
    static Window? Owner() =>
        Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
        ?? (Application.Current.MainWindow is { IsVisible: true } m ? m : null);

    public static bool Confirm(string text)
    {
        // «Вопрос? Пояснение.» — вопрос становится заголовком, остальное серым текстом
        var q = text.IndexOf('?');
        var title = q >= 0 ? text[..(q + 1)] : text;
        var detail = q >= 0 ? text[(q + 1)..].Trim() : "";

        var (yes, danger) = ShotDesk.ViewModels.ConfirmStyle.For(text);
        var w = new ConfirmWindow(title, detail, yes, "Отмена", danger);
        if (Owner() is { } o && o != w) w.Owner = o;
        return w.ShowDialog() == true;
    }

    /// <summary>Спрашивает, что делать при закрытии окна. null — пользователь передумал.</summary>
    public static (CloseBehavior Choice, bool Remember)? AskClose()
    {
        var w = new CloseChoiceWindow();
        if (Owner() is { } o && o != w) w.Owner = o;
        w.ShowDialog();
        return w.Choice is { } c ? (c, w.Remember) : null;
    }

    /// <summary>Ввод названия (новая папка). null — отмена.</summary>
    public static string? PromptText(string title, string hint, string initial, Func<string, string?> validate, string okText = "Создать")
    {
        var w = new PromptWindow(title, hint, initial, validate, okText);
        if (Owner() is { } o && o != w) w.Owner = o;
        return w.ShowDialog() == true ? w.Result : null;
    }

    /// <summary>Выбор своей папки или создание новой. null — отмена.</summary>
    public static string? PickFolder(IReadOnlyList<string> existing, Func<string, string?> validate)
        => Pick(existing, validate, null, null, true);

    /// <summary>Выбор брифинга из списка. null — отмена.</summary>
    public static string? PickBriefing(IReadOnlyList<string> names)
        => Pick(names, _ => null, "В какой брифинг перенести?", "Выберите брифинг. Имя файла не меняется.", false);

    /// <summary>Выбор события отдела (прогулы, рация, предметы) из списка. null — отмена.</summary>
    public static string? PickHadEvent(IReadOnlyList<string> names)
        => Pick(names, _ => null, "В какое событие отдела перенести?", "Выберите событие. Имя файла не меняется.", false);

    /// <summary>Выбор дежурства из списка. null — отмена.</summary>
    public static string? PickDuty(IReadOnlyList<string> names)
        => Pick(names, _ => null, "В какое дежурство перенести?", "Выберите дежурство. Имя файла не меняется.", false);

    /// <summary>
    /// Выбор показывается карточкой поверх главного окна. Вызывающий код ждёт ответа синхронно,
    /// поэтому окно «замирает» вложенным циклом сообщений, как при ShowDialog. Если главное окно скрыто — отдельное окно.
    /// </summary>
    static string? Pick(IReadOnlyList<string> existing, Func<string, string?> validate, string? title, string? hint, bool allowNew)
    {
        if (Application.Current.MainWindow is MainWindow { IsVisible: true, WindowState: not WindowState.Minimized } main)
        {
            var page = new FolderPickPage(existing, validate, title, hint, allowNew);
            var frame = new System.Windows.Threading.DispatcherFrame();
            string? result = null; bool done = false;
            void Finish(string? r)
            {
                if (done) return;
                done = true; result = r;
                main.HideInlineDialog();
                frame.Continue = false;
            }
            page.Finished += Finish;
            // окно закрыли или спрятали, пока карточка открыта: выбор отменяется, иначе вызывающий код ждал бы вечно
            EventHandler closed = (_, _) => Finish(null);
            DependencyPropertyChangedEventHandler hidden = (_, e) => { if (e.NewValue is false) Finish(null); };
            main.Closed += closed; main.IsVisibleChanged += hidden;
            main.ShowInlineDialog(page, () => Finish(null));
            try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
            finally { main.Closed -= closed; main.IsVisibleChanged -= hidden; }
            return result;
        }
        var w = new FolderPickWindow(existing, validate, title, hint, allowNew);
        if (Owner() is { } o && o != w) w.Owner = o;
        return w.ShowDialog() == true ? w.Result : null;
    }

    public static void Info(string text, string detail = "")
    {
        var w = new ConfirmWindow(text, detail, "Понятно", null, false);
        if (Owner() is { } o && o != w) w.Owner = o;
        w.ShowDialog();
    }
}
