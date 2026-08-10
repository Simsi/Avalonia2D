using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Numerics;
using System.Text;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Text;

public enum GlyphDistanceFieldKind2D : byte
{
    Sdf = 1,
    Msdf = 2
}

/// <summary>
/// Immutable GPU-distance-field glyph. SDF stores one byte per texel; MSDF stores RGB bytes per texel.
/// Glyph generation may happen during asset import/compilation on CPU, while final text rasterization is GPU-only.
/// </summary>
public sealed class FontGlyph2D
{
    public FontGlyph2D(int codePoint, float advanceEm, Vector2 bearingEm, Vector2 sizeEm, int bitmapWidth, int bitmapHeight, byte[] signedDistanceField)
        : this(codePoint, codePoint, advanceEm, bearingEm, sizeEm, bitmapWidth, bitmapHeight, GlyphDistanceFieldKind2D.Sdf, signedDistanceField)
    {
    }

    public FontGlyph2D(
        int glyphId,
        int codePoint,
        float advanceEm,
        Vector2 bearingEm,
        Vector2 sizeEm,
        int bitmapWidth,
        int bitmapHeight,
        GlyphDistanceFieldKind2D distanceFieldKind,
        byte[] distanceField)
    {
        if (glyphId < 0) throw new ArgumentOutOfRangeException(nameof(glyphId));
        if (codePoint != -1 && !Rune.IsValid(codePoint)) throw new ArgumentOutOfRangeException(nameof(codePoint));
        if (!float.IsFinite(advanceEm) || advanceEm < 0f) throw new ArgumentOutOfRangeException(nameof(advanceEm));
        if (!IsFinite(bearingEm) || !IsFinite(sizeEm) || sizeEm.X < 0f || sizeEm.Y < 0f) throw new ArgumentOutOfRangeException(nameof(sizeEm));
        if (bitmapWidth <= 0 || bitmapHeight <= 0 || bitmapWidth > 2048 || bitmapHeight > 2048) throw new ArgumentOutOfRangeException(nameof(bitmapWidth));
        if (!Enum.IsDefined(distanceFieldKind)) throw new ArgumentOutOfRangeException(nameof(distanceFieldKind));
        var channels = distanceFieldKind == GlyphDistanceFieldKind2D.Msdf ? 3 : 1;
        if (distanceField is null || distanceField.Length != checked(bitmapWidth * bitmapHeight * channels))
            throw new ArgumentException("Distance-field byte count does not match glyph bitmap dimensions/channel count.", nameof(distanceField));
        GlyphId = glyphId;
        CodePoint = codePoint;
        AdvanceEm = advanceEm;
        BearingEm = bearingEm;
        SizeEm = sizeEm;
        BitmapWidth = bitmapWidth;
        BitmapHeight = bitmapHeight;
        DistanceFieldKind = distanceFieldKind;
        _distanceField = distanceField.ToArray();
    }

