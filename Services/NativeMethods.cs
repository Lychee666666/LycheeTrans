using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SnapTrans.Services;

public static class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    public const int WH_KEYBOARD_LL = 13;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_KEYUP = 0x0101;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_SYSKEYUP = 0x0105;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    public static extern uint GetDpiForSystem();

    public static double GetSystemDpiScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 96 && dpi <= 480) return dpi / 96.0;
        }
        catch { }
        return 1.0;
    }

    [DllImport("user32.dll")]
    public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    public static extern short GetAsyncKeyState(int vKey);

    public delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    public static extern IntPtr GetModuleHandle(string? lpModuleName);

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

    private const uint MOUSEEVENTF_WHEEL = 0x0800;

    public static void ScrollWheelDownAt(int screenX, int screenY, int notches = 4)
    {
        SetCursorPos(screenX, screenY);
        mouse_event(MOUSEEVENTF_WHEEL, 0, 0, -120 * notches, UIntPtr.Zero);
    }

    // ===== Window enumeration & bounds for smart window auto-snap =====
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    public static List<System.Drawing.Rectangle> GetVisibleTopLevelWindowRects(IntPtr excludeHwnd)
    {
        var rects = new List<System.Drawing.Rectangle>();
        EnumWindows((hWnd, _) =>
        {
            if (hWnd == excludeHwnd || !IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            int exStyle = GetWindowLong(hWnd, GWL_EXSTYLE);
            if ((exStyle & WS_EX_TOOLWINDOW) != 0) return true;

            if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;

            RECT r;
            if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out r, Marshal.SizeOf<RECT>()) != 0)
            {
                if (!GetWindowRect(hWnd, out r)) return true;
            }
            if (r.Width >= 60 && r.Height >= 40)
            {
                rects.Add(new System.Drawing.Rectangle(r.Left, r.Top, r.Width, r.Height));
            }
            return true;
        }, IntPtr.Zero);
        return rects;
    }

    public static void SetWindowClickThrough(IntPtr hwnd, bool enable)
    {
        int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
        if (enable) ex |= WS_EX_TRANSPARENT;
        else ex &= ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, ex);
    }

    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const byte VK_SHIFT = 0x10;
    private const byte VK_CONTROL = 0x11;
    private const byte VK_MENU = 0x12;
    private const byte VK_LSHIFT = 0xA0;
    private const byte VK_RSHIFT = 0xA1;
    private const byte VK_LCONTROL = 0xA2;
    private const byte VK_RCONTROL = 0xA3;
    private const byte VK_LMENU = 0xA4;
    private const byte VK_RMENU = 0xA5;
    private const byte VK_LWIN = 0x5B;
    private const byte VK_RWIN = 0x5C;
    private const byte VK_C = 0x43;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>
    /// Releases any currently held hotkey modifiers (Alt/Shift/Win) before sending Ctrl+C,
    /// fixing Alt+Q selection translation sending Ctrl+Alt+C instead of Ctrl+C.
    /// </summary>
    public static void SendCtrlC()
    {
        byte[] releaseList = { VK_MENU, VK_LMENU, VK_RMENU, VK_SHIFT, VK_LSHIFT, VK_RSHIFT, VK_LWIN, VK_RWIN };
        foreach (var vk in releaseList)
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(VK_C, 0, 0, UIntPtr.Zero);
        keybd_event(VK_C, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    // ===== Bidirectional Virtual-Key <-> Canonical Display Name Mapping =====
    private static readonly Dictionary<uint, string> SpecialVkToName = new()
    {
        [0x09] = "Tab",
        [0x0D] = "Enter",
        [0x13] = "Pause",
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "Left",
        [0x26] = "Up",
        [0x27] = "Right",
        [0x28] = "Down",
        [0x2C] = "PrintScreen",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0x6A] = "Num*",
        [0x6B] = "Num+",
        [0x6D] = "Num-",
        [0x6E] = "Num.",
        [0x6F] = "Num/",
        [0x91] = "ScrollLock",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'"
    };

    private static readonly Dictionary<string, uint> NameAliasesToVk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TAB"] = 0x09,
        ["ENTER"] = 0x0D,
        ["RETURN"] = 0x0D,
        ["PAUSE"] = 0x13,
        ["SPACE"] = 0x20,
        ["PAGEUP"] = 0x21,
        ["PRIOR"] = 0x21,
        ["PGUP"] = 0x21,
        ["PAGEDOWN"] = 0x22,
        ["NEXT"] = 0x22,
        ["PGDN"] = 0x22,
        ["END"] = 0x23,
        ["HOME"] = 0x24,
        ["LEFT"] = 0x25,
        ["UP"] = 0x26,
        ["RIGHT"] = 0x27,
        ["DOWN"] = 0x28,
        ["PRINTSCREEN"] = 0x2C,
        ["PRTSC"] = 0x2C,
        ["SNAPSHOT"] = 0x2C,
        ["INSERT"] = 0x2D,
        ["INS"] = 0x2D,
        ["DELETE"] = 0x2E,
        ["DEL"] = 0x2E,
        ["SCROLLLOCK"] = 0x91,
        ["SCROLL"] = 0x91,
        ["NUM*"] = 0x6A,
        ["MULTIPLY"] = 0x6A,
        ["NUM+"] = 0x6B,
        ["ADD"] = 0x6B,
        ["NUM-"] = 0x6D,
        ["SUBTRACT"] = 0x6D,
        ["NUM."] = 0x6E,
        ["DECIMAL"] = 0x6E,
        ["NUM/"] = 0x6F,
        ["DIVIDE"] = 0x6F,
        [";"] = 0xBA,
        ["OEM1"] = 0xBA,
        ["OEMSEMICOLON"] = 0xBA,
        ["="] = 0xBB,
        ["OEMPLUS"] = 0xBB,
        [","] = 0xBC,
        ["OEMCOMMA"] = 0xBC,
        ["-"] = 0xBD,
        ["OEMMINUS"] = 0xBD,
        ["."] = 0xBE,
        ["OEMPERIOD"] = 0xBE,
        ["/"] = 0xBF,
        ["OEM2"] = 0xBF,
        ["OEMQUESTION"] = 0xBF,
        ["`"] = 0xC0,
        ["~"] = 0xC0,
        ["OEM3"] = 0xC0,
        ["OEMTILDE"] = 0xC0,
        ["["] = 0xDB,
        ["OEM4"] = 0xDB,
        ["OEMOPENBRACKETS"] = 0xDB,
        ["\\"] = 0xDC,
        ["OEM5"] = 0xDC,
        ["OEMPIPE"] = 0xDC,
        ["]"] = 0xDD,
        ["OEM6"] = 0xDD,
        ["OEMCLOSEBRACKETS"] = 0xDD,
        ["'"] = 0xDE,
        ["OEM7"] = 0xDE,
        ["OEMQUOTES"] = 0xDE
    };

    public static bool IsModifierVk(uint vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;

    public static bool IsAllowedStandaloneGlobalKey(uint vk) =>
        (vk >= 0x70 && vk <= 0x87) || vk is 0x2C or 0x13 or 0x2D or 0x91;

    public static string? VirtualKeyToDisplayName(uint vk)
    {
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString(); // A-Z
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString(); // 0-9
        if (vk >= 0x70 && vk <= 0x87) return $"F{vk - 0x70 + 1}";   // F1-F24
        if (vk >= 0x60 && vk <= 0x69) return $"Num{vk - 0x60}";     // Num0-Num9
        if (SpecialVkToName.TryGetValue(vk, out var name)) return name;
        return null;
    }

    public static bool TryParseHotkey(string hotkey, out uint modifiers, out uint vk)
        => TryParseHotkey(hotkey, out modifiers, out vk, out _);

    public static bool TryParseHotkey(string hotkey, out uint modifiers, out uint vk, out string canonical)
    {
        modifiers = MOD_NOREPEAT;
        vk = 0;
        canonical = "";
        if (string.IsNullOrWhiteSpace(hotkey)) return false;

        bool hasWin = false, hasCtrl = false, hasAlt = false, hasShift = false;
        var rawTokens = hotkey.Split('+', StringSplitOptions.TrimEntries);

        for (int i = 0; i < rawTokens.Length; i++)
        {
            var raw = rawTokens[i];
            if (string.IsNullOrEmpty(raw))
            {
                // Handle literal "+" key like "Ctrl++"
                if (i == rawTokens.Length - 1 && hotkey.EndsWith("++"))
                    raw = "=";
                else
                    continue;
            }

            var p = raw.ToUpperInvariant();
            switch (p)
            {
                case "CTRL":
                case "CONTROL":
                    modifiers |= MOD_CONTROL;
                    hasCtrl = true;
                    break;
                case "ALT":
                case "MENU":
                    modifiers |= MOD_ALT;
                    hasAlt = true;
                    break;
                case "SHIFT":
                    modifiers |= MOD_SHIFT;
                    hasShift = true;
                    break;
                case "WIN":
                case "WINDOWS":
                case "SUPER":
                case "META":
                    modifiers |= MOD_WIN;
                    hasWin = true;
                    break;
                default:
                    if (vk != 0) return false; // More than one primary key -> invalid
                    if (p.Length == 1 && ((p[0] >= 'A' && p[0] <= 'Z') || (p[0] >= '0' && p[0] <= '9')))
                    {
                        vk = (uint)p[0];
                    }
                    else if (p.Length == 2 && p[0] == 'D' && char.IsDigit(p[1]))
                    {
                        vk = (uint)p[1];
                    }
                    else if (p.StartsWith("NUMPAD") && p.Length == 7 && char.IsDigit(p[6]))
                    {
                        vk = 0x60u + (uint)(p[6] - '0');
                    }
                    else if (p.StartsWith("NUM") && p.Length == 4 && char.IsDigit(p[3]))
                    {
                        vk = 0x60u + (uint)(p[3] - '0');
                    }
                    else if (p.StartsWith("F") && int.TryParse(p[1..], out int fNum) && fNum >= 1 && fNum <= 24)
                    {
                        vk = 0x70u + (uint)(fNum - 1);
                    }
                    else if (NameAliasesToVk.TryGetValue(p, out var mapped))
                    {
                        vk = mapped;
                    }
                    else if (Enum.TryParse<Keys>(raw, true, out var key) && key != Keys.None)
                    {
                        uint parsed = (uint)(key & Keys.KeyCode);
                        if (!IsModifierVk(parsed)) vk = parsed;
                    }
                    else
                    {
                        return false;
                    }
                    break;
            }
        }

        if (vk == 0) return false;
        bool hasAnyMod = hasWin || hasCtrl || hasAlt || hasShift;
        if (!hasAnyMod && !IsAllowedStandaloneGlobalKey(vk)) return false;

        var keyLabel = VirtualKeyToDisplayName(vk);
        if (string.IsNullOrEmpty(keyLabel)) return false;

        var parts = new List<string>(5);
        if (hasWin) parts.Add("Win");
        if (hasCtrl) parts.Add("Ctrl");
        if (hasAlt) parts.Add("Alt");
        if (hasShift) parts.Add("Shift");
        parts.Add(keyLabel);
        canonical = string.Join("+", parts);
        return true;
    }
}

