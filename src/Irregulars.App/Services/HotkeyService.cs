using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Irregulars.App.Services;

/// <summary>System-wide hotkeys (work while the game has focus) via RegisterHotKey.</summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<int, Action> _handlers = new();
    private HwndSource? _source;
    private int _nextId = 0x5100;

    /// <summary>Must be called once the main window has a handle.</summary>
    public void Attach(IntPtr hwnd)
    {
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(WndProc);
    }

    /// <summary>Register e.g. "Ctrl+Alt+M". Returns null if the text is invalid or the combo is taken.</summary>
    public IDisposable? Register(string gesture, Action handler)
    {
        if (_source is null || !TryParse(gesture, out var mods, out var key)) return null;
        var id = _nextId++;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (!RegisterHotKey(_source.Handle, id, mods | 0x4000 /* MOD_NOREPEAT */, vk)) return null;
        _handlers[id] = handler;
        return new Registration(this, id);
    }

    public static bool TryParse(string gesture, out uint mods, out Key key)
    {
        mods = 0;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(gesture)) return false;
        foreach (var part in gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default:
                    if (!Enum.TryParse(part, true, out key))
                    {
                        // Allow "1" for the D1 key.
                        if (part.Length == 1 && char.IsDigit(part[0])) key = Key.D0 + (part[0] - '0');
                        else return false;
                    }
                    break;
            }
        }
        return key != Key.None;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _handlers.TryGetValue(wParam.ToInt32(), out var h))
        {
            h();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void Unregister(int id)
    {
        if (_source is not null) UnregisterHotKey(_source.Handle, id);
        _handlers.Remove(id);
    }

    public void Dispose()
    {
        foreach (var id in _handlers.Keys.ToList()) Unregister(id);
        _source?.RemoveHook(WndProc);
    }

    private sealed class Registration(HotkeyService owner, int id) : IDisposable
    {
        public void Dispose() => owner.Unregister(id);
    }
}
