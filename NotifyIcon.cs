using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SystemMania;

/// <summary>
/// An icon in Windows' notification area that can show a notification. Avalonia's own tray icon cannot do that, so this
/// talks to Windows directly. Use it from one thread that handles window messages: the interface's, or <see cref="RunLoop"/>'s.
/// </summary>
public sealed class NotifyIcon : IDisposable
{
    /// <summary>The icon was clicked with the left button.</summary>
    public event Action? Clicked;
    /// <summary>The notification itself was clicked.</summary>
    public event Action? BalloonClicked;
    /// <summary>What a right click offers.</summary>
    public List<(string Text, Action Run)> Menu { get; } = new();

    private const uint Callback = 0x8001; // WM_APP + 1
    private const int Add = 0, Modify = 1, Delete = 2;
    private const uint HasMessage = 1, HasIcon = 2, HasTip = 4, HasInfo = 16;

    private readonly WndProc _procedure; // kept, so that it is not collected while Windows holds it
    private readonly string _class = "SystemManiaTray" + Guid.NewGuid().ToString("N");
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly string _tip;
    private readonly IntPtr _icon, _window;
    private readonly bool _ownIcon;
    private bool _shown;

    public NotifyIcon(string tip)
    {
        _tip = tip;
        _procedure = Handle;
        var definition = new WNDCLASS { lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_procedure), hInstance = GetModuleHandle(null), lpszClassName = _class };
        if (RegisterClass(ref definition) == 0) throw new Win32Exception();
        _window = CreateWindowEx(0, _class, "System Mania notifications", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, definition.hInstance, IntPtr.Zero);
        if (_window == IntPtr.Zero) throw new Win32Exception();
        _ownIcon = ExtractIconEx(Environment.ProcessPath ?? "", 0, IntPtr.Zero, out _icon, 1) > 0 && _icon != IntPtr.Zero;
        if (!_ownIcon) _icon = LoadIcon(IntPtr.Zero, 32516); // Windows' own "information" icon
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(), hWnd = _window, uID = 1, uFlags = flags, uCallbackMessage = Callback, hIcon = _icon,
        szTip = Cut(_tip, 127), szInfo = "", szInfoTitle = "",
    };

    private static string Cut(string text, int length) => text.Length <= length ? text : text[..(length - 1)] + "…";

    public bool Visible
    {
        get => _shown;
        set
        {
            if (value == _shown) return;
            var data = Data(HasMessage | HasIcon | HasTip);
            bool done = Shell_NotifyIcon(value ? Add : Delete, ref data);
            _shown = value && done;
        }
    }

    /// <summary>Shows the icon with a notification beside it.</summary>
    public void Notify(string title, string text, bool warning = false)
    {
        Visible = true;
        var data = Data(HasInfo);
        data.szInfoTitle = Cut(title, 63);
        data.szInfo = Cut(text, 255);
        data.dwInfoFlags = warning ? 2u : 1u;
        Shell_NotifyIcon(Modify, ref data);
    }

    private IntPtr Handle(IntPtr window, uint message, IntPtr w, IntPtr l)
    {
        if (message == Callback)
        {
            switch ((uint)(l.ToInt64() & 0xFFFF))
            {
                case 0x0202: Clicked?.Invoke(); break;        // WM_LBUTTONUP
                case 0x0205: ShowMenu(); break;               // WM_RBUTTONUP
                case 0x0405: BalloonClicked?.Invoke(); break; // NIN_BALLOONUSERCLICK
            }
            return IntPtr.Zero;
        }
        if (message == _taskbarCreated && _shown)
        {
            // Explorer has restarted and forgotten every icon.
            _shown = false;
            Visible = true;
        }
        return DefWindowProc(window, message, w, l);
    }

    private void ShowMenu()
    {
        if (Menu.Count == 0) return;
        var menu = CreatePopupMenu();
        for (int i = 0; i < Menu.Count; i++) AppendMenu(menu, 0, i + 1, Menu[i].Text);
        GetCursorPos(out POINT at);
        SetForegroundWindow(_window); // without this the menu stays when the user clicks elsewhere
        int chosen = TrackPopupMenu(menu, 0x0100 /* return the choice */ | 0x0002 /* right button too */, at.X, at.Y, 0, _window, IntPtr.Zero);
        DestroyMenu(menu);
        if (chosen > 0) Menu[chosen - 1].Run();
    }

    public void Dispose()
    {
        Visible = false;
        DestroyWindow(_window);
        UnregisterClass(_class, GetModuleHandle(null));
        if (_ownIcon) DestroyIcon(_icon);
    }

    /// <summary>Handles this thread's messages until <see cref="EndLoop"/> is called on it, or the time is up.</summary>
    public static void RunLoop(TimeSpan longest)
    {
        SetTimer(IntPtr.Zero, 0, (uint)longest.TotalMilliseconds, IntPtr.Zero);
        while (GetMessage(out MSG message, IntPtr.Zero, 0, 0) > 0)
        {
            if (message.message == 0x0113 && message.hwnd == IntPtr.Zero) break; // WM_TIMER: time is up
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
    }

    public static void EndLoop() => PostQuitMessage(0);

    // ---------- Windows ----------

    private delegate IntPtr WndProc(IntPtr window, uint message, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")] private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "ExtractIconExW")] private static extern uint ExtractIconEx(string file, int index, IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassW", SetLastError = true)] private static extern ushort RegisterClass(ref WNDCLASS definition);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "UnregisterClassW")] private static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateWindowExW", SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string name, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "LoadIconW")] private static extern IntPtr LoadIcon(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")] private static extern bool AppendMenu(IntPtr menu, uint flags, IntPtr id, string text);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr window, IntPtr area);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT at);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint milliseconds, IntPtr procedure);
    [DllImport("user32.dll", EntryPoint = "GetMessageW")] private static extern int GetMessage(out MSG message, IntPtr window, uint first, uint last);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")] private static extern IntPtr DispatchMessage(ref MSG message);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int code);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")] private static extern IntPtr GetModuleHandle(string? name);
}
