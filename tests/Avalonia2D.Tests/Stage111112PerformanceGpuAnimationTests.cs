using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Engine.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;

namespace Avalonia2D.Tests;

public sealed class Stage111112PerformanceGpuAnimationTests
{
    private static AnimationClip2D CreateVisualClip(string name = "gpu-visual")
        => new(name, 2f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(new Vector2(-20f, 0f)), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(1f, AnimationValue2D.Vector2(new Vector2(20f, 0f)), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(2f, AnimationValue2D.Vector2(new Vector2(-20f, 0f)), AnimationInterpolation2D.SmoothStep)
            ]),
            new AnimationTrack2D(AnimationProperty2D.Rotation,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(-.25f)),
                new AnimationKeyframe2D(2f, AnimationValue2D.Float(.25f))
            ]),
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.5f)),
                new AnimationKeyframe2D(2f, AnimationValue2D.Float(1f))
            ])
        ], loop: true);

    [Fact]
    public void VisualAnimationPlaybackDoesNotMutateSpriteStorePerFrame()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(16f) });
        var clip = CreateVisualClip();

        store.VisualAnimations.Attach(sprite, clip, play: true, startTime: .25f);
        Assert.True(store.PublishSnapshot());
        var changeVersion = store.ChangeVersion;
        var publicationVersion = store.Statistics.PublicationVersion;

        // Time advances from the registry's monotonic clock. There is intentionally no Update(delta) call.
        _ = store.VisualAnimations.CurrentTimeSeconds;
        _ = store.VisualAnimations.CurrentTimeSeconds;

        Assert.Equal(changeVersion, store.ChangeVersion);
        Assert.True(store.PublishSnapshot());
        Assert.Equal(publicationVersion, store.Statistics.PublicationVersion);
    }

    [Fact]
    public void VisualAnimationStateUploadsOnlyWhenPlaybackStateChanges()
    {
        using var scene = new Scene2D();
        scene.Camera.VirtualResolution = new Vector2(320f, 180f);
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(16f) });
        store.VisualAnimations.Attach(sprite, CreateVisualClip(), play: true);
        Assert.True(store.PublishSnapshot());
        scene.Step(1d / 60d);

        var first = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(first, new RhiFrameContext2D(320, 180, 1, 0d, 0d, ColorRgba2D.Black));
        _ = first.Finish();
        Assert.True(renderer.LastStatistics.VisualAnimationStateUploadedBytes > 0);

        var second = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(second, new RhiFrameContext2D(320, 180, 2, 1d / 60d, 1d / 60d, ColorRgba2D.Black));
        _ = second.Finish();
        Assert.Equal(0, renderer.LastStatistics.VisualAnimationStateUploadedBytes);
        Assert.Equal(0, renderer.LastStatistics.VisualAnimationStateUploadRanges);
    }

    [Fact]
    public void HighLevelAddAnimationIsGpuVisualAndStepDoesNotSampleSpriteProperties()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.CreateEntity("animated");
        entity.AddSprite(SpriteDescriptor2D.Default with { Size = new Vector2(24f) });
        var animation = entity.AddAnimation(CreateVisualClip(), play: true);
        Assert.IsType<VisualAnimationPlayer2D>(animation.Player);

        engine.Step(1d / 60d);
        var version = engine.Advanced.Sprites.ChangeVersion;
        engine.Step(1d / 60d);
        engine.Step(1d / 60d);

        Assert.Equal(version, engine.Advanced.Sprites.ChangeVersion);
        Assert.True(animation.IsPlaying);
    }

    [Fact]
    public void VisualAnimationEventsReportEveryLoopCrossedBetweenDispatches()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(16f) });
        var clip = new AnimationClip2D("events", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.5f, "pulse")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        var delivered = 0;
        player.EventReached += (_, _) => delivered++;

        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - 3.2f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        Assert.Equal(3, player.DispatchPendingEvents());
        Assert.Equal(3, delivered);
    }


    [Fact]
    public void VisualAnimationFirstSubscriptionDoesNotReplayUnobservedHistory()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var clip = new AnimationClip2D("late-subscription", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.25f, "a"), new AnimationEvent2D(.75f, "b")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - 2.1f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        var delivered = 0;
        player.EventReached += (_, _) => delivered++;

        Assert.Equal(0, player.DispatchPendingEvents());
        Assert.Equal(0, delivered);
    }

    [Fact]
    public void VisualAnimationMultiLoopEventsRemainChronologicalAcrossEventKinds()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var clip = new AnimationClip2D("ordered-events", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.25f, "a"), new AnimationEvent2D(.75f, "b")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        var order = new List<string>();
        player.EventReached += (_, e) => order.Add(e.Name);
        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - 2.1f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        Assert.Equal(4, player.DispatchPendingEvents());
        Assert.Equal(new[] { "a", "b", "a", "b" }, order);
    }

    [Fact]
    public void VisualAnimationEventCallbackCanRebasePlaybackWithoutStaleCursorOverwrite()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var clip = new AnimationClip2D("reentrant-events", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.25f, "stop"), new AnimationEvent2D(.75f, "must-not-replay")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        var delivered = 0;
        player.EventReached += (_, _) => { delivered++; player.Stop(); };
        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - .8f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        Assert.Equal(1, player.DispatchPendingEvents());
        Assert.Equal(1, delivered);
        Assert.False(player.IsPlaying);
        Assert.Equal(0, player.DispatchPendingEvents());
    }


    [Fact]
    public void VisualAnimationEventCallbackDestroyStopsTheCurrentDispatch()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var clip = new AnimationClip2D("destroy-events", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.25f, "destroy"), new AnimationEvent2D(.75f, "must-not-fire")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        var delivered = 0;
        player.EventReached += (_, _) => { delivered++; player.Destroy(); };
        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - .8f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        Assert.Equal(1, player.DispatchPendingEvents());
        Assert.Equal(1, delivered);
        Assert.False(player.IsAlive);
    }

    [Fact]
    public void VisualAnimationEventCatchUpIsBoundedAfterLongSuspend()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var clip = new AnimationClip2D("bounded-events", .01f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(.01f, AnimationValue2D.Float(1f))
            ])
        ], loop: true, events: [new AnimationEvent2D(.005f, "pulse")]);
        var player = store.VisualAnimations.CreatePlayer(sprite, clip, play: true);
        player.EventReached += (_, _) => { };
        var state = store.VisualAnimations.RequireState(sprite);
        state = state with { PrimaryClockStart = (float)store.VisualAnimations.CurrentTimeSeconds - 50f, PrimaryLocalStart = 0f };
        store.VisualAnimations.SetState(sprite, state);

        Assert.Throws<InvalidOperationException>(() => player.DispatchPendingEvents());
    }

    [Fact]
    public void CrossFadeMutatesOneRetainedPlaybackRecordWithoutCpuSamplingLoop()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(16f) });
        var player = store.VisualAnimations.CreatePlayer(sprite, CreateVisualClip("a"), play: true);
        var before = store.ChangeVersion;

        player.CrossFade(CreateVisualClip("b"), .5f, mask: AnimationPropertyMask2D.Transform | AnimationPropertyMask2D.Opacity);

        Assert.Equal(before + 1, store.ChangeVersion);
        Assert.True(player.IsAlive);
    }

    [Fact]
    public void Rgba32FloatDataTextureHasPortableSixteenByteTexelsAndNoRenderTargetFallback()
    {
        var descriptor = new RhiTextureDescriptor2D(
            8, 4, RhiTextureFormat2D.Rgba32Float,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray, 2);

        Assert.Equal(16, descriptor.BytesPerPixel);
        Assert.Equal(8 * 4 * 2 * 16, descriptor.GetTotalDataSize());
        Assert.Throws<NotSupportedException>(() => new RhiTextureDescriptor2D(
            8, 4, RhiTextureFormat2D.Rgba32Float, RhiTextureUsage2D.RenderTarget));
    }


    [Fact]
    public void LargeColdMutationBurstStaysIncrementalBeyondLegacyPublicationScratchLimit()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(8f) });
        Assert.True(store.PublishSnapshot());

        const int changes = 70_000;
        for (var index = 0; index < changes; index++)
            store.SetOpacity(sprite, (index & 1) == 0 ? .5f : 1f);

        Assert.True(store.PublishSnapshot());
        using var snapshot = store.AcquireSnapshot();
        Assert.False(snapshot.DeltaRequiresFullRebuild);
        Assert.Equal(changes, snapshot.DeltaSpan.Length);
    }

    [Fact]
    public void PerformanceObservatoryDoesNotDoubleCountPublicationAsSimulation()
    {
        var observatory = new PerformanceObservatory2D(32);
        var off = new EngineStepPerformance2D(10d, 1d, 1d, 1d, 1d, 2d, 4d);
        var on = new EngineStepPerformance2D(10d, 1d, 1d, 2d, 0d, 0d, 8d);
        var frame = default(RenderFrameStatistics2D);
        var sprite = default(SpriteRendererStatistics2D);
        var unified = default(UnifiedRenderStatistics2D);

        observatory.Record(off, 1, frame, sprite, unified, PerformanceScenario2D.AnimationOff);
        observatory.Record(on, 2, frame, sprite, unified, PerformanceScenario2D.AnimationOn);

        var offSummary = observatory.Summarize(PerformanceScenario2D.AnimationOff);
        var onSummary = observatory.Summarize(PerformanceScenario2D.AnimationOn);
        Assert.Equal(5d, offSummary.SimulationAverageMilliseconds, 10);
        Assert.Equal(1d, offSummary.AnimationEventAverageMilliseconds, 10);
        Assert.Equal(4d, offSummary.PublicationAverageMilliseconds, 10);
        Assert.Equal(0d, onSummary.SimulationAverageMilliseconds, 10);
        Assert.Equal(2d, onSummary.AnimationEventAverageMilliseconds, 10);
        Assert.Equal(8d, onSummary.PublicationAverageMilliseconds, 10);

        var comparison = observatory.CompareAnimation();
        Assert.True(comparison.IsComplete);
        Assert.Equal(0d, comparison.SimulationRatio, 10);
        Assert.Equal(2d, comparison.PublicationRatio, 10);
    }

    [Fact]
    public void PerformanceObservatoryJsonLinesAllowUnavailableGpuTimestamps()
    {
        var observatory = new PerformanceObservatory2D(32);
        var rhi = default(RhiSubmissionStatistics2D) with { GpuMilliseconds = double.NaN };
        var frame = default(RenderFrameStatistics2D) with { Rhi = rhi };
        observatory.Record(default, 1, frame, default, default, PerformanceScenario2D.Baseline);

        var jsonl = observatory.ExportJsonLines();
        Assert.Contains("NaN", jsonl, StringComparison.Ordinal);
    }

    [Fact]
    public void EmptyPerformanceObservatoryExportsDiagnosticBundleWithoutGpuSamples()
    {
        var observatory = new PerformanceObservatory2D(64);
        var json = observatory.ExportDiagnosticJson(indented: false);
        Assert.Contains("Avalonia2D.PerformanceObservatory/2", json, StringComparison.Ordinal);
        Assert.False(observatory.CompareAnimation().IsComplete);
    }
}
