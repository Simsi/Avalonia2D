using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Avalonia2D.Graphics;

namespace Avalonia2D.Render2D.Text;

/// <summary>Coarse Unicode script classification used to select portable OpenType-style shaping rules.</summary>
public enum TextScript2D : byte
{
    Common = 0,
    Latin = 1,
    Greek = 2,
    Cyrillic = 3,
    Hebrew = 4,
    Arabic = 5,
    Devanagari = 6,
    Bengali = 7,
    Thai = 8,
    Han = 9,
    Hiragana = 10,
    Katakana = 11,
    Hangul = 12,
    Unknown = 255
}

public enum TextBidiClass2D : byte
{
    Neutral = 0,
    LeftToRight = 1,
    RightToLeft = 2,
    ArabicLetter = 3,
    EuropeanNumber = 4,
    ArabicNumber = 5,
    NonSpacingMark = 6
}

public enum TextJoiningForm2D : byte
{
    Isolated = 0,
    Initial = 1,
    Medial = 2,
    Final = 3
}

/// <summary>Compiled glyph substitution for Arabic joining forms. Glyph id 0 means "use the base glyph".</summary>
public readonly record struct FontJoiningSubstitution2D(
    int BaseGlyphId,
    int IsolatedGlyphId,
    int InitialGlyphId,
    int MedialGlyphId,
    int FinalGlyphId)
{
    public int Resolve(TextJoiningForm2D form) => form switch
    {
        TextJoiningForm2D.Initial when InitialGlyphId != 0 => InitialGlyphId,
        TextJoiningForm2D.Medial when MedialGlyphId != 0 => MedialGlyphId,
        TextJoiningForm2D.Final when FinalGlyphId != 0 => FinalGlyphId,
        _ when IsolatedGlyphId != 0 => IsolatedGlyphId,
        _ => BaseGlyphId
    };
}

/// <summary>Compiled ligature substitution. Input glyph ids are consumed left-to-right in logical order.</summary>
public sealed class FontLigatureSubstitution2D
{
    private readonly int[] _components;

    public FontLigatureSubstitution2D(IEnumerable<int> components, int replacementGlyphId, string feature = "liga")
    {
        _components = (components ?? throw new ArgumentNullException(nameof(components))).ToArray();
        if (_components.Length < 2 || _components.Length > 16 || _components.Any(static id => id < 0))
            throw new ArgumentException("A ligature must contain between 2 and 16 valid glyph ids.", nameof(components));
        if (replacementGlyphId < 0) throw new ArgumentOutOfRangeException(nameof(replacementGlyphId));
        if (string.IsNullOrWhiteSpace(feature) || feature.Length > 8) throw new ArgumentException("Feature tag is invalid.", nameof(feature));
        ReplacementGlyphId = replacementGlyphId;
        Feature = feature;
    }

    public ReadOnlySpan<int> Components => _components;
    public int ComponentCount => _components.Length;
    public int ReplacementGlyphId { get; }
    public string Feature { get; }
}

public readonly record struct FontPairPositioning2D(
    int LeftGlyphId,
    int RightGlyphId,
    float AdvanceAdjustmentEm,
    float XOffsetEm = 0f,
    float YOffsetEm = 0f)
{
    public void Validate()
    {
        if (LeftGlyphId < 0 || RightGlyphId < 0) throw new ArgumentOutOfRangeException(nameof(LeftGlyphId));
        if (!float.IsFinite(AdvanceAdjustmentEm) || !float.IsFinite(XOffsetEm) || !float.IsFinite(YOffsetEm))
            throw new ArgumentOutOfRangeException(nameof(AdvanceAdjustmentEm));
    }
}

/// <summary>
/// Compact runtime representation of OpenType layout results. Asset compilers may populate this from GSUB/GPOS;
/// the renderer consumes only glyph ids/metrics and never calls Avalonia, Skia or a CPU rasterizer.
/// </summary>
public sealed class OpenTypeShapingData2D
{
    private readonly Dictionary<int, FontJoiningSubstitution2D> _joining = new();
    private readonly Dictionary<ulong, FontPairPositioning2D> _pairs = new();
    private readonly Dictionary<int, FontLigatureSubstitution2D[]> _ligaturesByFirst = new();

