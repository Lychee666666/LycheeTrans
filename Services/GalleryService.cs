using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.Json;
using SnapTrans.Models;

namespace SnapTrans.Services;

public class GalleryService
{
    private readonly SettingsService _settings;
    private readonly string _indexPath;
    private List<GalleryItem> _items = new();

    public IReadOnlyList<GalleryItem> Items => _items;
    public event Action? GalleryChanged;

    public GalleryService(SettingsService settings)
    {
        _settings = settings;
        _indexPath = Path.Combine(SettingsService.DataDir, "gallery.json");
        Load();
        ApplyRetentionPolicy();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_indexPath))
            {
                var loaded = JsonSerializer.Deserialize<List<GalleryItem>>(File.ReadAllText(_indexPath));
                if (loaded != null)
                    _items = loaded.Where(x => File.Exists(x.FilePath)).ToList();
            }
        }
        catch { }
    }

    private void SaveIndex()
    {
        try
        {
            File.WriteAllText(_indexPath, JsonSerializer.Serialize(_items, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
        GalleryChanged?.Invoke();
    }

    public GalleryItem? SaveScreenshot(Bitmap bitmap, string ocrPreview = "", string transPreview = "")
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(_settings.Current.GalleryPath)
                ? SettingsService.DefaultGalleryDir
                : _settings.Current.GalleryPath;
            Directory.CreateDirectory(dir);

            bool isJpg = string.Equals(_settings.Current.SaveImageFormat, "JPG", StringComparison.OrdinalIgnoreCase);
            var ext = isJpg ? "jpg" : "png";
            var fileName = $"Snap_{DateTime.Now:yyyyMMdd_HHmmss_fff}.{ext}";
            var fullPath = Path.Combine(dir, fileName);
            bitmap.Save(fullPath, isJpg ? ImageFormat.Jpeg : ImageFormat.Png);

            var item = new GalleryItem
            {
                FilePath = fullPath,
                FileName = fileName,
                Width = bitmap.Width,
                Height = bitmap.Height,
                OcrPreview = ocrPreview.Length > 120 ? ocrPreview[..120] + "..." : ocrPreview,
                TranslationPreview = transPreview.Length > 120 ? transPreview[..120] + "..." : transPreview,
                CreatedAt = DateTime.Now
            };
            _items.Insert(0, item);
            SaveIndex();
            return item;
        }
        catch
        {
            return null;
        }
    }

    public void UpdatePreview(string id, string ocrText, string transText)
    {
        var item = _items.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        item.OcrPreview = ocrText.Length > 120 ? ocrText[..120] + "..." : ocrText;
        item.TranslationPreview = transText.Length > 120 ? transText[..120] + "..." : transText;
        SaveIndex();
    }

    public void DeleteItem(string id, bool deleteFile = true)
    {
        var item = _items.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        if (deleteFile && File.Exists(item.FilePath))
        {
            try { File.Delete(item.FilePath); } catch { }
        }
        _items.Remove(item);
        SaveIndex();
    }

    public void ClearAll(bool deleteFiles = true)
    {
        if (deleteFiles)
        {
            foreach (var item in _items)
            {
                try { if (File.Exists(item.FilePath)) File.Delete(item.FilePath); } catch { }
            }
        }
        _items.Clear();
        SaveIndex();
    }

    public (int Migrated, int Discovered) ChangeGalleryDirectory(string newDir, bool migrateExisting)
    {
        if (string.IsNullOrWhiteSpace(newDir)) return (0, 0);
        Directory.CreateDirectory(newDir);

        int migrated = 0;
        if (migrateExisting)
        {
            foreach (var item in _items)
            {
                try
                {
                    if (!File.Exists(item.FilePath)) continue;
                    var dest = Path.Combine(newDir, Path.GetFileName(item.FilePath));
                    if (string.Equals(item.FilePath, dest, StringComparison.OrdinalIgnoreCase)) continue;
                    if (File.Exists(dest))
                    {
                        var stem = Path.GetFileNameWithoutExtension(item.FilePath);
                        var ext = Path.GetExtension(item.FilePath);
                        dest = Path.Combine(newDir, $"{stem}_{Guid.NewGuid().ToString("N")[..4]}{ext}");
                    }
                    File.Move(item.FilePath, dest);
                    item.FilePath = dest;
                    item.FileName = Path.GetFileName(dest);
                    migrated++;
                }
                catch { }
            }
        }

        _settings.Current.GalleryPath = newDir;
        _settings.Save();

        // Scan any existing screenshots already inside the new folder
        int discovered = 0;
        var existingPaths = new HashSet<string>(_items.Select(x => x.FilePath), StringComparer.OrdinalIgnoreCase);
        try
        {
            var files = Directory.EnumerateFiles(newDir)
                .Where(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTime)
                .Take(200);

            foreach (var f in files)
            {
                if (!existingPaths.Add(f)) continue;
                try
                {
                    using var img = Image.FromFile(f);
                    _items.Add(new GalleryItem
                    {
                        FilePath = f,
                        FileName = Path.GetFileName(f),
                        Width = img.Width,
                        Height = img.Height,
                        CreatedAt = File.GetLastWriteTime(f)
                    });
                    discovered++;
                }
                catch { }
            }
        }
        catch { }

        _items = _items.Where(x => File.Exists(x.FilePath)).OrderByDescending(x => x.CreatedAt).ToList();
        SaveIndex();
        return (migrated, discovered);
    }

    public int ApplyRetentionPolicy()
    {
        var policy = _settings.Current.RetentionPolicy;
        int days = policy switch
        {
            "7d" => 7,
            "30d" => 30,
            "90d" => 90,
            _ => 0
        };
        if (days <= 0) return 0;

        var cutoff = DateTime.Now.AddDays(-days);
        var expired = _items.Where(x => x.CreatedAt < cutoff).ToList();
        foreach (var item in expired)
        {
            try { if (File.Exists(item.FilePath)) File.Delete(item.FilePath); } catch { }
            _items.Remove(item);
        }
        if (expired.Count > 0) SaveIndex();
        return expired.Count;
    }
}
