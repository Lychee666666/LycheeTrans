using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SnapTrans.Services;

public static class WindowsHotkeyHelper
{
    private const string ExplorerAdvancedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    private const string KeyboardKey = @"Control Panel\Keyboard";

    public static bool IsWindowsWinShiftSDisabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvancedKey, false);
            var val = key?.GetValue("DisabledHotkeys")?.ToString() ?? "";
            return val.Contains('S', StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static async Task<(bool Ok, string Message)> SetWindowsWinShiftSDisabledAsync(bool disable)
    {
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(ExplorerAdvancedKey, true))
            {
                var current = key.GetValue("DisabledHotkeys")?.ToString() ?? "";
                if (disable)
                {
                    if (!current.Contains('S', StringComparison.OrdinalIgnoreCase))
                        key.SetValue("DisabledHotkeys", current + "S", RegistryValueKind.String);
                }
                else
                {
                    var updated = current.Replace("S", "").Replace("s", "");
                    if (string.IsNullOrEmpty(updated))
                        key.DeleteValue("DisabledHotkeys", false);
                    else
                        key.SetValue("DisabledHotkeys", updated, RegistryValueKind.String);
                }
            }

            using (var kb = Registry.CurrentUser.CreateSubKey(KeyboardKey, true))
            {
                kb.SetValue("PrintScreenKeyForSnippingEnabled", disable ? 0 : 1, RegistryValueKind.DWord);
            }

            await RestartExplorerAsync();
            return (true, disable
                ? "✅ 已关闭系统原生 Win+Shift+S，并重启资源管理器生效！"
                : "✅ 已恢复 Windows 默认 Win+Shift+S，并重启资源管理器生效！");
        }
        catch (Exception ex)
        {
            return (false, $"操作失败：{ex.Message}");
        }
    }

    private static async Task RestartExplorerAsync()
    {
        await Task.Run(() =>
        {
            foreach (var p in Process.GetProcessesByName("explorer"))
            {
                try { p.Kill(); } catch { }
            }
        });

        await Task.Delay(1800);

        if (Process.GetProcessesByName("explorer").Length == 0)
        {
            try { Process.Start("explorer.exe"); } catch { }
            await Task.Delay(1500);
        }
    }
}
