using System.Diagnostics;
using System.Windows.Input;
using ShotDesk.Core;
using ShotDesk.Platform;
using ShotDesk.ViewModels;

namespace ShotDesk.UI;

public sealed class EnvironmentProbe : IEnvironmentProbe
{
    readonly Settings _s;
    public EnvironmentProbe(Settings s) { _s = s; }

    public bool OcrAvailable() => WinOcrRecognizer.TryCreate(_s) != null;

    public bool GameRunning(string processName)
    {
        var list = Process.GetProcessesByName(processName);
        try { return list.Length > 0; }
        finally { foreach (var p in list) p.Dispose(); }
    }

    public string ScreenInfo()
    {
        var (w, h) = ScreenCapturer.ScreenSize();
        var ratio = h == 0 ? 0 : (double)w / h;
        var shape = Math.Abs(ratio - 4.0 / 3) < 0.02 ? "4:3" : Math.Abs(ratio - 16.0 / 10) < 0.02 ? "16:10"
                  : Math.Abs(ratio - 16.0 / 9) < 0.02 ? "16:9" : "";
        return $"Основной экран {w}×{h}" + (shape.Length > 0 ? $" ({shape})" : "") + ": зоны плашек считаются в долях кадра";
    }
}

/// <summary>Автозапуск через реестр текущего пользователя.</summary>
public sealed class AutoStartAdapter : IAutoStart
{
    public bool IsEnabled { get { try { return AutoStart.IsEnabled(); } catch { return false; } } }

    public void Set(bool enabled)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) throw new InvalidOperationException("Не найден путь к программе.");
        AutoStart.Set(enabled, exe);
    }
}

/// <summary>Превращает нажатие в запись вида «Ctrl+Num7» (нужен хотя бы один модификатор).</summary>
public static class HotkeyCapture
{
    public static string? FromKey(Key key, ModifierKeys mods)
    {
        var name = KeyName(key);
        if (name == null) return null;
        var parts = new List<string>();
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(name);
        return string.Join("+", parts);
    }

    // Остальные клавиши: имена те же, что понимает HotkeyParser.
    static readonly Dictionary<Key, string> Named = new()
    {
        [Key.Insert] = "Insert", [Key.Delete] = "Delete", [Key.Home] = "Home", [Key.End] = "End",
        [Key.PageUp] = "PageUp", [Key.PageDown] = "PageDown",
        [Key.Up] = "Up", [Key.Down] = "Down", [Key.Left] = "Left", [Key.Right] = "Right", [Key.Space] = "Space",
        [Key.Multiply] = "NumMultiply", [Key.Add] = "NumAdd", [Key.Subtract] = "NumSubtract",
        [Key.Decimal] = "NumDecimal", [Key.Divide] = "NumDivide",
        [Key.OemTilde] = "`", [Key.OemMinus] = "-", [Key.OemPlus] = "=", [Key.OemOpenBrackets] = "[",
        [Key.OemCloseBrackets] = "]", [Key.OemPipe] = "\\", [Key.OemSemicolon] = ";", [Key.OemQuotes] = "'",
        [Key.OemComma] = ",", [Key.OemPeriod] = ".", [Key.OemQuestion] = "/",
    };

    static string? KeyName(Key key)
    {
        if (key >= Key.NumPad0 && key <= Key.NumPad9) return "Num" + (key - Key.NumPad0);
        if (key >= Key.F1 && key <= Key.F24) return "F" + (key - Key.F1 + 1);
        if (key >= Key.A && key <= Key.Z) return ((char)('A' + (key - Key.A))).ToString();
        if (key >= Key.D0 && key <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        return Named.TryGetValue(key, out var n) ? n : null;
    }
}
