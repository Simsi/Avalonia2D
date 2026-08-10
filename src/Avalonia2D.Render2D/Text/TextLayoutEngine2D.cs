using System.Collections.Immutable;
using System.Numerics;

namespace Avalonia2D.Render2D.Text;

/// <summary>
/// Text line layout over shaped glyphs. Unicode/script/BiDi/GSUB/GPOS-style preparation is delegated to
/// <see cref="ITextShaper2D"/>; this stage only performs wrapping, alignment and glyph quad placement.
/// CPU work produces geometry/metrics only. Final glyph rasterization remains SDF/MSDF on the GPU.
/// </summary>
public static class TextLayoutEngine2D
{
    private readonly record struct RawGlyph(FontAsset2D Font, FontGlyph2D Glyph, Vector2 Position, Vector2 Size, int Line, int SpanIndex);

    public static TextLayoutResult2D Layout(
        TextBlockDescriptor2D descriptor,
        IReadOnlyList<FontAsset2D>? fallbackFonts = null,
        ITextShaper2D? shaper = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        descriptor.Validate();
        shaper ??= OpenTypeTextShaper2D.Default;
        TextShapingContract2D.RequireForDescriptor(shaper, descriptor);
        var shaped = shaper.Shape(descriptor, fallbackFonts, descriptor.ShapingOptions);
        return LayoutShaped(descriptor, shaped);
    }

    internal static TextLayoutResult2D LayoutShaped(TextBlockDescriptor2D descriptor, TextShapingResult2D shaped)
        => LayoutShapedCore(descriptor, shaped, descriptor.Position);

    internal static TextLayoutResult2D LayoutShapedLocal(TextBlockDescriptor2D descriptor, TextShapingResult2D shaped)
        => LayoutShapedCore(descriptor, shaped, Vector2.Zero);

    private static TextLayoutResult2D LayoutShapedCore(TextBlockDescriptor2D descriptor, TextShapingResult2D shaped, Vector2 origin)
    {
        var output = new List<RawGlyph>(shaped.Glyphs.Length);
        var lineWidths = new List<float>(8); var lineHeights = new List<float>(8);
        var paragraphStart=0; var line=0; var y=0f;
        for(var index=0;index<=shaped.Glyphs.Length;index++)
        {
            var isBreak=index==shaped.Glyphs.Length||shaped.Glyphs[index].IsLineBreak; if(!isBreak) continue;
            LayoutParagraph(shaped.Glyphs.AsSpan().Slice(paragraphStart,index-paragraphStart),descriptor,origin,output,lineWidths,lineHeights,ref line,ref y); paragraphStart=index+1;
        }
        if(lineWidths.Count==0){lineWidths.Add(0f);lineHeights.Add(descriptor.FontSize*descriptor.LineHeightScale);}
        var totalWidth=0f;var totalHeight=0f;for(var i=0;i<lineWidths.Count;i++){totalWidth=MathF.Max(totalWidth,lineWidths[i]);totalHeight+=lineHeights[i];}
        var placements=ImmutableArray.CreateBuilder<TextGlyphPlacement2D>(output.Count);
        foreach(var glyph in output)
        {
            var shift=descriptor.Alignment switch { TextAlignment2D.Center=>(totalWidth-lineWidths[glyph.Line])*0.5f, TextAlignment2D.Right=>totalWidth-lineWidths[glyph.Line], _=>0f };
            placements.Add(new TextGlyphPlacement2D(glyph.Font,glyph.Glyph,glyph.Position+new Vector2(shift,0f),glyph.Size,glyph.Line,glyph.SpanIndex));
        }
        return new TextLayoutResult2D(placements.MoveToImmutable(),new Vector2(totalWidth,totalHeight),lineWidths.Count);
    }

