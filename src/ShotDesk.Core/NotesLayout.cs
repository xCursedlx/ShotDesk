namespace ShotDesk.Core;

/// <summary>Прямоугольник в единицах WPF (без зависимости от WPF, чтобы логику можно было проверить тестами).</summary>
public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;

    public RectD Intersect(RectD o)
    {
        double x = Math.Max(X, o.X), y = Math.Max(Y, o.Y);
        double r = Math.Min(Right, o.Right), b = Math.Min(Bottom, o.Bottom);
        return r <= x || b <= y ? default : new RectD(x, y, r - x, b - y);
    }
}

/// <summary>Сохранённые положение и размер окна.</summary>
public sealed class WindowBounds
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }

    public WindowBounds() { }
    public WindowBounds(RectD r) { Left = r.X; Top = r.Y; Width = r.W; Height = r.H; }
    public RectD Rect => new(Left, Top, Width, Height);
}

/// <summary>Размеры и размещение окна заметок: книжная ориентация, восстановление на нужном мониторе.</summary>
public static class NotesLayout
{
    public const double MinWidth = 340;   // уже — панель форматирования редактора переносится во второй ряд
    public const double MinHeight = 420;
    public const double DefaultWidth = 400;
    /// <summary>Ширина не больше 0,9 высоты — окно всегда «книжное».</summary>
    public const double MaxAspect = 0.9;
    const double Gap = 8;

    /// <summary>Наибольшая допустимая ширина при данной высоте.</summary>
    public static double MaxWidthFor(double height) => Math.Max(MinWidth, Math.Floor(height * MaxAspect));

    /// <summary>
    /// Куда поставить окно при запуске. Сохранённое место берётся, если окно хоть заметно видно на одном из мониторов
    /// (монитор могли отключить); тогда оно подвигается и ужимается в рабочую область этого монитора.
    /// Иначе — <see cref="FirstPlacement"/>.
    /// </summary>
    public static RectD Restore(WindowBounds? saved, IReadOnlyList<RectD> workAreas, RectD? main)
    {
        if (workAreas.Count == 0) return new RectD(100, 100, DefaultWidth, 640);
        if (saved is { Width: > 0, Height: > 0 })
        {
            var r = saved.Rect;
            RectD best = default; double bestArea = 0;
            foreach (var wa in workAreas)
            {
                var i = r.Intersect(wa);
                if (i.W * i.H > bestArea) { bestArea = i.W * i.H; best = wa; }
            }
            // видно меньше полоски 120×60 — окно потеряно за краем, ставим заново
            var vis = r.Intersect(best);
            if (bestArea > 0 && vis.W >= Math.Min(120, r.W) && vis.H >= Math.Min(60, r.H)) return FitInto(r, best);
        }
        return FirstPlacement(main, workAreas);
    }

    /// <summary>Окно заметно видно хотя бы на одном мониторе (не меньше полоски 120×60): иначе оно потеряно за краем или на отключённом мониторе.</summary>
    public static bool IsOnScreen(RectD r, IReadOnlyList<RectD> workAreas)
    {
        foreach (var wa in workAreas)
        {
            var v = r.Intersect(wa);
            if (v.W >= Math.Min(120, r.W) && v.H >= Math.Min(60, r.H) && v.W > 0) return true;
        }
        return false;
    }

    /// <summary>
    /// Первое открытие: высотой с главное окно, справа от него (или слева, если справа не помещается),
    /// иначе — у правого края экрана главного окна.
    /// </summary>
    public static RectD FirstPlacement(RectD? main, IReadOnlyList<RectD> workAreas)
    {
        var wa = workAreas.Count == 0 ? new RectD(0, 0, 1920, 1040) : workAreas[0];
        if (main is { } m && m.W > 0)
        {
            wa = workAreas.OrderByDescending(a => m.Intersect(a).W * m.Intersect(a).H).FirstOrDefault(wa);
            double h = Math.Clamp(m.H, MinHeight, wa.H);
            double w = Math.Min(DefaultWidth, MaxWidthFor(h));
            double top = Math.Clamp(m.Y, wa.Y, wa.Bottom - h);
            if (m.Right + Gap + w <= wa.Right) return new RectD(m.Right + Gap, top, w, h);
            if (m.X - Gap - w >= wa.X) return new RectD(m.X - Gap - w, top, w, h);
            return FitInto(new RectD(wa.Right - w - 24, top, w, h), wa);
        }
        double hh = Math.Min(wa.H - 80, 760);
        double ww = Math.Min(DefaultWidth, MaxWidthFor(hh));
        return FitInto(new RectD(wa.X + (wa.W - ww) / 2, wa.Y + (wa.H - hh) / 2, ww, hh), wa);
    }

