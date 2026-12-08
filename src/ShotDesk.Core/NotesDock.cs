namespace ShotDesk.Core;

/// <summary>К какой стороне главного окна пристыкованы заметки.</summary>
public enum DockSide { None, Left, Right, Top, Bottom }

/// <summary>Итог расчёта места пристыкованного окна.</summary>
/// <param name="Side">Сторона, к которой окно встало (может быть противоположной выбранной — «телепорт»).</param>
/// <param name="Rect">Прямоугольник окна.</param>
/// <param name="Overlap">Места нет даже для полоски (главное окно на весь экран): полоска лежит поверх главного у края.</param>
/// <param name="AutoStrip">Места для развёрнутого окна нет — заметки сами свёрнуты в полоску, развернутся, когда место появится.</param>
public readonly record struct DockPlacement(DockSide Side, RectD Rect, bool Overlap, bool AutoStrip = false);

/// <summary>
/// Геометрия магнита: когда окно заметок «прилипает», где оно стоит, куда переносится, если места нет.
/// Всё в единицах WPF; прямоугольник главного окна — его видимая часть (без невидимой рамки Windows).
/// </summary>
public static class NotesDock
{
    /// <summary>На каком расстоянии от края главного окна срабатывает магнит.</summary>
    public const double SnapDistance = 32;
    /// <summary>С какого расстояния главное окно начинает «тянуть» — видны волны магнита.</summary>
    public const double FieldDistance = 170;
    /// <summary>Горизонтальное окно — не выше этой доли экрана.</summary>
    public const double WideMaxScreenShare = 0.45;
    /// <summary>Зазор между окнами.</summary>
    public const double Gap = 6;
    /// <summary>Толщина свёрнутой полоски.</summary>
    public const double StripSize = 28;
    /// <summary>
    /// Длина «ярлычка»: снаружи места нет (главное окно на весь экран) — полоска не во всю длину кромки, а короткая,
    /// по центру, чтобы не закрывать строку состояния и кнопки главного окна.
    /// </summary>
    public const double TabLength = 150;
    /// <summary>Запас, с которым окно возвращается на свою сторону после переноса (чтобы не прыгало туда-сюда на границе).</summary>
    public const double ReturnMargin = 40;
    /// <summary>Сколько окно «держится» за главное, прежде чем оторваться.</summary>
    public const double Resistance = 44;
    public const double WideDefaultHeight = 300;
    public const double WideMinHeight = 200;
    public const double WideMaxHeight = 700;

    public static DockSide Opposite(DockSide s) => s switch
    {
        DockSide.Left => DockSide.Right, DockSide.Right => DockSide.Left,
        DockSide.Top => DockSide.Bottom, DockSide.Bottom => DockSide.Top,
        _ => DockSide.None,
    };

    /// <summary>Сверху и снизу окно горизонтальное.</summary>
    public static bool IsWide(DockSide s) => s is DockSide.Top or DockSide.Bottom;

    /// <summary>К какому краю главного окна сейчас «тянет» перетаскиваемое окно; None — далеко.</summary>
    public static DockSide Candidate(RectD notes, RectD main, double snap = SnapDistance) => Nearest(notes, main, snap).Side;

    /// <summary>Ближайший край главного окна в пределах <paramref name="within"/> и расстояние до места стыковки.</summary>
    public static (DockSide Side, double Distance) Nearest(RectD notes, RectD main, double within)
    {
        bool vOverlap = notes.Y < main.Bottom - 40 && notes.Bottom > main.Y + 40;
        bool hOverlap = notes.X < main.Right - 40 && notes.Right > main.X + 40;
        var best = DockSide.None;
        double bestDist = within;
        void Try(DockSide side, bool overlap, double dist)
        {
            if (overlap && dist < bestDist) { bestDist = dist; best = side; }
        }
        // окно должно быть снаружи главного (или чуть заходить на него), а не над ним
        Try(DockSide.Right, vOverlap && notes.X > main.Right - 60, Math.Abs(notes.X - (main.Right + Gap)));
        Try(DockSide.Left, vOverlap && notes.Right < main.X + 60, Math.Abs(notes.Right - (main.X - Gap)));
        Try(DockSide.Bottom, hOverlap && notes.Y > main.Bottom - 60, Math.Abs(notes.Y - (main.Bottom + Gap)));
        Try(DockSide.Top, hOverlap && notes.Bottom < main.Y + 60, Math.Abs(notes.Bottom - (main.Y - Gap)));
        return (best, best == DockSide.None ? double.PositiveInfinity : bestDist);
    }

