using System.Collections.Immutable;
using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Text;

public enum TextAlignment2D : byte { Left = 1, Center = 2, Right = 3 }
public enum TextWrapMode2D : byte { None = 1, Word = 2, Character = 3 }
public enum TextDirection2D : byte { Auto = 1, LeftToRight = 2, RightToLeft = 3 }

public readonly record struct TextEffect2D(
    ColorRgba2D OutlineColor, float OutlineWidthPixels, ColorRgba2D ShadowColor, Vector2 ShadowOffsetPixels, float ShadowSoftnessPixels)
{
    public static TextEffect2D None => new(ColorRgba2D.Transparent, 0f, ColorRgba2D.Transparent, Vector2.Zero, 0f);
    public void Validate()
    {
        static bool Finite(ColorRgba2D c)=>float.IsFinite(c.R)&&float.IsFinite(c.G)&&float.IsFinite(c.B)&&float.IsFinite(c.A);
        if(!Finite(OutlineColor)||!Finite(ShadowColor)) throw new ArgumentOutOfRangeException(nameof(OutlineColor));
        if(!float.IsFinite(OutlineWidthPixels)||OutlineWidthPixels<0f||OutlineWidthPixels>64f) throw new ArgumentOutOfRangeException(nameof(OutlineWidthPixels));
        if(!float.IsFinite(ShadowOffsetPixels.X)||!float.IsFinite(ShadowOffsetPixels.Y)||MathF.Abs(ShadowOffsetPixels.X)>4096f||MathF.Abs(ShadowOffsetPixels.Y)>4096f) throw new ArgumentOutOfRangeException(nameof(ShadowOffsetPixels));
        if(!float.IsFinite(ShadowSoftnessPixels)||ShadowSoftnessPixels<0f||ShadowSoftnessPixels>64f) throw new ArgumentOutOfRangeException(nameof(ShadowSoftnessPixels));
    }
}

public readonly record struct TextSpan2D(string Text, FontAsset2D Font, ColorRgba2D Color, float SizeScale = 1f)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Text);
        ArgumentNullException.ThrowIfNull(Font);
        if (!float.IsFinite(SizeScale) || SizeScale <= 0f || SizeScale > 32f) throw new ArgumentOutOfRangeException(nameof(SizeScale));
    }
}

public sealed record TextBlockDescriptor2D
{
    public required IReadOnlyList<TextSpan2D> Spans { get; init; }
    public Vector2 Position { get; init; }
    public float FontSize { get; init; } = 32f;
    public float MaximumWidth { get; init; } = float.PositiveInfinity;
    public float LineHeightScale { get; init; } = 1f;
    public TextAlignment2D Alignment { get; init; } = TextAlignment2D.Left;
    public TextWrapMode2D WrapMode { get; init; } = TextWrapMode2D.Word;
    public TextDirection2D Direction { get; init; } = TextDirection2D.Auto;
    public TextShapingOptions2D ShapingOptions { get; init; } = new();
    public string Language { get; init; } = string.Empty;
    public TextEffect2D Effect { get; init; } = TextEffect2D.None;
    public TextShapingCapability2D RequiredShapingCapabilities { get; init; } = TextShapingCapability2D.None;
    public int Layer { get; init; }
    public int OrderInLayer { get; init; }
    public bool Visible { get; init; } = true;
    /// <summary>Optional structural scene-node binding. Engine2D always binds built-in text to its owning entity.</summary>
    public NodeHandle2D Node { get; init; }

    public void Validate()
    {
        if (Spans is null || Spans.Count == 0) throw new ArgumentException("Text block requires at least one span.", nameof(Spans));
        foreach (var span in Spans) span.Validate();
        if (!float.IsFinite(Position.X) || !float.IsFinite(Position.Y)) throw new ArgumentOutOfRangeException(nameof(Position));
        if (!float.IsFinite(FontSize) || FontSize <= 0f || FontSize > 8192f) throw new ArgumentOutOfRangeException(nameof(FontSize));
        if (!(float.IsPositiveInfinity(MaximumWidth) || float.IsFinite(MaximumWidth) && MaximumWidth > 0f)) throw new ArgumentOutOfRangeException(nameof(MaximumWidth));
        if (!float.IsFinite(LineHeightScale) || LineHeightScale <= 0f || LineHeightScale > 8f) throw new ArgumentOutOfRangeException(nameof(LineHeightScale));
        if (!Enum.IsDefined(Alignment)) throw new ArgumentOutOfRangeException(nameof(Alignment));
        if (!Enum.IsDefined(WrapMode)) throw new ArgumentOutOfRangeException(nameof(WrapMode));
        if (!Enum.IsDefined(Direction)) throw new ArgumentOutOfRangeException(nameof(Direction));
        if (Language is null) throw new ArgumentNullException(nameof(Language));
        const TextShapingCapability2D knownShapingCapabilities =
            TextShapingCapability2D.GraphemeClusters | TextShapingCapability2D.UnicodeBidi |
            TextShapingCapability2D.ArabicContextualForms | TextShapingCapability2D.OpenTypeLigatures |
            TextShapingCapability2D.OpenTypePairPositioning | TextShapingCapability2D.CombiningMarks |
            TextShapingCapability2D.IndicComplexShaping | TextShapingCapability2D.OpenTypeLanguageSystems |
            TextShapingCapability2D.VariableFontLayout;
        if ((RequiredShapingCapabilities & ~knownShapingCapabilities) != 0)
            throw new ArgumentOutOfRangeException(nameof(RequiredShapingCapabilities));
        Effect.Validate();
    }
}

public readonly record struct TextGlyphPlacement2D(FontAsset2D Font, FontGlyph2D Glyph, Vector2 Position, Vector2 Size, int LineIndex, int SpanIndex);
public readonly record struct TextLayoutResult2D(ImmutableArray<TextGlyphPlacement2D> Glyphs, Vector2 Size, int LineCount);
public readonly record struct TextRendererStatistics2D(int TextBlockCount, int GlyphCount, int BatchCount, int DrawCalls, int AtlasPages, int AtlasArrayPools, int RebuiltLayouts, long LayoutCacheHits, long LayoutCacheMisses, long ShapingCacheHits, long ShapingCacheMisses, int UploadedBytes, long RetainedGpuBytes);
