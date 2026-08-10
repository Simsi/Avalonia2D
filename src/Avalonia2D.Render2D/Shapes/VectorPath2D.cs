using System.Numerics;

namespace Avalonia2D.Render2D.Shapes;

public enum VectorFillRule2D : byte { NonZero = 1, EvenOdd = 2 }
public enum VectorLineJoin2D : byte { Miter = 1, Bevel = 2, Round = 3 }
public enum VectorLineCap2D : byte { Butt = 1, Square = 2, Round = 3 }

public sealed record VectorStrokeStyle2D
{
    public float Width { get; init; } = 1f;
    public VectorLineJoin2D Join { get; init; } = VectorLineJoin2D.Miter;
    public VectorLineCap2D Cap { get; init; } = VectorLineCap2D.Butt;
    public float MiterLimit { get; init; } = 4f;
    public float[] Dashes { get; init; } = Array.Empty<float>();
    public float DashOffset { get; init; }
    public float CurveTolerance { get; init; } = .25f;
    /// <summary>Optional geometry fringe in path units. Zero disables stroke coverage AA.</summary>
    public float AntialiasFringe { get; init; }

    internal void Validate()
    {
        if (!float.IsFinite(Width) || Width <= 0f) throw new ArgumentOutOfRangeException(nameof(Width));
        if (!Enum.IsDefined(Join)) throw new ArgumentOutOfRangeException(nameof(Join));
        if (!Enum.IsDefined(Cap)) throw new ArgumentOutOfRangeException(nameof(Cap));
        if (!float.IsFinite(MiterLimit) || MiterLimit < 1f || MiterLimit > 128f) throw new ArgumentOutOfRangeException(nameof(MiterLimit));
        if (!float.IsFinite(CurveTolerance) || CurveTolerance <= 0f || CurveTolerance > 64f) throw new ArgumentOutOfRangeException(nameof(CurveTolerance));
        if (!float.IsFinite(AntialiasFringe) || AntialiasFringe < 0f || AntialiasFringe > 64f) throw new ArgumentOutOfRangeException(nameof(AntialiasFringe));
        if (Dashes is null) throw new ArgumentNullException(nameof(Dashes));
        var total = 0f;
        foreach (var dash in Dashes)
        {
            if (!float.IsFinite(dash) || dash <= 0f) throw new ArgumentOutOfRangeException(nameof(Dashes), "Dash lengths must be finite and positive.");
            total += dash;
        }
        if (Dashes.Length > 0 && (!float.IsFinite(total) || total <= 0f)) throw new ArgumentOutOfRangeException(nameof(Dashes));
        if (!float.IsFinite(DashOffset)) throw new ArgumentOutOfRangeException(nameof(DashOffset));
    }
}

/// <summary>
/// Retained vector path command stream. Curves are adaptively flattened during tessellation; no bitmap
/// rasterization is performed on the CPU. Multiple subpaths are supported through repeated MoveTo calls.
/// </summary>
public sealed class VectorPath2D
{
    private readonly List<PathCommand> _commands = new();
    private readonly List<Vector2> _legacyFirstContour = new();
    private Vector2 _current;
    private Vector2 _subpathStart;
    private bool _hasCurrent;
    private bool _firstContourClosed;
    private int _subpathCount;
    private long _revision;
    private FlattenedContour[]? _flattenCache;
    private long _flattenCacheRevision = -1;
    private int _flattenCacheToleranceBits;
    private long _flattenCacheHits;
    private long _flattenCacheMisses;

    /// <summary>Compatibility view of the first subpath's explicit/curve endpoints.</summary>
    public IReadOnlyList<Vector2> Points => _legacyFirstContour;
    public bool Closed => _firstContourClosed;
    public int CommandCount => _commands.Count;
    public long Revision => _revision;
    public long FlattenCacheHits => Interlocked.Read(ref _flattenCacheHits);
    public long FlattenCacheMisses => Interlocked.Read(ref _flattenCacheMisses);

    public VectorPath2D Clear()
    {
        _commands.Clear();
        _legacyFirstContour.Clear();
        _hasCurrent = false;
        _firstContourClosed = false;
        _subpathCount = 0;
        Touch();
        return this;
    }

    public VectorPath2D MoveTo(Vector2 point)
    {
        Validate(point);
        _commands.Add(new PathCommand(PathCommandKind.Move, point, default, default));
        _current = _subpathStart = point;
        _hasCurrent = true;
        _subpathCount++;
        if (_legacyFirstContour.Count == 0) _legacyFirstContour.Add(point);
        Touch();
        return this;
    }

    public VectorPath2D LineTo(Vector2 point)
    {
        RequireCurrent(); Validate(point);
        _commands.Add(new PathCommand(PathCommandKind.Line, point, default, default));
        _current = point;
        if (!_firstContourClosed && !HasSecondSubpath()) _legacyFirstContour.Add(point);
        Touch();
        return this;
    }