/// <summary>
/// Focused-only low-level keyboard hook for bulletproof global hotkey recording.
/// Immune to Chinese IME, WPF Alt-menu trapping, and Windows Shell Win+... interception.
/// </summary>
public sealed class HotkeyRecorderHook : IDisposable
{
    private IntPtr _hookId = IntPtr.Zero;
    private NativeMethods.LowLevelKeyboardProc? _proc;
    private bool _winDown, _ctrlDown, _altDown, _shiftDown;
    private bool _active;

    public event Action<string>? LivePreviewChanged;
    public event Action<string>? HotkeyRecorded;
    public event Action? RecordingCancelled;
    public event Action? HotkeyCleared;
    public event Action<string>? ValidationWarning;

    public bool IsActive => _active;

    public void Start()
    {
        if (_active) return;
        _winDown = (NativeMethods.GetAsyncKeyState(0x5B) & 0x8000) != 0 || (NativeMethods.GetAsyncKeyState(0x5C) & 0x8000) != 0;
        _ctrlDown = (NativeMethods.GetAsyncKeyState(0x11) & 0x8000) != 0;
        _altDown = (NativeMethods.GetAsyncKeyState(0x12) & 0x8000) != 0;
        _shiftDown = (NativeMethods.GetAsyncKeyState(0x10) & 0x8000) != 0;

        _proc = HookCallback;
        IntPtr hMod = IntPtr.Zero;
        try
        {
            using var curProc = Process.GetCurrentProcess();
            using var curMod = curProc.MainModule;
            if (curMod != null) hMod = NativeMethods.GetModuleHandle(curMod.ModuleName);
        }
        catch { }

        _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, hMod, 0);
        if (_hookId == IntPtr.Zero && hMod != IntPtr.Zero)
            _hookId = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
        _active = _hookId != IntPtr.Zero;
    }

    public void Stop()
    {
        _active = false;
        if (_hookId != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hookId);
            _hookId = IntPtr.Zero;
        }
        _proc = null;
        _winDown = _ctrlDown = _altDown = _shiftDown = false;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _active)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
            uint vk = info.vkCode;
            bool isDown = msg == NativeMethods.WM_KEYDOWN || msg == NativeMethods.WM_SYSKEYDOWN;
            bool isUp = msg == NativeMethods.WM_KEYUP || msg == NativeMethods.WM_SYSKEYUP;

            // Track modifier states reliably
            if (vk is 0x5B or 0x5C)
            {
                _winDown = isDown;
                if (isDown || isUp) EmitModifierPreview();
                return (IntPtr)1; // Prevent Start Menu from popping up while recording Win+...
            }
            if (vk is 0x11 or 0xA2 or 0xA3)
            {
                _ctrlDown = isDown;
                if (isDown || isUp) EmitModifierPreview();
                return (IntPtr)1;
            }
            if (vk is 0x12 or 0xA4 or 0xA5)
            {
                _altDown = isDown;
                if (isDown || isUp) EmitModifierPreview();
                return (IntPtr)1; // Prevent WPF Alt system menu trap
            }
            if (vk is 0x10 or 0xA0 or 0xA1)
            {
                _shiftDown = isDown;
                if (isDown || isUp) EmitModifierPreview();
                return (IntPtr)1;
            }

            if (isUp)
            {
                return (IntPtr)1;
            }

            if (isDown)
            {
                // Esc -> cancel
                if (vk == 0x1B)
                {
                    Stop();
                    RecordingCancelled?.Invoke();
                    return (IntPtr)1;
                }

                // Bare Backspace or Delete -> clear hotkey
                if ((vk == 0x08 || vk == 0x2E) && !_winDown && !_ctrlDown && !_altDown && !_shiftDown)
                {
                    Stop();
                    HotkeyCleared?.Invoke();
                    return (IntPtr)1;
                }

                var keyName = NativeMethods.VirtualKeyToDisplayName(vk);
                if (string.IsNullOrEmpty(keyName))
                {
                    ValidationWarning?.Invoke("不支持该按键，请换用字母 / 数字 / F1–F12 / PrintScreen 等常用键");
                    return (IntPtr)1;
                }

                bool hasMod = _winDown || _ctrlDown || _altDown || _shiftDown;
                if (!hasMod && !NativeMethods.IsAllowedStandaloneGlobalKey(vk))
                {
                    ValidationWarning?.Invoke($"「{keyName}」不能单独作为全局热键，请配合 Alt / Ctrl / Shift / Win 一起按下（如 Alt+{keyName}）");
                    return (IntPtr)1;
                }

                var parts = new List<string>(5);
                if (_winDown) parts.Add("Win");
                if (_ctrlDown) parts.Add("Ctrl");
                if (_altDown) parts.Add("Alt");
                if (_shiftDown) parts.Add("Shift");
                parts.Add(keyName);

                var canonical = string.Join("+", parts);
                Stop();
                HotkeyRecorded?.Invoke(canonical);
                return (IntPtr)1;
            }
        }
        return NativeMethods.CallNextHookEx(_hookId, nCode, wParam, lParam);
    }

    private void EmitModifierPreview()
    {
        var parts = new List<string>(4);
        if (_winDown) parts.Add("Win");
        if (_ctrlDown) parts.Add("Ctrl");
        if (_altDown) parts.Add("Alt");
        if (_shiftDown) parts.Add("Shift");
        LivePreviewChanged?.Invoke(parts.Count > 0 ? string.Join("+", parts) + "+..." : "请按下组合键...");
    }

    public void Dispose() => Stop();
}
