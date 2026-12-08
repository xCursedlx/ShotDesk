using System.Collections.ObjectModel;
using System.Globalization;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Строка списка резервных копий заметок.</summary>
public sealed class NoteBackupRowVM
{
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public NoteBackupRowVM(NoteBackup b, DateTime now, bool newest)
    {
        Backup = b;
        Day = b.Time.Date == now.Date ? "Сегодня"
            : b.Time.Date == now.Date.AddDays(-1) ? "Вчера"
            : b.Time.ToString(b.Time.Year == now.Year ? "d MMMM" : "d MMMM yyyy", Ru);
        Time = b.Time.ToString("HH:mm", Ru);
        Reason = ReasonText(b.Reason);
        Size = SizeText(b.Bytes);
        IsNewest = newest;
    }

    public NoteBackup Backup { get; }
    public string Day { get; }
    public string Time { get; }
    public string Reason { get; }
    public string Size { get; }
    public bool IsNewest { get; }
    public string Detail => Reason + " · " + Size;

    public static string ReasonText(string reason) => reason.ToLowerInvariant() switch
    {
        "startup" => "при запуске",
        "exit" => "при выходе",
        "manual" => "вручную",
        "beforerestore" => "перед восстановлением",
        "beforeimport" => "перед импортом",
        _ => "автоматически",
    };

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => bytes + " Б",
        < 1024 * 1024 => Math.Max(1, bytes / 1024) + " КБ",
        _ => (bytes / 1024d / 1024d).ToString("0.#", Ru) + " МБ",
    };
}

public sealed partial class NotesVM
{
    /// <summary>Резервные копии заметок (подключает приложение; без них раздел копий недоступен).</summary>
    public NoteBackups? Backups { get; set; }

    public ObservableCollection<NoteBackupRowVM> BackupRows { get; } = new();
    public bool HasBackups => BackupRows.Count > 0;

    /// <summary>Перечитывает список копий (при открытии раздела и после действий с копиями).</summary>
    public void LoadBackups()
    {
        BackupRows.Clear();
        if (Backups != null)
        {
            var now = _now();
            bool first = true;
            foreach (var b in Backups.List()) { BackupRows.Add(new NoteBackupRowVM(b, now, first)); first = false; }
        }
        Raise(nameof(HasBackups));
    }

    /// <summary>Сделать копию сейчас. Вернёт текст для сообщения.</summary>
    public string BackupNow()
    {
        if (Backups == null) return "Резервные копии недоступны.";
        EditorClosing?.Invoke();   // несохранённый текст открытой заметки — в копию
        FlushTitle();
        Backups.Make("manual");
        LoadBackups();
        return "Копия сделана";
    }

    /// <summary>
    /// Восстанавливает заметки из копии. Текущие заметки перед этим сохраняются отдельной копией,
    /// поэтому восстановление можно отменить кнопкой «Отменить» (тогда вернёт null).
    /// Если заметок не было и отменять нечего — вернёт текст для простого сообщения.
    /// </summary>
    public string? RestoreBackup(NoteBackup b)
    {
        if (Backups == null) return "Резервные копии недоступны.";
        if (_current != null) CloseEditor();
        var before = Backups.Restore(b.Path);
        LoadBackups();
        var text = "Восстановлено из копии от " + b.Time.ToString("d MMMM, HH:mm", CultureInfo.GetCultureInfo("ru-RU"));
        if (before == null) return text;
        ShowUndo(text, () =>
        {
            if (_current != null) CloseEditor();
            Backups.Restore(before);
            LoadBackups();
        });
        return null;
    }

    // ───────────── импорт и экспорт ─────────────

    /// <summary>Имя файла по умолчанию для экспорта папки.</summary>
    public string ExportFileName(string? folderId)
    {
        var name = folderId == null ? "Заметки без папки" : _store.GetFolder(folderId)?.Name ?? "Заметки";
        var bad = "<>:\"/\\|?*".ToCharArray().Concat(Enumerable.Range(0, 32).Select(i => (char)i)).ToArray();   // запрещённые в Windows (тесты идут и не в Windows)
        var clean = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return (clean.Length == 0 ? "Заметки" : clean) + NoteStore.ExportExtension;
    }

    /// <summary>Сохраняет папку в файл. Вернёт текст для сообщения.</summary>
    public string ExportFolder(string? folderId, string file)
    {
        EditorClosing?.Invoke();   // открытая заметка сохраняется перед экспортом
        FlushTitle();
        int n = _store.ExportFolder(folderId, file);
        return n == 0 ? "Папка пустая — сохранён пустой файл" : $"Сохранено: {n} {Plural(n)} → {Path.GetFileName(file)}";
    }

    /// <summary>Загружает папку из файла как новую папку и раскрывает её. Импорт можно отменить.</summary>
    public NoteFolderVM? ImportFolder(string file)
    {
        if (IsSearching) Query = "";
        var f = _store.ImportFolder(file);
        int n = _store.InFolder(f.Id).Count;
        Refresh();
        ShowUndo($"Загружена папка «{f.Name}» ({n} {Plural(n)})", () => { if (_store.GetFolder(f.Id) != null) _store.DeleteFolder(f.Id); });
        return _folders.GetValueOrDefault(f.Id);
    }
}
