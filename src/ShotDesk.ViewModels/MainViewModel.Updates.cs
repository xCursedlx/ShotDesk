using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: обновления программы: поиск новой версии, кнопка в верхней строке, ход скачивания. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- обновления ----
    UpdateInfo? _update;
    /// <summary>Поиск новой версии по источнику (задаёт приложение: сеть и номер текущей версии).</summary>
    public Func<string?, Task<UpdateInfo?>>? FetchUpdate { get; set; }
    public event Action<UpdateInfo>? UpdateInstallRequested;
    /// <summary>Тихая проверка при запуске нашла новую версию: приложение предлагает обновиться.</summary>
    public event Action<UpdateInfo>? UpdateFoundOnStart;
    public ICommand CheckUpdatesCommand { get; }
    public ICommand InstallUpdateCommand { get; }
    public bool HasUpdate => _update != null;
    string? _updProgress;
    /// <summary>Кнопка в верхней строке короткая («⬆ 1.6.2»), чтобы не вылезала под соседние кнопки; во время скачивания в ней проценты.</summary>
    public string UpdateText => _update == null ? "" : _updProgress != null ? "⬇ " + _updProgress : $"⬆ {_update.Version}";
    public string UpdateTip => _update == null ? ""
        : _updProgress != null ? "Скачиваю обновление. Когда скачается, программа закроется, обновится и запустится заново."
        : $"Версия {_update.Version}: скачать и установить. Программа перезапустится." + (string.IsNullOrWhiteSpace(_update.Notes) ? "" : "\n\n" + _update.Notes);
    /// <summary>Показывает кнопку обновления без проверки по сети (для проверки внешнего вида).</summary>
    public void PreviewUpdate(UpdateInfo info)
    {
        _update = info; _previewing = true;
        Raise(nameof(HasUpdate)); Raise(nameof(UpdateText)); Raise(nameof(UpdateTip));
        ((RelayCommand)InstallUpdateCommand).RaiseCanExecuteChanged();
    }
    bool _previewing;

    /// <summary>Ход скачивания обновления («37%»); null — не скачивается.</summary>
    public void SetUpdateProgress(string? text)
    {
        _updProgress = text;
        Raise(nameof(UpdateText)); Raise(nameof(UpdateTip));
        ((RelayCommand)InstallUpdateCommand).RaiseCanExecuteChanged();
    }

    /// <summary>Проверяет обновления; null вместо источника — взять из настроек. Возвращает текст результата.</summary>
    public async Task<string> CheckUpdatesAsync(string? source, bool silent = false)
    {
        if (FetchUpdate == null) return "Проверка обновлений недоступна.";
        var src = source ?? UpdateSources.Effective(_s);
        if (string.IsNullOrWhiteSpace(src)) return silent ? "" : "Источник обновлений не указан: задайте его в «Настройки → Данные → Дополнительно».";
        try
        {
            var found = await FetchUpdate(src);
            if (!_previewing) _update = found;     // тестовая кнопка остаётся, пока её не убрали перезапуском
            Raise(nameof(HasUpdate)); Raise(nameof(UpdateText)); Raise(nameof(UpdateTip));
            ((RelayCommand)InstallUpdateCommand).RaiseCanExecuteChanged();
            if (silent && found != null) UpdateFoundOnStart?.Invoke(found);
            return found == null ? "Установлена последняя версия." : $"Доступна новая версия {found.Version}.";
        }
        catch (Exception ex)
        {
            AppLog.Write("Проверка обновлений: " + ex.Message);
            return silent ? "" : "Не удалось проверить обновления: " + ex.Message.Replace("\r", "").Replace("\n", "; ");   // причины по источникам в одну строку состояния
        }
    }
}