    public OpenTypeShapingData2D(
        IEnumerable<FontJoiningSubstitution2D>? joining = null,
        IEnumerable<FontLigatureSubstitution2D>? ligatures = null,
        IEnumerable<FontPairPositioning2D>? pairs = null)
    {
        if (joining is not null)
        {
            foreach (var item in joining)
            {
                if (item.BaseGlyphId < 0) throw new ArgumentOutOfRangeException(nameof(joining));
                _joining[item.BaseGlyphId] = item;
            }
        }
        if (pairs is not null)
        {
            foreach (var item in pairs)
            {
                item.Validate();
                _pairs[PairKey(item.LeftGlyphId, item.RightGlyphId)] = item;
            }
        }
        if (ligatures is not null)
        {
            var grouped = new Dictionary<int, List<FontLigatureSubstitution2D>>();
            foreach (var item in ligatures)
            {
                var first = item.Components[0];
                if (!grouped.TryGetValue(first, out var list)) grouped.Add(first, list = new List<FontLigatureSubstitution2D>());
                list.Add(item);
            }
            foreach (var pair in grouped)
            {
                pair.Value.Sort(static (left, right) => right.ComponentCount.CompareTo(left.ComponentCount));
                _ligaturesByFirst[pair.Key] = pair.Value.ToArray();
            }
        }
    }

    public bool TryResolveJoining(int baseGlyphId, TextJoiningForm2D form, out int glyphId)
    {
        if (_joining.TryGetValue(baseGlyphId, out var substitution))
        {
            glyphId = substitution.Resolve(form);
            return true;
        }
        glyphId = baseGlyphId;
        return false;
    }

    public bool TryResolvePair(int leftGlyphId, int rightGlyphId, out FontPairPositioning2D positioning)
        => _pairs.TryGetValue(PairKey(leftGlyphId, rightGlyphId), out positioning);

    public bool TryResolveLigature(ReadOnlySpan<int> glyphIds, out int consumed, out int replacementGlyphId)
    {
        consumed = 0;
        replacementGlyphId = 0;
        if (glyphIds.Length < 2 || !_ligaturesByFirst.TryGetValue(glyphIds[0], out var rules)) return false;
        foreach (var rule in rules)
        {
            var components = rule.Components;
            if (components.Length > glyphIds.Length) continue;
            var match = true;
            for (var index = 1; index < components.Length; index++)
            {
                if (components[index] == glyphIds[index]) continue;
                match = false;
                break;
            }
            if (!match) continue;
            consumed = components.Length;
            replacementGlyphId = rule.ReplacementGlyphId;
            return true;
        }
        return false;
    }

    public IEnumerable<FontJoiningSubstitution2D> EnumerateJoiningRules() => _joining.OrderBy(static p => p.Key).Select(static p => p.Value);
    public IEnumerable<FontLigatureSubstitution2D> EnumerateLigatureRules() => _ligaturesByFirst.OrderBy(static p => p.Key).SelectMany(static p => p.Value);
    public IEnumerable<FontPairPositioning2D> EnumeratePairRules() => _pairs.OrderBy(static p => p.Key).Select(static p => p.Value);

    public int JoiningRuleCount => _joining.Count;
    public int PairRuleCount => _pairs.Count;
    public int LigatureRuleCount => _ligaturesByFirst.Values.Sum(static rules => rules.Length);

    internal IEnumerable<int> EnumerateReferencedGlyphIds()
    {
        foreach (var item in _joining.Values)
        {
            if (item.IsolatedGlyphId != 0) yield return item.IsolatedGlyphId;
            if (item.InitialGlyphId != 0) yield return item.InitialGlyphId;
            if (item.MedialGlyphId != 0) yield return item.MedialGlyphId;
            if (item.FinalGlyphId != 0) yield return item.FinalGlyphId;
        }
        foreach (var rules in _ligaturesByFirst.Values)
            foreach (var rule in rules)
                yield return rule.ReplacementGlyphId;
    }

    private static ulong PairKey(int left, int right) => ((ulong)(uint)left << 32) | (uint)right;
}

[Flags]
public enum TextShapingCapability2D : uint
{
    None = 0, GraphemeClusters = 1 << 0, UnicodeBidi = 1 << 1, ArabicContextualForms = 1 << 2,
    OpenTypeLigatures = 1 << 3, OpenTypePairPositioning = 1 << 4, CombiningMarks = 1 << 5,
    IndicComplexShaping = 1 << 6, OpenTypeLanguageSystems = 1 << 7, VariableFontLayout = 1 << 8
}

public interface ITextShaperCapabilities2D
{
    TextShapingCapability2D Capabilities { get; }
    long Revision { get; }
    string BackendName { get; }
}

