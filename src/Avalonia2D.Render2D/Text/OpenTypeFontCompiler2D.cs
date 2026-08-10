using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Text;

public sealed record OpenTypeFontCompilerOptions2D
{
    /// <summary>Unicode scalars to bake. Null enumerates the font cmap up to MaximumGlyphs.</summary>
    public IReadOnlyCollection<int>? CodePoints { get; init; }
    public int EmPixelSize { get; init; } = 48;
    public int DistanceRangePixels { get; init; } = 8;
    public int MaximumGlyphs { get; init; } = 8_192;
    public int MaximumBitmapDimension { get; init; } = 512;

    internal void Validate()
    {
        if (EmPixelSize is < 12 or > 512) throw new ArgumentOutOfRangeException(nameof(EmPixelSize));
        if (DistanceRangePixels is < 2 or > 64) throw new ArgumentOutOfRangeException(nameof(DistanceRangePixels));
        if (MaximumGlyphs is < 1 or > 65_536) throw new ArgumentOutOfRangeException(nameof(MaximumGlyphs));
        if (MaximumBitmapDimension is < 32 or > 2_048) throw new ArgumentOutOfRangeException(nameof(MaximumBitmapDimension));
        if (CodePoints is not null)
            foreach (var codePoint in CodePoints)
                if (!Rune.IsValid(codePoint)) throw new ArgumentOutOfRangeException(nameof(CodePoints), $"U+{codePoint:X} is not a Unicode scalar.");
    }
}

/// <summary>
/// Portable TrueType/OpenType-with-glyf compiler. It parses cmap/hhea/hmtx/loca/glyf/kern plus a useful
/// production subset of GSUB/GPOS (single substitutions, ligatures and pair positioning), then bakes SDF
/// glyphs for GPU rendering. CFF/CFF2 outlines are rejected explicitly rather than routed through a CPU renderer.
/// </summary>
public static class OpenTypeFontCompiler2D
{
    public static FontAsset2D Compile(ReadOnlySpan<byte> fontBytes, OpenTypeFontCompilerOptions2D? options = null)
    {
        options ??= new OpenTypeFontCompilerOptions2D();
        options.Validate();
        var sfnt = new Sfnt(fontBytes);
        if (!sfnt.HasTable("glyf") || !sfnt.HasTable("loca"))
            throw new NotSupportedException("This portable compiler requires TrueType 'glyf/loca' outlines. CFF/CFF2 fonts must be compiled through a registered production compiler or precompiled to A2DFONT3; no CPU raster fallback is used.");

        var unitsPerEm = sfnt.ReadU16("head", 18);
        if (unitsPerEm == 0) throw new InvalidDataException("OpenType unitsPerEm is zero.");
        var indexToLocFormat = sfnt.ReadI16("head", 50);
        if (indexToLocFormat is not (0 or 1)) throw new InvalidDataException($"Unsupported indexToLocFormat {indexToLocFormat}.");
        var numGlyphs = sfnt.ReadU16("maxp", 4);
        if (numGlyphs == 0) throw new InvalidDataException("OpenType numGlyphs is zero.");
        var ascent = sfnt.ReadI16("hhea", 4) / (float)unitsPerEm;
        var descent = sfnt.ReadI16("hhea", 6) / (float)unitsPerEm;
        var lineGap = sfnt.ReadI16("hhea", 8) / (float)unitsPerEm;
        var hMetricCount = sfnt.ReadU16("hhea", 34);
        var familyName = ReadFamilyName(sfnt) ?? "OpenType";

        var cmap = Cmap.Create(sfnt);
        var requested = options.CodePoints is null
            ? cmap.EnumerateMappings(options.MaximumGlyphs).ToArray()
            : options.CodePoints.Distinct().Select(cp => new KeyValuePair<int, int>(cp, cmap.Map(cp))).Where(static pair => pair.Value != 0 || pair.Key == 0).Take(options.MaximumGlyphs).ToArray();
        if (requested.Length == 0) throw new InvalidDataException("OpenType font contains no selected cmap glyphs.");

        var shaping = OpenTypeLayoutParser.Parse(sfnt);
        var glyphIds = new HashSet<int>(requested.Select(static pair => pair.Value));
        foreach (var id in shaping.EnumerateReferencedGlyphIds()) glyphIds.Add(id);
        if (glyphIds.Any(id => (uint)id >= numGlyphs))
            throw new InvalidDataException("cmap/GSUB/GPOS references a glyph id outside maxp.numGlyphs.");
        if (glyphIds.Count > options.MaximumGlyphs)
            throw new InvalidOperationException($"Selected cmap + shaping substitutions require {glyphIds.Count:N0} glyphs, exceeding MaximumGlyphs={options.MaximumGlyphs:N0}.");

        var primaryCodePointByGlyph = new Dictionary<int, int>();
        foreach (var mapping in requested) primaryCodePointByGlyph.TryAdd(mapping.Value, mapping.Key);
        var outlines = new TrueTypeOutlines(sfnt, numGlyphs, indexToLocFormat);
        var metrics = new HorizontalMetrics(sfnt, numGlyphs, hMetricCount);
        var glyphs = new List<FontGlyph2D>(glyphIds.Count);
        foreach (var glyphId in glyphIds.Order())
        {
            if ((uint)glyphId >= numGlyphs) continue;
            var codePoint = primaryCodePointByGlyph.TryGetValue(glyphId, out var cp) ? cp : -1;
            var outline = outlines.Load(glyphId);
            var advanceWidth = metrics.GetAdvanceWidth(glyphId);
            glyphs.Add(BakeGlyph(glyphId, codePoint, outline, advanceWidth, ascent, unitsPerEm, options));
        }

        var unicodeMappings = requested.Select(static pair => new FontUnicodeMapping2D(pair.Key, pair.Value)).ToArray();

        var kerning = ReadLegacyKerning(sfnt, cmap, requested);
        return new FontAsset2D(familyName, ascent, descent, lineGap, glyphs, kerning, shaping, unicodeMappings);
    }