    /// <summary>Adaptive quadratic curve. tolerance is the maximum geometric flattening error in path units.</summary>
    public VectorPath2D QuadraticTo(Vector2 control, Vector2 end, float tolerance = .25f)
    {
        RequireCurrent(); Validate(control); Validate(end); ValidateTolerance(tolerance);
        _commands.Add(new PathCommand(PathCommandKind.Quadratic, control, end, new Vector2(tolerance, 0f)));
        _current = end;
        if (!_firstContourClosed && !HasSecondSubpath()) _legacyFirstContour.Add(end);
        Touch();
        return this;
    }

    /// <summary>Compatibility overload. Segment count is converted to a conservative adaptive tolerance.</summary>
    public VectorPath2D QuadraticTo(Vector2 control, Vector2 end, int segments)
    {
        if (segments < 1 || segments > 256) throw new ArgumentOutOfRangeException(nameof(segments));
        var tolerance = MathF.Max(.001f, Vector2.Distance(_current, end) / (segments * segments));
        return QuadraticTo(control, end, tolerance);
    }

    /// <summary>Adaptive cubic Bezier curve.</summary>
    public VectorPath2D CubicTo(Vector2 control1, Vector2 control2, Vector2 end, float tolerance = .25f)
    {
        RequireCurrent(); Validate(control1); Validate(control2); Validate(end); ValidateTolerance(tolerance);
        _commands.Add(new PathCommand(PathCommandKind.Cubic, control1, control2, end, tolerance));
        _current = end;
        if (!_firstContourClosed && !HasSecondSubpath()) _legacyFirstContour.Add(end);
        Touch();
        return this;
    }

    public VectorPath2D CubicTo(Vector2 control1, Vector2 control2, Vector2 end, int segments)
    {
        if (segments < 1 || segments > 256) throw new ArgumentOutOfRangeException(nameof(segments));
        var tolerance = MathF.Max(.001f, Vector2.Distance(_current, end) / (segments * segments));
        return CubicTo(control1, control2, end, tolerance);
    }

    public VectorPath2D Close()
    {
        RequireCurrent();
        _commands.Add(new PathCommand(PathCommandKind.Close, default, default, default));
        _current = _subpathStart;
        if (!HasSecondSubpath()) _firstContourClosed = true;
        Touch();
        return this;
    }

    public Vector2[] ToArray()
    {
        var contours = Flatten(.25f);
        return contours.Count == 0 ? Array.Empty<Vector2>() : contours[0].Points.ToArray();
    }

    internal IReadOnlyList<FlattenedContour> Flatten(float defaultTolerance)
    {
        ValidateTolerance(defaultTolerance);
        var toleranceBits = BitConverter.SingleToInt32Bits(defaultTolerance);
        if (_flattenCache is not null && _flattenCacheRevision == _revision && _flattenCacheToleranceBits == toleranceBits)
        {
            Interlocked.Increment(ref _flattenCacheHits);
            return _flattenCache;
        }
        Interlocked.Increment(ref _flattenCacheMisses);
        var contours = new List<FlattenedContour>();
        List<Vector2>? points = null;
        var current = Vector2.Zero;
        var start = Vector2.Zero;
        var closed = false;
        foreach (var command in _commands)
        {
            switch (command.Kind)
            {
                case PathCommandKind.Move:
                    Finish();
                    points = new List<Vector2>(16) { command.A };
                    current = start = command.A;
                    closed = false;
                    break;
                case PathCommandKind.Line:
                    EnsureContour();
                    AddDistinct(points!, command.A);
                    current = command.A;
                    break;
                case PathCommandKind.Quadratic:
                    EnsureContour();
                    FlattenQuadratic(points!, current, command.A, command.B, command.C.X > 0f ? command.C.X : defaultTolerance, 0);
                    current = command.B;
                    break;
                case PathCommandKind.Cubic:
                    EnsureContour();
                    FlattenCubic(points!, current, command.A, command.B, command.C, command.Tolerance > 0f ? command.Tolerance : defaultTolerance, 0);
                    current = command.C;
                    break;
                case PathCommandKind.Close:
                    EnsureContour();
                    closed = true;
                    current = start;
                    Finish();
                    points = null;
                    break;
            }
        }
        Finish();
        var flattened = contours.ToArray();
        _flattenCache = flattened;
        _flattenCacheRevision = _revision;
        _flattenCacheToleranceBits = toleranceBits;
        return flattened;

        void EnsureContour()
        {
            if (points is null) throw new InvalidOperationException("MoveTo must start each vector subpath.");
        }
        void Finish()
        {
            if (points is null || points.Count == 0) return;
            if (closed && points.Count > 1 && Vector2.DistanceSquared(points[0], points[^1]) <= 1e-12f) points.RemoveAt(points.Count - 1);
            contours.Add(new FlattenedContour(points.ToArray(), closed));
        }
    }

