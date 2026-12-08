using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Что мастер узнаёт о компьютере (в Windows реализуется в приложении).</summary>
public interface IEnvironmentProbe
{
    bool OcrAvailable();
    bool GameRunning(string processName);
    string ScreenInfo();
}

public enum CheckState { Ok, Warn, Fail }

public sealed class CheckLine : ObservableObject
{
    CheckState _state; string _text, _hint;
    public CheckLine(string title, CheckState state, string text, string hint = "")
    { Title = title; _state = state; _text = text; _hint = hint; }
    public string Title { get; }
    public CheckState State { get => _state; private set { if (Set(ref _state, value)) { Raise(nameof(Mark)); Raise(nameof(IsFail)); Raise(nameof(IsWarn)); Raise(nameof(IsOk)); } } }
    public string Text { get => _text; private set => Set(ref _text, value); }
    public string Hint { get => _hint; private set => Set(ref _hint, value); }
    public string Mark => _state switch { CheckState.Ok => "✓", CheckState.Warn => "!", _ => "✕" };
    public bool IsOk => _state == CheckState.Ok;
    public bool IsWarn => _state == CheckState.Warn;
    public bool IsFail => _state == CheckState.Fail;
    public void Update(CheckState state, string text, string hint = "") { State = state; Text = text; Hint = hint; }
}

/// <summary>Мастер первого запуска: папка, ранг, проверки окружения, автозапуск.</summary>
public sealed class WizardVM : ObservableObject
{
    readonly Settings _s;
    readonly string _settingsPath;
    readonly IEnvironmentProbe _probe;
    readonly IAutoStart? _autoStart;
    string _root; int _rank; bool _autoOn = true;
    readonly CheckLine _ocr = new("Распознавание текста", CheckState.Warn, "…");
    readonly CheckLine _folder = new("Папка скриншотов", CheckState.Warn, "…");
    readonly CheckLine _game = new("Игра", CheckState.Warn, "…");
    readonly CheckLine _screen = new("Экран", CheckState.Warn, "…");
    readonly CheckLine _keys = new("Горячие клавиши", CheckState.Warn, "…");
    readonly CheckLine _time = new("Время МСК", CheckState.Warn, "…");

    public WizardVM(Settings s, string settingsPath, IEnvironmentProbe probe, IAutoStart? autoStart)
    {
        _s = s; _settingsPath = settingsPath; _probe = probe; _autoStart = autoStart;
        _root = s.RootFolder; _rank = s.Rank;
        Checks = new ObservableCollection<CheckLine> { _ocr, _folder, _game, _screen, _keys, _time };
        RecheckCommand = new RelayCommand(Recheck);
        FinishCommand = new RelayCommand(() => TryFinish(), () => CanFinish);
        _installCmd = new RelayCommand(() => InstallOcrRequested?.Invoke(), () => OcrMissing && !OcrInstalling);
        InstallOcrCommand = _installCmd;
        Recheck();
    }

    public ObservableCollection<CheckLine> Checks { get; }
    public IReadOnlyList<int> Ranks { get; } = Enumerable.Range(1, 14).ToList();
    public ICommand RecheckCommand { get; }
    public ICommand FinishCommand { get; }
    readonly RelayCommand _installCmd;
    public ICommand InstallOcrCommand { get; }
    public event Action? Finished;

    /// <summary>Просьба установить русский пакет распознавания (в Windows выполняется в приложении с запросом прав администратора).</summary>
    public event Action? InstallOcrRequested;

    bool _ocrMissing, _ocrInstalling;
    /// <summary>Русского пакета распознавания нет — показываем кнопку установки.</summary>
    public bool OcrMissing { get => _ocrMissing; private set { if (Set(ref _ocrMissing, value)) CommandManagerRaise(); } }
    public bool OcrInstalling { get => _ocrInstalling; private set { if (Set(ref _ocrInstalling, value)) { Raise(nameof(OcrButtonText)); CommandManagerRaise(); } } }
    public string OcrButtonText => _ocrInstalling ? "Устанавливаю…" : "Установить русский пакет";
    void CommandManagerRaise() => _installCmd?.RaiseCanExecuteChanged();

    /// <summary>Приложение сообщает, что установка началась или закончилась.</summary>
    public void SetOcrInstalling(bool busy)
    {
        OcrInstalling = busy;
        if (busy) _ocr.Update(CheckState.Warn, "Устанавливается русский пакет…", "Подтвердите запрос Windows и подождите: нужен интернет, это может занять несколько минут.");
        else Recheck();
    }

    public string RootFolder { get => _root; set { if (Set(ref _root, value)) Recheck(); } }
    public int Rank { get => _rank; set => Set(ref _rank, value); }
    public bool AutoStartEnabled { get => _autoOn; set => Set(ref _autoOn, value); }
    public bool AutoStartAvailable => _autoStart != null;

    public bool CanFinish => _folder.IsOk;   // без распознавания программа запустится (съёмка отключена), но без папки — нет
    public bool HasFailure => Checks.Any(c => c.IsFail);

    public void Recheck()
    {
        // папка
        var (ok, msg) = CheckWritable(_root);
        _folder.Update(ok ? CheckState.Ok : CheckState.Fail, ok ? _root : msg, ok ? "" : "Выберите другую папку.");

        // OCR
        if (_probe.OcrAvailable()) { _ocr.Update(CheckState.Ok, "Русский Windows OCR установлен"); OcrMissing = false; }
        else
        {
            OcrMissing = true;
            _ocr.Update(CheckState.Fail, "Нет русского пакета распознавания",
                "Нажмите «Установить русский пакет». Если после установки всё ещё не найден, перезагрузите компьютер и нажмите «Проверить снова».");
        }

        // игра
        if (_probe.GameRunning(_s.GameProcessName)) _game.Update(CheckState.Ok, $"Процесс {_s.GameProcessName} найден");
        else _game.Update(CheckState.Warn, $"Процесс {_s.GameProcessName} не запущен", "Это не помеха: запустите игру позже, клавиши заработают в ней.");

        _screen.Update(CheckState.Ok, _probe.ScreenInfo());

        // клавиши
        try
        {
            foreach (var combo in _s.Hotkeys.Values) HotkeyParser.Parse(combo);
            _keys.Update(CheckState.Ok, string.Join(", ", _s.Hotkeys.Select(h => $"{h.Value} → {_s.PlaceNames[h.Key]}")),
                "Сочетания можно сменить в настройках.");
        }
        catch (FormatException ex) { _keys.Update(CheckState.Fail, ex.Message); }

        _time.Update(CheckState.Ok, "Время считается по Москве (UTC+3), сверяется по сети");
        Raise(nameof(CanFinish)); Raise(nameof(HasFailure));
    }

    /// <summary>Можно ли создать папку и записать в неё файл.</summary>
    public static (bool Ok, string Message) CheckWritable(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return (false, "Папка не указана");
        try
        {
            var full = Path.GetFullPath(folder);
            Directory.CreateDirectory(full);
            var probe = Path.Combine(full, ".shotdesk_probe_" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return (true, "");
        }
        catch (Exception ex) { return (false, "Нельзя записать в папку: " + ex.Message); }
    }

    public bool TryFinish()
    {
        if (!_folder.IsOk) return false;
        _s.RootFolder = Path.GetFullPath(_root.Trim());
        _s.Rank = _rank;
        _s.FirstRunCompleted = true;
        _s.Save(_settingsPath);
        try { _autoStart?.Set(_autoOn); } catch { /* автозапуск необязателен */ }
        Finished?.Invoke();
        return true;
    }
}