public static class TextShapingContract2D
{
    public static TextShapingCapability2D GetCapabilities(ITextShaper2D shaper) => shaper is ITextShaperCapabilities2D c ? c.Capabilities : TextShapingCapability2D.None;
    public static long GetRevision(ITextShaper2D shaper) => shaper is ITextShaperCapabilities2D c ? c.Revision : 0;

    /// <summary>
    /// Returns the shaping capabilities required by the descriptor itself. The explicit flag is always honored,
    /// while text that is unsafe for the portable shaper is detected automatically so unsupported complex text
    /// never degrades silently into an approximate layout.
    /// </summary>
    public static TextShapingCapability2D GetRequiredCapabilities(TextBlockDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var required = descriptor.RequiredShapingCapabilities;
        var hasLtr = false;
        var hasRtl = false;

        foreach (var span in descriptor.Spans)
        {
            foreach (var rune in span.Text.EnumerateRunes())
            {
                var cp = rune.Value;
                if (RequiresComplexIndicShaping(cp)) required |= TextShapingCapability2D.IndicComplexShaping;

                var bidi = OpenTypeTextShaper2D.ClassifyBidi(rune, Rune.GetUnicodeCategory(rune));
                switch (bidi)
                {
                    case TextBidiClass2D.LeftToRight:
                        hasLtr = true;
                        break;
                    case TextBidiClass2D.RightToLeft:
                    case TextBidiClass2D.ArabicLetter:
                        hasRtl = true;
                        break;
                }
            }
        }

        // The built-in shaper supports simple RTL runs and Arabic joining, but not the full Unicode
        // bidirectional algorithm required when strong LTR and RTL content interact in one block.
        if (hasLtr && hasRtl) required |= TextShapingCapability2D.UnicodeBidi;
        return required;
    }

    public static void RequireForDescriptor(ITextShaper2D shaper, TextBlockDescriptor2D descriptor)
        => RequireCapabilities(shaper, GetRequiredCapabilities(descriptor));

    public static void RequireCapabilities(ITextShaper2D shaper, TextShapingCapability2D required)
    {
        var available = GetCapabilities(shaper);
        var missing = required & ~available;
        if (missing != 0)
            throw new NotSupportedException($"Text shaper '{(shaper as ITextShaperCapabilities2D)?.BackendName ?? shaper.GetType().Name}' lacks required capabilities: {missing}. Register a production ITextShaper2D backend that explicitly advertises them.");
    }

    private static bool RequiresComplexIndicShaping(int cp)
        => cp is >= 0x0900 and <= 0x0DFF   // Devanagari through Malayalam
            or >= 0x0E00 and <= 0x0EFF    // Thai and Lao require script-specific mark/reordering behavior
            or >= 0x0F00 and <= 0x109F    // Tibetan and Myanmar
            or >= 0x1780 and <= 0x17FF    // Khmer
            or >= 0xA800 and <= 0xA82F    // Syloti Nagri
            or >= 0xA8E0 and <= 0xA8FF    // Devanagari Extended
            or >= 0xA980 and <= 0xA9DF    // Javanese
            or >= 0xAA60 and <= 0xAA7F    // Myanmar Extended-A
            or >= 0xABC0 and <= 0xABFF;   // Meetei Mayek and related complex scripts
}

public sealed record TextShapingOptions2D
{
    public bool NormalizeNfc { get; init; } = true;
    public bool EnableKerning { get; init; } = true;
    public bool EnableLigatures { get; init; } = true;
    public bool EnableContextualForms { get; init; } = true;

}

public readonly record struct ShapedGlyph2D(
    FontAsset2D Font,
    FontGlyph2D Glyph,
    Rune SourceRune,
    int SpanIndex,
    float Scale,
    float Advance,
    System.Numerics.Vector2 Offset,
    int Cluster,
    TextScript2D Script,
    TextDirection2D Direction,
    bool IsWhitespace,
    bool IsCombining,
    bool IsLineBreak);

public readonly record struct TextShapingResult2D(ImmutableArray<ShapedGlyph2D> Glyphs, int ClusterCount);

public interface ITextShaper2D
{
    TextShapingResult2D Shape(TextBlockDescriptor2D descriptor, IReadOnlyList<FontAsset2D>? fallbackFonts = null, TextShapingOptions2D? options = null);
}