    private bool HasSecondSubpath() => _subpathCount > 1;

    private void Touch()
    {
        _revision++;
        _flattenCache = null;
        _flattenCacheRevision = -1;
    }

    private static void FlattenQuadratic(List<Vector2> output, Vector2 p0, Vector2 p1, Vector2 p2, float tolerance, int depth)
    {
        var midpoint = (p0 + p2) * .5f;
        var curveMid = (p0 + 2f * p1 + p2) * .25f;
        if (depth >= 16 || Vector2.DistanceSquared(midpoint, curveMid) <= tolerance * tolerance)
        {
            AddDistinct(output, p2); return;
        }
        var p01 = (p0 + p1) * .5f; var p12 = (p1 + p2) * .5f; var p012 = (p01 + p12) * .5f;
        FlattenQuadratic(output, p0, p01, p012, tolerance, depth + 1);
        FlattenQuadratic(output, p012, p12, p2, tolerance, depth + 1);
    }

    private static void FlattenCubic(List<Vector2> output, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float tolerance, int depth)
    {
        var line = p3 - p0;
        var length = line.Length();
        var d1 = length <= 1e-8f ? Vector2.Distance(p1, p0) : MathF.Abs(Cross(line, p1 - p0)) / length;
        var d2 = length <= 1e-8f ? Vector2.Distance(p2, p0) : MathF.Abs(Cross(line, p2 - p0)) / length;
        if (depth >= 16 || MathF.Max(d1, d2) <= tolerance)
        {
            AddDistinct(output, p3); return;
        }
        var p01 = (p0 + p1) * .5f; var p12 = (p1 + p2) * .5f; var p23 = (p2 + p3) * .5f;
        var p012 = (p01 + p12) * .5f; var p123 = (p12 + p23) * .5f; var p0123 = (p012 + p123) * .5f;
        FlattenCubic(output, p0, p01, p012, p0123, tolerance, depth + 1);
        FlattenCubic(output, p0123, p123, p23, p3, tolerance, depth + 1);
    }

    private static void AddDistinct(List<Vector2> output, Vector2 value)
    {
        if (output.Count == 0 || Vector2.DistanceSquared(output[^1], value) > 1e-12f) output.Add(value);
    }
    private void RequireCurrent() { if (!_hasCurrent) throw new InvalidOperationException("MoveTo must start the path."); }
    private static void Validate(Vector2 p) { if (!float.IsFinite(p.X) || !float.IsFinite(p.Y)) throw new ArgumentOutOfRangeException(nameof(p)); }
    private static void ValidateTolerance(float tolerance) { if (!float.IsFinite(tolerance) || tolerance <= 0f || tolerance > 64f) throw new ArgumentOutOfRangeException(nameof(tolerance)); }
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    internal readonly record struct FlattenedContour(Vector2[] Points, bool Closed);
    private enum PathCommandKind : byte { Move, Line, Quadratic, Cubic, Close }
    private readonly struct PathCommand
    {
        public PathCommand(PathCommandKind kind, Vector2 a, Vector2 b, Vector2 c, float tolerance = 0f) { Kind = kind; A = a; B = b; C = c; Tolerance = tolerance; }
        public PathCommandKind Kind { get; }
        public Vector2 A { get; }
        public Vector2 B { get; }
        public Vector2 C { get; }
        public float Tolerance { get; }
    }
}

/// <summary>Triangle-list vector mesh. Optional coverage is consumed by the GPU vector shader for analytic fringe data.</summary>
public readonly record struct VectorPathMesh2D(Vector2[] Triangles, float[]? Coverage = null)
{
    public int TriangleCount => Triangles?.Length / 3 ?? 0;
    public void Validate()
    {
        if (Triangles is null || Triangles.Length % 3 != 0) throw new ArgumentException("Vector mesh must contain a triangle list.");
        if (Coverage is not null && Coverage.Length != Triangles.Length) throw new ArgumentException("Coverage length must match vertex count.");
    }
}

