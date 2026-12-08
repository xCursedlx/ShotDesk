using System.Collections.ObjectModel;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Строка реестра: выложенная папка.</summary>
public sealed class CloudRowVM : ObservableObject
{
    public CloudRowVM(CloudRegistryEntry e, CloudVM owner)
    {
        Top = e.Top; Title = e.Title; Url = e.Url;
        IsMissing = e.Presence == CloudPresence.Missing;
        Meta = $"{e.Files} " + Plural(e.Files, "файл", "файла", "файлов") + " · " + CloudMessages.Bytes(e.Bytes) + " · выложено " + e.UploadedAtUtc.ToLocalTime().ToString("dd.MM HH:mm");
        PresenceText = e.Presence switch
        {
            CloudPresence.Missing => "Удалена из облака",
            CloudPresence.Present => e.Url.Length > 0 ? "Есть в облаке · ссылка открыта" : "Есть в облаке · ссылки нет",
            _ => "Не проверено",
        };
        CopyLinkCommand = new RelayCommand(() => owner.CopyLink(this), () => HasUrl);
        OpenCommand = new RelayCommand(() => owner.OpenLink(this), () => HasUrl);
        MakeLinkCommand = new RelayCommand(() => owner.MakeLink(this));
        RemoveCommand = new RelayCommand(() => owner.RemoveRow(this));
    }
    static string Plural(int n, string one, string few, string many)
    {
        var m10 = n % 10; var m100 = n % 100;
        return m10 == 1 && m100 != 11 ? one : m10 is >= 2 and <= 4 && m100 is < 12 or > 14 ? few : many;
    }
    public string Top { get; }
    public string Title { get; }
    public string Url { get; }
    public string Meta { get; }
    public string PresenceText { get; }
    public bool IsMissing { get; }
    public bool HasUrl => Url.Length > 0 && !IsMissing;
    public bool CanMakeLink => Url.Length == 0 && !IsMissing;
    public ICommand CopyLinkCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand MakeLinkCommand { get; }
    public ICommand RemoveCommand { get; }
}

/// <summary>Страница «Облако»: ход выкладки с паузой и отменой, реестр выложенных папок со ссылками и проверка, что из них ещё лежит на Диске.</summary>
public sealed class CloudVM : ObservableObject
{
    readonly CloudSync _sync;
    readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    string _queueText = "", _info = "";
    bool _running, _checking;
    string _rowsSig = "\u0001";

    public CloudVM(CloudSync sync)
    {
        _sync = sync;
        PauseCommand = new RelayCommand(() => _sync.Pause(), () => _running);
        ResumeCommand = new RelayCommand(() => _sync.Resume(), () => !_running && _sync.Queue.Pending > 0);
        CancelCommand = new RelayCommand(() => _sync.Cancel(), () => _running || _sync.Queue.Total > 0);
        RetryFailedCommand = new RelayCommand(() => { _sync.Queue.RetryFailed(); _sync.Resume(); }, () => !_running && _sync.Queue.Failed > 0);
        CheckCommand = new RelayCommand(async () => await CheckAsync(), () => !_checking);
        RemoveMissingCommand = new RelayCommand(() => { var n = _sync.Registry.RemoveMissing(); Info = n > 0 ? $"Убрано из списка: {n}." : "Удалённых нет."; Refresh(); }, () => HasMissing);
        CloseCommand = new RelayCommand(() => CloseRequested?.Invoke());
        _sync.Changed += OnChanged;
        Refresh();
    }

    public ObservableCollection<CloudRowVM> Rows { get; } = new();
    public string QueueText { get => _queueText; private set => Set(ref _queueText, value); }
    public string Info { get => _info; private set { if (Set(ref _info, value)) Raise(nameof(HasInfo)); } }
    public bool HasInfo => _info.Length > 0;
    public bool IsRunning { get => _running; private set => Set(ref _running, value); }
    /// <summary>Заголовок страницы с именем активного облака.</summary>
    public string PageTitle => "Облако · " + _sync.CloudName;
    /// <summary>Блок «Выкладка» показывается, только когда есть что показывать: идёт выкладка, есть очередь или ошибки.</summary>
    public bool HasQueue => _running || _sync.Queue.Pending > 0 || _sync.Queue.Failed > 0;
    public bool IsEmpty => Rows.Count == 0;
    public bool HasRows => Rows.Count > 0;
    public bool HasMissing => Rows.Any(r => r.IsMissing);
    public string ErrorsText { get; private set; } = "";
    public bool HasErrors => ErrorsText.Length > 0;

