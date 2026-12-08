using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ShotDesk.UI;

/// <summary>Состояние значка в трее: цветная точка в углу.</summary>
public enum TrayState { Normal, CameraOff, Quiet }

/// <summary>Цвета тёмного меню (палитра программы).</summary>
static class TrayPalette
{
    public static Color Panel => ThemeManager.GetColor("PanelBrush", Color.FromArgb(0x2B, 0x29, 0x25));
    public static Color Hover => ThemeManager.GetColor("Panel2Brush", Color.FromArgb(0x35, 0x32, 0x2D));
    public static Color Line => ThemeManager.GetColor("LineBrush", Color.FromArgb(0x3E, 0x3B, 0x35));
    public static Color Text => ThemeManager.GetColor("TextBrush", Color.FromArgb(0xED, 0xEA, 0xE2));
    public static Color Sub => ThemeManager.GetColor("SubBrush", Color.FromArgb(0xA9, 0xA5, 0x99));
    public static Color Accent => ThemeManager.GetColor("AccentBrush", Color.FromArgb(0x9D, 0xBB, 0xA9));
    public static Color Err => ThemeManager.GetColor("ErrBrush", Color.FromArgb(0xE5, 0x8C, 0x82));
}

sealed class DarkColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => TrayPalette.Panel;
    public override Color MenuBorder => TrayPalette.Panel;
    public override Color MenuItemBorder => TrayPalette.Hover;
    public override Color MenuItemSelected => TrayPalette.Hover;
    public override Color MenuItemSelectedGradientBegin => TrayPalette.Hover;
    public override Color MenuItemSelectedGradientEnd => TrayPalette.Hover;
    public override Color MenuItemPressedGradientBegin => TrayPalette.Hover;
    public override Color MenuItemPressedGradientMiddle => TrayPalette.Hover;
    public override Color MenuItemPressedGradientEnd => TrayPalette.Hover;
    public override Color ImageMarginGradientBegin => TrayPalette.Panel;
    public override Color ImageMarginGradientMiddle => TrayPalette.Panel;
    public override Color ImageMarginGradientEnd => TrayPalette.Panel;
    public override Color SeparatorDark => TrayPalette.Line;
    public override Color SeparatorLight => TrayPalette.Panel;
    public override Color CheckBackground => TrayPalette.Panel;
    public override Color CheckSelectedBackground => TrayPalette.Panel;
    public override Color CheckPressedBackground => TrayPalette.Panel;
}

static class MenuCorners
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Windows 11: скруглённые углы меню и рамка в цвет темы. На Windows 10 меню остаётся прямоугольным.</summary>
    public static void Apply(ToolStripDropDown dd)
    {
        if (Environment.OSVersion.Version.Build < 22000) return;
        try
        {
            int round = 2;                                  // DWMWCP_ROUND
            DwmSetWindowAttribute(dd.Handle, 33, ref round, sizeof(int));
            int border = unchecked((int)0xFFFFFFFE);   // DWMWA_COLOR_NONE: без обводки
            DwmSetWindowAttribute(dd.Handle, 34, ref border, sizeof(int));
        }
        catch { /* оформление не критично */ }
    }
}

/// <summary>Отрисовка меню: тёмный фон, светлый текст, акцентная галочка.</summary>
sealed class DarkRenderer : ToolStripProfessionalRenderer
{
    public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { /* без обводки меню */ }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Tag switch
        {
            "accent" => TrayPalette.Accent,
            "danger" => TrayPalette.Err,
            _ => e.Item.Enabled ? TrayPalette.Text : TrayPalette.Sub,
        };
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = TrayPalette.Sub;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(TrayPalette.Accent, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        float cx = r.Left + r.Width / 2f, cy = r.Top + r.Height / 2f;
        g.DrawLines(pen, new[] { new PointF(cx - 4.5f, cy), new PointF(cx - 1.5f, cy + 3.5f), new PointF(cx + 5f, cy - 3.5f) });
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var b = e.Item.Bounds;
        using var pen = new Pen(TrayPalette.Line);
        e.Graphics.DrawLine(pen, 10, b.Height / 2, b.Width - 10, b.Height / 2);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Enabled || !(e.Item.Selected || e.Item.Pressed)) return;
        var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
        using var path = RoundedRect(r, 6);
        using var brush = new SolidBrush(TrayPalette.Hover);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.FillPath(brush, path);
        // акцентная полоска слева у пункта под курсором
        using var stripe = new SolidBrush(TrayPalette.Accent);
        using var bar = RoundedRect(new Rectangle(r.Left + 1, r.Top + 6, 3, Math.Max(4, r.Height - 12)), 1);
        e.Graphics.FillPath(stripe, bar);
    }

    static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = Math.Max(2, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}