    private static FontGlyph2D BakeGlyph(int glyphId, int codePoint, GlyphOutline outline, ushort advanceWidth, float ascentEm, ushort unitsPerEm, OpenTypeFontCompilerOptions2D options)
    {
        var advance = advanceWidth / (float)unitsPerEm;
        var scale = options.EmPixelSize / (float)unitsPerEm;
        var padding = options.DistanceRangePixels + 2;
        if (outline.Contours.Count == 0)
        {
            return new FontGlyph2D(glyphId, codePoint, advance, Vector2.Zero, Vector2.Zero, 4, 4, GlyphDistanceFieldKind2D.Sdf, new byte[16]);
        }

        var minX = outline.MinX;
        var maxX = outline.MaxX;
        var minY = outline.MinY;
        var maxY = outline.MaxY;
        var width = Math.Max(1, (int)MathF.Ceiling((maxX - minX) * scale) + padding * 2);
        var height = Math.Max(1, (int)MathF.Ceiling((maxY - minY) * scale) + padding * 2);
        if (width > options.MaximumBitmapDimension || height > options.MaximumBitmapDimension)
            throw new InvalidDataException($"Glyph {glyphId} requires an SDF bitmap {width}x{height}, exceeding MaximumBitmapDimension={options.MaximumBitmapDimension}.");

        var segments = outline.Flatten(scale);
        var sdf = new byte[checked(width * height)];
        var unitsPerPixel = 1f / scale;
        var rangeUnits = options.DistanceRangePixels * unitsPerPixel;
        for (var y = 0; y < height; y++)
        {
            // bitmap Y grows downward; font Y grows upward
            var fontY = maxY + padding * unitsPerPixel - (y + 0.5f) * unitsPerPixel;
            for (var x = 0; x < width; x++)
            {
                var fontX = minX - padding * unitsPerPixel + (x + 0.5f) * unitsPerPixel;
                var point = new Vector2(fontX, fontY);
                var inside = IsInside(point, segments);
                var distance = MinimumDistance(point, segments);
                var signed = inside ? distance : -distance;
                var normalized = 0.5f + 0.5f * Math.Clamp(signed / rangeUnits, -1f, 1f);
                sdf[y * width + x] = (byte)Math.Clamp((int)MathF.Round(normalized * 255f), 0, 255);
            }
        }

        var padEm = padding / (float)options.EmPixelSize;
        var bearing = new Vector2(minX / (float)unitsPerEm - padEm, ascentEm - maxY / (float)unitsPerEm - padEm);
        var size = new Vector2(width / (float)options.EmPixelSize, height / (float)options.EmPixelSize);
        return new FontGlyph2D(glyphId, codePoint, advance, bearing, size, width, height, GlyphDistanceFieldKind2D.Sdf, sdf);
    }