public sealed class ExternalTextShaper2D : ITextShaper2D, ITextShaperCapabilities2D
{
    public delegate TextShapingResult2D ShapeCallback(TextBlockDescriptor2D descriptor, IReadOnlyList<FontAsset2D>? fallbackFonts, TextShapingOptions2D options);
    private readonly ShapeCallback _callback; private long _revision=1;
    public ExternalTextShaper2D(string backendName, TextShapingCapability2D capabilities, ShapeCallback callback) { if(string.IsNullOrWhiteSpace(backendName)) throw new ArgumentException("Backend name is required.",nameof(backendName)); BackendName=backendName; Capabilities=capabilities; _callback=callback??throw new ArgumentNullException(nameof(callback)); }
    public TextShapingCapability2D Capabilities{get;} public long Revision=>Volatile.Read(ref _revision); public string BackendName{get;}
    public TextShapingResult2D Shape(TextBlockDescriptor2D descriptor,IReadOnlyList<FontAsset2D>? fallbackFonts=null,TextShapingOptions2D? options=null) { ArgumentNullException.ThrowIfNull(descriptor); descriptor.Validate(); TextShapingContract2D.RequireForDescriptor(this, descriptor); return _callback(descriptor,fallbackFonts,options??descriptor.ShapingOptions); }
    public void Invalidate()=>Interlocked.Increment(ref _revision);
}

/// <summary>
/// Portable cross-platform shaping implementation used by the engine. It performs Unicode-scalar normalization,
/// grapheme-aware fallback, simple directional-run ordering, Arabic joining-form selection, compiled ligatures,
/// pair positioning and combining-mark attachment. Full Unicode BiDi, Indic shaping, language-system processing and
/// variable-font layout are production-backend capabilities and are rejected explicitly when required. Font importers
/// may feed GSUB/GPOS-equivalent rules through <see cref="OpenTypeShapingData2D"/>; no platform text renderer is involved.
/// </summary>
public sealed class OpenTypeTextShaper2D : ITextShaper2D, ITextShaperCapabilities2D
{
    public static OpenTypeTextShaper2D Default { get; } = new();
    public TextShapingCapability2D Capabilities => TextShapingCapability2D.GraphemeClusters | TextShapingCapability2D.ArabicContextualForms | TextShapingCapability2D.OpenTypeLigatures | TextShapingCapability2D.OpenTypePairPositioning | TextShapingCapability2D.CombiningMarks;
    public long Revision => 1;
    public string BackendName => "Avalonia2D.PortableOpenType";

    public TextShapingResult2D Shape(TextBlockDescriptor2D descriptor, IReadOnlyList<FontAsset2D>? fallbackFonts = null, TextShapingOptions2D? options = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        descriptor.Validate();
        TextShapingContract2D.RequireForDescriptor(this, descriptor);
        options ??= new TextShapingOptions2D();
        var scalars = BuildScalars(descriptor, options.NormalizeNfc);
        if (scalars.Count == 0) return new TextShapingResult2D(ImmutableArray<ShapedGlyph2D>.Empty, 0);

        AssignClusters(scalars);
        ResolveInheritedScripts(scalars);
        var output = ImmutableArray.CreateBuilder<ShapedGlyph2D>(scalars.Count);
        var paragraphStart = 0;
        while (paragraphStart < scalars.Count)
        {
            var paragraphEnd = paragraphStart;
            while (paragraphEnd < scalars.Count && !scalars[paragraphEnd].LineBreak) paragraphEnd++;
            ShapeParagraph(scalars, paragraphStart, paragraphEnd, descriptor.Direction, fallbackFonts, options, output);
            if (paragraphEnd < scalars.Count)
            {
                var scalar = scalars[paragraphEnd];
                output.Add(new ShapedGlyph2D(scalar.PrimaryFont, ResolveReplacement(scalar.PrimaryFont, fallbackFonts), scalar.Rune, scalar.SpanIndex, scalar.Scale, 0f, default, scalar.Cluster, TextScript2D.Common, TextDirection2D.LeftToRight, false, false, true));
                paragraphEnd++;
            }
            paragraphStart = paragraphEnd;
        }
        var clusterCount = scalars.Count == 0 ? 0 : scalars.Max(static item => item.Cluster) + 1;
        return new TextShapingResult2D(output.MoveToImmutable(), clusterCount);
    }