    public int GlyphId { get; }
    /// <summary>Primary Unicode scalar for this glyph, or -1 for substitution-only glyphs.</summary>
    public int CodePoint { get; }
    public float AdvanceEm { get; }
    public Vector2 BearingEm { get; }
    public Vector2 SizeEm { get; }
    public int BitmapWidth { get; }
    public int BitmapHeight { get; }
    public GlyphDistanceFieldKind2D DistanceFieldKind { get; }
    public int DistanceFieldChannels => DistanceFieldKind == GlyphDistanceFieldKind2D.Msdf ? 3 : 1;
    private readonly byte[] _distanceField;
    public ReadOnlyMemory<byte> DistanceField => _distanceField;
    /// <summary>Compatibility alias for the historical single-channel SDF API.</summary>
    public ReadOnlyMemory<byte> SignedDistanceField => _distanceField;
    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public sealed class FontAsset2D
{
    private static int s_nextId;
    private readonly Dictionary<int, FontGlyph2D> _glyphs;
    private readonly Dictionary<int, FontGlyph2D> _glyphsById;
    private readonly Dictionary<ulong, float> _kerning;
    private readonly Dictionary<ulong, float> _glyphKerning;

    public FontAsset2D(
        string familyName,
        float ascentEm,
        float descentEm,
        float lineGapEm,
        IEnumerable<FontGlyph2D> glyphs,
        IEnumerable<FontKerningPair2D>? kerning = null,
        OpenTypeShapingData2D? shapingData = null,
        IEnumerable<FontUnicodeMapping2D>? unicodeMappings = null)
    {
        if (string.IsNullOrWhiteSpace(familyName)) throw new ArgumentException("Font family is required.", nameof(familyName));
        if (!float.IsFinite(ascentEm) || !float.IsFinite(descentEm) || !float.IsFinite(lineGapEm) || ascentEm <= descentEm) throw new ArgumentOutOfRangeException(nameof(ascentEm));
        FamilyName = familyName;
        AscentEm = ascentEm;
        DescentEm = descentEm;
        LineGapEm = lineGapEm;
        _glyphs = new Dictionary<int, FontGlyph2D>();
        _glyphsById = new Dictionary<int, FontGlyph2D>();
        foreach (var glyph in glyphs ?? throw new ArgumentNullException(nameof(glyphs)))
        {
            if (!_glyphsById.TryAdd(glyph.GlyphId, glyph)) throw new ArgumentException($"Duplicate glyph id {glyph.GlyphId}.", nameof(glyphs));
            if (glyph.CodePoint >= 0) _glyphs[glyph.CodePoint] = glyph;
        }
        if (_glyphsById.Count == 0) throw new ArgumentException("A font must contain at least one glyph.", nameof(glyphs));
        if (unicodeMappings is not null)
        {
            foreach (var mapping in unicodeMappings)
            {
                if (!Rune.IsValid(mapping.CodePoint)) throw new ArgumentOutOfRangeException(nameof(unicodeMappings));
                if (!_glyphsById.TryGetValue(mapping.GlyphId, out var mappedGlyph)) throw new ArgumentException($"Unicode mapping references missing glyph id {mapping.GlyphId}.", nameof(unicodeMappings));
                _glyphs[mapping.CodePoint] = mappedGlyph;
            }
        }
        _kerning = new Dictionary<ulong, float>();
        _glyphKerning = new Dictionary<ulong, float>();
        if (kerning is not null)
        {
            foreach (var pair in kerning)
            {
                _kerning[PairKey(pair.LeftCodePoint, pair.RightCodePoint)] = pair.AdjustmentEm;
                if (_glyphs.TryGetValue(pair.LeftCodePoint, out var left) && _glyphs.TryGetValue(pair.RightCodePoint, out var right))
                    _glyphKerning[PairKey(left.GlyphId, right.GlyphId)] = pair.AdjustmentEm;
            }
        }
        ShapingData = shapingData ?? new OpenTypeShapingData2D();
        FontId = unchecked((uint)Interlocked.Increment(ref s_nextId));
        if (FontId == 0) FontId = unchecked((uint)Interlocked.Increment(ref s_nextId));
        Glyphs = new ReadOnlyDictionary<int, FontGlyph2D>(_glyphs);
        GlyphsById = new ReadOnlyDictionary<int, FontGlyph2D>(_glyphsById);
    }

    public uint FontId { get; }
    public string FamilyName { get; }
    public float AscentEm { get; }
    public float DescentEm { get; }
    public float LineGapEm { get; }
    public IReadOnlyDictionary<int, FontGlyph2D> Glyphs { get; }
    public IReadOnlyDictionary<int, FontGlyph2D> GlyphsById { get; }
    public OpenTypeShapingData2D ShapingData { get; }
    public float LineHeightEm => AscentEm - DescentEm + LineGapEm;
    public bool TryGetGlyph(Rune rune, out FontGlyph2D glyph) => _glyphs.TryGetValue(rune.Value, out glyph!);
    public bool TryGetGlyphById(int glyphId, out FontGlyph2D glyph) => _glyphsById.TryGetValue(glyphId, out glyph!);
    public float GetKerning(Rune left, Rune right) => _kerning.TryGetValue(PairKey(left.Value, right.Value), out var value) ? value : 0f;
    public float GetGlyphKerning(int leftGlyphId, int rightGlyphId) => _glyphKerning.TryGetValue(PairKey(leftGlyphId, rightGlyphId), out var value) ? value : 0f;
    public IEnumerable<FontUnicodeMapping2D> EnumerateUnicodeMappings() => _glyphs.OrderBy(static p => p.Key).Select(static p => new FontUnicodeMapping2D(p.Key, p.Value.GlyphId));
    public IEnumerable<FontKerningPair2D> EnumerateKerningPairs()
    {
        foreach(var pair in _kerning.OrderBy(static p => p.Key)) yield return new FontKerningPair2D(unchecked((int)(pair.Key >> 32)), unchecked((int)(uint)pair.Key), pair.Value);
    }
    private static ulong PairKey(int left, int right) => ((ulong)(uint)left << 32) | (uint)right;
}

public readonly record struct FontUnicodeMapping2D(int CodePoint, int GlyphId);

public readonly record struct FontKerningPair2D
{
    public FontKerningPair2D(int leftCodePoint, int rightCodePoint, float adjustmentEm)
    {
        if (!Rune.IsValid(leftCodePoint)) throw new ArgumentOutOfRangeException(nameof(leftCodePoint));
        if (!Rune.IsValid(rightCodePoint)) throw new ArgumentOutOfRangeException(nameof(rightCodePoint));
        if (!float.IsFinite(adjustmentEm)) throw new ArgumentOutOfRangeException(nameof(adjustmentEm));
        LeftCodePoint = leftCodePoint;
        RightCodePoint = rightCodePoint;
        AdjustmentEm = adjustmentEm;
    }

    public int LeftCodePoint { get; }
    public int RightCodePoint { get; }
    public float AdjustmentEm { get; }
}

/// <summary>Portable engine font container importer. Runtime font rendering never depends on Avalonia/Skia/system font rasterization.</summary>
public sealed class FontAssetImporter2D : AssetImporter2D<FontAsset2D>
{
    private static readonly byte[] MagicV1 = "A2DFONT1"u8.ToArray();
    private static readonly byte[] MagicV2 = "A2DFONT2"u8.ToArray();
    private static readonly byte[] MagicV3 = "A2DFONT3"u8.ToArray();