    private static float MinimumDistance(Vector2 point, IReadOnlyList<LineSegment> segments)
    {
        var minimumSquared = float.PositiveInfinity;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            var delta = segment.B - segment.A;
            var lengthSquared = delta.LengthSquared();
            var t = lengthSquared <= 1e-12f ? 0f : Math.Clamp(Vector2.Dot(point - segment.A, delta) / lengthSquared, 0f, 1f);
            var d = point - (segment.A + delta * t);
            minimumSquared = MathF.Min(minimumSquared, d.LengthSquared());
        }
        return MathF.Sqrt(minimumSquared);
    }

    private static bool IsInside(Vector2 point, IReadOnlyList<LineSegment> segments)
    {
        var inside = false;
        for (var index = 0; index < segments.Count; index++)
        {
            var a = segments[index].A;
            var b = segments[index].B;
            if ((a.Y > point.Y) == (b.Y > point.Y)) continue;
            var x = (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X;
            if (point.X < x) inside = !inside;
        }
        return inside;
    }

    private static IEnumerable<FontKerningPair2D> ReadLegacyKerning(Sfnt sfnt, Cmap cmap, IReadOnlyList<KeyValuePair<int, int>> mappings)
    {
        if (!sfnt.TryGetTable("kern", out var table) || table.Length < 4) return Array.Empty<FontKerningPair2D>();
        var glyphToCodePoint = new Dictionary<int, int>();
        foreach (var pair in mappings) glyphToCodePoint.TryAdd(pair.Value, pair.Key);
        var result = new List<FontKerningPair2D>();
        var version = sfnt.U16(table.Offset);
        var subtableCount = sfnt.U16(table.Offset + 2);
        var cursor = table.Offset + 4;
        if (version != 0) return result;
        for (var sub = 0; sub < subtableCount && cursor + 6 <= table.End; sub++)
        {
            var length = sfnt.U16(cursor + 2);
            var coverage = sfnt.U16(cursor + 4);
            var format = coverage >> 8;
            if (format == 0 && cursor + length <= table.End && length >= 14)
            {
                var pairCount = sfnt.U16(cursor + 6);
                var pairCursor = cursor + 14;
                for (var index = 0; index < pairCount && pairCursor + 6 <= cursor + length; index++, pairCursor += 6)
                {
                    var left = sfnt.U16(pairCursor);
                    var right = sfnt.U16(pairCursor + 2);
                    var value = sfnt.I16(pairCursor + 4);
                    if (!glyphToCodePoint.TryGetValue(left, out var leftCp) || !glyphToCodePoint.TryGetValue(right, out var rightCp)) continue;
                    result.Add(new FontKerningPair2D(leftCp, rightCp, value / (float)sfnt.ReadU16("head", 18)));
                }
            }
            if (length < 6) break;
            cursor += length;
        }
        return result;
    }

    private static string? ReadFamilyName(Sfnt sfnt)
    {
        if (!sfnt.TryGetTable("name", out var table) || table.Length < 6) return null;
        var count = sfnt.U16(table.Offset + 2);
        var stringOffset = sfnt.U16(table.Offset + 4);
        for (var pass = 0; pass < 2; pass++)
        {
            for (var index = 0; index < count; index++)
            {
                var record = table.Offset + 6 + index * 12;
                if (record + 12 > table.End) break;
                var platform = sfnt.U16(record);
                var nameId = sfnt.U16(record + 6);
                if (nameId != (pass == 0 ? 16 : 1)) continue;
                var length = sfnt.U16(record + 8);
                var offset = sfnt.U16(record + 10);
                var start64 = (long)table.Offset + stringOffset + offset;
                if (start64 < table.Offset || start64 > table.End - length) continue;
                var start = (int)start64;
                try
                {
                    var value = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(sfnt.Bytes, start, length) : Encoding.ASCII.GetString(sfnt.Bytes, start, length);
                    if (!string.IsNullOrWhiteSpace(value)) return value.Trim('\0', ' ');
                }
                catch { }
            }
        }
        return null;
    }

    private readonly record struct LineSegment(Vector2 A, Vector2 B);

    private sealed class HorizontalMetrics
    {
        private readonly ushort[] _advance;
        public HorizontalMetrics(Sfnt sfnt, int numGlyphs, int hMetricCount)
        {
            _advance = new ushort[numGlyphs];
            if (hMetricCount <= 0 || hMetricCount > numGlyphs) throw new InvalidDataException("Invalid numberOfHMetrics.");
            ushort lastAdvance = 0;
            for (var glyph = 0; glyph < numGlyphs; glyph++)
            {
                if (glyph < hMetricCount)
                {
                    lastAdvance = sfnt.ReadU16("hmtx", glyph * 4);
                }
                _advance[glyph] = lastAdvance;
            }
        }
        public ushort GetAdvanceWidth(int glyphId) => _advance[glyphId];
    }

    private sealed class TrueTypeOutlines
    {
        private const ushort ArgWords = 0x0001;
        private const ushort ArgsAreXY = 0x0002;
        private const ushort MoreComponents = 0x0020;
        private const ushort WeHaveScale = 0x0008;
        private const ushort WeHaveXYScale = 0x0040;
        private const ushort WeHave2x2 = 0x0080;
        private readonly Sfnt _sfnt;
        private readonly uint[] _offsets;
        private readonly Dictionary<int, GlyphOutline> _cache = new();

        public TrueTypeOutlines(Sfnt sfnt, int numGlyphs, short locaFormat)
        {
            _sfnt = sfnt;
            _offsets = new uint[numGlyphs + 1];
            if (locaFormat == 0)
            {
                for (var i = 0; i <= numGlyphs; i++) _offsets[i] = (uint)(sfnt.ReadU16("loca", i * 2) * 2);
            }
            else if (locaFormat == 1)
            {
                for (var i = 0; i <= numGlyphs; i++) _offsets[i] = sfnt.ReadU32("loca", i * 4);
            }
            else throw new InvalidDataException("Unsupported indexToLocFormat.");
        }

        public GlyphOutline Load(int glyphId) => Load(glyphId, 0);

        private GlyphOutline Load(int glyphId, int depth)
        {
            if (_cache.TryGetValue(glyphId, out var cached)) return cached;
            if (depth > 16) throw new InvalidDataException("Composite glyph recursion exceeds 16 levels.");
            if ((uint)glyphId >= _offsets.Length - 1) throw new ArgumentOutOfRangeException(nameof(glyphId));
            var table = _sfnt.GetTable("glyf");
            var startOffset = _offsets[glyphId];
            var endOffset = _offsets[glyphId + 1];
            if (startOffset == endOffset) return Cache(glyphId, GlyphOutline.Empty);
            if (endOffset < startOffset || endOffset > table.Length) throw new InvalidDataException("Invalid loca/glyf offsets.");
            var start = checked(table.Offset + (int)startOffset);
            var end = checked(table.Offset + (int)endOffset);
            RequireGlyphRange(start, 10, end);
            var contourCount = _sfnt.I16(start);
            var bounds = new Bounds(_sfnt.I16(start + 2), _sfnt.I16(start + 4), _sfnt.I16(start + 6), _sfnt.I16(start + 8));
            return contourCount >= 0 ? Cache(glyphId, ReadSimple(start, end, contourCount, bounds)) : Cache(glyphId, ReadComposite(start, end, bounds, depth));
        }

        private GlyphOutline ReadSimple(int start, int end, int contourCount, Bounds bounds)
        {
            if (contourCount == 0) return GlyphOutline.Empty;
            RequireGlyphRange(start + 10, checked(contourCount * 2 + 2), end);
            var endPts = new ushort[contourCount];
            var cursor = start + 10;
            ushort previousEnd = 0;
            for (var i = 0; i < contourCount; i++, cursor += 2)
            {
                endPts[i] = _sfnt.U16(cursor);
                if (i > 0 && endPts[i] <= previousEnd) throw new InvalidDataException("TrueType contour endpoints are not strictly increasing.");
                previousEnd = endPts[i];
            }
            var pointCount = checked(endPts[^1] + 1);
            var instructionLength = _sfnt.U16(cursor);
            RequireGlyphRange(cursor + 2, instructionLength, end);
            cursor = checked(cursor + 2 + instructionLength);
            var flags = new byte[pointCount];
            for (var point = 0; point < pointCount; point++)
            {
                RequireGlyphRange(cursor, 1, end);
                var flag = _sfnt.U8(cursor++);
                flags[point] = flag;
                if ((flag & 0x08) == 0) continue;
                RequireGlyphRange(cursor, 1, end);
                var repeats = _sfnt.U8(cursor++);
                if (repeats > pointCount - point - 1) throw new InvalidDataException("TrueType simple-glyph repeat flags exceed the point count.");
                for (var repeat = 0; repeat < repeats; repeat++) flags[++point] = flag;
            }
            var x = new short[pointCount];
            var currentX = 0;
            for (var point = 0; point < pointCount; point++)
            {
                var flag = flags[point];
                if ((flag & 0x02) != 0)
                {
                    RequireGlyphRange(cursor, 1, end);
                    var delta = _sfnt.U8(cursor++);
                    currentX += (flag & 0x10) != 0 ? delta : -delta;
                }
                else if ((flag & 0x10) == 0)
                {
                    RequireGlyphRange(cursor, 2, end);
                    currentX += _sfnt.I16(cursor); cursor += 2;
                }
                x[point] = checked((short)currentX);
            }
            var y = new short[pointCount];
            var currentY = 0;
            for (var point = 0; point < pointCount; point++)
            {
                var flag = flags[point];
                if ((flag & 0x04) != 0)
                {
                    RequireGlyphRange(cursor, 1, end);
                    var delta = _sfnt.U8(cursor++);
                    currentY += (flag & 0x20) != 0 ? delta : -delta;
                }
                else if ((flag & 0x20) == 0)
                {
                    RequireGlyphRange(cursor, 2, end);
                    currentY += _sfnt.I16(cursor); cursor += 2;
                }
                y[point] = checked((short)currentY);
            }
            var contours = new List<GlyphContour>(contourCount);
            var first = 0;
            foreach (var contourEnd in endPts)
            {
                var points = new GlyphPoint[contourEnd - first + 1];
                for (var point = first; point <= contourEnd; point++) points[point - first] = new GlyphPoint(new Vector2(x[point], y[point]), (flags[point] & 1) != 0);
                contours.Add(new GlyphContour(points));
                first = contourEnd + 1;
            }
            return new GlyphOutline(contours, bounds);
        }

        private GlyphOutline ReadComposite(int start, int end, Bounds bounds, int depth)
        {
            var contours = new List<GlyphContour>();
            var cursor = start + 10;
            ushort flags;
            do
            {
                RequireGlyphRange(cursor, 4, end);
                flags = _sfnt.U16(cursor); var componentGlyph = _sfnt.U16(cursor + 2); cursor += 4;
                int arg1, arg2;
                if ((flags & ArgWords) != 0) { RequireGlyphRange(cursor, 4, end); arg1 = _sfnt.I16(cursor); arg2 = _sfnt.I16(cursor + 2); cursor += 4; }
                else { RequireGlyphRange(cursor, 2, end); arg1 = unchecked((sbyte)_sfnt.U8(cursor)); arg2 = unchecked((sbyte)_sfnt.U8(cursor + 1)); cursor += 2; }
                if ((flags & ArgsAreXY) == 0) throw new NotSupportedException("Composite glyph point-matching arguments are not supported by the portable compiler.");
                var m11 = 1f; var m12 = 0f; var m21 = 0f; var m22 = 1f;
                if ((flags & WeHaveScale) != 0) { RequireGlyphRange(cursor, 2, end); var s = _sfnt.F2Dot14(cursor); cursor += 2; m11 = m22 = s; }
                else if ((flags & WeHaveXYScale) != 0) { RequireGlyphRange(cursor, 4, end); m11 = _sfnt.F2Dot14(cursor); m22 = _sfnt.F2Dot14(cursor + 2); cursor += 4; }
                else if ((flags & WeHave2x2) != 0) { RequireGlyphRange(cursor, 8, end); m11 = _sfnt.F2Dot14(cursor); m12 = _sfnt.F2Dot14(cursor + 2); m21 = _sfnt.F2Dot14(cursor + 4); m22 = _sfnt.F2Dot14(cursor + 6); cursor += 8; }
                var transform = new Matrix3x2(m11, m12, m21, m22, arg1, arg2);
                var child = Load(componentGlyph, depth + 1);
                foreach (var contour in child.Contours)
                {
                    var points = new GlyphPoint[contour.Points.Length];
                    for (var i = 0; i < points.Length; i++) points[i] = new GlyphPoint(Vector2.Transform(contour.Points[i].Position, transform), contour.Points[i].OnCurve);
                    contours.Add(new GlyphContour(points));
                }
            } while ((flags & MoreComponents) != 0);
            return new GlyphOutline(contours, bounds);
        }

        private static void RequireGlyphRange(int offset, int size, int end)
        {
            if (offset < 0 || size < 0 || offset > end - size) throw new InvalidDataException("TrueType glyph data is truncated.");
        }

        private GlyphOutline Cache(int glyphId, GlyphOutline outline) { _cache[glyphId] = outline; return outline; }
    }

    private readonly record struct Bounds(short MinX, short MinY, short MaxX, short MaxY);
    private readonly record struct GlyphPoint(Vector2 Position, bool OnCurve);
    private sealed record GlyphContour(GlyphPoint[] Points);

    private sealed class GlyphOutline
    {
        public static GlyphOutline Empty { get; } = new(new List<GlyphContour>(), new Bounds(0, 0, 0, 0));
        public GlyphOutline(List<GlyphContour> contours, Bounds bounds) { Contours = contours; MinX = bounds.MinX; MinY = bounds.MinY; MaxX = bounds.MaxX; MaxY = bounds.MaxY; }
        public List<GlyphContour> Contours { get; }
        public float MinX { get; }
        public float MinY { get; }
        public float MaxX { get; }
        public float MaxY { get; }

        public List<LineSegment> Flatten(float pixelScale)
        {
            var result = new List<LineSegment>(128);
            foreach (var contour in Contours) FlattenContour(contour.Points, pixelScale, result);
            return result;
        }

        private static void FlattenContour(GlyphPoint[] points, float pixelScale, List<LineSegment> output)
        {
            if (points.Length == 0) return;
            var first = points[0];
            var last = points[^1];
            Vector2 start;
            var index = 0;
            if (first.OnCurve) { start = first.Position; index = 1; }
            else if (last.OnCurve) { start = last.Position; }
            else { start = (last.Position + first.Position) * 0.5f; }
            var current = start;
            var consumed = 0;
            while (consumed < points.Length)
            {
                var p = points[index % points.Length];
                if (p.OnCurve)
                {
                    if (Vector2.DistanceSquared(current, p.Position) > 1e-8f) output.Add(new LineSegment(current, p.Position));
                    current = p.Position;
                    index++; consumed++;
                    continue;
                }
                var next = points[(index + 1) % points.Length];
                var end = next.OnCurve ? next.Position : (p.Position + next.Position) * 0.5f;
                FlattenQuadratic(current, p.Position, end, pixelScale, output);
                current = end;
                index++;
                consumed++;
                if (next.OnCurve) { index++; consumed++; }
            }
            if (Vector2.DistanceSquared(current, start) > 1e-8f) output.Add(new LineSegment(current, start));
        }

        private static void FlattenQuadratic(Vector2 a, Vector2 control, Vector2 b, float pixelScale, List<LineSegment> output)
        {
            var chord = Vector2.Distance(a, b) * pixelScale;
            var deviation = Vector2.Distance(control, (a + b) * 0.5f) * pixelScale;
            var segments = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(MathF.Max(1f, deviation * 2f)) + chord / 24f), 2, 24);
            var previous = a;
            for (var i = 1; i <= segments; i++)
            {
                var t = i / (float)segments; var u = 1f - t;
                var point = u * u * a + 2f * u * t * control + t * t * b;
                output.Add(new LineSegment(previous, point));
                previous = point;
            }
        }
    }

    private abstract class Cmap
    {
        public abstract int Map(int codePoint);
        public abstract IEnumerable<KeyValuePair<int, int>> EnumerateMappings(int maximum);

        public static Cmap Create(Sfnt sfnt)
        {
            var table = sfnt.GetTable("cmap");
            sfnt.Require(table, table.Offset, 4, "cmap header is truncated.");
            var count = sfnt.U16(table.Offset + 2);
            sfnt.Require(table, table.Offset + 4, checked(count * 8), "cmap encoding records are truncated.");
            var bestOffset = -1; var bestRank = -1;
            for (var index = 0; index < count; index++)
            {
                var record = table.Offset + 4 + index * 8;
                var platform = sfnt.U16(record); var encoding = sfnt.U16(record + 2); var subOffset = checked((int)sfnt.U32(record + 4));
                var absolute = checked(table.Offset + subOffset);
                if (!sfnt.Contains(table, absolute, 2)) continue;
                var format = sfnt.U16(absolute);
                if (format is not (4 or 12)) continue;
                var rank = format == 12 ? 100 : 50;
                if (platform == 3 && encoding == 10) rank += 20; else if (platform == 0) rank += 10; else if (platform == 3 && encoding == 1) rank += 5;
                if (rank <= bestRank) continue;
                bestRank = rank; bestOffset = absolute;
            }
            if (bestOffset < 0) throw new NotSupportedException("No supported cmap format 4/12 was found.");
            return sfnt.U16(bestOffset) == 12 ? new Cmap12(sfnt, table, bestOffset) : new Cmap4(sfnt, table, bestOffset);
        }
    }

    private sealed class Cmap12 : Cmap
    {
        private readonly Group[] _groups;
        public Cmap12(Sfnt sfnt, Table table, int offset)
        {
            sfnt.Require(table, offset, 16, "cmap format 12 header is truncated.");
            var declaredLength = checked((int)sfnt.U32(offset + 4));
            if (declaredLength < 16 || !sfnt.Contains(table, offset, declaredLength)) throw new InvalidDataException("cmap format 12 length is invalid.");
            var count = sfnt.U32(offset + 12);
            if (count > 1_000_000) throw new InvalidDataException("cmap format 12 group count is unreasonable.");
            if ((ulong)count * 12UL > (ulong)(declaredLength - 16)) throw new InvalidDataException("cmap format 12 groups are truncated.");
            _groups = new Group[checked((int)count)];
            var cursor = offset + 16;
            uint previousEnd = 0;
            for (var i = 0; i < _groups.Length; i++, cursor += 12)
            {
                var group = new Group(sfnt.U32(cursor), sfnt.U32(cursor + 4), sfnt.U32(cursor + 8));
                if (group.Start > group.End || group.End > 0x10FFFFu) throw new InvalidDataException("cmap format 12 contains an invalid Unicode range.");
                if (i > 0 && group.Start <= previousEnd) throw new InvalidDataException("cmap format 12 groups must be ordered and non-overlapping.");
                var glyphEnd = (ulong)group.GlyphStart + group.End - group.Start;
                if (glyphEnd > ushort.MaxValue) throw new InvalidDataException("cmap format 12 references a glyph id outside the TrueType range.");
                _groups[i] = group; previousEnd = group.End;
            }
        }
        public override int Map(int codePoint)
        {
            var cp = (uint)codePoint; var low = 0; var high = _groups.Length - 1;
            while (low <= high)
            {
                var mid = low + ((high - low) >> 1); var group = _groups[mid];
                if (cp < group.Start) high = mid - 1; else if (cp > group.End) low = mid + 1; else return checked((int)(group.GlyphStart + cp - group.Start));
            }
            return 0;
        }
        public override IEnumerable<KeyValuePair<int, int>> EnumerateMappings(int maximum)
        {
            var emitted = 0;
            foreach (var group in _groups)
                for (var cp = group.Start; cp <= group.End && cp <= 0x10FFFF; cp++)
                {
                    if (Rune.IsValid((int)cp)) yield return new KeyValuePair<int, int>((int)cp, checked((int)(group.GlyphStart + cp - group.Start)));
                    if (++emitted >= maximum) yield break;
                    if (cp == uint.MaxValue) yield break;
                }
        }
        private readonly record struct Group(uint Start, uint End, uint GlyphStart);
    }

    private sealed class Cmap4 : Cmap
    {
        private readonly Sfnt _sfnt;
        private readonly int _segmentCount;
        private readonly int _endCodes;
        private readonly int _startCodes;
        private readonly int _deltas;
        private readonly int _rangeOffsets;
        private readonly int _subtableEnd;

        public Cmap4(Sfnt sfnt, Table table, int offset)
        {
            sfnt.Require(table, offset, 14, "cmap format 4 header is truncated.");
            var length = sfnt.U16(offset + 2);
            if (length < 16 || !sfnt.Contains(table, offset, length)) throw new InvalidDataException("cmap format 4 length is invalid.");
            var segmentCountX2 = sfnt.U16(offset + 6);
            if (segmentCountX2 < 2 || (segmentCountX2 & 1) != 0) throw new InvalidDataException("cmap format 4 segment count is invalid.");
            _sfnt = sfnt; _segmentCount = segmentCountX2 / 2; _subtableEnd = checked(offset + length);
            _endCodes = offset + 14; _startCodes = checked(_endCodes + _segmentCount * 2 + 2); _deltas = checked(_startCodes + _segmentCount * 2); _rangeOffsets = checked(_deltas + _segmentCount * 2);
            if (_rangeOffsets > _subtableEnd - _segmentCount * 2) throw new InvalidDataException("cmap format 4 segment arrays are truncated.");
            ushort previousEnd = 0;
            for (var segment = 0; segment < _segmentCount; segment++)
            {
                var endCode = _sfnt.U16(_endCodes + segment * 2);
                var startCode = _sfnt.U16(_startCodes + segment * 2);
                if (startCode > endCode || (segment > 0 && endCode < previousEnd)) throw new InvalidDataException("cmap format 4 segments are malformed.");
                previousEnd = endCode;
            }
        }
        public override int Map(int codePoint)
        {
            if ((uint)codePoint > 0xFFFFu) return 0;
            for (var segment = 0; segment < _segmentCount; segment++)
            {
                var end = _sfnt.U16(_endCodes + segment * 2); if (codePoint > end) continue;
                var start = _sfnt.U16(_startCodes + segment * 2); if (codePoint < start) return 0;
                var delta = _sfnt.I16(_deltas + segment * 2); var rangeOffset = _sfnt.U16(_rangeOffsets + segment * 2);
                if (rangeOffset == 0) return (codePoint + delta) & 0xFFFF;
                var address = checked(_rangeOffsets + segment * 2 + rangeOffset + (codePoint - start) * 2);
                if (address < _rangeOffsets || address > _subtableEnd - 2) throw new InvalidDataException("cmap format 4 glyphIdArray reference is out of range.");
                var glyph = _sfnt.U16(address); return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
            }
            return 0;
        }
        public override IEnumerable<KeyValuePair<int, int>> EnumerateMappings(int maximum)
        {
            var emitted = 0;
            for (var segment = 0; segment < _segmentCount; segment++)
            {
                var start = _sfnt.U16(_startCodes + segment * 2); var end = _sfnt.U16(_endCodes + segment * 2);
                if (start == 0xFFFF) yield break;
                for (var cp = start; cp <= end; cp++)
                {
                    var glyph = Map(cp); if (glyph != 0) { yield return new KeyValuePair<int, int>(cp, glyph); if (++emitted >= maximum) yield break; }
                    if (cp == 0xFFFF) break;
                }
            }
        }
    }

    private sealed class Sfnt
    {
        private readonly Dictionary<string, Table> _tables = new(StringComparer.Ordinal);
        public Sfnt(ReadOnlySpan<byte> bytes)
        {
            Bytes = bytes.ToArray();
            if (Bytes.Length < 12) throw new InvalidDataException("OpenType file is truncated.");
            var scaler = U32(0);
            if (scaler != 0x00010000 && scaler != 0x74727565 && scaler != 0x4F54544F)
                throw new InvalidDataException("Unsupported sfnt scaler type.");
            var count = U16(4);
            if (12 + count * 16 > Bytes.Length) throw new InvalidDataException("OpenType table directory is truncated.");
            for (var i = 0; i < count; i++)
            {
                var record = 12 + i * 16;
                var tag = Encoding.ASCII.GetString(Bytes, record, 4);
                var offset = checked((int)U32(record + 8)); var length = checked((int)U32(record + 12));
                if (offset < 0 || length < 0 || offset > Bytes.Length - length) throw new InvalidDataException($"OpenType table '{tag}' is out of range.");
                if (!_tables.TryAdd(tag, new Table(offset, length))) throw new InvalidDataException($"OpenType table '{tag}' is duplicated.");
            }
        }
        public byte[] Bytes { get; }
        public bool HasTable(string tag) => _tables.ContainsKey(tag);
        public bool TryGetTable(string tag, out Table table) => _tables.TryGetValue(tag, out table);
        public Table GetTable(string tag) => _tables.TryGetValue(tag, out var table) ? table : throw new InvalidDataException($"OpenType table '{tag}' is missing.");
        public byte U8(int offset) => (uint)offset < (uint)Bytes.Length ? Bytes[offset] : throw new InvalidDataException("OpenType read is out of range.");
        public ushort U16(int offset) { if ((uint)offset > (uint)(Bytes.Length - 2)) throw new InvalidDataException("OpenType read is out of range."); return BinaryPrimitives.ReadUInt16BigEndian(Bytes.AsSpan(offset, 2)); }
        public short I16(int offset) => unchecked((short)U16(offset));
        public uint U32(int offset) { if ((uint)offset > (uint)(Bytes.Length - 4)) throw new InvalidDataException("OpenType read is out of range."); return BinaryPrimitives.ReadUInt32BigEndian(Bytes.AsSpan(offset, 4)); }
        public float F2Dot14(int offset) => I16(offset) / 16384f;
        public bool Contains(Table table, int offset, int size)
            => size >= 0 && offset >= table.Offset && offset <= table.End - size;
        public void Require(Table table, int offset, int size, string message)
        {
            if (!Contains(table, offset, size)) throw new InvalidDataException(message);
        }
        public ushort ReadU16(string table, int relative) { var t = GetTable(table); Check(t, relative, 2); return U16(t.Offset + relative); }
        public short ReadI16(string table, int relative) => unchecked((short)ReadU16(table, relative));
        public uint ReadU32(string table, int relative) { var t = GetTable(table); Check(t, relative, 4); return U32(t.Offset + relative); }
        private static void Check(Table table, int relative, int size) { if (relative < 0 || relative > table.Length - size) throw new InvalidDataException("OpenType table read is out of range."); }
    }

    internal readonly record struct Table(int Offset, int Length) { public int End => checked(Offset + Length); }

    private static class OpenTypeLayoutParser
    {
        private const int MaximumLayoutRules = 500_000;

        public static OpenTypeShapingData2D Parse(Sfnt sfnt)
        {
            var joining = new Dictionary<int, JoiningBuilder>();
            var ligatures = new List<FontLigatureSubstitution2D>();
            var pairs = new List<FontPairPositioning2D>();
            if (sfnt.TryGetTable("GSUB", out var gsub)) ParseGsub(sfnt, gsub, joining, ligatures);
            if (sfnt.TryGetTable("GPOS", out var gpos)) ParseGpos(sfnt, gpos, pairs);
            var joiningRules = joining.Select(static pair => pair.Value.Build(pair.Key)).ToArray();
            return new OpenTypeShapingData2D(joiningRules, ligatures, pairs);
        }

        private static void ParseGsub(Sfnt sfnt, Table table, Dictionary<int, JoiningBuilder> joining, List<FontLigatureSubstitution2D> ligatures)
        {
            if (!sfnt.Contains(table, table.Offset, 10)) return;
            var featureBase = Relative(sfnt, table, table.Offset, sfnt.U16(table.Offset + 6), 2);
            var lookupBase = Relative(sfnt, table, table.Offset, sfnt.U16(table.Offset + 8), 2);
            if (featureBase < 0 || lookupBase < 0) return;
            var featureCount = sfnt.U16(featureBase);
            if (!sfnt.Contains(table, featureBase + 2, checked(featureCount * 6))) return;
            for (var featureIndex = 0; featureIndex < featureCount; featureIndex++)
            {
                var record = featureBase + 2 + featureIndex * 6;
                var tag = Encoding.ASCII.GetString(sfnt.Bytes, record, 4);
                if (tag is not ("liga" or "rlig" or "clig" or "isol" or "init" or "medi" or "fina")) continue;
                var feature = Relative(sfnt, table, featureBase, sfnt.U16(record + 4), 4);
                if (feature < 0) continue;
                var lookupCount = sfnt.U16(feature + 2);
                if (!sfnt.Contains(table, feature + 4, checked(lookupCount * 2))) continue;
                for (var i = 0; i < lookupCount; i++)
                    ParseGsubLookup(sfnt, table, lookupBase, sfnt.U16(feature + 4 + i * 2), tag, joining, ligatures);
            }
        }

        private static void ParseGsubLookup(Sfnt sfnt, Table table, int lookupBase, int lookupIndex, string feature, Dictionary<int, JoiningBuilder> joining, List<FontLigatureSubstitution2D> ligatures)
        {
            if (!sfnt.Contains(table, lookupBase, 2)) return;
            var lookupCount = sfnt.U16(lookupBase);
            if (lookupIndex >= lookupCount || !sfnt.Contains(table, lookupBase + 2, checked(lookupCount * 2))) return;
            var lookup = Relative(sfnt, table, lookupBase, sfnt.U16(lookupBase + 2 + lookupIndex * 2), 6);
            if (lookup < 0) return;
            var type = sfnt.U16(lookup);
            var subCount = sfnt.U16(lookup + 4);
            if (!sfnt.Contains(table, lookup + 6, checked(subCount * 2))) return;
            for (var sub = 0; sub < subCount; sub++)
            {
                var subtable = Relative(sfnt, table, lookup, sfnt.U16(lookup + 6 + sub * 2), 4);
                if (subtable >= 0) ParseGsubSubtable(sfnt, table, type, subtable, feature, joining, ligatures, 0);
            }
        }

        private static void ParseGsubSubtable(Sfnt sfnt, Table table, int type, int subtable, string feature, Dictionary<int, JoiningBuilder> joining, List<FontLigatureSubstitution2D> ligatures, int extensionDepth)
        {
            if (!sfnt.Contains(table, subtable, 4)) return;
            if (type == 7)
            {
                if (extensionDepth >= 4 || !sfnt.Contains(table, subtable, 8) || sfnt.U16(subtable) != 1) return;
                var extensionType = sfnt.U16(subtable + 2);
                var extension = Relative(sfnt, table, subtable, sfnt.U32(subtable + 4), 4);
                if (extension >= 0) ParseGsubSubtable(sfnt, table, extensionType, extension, feature, joining, ligatures, extensionDepth + 1);
                return;
            }

            if (type == 1)
            {
                if (!sfnt.Contains(table, subtable, 6)) return;
                var format = sfnt.U16(subtable);
                var coverageOffset = Relative(sfnt, table, subtable, sfnt.U16(subtable + 2), 4);
                var coverage = coverageOffset < 0 ? new List<int>() : ReadCoverage(sfnt, table, coverageOffset);
                if (format == 1)
                {
                    var delta = sfnt.I16(subtable + 4);
                    foreach (var source in coverage) RegisterJoining(source, (source + delta) & 0xFFFF, feature, joining);
                }
                else if (format == 2)
                {
                    var count = sfnt.U16(subtable + 4);
                    if (!sfnt.Contains(table, subtable + 6, checked(count * 2))) return;
                    for (var i = 0; i < Math.Min(count, coverage.Count); i++)
                        RegisterJoining(coverage[i], sfnt.U16(subtable + 6 + i * 2), feature, joining);
                }
                return;
            }

            if (type != 4 || feature is not ("liga" or "rlig" or "clig") || sfnt.U16(subtable) != 1) return;
            if (!sfnt.Contains(table, subtable, 6)) return;
            var coveredOffset = Relative(sfnt, table, subtable, sfnt.U16(subtable + 2), 4);
            if (coveredOffset < 0) return;
            var covered = ReadCoverage(sfnt, table, coveredOffset);
            var setCount = sfnt.U16(subtable + 4);
            if (!sfnt.Contains(table, subtable + 6, checked(setCount * 2))) return;
            for (var set = 0; set < Math.Min(setCount, covered.Count); set++)
            {
                var setOffset = sfnt.U16(subtable + 6 + set * 2);
                if (setOffset == 0) continue;
                var setBase = Relative(sfnt, table, subtable, setOffset, 2);
                if (setBase < 0) continue;
                var ligatureCount = sfnt.U16(setBase);
                if (!sfnt.Contains(table, setBase + 2, checked(ligatureCount * 2))) continue;
                for (var li = 0; li < ligatureCount; li++)
                {
                    var ligBase = Relative(sfnt, table, setBase, sfnt.U16(setBase + 2 + li * 2), 4);
                    if (ligBase < 0) continue;
                    var replacement = sfnt.U16(ligBase);
                    var componentCount = sfnt.U16(ligBase + 2);
                    if (componentCount < 2 || componentCount > 16 || !sfnt.Contains(table, ligBase + 4, checked((componentCount - 1) * 2))) continue;
                    var components = new int[componentCount]; components[0] = covered[set];
                    for (var component = 1; component < componentCount; component++) components[component] = sfnt.U16(ligBase + 4 + (component - 1) * 2);
                    ligatures.Add(new FontLigatureSubstitution2D(components, replacement, feature));
                    if (ligatures.Count > MaximumLayoutRules) throw new InvalidDataException("OpenType GSUB rule count exceeds the portable compiler limit.");
                }
            }
        }

        private static void RegisterJoining(int source, int replacement, string feature, Dictionary<int, JoiningBuilder> joining)
        {
            if (feature is not ("isol" or "init" or "medi" or "fina")) return;
            joining.TryGetValue(source, out var builder);
            builder.Set(feature, replacement);
            joining[source] = builder;
            if (joining.Count > MaximumLayoutRules) throw new InvalidDataException("OpenType GSUB joining-rule count exceeds the portable compiler limit.");
        }

        private static void ParseGpos(Sfnt sfnt, Table table, List<FontPairPositioning2D> pairs)
        {
            if (!sfnt.Contains(table, table.Offset, 10)) return;
            var units = sfnt.ReadU16("head", 18);
            if (units == 0) return;
            var featureBase = Relative(sfnt, table, table.Offset, sfnt.U16(table.Offset + 6), 2);
            var lookupBase = Relative(sfnt, table, table.Offset, sfnt.U16(table.Offset + 8), 2);
            if (featureBase < 0 || lookupBase < 0) return;
            var featureCount = sfnt.U16(featureBase);
            if (!sfnt.Contains(table, featureBase + 2, checked(featureCount * 6))) return;
            for (var featureIndex = 0; featureIndex < featureCount; featureIndex++)
            {
                var record = featureBase + 2 + featureIndex * 6;
                var tag = Encoding.ASCII.GetString(sfnt.Bytes, record, 4);
                if (tag is not ("kern" or "dist")) continue;
                var feature = Relative(sfnt, table, featureBase, sfnt.U16(record + 4), 4);
                if (feature < 0) continue;
                var lookupCount = sfnt.U16(feature + 2);
                if (!sfnt.Contains(table, feature + 4, checked(lookupCount * 2))) continue;
                for (var i = 0; i < lookupCount; i++)
                    ParseGposLookup(sfnt, table, lookupBase, sfnt.U16(feature + 4 + i * 2), units, pairs);
            }
        }

        private static void ParseGposLookup(Sfnt sfnt, Table table, int lookupBase, int lookupIndex, int unitsPerEm, List<FontPairPositioning2D> pairs)
        {
            if (!sfnt.Contains(table, lookupBase, 2)) return;
            var count = sfnt.U16(lookupBase);
            if (lookupIndex >= count || !sfnt.Contains(table, lookupBase + 2, checked(count * 2))) return;
            var lookup = Relative(sfnt, table, lookupBase, sfnt.U16(lookupBase + 2 + lookupIndex * 2), 6);
            if (lookup < 0) return;
            var type = sfnt.U16(lookup);
            var subCount = sfnt.U16(lookup + 4);
            if (!sfnt.Contains(table, lookup + 6, checked(subCount * 2))) return;
            for (var sub = 0; sub < subCount; sub++)
            {
                var subtable = Relative(sfnt, table, lookup, sfnt.U16(lookup + 6 + sub * 2), 4);
                if (subtable < 0) continue;
                if (type == 9)
                {
                    if (!sfnt.Contains(table, subtable, 8) || sfnt.U16(subtable) != 1) continue;
                    var extType = sfnt.U16(subtable + 2);
                    var extension = Relative(sfnt, table, subtable, sfnt.U32(subtable + 4), 4);
                    if (extension >= 0) ParsePairSubtable(sfnt, table, extType, extension, unitsPerEm, pairs);
                }
                else ParsePairSubtable(sfnt, table, type, subtable, unitsPerEm, pairs);
            }
        }

        private static void ParsePairSubtable(Sfnt sfnt, Table table, int type, int subtable, int unitsPerEm, List<FontPairPositioning2D> pairs)
        {
            if (type != 2 || !sfnt.Contains(table, subtable, 10) || sfnt.U16(subtable) != 1) return; // class pair format is intentionally not expanded into O(glyph²) rules
            var coveredOffset = Relative(sfnt, table, subtable, sfnt.U16(subtable + 2), 4);
            if (coveredOffset < 0) return;
            var covered = ReadCoverage(sfnt, table, coveredOffset);
            var valueFormat1 = sfnt.U16(subtable + 4); var valueFormat2 = sfnt.U16(subtable + 6); var setCount = sfnt.U16(subtable + 8);
            if ((valueFormat1 & ~0xFF) != 0 || (valueFormat2 & ~0xFF) != 0) return;
            if (!sfnt.Contains(table, subtable + 10, checked(setCount * 2))) return;
            for (var set = 0; set < Math.Min(setCount, covered.Count); set++)
            {
                var setBase = Relative(sfnt, table, subtable, sfnt.U16(subtable + 10 + set * 2), 2);
                if (setBase < 0) continue;
                var pairCount = sfnt.U16(setBase);
                var cursor = setBase + 2;
                var recordSize = checked(2 + ValueRecordSize(valueFormat1) + ValueRecordSize(valueFormat2));
                if (!sfnt.Contains(table, cursor, checked(pairCount * recordSize))) continue;
                for (var pair = 0; pair < pairCount; pair++)
                {
                    var second = sfnt.U16(cursor); cursor += 2;
                    var value1 = ReadValueRecord(sfnt, valueFormat1, ref cursor);
                    var value2 = ReadValueRecord(sfnt, valueFormat2, ref cursor);
                    if (value1.XAdvance == 0 && value2.XPlacement == 0 && value2.YPlacement == 0) continue;
                    pairs.Add(new FontPairPositioning2D(covered[set], second, value1.XAdvance / (float)unitsPerEm, value2.XPlacement / (float)unitsPerEm, -value2.YPlacement / (float)unitsPerEm));
                    if (pairs.Count > MaximumLayoutRules) throw new InvalidDataException("OpenType GPOS pair-rule count exceeds the portable compiler limit.");
                }
            }
        }

        private static int ValueRecordSize(int format)
        {
            var fields = 0;
            for (var bit = 0; bit < 8; bit++) if ((format & (1 << bit)) != 0) fields++;
            return checked(fields * 2);
        }

        private static ValueRecord ReadValueRecord(Sfnt sfnt, int format, ref int cursor)
        {
            short xPlacement = 0, yPlacement = 0, xAdvance = 0;
            for (var bit = 0; bit < 8; bit++)
            {
                if ((format & (1 << bit)) == 0) continue;
                var value = sfnt.I16(cursor); cursor += 2;
                if (bit == 0) xPlacement = value; else if (bit == 1) yPlacement = value; else if (bit == 2) xAdvance = value;
            }
            return new ValueRecord(xPlacement, yPlacement, xAdvance);
        }

        private static List<int> ReadCoverage(Sfnt sfnt, Table table, int offset)
        {
            var result = new List<int>();
            if (!sfnt.Contains(table, offset, 4)) return result;
            var format = sfnt.U16(offset);
            if (format == 1)
            {
                var count = sfnt.U16(offset + 2);
                if (!sfnt.Contains(table, offset + 4, checked(count * 2))) return result;
                var previous = -1;
                for (var i = 0; i < count; i++)
                {
                    var glyph = sfnt.U16(offset + 4 + i * 2);
                    if (glyph <= previous) return new List<int>();
                    result.Add(glyph); previous = glyph;
                }
            }
            else if (format == 2)
            {
                var count = sfnt.U16(offset + 2);
                if (!sfnt.Contains(table, offset + 4, checked(count * 6))) return result;
                var previousEnd = -1;
                for (var i = 0; i < count; i++)
                {
                    var range = offset + 4 + i * 6;
                    var start = sfnt.U16(range); var end = sfnt.U16(range + 2); var coverageIndex = sfnt.U16(range + 4);
                    if (start > end || start <= previousEnd || coverageIndex != result.Count) return new List<int>();
                    for (var glyph = (int)start; glyph <= end; glyph++)
                    {
                        result.Add(glyph);
                        if (result.Count > 65_536) throw new InvalidDataException("OpenType coverage table exceeds the glyph-id space.");
                    }
                    previousEnd = end;
                }
            }
            return result;
        }

        private static int Relative(Sfnt sfnt, Table table, int origin, uint relative, int minimumSize)
        {
            if (relative > int.MaxValue) return -1;
            var absolute64 = (long)origin + relative;
            if (absolute64 < int.MinValue || absolute64 > int.MaxValue) return -1;
            var absolute = (int)absolute64;
            return sfnt.Contains(table, absolute, minimumSize) ? absolute : -1;
        }

        private struct JoiningBuilder
        {
            public int Isolated, Initial, Medial, Final;
            public void Set(string feature, int glyph) { if (feature == "isol") Isolated = glyph; else if (feature == "init") Initial = glyph; else if (feature == "medi") Medial = glyph; else if (feature == "fina") Final = glyph; }
            public readonly FontJoiningSubstitution2D Build(int baseGlyph) => new(baseGlyph, Isolated, Initial, Medial, Final);
        }
        private readonly record struct ValueRecord(short XPlacement, short YPlacement, short XAdvance);
    }
}

/// <summary>Asset-manager bridge for SFNT fonts. TrueType glyf is built-in; CFF/CFF2 requires an explicit production compiler.</summary>
public sealed class OpenTypeFontAssetImporter2D : AssetImporter2D<FontAsset2D>
{
    public OpenTypeFontCompilerOptions2D Options { get; init; } = new();
    public IFontCompiler2D? ProductionCompiler { get; init; }

    public override bool CanImport(in AssetSource2D source)
    {
        var type = source.ContentType;
        if (string.Equals(type, "font/ttf", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "font/otf", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "application/font-sfnt", StringComparison.OrdinalIgnoreCase)) return true;
        var value = source.Key.Value;
        return value.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || value.EndsWith(".otf", StringComparison.OrdinalIgnoreCase);
    }

    public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var font = FontCompilerRouter2D.Compile(source.Bytes.Span, Options, ProductionCompiler);
        long estimated = 0;
        foreach (var glyph in font.GlyphsById.Values) estimated = checked(estimated + glyph.DistanceField.Length);
        return ValueTask.FromResult(AssetImportResult2D.From(font, estimated));
    }
}
