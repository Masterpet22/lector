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

public enum PdfAppendPointStatus
{
    Ignored,
    Appended,
    AppendedAfterSimplify,
    SplitRequired
}

/// <summary>Pure ink palette, compact JSON serialization, decimation, hit-testing/eraser, and undo/redo for PDF drawings.</summary>
public static class PdfDrawingEngine
{
    public const string DefaultColorKey = "red";
    public const float DefaultWidthPt = 3.0f;
    public const int MaxStrokesPerPage = 800;
    public const int MaxPointsPerStroke = 1200;
    public const int MaxStrokesJsonLength = 2_097_152;
    public const int MaxCachedPages = 12;
    public const double MinPointDistancePt = 1.2;
    public const double LiveSimplifyEpsilonPt = 0.65;
    public const double CommitSimplifyEpsilonPt = 0.45;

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

    /// <summary>
    /// Appends a point to a long continuous stroke without ever abruptly dropping user input.
    /// When the stroke reaches <see cref="MaxPointsPerStroke"/>, it simplifies redundant collinear vertices
    /// in place first; if the stroke is still dense, returns <see cref="PdfAppendPointStatus.SplitRequired"/>
    /// so the caller can seamlessly chain a continuation segment starting from the exact last point.
    /// </summary>
    public static PdfAppendPointStatus TryAppendPointWithContinuation(
        List<PdfDrawingPoint> points,
        double pdfX,
        double pdfY,
        double pageWidth,
        double pageHeight,
        out PdfDrawingPoint clampedPoint,
        double minDistancePt = MinPointDistancePt)
    {
        clampedPoint = default!;
        if (!double.IsFinite(pdfX) || !double.IsFinite(pdfY) || pageWidth <= 0 || pageHeight <= 0)
            return PdfAppendPointStatus.Ignored;

        var x = Math.Clamp(pdfX, 0, pageWidth);
        var y = Math.Clamp(pdfY, 0, pageHeight);
        if (points.Count > 0)
        {
            var last = points[^1];
            var dx = x - last.X;
            var dy = y - last.Y;
            if (dx * dx + dy * dy < minDistancePt * minDistancePt)
                return PdfAppendPointStatus.Ignored;
        }

        clampedPoint = new PdfDrawingPoint(x, y);
        if (points.Count < MaxPointsPerStroke)
        {
            points.Add(clampedPoint);
            return PdfAppendPointStatus.Appended;
        }

        var simplified = SimplifyPoints(points, LiveSimplifyEpsilonPt);
        if (simplified.Count <= (MaxPointsPerStroke * 3) / 4)
        {
            points.Clear();
            points.AddRange(simplified);
            points.Add(clampedPoint);
            return PdfAppendPointStatus.AppendedAfterSimplify;
        }

        return PdfAppendPointStatus.SplitRequired;
    }

    /// <summary>
    /// Iterative Ramer–Douglas–Peucker polyline simplification in PDF points.
    /// Preserves the exact start and end points and never uses recursion.
    /// </summary>
    public static List<PdfDrawingPoint> SimplifyPoints(
        IReadOnlyList<PdfDrawingPoint> points,
        double epsilonPt = CommitSimplifyEpsilonPt)
    {
        var count = points.Count;
        if (count <= 2 || !double.IsFinite(epsilonPt) || epsilonPt <= 0)
            return [.. points];

        var keep = new bool[count];
        keep[0] = true;
        keep[count - 1] = true;

        var epsSq = epsilonPt * epsilonPt;
        var stack = new Stack<(int Start, int End)>();
        stack.Push((0, count - 1));

        while (stack.Count > 0)
        {
            var (start, end) = stack.Pop();
            if (end - start <= 1) continue;

            var a = points[start];
            var b = points[end];
            var maxDistSq = -1.0;
            var maxIndex = -1;

            for (var i = start + 1; i < end; i++)
            {
                var dSq = PointToSegmentDistanceSq(points[i].X, points[i].Y, a.X, a.Y, b.X, b.Y);
                if (dSq > maxDistSq)
                {
                    maxDistSq = dSq;
                    maxIndex = i;
                }
            }

            if (maxIndex > start && maxDistSq > epsSq)
            {
                keep[maxIndex] = true;
                stack.Push((start, maxIndex));
                stack.Push((maxIndex, end));
            }
        }

        var result = new List<PdfDrawingPoint>(count);
        for (var i = 0; i < count; i++)
        {
            if (keep[i]) result.Add(points[i]);
        }
        return result;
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

        var json = SerializeStrokeList(strokes, simplifyEpsilonPt: 0);
        if (json.Length <= MaxStrokesJsonLength) return json;

        // Progressively simplify strokes so persisted payloads always remain loadable.
        ReadOnlySpan<double> fallbackEpsilons = [0.9, 1.6, 2.8, 5.0];
        foreach (var eps in fallbackEpsilons)
        {
            json = SerializeStrokeList(strokes, simplifyEpsilonPt: eps);
            if (json.Length <= MaxStrokesJsonLength) return json;
        }

        // Absolute safety bound: trim trailing strokes if even aggressively simplified payload exceeds limit.
        var cap = Math.Min(strokes.Count, MaxStrokesPerPage);
        while (cap > 1)
        {
            cap = (cap * 3) / 4;
            json = SerializeStrokeList(strokes, simplifyEpsilonPt: 5.0, maxStrokes: cap);
            if (json.Length <= MaxStrokesJsonLength) return json;
        }
        return "[]";
    }