/// <summary>Значок в области уведомлений и его меню: быстрые действия без открытия окна.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _quiet, _sound, _rank, _status, _review;
    readonly Icon _baseIcon;
    IntPtr _customHandle;

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public event Action? OpenRequested;
    public event Action? NotesRequested;
    public event Action? NotesBackRequested;
    public event Action? ExitRequested;
    public event Action? NewDutyRequested;
    public event Action? NewBriefingRequested;
    public event Action? ScheduleRequested;
    public event Action? CheckCameraRequested;
    public event Action? CameraDiagRequested;
    public event Action? OpenFolderRequested;
    public event Action? SettingsRequested;
    public event Action? ReviewRequested;
    public event Action? ReportRequested;
    /// <summary>Минуты «Не мешать»; 0 — выключить.</summary>
    public event Action<int>? QuietChosen;
    public event Action? SoundToggled;
    public event Action<int>? RankChosen;

    /// <summary>Состояние меню; значения запрашиваются при каждом открытии меню.</summary>
    public Func<bool>? SoundOn { get; set; }
    public Func<int>? CurrentRank { get; set; }
    public Func<string?>? QuietText { get; set; }
    /// <summary>Верхняя строка меню (серым): состояние камеры и т.п.</summary>
    public Func<string>? StatusLine { get; set; }
    public Func<int>? ReviewCount { get; set; }

    public TrayIcon()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new DarkRenderer(),
            BackColor = TrayPalette.Panel,
            ForeColor = TrayPalette.Text,
            Font = new Font("Segoe UI", 9.75f),
            ShowImageMargin = false,
            ShowCheckMargin = true,
            Padding = new Padding(0, 4, 0, 4),
        };
        _status = new ToolStripMenuItem("ShotDesk") { Enabled = false };
        var open = new ToolStripMenuItem("Открыть ShotDesk") { Font = new Font("Segoe UI Semibold", 9.75f) };
        open.Click += (_, _) => OpenRequested?.Invoke();

        ToolStripMenuItem Item(string text, Action? onClick)
        {
            var it = new ToolStripMenuItem(text);
            it.Click += (_, _) => onClick?.Invoke();
            return it;
        }

        _quiet = new ToolStripMenuItem("Не мешать");
        foreach (var (title, minutes) in new[] { ("30 минут", 30), ("1 час", 60), ("2 часа", 120) })
        {
            var m = minutes;
            _quiet.DropDownItems.Add(Item(title, () => QuietChosen?.Invoke(m)));
        }
        _quiet.DropDownItems.Add(new ToolStripSeparator());
        _quiet.DropDownItems.Add(Item("Выключить", () => QuietChosen?.Invoke(0)));

        _sound = Item("Звук", () => SoundToggled?.Invoke());
        _sound.CheckOnClick = false;

        _rank = new ToolStripMenuItem("Ранг");
        for (int r = 1; r <= 14; r++)
        {
            var n = r;
            var it = Item(r.ToString(), () => RankChosen?.Invoke(n));
            it.Tag = n;
            _rank.DropDownItems.Add(it);
        }

        menu.Items.Add(_status);
        menu.Items.Add(open);
        menu.Items.Add(Item("Заметки", () => NotesRequested?.Invoke()));
        menu.Items.Add(Item("Сбросить положение заметок", () => NotesBackRequested?.Invoke()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Новое дежурство", () => NewDutyRequested?.Invoke()));
        menu.Items.Add(Item("Новый брифинг", () => NewBriefingRequested?.Invoke()));
        menu.Items.Add(Item("Расписание", () => ScheduleRequested?.Invoke()));
        _review = Item("На проверку", () => ReviewRequested?.Invoke());
        menu.Items.Add(_review);
        menu.Items.Add(Item("Отчёт за неделю", () => ReportRequested?.Invoke()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Проверить бодикамеру сейчас", () => CheckCameraRequested?.Invoke()));
        menu.Items.Add(Item("Проверки бодикамеры…", () => CameraDiagRequested?.Invoke()));
        menu.Items.Add(_quiet);
        menu.Items.Add(_sound);
        menu.Items.Add(_rank);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item("Папка со скриншотами", () => OpenFolderRequested?.Invoke()));
        menu.Items.Add(Item("Настройки", () => SettingsRequested?.Invoke()));
        menu.Items.Add(new ToolStripSeparator());
        var exit = Item("Выход", () => ExitRequested?.Invoke());
        exit.Tag = "danger";
        menu.Items.Add(exit);
        menu.Opening += (_, _) => { Recolor(menu); RefreshMenu(); };
        menu.HandleCreated += (_, _) => MenuCorners.Apply(menu);
        open.Tag = "accent";
        _status.Font = new Font("Segoe UI", 9f);
        foreach (ToolStripItem it in menu.Items) Pad(it);

        Icon? icon = null;
        try { icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? ""); } catch { }
        _baseIcon = icon ?? SystemIcons.Application;

        _icon = new NotifyIcon
        {
            Icon = _baseIcon,
            Text = "ShotDesk",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenRequested?.Invoke(); };
    }

    /// <summary>Тема могла смениться (день/ночь, светлая/тёмная): перекрашивает меню перед показом.</summary>
    static void Recolor(ToolStripDropDown dd)
    {
        dd.BackColor = TrayPalette.Panel; dd.ForeColor = TrayPalette.Text;
        foreach (ToolStripItem it in dd.Items)
        {
            if (it is ToolStripSeparator) continue;
            it.BackColor = TrayPalette.Panel; it.ForeColor = TrayPalette.Text;
            if (it is ToolStripMenuItem { HasDropDownItems: true } mi) Recolor(mi.DropDown);
        }
    }

    /// <summary>Единые отступы пунктов и подпунктов: меню просторнее стандартного.</summary>
    static void Pad(ToolStripItem it)
    {
        if (it is ToolStripSeparator) return;
        it.Padding = new Padding(6, 6, 6, 6);
        it.BackColor = TrayPalette.Panel;
        it.ForeColor = TrayPalette.Text;
        if (it is ToolStripMenuItem { HasDropDownItems: true } mi)
        {
            mi.DropDown.HandleCreated += (_, _) => MenuCorners.Apply(mi.DropDown);
            if (mi.DropDown is ToolStripDropDownMenu dd) { dd.ShowImageMargin = false; dd.ShowCheckMargin = true; dd.BackColor = TrayPalette.Panel; dd.Font = new Font("Segoe UI", 9.75f); }
            foreach (ToolStripItem sub in mi.DropDownItems) Pad(sub);
        }
    }

    void RefreshMenu()
    {
        _status.Text = StatusLine?.Invoke() ?? "ShotDesk";
        _status.Tag = _state == TrayState.CameraOff ? "danger" : _state == TrayState.Quiet ? "accent" : null;
        var review = ReviewCount?.Invoke() ?? 0;
        _review.Text = review > 0 ? $"На проверку ({review})" : "На проверку";
        _review.Tag = review > 0 ? "accent" : null;
        _sound.Checked = SoundOn?.Invoke() ?? true;
        var q = QuietText?.Invoke();
        _quiet.Text = q ?? "Не мешать";
        _quiet.Checked = q != null;
        var rank = CurrentRank?.Invoke() ?? 0;
        _rank.Text = rank > 0 ? $"Ранг (сейчас {rank})" : "Ранг";
        foreach (ToolStripMenuItem it in _rank.DropDownItems) it.Checked = it.Tag is int n && n == rank;
    }

    TrayState _state = TrayState.Normal;

    /// <summary>Рисует на значке цветную точку: красная — камера выключена, жёлтая — «Не мешать».</summary>
    public void SetState(TrayState state)
    {
        if (state == _state) return;
        _state = state;
        if (state == TrayState.Normal) { _icon.Icon = _baseIcon; ReleaseCustom(); return; }
        try
        {
            using var bmp = _baseIcon.ToBitmap();
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int d = Math.Max(10, bmp.Width * 5 / 11);
                var r = new Rectangle(bmp.Width - d - 1, bmp.Height - d - 1, d, d);
                using var ring = new SolidBrush(Color.FromArgb(0x12, 0x18, 0x21));
                using var fill = new SolidBrush(state == TrayState.CameraOff ? TrayPalette.Err : TrayPalette.Accent);
                g.FillEllipse(ring, Rectangle.Inflate(r, 2, 2));
                g.FillEllipse(fill, r);
            }
            var handle = bmp.GetHicon();
            _icon.Icon = Icon.FromHandle(handle);
            ReleaseCustom();
            _customHandle = handle;
        }
        catch { _icon.Icon = _baseIcon; }
    }

    void ReleaseCustom()
    {
        if (_customHandle != IntPtr.Zero) { DestroyIcon(_customHandle); _customHandle = IntPtr.Zero; }
    }

    public void SetTooltip(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

    public void Balloon(string title, string text)
    {
        try { _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        ReleaseCustom();
    }
}
