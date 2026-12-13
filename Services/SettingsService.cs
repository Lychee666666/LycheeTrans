using System;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using SnapTrans.Models;

namespace SnapTrans.Services;

public class SettingsService
{
    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SnapTrans");

    public static string DefaultGalleryDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "SnapTrans", "Shots");

    public static string DefaultRecordDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
        "SnapTrans");

    private static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public AppSettings Current { get; private set; }

    public SettingsService()
    {
        Directory.CreateDirectory(DataDir);
        bool isFirstRun = !File.Exists(SettingsPath);
        Current = Load();
        if (string.IsNullOrWhiteSpace(Current.GalleryPath))
        {
            Current.GalleryPath = DefaultGalleryDir;
        }
        if (string.IsNullOrWhiteSpace(Current.RecordSavePath))
        {
            Current.RecordSavePath = DefaultRecordDir;
        }
        Current.ToolbarKeys ??= new ToolbarShortcuts();
        Current.EnabledBuiltinDicts ??= new System.Collections.Generic.List<string>();
        Directory.CreateDirectory(Current.GalleryPath);
        Directory.CreateDirectory(Current.RecordSavePath);

        // Ensure default auto-start is registered on first run (and path stays synced when enabled)
        if (isFirstRun)
            Save();
        else if (Current.LaunchAtStartup)
            ApplyAutoStart(true);
    }

    private AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new AppSettings { GalleryPath = DefaultGalleryDir };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            if (!string.IsNullOrWhiteSpace(Current.GalleryPath))
                Directory.CreateDirectory(Current.GalleryPath);

            var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
            ApplyAutoStart(Current.LaunchAtStartup);
        }
        catch { }
    }

    private static void ApplyAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return;
            // Clean up legacy SnapTrans startup key to avoid duplicate autostart entries
            key.DeleteValue("SnapTrans", false);
            if (enable)
            {
                var exePath = Environment.ProcessPath;
                if (!string.IsNullOrEmpty(exePath))
                    key.SetValue("LycheeTrans", $"\"{exePath}\" --minimized");
            }
            else
            {
                key.DeleteValue("LycheeTrans", false);
            }
        }
        catch { }
    }
}
