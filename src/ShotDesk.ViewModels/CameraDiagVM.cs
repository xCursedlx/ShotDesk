using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

public sealed class TestCardOption
{
    public TestCardOption(string key, string title) { Key = key; Title = title; }
    public string Key { get; }
    public string Title { get; }
}

public sealed class CameraLogLine
{
    public CameraLogLine(CameraCheckResult r)
    {
        Text = CameraCheckLog.Describe(r);
        Verdict = r.Verdict;
    }
    public string Text { get; }
    public CameraVerdict Verdict { get; }
    public bool IsOff => Verdict == CameraVerdict.Off;
    public bool IsOn => Verdict == CameraVerdict.On;
}

/// <summary>Окно «Бодикамера»: журнал проверок, проверка сейчас, тестовые карточки без игры.</summary>
public sealed class CameraDiagVM : ObservableObject
{
    readonly CameraCheckLog _log;
    readonly Action<int> _checkNow;
    readonly Action<string> _testCard;
    string _status;

    public CameraDiagVM(CameraCheckLog log, string status, Action<int> checkNow, Action<string> testCard)
    {
        _log = log; _checkNow = checkNow; _testCard = testCard; _status = status;
        foreach (var r in log.Items.Reverse()) Lines.Add(new CameraLogLine(r));
        log.Added += OnAdded;
        CheckNowCommand = new RelayCommand(() => { Hint = "Переключитесь в игру: проверка начнётся через 5 секунд."; _checkNow(5); });
        CheckInstantCommand = new RelayCommand(() => { Hint = "Проверка идёт…"; _checkNow(0); });
        TestCardCommand = new RelayCommand<TestCardOption>(o => { if (o != null) _testCard(o.Key); });
        ClearCommand = new RelayCommand(() => Lines.Clear());
        CopyReportCommand = new RelayCommand(() => { CopyReportAction?.Invoke(); Hint = "Отчёт скопирован в буфер обмена."; });
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
    }

    public ICommand CloseCommand { get; }
    /// <summary>Страницу пора закрыть (кнопка, Esc, щелчок по фону).</summary>
    public event Action? CloseRequested;

    public ObservableCollection<CameraLogLine> Lines { get; } = new();
    public IReadOnlyList<TestCardOption> TestCards { get; } = new List<TestCardOption>
    {
        new("camera", "Бодикамера выключена"),
        new("cameraon", "Бодикамера включена"),
        new("duty", "Время слота дежурства"),
        new("soon", "Дежурство скоро начнётся"),
        new("missed", "Слот пропущен"),
        new("summary", "Итог дежурства"),
        new("saved", "Скриншот сохранён"),
        new("review", "Отправлен на проверку"),
    };

    public ICommand CheckNowCommand { get; }
    public ICommand CheckInstantCommand { get; }
    public ICommand TestCardCommand { get; }
    public ICommand ClearCommand { get; }
    public ICommand CopyReportCommand { get; }
    /// <summary>Подключается приложением: скопировать отчёт для разработчика в буфер обмена.</summary>
    public Action? CopyReportAction { get; set; }

    public string Status { get => _status; set => Set(ref _status, value); }
    string _hint = "";
    public string Hint { get => _hint; private set => Set(ref _hint, value); }
    public bool HasNoLines => Lines.Count == 0;

    public void SetStatus(string text) => Status = text;

    void OnAdded(CameraCheckResult r)
    {
        Lines.Insert(0, new CameraLogLine(r));
        while (Lines.Count > _log.Capacity) Lines.RemoveAt(Lines.Count - 1);
        Hint = "";
        Raise(nameof(HasNoLines));
    }

    /// <summary>Окно закрыто: отписываемся от журнала.</summary>
    public void Detach() => _log.Added -= OnAdded;
}
