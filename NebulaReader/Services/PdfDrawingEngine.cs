using System.Text.Json;
using System.Text.Json.Serialization;

namespace NebulaReader.Services;

public sealed record PdfDrawingPoint(double X, double Y);

public sealed record PdfInkStroke(
    string ColorKey,
    float WidthPt,
    IReadOnlyList<PdfDrawingPoint> Points);

public sealed record PdfInkColorOption(
    string Key,
    string Label,
    byte R,
    byte G,
    byte B,
    string Hex);

public sealed record PdfInkThicknessOption(
    string Key,
    string Label,
    float WidthPt);

/// <summary>Pure ink palette, compact JSON serialization, decimation, hit-testing/eraser, and undo/redo for PDF drawings.</summary>
public static class PdfDrawingEngine
{
    public const string DefaultColorKey = "red";
    public const float DefaultWidthPt = 3.0f;
    public const int MaxStrokesPerPage = 400;
    public const int MaxPointsPerStroke = 600;
    public const int MaxStrokesJsonLength = 524_288;
    public const int MaxCachedPages = 12;
    public const double MinPointDistancePt = 1.2;

    public static IReadOnlyList<PdfInkColorOption> Palette { get; } =
    [
        new("black", "Negro", 24, 24, 27, "#18181B"),
        new("red", "Rojo", 220, 38, 38, "#DC2626"),
        new("blue", "Azul", 37, 99, 235, "#2563EB"),
        new("green", "Verde", 22, 163, 74, "#16A34A"),
        new("purple", "Morado", 147, 51, 234, "#9333EA"),
        new("orange", "Naranja", 234, 88, 12, "#EA580C")
    ];

    public static IReadOnlyList<PdfInkThicknessOption> Thicknesses { get; } =
    [
        new("thin", "Fino", 1.6f),
        new("medium", "Medio", 3.0f),
        new("thick", "Grueso", 5.2f)
    ];

