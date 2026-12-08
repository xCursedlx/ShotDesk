using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ShotDesk.Core;

namespace ShotDesk.UI;

/// <summary>
/// «Копировать для Discord»: Discord из буфера берёт либо картинку, либо текст, но не то и другое вместе.
/// Поэтому в буфер кладётся цепочка: сначала текст; как только его вставили в другой программе,
/// буфер сам меняется на первую картинку, после её вставки — на следующую и так далее.
/// Момент вставки видно двумя способами: по нажатию Ctrl+V (Shift+Insert) в другой программе и по запросу данных из буфера.
/// Одного запроса мало: при включённой истории буфера (Win+V) Windows сама забирает текст сразу после копирования
/// и потом отдаёт программам сохранённую копию, не спрашивая ShotDesk.
/// </summary>
public static class DiscordClipboard
{
    static List<Func<StepData>> _steps = new();
    static int _index;
    static DataObject? _current;
    static bool _armed;
    static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    static Action<string>? _status;
    static int _textSteps;   // 1, если первый шаг — текст (тогда картинки начинаются со второго шага)

    static DiscordClipboard()
    {
        Timer.Tick += (_, _) => { Timer.Stop(); Advance(); };
    }

    /// <summary>Шагов в цепочке (текст + картинки).</summary>
    public static int Start(string text, IReadOnlyList<BitmapSource> images, Action<string>? status)
    {
        Timer.Stop();
        _armed = false;
        _status = status;
        _steps = new();
        _textSteps = string.IsNullOrWhiteSpace(text) ? 0 : 1;
        if (_textSteps == 1) _steps.Add(() => StepData.Text(text, OnRead));
        foreach (var img in images)
        {
            var png = NotesEditor.Png(img);
            var bmp = img;
            _steps.Add(() => StepData.Image(bmp, png, OnRead));
        }
        _index = 0;
        if (_steps.Count == 0) return 0;
        Put();
        if (_steps.Count > 1) Hook(); else Unhook();
        return _steps.Count;
    }

    static void Put()
    {
        var data = _steps[_index]();
        data.Index = _index;
        _current = new DataObject(data);
        Clipboard.SetDataObject(_current, false);   // false: данные отдаются по запросу, пока программа работает
        AppLog.Write($"Discord: в буфере шаг {_index + 1} из {_steps.Count}");
    }

    /// <summary>Другая программа забрала данные текущего шага.</summary>
    static void OnRead(int index)
    {
        if (index != _index || _armed || _index + 1 >= _steps.Count) return;
        // буфер читает сама ShotDesk (или фоновые программы, пока она на переднем плане) — это не вставка
        if (IsOurForeground()) return;
        AppLog.Write($"Discord: шаг {_index + 1} вставлен в другую программу");
        _armed = true;
        Timer.Start();   // менять буфер прямо во время чтения нельзя — чуть позже
    }

    static void Advance()
    {
        _armed = false;
        try
        {
            // за это время скопировали что-то другое — цепочку бросаем, чужой буфер не трогаем
            // (владелец буфера — другая программа; свои копирования ShotDesk отменяют цепочку сами, см. Cancel)
            if (_current == null || !OwnedByUs())
            {
                AppLog.Write("Discord: буфер изменился, цепочка остановлена");
                _steps = new();
                return;
            }
            _index++;
            Put();
            if (_index + 1 >= _steps.Count) Unhook();   // последний шаг: больше следить не за чем
            int total = _steps.Count - _textSteps, number = _index - _textSteps + 1;
            _status?.Invoke(total <= 1 ? "В буфере картинка: вставьте её (Ctrl+V)." : $"В буфере картинка {number} из {total}: вставьте её (Ctrl+V).");
        }
        catch (Exception ex) { AppLog.Write("Копирование для Discord: " + ex.Message); }
    }

    /// <summary>Скопировали что-то другое в самой ShotDesk — цепочка больше не нужна.</summary>
    public static void Cancel()
    {
        Unhook();
        Timer.Stop();
        _armed = false;
        _steps = new();
        _current = null;
    }

    // ───── нажатие Ctrl+V в другой программе ─────

