using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: выделение нескольких кадров и правая панель. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- выделение нескольких кадров (перетаскивание наружу и Ctrl+C) ----

    IReadOnlyList<ThumbVM> _selectedFiles = Array.Empty<ThumbVM>();
    /// <summary>Все выделенные кадры (в списке можно выделить несколько: Ctrl/Shift+щелчок, Ctrl+A).</summary>
    public IReadOnlyList<ThumbVM> SelectedFiles => _selectedFiles;
    /// <summary>Подпись кнопки удаления: при нескольких выделенных кадрах показывает их число.</summary>
    /// <summary>Подпись кнопки удаления без клавиши (в новом стиле клавиша стоит справа на кнопке).</summary>
    public string DeleteLabel => _selectedFiles.Count > 1 ? $"Удалить ({_selectedFiles.Count})" : "Удалить";
    public string DeleteText => _selectedFiles.Count > 1 ? $"Удалить ({_selectedFiles.Count})  ·  Del" : "Удалить  ·  Del";
    /// <summary>Заголовок блока действий: при нескольких выделенных кадрах показывает их число.</summary>
    public string ActionsTitle => _selectedFiles.Count > 1 ? $"ДЕЙСТВИЯ С КАДРАМИ: {_selectedFiles.Count}" : "ДЕЙСТВИЯ С КАДРОМ";
    /// <summary>Подпись кнопки «Перенести»: при нескольких кадрах с числом.</summary>
    public string TransferText => _selectedFiles.Count > 1 ? $"Перенести ({_selectedFiles.Count})" : "Перенести";
    public void SetSelectedFiles(IEnumerable<ThumbVM> items)
    {
        _selectedFiles = items.ToList();
        Raise(nameof(SelectedFiles));
        Raise(nameof(DeleteText));
        Raise(nameof(DeleteLabel));
        Raise(nameof(ActionsTitle));
        Raise(nameof(TransferText));
        // группы больше нет: подсказка о ней гаснет сразу, а не через общий срок сообщения
        if (_selectedFiles.Count < 2 && _status.StartsWith(SelectionStatusStart, StringComparison.Ordinal)) StatusText = ReadyText;
    }

    const string SelectionStatusStart = "Выбрано кадров: ";
    /// <summary>Подсказка в строке состояния, когда выделено несколько кадров.</summary>
    public void ShowSelectionStatus(int count) => StatusText = $"{SelectionStatusStart}{count}. Ctrl+C копирует их, а перетащить можно в окно загрузки или в папку.";

    /// <summary>Панель справа видна, когда выбран кадр (или открыт перенос) и её не спрятали стрелкой.</summary>
    public bool IsSidePanelVisible => _sideFrozen ? _frozenVisible : !_panelHidden && (_selectedFile != null || _transfer != null);

    bool _sideFrozen, _frozenVisible;
    /// <summary>Идёт выделение рамкой: состояние панели справа не меняется, чтобы кадры не сдвигались под рукой.</summary>
    public bool IsSidePanelFrozen => _sideFrozen;
    /// <param name="keepState">true (рамка): после отпускания панель остаётся как была. false (обычный щелчок по кадру):
    /// панель только ждала, пока отпустят кнопку, и теперь открывается.</param>
    public void FreezeSidePanel(bool on, bool keepState = true)
    {
        if (on == _sideFrozen) return;
        if (on) { _frozenVisible = IsSidePanelVisible; _sideFrozen = true; return; }
        var keep = _frozenVisible;
        _sideFrozen = false;
        if (keepState && _selectedFile != null) _panelHidden = !keep;      // выделение рамкой панель сама не открывает и не прячет
        Raise(nameof(IsSidePanelVisible));
    }
    public ICommand HideSidePanelCommand => _hideSidePanel ??= new RelayCommand(() =>
    {
        if (_transfer != null) return;                         // перенос не прячем: в нём несохранённый выбор
        _panelHidden = true; Raise(nameof(IsSidePanelVisible));
    });
    ICommand? _hideSidePanel;

    /// <summary>Щелчок по уже выбранному кадру возвращает спрятанную панель.</summary>
    public void RevealSidePanel()
    {
        if (!_panelHidden || _selectedFile == null) return;
        _panelHidden = false; Raise(nameof(IsSidePanelVisible));
    }

    /// <summary>Открыт перенос, а в списке выбрали другой кадр: панель возвращается к предпросмотру нового кадра
    /// (тот же файл после обновления списка не трогаем, правки в переносе остаются).</summary>
    void RetargetTransfer(ThumbVM? now)
    {
        if (_transfer is not { } tr) return;
        if (now != null && string.Equals(tr.FilePath, now.Path, StringComparison.OrdinalIgnoreCase)) return;
        Transfer = null;
    }

    public bool HasSelection => _selectedFile != null;
    public bool HasNoSelection => _selectedFile == null;
    public string ActionText { get => _actionText; private set { if (Set(ref _actionText, value)) Raise(nameof(WhyText)); } }
    public string ShiftText { get => _shiftText; private set { if (Set(ref _shiftText, value)) { Raise(nameof(WhyText)); Raise(nameof(SelectionSubText)); } } }
    public string PlaceText { get => _placeText; private set { if (Set(ref _placeText, value)) Raise(nameof(SelectionSubText)); } }
    public string TimeText { get => _timeText; private set { if (Set(ref _timeText, value)) Raise(nameof(SelectionSubText)); } }
    public string CameraText { get => _cameraText; private set { if (Set(ref _cameraText, value)) { Raise(nameof(CameraState)); Raise(nameof(CameraFound)); } } }
    public string PlateText { get => _plateText; private set { if (Set(ref _plateText, value)) { Raise(nameof(PlateState)); Raise(nameof(PlateFound)); } } }
    public string PhoneText { get => _phoneText; private set { if (Set(ref _phoneText, value)) { Raise(nameof(PhoneState)); Raise(nameof(PhoneFound)); } } }

    // ── панель кадра нового стиля: «место · время» строкой и три ячейки «Камера / Плашка / Телефон» со значением словами ──
    /// <summary>Строка под названием действия: «Палето-Бэй · 06.12 15:29:56», у действий со сменами ещё «· День».</summary>
    public string SelectionSubText => string.Join(" · ", new[] { PlaceText, TimeText, ShiftName }.Where(x => !string.IsNullOrEmpty(x)));
    bool HasShift => !string.IsNullOrEmpty(ShiftText) && ShiftText != "—";
    string ShiftName => HasShift ? ShiftText.Replace(ShiftSource, "") : "";
    const string ShiftSource = " (по времени МСК)";
    /// <summary>Подсказка у названия действия: откуда взяты действие и смена.</summary>
    public string? WhyText => string.IsNullOrEmpty(ActionText) ? null
        : "Действие: " + ActionText + (HasShift ? Environment.NewLine + "Смена: " + ShiftText : "");
    public string CameraState => StateOf(CameraText);
    public string PlateState => StateOf(PlateText);
    public string PhoneState => StateOf(PhoneText);
    public bool CameraFound => Found(CameraText);
    public bool PlateFound => Found(PlateText);
    public bool PhoneFound => Found(PhoneText);

    /// <summary>«Камера ✓» → «есть», «Камера —» → «нет», «Камера ?» → «не понять», «…» — пока проверяем.</summary>
    public static string StateOf(string text) => text switch
    {
        null or "" => "",
        _ when text.EndsWith('✓') => "есть",
        _ when text.EndsWith('—') => "нет",
        _ when text.EndsWith('?') => "не понять",
        _ => "…",
    };
    static bool Found(string text) => !string.IsNullOrEmpty(text) && text.EndsWith('✓');

    public TransferVM? Transfer
    {
        get => _transfer;
        private set { if (Set(ref _transfer, value)) { Raise(nameof(IsTransferOpen)); Raise(nameof(IsPreviewVisible)); Raise(nameof(IsSidePanelVisible)); } }
    }
    public bool IsTransferOpen => _transfer != null;
    public bool IsPreviewVisible => _transfer == null;
}