    public static bool IsValidColor(string? key) =>
        !string.IsNullOrWhiteSpace(key) &&
        Palette.Any(c => string.Equals(c.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string NormalizeColor(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return DefaultColorKey;
        var trimmed = key.Trim();
        foreach (var option in Palette)
        {
            if (string.Equals(option.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                return option.Key;
        }
        return DefaultColorKey;
    }

    public static PdfInkColorOption GetColor(string? key)
    {
        var normalized = NormalizeColor(key);
        foreach (var option in Palette)
        {
            if (option.Key == normalized) return option;
        }
        return Palette[1];
    }

    public static float ClampWidthPt(float widthPt) =>
        float.IsFinite(widthPt) ? Math.Clamp(widthPt, 0.5f, 40f) : DefaultWidthPt;

    /// <summary>Appends a point to an active stroke if it is far enough from the last recorded point and within bounds.</summary>
    public static bool TryAppendPoint(List<PdfDrawingPoint> points, double pdfX, double pdfY,
        double pageWidth, double pageHeight, double minDistancePt = MinPointDistancePt)
    {
        if (!double.IsFinite(pdfX) || !double.IsFinite(pdfY) || pageWidth <= 0 || pageHeight <= 0)
            return false;
        if (points.Count >= MaxPointsPerStroke) return false;

        var x = Math.Clamp(pdfX, 0, pageWidth);
        var y = Math.Clamp(pdfY, 0, pageHeight);
        if (points.Count > 0)
        {
            var last = points[^1];
            var dx = x - last.X;
            var dy = y - last.Y;
            if (dx * dx + dy * dy < minDistancePt * minDistancePt)
                return false;
        }
        points.Add(new PdfDrawingPoint(x, y));
        return true;
    }

    /// <summary>Returns strokes not intersecting the circular eraser brush at (pdfX, pdfY).</summary>
    public static (List<PdfInkStroke> Remaining, bool RemovedAny) EraseAt(
        IReadOnlyList<PdfInkStroke> strokes,
        double pdfX,
        double pdfY,
        double eraserRadiusPt)
    {
        if (strokes.Count == 0 || !double.IsFinite(pdfX) || !double.IsFinite(pdfY))
            return ([.. strokes], false);

        var remaining = new List<PdfInkStroke>(strokes.Count);
        var removedAny = false;
        foreach (var stroke in strokes)
        {
            var hitRadius = Math.Max(4.0, eraserRadiusPt) + stroke.WidthPt * 0.5;
            if (StrokeIntersectsCircle(stroke, pdfX, pdfY, hitRadius))
                removedAny = true;
            else
                remaining.Add(stroke);
        }
        return (remaining, removedAny);
    }

    public static bool StrokeIntersectsCircle(PdfInkStroke stroke, double cx, double cy, double radius)
    {
        var pts = stroke.Points;
        if (pts.Count == 0) return false;
        var rSq = radius * radius;
        if (pts.Count == 1)
        {
            var dx = pts[0].X - cx;
            var dy = pts[0].Y - cy;
            return dx * dx + dy * dy <= rSq;
        }
        for (var i = 1; i < pts.Count; i++)
        {
            if (PointToSegmentDistanceSq(cx, cy, pts[i - 1].X, pts[i - 1].Y, pts[i].X, pts[i].Y) <= rSq)
                return true;
        }
        return false;
    }

    private static double PointToSegmentDistanceSq(double px, double py, double ax, double ay, double bx, double by)
    {
        var abx = bx - ax;
        var aby = by - ay;
        var lenSq = abx * abx + aby * aby;
        if (lenSq <= 1e-9)
        {
            var dx0 = px - ax;
            var dy0 = py - ay;
            return dx0 * dx0 + dy0 * dy0;
        }
        var t = Math.Clamp(((px - ax) * abx + (py - ay) * aby) / lenSq, 0.0, 1.0);
        var projX = ax + t * abx;
        var projY = ay + t * aby;
        var dx = px - projX;
        var dy = py - projY;
        return dx * dx + dy * dy;
    }

    private sealed class SerializedStroke
    {
        [JsonPropertyName("c")]
        public string Color { get; set; } = DefaultColorKey;
        [JsonPropertyName("w")]
        public float Width { get; set; } = DefaultWidthPt;
        [JsonPropertyName("p")]
        public double[] Points { get; set; } = [];
    }

    public static string SerializeStrokes(IReadOnlyList<PdfInkStroke> strokes)
    {
        if (strokes == null || strokes.Count == 0) return "[]";
        var list = new List<SerializedStroke>(Math.Min(strokes.Count, MaxStrokesPerPage));
        foreach (var stroke in strokes)
        {
            if (list.Count >= MaxStrokesPerPage) break;
            if (stroke.Points.Count == 0) continue;
            var count = Math.Min(stroke.Points.Count, MaxPointsPerStroke);
            var flat = new double[count * 2];
            for (var i = 0; i < count; i++)
            {
                flat[i * 2] = Math.Round(stroke.Points[i].X, 1);
                flat[i * 2 + 1] = Math.Round(stroke.Points[i].Y, 1);
            }
            list.Add(new SerializedStroke
            {
                Color = NormalizeColor(stroke.ColorKey),
                Width = (float)Math.Round(ClampWidthPt(stroke.WidthPt), 2),
                Points = flat
            });
        }
        return JsonSerializer.Serialize(list);
    }

    public static IReadOnlyList<PdfInkStroke> DeserializeStrokes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxStrokesJsonLength) return [];
        try
        {
            var raw = JsonSerializer.Deserialize<List<SerializedStroke>>(json);
            if (raw == null || raw.Count > MaxStrokesPerPage) return [];
            var result = new List<PdfInkStroke>(raw.Count);
            foreach (var item in raw)
            {
                if (item == null || !IsValidColor(item.Color) ||
                    !float.IsFinite(item.Width) || item.Width is < 0.5f or > 40f ||
                    item.Points == null || item.Points.Length < 2 || item.Points.Length % 2 != 0 ||
                    item.Points.Length > MaxPointsPerStroke * 2)
                    return [];
                var pts = new List<PdfDrawingPoint>(item.Points.Length / 2);
                for (var i = 0; i < item.Points.Length; i += 2)
                {
                    var x = item.Points[i];
                    var y = item.Points[i + 1];
                    if (!double.IsFinite(x) || !double.IsFinite(y)) return [];
                    pts.Add(new PdfDrawingPoint(x, y));
                }
                result.Add(new PdfInkStroke(NormalizeColor(item.Color), item.Width, pts));
            }
            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static bool IsValidStrokesJson(string? json, out int strokeCount)
    {
        strokeCount = 0;
        if (string.IsNullOrWhiteSpace(json) || json.Length > MaxStrokesJsonLength) return false;
        if (json.Trim() == "[]") return true;
        var parsed = DeserializeStrokes(json);
        if (parsed.Count == 0) return false;
        strokeCount = parsed.Count;
        return true;
    }
}

/// <summary>Bounded per-page Undo/Redo stack for PDF drawing operations.</summary>
public sealed class PdfDrawingHistory
{
    private const int MaxDepth = 50;
    private readonly LinkedList<IReadOnlyList<PdfInkStroke>> _undo = new();
    private readonly Stack<IReadOnlyList<PdfInkStroke>> _redo = new();

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void RecordBeforeChange(IReadOnlyList<PdfInkStroke> snapshot)
    {
        _undo.AddLast([.. snapshot]);
        while (_undo.Count > MaxDepth) _undo.RemoveFirst();
        _redo.Clear();
    }

    public List<PdfInkStroke>? Undo(IReadOnlyList<PdfInkStroke> current)
    {
        if (_undo.Count == 0) return null;
        var previous = _undo.Last!.Value;
        _undo.RemoveLast();
        _redo.Push([.. current]);
        return [.. previous];
    }

    public List<PdfInkStroke>? Redo(IReadOnlyList<PdfInkStroke> current)
    {
        if (_redo.Count == 0) return null;
        var next = _redo.Pop();
        _undo.AddLast([.. current]);
        while (_undo.Count > MaxDepth) _undo.RemoveFirst();
        return [.. next];
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