    public ICommand PauseCommand { get; }
    public ICommand ResumeCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand RetryFailedCommand { get; }
    public ICommand CheckCommand { get; }
    public ICommand RemoveMissingCommand { get; }
    public ICommand CloseCommand { get; }

    public event Action? CloseRequested;
    /// <summary>Просит приложение положить текст в буфер обмена.</summary>
    public event Action<string>? CopyRequested;
    public event Action<string>? OpenUrlRequested;

    void OnChanged()
    {
        if (_ui != null) _ui.Post(_ => Refresh(), null); else Refresh();
    }

    public void Detach() => _sync.Changed -= OnChanged;

    public void Refresh()
    {
        IsRunning = _sync.Running;
        var q = _sync.Queue;
        if (_running) QueueText = _sync.LastStatus.Length > 0 ? _sync.LastStatus : "Облако: идёт выкладка…";
        else if (q.Pending > 0) QueueText = $"Выкладка на паузе: осталось {q.Pending}. Нажмите «Продолжить» или «Отменить».";
        else QueueText = "Очередь пуста.";
        var failed = q.Snapshot().Where(i => i.State == UploadState.Failed).ToList();
        ErrorsText = failed.Count == 0 ? "" : $"С ошибкой: {failed.Count}. Например: {System.IO.Path.GetFileName(failed[0].Local)} — {failed[0].Error}";
        Raise(nameof(ErrorsText)); Raise(nameof(HasErrors));

        var snap = _sync.Registry.Snapshot();
        // список перестраиваем, только если он изменился: во время выкладки Refresh идёт каждые полсекунды, и кнопки в строках не должны мигать
        var sig = string.Join("|", snap.Select(e => $"{e.Top}~{e.Files}~{e.Bytes}~{e.Url}~{e.Presence}~{e.UploadedAtUtc.Ticks}"));
        if (sig != _rowsSig)
        {
            _rowsSig = sig;
            Rows.Clear();
            foreach (var e in snap) Rows.Add(new CloudRowVM(e, this));
        }
        Raise(nameof(IsEmpty)); Raise(nameof(HasRows)); Raise(nameof(HasMissing)); Raise(nameof(HasQueue));
        foreach (var c in new[] { PauseCommand, ResumeCommand, CancelCommand, RetryFailedCommand, CheckCommand, RemoveMissingCommand })
            ((RelayCommand)c).RaiseCanExecuteChanged();
    }

    public async Task CheckAsync()
    {
        _checking = true; Info = "Проверяю, что осталось на Диске…";
        ((RelayCommand)CheckCommand).RaiseCanExecuteChanged();
        try
        {
            if (!_sync.Cloud.Session.SignedIn) { Info = "Войдите в облако: Настройки → Облако."; return; }
            var missing = await _sync.CheckRegistryAsync();
            Info = missing < 0 ? "Проверить не удалось, подробности в строке состояния." : missing == 0 ? "Все папки из списка на месте." : $"Удалено из облака: {missing}. Нажмите «Убрать удалённые», чтобы почистить список.";
        }
        finally { _checking = false; Refresh(); }
    }

    internal void CopyLink(CloudRowVM r) { if (r.HasUrl) { CopyRequested?.Invoke(r.Url); Info = "Ссылка скопирована."; } }
    internal void OpenLink(CloudRowVM r) { if (r.HasUrl) OpenUrlRequested?.Invoke(r.Url); }
    internal async void MakeLink(CloudRowVM r)
    {
        try
        {
            var text = await _sync.PublishEntryAsync(r.Top);
            if (text != null) { CopyRequested?.Invoke(text); Info = "Ссылка создана и скопирована."; }
        }
        catch (Exception ex) { Info = "Не удалось создать ссылку: " + ex.Message; }
        Refresh();
    }
    internal void RemoveRow(CloudRowVM r) { _sync.Registry.Remove(r.Top); Info = "Убрано из списка. В облаке папка осталась."; Refresh(); }
}
