using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Clipping;
using Avalonia2D.Render2D.Lighting;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Text;

namespace Avalonia2D.Tests;

public sealed class Stage68TextAnimationGpuEffectsTests
{
    [Fact]
    public void TextLayoutAppliesKerningFallbackAndCharacterWrapping()
    {
        var sdf = new byte[] { 128 };
        var primary = new FontAsset2D(
            "Primary", 0.8f, -0.2f, 0.1f,
            [
                new FontGlyph2D('A', 0.6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D(0xfffd, 0.6f, Vector2.Zero, Vector2.One, 1, 1, sdf)
            ],
            [new FontKerningPair2D('A', 'A', -0.1f)]);
        var fallback = new FontAsset2D(
            "Fallback", 0.8f, -0.2f, 0.1f,
            [new FontGlyph2D('B', 0.6f, Vector2.Zero, Vector2.One, 1, 1, sdf)]);
        var descriptor = new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("AAB", primary, ColorRgba2D.White)],
            FontSize = 10f,
            MaximumWidth = 11.5f,
            WrapMode = TextWrapMode2D.Character
        };

        var result = TextLayoutEngine2D.Layout(descriptor, [fallback]);

        Assert.Equal(3, result.Glyphs.Length);
        Assert.Equal(2, result.LineCount);
        Assert.Equal(5f, result.Glyphs[1].Position.X, 3);
        Assert.Same(fallback, result.Glyphs[2].Font);
        Assert.Equal(1, result.Glyphs[2].LineIndex);
    }

    [Fact]
    public void VectorTessellationAndClipStackRemainGpuPreprocessingContracts()
    {
        var path = new VectorPath2D()
            .MoveTo(new Vector2(0, 0))
            .LineTo(new Vector2(4, 0))
            .LineTo(new Vector2(4, 4))
            .LineTo(new Vector2(2, 2))
            .LineTo(new Vector2(0, 4))
            .Close();
        var fill = VectorPathTessellator2D.Fill(path);
        var stroke = VectorPathTessellator2D.Stroke(path, 0.5f);
        Assert.Equal(3, fill.TriangleCount);
        Assert.True(stroke.TriangleCount >= 5 * 2);

        var clips = new ClipStack2D();
        Assert.Equal(new RhiScissorRect2D(0, 0, 100, 100), clips.PushScissor(new RhiScissorRect2D(0, 0, 100, 100)));
        Assert.Equal(new RhiScissorRect2D(50, 25, 50, 50), clips.PushScissor(new RhiScissorRect2D(50, 25, 80, 50)));
        Assert.Equal(1, clips.PushStencil());
        Assert.Equal(2, clips.PushStencil());
        Assert.Equal(2, clips.PopStencil());
        Assert.True(ClipStack2D.CreateContentStencilState().StencilEnabled);
    }

    [Fact]
    public void AnimationLoopEventsAndSpriteSheetTracksAreDeterministic()
    {
        var target = new RecordingAnimationTarget();
        var clip = new AnimationClip2D(
            "loop", 1f,
            [new AnimationTrack2D(AnimationProperty2D.UserProperty0,
                [
                    new AnimationKeyframe2D(0f, AnimationValue2D.Float(0f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(1f, AnimationValue2D.Float(10f))
                ])],
            loop: true,
            events: [new AnimationEvent2D(0.25f, "tick")]);
        var player = new AnimationPlayer2D(target);
        var events = 0;
        player.EventReached += (_, e) => { if (e.Name == "tick") events++; };
        player.Play(clip);
        player.Update(2.4f);

        Assert.Equal(3, events);
        Assert.Equal(0.4f, player.Time, 3);
        Assert.Equal(AnimationProperty2D.UserProperty0, target.LastProperty);
        Assert.InRange(target.LastValue.AsFloat(), 3.4f, 3.6f); // smoothstep(0.4) * 10

        var sheet = SpriteSheetAnimation2D.Create("sheet", 4, 2, [0, 5], 10f);
        Assert.Equal(AnimationProperty2D.UvRect, sheet.Tracks[0].Property);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.5f, 1f), sheet.Tracks[0].Sample(0.1f).AsVector4());
    }

    [Fact]
    public void TransformFeedbackEncoderRecordsGpuCaptureAndRejectsReadWriteOverlap()
    {
        using var resources = new RhiResourceRegistry2D();
        var vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Vertex,
            "#version 300 es\nlayout(location=0) in vec4 aState; out vec4 vState; void main(){vState=aState;gl_Position=vec4(0.0);}"));
        var fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Fragment,
            "#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(0.0);}"));
        var pipeline = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            vertexShader,
            fragmentShader,
            [new RhiVertexBufferLayout2D(0, 16, RhiVertexStepMode2D.Vertex,
                [new RhiVertexAttribute2D("aState", 0, RhiVertexFormat2D.Float4, 0)])],
            topology: RhiPrimitiveTopology2D.PointList,
            label: "tf-test",
            transformFeedbackVaryings: ["vState"]));
        var source = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination));
        var destination = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.TransformFeedback | RhiBufferUsage2D.Vertex));
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D()))
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, source, 0, 64);
            pass.SetTransformFeedbackBuffer(destination, 0, 64);
            pass.BeginTransformFeedback();
            pass.Draw(4);
            pass.EndTransformFeedback();
        }
        var commands = encoder.Finish();
        Assert.Contains(commands.Commands.ToArray(), command => command.Kind == RhiCommandKind2D.SetTransformFeedbackBuffer);
        Assert.Contains(commands.Commands.ToArray(), command => command.Kind == RhiCommandKind2D.BeginTransformFeedback);
        Assert.Contains(commands.Commands.ToArray(), command => command.Kind == RhiCommandKind2D.EndTransformFeedback);

        encoder.Reset();
        using var overlappingPass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        overlappingPass.SetPipeline(pipeline);
        overlappingPass.SetVertexBuffer(0, destination, 0, 64);
        overlappingPass.SetTransformFeedbackBuffer(destination, 16, 32);
        var overlapRejected = false;
        try { overlappingPass.BeginTransformFeedback(); }
        catch (InvalidOperationException) { overlapRejected = true; }
        Assert.True(overlapRejected);
    }

    [Fact]
    public void LightPublicationKeepsAmbientAndLightsAtomicUntilPublish()
    {
        var lights = new LightStore2D();
        lights.AmbientColor = new ColorRgba2D(0.1f, 0.2f, 0.3f, 1f);
        lights.AmbientIntensity = 0.5f;
        lights.Create(new PointLight2D { Position = new Vector2(4, 8), Radius = 32f, Intensity = 2f });
        Assert.True(lights.PublishChanges());
        var first = lights.CapturePublication();

        lights.AmbientColor = new ColorRgba2D(0.8f, 0.7f, 0.6f, 1f);
        lights.Create(new PointLight2D { Position = new Vector2(20, 10), Radius = 64f });
        var stillFirst = lights.CapturePublication();
        Assert.Same(first, stillFirst);
        Assert.Equal(1, stillFirst.Lights.Length);
        Assert.Equal(0.1f, stillFirst.AmbientColor.R, 3);

        Assert.True(lights.PublishChanges());
        var second = lights.CapturePublication();
        Assert.NotSame(first, second);
        Assert.Equal(2, second.Lights.Length);
        Assert.Equal(0.8f, second.AmbientColor.R, 3);
        Assert.True(second.Version > first.Version);
    }

    private sealed class RecordingAnimationTarget : IAnimationTarget2D
    {
        public AnimationProperty2D LastProperty { get; private set; }
        public AnimationValue2D LastValue { get; private set; }
        public void Apply(AnimationProperty2D property, in AnimationValue2D value)
        {
            LastProperty = property;
            LastValue = value;
        }
    }
}
