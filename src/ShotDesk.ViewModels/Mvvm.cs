using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace ShotDesk.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    readonly Action _run;
    readonly Func<bool>? _can;

    public RelayCommand(Action run, Func<bool>? can = null)
    {
        _run = run;
        _can = can;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _can?.Invoke() ?? true;
    public void Execute(object? parameter) => _run();
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Пункт выпадающего списка: подпись и значение.</summary>
public sealed record Choice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}

public sealed class RelayCommand<T> : ICommand where T : class
{
    readonly Action<T?> _run;
    readonly Func<T?, bool>? _can;
    public RelayCommand(Action<T?> run, Func<T?, bool>? can = null) { _run = run; _can = can; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _can?.Invoke(parameter as T) ?? true;
    public void Execute(object? parameter) => _run(parameter as T);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