    /// <summary>Наибольшая высота горизонтального окна на этом экране.</summary>
    public static double WideMaxFor(RectD wa) => Math.Max(WideMinHeight, Math.Min(WideMaxHeight, wa.H * WideMaxScreenShare));

    /// <summary>Сколько места снаружи главного окна с этой стороны (до края экрана).</summary>
    public static double Available(DockSide side, RectD main, RectD wa) => side switch
    {
        DockSide.Right => wa.Right - (main.Right + Gap),
        DockSide.Left => main.X - Gap - wa.X,
        DockSide.Bottom => wa.Bottom - (main.Bottom + Gap),
        DockSide.Top => main.Y - Gap - wa.Y,
        _ => 0,
    };

    /// <summary>
    /// Прямоугольник окна у стороны главного окна. Слева и справа — своя ширина и высота главного окна
    /// (края вровень, как у боковой панели); сверху и снизу — во всю ширину главного; полоска — вдоль всего края.
    /// </summary>
    public static RectD Place(DockSide side, RectD main, double portraitW, double portraitH, double wideH, bool strip)
    {
        double w = strip ? StripSize : portraitW;
        double h = main.H;
        double wh = strip ? StripSize : wideH;
        return side switch
        {
            DockSide.Right => new RectD(main.Right + Gap, main.Y, w, h),
            DockSide.Left => new RectD(main.X - Gap - w, main.Y, w, h),
            DockSide.Bottom => new RectD(main.X, main.Bottom + Gap, main.W, wh),
            DockSide.Top => new RectD(main.X, main.Y - Gap - wh, main.W, wh),
            _ => default,
        };
    }

    /// <summary>Помещается ли окно у этой стороны (по оси стыковки) в рабочую область с запасом.</summary>
    public static bool Fits(DockSide side, RectD r, RectD wa, double margin = 0) => side switch
    {
        DockSide.Left or DockSide.Right => r.X >= wa.X + margin - 0.5 && r.Right <= wa.Right - margin + 0.5,
        DockSide.Top or DockSide.Bottom => r.Y >= wa.Y + margin - 0.5 && r.Bottom <= wa.Bottom - margin + 0.5,
        _ => false,
    };

    /// <summary>
    /// Где стоять пристыкованному окну. По порядку: своя сторона целиком → противоположная целиком («перенос») →
    /// своя, но уже/ниже (не меньше минимума) → противоположная, но уже → полоска. Полоска не переносится никогда:
    /// не помещается снаружи — ложится поверх кромки главного окна с той же стороны.
    /// <paramref name="stick"/> — окно только что подтащили к этой стороне: переносить нельзя (уже, затем полоска).
    /// После переноса вернуться на свою сторону можно только с запасом <see cref="ReturnMargin"/>;
    /// так же с запасом окно разворачивается из полоски, в которую свернулось само (<paramref name="autoStripped"/>).
    /// Поперёк стороны окно всегда вровень с главным — уходит за край экрана вместе с ним.
    /// </summary>
    public static DockPlacement Resolve(DockSide preferred, DockSide current, RectD main, double portraitW, double portraitH,
                                        double wideH, bool strip, RectD workArea, bool autoStripped = false, bool stick = false)
    {
        if (preferred == DockSide.None) return new DockPlacement(DockSide.None, default, false);
        wideH = Math.Clamp(wideH, WideMinHeight, WideMaxFor(workArea));
        var opposite = Opposite(preferred);
        bool away = current == opposite && !stick;
        double extra = autoStripped && !strip ? ReturnMargin : 0;   // не прыгать «полоска ↔ окно» на границе

        DockPlacement? Full(DockSide s, double margin)
        {
            var r = Place(s, main, portraitW, portraitH, wideH, false);
            return Fits(s, r, workArea, margin) ? new DockPlacement(s, r, false) : null;
        }
        DockPlacement? Shrunk(DockSide s)
        {
            double avail = Available(s, main, workArea) - extra;
            bool wide = IsWide(s);
            if (avail < (wide ? WideMinHeight : NotesLayout.MinWidth)) return null;
            var r = wide ? Place(s, main, portraitW, portraitH, Math.Min(avail, wideH), false)
                         : Place(s, main, Math.Min(avail, portraitW), portraitH, wideH, false);
            return new DockPlacement(s, r, false);
        }
        // полоска — у стороны, где окно сейчас (не переносится); не помещается снаружи — поверх кромки главного
        DockPlacement Strip(DockSide s, bool auto)
        {
            var r = Place(s, main, StripSize, portraitH, StripSize, true);
            return Fits(s, r, workArea) ? new DockPlacement(s, r, false, auto) : new DockPlacement(s, Inside(s, Tab(s, r), workArea), true, auto);
        }

        var stripSide = away ? opposite : preferred;
        if (strip) return Strip(stripSide, false);

        DockPlacement? found = stick
            ? Full(preferred, extra) ?? Shrunk(preferred)
            : away
                ? Full(preferred, ReturnMargin + extra) ?? Full(opposite, extra) ?? Shrunk(opposite) ?? Full(preferred, extra) ?? Shrunk(preferred)
                : Full(preferred, extra) ?? Full(opposite, extra) ?? Shrunk(preferred) ?? Shrunk(opposite);
        if (found is { } f) return f;
        // развёрнутому места нет — полоска (сама развернётся, когда место появится)
        return Strip(stripSide, true);
    }