public static class VectorPathTessellator2D
{
    /// <summary>
    /// Tessellates arbitrary non-self-intersecting closed contours using horizontal trapezoid decomposition.
    /// Multiple contours and holes are resolved according to the requested fill rule without CPU bitmap fallback.
    /// </summary>
    public static VectorPathMesh2D Fill(VectorPath2D path, VectorFillRule2D fillRule = VectorFillRule2D.NonZero, float curveTolerance = .25f, float antialiasFringe = 0f)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!Enum.IsDefined(fillRule)) throw new ArgumentOutOfRangeException(nameof(fillRule));
        if (!float.IsFinite(antialiasFringe) || antialiasFringe < 0f || antialiasFringe > 64f) throw new ArgumentOutOfRangeException(nameof(antialiasFringe));
        var contours = path.Flatten(curveTolerance);
        if (contours.Count == 0) return new VectorPathMesh2D(Array.Empty<Vector2>());
        var edges = new List<Edge>();
        var ys = new List<float>();
        foreach (var contour in contours)
        {
            if (!contour.Closed) throw new ArgumentException("Filled vector subpaths must be closed.", nameof(path));
            if (contour.Points.Length < 3) continue;
            if (contour.Points.Length > 65_536) throw new ArgumentOutOfRangeException(nameof(path), "One vector contour exceeds the portable tessellator limit.");
            for (var i = 0; i < contour.Points.Length; i++)
            {
                var a = contour.Points[i]; var b = contour.Points[(i + 1) % contour.Points.Length];
                ys.Add(a.Y);
                if (MathF.Abs(a.Y - b.Y) <= 1e-7f) continue;
                edges.Add(new Edge(a, b));
            }
        }
        if (edges.Count == 0) return new VectorPathMesh2D(Array.Empty<Vector2>());
        ys.Sort();
        CompactSorted(ys);
        var triangles = new List<Vector2>(Math.Max(64, edges.Count * 3));
        var active = new List<EdgeCrossing>(edges.Count);
        for (var strip = 0; strip + 1 < ys.Count; strip++)
        {
            var y0 = ys[strip]; var y1 = ys[strip + 1];
            if (y1 - y0 <= 1e-6f) continue;
            var ym = (y0 + y1) * .5f;
            active.Clear();
            for (var i = 0; i < edges.Count; i++)
            {
                var edge = edges[i];
                if (ym <= edge.MinY || ym >= edge.MaxY) continue;
                active.Add(new EdgeCrossing(edge, edge.XAt(ym)));
            }
            if (active.Count < 2) continue;
            active.Sort(static (a, b) => a.X.CompareTo(b.X));
            if (fillRule == VectorFillRule2D.EvenOdd)
            {
                for (var i = 0; i + 1 < active.Count; i += 2) EmitStrip(active[i].Edge, active[i + 1].Edge, y0, y1, triangles);
            }
            else
            {
                var winding = 0;
                Edge? left = null;
                for (var i = 0; i < active.Count; i++)
                {
                    var crossing = active[i].Edge;
                    var before = winding;
                    winding += crossing.Winding;
                    if (before == 0 && winding != 0) left = crossing;
                    else if (before != 0 && winding == 0 && left is { } l)
                    {
                        EmitStrip(l, crossing, y0, y1, triangles);
                        left = null;
                    }
                }
            }
        }
        if (antialiasFringe <= 0f) return new VectorPathMesh2D(triangles.ToArray());
        var coverage = new List<float>(triangles.Count + contours.Sum(static contour => contour.Points.Length * 6));
        for (var index = 0; index < triangles.Count; index++) coverage.Add(1f);
        AppendFillFringes(contours, fillRule, antialiasFringe, triangles, coverage);
        return new VectorPathMesh2D(triangles.ToArray(), coverage.ToArray());
    }

    public static VectorPathMesh2D Stroke(VectorPath2D path, float width)
        => Stroke(path, new VectorStrokeStyle2D { Width = width });

    /// <summary>GPU-ready stroke tessellation supporting miter/bevel/round joins, caps and dash patterns.</summary>
    public static VectorPathMesh2D Stroke(VectorPath2D path, VectorStrokeStyle2D style)
    {
        ArgumentNullException.ThrowIfNull(path); ArgumentNullException.ThrowIfNull(style); style.Validate();
        var contours = path.Flatten(style.CurveTolerance);
        var output = new List<Vector2>();
        List<float>? coverage = style.AntialiasFringe > 0f ? new List<float>() : null;
        foreach (var contour in contours)
        {
            if (contour.Points.Length < 2) continue;
            if (style.Dashes.Length == 0) AppendStroke(contour.Points, contour.Closed);
            else foreach (var dash in BuildDashPolylines(contour.Points, contour.Closed, style)) AppendStroke(dash, false);
        }
        return new VectorPathMesh2D(output.ToArray(), coverage?.ToArray());

        void AppendStroke(Vector2[] points, bool closed)
        {
            var coreStart = output.Count;
            StrokePolyline(points, closed, style, output);
            if (coverage is null) return;
            while (coverage.Count < output.Count) coverage.Add(1f);
            AppendStrokeFringes(points, closed, style, output, coverage);
            if (coverage.Count != output.Count || coreStart > output.Count) throw new InvalidOperationException("Vector stroke coverage ABI mismatch.");
        }
    }


    private static void AppendFillFringes(IReadOnlyList<VectorPath2D.FlattenedContour> contours, VectorFillRule2D fillRule, float fringe, List<Vector2> triangles, List<float> coverage)
    {
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            var points = contours[contourIndex].Points;
            if (!contours[contourIndex].Closed || points.Length < 3) continue;
            var area = SignedArea(points);
            if (MathF.Abs(area) <= 1e-7f) continue;
            for (var index = 0; index < points.Length; index++)
            {
                var a = points[index]; var b = points[(index + 1) % points.Length]; var edge = b - a;
                var length = edge.Length(); if (length <= 1e-7f) continue;
                var right = new Vector2(edge.Y, -edge.X) / length;
                var sampleDistance = MathF.Max(1e-4f, MathF.Min(fringe * .25f, length * .01f));
                var midpoint = (a + b) * .5f;
                var rightFilled = IsFilled(midpoint + right * sampleDistance, contours, fillRule);
                var leftFilled = IsFilled(midpoint - right * sampleDistance, contours, fillRule);
                var outward = leftFilled && !rightFilled ? right : rightFilled && !leftFilled ? -right : (area > 0f ? right : -right);
                var offset = outward * fringe;
                var ao = a + offset; var bo = b + offset;
                AddCoverageTriangle(triangles, coverage, a, b, bo, 1f, 1f, 0f);
                AddCoverageTriangle(triangles, coverage, a, bo, ao, 1f, 0f, 0f);
            }
        }
    }

    private static void AddCoverageTriangle(List<Vector2> triangles, List<float> coverage, Vector2 a, Vector2 b, Vector2 c, float ca, float cb, float cc)
    {
        triangles.Add(a); triangles.Add(b); triangles.Add(c); coverage.Add(ca); coverage.Add(cb); coverage.Add(cc);
    }

    private static float SignedArea(Vector2[] points)
    {
        double area = 0d;
        for (var index = 0; index < points.Length; index++)
        {
            var a = points[index]; var b = points[(index + 1) % points.Length]; area += (double)a.X * b.Y - (double)b.X * a.Y;
        }
        return (float)(area * .5d);
    }

    private static bool IsFilled(Vector2 point, IReadOnlyList<VectorPath2D.FlattenedContour> contours, VectorFillRule2D fillRule)
    {
        if (fillRule == VectorFillRule2D.EvenOdd)
        {
            var parity = false;
            for (var index = 0; index < contours.Count; index++)
                if (contours[index].Closed && PointInPolygon(point, contours[index].Points)) parity = !parity;
            return parity;
        }
        var winding = 0;
        for (var contourIndex = 0; contourIndex < contours.Count; contourIndex++)
        {
            var polygon = contours[contourIndex].Points;
            if (!contours[contourIndex].Closed || polygon.Length < 3) continue;
            for (var i = 0; i < polygon.Length; i++)
            {
                var a = polygon[i]; var b = polygon[(i + 1) % polygon.Length];
                if (a.Y <= point.Y)
                {
                    if (b.Y > point.Y && Cross(b - a, point - a) > 0f) winding++;
                }
                else if (b.Y <= point.Y && Cross(b - a, point - a) < 0f) winding--;
            }
        }
        return winding != 0;
    }

    private static bool PointInPolygon(Vector2 point, Vector2[] polygon)
    {
        var inside = false;
        for (var i = 0; i < polygon.Length; i++)
        {
            var a = polygon[i]; var b = polygon[(i + 1) % polygon.Length];
            if ((a.Y > point.Y) == (b.Y > point.Y)) continue;
            var x = (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X;
            if (point.X < x) inside = !inside;
        }
        return inside;
    }

    private static IEnumerable<Vector2[]> BuildDashPolylines(Vector2[] points, bool closed, VectorStrokeStyle2D style)
    {
        var pattern = style.Dashes;
        var patternLength = pattern.Sum();
        var offset = style.DashOffset % patternLength; if (offset < 0f) offset += patternLength;
        var patternIndex = 0;
        while (offset >= pattern[patternIndex]) { offset -= pattern[patternIndex]; patternIndex = (patternIndex + 1) % pattern.Length; }
        var remainingPattern = pattern[patternIndex] - offset;
        var draw = (patternIndex & 1) == 0;
        List<Vector2>? current = draw ? new List<Vector2>() : null;
        var segmentCount = closed ? points.Length : points.Length - 1;
        for (var i = 0; i < segmentCount; i++)
        {
            var a = points[i]; var b = points[(i + 1) % points.Length]; var delta = b - a; var len = delta.Length();
            if (len <= 1e-7f) continue;
            var consumed = 0f;
            while (consumed < len - 1e-7f)
            {
                var take = MathF.Min(remainingPattern, len - consumed);
                var p0 = a + delta * (consumed / len); var p1 = a + delta * ((consumed + take) / len);
                if (draw)
                {
                    current ??= new List<Vector2>();
                    if (current.Count == 0) current.Add(p0);
                    current.Add(p1);
                }
                consumed += take; remainingPattern -= take;
                if (remainingPattern <= 1e-6f)
                {
                    if (draw && current is { Count: >= 2 }) yield return current.ToArray();
                    current = null;
                    patternIndex = (patternIndex + 1) % pattern.Length;
                    draw = (patternIndex & 1) == 0;
                    remainingPattern = pattern[patternIndex];
                }
            }
        }
        if (draw && current is { Count: >= 2 }) yield return current.ToArray();
    }

    private static void StrokePolyline(Vector2[] points, bool closed, VectorStrokeStyle2D style, List<Vector2> output)
    {
        var n = points.Length; if (n < 2) return;
        var half = style.Width * .5f;
        var segmentCount = closed ? n : n - 1;
        var dirs = new Vector2[segmentCount]; var normals = new Vector2[segmentCount];
        for (var i = 0; i < segmentCount; i++)
        {
            var delta = points[(i + 1) % n] - points[i]; var len = delta.Length();
            if (len <= 1e-7f) { dirs[i] = Vector2.UnitX; normals[i] = Vector2.UnitY * half; continue; }
            dirs[i] = delta / len; normals[i] = new Vector2(-dirs[i].Y, dirs[i].X) * half;
        }
        for (var i = 0; i < segmentCount; i++)
        {
            var a = points[i]; var b = points[(i + 1) % n]; var normal = normals[i];
            if (!closed && i == 0 && style.Cap == VectorLineCap2D.Square) a -= dirs[i] * half;
            if (!closed && i == segmentCount - 1 && style.Cap == VectorLineCap2D.Square) b += dirs[i] * half;
            AddQuad(output, a - normal, b - normal, b + normal, a + normal);
        }
        var firstJoin = closed ? 0 : 1; var lastJoin = closed ? n : n - 1;
        for (var i = firstJoin; i < lastJoin; i++)
        {
            var prev = (i - 1 + segmentCount) % segmentCount; var next = i % segmentCount; var p = points[i % n];
            AddJoin(output, p, dirs[prev], dirs[next], normals[prev], normals[next], style);
        }
        if (!closed && style.Cap == VectorLineCap2D.Round)
        {
            AddRoundCap(output, points[0], -dirs[0], half);
            AddRoundCap(output, points[^1], dirs[^1], half);
        }
    }

    private static void AppendStrokeFringes(Vector2[] points, bool closed, VectorStrokeStyle2D style, List<Vector2> output, List<float> coverage)
    {
        var n = points.Length;
        if (n < 2 || style.AntialiasFringe <= 0f) return;
        var half = style.Width * .5f;
        var outerHalf = half + style.AntialiasFringe;
        var segmentCount = closed ? n : n - 1;
        var dirs = new Vector2[segmentCount];
        var normals = new Vector2[segmentCount];
        for (var i = 0; i < segmentCount; i++)
        {
            var delta = points[(i + 1) % n] - points[i];
            var length = delta.Length();
            if (length <= 1e-7f) { dirs[i] = Vector2.UnitX; normals[i] = Vector2.UnitY; }
            else { dirs[i] = delta / length; normals[i] = new Vector2(-dirs[i].Y, dirs[i].X); }
        }

        for (var i = 0; i < segmentCount; i++)
        {
            var a = points[i]; var b = points[(i + 1) % n]; var direction = dirs[i]; var normal = normals[i];
            if (!closed && i == 0 && style.Cap == VectorLineCap2D.Square) a -= direction * half;
            if (!closed && i == segmentCount - 1 && style.Cap == VectorLineCap2D.Square) b += direction * half;
            var inner = normal * half; var outer = normal * outerHalf;
            AddCoverageQuad(output, coverage, a + inner, b + inner, b + outer, a + outer, 1f, 1f, 0f, 0f);
            AddCoverageQuad(output, coverage, b - inner, a - inner, a - outer, b - outer, 1f, 1f, 0f, 0f);
        }

        var firstJoin = closed ? 0 : 1; var lastJoin = closed ? n : n - 1;
        for (var i = firstJoin; i < lastJoin; i++)
        {
            var previous = (i - 1 + segmentCount) % segmentCount; var next = i % segmentCount; var p = points[i % n];
            AppendJoinFringe(output, coverage, p, dirs[previous], dirs[next], normals[previous], normals[next], style, half, outerHalf);
        }

        if (closed) return;
        if (style.Cap == VectorLineCap2D.Round)
        {
            AppendArcFringe(output, coverage, points[0], normals[0] * half, -normals[0] * half, clockwise: true, forcedDirection: -dirs[0], style.AntialiasFringe);
            AppendArcFringe(output, coverage, points[^1], -normals[^1] * half, normals[^1] * half, clockwise: true, forcedDirection: dirs[^1], style.AntialiasFringe);
        }
        else
        {
            var start = points[0] - (style.Cap == VectorLineCap2D.Square ? dirs[0] * half : Vector2.Zero);
            var end = points[^1] + (style.Cap == VectorLineCap2D.Square ? dirs[^1] * half : Vector2.Zero);
            AddCapFringe(output, coverage, start, dirs[0], normals[0], half, style.AntialiasFringe, startCap: true);
            AddCapFringe(output, coverage, end, dirs[^1], normals[^1], half, style.AntialiasFringe, startCap: false);
        }
    }

    private static void AppendJoinFringe(List<Vector2> output, List<float> coverage, Vector2 p, Vector2 d0, Vector2 d1, Vector2 unitN0, Vector2 unitN1, VectorStrokeStyle2D style, float half, float outerHalf)
    {
        var cross = Cross(d0, d1);
        if (MathF.Abs(cross) <= 1e-6f) return;
        var side = cross > 0f ? -1f : 1f;
        var inner0 = unitN0 * (half * side); var inner1 = unitN1 * (half * side);
        var outer0 = unitN0 * (outerHalf * side); var outer1 = unitN1 * (outerHalf * side);
        if (style.Join == VectorLineJoin2D.Round)
        {
            AppendArcFringe(output, coverage, p, inner0, inner1, clockwise: cross > 0f, forcedDirection: null, style.AntialiasFringe);
            return;
        }
        if (style.Join == VectorLineJoin2D.Miter
            && TryLineIntersection(p + inner0, d0, p + inner1, d1, out var innerMiter)
            && Vector2.Distance(p, innerMiter) <= style.MiterLimit * half
            && TryLineIntersection(p + outer0, d0, p + outer1, d1, out var outerMiter))
        {
            AddCoverageQuad(output, coverage, p + inner0, innerMiter, outerMiter, p + outer0, 1f, 1f, 0f, 0f);
            AddCoverageQuad(output, coverage, innerMiter, p + inner1, p + outer1, outerMiter, 1f, 1f, 0f, 0f);
            return;
        }
        AddCoverageQuad(output, coverage, p + inner0, p + inner1, p + outer1, p + outer0, 1f, 1f, 0f, 0f);
    }

    private static void AddCapFringe(List<Vector2> output, List<float> coverage, Vector2 center, Vector2 direction, Vector2 unitNormal, float half, float fringe, bool startCap)
    {
        var outward = direction * (startCap ? -fringe : fringe);
        var a = center - unitNormal * half; var b = center + unitNormal * half;
        AddCoverageQuad(output, coverage, a, b, b + outward, a + outward, 1f, 1f, 0f, 0f);
    }

    private static void AppendArcFringe(List<Vector2> output, List<float> coverage, Vector2 center, Vector2 from, Vector2 to, bool clockwise, Vector2? forcedDirection, float fringe)
    {
        var innerRadius = from.Length();
        if (innerRadius <= 1e-7f) return;
        var outerRadius = innerRadius + fringe;
        var a0 = MathF.Atan2(from.Y, from.X); var a1 = MathF.Atan2(to.Y, to.X); var delta = a1 - a0;
        if (clockwise) { while (delta <= 0f) delta += MathF.Tau; }
        else { while (delta >= 0f) delta -= MathF.Tau; }
        if (forcedDirection is { } dir)
        {
            var mid = a0 + delta * .5f; var m = new Vector2(MathF.Cos(mid), MathF.Sin(mid));
            if (Vector2.Dot(m, dir) < 0f) delta += delta > 0f ? -MathF.Tau : MathF.Tau;
        }
        var segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(delta) * MathF.Sqrt(MathF.Max(1f, outerRadius)) * .5f), 2, 32);
        for (var i = 0; i < segments; i++)
        {
            var t0 = i / (float)segments; var t1 = (i + 1) / (float)segments;
            var angle0 = a0 + delta * t0; var angle1 = a0 + delta * t1;
            var unit0 = new Vector2(MathF.Cos(angle0), MathF.Sin(angle0)); var unit1 = new Vector2(MathF.Cos(angle1), MathF.Sin(angle1));
            AddCoverageQuad(output, coverage, center + unit0 * innerRadius, center + unit1 * innerRadius, center + unit1 * outerRadius, center + unit0 * outerRadius, 1f, 1f, 0f, 0f);
        }
    }

    private static void AddCoverageQuad(List<Vector2> output, List<float> coverage, Vector2 a, Vector2 b, Vector2 c, Vector2 d, float ca, float cb, float cc, float cd)
    {
        AddCoverageTriangle(output, coverage, a, b, c, ca, cb, cc);
        AddCoverageTriangle(output, coverage, a, c, d, ca, cc, cd);
    }

    private static void AddJoin(List<Vector2> output, Vector2 p, Vector2 d0, Vector2 d1, Vector2 n0, Vector2 n1, VectorStrokeStyle2D style)
    {
        var cross = Cross(d0, d1); if (MathF.Abs(cross) <= 1e-6f) return;
        var side = cross > 0f ? -1f : 1f;
        var a = p + n0 * side; var b = p + n1 * side;
        if (style.Join == VectorLineJoin2D.Round)
        {
            AddArcFan(output, p, a - p, b - p, cross > 0f); return;
        }
        if (style.Join == VectorLineJoin2D.Miter && TryLineIntersection(a, d0, b, d1, out var miter) && Vector2.Distance(p, miter) <= style.MiterLimit * style.Width * .5f)
        {
            output.Add(a); output.Add(miter); output.Add(b); return;
        }
        output.Add(a); output.Add(p); output.Add(b);
    }

    private static void AddRoundCap(List<Vector2> output, Vector2 center, Vector2 direction, float radius)
    {
        var normal = new Vector2(-direction.Y, direction.X) * radius;
        AddArcFan(output, center, normal, -normal, clockwise: Vector2.Dot(direction, new Vector2(1, 0)) >= -2f, forcedDirection: direction);
    }

    private static void AddArcFan(List<Vector2> output, Vector2 center, Vector2 from, Vector2 to, bool clockwise, Vector2? forcedDirection = null)
    {
        var a0 = MathF.Atan2(from.Y, from.X); var a1 = MathF.Atan2(to.Y, to.X);
        var delta = a1 - a0;
        if (clockwise) { while (delta <= 0f) delta += MathF.Tau; }
        else { while (delta >= 0f) delta -= MathF.Tau; }
        if (forcedDirection is { } dir)
        {
            var mid = a0 + delta * .5f; var m = new Vector2(MathF.Cos(mid), MathF.Sin(mid));
            if (Vector2.Dot(m, dir) < 0f) delta += delta > 0f ? -MathF.Tau : MathF.Tau;
        }
        var segments = Math.Clamp((int)MathF.Ceiling(MathF.Abs(delta) * MathF.Sqrt(MathF.Max(1f, from.Length())) * .5f), 2, 32);
        var previous = center + from;
        for (var i = 1; i <= segments; i++)
        {
            var angle = a0 + delta * (i / (float)segments); var next = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * from.Length();
            output.Add(center); output.Add(previous); output.Add(next); previous = next;
        }
    }

    private static bool TryLineIntersection(Vector2 p, Vector2 r, Vector2 q, Vector2 s, out Vector2 intersection)
    {
        var cross = Cross(r, s); if (MathF.Abs(cross) <= 1e-6f) { intersection = default; return false; }
        var t = Cross(q - p, s) / cross; intersection = p + t * r; return true;
    }

    private static void EmitStrip(Edge left, Edge right, float y0, float y1, List<Vector2> output)
    {
        var l0 = new Vector2(left.XAt(y0), y0); var l1 = new Vector2(left.XAt(y1), y1);
        var r0 = new Vector2(right.XAt(y0), y0); var r1 = new Vector2(right.XAt(y1), y1);
        if (r0.X < l0.X && r1.X < l1.X) { (l0, r0) = (r0, l0); (l1, r1) = (r1, l1); }
        if (MathF.Max(r0.X - l0.X, r1.X - l1.X) <= 1e-6f) return;
        output.Add(l0); output.Add(r0); output.Add(r1); output.Add(l0); output.Add(r1); output.Add(l1);
    }
    private static void AddQuad(List<Vector2> output, Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    { output.Add(a); output.Add(b); output.Add(c); output.Add(a); output.Add(c); output.Add(d); }
    private static void CompactSorted(List<float> values)
    {
        if (values.Count < 2) return; var write = 1;
        for (var read = 1; read < values.Count; read++) if (MathF.Abs(values[read] - values[write - 1]) > 1e-6f) values[write++] = values[read];
        if (write < values.Count) values.RemoveRange(write, values.Count - write);
    }
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    private readonly struct Edge
    {
        public Edge(Vector2 a, Vector2 b) { A = a; B = b; MinY = MathF.Min(a.Y, b.Y); MaxY = MathF.Max(a.Y, b.Y); Winding = b.Y > a.Y ? 1 : -1; }
        public Vector2 A { get; } public Vector2 B { get; } public float MinY { get; } public float MaxY { get; } public int Winding { get; }
        public float XAt(float y) { var t = (y - A.Y) / (B.Y - A.Y); return A.X + (B.X - A.X) * t; }
    }
    private readonly record struct EdgeCrossing(Edge Edge, float X);
}
