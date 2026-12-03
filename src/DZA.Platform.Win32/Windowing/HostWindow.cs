using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using DZA.Core.Input;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Platform.Win32.Windowing;

public sealed record TrayMenuItem(string Text, Action? OnClick = null, bool Enabled = true, bool Checked = false)
{
    public static TrayMenuItem Separator { get; } = new(string.Empty);
    public bool IsSeparator => Text.Length == 0;
}

public sealed record HotKeyResult(bool Registered, int Win32Error, string Chord, int Id = 0)
{
    /// <summary>ERROR_HOTKEY_ALREADY_REGISTERED: another application owns this shortcut.</summary>
    public bool IsConflict => !Registered && Win32Error == 1409;
}

/// <summary>
/// Hidden top-level window that owns the tray icon, global hotkeys and the cross-thread post queue.
/// Hotkeys are registered with RegisterHotKey (never a keyboard hook) and a failed registration is
/// reported, never silently overridden.
/// </summary>
public sealed unsafe class HostWindow : NativeWindow
{
    private const string ClassName = "DZAWinMac.HostWindow";
    private const uint TrayCallback = 0x8000 + 1;        // WM_APP + 1
    private const uint PostQueueMessage = 0x8000 + 2;    // WM_APP + 2
    private const uint TrayId = 1;

    private readonly ConcurrentQueue<Action> _posted = new();
    private readonly Dictionary<int, Action> _hotKeys = [];
    private readonly uint _taskbarCreated;
    private int _nextHotKeyId = 0xB000;
    private Func<IReadOnlyList<TrayMenuItem>>? _menuProvider;
    private string _tooltip = string.Empty;
    private nint _icon;
    private bool _trayAdded;

    public HostWindow()
    {
        // Registering the broadcast "TaskbarCreated" message lets us re-add the tray icon after Explorer restarts.
        _taskbarCreated = PInvoke.RegisterWindowMessage("TaskbarCreated");
        CreateNative(ClassName, WINDOW_STYLE.WS_POPUP, WINDOW_EX_STYLE.WS_EX_TOOLWINDOW, 0, 0, 0, 0);
    }

    public event Action? DisplayChanged;
    public event Action? SessionEnding;

    /// <summary>Thread-safe: queues an action to run on the UI thread.</summary>
    public void Post(Action action)
    {
        _posted.Enqueue(action);
        PInvoke.PostMessage(Handle, PostQueueMessage, 0, 0);
    }

    public HotKeyResult RegisterHotKey(KeyChord chord, Action handler)
    {
        var id = _nextHotKeyId++;
        var mods = HOT_KEY_MODIFIERS.MOD_NOREPEAT;
        if (chord.Modifiers.HasFlag(KeyModifiers.Alt)) mods |= HOT_KEY_MODIFIERS.MOD_ALT;
        if (chord.Modifiers.HasFlag(KeyModifiers.Control)) mods |= HOT_KEY_MODIFIERS.MOD_CONTROL;
        if (chord.Modifiers.HasFlag(KeyModifiers.Shift)) mods |= HOT_KEY_MODIFIERS.MOD_SHIFT;
        if (chord.Modifiers.HasFlag(KeyModifiers.Win)) mods |= HOT_KEY_MODIFIERS.MOD_WIN;

        if (!PInvoke.RegisterHotKey(Handle, id, mods, (uint)chord.VirtualKey))
        {
            return new HotKeyResult(false, Marshal.GetLastWin32Error(), chord.Format());
        }
        _hotKeys[id] = handler;
        return new HotKeyResult(true, 0, chord.Format(), id);
    }

    /// <summary>Releases one shortcut so other applications can use it again.</summary>
    public void UnregisterHotKey(int id)
    {
        if (_hotKeys.Remove(id))
        {
            PInvoke.UnregisterHotKey(Handle, id);
        }
    }

    /// <summary>Unregisters every shortcut; called when macOS mode is disabled.</summary>
    public void UnregisterAllHotKeys()
    {
        foreach (var id in _hotKeys.Keys)
        {
            PInvoke.UnregisterHotKey(Handle, id);
        }
        _hotKeys.Clear();
    }

    public int RegisteredHotKeyCount => _hotKeys.Count;

    public void ShowTrayIcon(string tooltip, nint icon, Func<IReadOnlyList<TrayMenuItem>> menuProvider)
    {
        _tooltip = tooltip;
        _icon = icon;
        _menuProvider = menuProvider;
        AddTrayIcon();
    }

    public void UpdateTooltip(string tooltip)
    {
        _tooltip = tooltip;
        if (_trayAdded)
        {
            SendTray(NOTIFY_ICON_MESSAGE.NIM_MODIFY);
        }
    }

    public void RemoveTrayIcon()
    {
        if (_trayAdded)
        {
            SendTray(NOTIFY_ICON_MESSAGE.NIM_DELETE);
            _trayAdded = false;
        }
    }