    /// <summary>
    /// «Шторка»: заметки свёрнуты, потому что места нет, а их развернули щелчком — окно выезжает поверх главного у его края
    /// (сбоку — своей ширины, сверху/снизу — своей высоты) и задвигается обратно, когда с него уходят.
    /// </summary>
    public static RectD Drawer(DockSide side, RectD main, double portraitW, double wideH, RectD workArea)
    {
        double w = Math.Min(portraitW, Math.Max(NotesLayout.MinWidth, main.W * 0.6));
        double h = Math.Min(Math.Clamp(wideH, WideMinHeight, WideMaxFor(workArea)), Math.Max(WideMinHeight, main.H * 0.6));
        var r = side switch
        {
            DockSide.Right => new RectD(main.Right - w, main.Y, w, main.H),
            DockSide.Left => new RectD(main.X, main.Y, w, main.H),
            DockSide.Bottom => new RectD(main.X, main.Bottom - h, main.W, h),
            _ => new RectD(main.X, main.Y, main.W, h),
        };
        return Inside(side, r, workArea);
    }

    /// <summary>Полоска, укороченная до ярлычка по центру кромки.</summary>
    static RectD Tab(DockSide side, RectD r) => IsWide(side)
        ? (r.W > TabLength ? new RectD(r.X + (r.W - TabLength) / 2, r.Y, TabLength, r.H) : r)
        : (r.H > TabLength ? new RectD(r.X, r.Y + (r.H - TabLength) / 2, r.W, TabLength) : r);

    /// <summary>Места снаружи нет: окно у края экрана со стороны стыковки (поверх главного); поперёк — как было.</summary>
    static RectD Inside(DockSide side, RectD r, RectD wa)
    {
        double x = side switch { DockSide.Right => Math.Min(r.X, wa.Right - r.W), DockSide.Left => Math.Max(r.X, wa.X), _ => r.X };
        double y = side switch { DockSide.Bottom => Math.Min(r.Y, wa.Bottom - r.H), DockSide.Top => Math.Max(r.Y, wa.Y), _ => r.Y };
        return new RectD(x, y, r.W, r.H);
    }

    /// <summary>
    /// Отрыв пристыкованного окна: пока курсор ушёл меньше чем на <see cref="Resistance"/>, окно идёт за ним
    /// втрое медленнее («держит магнит»); дальше — отрывается и идёт вместе с курсором.
    /// </summary>
    public static (double Dx, double Dy, bool Released) Resist(double dx, double dy, double threshold = Resistance)
    {
        if (Math.Sqrt(dx * dx + dy * dy) >= threshold) return (dx, dy, true);
        return (dx / 3, dy / 3, false);
    }

    /// <summary>Отрыв от широкого (верх/низ) положения: книжное окно встаёт под курсором, курсор — на его заголовке.</summary>
    public static RectD PortraitUnderCursor(double cursorX, double cursorY, double portraitW, double portraitH, double captionGrab = 16) =>
        new(cursorX - portraitW / 2, cursorY - captionGrab, portraitW, portraitH);
}
