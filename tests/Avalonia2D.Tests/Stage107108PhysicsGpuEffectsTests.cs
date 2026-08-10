using System.Numerics;
using Avalonia2D.Core.Hosting;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Materials;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Lighting;
using Avalonia2D.Render2D.Particles;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage107108PhysicsGpuEffectsTests
{
    [Fact]
    public void BoxContactPublishesTwoStableFeaturePointsAndRetainsPairTopology()
    {
        using var world = new World2D();
        var groundNode = world.CreateNode("ground", transform: new Transform2D(new Vector2(0f, 10f))).Handle;
        var boxNode = world.CreateNode("box", transform: new Transform2D(new Vector2(0f, 4f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = Vector2.Zero,
            VelocityIterations = 8,
            PositionIterations = 4,
            WarmStarting = true,
            BroadPhaseFatMargin = 8f
        });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(groundNode, new Vector2(100f, 10f)));
        physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(boxNode, new Vector2(10f, 10f), 1f) with { AllowSleep = false });

        PhysicsContact2D began = default;
        PhysicsContact2D persisted = default;
        physics.ContactChanged += (_, e) =>
        {
            if (e.Phase == PhysicsContactPhase2D.Began) began = e.Contact;
            if (e.Phase == PhysicsContactPhase2D.Persisted) persisted = e.Contact;
        };

        var first = physics.Step(1f / 120f);
        var second = physics.Step(1f / 120f);

        Assert.Equal(2, began.PointCount);
        Assert.Equal(2, persisted.PointCount);
        Assert.NotEqual(began.Point0.FeatureId, began.Point1.FeatureId);
        Assert.Equal(new[] { began.Point0.FeatureId, began.Point1.FeatureId }.OrderBy(static x => x), new[] { persisted.Point0.FeatureId, persisted.Point1.FeatureId }.OrderBy(static x => x));
        Assert.Equal(first.PairTopologyRevision, second.PairTopologyRevision);
        Assert.True(second.ContactPoints >= 2);
        Assert.True(second.WarmStartedContacts > 0);
    }

    [Fact]
    public void SleepingBodiesShareOneIslandThroughDistanceJoint()
    {
        using var world = new World2D();
        var aNode = world.CreateNode("a", transform: new Transform2D(new Vector2(-5f, 0f))).Handle;
        var bNode = world.CreateNode("b", transform: new Transform2D(new Vector2(5f, 0f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = Vector2.Zero,
            SleepSeconds = 0.03f,
            SleepLinearThreshold = 0.1f,
            SleepAngularThreshold = 0.1f
        });
        var a = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(aNode, new Vector2(2f), 1f));
        var b = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(bNode, new Vector2(2f), 1f));
        physics.CreateJoint(PhysicsJointDescriptor2D.Distance(a, b, Vector2.Zero, Vector2.Zero, 10f));

        PhysicsStepStatistics2D stats = default;
        for (var i = 0; i < 20; i++) stats = physics.Step(0.01f);

        Assert.Equal(1, stats.IslandCount);
        Assert.Equal(2, stats.SleepingDynamicBodies);
        Assert.Equal(0, stats.AwakeDynamicBodies);
    }

    [Fact]
    public void RotationalContinuousBodyFindsToiWithoutTranslation()
    {
        using var world = new World2D();
        var rotorNode = world.CreateNode("rotor", transform: new Transform2D(Vector2.Zero, MathF.PI * .5f)).Handle;
        var blockerNode = world.CreateNode("blocker", transform: new Transform2D(new Vector2(4f, 0f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = Vector2.Zero,
            MaxTranslationPerStep = 1000f,
            CcdIterations = 16,
            CcdSweepSamples = 32,
            VelocityIterations = 8,
            PositionIterations = 4
        });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticCircle(blockerNode, .6f));
        physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(rotorNode, new Vector2(10f, .5f), 1f) with
        {
            AngularVelocity = -MathF.PI * 30f,
            GravityScale = 0f,
            Continuous = true,
            AllowSleep = false
        });

        var stats = physics.Step(1f / 60f);
        Assert.True(stats.ToiEvents > 0);
        Assert.True(float.IsFinite(world.GetTransform(rotorNode).Rotation));
    }

    [Fact]
    public void GpuAnimationUsesTextureArrayAndOnlyPatchesChangedPlaybackState()
    {
        var clip = new AnimationClip2D("pulse", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(0f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ]);
        var asset = GpuAnimationTextureCompiler2D.Compile([clip], 30);
        Assert.Equal(1, asset.Layers);
        Assert.Equal(1, asset.Height);
        Assert.Equal(31, asset.Width);

        using var resources = new RhiResourceRegistry2D();
        using var texture = new GpuAnimationTexture2D(resources, asset);
        var descriptor = resources.GetDescriptor<RhiTextureDescriptor2D>(texture.Texture);
        Assert.Equal(RhiTextureDimension2D.Texture2DArray, descriptor.Dimension);
        Assert.Equal(1, descriptor.ArrayLayers);

        using var states = new GpuAnimationStateBuffer2D(resources, 8);
        var state = GpuAnimationInstanceState2D.Create(3f, 1f, 0, loop: true);
        Assert.True(states.SetState(3, state));
        Assert.False(states.SetState(3, state));
        Assert.Equal(1, states.PatchedStates);
        Assert.Contains("sampler2DArray", GpuAnimationTexture2D.GlslPlaybackFunction);
    }

    [Fact]
    public void MaterialPipelineCanDeclareTransformFeedbackForCustomGpuEffects()
    {
        using var resources = new RhiResourceRegistry2D();
        var shaders = new ShaderAsset2D(
            "#version 300 es\nprecision highp float;out vec4 vState;void main(){vState=vec4(1.0);gl_Position=vec4(0.0);}",
            "#version 300 es\nprecision highp float;out vec4 c;void main(){c=vec4(0.0);}",
            "tf-material");
        using var material = new Material2D(resources, new MaterialPipelineAsset2D(
            shaders,
            Array.Empty<RhiVertexBufferLayout2D>(),
            label: "tf-material",
            transformFeedbackVaryings: ["vState"]));
        var descriptor = resources.GetDescriptor<RhiRenderPipelineDescriptor2D>(material.Pipeline);
        Assert.True(descriptor.UsesTransformFeedback);
        Assert.Equal("vState", Assert.Single(descriptor.TransformFeedbackVaryings));
    }

    [Fact]
    public void GpuParticlesSimulateAndRenderInsideExactlyOnePhysicalPass()
    {
        using var scene = new Scene2D();
        using var resources = new RhiResourceRegistry2D();
        using var particles = new GpuParticleSystem2D(scene, resources, 64);
        particles.AdvanceSimulation(1d / 60d);
        var encoder = new RhiCommandEncoder2D(resources);
        particles.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1d / 60d, 1d / 60d, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(1, particles.Statistics.PhysicalPasses);
        Assert.True(particles.Statistics.GpuVisibilityCulling);
        Assert.Equal(1, commands.Commands.ToArray().Count(c => c.Kind == RhiCommandKind2D.BeginRenderPass));
        Assert.Contains(commands.Commands.ToArray(), c => c.Kind == RhiCommandKind2D.BeginTransformFeedback);
    }

    [Fact]
    public void LightingPatchesOneRetainedSlotAndRequiresShadowMask()
    {
        using var resources = new RhiResourceRegistry2D();
        var lights = new LightStore2D();
        var first = lights.Create(new PointLight2D { Position = Vector2.Zero, Radius = 32f });
        lights.Create(new PointLight2D { Position = new Vector2(40f, 0f), Radius = 32f });
        lights.PublishChanges();
        using var compositor = new LightingCompositor2D(resources, lights);
        const RhiTextureUsage2D usage = RhiTextureUsage2D.Sampled | RhiTextureUsage2D.RenderTarget;
        var albedo = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage));
        var normal = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage));
        var occlusion = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.R8Unorm, usage));
        var emissive = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage));
        var shadow = resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.R8Unorm, usage));
        var inputs = new LightingSurfaceInputs2D(albedo, normal, occlusion, emissive, shadow);
        var camera = new Camera2D { VirtualResolution = new Vector2(64f) };
        var view = camera.CreateView(new Vector2(64f));

        RecordLighting(compositor, resources, view, inputs, 1);
        lights.Update(first, new PointLight2D { Position = new Vector2(2f, 0f), Radius = 32f, Intensity = 2f });
        lights.PublishChanges();
        RecordLighting(compositor, resources, view, inputs, 2);

        Assert.Equal(1, compositor.Statistics.PatchedLights);
        Assert.Equal(2, compositor.Statistics.SubmittedLightSlots);
        Assert.True(compositor.Statistics.GpuVisibilityCulling);
        Assert.True(compositor.Statistics.ShadowMaskSampling);

        var invalidInputs = inputs with { ShadowMask = default };
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black));
        Assert.Throws<InvalidOperationException>(() => compositor.Record(pass, new RhiFrameContext2D(64, 64, 3, 0, 0, ColorRgba2D.Black), view, 64, 64, invalidInputs, RhiTextureFormat2D.Rgba8Unorm));
    }

    [Fact]
    public void BrowserThreadCapabilitiesRequireAllThreeSignals()
    {
        Assert.False(new BrowserSimulationThreadCapabilities2D(true, true, false).IsSupported);
        Assert.True(new BrowserSimulationThreadCapabilities2D(true, true, true).IsSupported);
    }

    private static void RecordLighting(
        LightingCompositor2D compositor,
        RhiResourceRegistry2D resources,
        CameraView2D view,
        LightingSurfaceInputs2D inputs,
        long frameNumber)
    {
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black)))
        {
            pass.SetViewport(new RhiViewport2D(0, 0, 64, 64));
            compositor.Record(pass, new RhiFrameContext2D(64, 64, frameNumber, 1d / 60d, 1d / 60d, ColorRgba2D.Black), view, 64, 64, inputs, RhiTextureFormat2D.Rgba8Unorm);
        }
        _ = encoder.Finish();
    }
}