    internal override LRESULT OnMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            _trayAdded = false;
            AddTrayIcon();   // Explorer restarted: our tray icon was dropped, put it back.
            return (LRESULT)0;
        }

        switch (msg)
        {
            case var m when m == PInvoke.WM_HOTKEY:
                if (_hotKeys.TryGetValue((int)wParam.Value, out var handler))
                {
                    handler();
                }
                return (LRESULT)0;

            case PostQueueMessage:
                while (_posted.TryDequeue(out var action))
                {
                    action();
                }
                return (LRESULT)0;

            case TrayCallback:
                // lParam low word carries the mouse message (NOTIFYICON_VERSION 0 behaviour).
                var mouse = (uint)(lParam.Value & 0xFFFF);
                if (mouse == PInvoke.WM_RBUTTONUP || mouse == PInvoke.WM_CONTEXTMENU || mouse == PInvoke.WM_LBUTTONUP)
                {
                    ShowMenu();
                }
                return (LRESULT)0;

            case var m when m == PInvoke.WM_DISPLAYCHANGE:
                DisplayChanged?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_QUERYENDSESSION:
                return (LRESULT)1; // never block logoff/shutdown

            case var m when m == PInvoke.WM_ENDSESSION:
                if (wParam.Value != 0)
                {
                    SessionEnding?.Invoke();
                }
                return (LRESULT)0;
        }
        return base.OnMessage(hwnd, msg, wParam, lParam);
    }

    private void AddTrayIcon()
    {
        if (_menuProvider is null)
        {
            return;
        }
        _trayAdded = SendTray(NOTIFY_ICON_MESSAGE.NIM_ADD);
    }

    private bool SendTray(NOTIFY_ICON_MESSAGE message)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = Handle,
            uID = TrayId,
            uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP,
            uCallbackMessage = TrayCallback,
            hIcon = new HICON((void*)_icon),
        };
        var tip = _tooltip.Length > 120 ? _tooltip[..120] : _tooltip;
        for (var i = 0; i < tip.Length; i++)
        {
            data.szTip[i] = tip[i];
        }
        return PInvoke.Shell_NotifyIcon(message, in data);
    }

    private void ShowMenu()
    {
        if (_menuProvider is null)
        {
            return;
        }
        ShowPopup(_menuProvider());
    }

    /// <summary>Shows a native context menu at the cursor (used by the Dock). Blocks until the user picks or dismisses it.</summary>
    public void ShowPopup(IReadOnlyList<TrayMenuItem> items) => ShowPopupCore(items, null, bottomAligned: true);

    /// <summary>Shows a native menu with its top-left corner at the given screen position (used by the menu bar).</summary>
    public void ShowPopupAt(IReadOnlyList<TrayMenuItem> items, int screenX, int screenY) =>
        ShowPopupCore(items, (screenX, screenY), bottomAligned: false);

    private void ShowPopupCore(IReadOnlyList<TrayMenuItem> items, (int X, int Y)? at, bool bottomAligned)
    {
        var menu = PInvoke.CreatePopupMenu();
        if (menu.IsNull)
        {
            return;
        }
        try
        {
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.IsSeparator)
                {
                    PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, (PCWSTR)null);
                    continue;
                }
                var flags = MENU_ITEM_FLAGS.MF_STRING;
                if (!item.Enabled) flags |= MENU_ITEM_FLAGS.MF_GRAYED;
                if (item.Checked) flags |= MENU_ITEM_FLAGS.MF_CHECKED;
                fixed (char* text = item.Text)
                {
                    PInvoke.AppendMenu(menu, flags, (nuint)(i + 1), text);
                }
            }

            System.Drawing.Point pt;
            if (at is { } fixedAt)
            {
                pt = new System.Drawing.Point(fixedAt.X, fixedAt.Y);
            }
            else
            {
                PInvoke.GetCursorPos(out pt);
            }
            // Documented requirement: the owner window must be foreground or the menu will not dismiss on outside click.
            PInvoke.SetForegroundWindow(Handle);
            var selected = PInvoke.TrackPopupMenuEx(menu,
                (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON |
                    (bottomAligned ? TRACK_POPUP_MENU_FLAGS.TPM_BOTTOMALIGN : TRACK_POPUP_MENU_FLAGS.TPM_TOPALIGN)),
                pt.X, pt.Y, Handle, null);
            PInvoke.PostMessage(Handle, PInvoke.WM_NULL, 0, 0);

            var index = (int)selected.Value - 1;
            if (index >= 0 && index < items.Count)
            {
                items[index].OnClick?.Invoke();
            }
        }
        finally
        {
            PInvoke.DestroyMenu(menu);
        }
    }

    protected override void OnDestroyed()
    {
        RemoveTrayIcon();
        base.OnDestroyed();
    }
}