    private static List<Scalar> BuildScalars(TextBlockDescriptor2D descriptor, bool normalizeNfc)
    {
        var result = new List<Scalar>(128);
        for (var spanIndex = 0; spanIndex < descriptor.Spans.Count; spanIndex++)
        {
            var span = descriptor.Spans[spanIndex];
            var text = normalizeNfc && !span.Text.IsNormalized(NormalizationForm.FormC) ? span.Text.Normalize(NormalizationForm.FormC) : span.Text;
            var scale = descriptor.FontSize * span.SizeScale;
            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value == '\r') continue;
                var category = Rune.GetUnicodeCategory(rune);
                var combining = category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
                result.Add(new Scalar(rune, span.Font, spanIndex, scale, rune.Value == '\n', combining, Rune.IsWhiteSpace(rune), ClassifyScript(rune.Value), ClassifyBidi(rune, category)));
            }
        }
        return result;
    }

    private static void AssignClusters(List<Scalar> scalars)
    {
        var cluster = -1;
        var joinNext = false;
        for (var index = 0; index < scalars.Count; index++)
        {
            var scalar = scalars[index];
            var variationSelector = scalar.Rune.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;
            var zeroWidthJoiner = scalar.Rune.Value == 0x200D;
            if (scalar.LineBreak || (!scalar.Combining && !variationSelector && !joinNext)) cluster++;
            scalar.Cluster = Math.Max(0, cluster);
            scalars[index] = scalar;
            joinNext = zeroWidthJoiner;
        }
    }

    private static void ResolveInheritedScripts(List<Scalar> scalars)
    {
        var previous = TextScript2D.Common;
        for (var index = 0; index < scalars.Count; index++)
        {
            var scalar = scalars[index];
            if (scalar.Script == TextScript2D.Common && previous != TextScript2D.Common) scalar.Script = previous;
            else if (scalar.Script != TextScript2D.Common) previous = scalar.Script;
            scalars[index] = scalar;
        }
        var next = TextScript2D.Common;
        for (var index = scalars.Count - 1; index >= 0; index--)
        {
            var scalar = scalars[index];
            if (scalar.Script == TextScript2D.Common && next != TextScript2D.Common) scalar.Script = next;
            else if (scalar.Script != TextScript2D.Common) next = scalar.Script;
            scalars[index] = scalar;
        }
    }

    private static void ShapeParagraph(
        List<Scalar> scalars,
        int start,
        int end,
        TextDirection2D requestedDirection,
        IReadOnlyList<FontAsset2D>? fallbacks,
        TextShapingOptions2D options,
        ImmutableArray<ShapedGlyph2D>.Builder output)
    {
        if (start >= end) return;
        var baseDirection = ResolveParagraphDirection(scalars, start, end, requestedDirection);
        var logical = new List<WorkingGlyph>(end - start);
        for (var index = start; index < end; index++)
        {
            var scalar = scalars[index];
            var font = ResolveFontForCluster(scalars, index, end, scalar.PrimaryFont, fallbacks);
            var glyph = ResolveGlyph(font, scalar.Rune, fallbacks, out font);
            logical.Add(new WorkingGlyph(font, glyph, scalar));
        }

        if (options.EnableContextualForms) ApplyJoiningForms(logical);
        if (options.EnableLigatures) ApplyLigatures(logical);
        if (options.EnableKerning) ApplyPairPositioning(logical);
        AttachCombiningMarks(logical);

        var runs = BuildDirectionalRuns(logical, baseDirection);
        if (baseDirection == TextDirection2D.RightToLeft) runs.Reverse();
        foreach (var run in runs)
        {
            if (run.Direction == TextDirection2D.RightToLeft)
            {
                for (var index = run.End - 1; index >= run.Start; index--) output.Add(logical[index].ToShaped(run.Direction));
            }
            else
            {
                for (var index = run.Start; index < run.End; index++) output.Add(logical[index].ToShaped(run.Direction));
            }
        }
    }

    private static FontAsset2D ResolveFontForCluster(List<Scalar> scalars, int scalarIndex, int end, FontAsset2D primary, IReadOnlyList<FontAsset2D>? fallbacks)
    {
        var cluster = scalars[scalarIndex].Cluster;
        var clusterEnd = scalarIndex + 1;
        while (clusterEnd < end && scalars[clusterEnd].Cluster == cluster) clusterEnd++;
        if (Covers(primary)) return primary;
        if (fallbacks is not null)
        {
            foreach (var fallback in fallbacks) if (Covers(fallback)) return fallback;
        }
        return primary;

        bool Covers(FontAsset2D font)
        {
            for (var i = scalarIndex; i < clusterEnd; i++)
            {
                var rune = scalars[i].Rune;
                if (rune.Value is 0x200C or 0x200D or >= 0xFE00 and <= 0xFE0F) continue;
                if (!font.TryGetGlyph(rune, out _)) return false;
            }
            return true;
        }
    }

    private static FontGlyph2D ResolveGlyph(FontAsset2D preferred, Rune rune, IReadOnlyList<FontAsset2D>? fallbacks, out FontAsset2D resolvedFont)
    {
        if (preferred.TryGetGlyph(rune, out var glyph)) { resolvedFont = preferred; return glyph; }
        if (fallbacks is not null)
        {
            foreach (var fallback in fallbacks)
            {
                if (!fallback.TryGetGlyph(rune, out glyph)) continue;
                resolvedFont = fallback;
                return glyph;
            }
        }
        resolvedFont = preferred;
        return ResolveReplacement(preferred, fallbacks);
    }

    private static FontGlyph2D ResolveReplacement(FontAsset2D primary, IReadOnlyList<FontAsset2D>? fallbacks)
    {
        var replacement = new Rune(0xFFFD);
        if (primary.TryGetGlyph(replacement, out var glyph)) return glyph;
        if (fallbacks is not null)
            foreach (var fallback in fallbacks)
                if (fallback.TryGetGlyph(replacement, out glyph)) return glyph;
        // A line break does not render, so any glyph is sufficient for its sentinel record.
        return primary.Glyphs.Values.First();
    }

    private static void ApplyJoiningForms(List<WorkingGlyph> glyphs)
    {
        for (var index = 0; index < glyphs.Count; index++)
        {
            var item = glyphs[index];
            if (item.Script != TextScript2D.Arabic || !CanJoin(item.SourceRune.Value)) continue;
            var previous = FindJoiningNeighbor(glyphs, index, -1);
            var next = FindJoiningNeighbor(glyphs, index, +1);
            var joinsPrevious = previous >= 0 && !IsRightJoiningOnly(glyphs[previous].SourceRune.Value);
            var joinsNext = next >= 0 && !IsRightJoiningOnly(item.SourceRune.Value);
            var form = joinsPrevious && joinsNext ? TextJoiningForm2D.Medial : joinsPrevious ? TextJoiningForm2D.Final : joinsNext ? TextJoiningForm2D.Initial : TextJoiningForm2D.Isolated;
            if (!item.Font.ShapingData.TryResolveJoining(item.Glyph.GlyphId, form, out var glyphId) || glyphId == item.Glyph.GlyphId) continue;
            if (!item.Font.TryGetGlyphById(glyphId, out var replacement)) continue;
            item.Glyph = replacement;
            item.Advance = replacement.AdvanceEm * item.Scale;
            glyphs[index] = item;
        }
    }

    private static int FindJoiningNeighbor(List<WorkingGlyph> glyphs, int index, int direction)
    {
        for (var candidate = index + direction; candidate >= 0 && candidate < glyphs.Count; candidate += direction)
        {
            var glyph = glyphs[candidate];
            var cp = glyph.SourceRune.Value;
            // ZWNJ is an explicit joining barrier. ZWJ and transparent marks participate in the cluster
            // without becoming a visible glyph and therefore do not interrupt the joining search.
            if (cp == 0x200C) return -1;
            if (cp == 0x200D || glyph.Combining || IsVariationSelector(cp)) continue;
            return CanJoin(cp) ? candidate : -1;
        }
        return -1;
    }

    private static void ApplyLigatures(List<WorkingGlyph> glyphs)
    {
        var index = 0;
        Span<int> candidate = stackalloc int[16];
        while (index < glyphs.Count)
        {
            var first = glyphs[index];
            var length = 0;
            while (length < candidate.Length && index + length < glyphs.Count)
            {
                var next = glyphs[index + length];
                if (!ReferenceEquals(next.Font, first.Font) || next.SpanIndex != first.SpanIndex || next.Scale != first.Scale || next.Cluster < first.Cluster) break;
                candidate[length++] = next.Glyph.GlyphId;
            }
            if (length < 2 || !first.Font.ShapingData.TryResolveLigature(candidate[..length], out var consumed, out var replacementId) || consumed < 2 || !first.Font.TryGetGlyphById(replacementId, out var replacement))
            {
                index++;
                continue;
            }
            var merged = first;
            merged.Glyph = replacement;
            merged.Advance = replacement.AdvanceEm * merged.Scale;
            merged.Combining = false;
            glyphs[index] = merged;
            glyphs.RemoveRange(index + 1, consumed - 1);
            index++;
        }
    }

    private static void ApplyPairPositioning(List<WorkingGlyph> glyphs)
    {
        for (var index = 1; index < glyphs.Count; index++)
        {
            var left = glyphs[index - 1];
            var right = glyphs[index];
            if (!ReferenceEquals(left.Font, right.Font) || right.Combining) continue;
            if (left.Font.ShapingData.TryResolvePair(left.Glyph.GlyphId, right.Glyph.GlyphId, out var pair))
            {
                left.Advance += pair.AdvanceAdjustmentEm * left.Scale;
                right.Offset += new System.Numerics.Vector2(pair.XOffsetEm, pair.YOffsetEm) * right.Scale;
                glyphs[index - 1] = left;
                glyphs[index] = right;
                continue;
            }
            var kern = left.Font.GetGlyphKerning(left.Glyph.GlyphId, right.Glyph.GlyphId);
            if (kern != 0f)
            {
                left.Advance += kern * left.Scale;
                glyphs[index - 1] = left;
            }
        }
    }

    private static void AttachCombiningMarks(List<WorkingGlyph> glyphs)
    {
        var lastBase = -1;
        for (var index = 0; index < glyphs.Count; index++)
        {
            var item = glyphs[index];
            if (!item.Combining)
            {
                lastBase = index;
                continue;
            }
            item.Advance = 0f;
            if (lastBase >= 0)
            {
                var baseGlyph = glyphs[lastBase];
                var baseWidth = baseGlyph.Glyph.SizeEm.X * baseGlyph.Scale;
                var markWidth = item.Glyph.SizeEm.X * item.Scale;
                item.Offset += new System.Numerics.Vector2((baseWidth - markWidth) * 0.5f, 0f);
            }
            glyphs[index] = item;
        }
    }

    private static List<DirectionalRun> BuildDirectionalRuns(List<WorkingGlyph> glyphs, TextDirection2D baseDirection)
    {
        var result = new List<DirectionalRun>(8);
        var start = 0;
        var direction = ResolveGlyphDirection(glyphs[0], baseDirection);
        for (var index = 1; index < glyphs.Count; index++)
        {
            var next = ResolveGlyphDirection(glyphs[index], direction);
            if (next == direction) continue;
            result.Add(new DirectionalRun(start, index, direction));
            start = index;
            direction = next;
        }
        result.Add(new DirectionalRun(start, glyphs.Count, direction));
        return result;
    }

    private static TextDirection2D ResolveGlyphDirection(in WorkingGlyph glyph, TextDirection2D fallback)
        => glyph.Bidi switch
        {
            TextBidiClass2D.RightToLeft or TextBidiClass2D.ArabicLetter => TextDirection2D.RightToLeft,
            TextBidiClass2D.LeftToRight or TextBidiClass2D.EuropeanNumber or TextBidiClass2D.ArabicNumber => TextDirection2D.LeftToRight,
            _ => fallback
        };

    private static TextDirection2D ResolveParagraphDirection(List<Scalar> scalars, int start, int end, TextDirection2D requested)
    {
        if (requested != TextDirection2D.Auto) return requested;
        for (var index = start; index < end; index++)
        {
            switch (scalars[index].Bidi)
            {
                case TextBidiClass2D.RightToLeft:
                case TextBidiClass2D.ArabicLetter:
                    return TextDirection2D.RightToLeft;
                case TextBidiClass2D.LeftToRight:
                    return TextDirection2D.LeftToRight;
            }
        }
        return TextDirection2D.LeftToRight;
    }

    internal static TextScript2D ClassifyScript(int cp)
    {
        if (cp is >= 0x0041 and <= 0x024F or >= 0x1E00 and <= 0x1EFF) return TextScript2D.Latin;
        if (cp is >= 0x0370 and <= 0x03FF or >= 0x1F00 and <= 0x1FFF) return TextScript2D.Greek;
        if (cp is >= 0x0400 and <= 0x052F or >= 0x2DE0 and <= 0x2DFF or >= 0xA640 and <= 0xA69F) return TextScript2D.Cyrillic;
        if (cp is >= 0x0590 and <= 0x05FF or >= 0xFB1D and <= 0xFB4F) return TextScript2D.Hebrew;
        if (cp is >= 0x0600 and <= 0x08FF or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF) return TextScript2D.Arabic;
        if (cp is >= 0x0900 and <= 0x097F) return TextScript2D.Devanagari;
        if (cp is >= 0x0980 and <= 0x09FF) return TextScript2D.Bengali;
        if (cp is >= 0x0E00 and <= 0x0E7F) return TextScript2D.Thai;
        if (cp is >= 0x3040 and <= 0x309F) return TextScript2D.Hiragana;
        if (cp is >= 0x30A0 and <= 0x30FF or >= 0x31F0 and <= 0x31FF) return TextScript2D.Katakana;
        if (cp is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF) return TextScript2D.Hangul;
        if (cp is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0x20000 and <= 0x3134F) return TextScript2D.Han;
        return TextScript2D.Common;
    }

    internal static TextBidiClass2D ClassifyBidi(Rune rune, UnicodeCategory category)
    {
        var cp = rune.Value;
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) return TextBidiClass2D.NonSpacingMark;
        if (cp is >= 0x0660 and <= 0x0669 or >= 0x06F0 and <= 0x06F9) return TextBidiClass2D.ArabicNumber;
        if (cp is >= '0' and <= '9') return TextBidiClass2D.EuropeanNumber;
        if (cp is >= 0x0590 and <= 0x05FF or >= 0xFB1D and <= 0xFB4F) return TextBidiClass2D.RightToLeft;
        if (cp is >= 0x0600 and <= 0x08FF or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF) return TextBidiClass2D.ArabicLetter;
        if (category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter)
            return TextBidiClass2D.LeftToRight;
        return TextBidiClass2D.Neutral;
    }

    private static bool IsVariationSelector(int cp)
        => cp is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    private static bool IsInvisibleFormatControl(int cp)
        => cp is 0x200C or 0x200D || IsVariationSelector(cp);

    private static bool CanJoin(int cp)
        => cp is >= 0x0620 and <= 0x063F or >= 0x0641 and <= 0x064A or >= 0x066E and <= 0x06D3 or >= 0x06FA and <= 0x06FC;

    private static bool IsRightJoiningOnly(int cp)
        => cp is 0x0622 or 0x0623 or 0x0624 or 0x0625 or 0x0627 or 0x0629 or 0x062F or 0x0630 or 0x0631 or 0x0632 or 0x0648
           or >= 0x0671 and <= 0x0673 or 0x0675 or 0x0676 or 0x0677 or 0x0688 or 0x0689 or 0x068A or 0x068B or 0x068C or 0x068D or 0x068E or 0x068F or 0x0690 or 0x0691 or 0x0692 or 0x0693 or 0x0694 or 0x0695 or 0x0696 or 0x0697 or 0x0698 or 0x0699;

    private struct Scalar
    {
        public Scalar(Rune rune, FontAsset2D primaryFont, int spanIndex, float scale, bool lineBreak, bool combining, bool whitespace, TextScript2D script, TextBidiClass2D bidi)
        { Rune = rune; PrimaryFont = primaryFont; SpanIndex = spanIndex; Scale = scale; LineBreak = lineBreak; Combining = combining; Whitespace = whitespace; Script = script; Bidi = bidi; Cluster = 0; }
        public Rune Rune;
        public FontAsset2D PrimaryFont;
        public int SpanIndex;
        public float Scale;
        public bool LineBreak;
        public bool Combining;
        public bool Whitespace;
        public TextScript2D Script;
        public TextBidiClass2D Bidi;
        public int Cluster;
    }

    private struct WorkingGlyph
    {
        public WorkingGlyph(FontAsset2D font, FontGlyph2D glyph, in Scalar scalar)
        {
            Font = font; Glyph = glyph; SourceRune = scalar.Rune; SpanIndex = scalar.SpanIndex; Scale = scalar.Scale;
            Advance = scalar.Combining || IsInvisibleFormatControl(scalar.Rune.Value) ? 0f : glyph.AdvanceEm * scalar.Scale; Offset = default; Cluster = scalar.Cluster;
            Script = scalar.Script; Bidi = scalar.Bidi; Whitespace = scalar.Whitespace; Combining = scalar.Combining;
        }
        public FontAsset2D Font;
        public FontGlyph2D Glyph;
        public Rune SourceRune;
        public int SpanIndex;
        public float Scale;
        public float Advance;
        public System.Numerics.Vector2 Offset;
        public int Cluster;
        public TextScript2D Script;
        public TextBidiClass2D Bidi;
        public bool Whitespace;
        public bool Combining;
        public ShapedGlyph2D ToShaped(TextDirection2D direction) => new(Font, Glyph, SourceRune, SpanIndex, Scale, Advance, Offset, Cluster, Script, direction, Whitespace, Combining, false);
    }

    private readonly record struct DirectionalRun(int Start, int End, TextDirection2D Direction);
}
