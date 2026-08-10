using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Particles;
using Avalonia2D.Render2D.Lighting;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Tests;

public sealed class Stage98GpuEffectsRenderGraphTests
{
    [Fact]
    public void TransientRenderGraphTexturesAliasOnlyAcrossDisjointLifetimes()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var descriptor = RenderGraphTextureDescriptor2D.Fixed(256, 256, label: "aliasable");
        var first = builder.CreateTexture(descriptor);
        var second = builder.CreateTexture(descriptor);
        var writeFirst = builder.AddPass("write-first", p => p.SetColorTarget(first), static context =>
        {
            using var pass = context.BeginRenderPass();
        });
        var consumeFirst = builder.AddPass("consume-first", p => { p.Read(first); p.SetPresentationTarget(); p.DependsOn(writeFirst); }, context =>
        {
            _ = context.GetTextureSize(first);
            using var pass = context.BeginRenderPass();
        });
        builder.AddPass("write-second", p => { p.SetColorTarget(second); p.DependsOn(consumeFirst); }, static context =>
        {
            using var pass = context.BeginRenderPass();
        });

        using var graph = builder.Compile(resources);
        Assert.Equal(2, graph.ResourceStatistics.LogicalTextures);
        Assert.Equal(1, graph.ResourceStatistics.PhysicalTextures);
        Assert.Equal(1, graph.ResourceStatistics.AliasedTextures);
    }

    [Fact]
    public void PersistentRenderGraphTexturesNeverAlias()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var descriptor = RenderGraphTextureDescriptor2D.Fixed(128, 128, lifetime: RenderGraphResourceLifetime2D.Persistent);
        var first = builder.CreateTexture(descriptor);
        var second = builder.CreateTexture(descriptor);
        var firstPass = builder.AddPass("persistent-a", p => p.SetColorTarget(first), static context => { using var pass = context.BeginRenderPass(); });
        builder.AddPass("persistent-b", p => { p.SetColorTarget(second); p.DependsOn(firstPass); }, static context => { using var pass = context.BeginRenderPass(); });
        using var graph = builder.Compile(resources);
        Assert.Equal(2, graph.ResourceStatistics.PhysicalTextures);
        Assert.Equal(0, graph.ResourceStatistics.AliasedTextures);
    }

    [Fact]
    public void MsaaResolveRecordsDedicatedHardwareResolveCommand()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var msaa = builder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(
            320, 180,
            RhiTextureFormat2D.Rgba8Unorm,
            RhiTextureUsage2D.RenderTarget,
            "msaa-color",
            sampleCount: 4));
        var resolved = builder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(
            320, 180,
            RhiTextureFormat2D.Rgba8Unorm,
            RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled,
            "resolved"));
        builder.AddPass("draw-msaa", p => p.SetColorTarget(msaa), static context => { using var pass = context.BeginRenderPass(); });
        builder.AddResolvePass("resolve", msaa, resolved);
        builder.AddPass("present", p => { p.Read(resolved); p.SetPresentationTarget(); }, context =>
        {
            _ = context.GetTexture(resolved);
            using var pass = context.BeginRenderPass();
        });

        using var graph = builder.Compile(resources);
        var encoder = new RhiCommandEncoder2D(resources);
        graph.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();
        Assert.Contains(commands.Commands.ToArray(), command => command.Kind == RhiCommandKind2D.ResolveTexture);
        Assert.Equal(1, graph.ResourceStatistics.ResolvePasses);
        Assert.Throws<NotSupportedException>(() => new RhiTextureDescriptor2D(
            64, 64, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled, sampleCount: 4));
    }

    [Fact]
    public void LightingRetainsWorldLightsAndSubmitsOneGpuCulledInstancedVolumeDraw()
    {
        using var resources = new RhiResourceRegistry2D();
        var lights = new LightStore2D();
        lights.Create(new PointLight2D { Position = Vector2.Zero, Radius = 48f, Intensity = 2f });
        lights.Create(new PointLight2D { Position = new Vector2(50f, 0f), Radius = 32f });
        lights.Create(new PointLight2D { Position = new Vector2(10_000f, 10_000f), Radius = 16f });
        Assert.True(lights.PublishChanges());
        using var compositor = new LightingCompositor2D(resources, lights);
        const RhiTextureUsage2D usage = RhiTextureUsage2D.Sampled | RhiTextureUsage2D.RenderTarget;
        var albedo = resources.CreateTexture(new RhiTextureDescriptor2D(320, 180, RhiTextureFormat2D.Rgba8Unorm, usage, label: "albedo"));
        var normal = resources.CreateTexture(new RhiTextureDescriptor2D(320, 180, RhiTextureFormat2D.Rgba8Unorm, usage, label: "normal"));
        var occlusion = resources.CreateTexture(new RhiTextureDescriptor2D(320, 180, RhiTextureFormat2D.Rgba8Unorm, usage, label: "occlusion"));
        var emissive = resources.CreateTexture(new RhiTextureDescriptor2D(320, 180, RhiTextureFormat2D.Rgba8Unorm, usage, label: "emissive"));
        var shadow = resources.CreateTexture(new RhiTextureDescriptor2D(320, 180, RhiTextureFormat2D.R8Unorm, usage, label: "shadow"));
        var camera = new Camera2D { VirtualResolution = new Vector2(320f, 180f) };
        var view = camera.CreateView(new Vector2(320f, 180f));
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black)))
        {
            pass.SetViewport(new RhiViewport2D(0, 0, 320, 180));
            var inputs = new LightingSurfaceInputs2D(albedo, normal, occlusion, emissive, shadow);
            compositor.Record(pass, new RhiFrameContext2D(320, 180, 1, 1, 1, ColorRgba2D.Black), view, 320, 180, inputs, RhiTextureFormat2D.Rgba8Unorm);
        }
        var commands = encoder.Finish();
        Assert.Equal(3, compositor.Statistics.PublishedLights);
        Assert.Equal(3, compositor.Statistics.SubmittedLightSlots);
        Assert.True(compositor.Statistics.GpuVisibilityCulling);
        Assert.True(compositor.Statistics.ShadowMaskSampling);
        Assert.Equal(2, compositor.Statistics.DrawCalls);
        Assert.Equal(2, commands.DrawCallCount);
    }

    [Fact]
    public void GpuParticlesUseGpuMutableStateAndPreserveBackloggedSimulationTime()
    {
        using var scene = new Scene2D();
        using var resources = new RhiResourceRegistry2D();
        using var particles = new GpuParticleSystem2D(scene, resources, particleCapacity: 32)
        {
            MaximumSimulationStepSeconds = 0.01f,
            MaximumSimulationSubsteps = 2
        };
        particles.AdvanceSimulation(0.1);
        var encoder = new RhiCommandEncoder2D(resources);
        particles.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(2, particles.Statistics.SimulationSubsteps);
        Assert.InRange(particles.Statistics.SimulatedSeconds, 0.019, 0.021);
        Assert.InRange(particles.Statistics.PendingSeconds, 0.079, 0.081);
        Assert.Contains(commands.Commands.ToArray(), command => command.Kind == RhiCommandKind2D.BeginTransformFeedback);
        var registry = resources.CaptureStatistics();
        Assert.Equal(2, registry.GpuMutableResources);
        Assert.True(registry.LogicalGpuBytes >= 32L * 48L * 2L);
    }

    [Fact]
    public void AnimationMixerCombinesOverrideAdditiveMasksAndEvents()
    {
        var target = new RecordingTarget();
        var mixer = new AnimationMixer2D(target);
        var baseLayer = mixer.AddLayer();
        var additiveLayer = mixer.AddLayer(0.5f, AnimationBlendMode2D.Additive, [AnimationProperty2D.UserProperty0]);
        var baseClip = Clip("base", 0f, 10f, "base-event");
        var additive = Clip("add", 2f, 6f, "add-event");
        var events = new List<string>();
        mixer.EventReached += (object? _, in AnimationMixerEvent2D e) => events.Add(e.Name);
        mixer.Play(baseLayer, baseClip);
        mixer.Play(additiveLayer, additive);
        mixer.Update(0.5f);

        Assert.Equal(AnimationProperty2D.UserProperty0, target.LastProperty);
        Assert.InRange(target.LastValue.AsFloat(), 5.9f, 6.1f); // base 5 + (4-2)*0.5
        Assert.Contains("base-event", events);
        Assert.Contains("add-event", events);
    }

    [Fact]
    public void AnimationControllerUsesTypedTriggerAndCrossFadeTransition()
    {
        var target = new RecordingTarget();
        var controller = new AnimationController2D(target);
        var layer = controller.AddLayer();
        controller.AddState(layer, "idle", Clip("idle", 0f, 0f), initial: true);
        controller.AddState(layer, "attack", Clip("attack", 10f, 20f));
        controller.DefineTrigger("attack");
        controller.AddTransition(new AnimationControllerTransition2D(
            "idle", "attack", "attack", AnimationControllerCondition2D.Triggered,
            ExitTimeNormalized: 0f, CrossFadeSeconds: 0.2f, Layer: layer));
        controller.SetTrigger("attack");
        controller.Update(0.1f);
        var duringFade = target.LastValue.AsFloat();
        controller.Update(0.2f);

        Assert.InRange(duringFade, 4.9f, 6.1f);
        Assert.True(target.LastValue.AsFloat() >= 10f);
        Assert.Throws<InvalidOperationException>(() => controller.SetBoolean("attack", true));
    }

    [Fact]
    public void AnimationControllerRejectsInvalidLayerBeforeMutatingStateTables()
    {
        var target = new RecordingTarget();
        var controller = new AnimationController2D(target);
        var clip = Clip("idle", 0f, 1f);

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.AddState(0, "idle", clip, initial: true));
        Assert.Throws<ArgumentOutOfRangeException>(() => controller.AddTransition(new AnimationControllerTransition2D(
            "idle", "idle", "go", AnimationControllerCondition2D.True, Layer: 0)));

        var layer = controller.AddLayer();
        controller.AddState(layer, "idle", clip, initial: true);
        controller.DefineBoolean("go");
        controller.AddTransition(new AnimationControllerTransition2D(
            "idle", "idle", "go", AnimationControllerCondition2D.True, Layer: layer));
    }

    private static AnimationClip2D Clip(string name, float start, float end, string? eventName = null)
        => new(
            name,
            1f,
            [new AnimationTrack2D(AnimationProperty2D.UserProperty0,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(start)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(end))
            ])],
            loop: false,
            events: eventName is null ? null : [new AnimationEvent2D(0.25f, eventName)]);

    private sealed class RecordingTarget : IAnimationTarget2D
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
