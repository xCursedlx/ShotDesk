using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ShotDesk.Core;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>Окно заметок: импорт и экспорт папок, раздел резервных копий.</summary>
public partial class NotesWindow
{
    const string NotesFilter = "Заметки ShotDesk (*.sdnotes)|*.sdnotes";
    static string LastDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    // ───────────── меню списка ─────────────

    void ListMore_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement fe) return;
        var menu = NewMenu(fe);
        menu.Items.Add(Item("Импорт папки…", ImportFolder));
        if (_vm.HasLoose) menu.Items.Add(Item("Экспорт заметок без папки…", () => ExportFolder(null)));
        menu.Items.Add(new Separator { Style = (Style)FindResource("MenuSeparator") });
        menu.Items.Add(Item("Резервные копии…", ShowBackups));
        menu.IsOpen = true;
    }

    // ───────────── экспорт и импорт ─────────────

    void ExportFolder(string? folderId)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = folderId == null ? "Экспорт заметок без папки" : "Экспорт папки заметок",
            FileName = _vm.ExportFileName(folderId),
            Filter = NotesFilter,
            DefaultExt = NoteStore.ExportExtension,
            InitialDirectory = Directory.Exists(LastDir) ? LastDir : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        LastDir = Path.GetDirectoryName(dlg.FileName) ?? LastDir;
        try { ShowInfo(_vm.ExportFolder(folderId, dlg.FileName)); }
        catch (Exception ex)
        {
            AppLog.Write("Экспорт заметок: " + ex);
            ShowInfo("Не удалось сохранить файл: " + ex.Message);
        }
    }

    void ImportFolder()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Импорт папки заметок",
            Filter = NotesFilter + "|Все файлы (*.*)|*.*",
            InitialDirectory = Directory.Exists(LastDir) ? LastDir : "",
        };
        if (dlg.ShowDialog(this) != true) return;
        LastDir = Path.GetDirectoryName(dlg.FileName) ?? LastDir;
        ImportFile(dlg.FileName);
    }

    /// <summary>Загружает файл .sdnotes новой папкой; папка подсвечивается и прокручивается в видимую часть.</summary>
    void ImportFile(string file)
    {
        if (_vm.IsEditorOpen) GoBack();
        if (BackupsScreen.Visibility == Visibility.Visible) HideBackups();
        NoteFolderVM? f;
        try { f = _vm.ImportFolder(file); }
        catch (InvalidDataException ex) { ShowInfo(ex.Message); return; }
        catch (Exception ex)
        {
            AppLog.Write("Импорт заметок: " + ex);
            ShowInfo("Не удалось загрузить файл: " + ex.Message);
            return;
        }
        if (f == null) return;
        Dispatcher.BeginInvoke(new Action(() => HighlightFolder(f)), DispatcherPriority.Loaded);
    }

    /// <summary>Новая папка: прокрутить к ней и мягко «вспыхнуть» подложкой заголовка.</summary>
    void HighlightFolder(NoteFolderVM f)
    {
        var head = FindHead(ListScroll, f);
        if (head == null) return;
        head.BringIntoView();
        if (FindNamed(head, "HeadHover") is not UIElement glow) return;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(160).TimeSpan), new CubicEase { EasingMode = EasingMode.EaseOut }));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(Ms(900).TimeSpan)));
        a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(Ms(1500).TimeSpan), new CubicEase { EasingMode = EasingMode.EaseInOut }));
        a.Completed += (_, _) => glow.BeginAnimation(OpacityProperty, null);
        glow.BeginAnimation(OpacityProperty, Motion.Enabled ? a : null);
    }

    /// <summary>Заголовок папки (Border «Head») с нужной папкой в DataContext.</summary>
    static Border? FindHead(DependencyObject root, NoteFolderVM f)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is Border { Name: "Head", DataContext: var dc } b && ReferenceEquals(dc, f)) return b;
            if (FindHead(c, f) is { } hit) return hit;
        }
        return null;
    }

    static FrameworkElement? FindNamed(DependencyObject root, string name)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is FrameworkElement { Name: var nm } fe && nm == name) return fe;
            if (FindNamed(c, name) is { } hit) return hit;
        }
        return null;
    }

    // ───────────── резервные копии ─────────────

    bool BackupsOpen => BackupsScreen.Visibility == Visibility.Visible && !_backupsClosing;
    bool _backupsClosing;

    void ShowBackups()
    {
        if (_vm.Backups == null) { ShowInfo("Резервные копии недоступны."); return; }
        if (_strip) return;
        FlushContent();
        _vm.FlushTitle();
        try { _vm.LoadBackups(); }
        catch (Exception ex) { ShowInfo("Не удалось прочитать список копий: " + ex.Message); return; }
        _backupsClosing = false;
        BackupsScreen.Visibility = Visibility.Visible;
        BackupsScroll.ScrollToTop();
        if (!Motion.Enabled) { BackupsScreen.Opacity = 1; BackupsScreen.RenderTransform = null; return; }
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var ts = new TranslateTransform(40, 0);
        BackupsScreen.RenderTransform = ts;
        BackupsScreen.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)) { EasingFunction = ease });
        ts.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, Ms(260)) { EasingFunction = ease });
    }

    void HideBackups()
    {
        if (BackupsScreen.Visibility != Visibility.Visible || _backupsClosing) return;
        if (!Motion.Enabled) { BackupsScreen.Visibility = Visibility.Collapsed; return; }
        _backupsClosing = true;
        var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
        var ts = BackupsScreen.RenderTransform as TranslateTransform ?? new TranslateTransform();
        BackupsScreen.RenderTransform = ts;
        var fade = new DoubleAnimation(BackupsScreen.Opacity, 0, Ms(170)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            if (!_backupsClosing) return;   // за это время открыли снова
            _backupsClosing = false;
            BackupsScreen.Visibility = Visibility.Collapsed;
            BackupsScreen.BeginAnimation(OpacityProperty, null);
            BackupsScreen.Opacity = 1;
            BackupsScreen.RenderTransform = null;
        };
        BackupsScreen.BeginAnimation(OpacityProperty, fade);
        ts.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(ts.X, 30, Ms(170)) { EasingFunction = ease });
    }

    void BackupsBack_Click(object sender, RoutedEventArgs e) => HideBackups();

    void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: NoteBackupRowVM row }) return;
        var when = (row.Day + ", " + row.Time).Trim();
        if (!Dialogs.Confirm($"Восстановить заметки из копии ({when})? Заметки станут такими, какими были в тот момент. Текущие сохранятся отдельной копией, так что это можно отменить."))
            return;
        string? info;
        try { info = _vm.RestoreBackup(row.Backup); }
        catch (Exception ex)
        {
            AppLog.Write("Восстановление заметок: " + ex);
            ShowInfo("Не удалось восстановить: " + ex.Message);
            return;
        }
        HideBackups();
        if (info != null) ShowInfo(info);
    }

    void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowInfo(_vm.BackupNow());
            if (BackupsList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement first) Motion.FadeInNow(first, dy: -6, ms: 220);
        }
        catch (Exception ex)
        {
            AppLog.Write("Копия заметок: " + ex);
            ShowInfo("Не удалось сделать копию: " + ex.Message);
        }
    }

    void BackupFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Backups is not { } b) return;
        try
        {
            Directory.CreateDirectory(b.Dir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(b.Dir) { UseShellExecute = true });
        }
        catch (Exception ex) { ShowInfo("Не удалось открыть папку: " + ex.Message); }
    }
}
