using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ShotDesk.Core;

namespace ShotDesk.ViewModels;

/// <summary>Часть главного окна: фильтр по дате и времени. Поля, конструктор и общие помощники лежат в MainViewModel.cs.</summary>
public sealed partial class MainViewModel
{
    // ---- фильтр по дате и времени ----

    DateTime? _filterFrom, _filterTo;
    bool _filterOpen;
    public FilterVM Filter { get; } = new();
    public DateTime? FilterFrom => _filterFrom;
    public DateTime? FilterTo => _filterTo;
    public bool HasFilter => _filterFrom != null && _filterTo != null;
    public string FilterText => HasFilter
        ? (_filterFrom!.Value.Date == _filterTo!.Value.Date
            ? $"{_filterFrom:dd.MM} {_filterFrom:HH:mm}–{_filterTo:HH:mm}"
            : $"{_filterFrom:dd.MM HH:mm} – {_filterTo:dd.MM HH:mm}")
        : "Фильтр";
    public bool IsFilterOpen
    {
        get => _filterOpen;
        set
        {
            if (_filterOpen == value) return;
            if (value) Filter.Open(_now, _filterFrom, _filterTo);   // при открытии: текущий период, а без него сегодняшний день
            Set(ref _filterOpen, value);
        }
    }
    public ICommand ClearFilterCommand => _clearFilter ??= new RelayCommand(ClearFilter);
    ICommand? _clearFilter;

    void WireFilter()
    {
        Filter.Applied += (from, to) => { SetFilter(from, to); IsFilterOpen = false; };
        Filter.Cancelled += () => IsFilterOpen = false;
    }

    void SetFilter(DateTime? from, DateTime? to)
    {
        _filterFrom = from; _filterTo = to;
        Raise(nameof(FilterFrom)); Raise(nameof(FilterTo)); Raise(nameof(HasFilter)); Raise(nameof(FilterText));
        LoadFiles();
    }

    void ClearFilter() { if (HasFilter) SetFilter(null, null); }
}