    public override bool CanImport(in AssetSource2D source)
    {
        var span = source.Bytes.Span;
        return (span.Length >= MagicV1.Length && (span[..MagicV1.Length].SequenceEqual(MagicV1) || span[..MagicV2.Length].SequenceEqual(MagicV2) || span[..MagicV3.Length].SequenceEqual(MagicV3)))
               || string.Equals(source.ContentType, "font/x-avalonia2d-sdf", StringComparison.OrdinalIgnoreCase)
               || string.Equals(source.ContentType, "font/x-avalonia2d-msdf", StringComparison.OrdinalIgnoreCase)
               || string.Equals(source.ContentType, FontAssetPackage2D.ContentType, StringComparison.OrdinalIgnoreCase);
    }

    public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reader = new FontPayloadReader(source.Bytes.Span);
        var version = reader.ReadMagicVersion(MagicV1, MagicV2, MagicV3);
        var family = reader.ReadString();
        var ascent = reader.ReadF32();
        var descent = reader.ReadF32();
        var gap = reader.ReadF32();
        var glyphCount = reader.ReadI32();
        if (glyphCount <= 0 || glyphCount > 65_536) throw new InvalidDataException("A2DFONT glyph count is invalid.");

        var glyphs = new FontGlyph2D[glyphCount];
        long estimated = 0;
        for (var i = 0; i < glyphCount; i++)
        {
            var glyphId = version == 1 ? -1 : reader.ReadI32();
            var cp = reader.ReadI32();
            var advance = reader.ReadF32();
            var bearing = new Vector2(reader.ReadF32(), reader.ReadF32());
            var size = new Vector2(reader.ReadF32(), reader.ReadF32());
            var width = reader.ReadI32();
            var height = reader.ReadI32();
            if (width <= 0 || height <= 0 || width > 2_048 || height > 2_048) throw new InvalidDataException("A2DFONT glyph dimensions are invalid.");
            var kind = version == 1 ? GlyphDistanceFieldKind2D.Sdf : (GlyphDistanceFieldKind2D)reader.ReadI32();
            if (!Enum.IsDefined(kind)) throw new InvalidDataException("A2DFONT glyph distance-field kind is invalid.");
            var channels = kind == GlyphDistanceFieldKind2D.Msdf ? 3 : 1;
            var byteCount = checked(width * height * channels);
            var field = reader.ReadBytes(byteCount).ToArray();
            glyphs[i] = new FontGlyph2D(version == 1 ? cp : glyphId, cp, advance, bearing, size, width, height, kind, field);
            estimated = checked(estimated + byteCount);
        }

        var kerningCount = reader.ReadI32();
        if (kerningCount < 0 || kerningCount > 1_000_000) throw new InvalidDataException("A2DFONT kerning count is invalid.");
        var kerning = new FontKerningPair2D[kerningCount];
        for (var i = 0; i < kerningCount; i++) kerning[i] = new FontKerningPair2D(reader.ReadI32(), reader.ReadI32(), reader.ReadF32());