    private static string SerializeStrokeList(
        IReadOnlyList<PdfInkStroke> strokes,
        double simplifyEpsilonPt,
        int maxStrokes = MaxStrokesPerPage)
    {
        var list = new List<SerializedStroke>(Math.Min(strokes.Count, maxStrokes));
        foreach (var stroke in strokes)
        {
            if (list.Count >= maxStrokes) break;
            if (stroke.Points.Count == 0) continue;

            IReadOnlyList<PdfDrawingPoint> sourcePoints = stroke.Points;
            if (simplifyEpsilonPt > 0 && sourcePoints.Count > 2)
                sourcePoints = SimplifyPoints(sourcePoints, simplifyEpsilonPt);
            if (sourcePoints.Count > MaxPointsPerStroke)
                sourcePoints = FitPointsWithinLimit(sourcePoints, MaxPointsPerStroke);

            var count = Math.Min(sourcePoints.Count, MaxPointsPerStroke);
            var flat = new double[count * 2];
            for (var i = 0; i < count; i++)
            {
                flat[i * 2] = Math.Round(sourcePoints[i].X, 1);
                flat[i * 2 + 1] = Math.Round(sourcePoints[i].Y, 1);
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

    private static IReadOnlyList<PdfDrawingPoint> FitPointsWithinLimit(
        IReadOnlyList<PdfDrawingPoint> points,
        int maxPoints)
    {
        if (points.Count <= maxPoints) return points;
        var eps = LiveSimplifyEpsilonPt;
        var current = points;
        for (var attempt = 0; attempt < 5 && current.Count > maxPoints; attempt++)
        {
            current = SimplifyPoints(current, eps);
            eps *= 2.0;
        }
        if (current.Count <= maxPoints) return current;

        // Uniform decimation preserving first and last point.
        var sampled = new List<PdfDrawingPoint>(maxPoints);
        var step = (current.Count - 1) / (double)(maxPoints - 1);
        for (var i = 0; i < maxPoints - 1; i++)
            sampled.Add(current[(int)Math.Round(i * step)]);
        sampled.Add(current[^1]);
        return sampled;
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

    /// <summary>
    /// Mantiene la barra flotante de herramientas de dibujo dentro del área visible segura del visor
    /// al arrastrarla, expandirla/compactarla o redimensionar la ventana.
    /// </summary>
    public static (double TranslationX, double TranslationY) ClampToolbarTranslation(
        double desiredTranslationX,
        double desiredTranslationY,
        double viewportWidth,
        double viewportHeight,
        double toolbarWidth,
        double toolbarHeight,
        double baseLeft,
        double baseTop,
        double safeLeft = 0,
        double safeTop = 0,
        double safeRight = 0,
        double safeBottom = 0,
        double edgePadding = 8)
    {
        if (!double.IsFinite(desiredTranslationX)) desiredTranslationX = 0;
        if (!double.IsFinite(desiredTranslationY)) desiredTranslationY = 0;
        if (viewportWidth <= 0 || viewportHeight <= 0 || toolbarWidth <= 0 || toolbarHeight <= 0)
        {
            return (desiredTranslationX, desiredTranslationY);
        }

        var minX = safeLeft + edgePadding - baseLeft;
        var maxX = (viewportWidth - safeRight - edgePadding) - (baseLeft + toolbarWidth);
        var clampedX = minX <= maxX
            ? Math.Clamp(desiredTranslationX, minX, maxX)
            : (minX + maxX) * 0.5;

        var minY = safeTop + edgePadding - baseTop;
        var maxY = (viewportHeight - safeBottom - edgePadding) - (baseTop + toolbarHeight);
        var clampedY = minY <= maxY
            ? Math.Clamp(desiredTranslationY, minY, maxY)
            : (minY + maxY) * 0.5;

        return (clampedX, clampedY);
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
