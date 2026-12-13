using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SnapTrans.Services;

public enum PdfAnnotationType
{
    Highlight,
    AreaHighlight,
    Strikethrough,
    Underline,
    Squiggly,
    FreeText,
    TextBox,
    StickyNote,
    Ink,
    RectShape,
    EllipseShape,
    ArrowShape,
    LineShape
}

public class NormRectDto
{
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
}

public class NormPointDto
{
    public double X { get; set; }
    public double Y { get; set; }
}

public class PdfAnnotationItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int PageIndex { get; set; }
    public PdfAnnotationType Type { get; set; }
    public string ColorHex { get; set; } = "#FDE047";
    public double StrokeWidth { get; set; } = 2.0;
    public List<NormRectDto> Rects { get; set; } = new();
    public List<NormPointDto> Points { get; set; } = new();
    public string Text { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public sealed class PdfAnnotationService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _storageDir;
    private string _currentDocPath = "";
    private List<PdfAnnotationItem> _items = new();
    private readonly Stack<string> _undoStack = new();
    private readonly Stack<string> _redoStack = new();

    public IReadOnlyList<PdfAnnotationItem> Items => _items;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;

    public PdfAnnotationService()
    {
        _storageDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LycheeTrans", "annotations");
        Directory.CreateDirectory(_storageDir);
    }

    private string GetStoreFile(string docPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(docPath.ToLowerInvariant())))[..24];
        return Path.Combine(_storageDir, $"{hash}.json");
    }

    public void LoadForDocument(string docPath)
    {
        _currentDocPath = docPath ?? "";
        _undoStack.Clear();
        _redoStack.Clear();
        _items = new List<PdfAnnotationItem>();
        if (string.IsNullOrWhiteSpace(_currentDocPath)) return;

        var file = GetStoreFile(_currentDocPath);
        if (!File.Exists(file)) return;
        try
        {
            var json = File.ReadAllText(file, Encoding.UTF8);
            var loaded = JsonSerializer.Deserialize<List<PdfAnnotationItem>>(json);
            if (loaded != null) _items = loaded;
        }
        catch { }
    }

    public void Save()
    {
        if (string.IsNullOrWhiteSpace(_currentDocPath)) return;
        try
        {
            var file = GetStoreFile(_currentDocPath);
            if (_items.Count == 0)
            {
                if (File.Exists(file)) File.Delete(file);
                return;
            }
            File.WriteAllText(file, JsonSerializer.Serialize(_items, JsonOpts), Encoding.UTF8);
        }
        catch { }
    }

    private void SnapshotForUndo()
    {
        _undoStack.Push(JsonSerializer.Serialize(_items));
        _redoStack.Clear();
    }

    public void Add(PdfAnnotationItem item)
    {
        SnapshotForUndo();
        _items.Add(item);
        Save();
    }

    public bool RemoveById(string id)
    {
        int idx = _items.FindIndex(x => x.Id == id);
        if (idx < 0) return false;
        SnapshotForUndo();
        _items.RemoveAt(idx);
        Save();
        return true;
    }

    public bool UpdateText(string id, string newText)
    {
        var item = _items.FirstOrDefault(x => x.Id == id);
        if (item == null) return false;
        SnapshotForUndo();
        item.Text = newText;
        Save();
        return true;
    }

    public void ClearPage(int pageIndex)
    {
        if (!_items.Any(x => x.PageIndex == pageIndex)) return;
        SnapshotForUndo();
        _items.RemoveAll(x => x.PageIndex == pageIndex);
        Save();
    }

    public bool Undo()
    {
        if (_undoStack.Count == 0) return false;
        _redoStack.Push(JsonSerializer.Serialize(_items));
        var prev = _undoStack.Pop();
        _items = JsonSerializer.Deserialize<List<PdfAnnotationItem>>(prev) ?? new();
        Save();
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;
        _undoStack.Push(JsonSerializer.Serialize(_items));
        var next = _redoStack.Pop();
        _items = JsonSerializer.Deserialize<List<PdfAnnotationItem>>(next) ?? new();
        Save();
        return true;
    }

    public List<PdfAnnotationItem> GetForPage(int pageIndex) =>
        _items.Where(x => x.PageIndex == pageIndex).ToList();

    /// <summary>Hit-tests a normalized point [0..1] on a page for the Eraser tool.</summary>
    public PdfAnnotationItem? HitTest(int pageIndex, double nx, double ny, double tol = 0.015)
    {
        var pageItems = _items.Where(x => x.PageIndex == pageIndex).Reverse();
        foreach (var item in pageItems)
        {
            foreach (var r in item.Rects)
            {
                double rx = r.X - tol;
                double ry = r.Y - tol;
                double rw = Math.Max(r.W, 0.025) + tol * 2;
                double rh = Math.Max(r.H, 0.025) + tol * 2;
                if (nx >= rx && nx <= rx + rw && ny >= ry && ny <= ry + rh)
                    return item;
            }
            if (item.Points.Count >= 2)
            {
                for (int i = 0; i < item.Points.Count - 1; i++)
                {
                    if (DistToSegment(nx, ny, item.Points[i].X, item.Points[i].Y, item.Points[i + 1].X, item.Points[i + 1].Y) <= tol * 1.4)
                        return item;
                }
            }
        }
        return null;
    }

    private static double DistToSegment(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-9) return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
        double t = Math.Clamp(((px - x1) * dx + (py - y1) * dy) / len2, 0, 1);
        double ex = px - (x1 + t * dx), ey = py - (y1 + t * dy);
        return Math.Sqrt(ex * ex + ey * ey);
    }
}