    /// <summary>Уменьшает до рабочей области (с соблюдением книжной пропорции) и сдвигает внутрь неё.</summary>
    public static RectD FitInto(RectD r, RectD wa)
    {
        double h = Math.Clamp(r.H, Math.Min(MinHeight, wa.H), wa.H);
        double w = Math.Clamp(r.W, Math.Min(MinWidth, wa.W), Math.Min(wa.W, MaxWidthFor(h)));
        double x = Math.Clamp(r.X, wa.X, Math.Max(wa.X, wa.Right - w));
        double y = Math.Clamp(r.Y, wa.Y, Math.Max(wa.Y, wa.Bottom - h));
        return new RectD(x, y, w, h);
    }
}

/// <summary>
/// Состояние окна заметок (notes-window.json рядом с настройками): место, размер, было ли открыто.
/// Хранится отдельно от settings.json, чтобы сохранение страницы настроек не затирало его старым значением.
/// </summary>
public sealed class NotesUiState
{
    public WindowBounds? Bounds { get; set; }
    public bool Open { get; set; }
    /// <summary>Выбранная сторона стыковки (None — окно свободное).</summary>
    public DockSide Dock { get; set; }
    /// <summary>Пристыкованное окно свёрнуто в полоску.</summary>
    public bool Strip { get; set; }
    /// <summary>Книжный размер окна (сохраняется и пока оно стоит горизонтально сверху или снизу).</summary>
    public double PortraitWidth { get; set; }
    public double PortraitHeight { get; set; }
    /// <summary>Высота горизонтального окна сверху/снизу.</summary>
    public double WideHeight { get; set; } = NotesDock.WideDefaultHeight;

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true };

    public static NotesUiState Load(string path) =>
        DataRecovery.Load(path, t => System.Text.Json.JsonSerializer.Deserialize<NotesUiState>(t, Json), "Окно заметок (notes-window.json)") ?? new NotesUiState();

    public void Save(string path)
    {
        try { SafeFile.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(this, Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write("Окно заметок: не сохранено положение: " + e.Message); }
    }
}

/// <summary>Место и размер главного окна (main-window.json): окно открывается там же, где было.</summary>
public sealed class MainWindowState
{
    public WindowBounds? Bounds { get; set; }
    public bool Maximized { get; set; }

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true };

    public static MainWindowState Load(string path) =>
        DataRecovery.Load(path, t => System.Text.Json.JsonSerializer.Deserialize<MainWindowState>(t, Json), "Главное окно (main-window.json)") ?? new MainWindowState();

    public void Save(string path)
    {
        try { SafeFile.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(this, Json)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { AppLog.Write("Главное окно: не сохранено положение: " + e.Message); }
    }

    /// <summary>
    /// Сохранённое место, ужатое и подвинутое в рабочую область монитора, на котором окно было.
    /// null — сохранённого нет или монитора больше нет (окно встанет по умолчанию).
    /// </summary>
    public static RectD? Fit(WindowBounds? saved, IReadOnlyList<RectD> workAreas, double minW, double minH)
    {
        if (saved is not { Width: > 0, Height: > 0 } || workAreas.Count == 0) return null;
        var r = saved.Rect;
        RectD best = default; double bestArea = 0;
        foreach (var wa in workAreas)
        {
            var i = r.Intersect(wa);
            if (i.W * i.H > bestArea) { bestArea = i.W * i.H; best = wa; }
        }
        var vis = r.Intersect(best);
        if (bestArea <= 0 || vis.W < Math.Min(160, r.W) || vis.H < Math.Min(80, r.H)) return null;
        double w = Math.Clamp(r.W, Math.Min(minW, best.W), best.W);
        double h = Math.Clamp(r.H, Math.Min(minH, best.H), best.H);
        double x = Math.Clamp(r.X, best.X, Math.Max(best.X, best.Right - w));
        double y = Math.Clamp(r.Y, best.Y, Math.Max(best.Y, best.Bottom - h));
        return new RectD(x, y, w, h);
    }
}