    private static void LayoutParagraph(
        ReadOnlySpan<ShapedGlyph2D> glyphs,
        TextBlockDescriptor2D descriptor,
        Vector2 origin,
        List<RawGlyph> output,
        List<float> lineWidths,
        List<float> lineHeights,
        ref int line,
        ref float y)
    {
        if (glyphs.Length == 0)
        {
            var emptyHeight = descriptor.FontSize * descriptor.LineHeightScale;
            lineWidths.Add(0f);
            lineHeights.Add(emptyHeight);
            y += emptyHeight;
            line++;
            return;
        }

        var cursor = 0;
        while (cursor < glyphs.Length)
        {
            var lineEnd = FindLineEnd(glyphs, cursor, descriptor.MaximumWidth, descriptor.WrapMode);
            if (lineEnd <= cursor) lineEnd = cursor + 1;
            var width = MeasureLineWidth(glyphs[cursor..lineEnd]);
            var height = MeasureLineHeight(glyphs[cursor..lineEnd], descriptor.FontSize) * descriptor.LineHeightScale;
            lineWidths.Add(width);
            lineHeights.Add(height);
            PlaceLine(glyphs[cursor..lineEnd], origin, y, line, output);
            y += height;
            line++;
            cursor = lineEnd;
            if (descriptor.WrapMode == TextWrapMode2D.Word)
                while (cursor < glyphs.Length && glyphs[cursor].IsWhitespace) cursor++;
        }
    }

    private static int FindLineEnd(ReadOnlySpan<ShapedGlyph2D> glyphs, int start, float maximumWidth, TextWrapMode2D wrapMode)
    {
        if (wrapMode == TextWrapMode2D.None || float.IsPositiveInfinity(maximumWidth)) return glyphs.Length;
        var x = 0f;
        var lastWordBreak = -1;
        var previousCluster = -1;
        for (var index = start; index < glyphs.Length; index++)
        {
            ref readonly var glyph = ref glyphs[index];
            var next = x + glyph.Advance;
            if (next > maximumWidth && index > start)
            {
                if (wrapMode == TextWrapMode2D.Word && lastWordBreak > start) return lastWordBreak;
                // Never split a grapheme cluster merely to honor a character wrap.
                if (previousCluster == glyph.Cluster)
                {
                    var clusterStart = index;
                    while (clusterStart > start && glyphs[clusterStart - 1].Cluster == glyph.Cluster) clusterStart--;
                    return clusterStart > start ? clusterStart : index;
                }
                return index;
            }
            x = next;
            if (glyph.IsWhitespace) lastWordBreak = index + 1;
            previousCluster = glyph.Cluster;
        }
        return glyphs.Length;
    }

    private static float MeasureLineWidth(ReadOnlySpan<ShapedGlyph2D> glyphs)
    {
        var width = 0f;
        for (var index = 0; index < glyphs.Length; index++) width += glyphs[index].Advance;
        return MathF.Max(0f, width);
    }

    private static float MeasureLineHeight(ReadOnlySpan<ShapedGlyph2D> glyphs, float minimum)
    {
        var height = minimum;
        for (var index = 0; index < glyphs.Length; index++) height = MathF.Max(height, glyphs[index].Font.LineHeightEm * glyphs[index].Scale);
        return height;
    }

    private static void PlaceLine(ReadOnlySpan<ShapedGlyph2D> glyphs, Vector2 origin, float y, int line, List<RawGlyph> output)
    {
        var x = 0f;
        for (var index = 0; index < glyphs.Length; index++)
        {
            ref readonly var shaped = ref glyphs[index];
            if (!IsInvisibleFormatControl(shaped.SourceRune.Value))
            {
                var position = new Vector2(
                    origin.X + x + shaped.Offset.X + shaped.Glyph.BearingEm.X * shaped.Scale,
                    origin.Y + y + shaped.Offset.Y + shaped.Glyph.BearingEm.Y * shaped.Scale);
                output.Add(new RawGlyph(shaped.Font, shaped.Glyph, position, shaped.Glyph.SizeEm * shaped.Scale, line, shaped.SpanIndex));
            }
            x += shaped.Advance;
        }
    }

    private static bool IsInvisibleFormatControl(int codePoint)
        => codePoint is 0x200C or 0x200D or >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;
}
