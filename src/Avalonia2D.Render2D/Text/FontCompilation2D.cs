using System.Buffers.Binary;
using System.Text;

namespace Avalonia2D.Render2D.Text;

public enum FontOutlineKind2D : byte { Unknown=0, TrueTypeGlyf=1, Cff=2, Cff2=3 }
[Flags] public enum FontCompilerCapability2D : uint { None=0, TrueTypeGlyf=1, Cff=2, Cff2=4, ComplexOpenTypeLayout=8, VariableFonts=16 }

public interface IFontCompiler2D
{
    string Name { get; }
    FontCompilerCapability2D Capabilities { get; }
    bool Supports(FontOutlineKind2D outlineKind);
    FontAsset2D Compile(ReadOnlySpan<byte> fontBytes, OpenTypeFontCompilerOptions2D options);
}

public sealed class ExternalFontCompiler2D : IFontCompiler2D
{
    public delegate FontAsset2D CompileCallback(ReadOnlySpan<byte> fontBytes, OpenTypeFontCompilerOptions2D options);
    private readonly HashSet<FontOutlineKind2D> _outlines; private readonly CompileCallback _callback;
    public ExternalFontCompiler2D(string name, FontCompilerCapability2D capabilities, IEnumerable<FontOutlineKind2D> outlines, CompileCallback callback){if(string.IsNullOrWhiteSpace(name))throw new ArgumentException("Compiler name is required.",nameof(name));Name=name;Capabilities=capabilities;_outlines=new HashSet<FontOutlineKind2D>(outlines??throw new ArgumentNullException(nameof(outlines)));_callback=callback??throw new ArgumentNullException(nameof(callback));}
    public string Name{get;} public FontCompilerCapability2D Capabilities{get;} public bool Supports(FontOutlineKind2D outlineKind)=>_outlines.Contains(outlineKind);
    public FontAsset2D Compile(ReadOnlySpan<byte> fontBytes,OpenTypeFontCompilerOptions2D options)=>_callback(fontBytes,options);
}

public sealed class PortableTrueTypeFontCompiler2D : IFontCompiler2D
{
    public string Name=>"Avalonia2D.PortableTrueType"; public FontCompilerCapability2D Capabilities=>FontCompilerCapability2D.TrueTypeGlyf; public bool Supports(FontOutlineKind2D outlineKind)=>outlineKind==FontOutlineKind2D.TrueTypeGlyf;
    public FontAsset2D Compile(ReadOnlySpan<byte> fontBytes,OpenTypeFontCompilerOptions2D options)=>OpenTypeFontCompiler2D.Compile(fontBytes,options);
}

public static class FontOutlineInspector2D
{
    public static FontOutlineKind2D Detect(ReadOnlySpan<byte> data)
    {
        if(data.Length<12||data[..4].SequenceEqual("ttcf"u8))return FontOutlineKind2D.Unknown;var tables=BinaryPrimitives.ReadUInt16BigEndian(data.Slice(4,2));if(data.Length<12+tables*16)return FontOutlineKind2D.Unknown;bool glyf=false,loca=false,cff=false,cff2=false;
        for(var i=0;i<tables;i++){var tag=data.Slice(12+i*16,4);glyf|=tag.SequenceEqual("glyf"u8);loca|=tag.SequenceEqual("loca"u8);cff|=tag.SequenceEqual("CFF "u8);cff2|=tag.SequenceEqual("CFF2"u8);}if(cff2)return FontOutlineKind2D.Cff2;if(cff)return FontOutlineKind2D.Cff;if(glyf&&loca)return FontOutlineKind2D.TrueTypeGlyf;return FontOutlineKind2D.Unknown;
    }
}

public static class FontCompilerRouter2D
{
    private static readonly PortableTrueTypeFontCompiler2D Portable=new();
    public static FontAsset2D Compile(ReadOnlySpan<byte> fontBytes,OpenTypeFontCompilerOptions2D? options=null,IFontCompiler2D? productionCompiler=null)
    {
        options??=new();options.Validate();var kind=FontOutlineInspector2D.Detect(fontBytes);if(productionCompiler is not null&&productionCompiler.Supports(kind))return productionCompiler.Compile(fontBytes,options);if(Portable.Supports(kind))return Portable.Compile(fontBytes,options);
        if(kind is FontOutlineKind2D.Cff or FontOutlineKind2D.Cff2)throw new NotSupportedException($"{kind} outlines require an explicitly registered production compiler or an offline A2DFONT3 asset. No CPU raster fallback is used.");
        throw new NotSupportedException("Unsupported or unrecognized SFNT font outline format. Compile it offline to A2DFONT3 or register a production font compiler.");
    }
}

public static class FontAssetPackage2D
{
    public const string MagicText="A2DFONT3"; public const string ContentType="font/x-avalonia2d-font3";
    public static byte[] Encode(FontAsset2D font)
    {
        ArgumentNullException.ThrowIfNull(font);using var ms=new MemoryStream();ms.Write(Encoding.ASCII.GetBytes(MagicText));WriteString(ms,font.FamilyName);F(ms,font.AscentEm);F(ms,font.DescentEm);F(ms,font.LineGapEm);
        var glyphs=font.GlyphsById.Values.OrderBy(static g=>g.GlyphId).ToArray();I(ms,glyphs.Length);foreach(var g in glyphs){I(ms,g.GlyphId);I(ms,g.CodePoint);F(ms,g.AdvanceEm);F(ms,g.BearingEm.X);F(ms,g.BearingEm.Y);F(ms,g.SizeEm.X);F(ms,g.SizeEm.Y);I(ms,g.BitmapWidth);I(ms,g.BitmapHeight);I(ms,(int)g.DistanceFieldKind);ms.Write(g.DistanceField.Span);}
        var kern=font.EnumerateKerningPairs().ToArray();I(ms,kern.Length);foreach(var k in kern){I(ms,k.LeftCodePoint);I(ms,k.RightCodePoint);F(ms,k.AdjustmentEm);}
        var joining=font.ShapingData.EnumerateJoiningRules().ToArray();I(ms,joining.Length);foreach(var x in joining){I(ms,x.BaseGlyphId);I(ms,x.IsolatedGlyphId);I(ms,x.InitialGlyphId);I(ms,x.MedialGlyphId);I(ms,x.FinalGlyphId);}
        var lig=font.ShapingData.EnumerateLigatureRules().ToArray();I(ms,lig.Length);foreach(var x in lig){I(ms,x.ComponentCount);foreach(var c in x.Components)I(ms,c);I(ms,x.ReplacementGlyphId);WriteString(ms,x.Feature);}
        var pairs=font.ShapingData.EnumeratePairRules().ToArray();I(ms,pairs.Length);foreach(var x in pairs){I(ms,x.LeftGlyphId);I(ms,x.RightGlyphId);F(ms,x.AdvanceAdjustmentEm);F(ms,x.XOffsetEm);F(ms,x.YOffsetEm);}
        var mappings=font.EnumerateUnicodeMappings().ToArray();I(ms,mappings.Length);foreach(var x in mappings){I(ms,x.CodePoint);I(ms,x.GlyphId);}return ms.ToArray();
    }
    private static void I(Stream s,int v){Span<byte>b=stackalloc byte[4];BinaryPrimitives.WriteInt32LittleEndian(b,v);s.Write(b);}private static void F(Stream s,float v)=>I(s,BitConverter.SingleToInt32Bits(v));private static void WriteString(Stream s,string v){var b=Encoding.UTF8.GetBytes(v);I(s,b.Length);s.Write(b);}
}
