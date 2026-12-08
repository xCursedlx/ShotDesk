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
/// Момент вставки — нажатие Ctrl+V (Shift+Insert) в другой программе.
/// Запрос данных из буфера вставкой не считается: буфер читают и без вставки (фоновые программы, переключение окон),
/// из-за этого текст сменялся картинкой раньше времени. Запрос учитывается, только если перехват клавиш поставить не удалось.
/// </summary>
public static class DiscordClipboard
{
    static List<Func<StepData>> _steps = new();
    static int _index;
    static DataObject? _current;
    static bool _armed;
    static bool _byRead;   // перехват не встал — остаётся судить по запросу буфера
    // программа должна успеть забрать текущее до смены буфера
    static readonly DispatcherTimer Timer = new() { Interval = TimeSpan.FromMilliseconds(600) };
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
        if (_steps.Count == 0) { Unhook(); return 0; }
        // перехват ставится до того, как данные окажутся в буфере: их могут запросить сразу
        if (_steps.Count > 1) _byRead = !Hook(); else Unhook();
        Put();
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

    /// <summary>Другая программа забрала данные текущего шага. Учитывается только без перехвата клавиш.</summary>
    static void OnRead(int index)
    {
        if (!_byRead || index != _index || _armed || _index + 1 >= _steps.Count) return;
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
    // Низкоуровневый перехват Windows вызывает в потоке, который его поставил, и каждое нажатие во всей системе ждёт ответа.
    // Поэтому у него свой поток с циклом сообщений: занятый интерфейс ShotDesk не тормозит ввод в игре и Discord.

    static uint _hookThreadId;   // 0 — перехвата нет
    static Dispatcher? _ui;
    static readonly DispatcherTimer HookTimeout = new() { Interval = TimeSpan.FromMinutes(5) };
    static bool _timeoutHooked;

    static bool Hook()
    {
        if (!_timeoutHooked)
        {
            _timeoutHooked = true;
            // забыли вставить — через 5 минут перестаём следить за клавиатурой и бросаем цепочку
            HookTimeout.Tick += (_, _) => { Unhook(); _steps = new(); };
        }
        HookTimeout.Stop();
        HookTimeout.Start();
        if (_hookThreadId != 0) return true;

        _ui = Dispatcher.CurrentDispatcher;
        uint id = 0;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            var keys = new PasteKeys();
            IntPtr hook = IntPtr.Zero;
            LowLevelKeyboardProc proc = (code, wParam, lParam) =>
            {
                try
                {
                    if (code >= 0)
                    {
                        int msg = (int)wParam;
                        bool down = msg == 0x0100 || msg == 0x0104, up = msg == 0x0101 || msg == 0x0105;   // WM_(SYS)KEYDOWN, WM_(SYS)KEYUP
                        if (down || up)
                        {
                            bool ctrl = (GetAsyncKeyState(0x11) & 0x8000) != 0, shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
                            if (keys.IsPaste(Marshal.ReadInt32(lParam), down, ctrl, shift) && !IsOurForeground())
                                _ui?.BeginInvoke(new Action(OnPasteKey));
                        }
                    }
                }
                catch { }
                return CallNextHookEx(hook, code, wParam, lParam);
            };
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);   // создаёт очередь сообщений потока до того, как в неё напишут
            hook = SetWindowsHookEx(13, proc, GetModuleHandle(null), 0);   // WH_KEYBOARD_LL
            if (hook != IntPtr.Zero) id = GetCurrentThreadId();
            ready.Set();
            if (hook == IntPtr.Zero) return;
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWindowsHookEx(hook);
            GC.KeepAlive(proc);
        }) { IsBackground = true, Name = "Discord: Ctrl+V" };
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(2));
        _hookThreadId = id;
        if (id == 0) AppLog.Write("Discord: не удалось следить за Ctrl+V, остаётся только запрос буфера");
        return id != 0;
    }

    static void Unhook()
    {
        HookTimeout.Stop();
        if (_hookThreadId == 0) return;
        PostThreadMessage(_hookThreadId, 0x0012, IntPtr.Zero, IntPtr.Zero);   // WM_QUIT: поток снимет перехват и завершится
        _hookThreadId = 0;
    }

    /// <summary>В другой программе нажали «вставить»: чуть позже (она успеет забрать текущее) — следующий шаг.</summary>
    static void OnPasteKey()
    {
        if (_armed || _steps.Count == 0 || _index + 1 >= _steps.Count) return;   // окно проверено в потоке перехвата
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
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] static extern int GetMessage(out Msg msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll", EntryPoint = "PeekMessageW")] static extern bool PeekMessage(out Msg msg, IntPtr hWnd, uint min, uint max, uint remove);
    [DllImport("user32.dll", EntryPoint = "PostThreadMessageW")] static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }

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
