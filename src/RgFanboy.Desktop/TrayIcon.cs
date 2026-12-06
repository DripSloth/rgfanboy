using System.Runtime.InteropServices;

namespace RGfanboy_Desktop;

internal sealed class TrayIcon : IDisposable
{
    internal const uint CallbackMessage = 0x8001;
    private const uint IconId = 1;
    private const uint NotifyAdd = 0;
    private const uint NotifyDelete = 2;
    private const uint NotifySetFocus = 3;
    private const uint NotifySetVersion = 4;
    private const uint ContextMenu = 0x007B;
    private const uint Select = 0x0400;
    private const uint KeySelect = 0x0401;
    private const uint OpenCommand = 1;
    private const uint StopCommand = 2;
    private const uint ExitCommand = 3;
    private readonly nint window;
    private readonly nint image;
    private readonly SubclassProcedure callback;
    private readonly uint shellRestart;
    private readonly Func<bool> canStop;
    private readonly Func<string> quitLabel;
    private readonly Action show;
    private readonly Action stop;
    private readonly Action exit;
    private readonly Action<bool> availabilityChanged;
    private readonly bool subclassInstalled;
    private bool disposed;
    private NotifyIconData data;

    internal TrayIcon(nint window, string iconFile, Func<bool> canStop, Func<string> quitLabel,
        Action show, Action stop, Action exit, Action<bool> availabilityChanged)
    {
        this.window = window;
        this.canStop = canStop;
        this.quitLabel = quitLabel;
        this.show = show;
        this.stop = stop;
        this.exit = exit;
        this.availabilityChanged = availabilityChanged;
        callback = HandleMessage;
        shellRestart = RegisterWindowMessageW("TaskbarCreated");
        const uint ImageIcon = 1;
        const uint LoadFromFile = 0x0010;
        const uint DefaultSize = 0x0040;
        image = LoadImageW(0, iconFile, ImageIcon, 0, 0, LoadFromFile | DefaultSize);

        data = new NotifyIconData
        {
            Size = (uint)Marshal.SizeOf<NotifyIconData>(),
            Window = window,
            Id = IconId,
            Flags = 0x01 | 0x02 | 0x04 | 0x80, // Message, icon, tip and standard tooltip.
            Callback = CallbackMessage,
            Icon = image,
            Tip = "RGfanboy",
            Info = "",
            InfoTitle = "",
            Version = 4
        };
        // Explorer normally runs at medium integrity. Accept only this icon's
        // notification and the shell's taskbar recreation broadcast.
        const uint AllowMessage = 1;
        subclassInstalled = image != 0 &&
            ChangeWindowMessageFilterEx(window, CallbackMessage, AllowMessage, 0) &&
            shellRestart != 0 && ChangeWindowMessageFilterEx(window, shellRestart, AllowMessage, 0) &&
            SetWindowSubclass(window, callback, 1, 0);
        if (subclassInstalled)
            RegisterIcon();
    }

    internal bool IsRegistered { get; private set; }

    private void RegisterIcon()
    {
        IsRegistered = Shell_NotifyIconW(NotifyAdd, ref data);
        if (IsRegistered && !Shell_NotifyIconW(NotifySetVersion, ref data))
        {
            Shell_NotifyIconW(NotifyDelete, ref data);
            IsRegistered = false;
        }
    }

    private nint HandleMessage(nint hwnd, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        if (message == shellRestart && shellRestart != 0)
        {
            RegisterIcon();
            availabilityChanged(IsRegistered);
        }
        else if (message == CallbackMessage && IsRegistered && ((uint)lParam >> 16) == IconId)
        {
            uint notification = (uint)lParam & 0xFFFF;
            if (notification is Select or KeySelect)
                show();
            else if (notification == ContextMenu)
                ShowMenu(unchecked((short)(wParam & 0xFFFF)), unchecked((short)((wParam >> 16) & 0xFFFF)));
            return 0;
        }

        return DefSubclassProc(hwnd, message, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0)
            return;
        try
        {
            AppendMenuW(menu, 0, OpenCommand, "&Show RGfanboy");
            AppendMenuW(menu, canStop() ? 0u : 1u, StopCommand, "S&top hardware operations");
            AppendMenuW(menu, 0x0800, 0, null);
            AppendMenuW(menu, 0, ExitCommand, quitLabel());
            SetForegroundWindow(window);

            const uint ReturnCommand = 0x0100;
            const uint NoNotify = 0x0080;
            const uint RightButton = 0x0002;
            uint command = TrackPopupMenuEx(menu, ReturnCommand | NoNotify | RightButton, x, y, window, 0);
            PostMessageW(window, 0, 0, 0);
            switch (command)
            {
                case OpenCommand: show(); break;
                case StopCommand: stop(); break;
                case ExitCommand: exit(); break;
                default: Shell_NotifyIconW(NotifySetFocus, ref data); break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (IsRegistered)
            Shell_NotifyIconW(NotifyDelete, ref data);
        IsRegistered = false;
        if (subclassInstalled)
            RemoveWindowSubclass(window, callback, 1);
        if (image != 0)
            DestroyIcon(image);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        internal uint Size;
        internal nint Window;
        internal uint Id;
        internal uint Flags;
        internal uint Callback;
        internal nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string Tip;
        internal uint State;
        internal uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        internal string InfoTitle;
        internal uint InfoFlags;
        internal Guid Item;
        internal nint BalloonIcon;
    }

    private delegate nint SubclassProcedure(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint message, ref NotifyIconData data);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(nint window, SubclassProcedure procedure, nuint id, nuint reference);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProcedure procedure, nuint id);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint filterInfo);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadImageW(nint instance, string name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);
}
