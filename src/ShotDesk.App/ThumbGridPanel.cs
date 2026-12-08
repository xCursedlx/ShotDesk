using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Globalization;
using System.Windows.Media;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

/// <summary>
/// Сетка миниатюр с виртуализацией: число столбцов зависит от ширины (не больше MaxColumns, карточка не уже MinItemWidth),
/// все карточки одной ширины и занимают всю ширину. Создаются только карточки видимых строк плюс по две строки запаса сверху и снизу,
/// поэтому плавность прокрутки и память не зависят от числа кадров в папке.
/// Ширина карточки сообщается ей через ItemWidth ДО измерения, высота строки берётся у реальной карточки (она у всех одинаковая).
/// При GroupMode список делится на группы подряд идущих кадров — по дню, действию или месту — и над каждой
/// группой рисуется заголовок «ПТ 05.12 · 34». Заголовки рисует сама панель: карточками остаются только кадры,
/// поэтому выделение, счёт и команды списка не меняются.
/// </summary>
public sealed class ThumbGridPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(ThumbGridPanel),
        new FrameworkPropertyMetadata(230.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty = DependencyProperty.Register(
        nameof(MaxColumns), typeof(int), typeof(ThumbGridPanel),
        new FrameworkPropertyMetadata(6, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>Ширина, которую панель отвела карточке (ставится на самой карточке).</summary>
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.RegisterAttached(
        "ItemWidth", typeof(double), typeof(ThumbGridPanel), new FrameworkPropertyMetadata(0.0));

    public static double GetItemWidth(DependencyObject o) => (double)o.GetValue(ItemWidthProperty);
    public static void SetItemWidth(DependencyObject o, double v) => o.SetValue(ItemWidthProperty, v);

    /// <summary>Как делить сетку на группы (<see cref="ThumbGroups"/>); пусто — без заголовков, как в классическом стиле.</summary>
    public static readonly DependencyProperty GroupModeProperty = DependencyProperty.Register(
        nameof(GroupMode), typeof(string), typeof(ThumbGridPanel),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((ThumbGridPanel)d)._groupsDirty = true));

    public string GroupMode { get => (string)GetValue(GroupModeProperty); set => SetValue(GroupModeProperty, value); }

    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public int MaxColumns { get => (int)GetValue(MaxColumnsProperty); set => SetValue(MaxColumnsProperty, value); }

    const int BufferRows = 2;
    int _cols = 1;
    double _itemWidth = 230, _rowH = 190, _offset, _viewH = 600, _viewW = 230, _extentH;

    // Прокрутка сдвигает всю панель трансформацией: пока набор видимых строк тот же, заново ничего не измеряется и не раскладывается.
    readonly TranslateTransform _shift = new();
    // Высота строки берётся у настоящих карточек. Только что созданная карточка при первом измерении бывает ниже
    // (картинка ещё не получила ширину) — такое значение не должно уменьшать строку, иначе содержимое «сжимается»
    // и прокрутка упирается в середину. Поэтому для одной ширины карточки высота строки только растёт.
    bool _rowKnown;
    double _rowWidth = -1;
    int _realFirst = -1, _realLast = -1;

    // ── группы: подряд идущие кадры с одной подписью; без GroupMode — одна группа без заголовка ──
    sealed class Section
    {
        public int Start, Count, Rows;
        public string Label = "";
        public double Top, RowsTop;
    }
    readonly List<Section> _sections = new();
    bool _groupsDirty = true;
    /// <summary>Высота полосы заголовка группы.</summary>
    public const double HeaderHeight = 40;
    double HeaderH => string.IsNullOrEmpty(GroupMode) ? 0 : HeaderHeight;

    public ThumbGridPanel()
    {
        RenderTransform = _shift;
        // заголовки рисуются кистями темы: при смене палитры перерисовываем
        Loaded += (_, _) => ThemeManager.Changed += OnTheme;
        Unloaded += (_, _) => ThemeManager.Changed -= OnTheme;
    }

    void OnTheme(bool _) => Dispatcher.BeginInvoke(new Action(InvalidateVisual));

    int Count => ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;

    void BuildGroups()
    {
        _groupsDirty = false;
        _sections.Clear();
        var items = ItemsControl.GetItemsOwner(this)?.Items;
        int count = items?.Count ?? 0;
        if (count == 0) return;
        var mode = GroupMode ?? "";
        if (mode.Length == 0) { _sections.Add(new Section { Start = 0, Count = count }); return; }
        string? cur = null; int start = 0;
        for (int i = 0; i < count; i++)
        {
            var label = (items![i] as ThumbVM)?.GroupLabel(mode) ?? "";
            if (i == 0) cur = label;
            else if (label != cur) { _sections.Add(new Section { Start = start, Count = i - start, Label = cur! }); start = i; cur = label; }
        }
        _sections.Add(new Section { Start = start, Count = count - start, Label = cur ?? "" });
    }

    /// <summary>Раскладывает группы по высоте (заголовок, затем строки карточек) и возвращает высоту всего содержимого.</summary>
    double Layout()
    {
        double y = 0, hh = HeaderH;
        foreach (var s in _sections)
        {
            s.Top = y;
            y += hh;
            s.RowsTop = y;
            s.Rows = (s.Count + _cols - 1) / Math.Max(1, _cols);
            y += s.Rows * _rowH;
        }
        return y;
    }

    Section? SectionOf(int index)
    {
        int lo = 0, hi = _sections.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var s = _sections[mid];
            if (index < s.Start) hi = mid - 1;
            else if (index >= s.Start + s.Count) lo = mid + 1;
            else return s;
        }
        return null;
    }

    /// <summary>Кадры, чьи строки попадают в видимую область с запасом в BufferRows строк сверху и снизу.</summary>
    (int First, int Last) ItemRange(double offset)
    {
        double lo = offset - BufferRows * _rowH, hi = offset + _viewH + BufferRows * _rowH;
        int first = -1, last = -1;
        foreach (var s in _sections)
        {
            if (s.RowsTop + s.Rows * _rowH <= lo) continue;
            if (s.RowsTop >= hi) break;
            for (int r = 0; r < s.Rows; r++)
            {
                double top = s.RowsTop + r * _rowH;
                if (top + _rowH <= lo) continue;
                if (top >= hi) break;
                int rf = s.Start + r * _cols, rl = Math.Min(s.Start + s.Count - 1, rf + _cols - 1);
                if (first < 0) first = rf;
                last = rl;
            }
        }
        return (first, last);
    }

    /// <summary>Смещение, при котором кадр-якорь стоит на прежнем месте экрана; если он стал выше и не влезает — поднимаем его целиком.</summary>
    double AnchorOffset(int anchor, double anchorScreen, double extent)
    {
        var r = ItemRect(anchor);
        double off = r.Y - anchorScreen;
        if (r.Bottom - off > _viewH) off = r.Bottom - _viewH;
        if (r.Y - off < 0) off = r.Y;
        return Math.Clamp(off, 0, Math.Max(0, extent - _viewH));
    }

    /// <summary>Кадр, который должен остаться на месте при перестройке: выбранный, если он виден, иначе первый видимый.</summary>
    int AnchorIndex()
    {
        double top = _offset, bottom = _offset + _viewH;
        if (ItemsControl.GetItemsOwner(this) is Selector { SelectedIndex: >= 0 } sel)
        {
            var r = ItemRect(sel.SelectedIndex);
            if (r.Bottom > top && r.Y < bottom) return sel.SelectedIndex;
        }
        for (int i = Math.Max(0, _realFirst); i >= 0 && i <= _realLast; i++)
            if (ItemRect(i).Bottom > top) return i;
        return -1;
    }

    /// <summary>Прямоугольник карточки с номером index в координатах содержимого (без учёта прокрутки).</summary>
    public Rect ItemRect(int index)
    {
        if (SectionOf(index) is not { } s) return new Rect((index % _cols) * _itemWidth, (index / _cols) * _rowH, _itemWidth, _rowH);
        int local = index - s.Start;
        return new Rect((local % _cols) * _itemWidth, s.RowsTop + (local / _cols) * _rowH, _itemWidth, _rowH);
    }

    protected override Size MeasureOverride(Size available)
    {
        _ = InternalChildren;                                   // подключает генератор карточек
        double w = double.IsInfinity(available.Width) || available.Width < 1 ? MinItemWidth : available.Width;
        double viewH = double.IsInfinity(available.Height) || available.Height < 1 ? 800 : available.Height;
        int cols = (int)Math.Clamp(Math.Floor(w / Math.Max(1, MinItemWidth)), 1, Math.Max(1, MaxColumns));
        double itemWidth = Math.Floor(w / cols);
        // сетка перестраивается (открылась панель справа, изменилось окно): запоминаем кадр-якорь и его место на экране,
        // чтобы после перестройки он остался там же, а не уехал за край
        int anchor = -1; double anchorScreen = 0;
        if ((cols != _cols || Math.Abs(itemWidth - _itemWidth) > 0.5) && !_groupsDirty && _sections.Count > 0 && InternalChildren.Count > 0)
        {
            anchor = AnchorIndex();
            if (anchor >= 0) anchorScreen = ItemRect(anchor).Y - _offset;
        }
        _cols = cols;
        _itemWidth = itemWidth;
        if (Math.Abs(_rowWidth - itemWidth) > 0.5) { _rowKnown = false; _rowWidth = itemWidth; }   // карточки другой ширины — другой высоты
        if (_groupsDirty) BuildGroups();

        double extent = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            extent = Layout();
            _viewH = viewH;
            if (anchor >= 0) _offset = AnchorOffset(anchor, anchorScreen, extent);   // до создания карточек: создаём сразу те, что нужны на новом месте
            double maxOff = Math.Max(0, extent - viewH);
            _offset = Math.Clamp(_offset, 0, maxOff); _shift.Y = -_offset;
            _viewH = viewH;
            var (first, last) = ItemRange(_offset);
            _realFirst = first; _realLast = last;
            if (first < 0) { first = 0; last = -1; }
            Realize(first, last);

            double h = 0;
            foreach (UIElement child in InternalChildren)
            {
                SetItemWidth(child, _itemWidth);
                child.Measure(new Size(_itemWidth, double.PositiveInfinity));
                h = Math.Max(h, child.DesiredSize.Height);
            }
            bool accept = h > 0 && Math.Abs(h - _rowH) > 0.5 && (!_rowKnown || h > _rowH);
            if (h > 0) _rowKnown = true;
            if (accept) { _rowH = h; if (pass == 0) continue; }      // настоящая высота строки известна: пересчитываем диапазон
            break;
        }

        extent = Layout();
        UpdateScrollInfo(new Size(_itemWidth * _cols, viewH), new Size(_itemWidth * _cols, extent));
        InvalidateVisual();                                     // заголовки групп могли сдвинуться
        return new Size(_itemWidth * _cols, viewH);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        IItemContainerGenerator gen = ItemContainerGenerator;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            int idx = gen.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (idx < 0) continue;
            var r = ItemRect(idx);
            InternalChildren[i].Arrange(new Rect(r.X, r.Y, r.Width, r.Height));
        }
        return finalSize;
    }

    void Realize(int first, int last)
    {
        IItemContainerGenerator gen = ItemContainerGenerator;
        if (last >= first)
        {
            var start = gen.GeneratorPositionFromIndex(first);
            int childIndex = start.Offset == 0 ? start.Index : start.Index + 1;
            using (gen.StartAt(start, GeneratorDirection.Forward, true))
            {
                for (int i = first; i <= last; i++, childIndex++)
                {
                    if (gen.GenerateNext(out bool isNew) is not UIElement child) break;
                    if (isNew)
                    {
                        if (childIndex >= InternalChildren.Count) AddInternalChild(child); else InsertInternalChild(childIndex, child);
                        gen.PrepareItemContainer(child);
                    }
                }
            }
        }
        for (int i = InternalChildren.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            int idx = gen.IndexFromGeneratorPosition(pos);
            if (idx < first || idx > last) { gen.Remove(pos, 1); RemoveInternalChildRange(i, 1); }
        }
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        switch (args.Action)
        {
            case NotifyCollectionChangedAction.Remove:
            case NotifyCollectionChangedAction.Replace:
                RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Move:
                RemoveInternalChildRange(args.OldPosition.Index, args.ItemUICount);
                break;
            case NotifyCollectionChangedAction.Reset:
                if (InternalChildren.Count > 0) RemoveInternalChildRange(0, InternalChildren.Count);
                break;
        }
        _groupsDirty = true;
        InvalidateMeasure();
    }

    /// <summary>Пока идёт выделение рамкой, список не должен сам прокручиваться к выбранному кадру.</summary>
    public static bool SuppressAutoScroll;
    /// <summary>До этого момента (мс) список может сам прокрутиться к выбранному кадру: ставится при нажатии клавиш навигации.</summary>
    public static long AllowAutoScrollUntil;

    protected override void BringIndexIntoView(int index)
    {
        if (SuppressAutoScroll || Environment.TickCount64 > AllowAutoScrollUntil || index < 0 || index >= Count) return;
        var r = ItemRect(index);
        double top = r.Y, bottom = r.Bottom;
        // первая строка группы показывается вместе со своим заголовком
        if (SectionOf(index) is { } s && index - s.Start < _cols) top = s.Top;
        if (top < _offset) SetVerticalOffset(top);
        else if (bottom > _offset + _viewH) SetVerticalOffset(bottom - _viewH);
    }

    // ---- заголовки групп ----------------------------------------------------------------------------------------

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (HeaderH <= 0 || _sections.Count == 0) return;
        var text = TryFindResource("TextBrush") as Brush ?? Brushes.White;
        var sub = TryFindResource("SubBrush") as Brush ?? Brushes.Gray;
        var line = TryFindResource("LineBrush") as Brush ?? Brushes.DimGray;
        var family = TextElement.GetFontFamily(this);
        var bold = new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        var normal = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip, width = _itemWidth * _cols;
        // как поле карточки: заголовок начинается вровень с её краем (классическая — 10, новая — 6)
        double pad = TryFindResource("ThumbHeaderIndent") is double ind ? ind : 6;
        foreach (var s in _sections)
        {
            var label = new FormattedText(s.Label, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, bold, 12, text, dip);
            var count = new FormattedText(s.Count.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, normal, 12, sub, dip);
            double baseY = s.Top + HeaderH - 12 - label.Height;   // ближе к своим карточкам, чем к предыдущей группе
            dc.DrawText(label, new Point(pad, baseY));
            double x = pad + label.WidthIncludingTrailingWhitespace + 8;
            dc.DrawText(count, new Point(x, baseY));
            x += count.WidthIncludingTrailingWhitespace + 12;
            double ly = Math.Round(baseY + label.Height / 2) + 0.5;
            if (width - pad > x) dc.DrawRectangle(line, null, new Rect(x, ly, width - pad - x, 1));
        }
    }

    // ---- IScrollInfo ----------------------------------------------------------------------------------------------

    void UpdateScrollInfo(Size viewport, Size extent)
    {
        bool changed = Math.Abs(_viewH - viewport.Height) > 0.5 || Math.Abs(_viewW - viewport.Width) > 0.5 || Math.Abs(_extentH - extent.Height) > 0.5;
        _viewH = viewport.Height; _viewW = viewport.Width; _extentH = extent.Height;
        double max = Math.Max(0, _extentH - _viewH);
        if (_offset > max) { _offset = max; _shift.Y = -_offset; }
        if (changed) ScrollOwner?.InvalidateScrollInfo();
    }

    public bool CanVerticallyScroll { get; set; } = true;
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _viewW;
    public double ExtentHeight => _extentH;
    public double ViewportWidth => _viewW;
    public double ViewportHeight => _viewH;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset;
    public ScrollViewer? ScrollOwner { get; set; }

    public void SetVerticalOffset(double offset)
    {
        offset = Math.Clamp(offset, 0, Math.Max(0, _extentH - _viewH));
        if (Math.Abs(offset - _offset) < 0.01) return;
        _offset = offset;
        _shift.Y = -offset;
        var (f, l) = ItemRange(offset);
        if (f != _realFirst || l != _realLast) InvalidateMeasure();            // нужны другие карточки: создаём/убираем строки
        ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetHorizontalOffset(double offset) { }
    public void LineUp() => SetVerticalOffset(_offset - 48);
    public void LineDown() => SetVerticalOffset(_offset + 48);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageUp() => SetVerticalOffset(_offset - _viewH);
    public void PageDown() => SetVerticalOffset(_offset + _viewH);
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelUp() => SetVerticalOffset(_offset - 96);
    public void MouseWheelDown() => SetVerticalOffset(_offset + 96);
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }

    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        DependencyObject? d = visual;
        while (d != null && !(d is UIElement u && InternalChildren.Contains(u))) d = VisualTreeHelper.GetParent(d);
        if (d is UIElement child)
        {
            int idx = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(InternalChildren.IndexOf(child), 0));
            if (idx >= 0) BringIndexIntoView(idx);
        }
        return rectangle;
    }
}