        OpenTypeShapingData2D? shaping = null;
        if (version >= 2)
        {
            var joiningCount = reader.ReadI32();
            if (joiningCount < 0 || joiningCount > 65_536) throw new InvalidDataException("A2DFONT joining-rule count is invalid.");
            var joining = new FontJoiningSubstitution2D[joiningCount];
            for (var i = 0; i < joiningCount; i++) joining[i] = new FontJoiningSubstitution2D(reader.ReadI32(), reader.ReadI32(), reader.ReadI32(), reader.ReadI32(), reader.ReadI32());

            var ligatureCount = reader.ReadI32();
            if (ligatureCount < 0 || ligatureCount > 65_536) throw new InvalidDataException("A2DFONT ligature-rule count is invalid.");
            var ligatures = new FontLigatureSubstitution2D[ligatureCount];
            for (var i = 0; i < ligatureCount; i++)
            {
                var componentCount = reader.ReadI32();
                if (componentCount < 2 || componentCount > 16) throw new InvalidDataException("A2DFONT ligature component count is invalid.");
                var components = new int[componentCount];
                for (var component = 0; component < componentCount; component++) components[component] = reader.ReadI32();
                var replacement = reader.ReadI32();
                var feature = reader.ReadString();
                ligatures[i] = new FontLigatureSubstitution2D(components, replacement, feature);
            }

            var pairCount = reader.ReadI32();
            if (pairCount < 0 || pairCount > 1_000_000) throw new InvalidDataException("A2DFONT pair-position count is invalid.");
            var pairs = new FontPairPositioning2D[pairCount];
            for (var i = 0; i < pairCount; i++) pairs[i] = new FontPairPositioning2D(reader.ReadI32(), reader.ReadI32(), reader.ReadF32(), reader.ReadF32(), reader.ReadF32());
            shaping = new OpenTypeShapingData2D(joining, ligatures, pairs);
        }
        FontUnicodeMapping2D[]? mappings = null;
        if(version >= 3)
        {
            var mappingCount=reader.ReadI32(); if(mappingCount<0||mappingCount>1_114_112)throw new InvalidDataException("A2DFONT Unicode mapping count is invalid."); mappings=new FontUnicodeMapping2D[mappingCount];
            for(var i=0;i<mappingCount;i++) mappings[i]=new FontUnicodeMapping2D(reader.ReadI32(),reader.ReadI32());
        }
        reader.RequireEnd();
        return ValueTask.FromResult(AssetImportResult2D.From(new FontAsset2D(family, ascent, descent, gap, glyphs, kerning, shaping, mappings), estimated));
    }

    private ref struct FontPayloadReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _cursor;

        public FontPayloadReader(ReadOnlySpan<byte> data) { _data = data; _cursor = 0; }

        public int ReadMagicVersion(ReadOnlySpan<byte> v1, ReadOnlySpan<byte> v2, ReadOnlySpan<byte> v3)
        {
            var bytes = ReadBytes(v1.Length);
            if (bytes.SequenceEqual(v1)) return 1;
            if (bytes.SequenceEqual(v2)) return 2;
            if (bytes.SequenceEqual(v3)) return 3;
            throw new InvalidDataException("Invalid A2DFONT magic.");
        }

        public int ReadI32()
        {
            var bytes = ReadBytes(4);
            return BinaryPrimitives.ReadInt32LittleEndian(bytes);
        }

        public float ReadF32()
        {
            var value = BitConverter.Int32BitsToSingle(ReadI32());
            if (!float.IsFinite(value)) throw new InvalidDataException("A2DFONT contains a non-finite float.");
            return value;
        }

        public string ReadString()
        {
            var length = ReadI32();
            if (length < 0 || length > 1_048_576) throw new InvalidDataException("A2DFONT string length is invalid.");
            return Encoding.UTF8.GetString(ReadBytes(length));
        }

        public ReadOnlySpan<byte> ReadBytes(int count)
        {
            if (count < 0 || count > _data.Length - _cursor) throw new InvalidDataException("A2DFONT payload is truncated.");
            var result = _data.Slice(_cursor, count);
            _cursor += count;
            return result;
        }

        public void RequireEnd()
        {
            if (_cursor != _data.Length) throw new InvalidDataException("A2DFONT contains trailing bytes.");
        }
    }
}
