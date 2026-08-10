using Avalonia2D.Scene.World;
using Avalonia2D.Engine;
using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Text;

namespace Avalonia2D.Tests;

public sealed class Stage95ProductionTextVectorClippingTests
{
    [Fact]
    public void ShaperUsesGlyphIdsLigaturesAndPairPositioning()
    {
        var sdf = new byte[] { 128 };
        var glyphs = new[]
        {
            new FontGlyph2D(1, 'f', .55f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf),
            new FontGlyph2D(2, 'i', .35f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf),
            new FontGlyph2D(3, -1, .72f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf),
            new FontGlyph2D(4, 'A', .70f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf),
            new FontGlyph2D(5, 'V', .70f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf),
            new FontGlyph2D(6, 0xfffd, .60f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf)
        };
        var shaping = new OpenTypeShapingData2D(
            ligatures: [new FontLigatureSubstitution2D([1, 2], 3, "liga")],
            pairs: [new FontPairPositioning2D(4, 5, -.12f, .03f, 0f)]);
        var font = new FontAsset2D("Stage95", .8f, -.2f, .1f, glyphs, shapingData: shaping);

        var ligature = OpenTypeTextShaper2D.Default.Shape(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("fi", font, ColorRgba2D.White)],
            FontSize = 10f
        });
        Assert.Single(ligature.Glyphs);
        Assert.Equal(3, ligature.Glyphs[0].Glyph.GlyphId);

        var pair = OpenTypeTextShaper2D.Default.Shape(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("AV", font, ColorRgba2D.White)],
            FontSize = 10f
        });
        Assert.Equal(2, pair.Glyphs.Length);
        Assert.Equal(5.8f, pair.Glyphs[0].Advance, 3);
        Assert.Equal(.3f, pair.Glyphs[1].Offset.X, 3);
    }

    [Fact]
    public void MsdfGlyphUsesThreeChannelsAndGpuLayoutAcceptsIt()
    {
        var msdf = new FontGlyph2D(17, 'M', .8f, Vector2.Zero, Vector2.One, 2, 2, GlyphDistanceFieldKind2D.Msdf,
        [
            0, 127, 255, 20, 128, 240,
            30, 140, 230, 40, 150, 220
        ]);
        Assert.Equal(3, msdf.DistanceFieldChannels);
        Assert.Equal(12, msdf.DistanceField.Length);
    }

    [Fact]
    public void VectorFillSupportsCurvesHolesAndCoverageFringe()
    {
        var path = new VectorPath2D()
            .MoveTo(new Vector2(-50, -40))
            .CubicTo(new Vector2(40, -75), new Vector2(75, -25), new Vector2(50, 40), .15f)
            .LineTo(new Vector2(-50, 40))
            .Close()
            .MoveTo(new Vector2(-12, -12))
            .LineTo(new Vector2(12, -12))
            .LineTo(new Vector2(12, 12))
            .LineTo(new Vector2(-12, 12))
            .Close();

        var mesh = VectorPathTessellator2D.Fill(path, VectorFillRule2D.EvenOdd, .2f, antialiasFringe: 1.25f);
        mesh.Validate();
        Assert.True(mesh.TriangleCount > 4);
        Assert.NotNull(mesh.Coverage);
        Assert.Contains(mesh.Coverage!, value => value == 0f);
        Assert.Contains(mesh.Coverage!, value => value == 1f);
    }

    [Fact]
    public void VectorStrokeBuildsCoverageFringeForDashesAndRoundCaps()
    {
        var path = new VectorPath2D().MoveTo(Vector2.Zero).LineTo(new Vector2(100f, 0f));
        var mesh = VectorPathTessellator2D.Stroke(path, new VectorStrokeStyle2D
        {
            Width = 10f,
            Cap = VectorLineCap2D.Round,
            Join = VectorLineJoin2D.Round,
            Dashes = [30f, 10f],
            AntialiasFringe = 2f
        });
        mesh.Validate();
        Assert.NotNull(mesh.Coverage);
        Assert.Contains(mesh.Coverage!, static value => value == 0f);
        Assert.Contains(mesh.Coverage!, static value => value == 1f);
        Assert.True(mesh.Triangles.Min(static point => point.X) < -5.5f);
    }

    [Fact]
    public void VectorStrokeJoinUsesOutsideOfTurn()
    {
        var path = new VectorPath2D()
            .MoveTo(Vector2.Zero)
            .LineTo(new Vector2(10f, 0f))
            .LineTo(new Vector2(10f, 10f));
        var mesh = VectorPathTessellator2D.Stroke(path, new VectorStrokeStyle2D
        {
            Width = 2f,
            Join = VectorLineJoin2D.Miter,
            MiterLimit = 4f,
            AntialiasFringe = 1f
        });

        mesh.Validate();
        Assert.Contains(mesh.Triangles, static point => point.X > 10.9f && point.Y < -0.9f);
        Assert.Contains(mesh.Triangles, static point => point.X > 11.5f && point.Y < -1.5f);
    }

    [Fact]
    public void StencilCanvasRequiresExplicitDepth24Stencil8Target()
    {
        Assert.Throws<ArgumentException>(() => new RenderCanvasTarget2D(stencilReference: 1));

        using var resources = new RhiResourceRegistry2D();
        var color = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.RenderTarget));
        var depth = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Depth24Stencil8, RhiTextureUsage2D.RenderTarget));
        var target = resources.CreateRenderTarget(new RhiRenderTargetDescriptor2D(color, depth));
        var canvas = new RenderCanvasTarget2D(target, stencilReference: 3);
        Assert.True(canvas.UsesStencil);
        Assert.Equal(3u, canvas.StencilReference);
    }

    [Fact]
    public void VectorMeshesParticipateInHighLevelEntityPublication()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.CreateEntity("vector");
        var mesh = new VectorPathMesh2D([new Vector2(0, 0), new Vector2(10, 0), new Vector2(0, 10)]);
        var component = entity.AddVector(new VectorMeshDescriptor2D
        {
            Mesh = mesh,
            Layer = 7,
            Paint = VectorPaint2D.Solid(ColorRgba2D.White)
        });

        var result = engine.Step(1d / 60d);
        Assert.True(result.VectorsPublished);
        Assert.True(component.IsAlive);
        var published = engine.Advanced.Vectors.CaptureSnapshot();
        Assert.Single(published.Meshes.ToArray());
        Assert.Equal(entity.Node, published.Span[0].Descriptor.Node);
        Assert.Equal(7, published.Span[0].Descriptor.Layer);
    }
    [Fact]
    public void ArabicJoiningSkipsTransparentMarksAndHonorsZwnjBarrier()
    {
        var sdf = new byte[] { 128 };
        var glyphs = new[]
        {
            new FontGlyph2D(1, 0x0628, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf), // beh base/isolated
            new FontGlyph2D(2, -1, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf), // initial
            new FontGlyph2D(3, -1, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf), // medial
            new FontGlyph2D(4, -1, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf), // final
            new FontGlyph2D(5, 0x0651, 0f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf), // shadda
            new FontGlyph2D(6, 0xfffd, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, sdf)
        };
        var shaping = new OpenTypeShapingData2D(joining:
        [
            new FontJoiningSubstitution2D(1, 1, 2, 3, 4)
        ]);
        var font = new FontAsset2D("Arabic-stage95", .8f, -.2f, .1f, glyphs, shapingData: shaping);

        var transparentMark = OpenTypeTextShaper2D.Default.Shape(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("ب\u0651ب", font, ColorRgba2D.White)],
            FontSize = 10f
        });
        var joined = transparentMark.Glyphs.Where(static glyph => glyph.SourceRune.Value == 0x0628).Select(static glyph => glyph.Glyph.GlyphId).Order().ToArray();
        Assert.Equal(new[] { 2, 4 }, joined);

        var zwnj = OpenTypeTextShaper2D.Default.Shape(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("ب\u200Cب", font, ColorRgba2D.White)],
            FontSize = 10f
        });
        Assert.All(zwnj.Glyphs.Where(static glyph => glyph.SourceRune.Value == 0x0628), static glyph => Assert.Equal(1, glyph.Glyph.GlyphId));

        var zwjDescriptor = new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("ب\u200Dب", font, ColorRgba2D.White)],
            FontSize = 10f
        };
        var zwj = OpenTypeTextShaper2D.Default.Shape(zwjDescriptor);
        Assert.Equal(new[] { 2, 4 }, zwj.Glyphs.Where(static glyph => glyph.SourceRune.Value == 0x0628).Select(static glyph => glyph.Glyph.GlyphId).Order().ToArray());
        Assert.Equal(2, TextLayoutEngine2D.Layout(zwjDescriptor).Glyphs.Length);
    }

}