    static IntPtr _hook;
    static readonly LowLevelKeyboardProc HookProcRef = HookProc;   // держим ссылку, иначе сборщик мусора уберёт делегат
    static readonly DispatcherTimer HookTimeout = new() { Interval = TimeSpan.FromMinutes(5) };
    static bool _timeoutHooked;

    static void Hook()
    {
        if (!_timeoutHooked)
        {
            _timeoutHooked = true;
            HookTimeout.Tick += (_, _) => Unhook();   // забыли вставить — через 5 минут перестаём следить за клавиатурой
        }
        HookTimeout.Stop();
        HookTimeout.Start();
        if (_hook != IntPtr.Zero) return;
        _hook = SetWindowsHookEx(13, HookProcRef, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
        if (_hook == IntPtr.Zero) AppLog.Write("Discord: не удалось следить за Ctrl+V, остаётся только запрос буфера");
    }

    static void Unhook()
    {
        HookTimeout.Stop();
        if (_hook == IntPtr.Zero) return;
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    static IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && (wParam == (IntPtr)0x0100 || wParam == (IntPtr)0x0104))   // WM_KEYDOWN, WM_SYSKEYDOWN
        {
            int vk = Marshal.ReadInt32(lParam);
            bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0, shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
            if ((vk == 0x56 && ctrl) || (vk == 0x2D && shift))   // Ctrl+V, Shift+Insert
            {
                try { OnPasteKey(); } catch { }
            }
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>В другой программе нажали «вставить»: чуть позже (она успеет забрать текущее) — следующий шаг.</summary>
    static void OnPasteKey()
    {
        if (_armed || _steps.Count == 0 || _index + 1 >= _steps.Count || IsOurForeground()) return;
        AppLog.Write($"Discord: Ctrl+V в другой программе, шаг {_index + 1}");
        _armed = true;
        Timer.Start();
    }

    delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);

    static bool OwnedByUs()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        GetWindowThreadProcessId(owner, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    static bool IsOurForeground()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return false;
        GetWindowThreadProcessId(h, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    /// <summary>Данные одного шага: текст или картинка; при каждом запросе сообщает о чтении.</summary>
    sealed class StepData : IDataObject
    {
        readonly string? _text;
        readonly BitmapSource? _bmp;
        readonly byte[]? _png;
        readonly Action<int> _read;
        public int Index { get; set; }

        StepData(string? text, BitmapSource? bmp, byte[]? png, Action<int> read) { _text = text; _bmp = bmp; _png = png; _read = read; }
        public static StepData Text(string t, Action<int> read) => new(t, null, null, read);
        public static StepData Image(BitmapSource b, byte[] png, Action<int> read) => new(null, b, png, read);

        string[] Formats => _text != null
            ? new[] { DataFormats.UnicodeText, DataFormats.Text, DataFormats.StringFormat }
            : new[] { "PNG", DataFormats.Bitmap };

        public object? GetData(string format, bool autoConvert)
        {
            object? result = null;
            if (_text != null && (format == DataFormats.UnicodeText || format == DataFormats.Text || format == DataFormats.StringFormat || format == DataFormats.OemText)) result = _text;
            else if (_png != null && format == "PNG") result = new MemoryStream(_png);
            else if (_bmp != null && (format == DataFormats.Bitmap || format == DataFormats.Dib)) result = _bmp;
            if (result != null) _read(Index);
            return result;
        }
        public object? GetData(string format) => GetData(format, true);
        public object? GetData(Type format) => GetData(format.FullName ?? "", true);
        public bool GetDataPresent(string format, bool autoConvert) => Formats.Contains(format) || (_bmp != null && format == DataFormats.Dib) || (_text != null && format == DataFormats.OemText);
        public bool GetDataPresent(string format) => GetDataPresent(format, true);
        public bool GetDataPresent(Type format) => GetDataPresent(format.FullName ?? "", true);
        public string[] GetFormats(bool autoConvert) => Formats;
        public string[] GetFormats() => Formats;
        public void SetData(object data) { }
        public void SetData(string format, object data) { }
        public void SetData(Type format, object data) { }
        public void SetData(string format, object data, bool autoConvert) { }
    }
}
