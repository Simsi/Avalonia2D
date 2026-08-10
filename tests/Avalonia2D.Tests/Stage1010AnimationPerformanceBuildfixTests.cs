using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;

namespace Avalonia2D.Tests;

public sealed class Stage1010AnimationPerformanceBuildfixTests
{
    [Fact]
    public void SpriteVisualMotionAttachmentIsOneRetainedMutationAndNeedsNoPerFrameStoreUpdate()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(16f) });
        var profile = renderer.VisualMotions.CreateProfile(new SpriteVisualMotionProfile2D(
            new Vector2(8f, 4f), new Vector2(2f, 3f), .2f, 1f, new Vector2(.1f), 1.5f));
        var before = store.ChangeVersion;

        renderer.VisualMotions.Attach(sprite, profile, .5f);

        Assert.Equal(before + 1, store.ChangeVersion);
        Assert.True(store.PublishSnapshot());
        var publication = store.Statistics.PublicationVersion;
        Assert.True(store.PublishSnapshot());
        Assert.Equal(publication, store.Statistics.PublicationVersion);
    }

    [Fact]
    public void VisualMotionEnvelopeParticipatesInCpuCulling()
    {
        using var scene = new Scene2D();
        scene.Camera.VirtualResolution = new Vector2(320f, 180f);
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(300f, 0f),
            Size = new Vector2(8f)
        });
        var profile = renderer.VisualMotions.CreateProfile(new SpriteVisualMotionProfile2D(
            new Vector2(250f, 0f), new Vector2(1f, 0f)));
        renderer.VisualMotions.Attach(sprite, profile);
        Assert.True(store.PublishSnapshot());
        scene.Step(1d / 60d);

        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1d / 60d, 1d / 60d, ColorRgba2D.Black));
        _ = encoder.Finish();

        Assert.Equal(1, renderer.LastStatistics.VisibleSprites);
    }

    [Fact]
    public void BuiltInSpriteAnimationTargetCoalescesAllClipPropertiesIntoOneJournalRecord()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        var player = new AnimationPlayer2D(new SpriteAnimationTarget2D(store, sprite));
        var clip = new AnimationClip2D("coalesced", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(Vector2.Zero)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Vector2(new Vector2(10f, 20f)))
            ]),
            new AnimationTrack2D(AnimationProperty2D.Rotation,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(0f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ]),
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(.5f))
            ])
        ], loop: true);
        var before = store.ChangeVersion;

        player.Play(clip, .5f);

        Assert.Equal(before + 1, store.ChangeVersion);
        var descriptor = store.GetDescriptor(sprite);
        Assert.Equal(new Vector2(5f, 10f), descriptor.Position);
        Assert.Equal(.5f, descriptor.Rotation, 4);
        Assert.Equal(.75f, descriptor.Opacity, 4);
    }

    [Fact]
    public void PipelineSwitchWithSameTextureRebindsBindGroupBeforeDraw()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources);
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(-12f, 0f),
            Size = new Vector2(8f),
            OrderInLayer = 0,
            BlendMode = SpriteBlendMode2D.PremultipliedAlpha
        });
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(12f, 0f),
            Size = new Vector2(8f),
            OrderInLayer = 1,
            BlendMode = SpriteBlendMode2D.Additive
        });
        Assert.True(store.PublishSnapshot());
        scene.Step(1d / 60d);

        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1d / 60d, 1d / 60d, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(2, renderer.LastStatistics.DrawCallCount);
        Assert.True(commands.BindGroupBindCount >= 2);
    }
}
