using System.Numerics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Input;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Demo.Scenes;

public sealed class Stage6RetainedDemo2D : IDisposable
{
    public const int SpriteCount = 1_000_000;
    public const int InitialSpriteCount = 100_000;
    public const int DirtySpriteCount = 1_000;
    private const int GridColumns = 500;
    private const int NodeGroupCount = 1024;
    private static readonly SpriteBlendMode2D[] ShowcaseBlendModes =
    [
        SpriteBlendMode2D.PremultipliedAlpha,
        SpriteBlendMode2D.Opaque,
        SpriteBlendMode2D.Cutout,
        SpriteBlendMode2D.Additive,
        SpriteBlendMode2D.Multiply,
        SpriteBlendMode2D.Screen
    ];
    private readonly Scene2D _scene;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteStore2D _sprites;
    private SpriteHandle2D[] _handles = new SpriteHandle2D[InitialSpriteCount];
    private Vector2[] _basePositions = new Vector2[InitialSpriteCount];
    private readonly NodeHandle2D[] _nodeGroups = new NodeHandle2D[NodeGroupCount];
    private readonly AtlasManager2D _atlases;
    private readonly TextureAtlas2D _mainAtlas;
    private readonly TextureAtlas2D _pageAtlas;
    private readonly AtlasRegionInfo2D[] _mainRegions;
    private readonly AtlasRegionInfo2D[] _pageRegions;
    private readonly Camera2D _cameraLeft = CreateCamera(new Vector2(-900f, 0f));
    private readonly Camera2D _cameraRight = CreateCamera(new Vector2(900f, 0f));
    private readonly Camera2D _cameraOffscreen = CreateCamera(Vector2.Zero);
    private readonly RhiResourceHandle2D _offscreenTexture;
    private readonly RhiResourceHandle2D _offscreenTarget;
    private readonly AnimationClip2D _dirtyVisualClip;
    private Stage6DemoMode2D _mode;
    private int _requestedMode;
    private double _elapsed;
    private int _createdSpriteCount;
    private int _activeSpriteCount = InitialSpriteCount;
    private int _requestedActiveSpriteCount = InitialSpriteCount;
    private int _dirtySpriteCount = DirtySpriteCount;
    private bool _animationEnabled = true;
    private int _appliedMotionStart = -1;
    private int _appliedMotionCount;
    private int _resetCameraRequested;
    private bool _disposed;

    public Stage6RetainedDemo2D(Scene2D scene, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _sprites = new SpriteStore2D(InitialSpriteCount);
        Renderer = new SpriteRenderer2D(scene, _sprites, resources, options: new SpriteRendererOptions2D
        {
            InitialSpriteCapacity = 32_768,
            FramesInFlight = 3,
            MaximumViews = 4,
            DirtyRangeMergeGapInstances = 3,
            MaximumDirtyUploadRanges = 512,
            // Stage 8.4 GPU-biased showcase deliberately biases camera motion toward GPU clipping:
            // persistent order chunks span broad coherent ranges so pan/zoom does not re-sort sprites.
            RenderChunkTargetSize = 1024,
            RenderChunkMaximumExtent = 8192f
        });
        _dirtyVisualClip = new AnimationClip2D(
            "stage11-gpu-keyframes",
            4f,
            [
                new AnimationTrack2D(AnimationProperty2D.Rotation,
                [
                    new AnimationKeyframe2D(0f, AnimationValue2D.Float(-0.12f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(1f, AnimationValue2D.Float(0.12f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(2f, AnimationValue2D.Float(-0.12f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(3f, AnimationValue2D.Float(0.12f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(4f, AnimationValue2D.Float(-0.12f), AnimationInterpolation2D.SmoothStep)
                ]),
                new AnimationTrack2D(AnimationProperty2D.Opacity,
                [
                    new AnimationKeyframe2D(0f, AnimationValue2D.Float(0.72f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(2f, AnimationValue2D.Float(1f), AnimationInterpolation2D.SmoothStep),
                    new AnimationKeyframe2D(4f, AnimationValue2D.Float(0.72f), AnimationInterpolation2D.SmoothStep)
                ])
            ],
            loop: true);
        _atlases = new AtlasManager2D(Renderer.Textures);
        _mainAtlas = BuildMainAtlas();
        _pageAtlas = BuildPageAtlas();
        _mainRegions = _mainAtlas.CaptureRegions().OrderBy(static item => item.Label, StringComparer.Ordinal).ToArray();
        _pageRegions = _pageAtlas.CaptureRegions().OrderBy(static item => item.PageIndex).ThenBy(static item => item.Label, StringComparer.Ordinal).ToArray();
        _offscreenTexture = resources.CreateTexture(new RhiTextureDescriptor2D(
            512, 512, RhiTextureFormat2D.Rgba8UnormSrgb,
            RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled,
            label: "stage6-offscreen-color"));
        _offscreenTarget = resources.CreateRenderTarget(new RhiRenderTargetDescriptor2D(_offscreenTexture, label: "stage6-offscreen-target"));
        CreateNodeGroups();
        EnsureSpritesCreated(InitialSpriteCount);
        _scene.FixedUpdating += OnFixedUpdating;
        ConfigureMode();
        _requestedMode = (int)_mode;
        _sprites.PublishSnapshot();
    }

    public SpriteRenderer2D Renderer { get; }
    public SpriteStore2D Sprites => _sprites;
    public AtlasManagerStatistics2D AtlasStatistics => _atlases.GetStatistics();
    public AtlasRegionInfo2D GetShowcaseRegion(int index) => _mainRegions[Math.Abs(index % _mainRegions.Length)];
    public Camera2D InteractiveCamera => _mode == Stage6DemoMode2D.MultipleCamerasAndTargets ? _cameraLeft : _scene.Camera;

    public int ActiveSpriteCount
    {
        get => Volatile.Read(ref _requestedActiveSpriteCount);
        set => Volatile.Write(ref _requestedActiveSpriteCount, Math.Clamp(value, 1, SpriteCount));
    }

    public int DirtySpriteLimit
    {
        get => Volatile.Read(ref _dirtySpriteCount);
        set => Volatile.Write(ref _dirtySpriteCount, Math.Clamp(value, 0, SpriteCount));
    }

    public bool AnimationEnabled
    {
        get => Volatile.Read(ref _animationEnabled);
        set => Volatile.Write(ref _animationEnabled, value);
    }

    public bool SupportsGpuAnimationAblation
    {
        get
        {
            var mode = (Stage6DemoMode2D)Volatile.Read(ref _requestedMode);
            return mode is not Stage6DemoMode2D.ExplicitReorderable and not Stage6DemoMode2D.NodeAttachedIncremental;
        }
    }
    public bool GpuKeyframeAnimationActive => SupportsGpuAnimationAblation && Volatile.Read(ref _appliedMotionCount) > 0;

    public void ResetCamera() => Interlocked.Exchange(ref _resetCameraRequested, 1);

    private void ResetCameraCore()
    {
        _scene.Camera.ResetView(Vector2.Zero, 1f, 0f);
        _cameraLeft.ResetView(new Vector2(-900f, 0f), 1f, 0f);
        _cameraRight.ResetView(new Vector2(900f, 0f), 1f, 0f);
        _cameraOffscreen.ResetView(Vector2.Zero, 1f, 0f);
    }

    public void UpdateInteractiveCamera(in InputSnapshot2D input, double deltaSeconds, Vector2 logicalViewportSize, Camera2D? cameraOverride = null)
    {
        if (logicalViewportSize.X <= 0f || logicalViewportSize.Y <= 0f || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0d) return;
        var camera = cameraOverride ?? InteractiveCamera;
        var snapshot = camera.CaptureSnapshot();
        var speed = 720f / MathF.Max(snapshot.Zoom, 0.001f);
        var move = Vector2.Zero;
        if (input.IsDown(InputKey2D.A) || input.IsDown(InputKey2D.Left)) move.X -= 1f;
        if (input.IsDown(InputKey2D.D) || input.IsDown(InputKey2D.Right)) move.X += 1f;
        if (input.IsDown(InputKey2D.W) || input.IsDown(InputKey2D.Up)) move.Y -= 1f;
        if (input.IsDown(InputKey2D.S) || input.IsDown(InputKey2D.Down)) move.Y += 1f;
        if (move != Vector2.Zero)
        {
            move = Vector2.Normalize(move) * speed * (float)deltaSeconds;
            move = Vector2.TransformNormal(move, Matrix3x2.CreateRotation(snapshot.Rotation));
            camera.Pan(move);
        }

        var pointer = input.Pointer;
        if ((pointer.Buttons & (PointerButtons2D.Middle | PointerButtons2D.Right)) != 0 && pointer.LogicalDelta != Vector2.Zero)
        {
            var view = camera.CreateView(logicalViewportSize);
            var currentWorld = view.LogicalToWorldPoint(pointer.LogicalPosition);
            var previousWorld = view.LogicalToWorldPoint(pointer.LogicalPosition - pointer.LogicalDelta);
            camera.Pan(previousWorld - currentWorld);
        }
        if (pointer.WheelDelta != 0f && pointer.IsInside)
        {
            var factor = MathF.Pow(1.125f, pointer.WheelDelta);
            camera.ZoomAtLogicalPoint(pointer.LogicalPosition, logicalViewportSize, factor, minimumZoom: 0.05f, maximumZoom: 64f);
        }
        if (input.WasPressed(InputKey2D.Home)) ResetCameraCore();
    }

    public Stage6DemoMode2D Mode
    {
        get => (Stage6DemoMode2D)Volatile.Read(ref _requestedMode);
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _requestedMode, (int)value);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scene.FixedUpdating -= OnFixedUpdating;
        Renderer.ClearRenderViews();
        _atlases.Dispose();
        Renderer.Dispose();
        _sprites.Dispose();
        if (_resources.IsAlive(_offscreenTarget)) _resources.Destroy(_offscreenTarget);
        if (_resources.IsAlive(_offscreenTexture)) _resources.Destroy(_offscreenTexture);
    }

    private TextureAtlas2D BuildMainAtlas()
    {
        var builder = new TextureAtlasBuilder2D();
        for (var index = 0; index < 64; index++)
            builder.Add($"main-{index:D2}", 24, 24, CreatePatternPixels(24, index), SpriteAlphaMode2D.Straight);
        return _atlases.BuildStatic("stage6-main", builder, new TextureAtlasOptions2D
        {
            PageWidth = 512,
            PageHeight = 512,
            MaximumPages = 1,
            PaddingPixels = 2,
            ExtrusionPixels = 2,
            UvInsetPixels = 0.5f,
            Srgb = true,
            Sampling = SpriteSampling2D.Linear,
            MipPolicy = TextureAtlasMipPolicy2D.Disabled
        }).Atlas;
    }

    private TextureAtlas2D BuildPageAtlas()
    {
        var builder = new TextureAtlasBuilder2D();
        for (var index = 0; index < 24; index++)
            builder.Add($"page-{index:D2}", 112, 112, CreatePatternPixels(112, index + 400), SpriteAlphaMode2D.Straight);
        return _atlases.BuildStatic("stage6-pages", builder, new TextureAtlasOptions2D
        {
            PageWidth = 256,
            PageHeight = 256,
            MaximumPages = 8,
            PaddingPixels = 2,
            ExtrusionPixels = 2,
            UvInsetPixels = 0.5f,
            Srgb = true,
            Sampling = SpriteSampling2D.Linear,
            MipPolicy = TextureAtlasMipPolicy2D.Disabled
        }).Atlas;
    }

    private void CreateNodeGroups()
    {
        for (var index = 0; index < _nodeGroups.Length; index++)
            _nodeGroups[index] = _scene.World.CreateNode($"SpriteGroup-{index:D4}").Handle;
    }

    private void EnsureSpritesCreated(int requiredCount)
    {
        requiredCount = Math.Clamp(requiredCount, 1, SpriteCount);
        if (requiredCount <= _createdSpriteCount) return;

        if (_handles.Length < requiredCount)
        {
            var capacity = _handles.Length;
            while (capacity < requiredCount)
                capacity = Math.Min(SpriteCount, checked(capacity * 2));
            Array.Resize(ref _handles, capacity);
            Array.Resize(ref _basePositions, capacity);
        }

        const int DescriptorBatchSize = 16_384;
        var descriptors = new SpriteDescriptor2D[Math.Min(DescriptorBatchSize, requiredCount - _createdSpriteCount)];
        var start = _createdSpriteCount;
        while (start < requiredCount)
        {
            var count = Math.Min(descriptors.Length, requiredCount - start);
            for (var local = 0; local < count; local++)
            {
                var index = start + local;
                var x = index % GridColumns;
                var y = index / GridColumns;
                var position = new Vector2(-1996f + x * 8f, -796f + y * 8f);
                _basePositions[index] = position;
                descriptors[local] = (SpriteDescriptor2D.Default with
                {
                    Position = position,
                    Size = new Vector2(6.2f),
                    Pivot = new Vector2(0.5f),
                    Tint = ColorRgba2D.White,
                    Opacity = 0.95f,
                    Layer = 0,
                    OrderInLayer = index,
                    Flags = SpriteFlags2D.Visible
                }).WithAtlasRegion(_mainRegions[index % _mainRegions.Length]);
            }
            _sprites.CreateRange(descriptors.AsSpan(0, count), _handles.AsSpan(start, count));
            start += count;
        }

        _createdSpriteCount = requiredCount;
        EngineLog2D.Information("Demo.Stress", $"Materialized {_createdSpriteCount:N0}/{SpriteCount:N0} showcase sprites on the simulation owner thread; descriptor staging is capped at {DescriptorBatchSize:N0} sprites.");

        _scene.Camera.VirtualResolution = new Vector2(1280f, 720f);
        _scene.Camera.Position = Vector2.Zero;
        _scene.Camera.Zoom = 1f;
    }

    private void ConfigureMode()
    {
        DetachAppliedGpuDirtyAnimation();
        Renderer.ClearRenderViews();
        _scene.Camera.Position = Vector2.Zero;
        for (var index = 0; index < _createdSpriteCount; index++)
        {
            var descriptor = _sprites.GetDescriptor(_handles[index]);
            switch (_mode)
            {
                case Stage6DemoMode2D.RetainedDirtyRanges:
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Node = NodeHandle2D.Invalid,
                        Size = new Vector2(6.2f),
                        Layer = 0,
                        OrderInLayer = index,
                        BatchGroup = 0,
                        BatchMode = SpriteBatchMode2D.Strict,
                        Flags = SpriteFlags2D.Visible,
                        BlendMode = SpriteBlendMode2D.PremultipliedAlpha,
                        ShaderVariant = SpriteShaderVariant2D.Textured,
                        AlphaCutoff = 0.5f
                    }).WithAtlasRegion(_mainRegions[index % _mainRegions.Length]);
                    break;
                case Stage6DemoMode2D.NodeAttachedIncremental:
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Node = _nodeGroups[index % _nodeGroups.Length],
                        Size = new Vector2(6.2f),
                        Layer = 0,
                        OrderInLayer = index,
                        BatchGroup = 0,
                        BatchMode = SpriteBatchMode2D.Strict,
                        Flags = SpriteFlags2D.Visible,
                        BlendMode = SpriteBlendMode2D.PremultipliedAlpha,
                        ShaderVariant = SpriteShaderVariant2D.Textured,
                        AlphaCutoff = 0.5f
                    }).WithAtlasRegion(_mainRegions[index % _mainRegions.Length]);
                    break;
                case Stage6DemoMode2D.ExplicitReorderable:
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Node = NodeHandle2D.Invalid,
                        Size = new Vector2(6.2f),
                        Layer = 0,
                        OrderInLayer = index,
                        BatchGroup = 1,
                        BatchMode = SpriteBatchMode2D.Reorderable,
                        Flags = SpriteFlags2D.Visible,
                        BlendMode = SpriteBlendMode2D.PremultipliedAlpha,
                        ShaderVariant = SpriteShaderVariant2D.Textured,
                        AlphaCutoff = 0.5f
                    }).WithAtlasRegion(_pageRegions[index % _pageRegions.Length]);
                    break;
                case Stage6DemoMode2D.MultipleCamerasAndTargets:
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Node = NodeHandle2D.Invalid,
                        Size = new Vector2(6.2f),
                        Layer = 0,
                        OrderInLayer = index,
                        BatchGroup = 0,
                        BatchMode = SpriteBatchMode2D.Strict,
                        Flags = SpriteFlags2D.Visible,
                        BlendMode = SpriteBlendMode2D.PremultipliedAlpha,
                        ShaderVariant = SpriteShaderVariant2D.Textured,
                        AlphaCutoff = 0.5f
                    }).WithAtlasRegion(_mainRegions[index % _mainRegions.Length]);
                    break;
                case Stage6DemoMode2D.BlendModesAndSrgb:
                {
                    var blendMode = ShowcaseBlendModes[(index / 2048) % ShowcaseBlendModes.Length];
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Node = NodeHandle2D.Invalid,
                        Size = new Vector2(9.2f),
                        Layer = 0,
                        OrderInLayer = index,
                        BatchGroup = 0,
                        BatchMode = SpriteBatchMode2D.Strict,
                        Flags = SpriteFlags2D.Visible,
                        BlendMode = blendMode,
                        ShaderVariant = ((index / 1024) & 1) == 0 ? SpriteShaderVariant2D.Textured : SpriteShaderVariant2D.Grayscale,
                        AlphaCutoff = blendMode == SpriteBlendMode2D.Cutout ? 0.55f : 0f
                    }).WithAtlasRegion(_mainRegions[index % _mainRegions.Length]);
                    break;
                }
            }
            _sprites.SetDescriptor(_handles[index], descriptor);
        }

        ApplyActiveSpriteLimit();

        if (_mode == Stage6DemoMode2D.MultipleCamerasAndTargets)
        {
            Renderer.SetRenderViews([
                new SpriteRenderView2D(1, _cameraLeft, colorLoadOperation: RhiLoadOperation2D.Clear, clearColor: new ColorRgba2D(0.02f, 0.04f, 0.08f, 1f), label: "camera-left-surface"),
                new SpriteRenderView2D(2, _cameraRight, colorLoadOperation: RhiLoadOperation2D.Load, label: "camera-right-surface"),
                new SpriteRenderView2D(3, _cameraOffscreen, _offscreenTarget, scissor: new RhiScissorRect2D(64, 64, 384, 384), colorLoadOperation: RhiLoadOperation2D.Clear, clearColor: ColorRgba2D.Transparent, label: "camera-offscreen-scissored")
            ]);
        }
        else if (_mode == Stage6DemoMode2D.BlendModesAndSrgb)
        {
            // Render the exact same workload to an sRGB offscreen target and to the
            // presentation surface. The first view exercises format-specific pipeline
            // selection / framebuffer color-space state without hiding the scene from
            // the interactive demo. No CPU compositor or format fallback is involved.
            Renderer.SetRenderViews([
                new SpriteRenderView2D(4, _scene.Camera, _offscreenTarget, colorLoadOperation: RhiLoadOperation2D.Clear, colorStoreOperation: RhiStoreOperation2D.Store, clearColor: ColorRgba2D.Transparent, label: "blend-srgb-offscreen"),
                new SpriteRenderView2D(5, _scene.Camera, colorLoadOperation: RhiLoadOperation2D.Clear, colorStoreOperation: RhiStoreOperation2D.Store, clearColor: new ColorRgba2D(0.015f, 0.02f, 0.035f, 1f), label: "blend-presentation")
            ]);
        }
    }

    private void OnFixedUpdating(object? sender, SceneFixedUpdateEventArgs2D e)
    {
        if (_sprites.OwnerThreadId == 0) _sprites.ClaimOwnership();
        _sprites.FlushCommands();
        ApplyPendingControlChanges();
        _elapsed += e.DeltaSeconds;

        UpdateGpuDirtyAnimationBindings();

        if (_mode == Stage6DemoMode2D.NodeAttachedIncremental && Volatile.Read(ref _animationEnabled))
        {
            var movingNodes = Math.Min(8, _nodeGroups.Length);
            for (var index = 0; index < movingNodes; index++)
            {
                var phase = (float)_elapsed * (0.6f + index * 0.07f);
                var transform = new Transform2D(
                    new Vector2(MathF.Sin(phase) * 18f, MathF.Cos(phase * 0.83f) * 12f),
                    0f,
                    Vector2.One,
                    Vector2.Zero);
                _scene.World.SetTransform(_nodeGroups[index], transform);
            }
        }
        _sprites.PublishSnapshot();
    }

    private void DetachAppliedGpuDirtyAnimation()
    {
        if (_appliedMotionCount > 0 && _appliedMotionStart >= 0)
        {
            var end = Math.Min(_createdSpriteCount, _appliedMotionStart + _appliedMotionCount);
            _sprites.VisualAnimations.DetachBatch(_handles.AsSpan(_appliedMotionStart, end - _appliedMotionStart));
        }
        _appliedMotionStart = -1;
        Volatile.Write(ref _appliedMotionCount, 0);
    }

    private void UpdateGpuDirtyAnimationBindings()
    {
        var enabled = Volatile.Read(ref _animationEnabled) &&
                      _mode is not Stage6DemoMode2D.ExplicitReorderable and not Stage6DemoMode2D.NodeAttachedIncremental;
        var dirty = enabled ? Math.Min(Volatile.Read(ref _dirtySpriteCount), _activeSpriteCount) : 0;
        var start = dirty > 0 ? Math.Max(0, (_activeSpriteCount - dirty) / 2) : -1;
        if (start == _appliedMotionStart && dirty == _appliedMotionCount) return;

        var oldStart = _appliedMotionStart;
        var oldEnd = oldStart >= 0 ? Math.Min(_createdSpriteCount, oldStart + _appliedMotionCount) : 0;
        var newEnd = start >= 0 ? Math.Min(_createdSpriteCount, start + dirty) : 0;

        if (oldStart >= 0)
        {
            var leftEnd = start < 0 ? oldEnd : Math.Min(oldEnd, start);
            if (leftEnd > oldStart) _sprites.VisualAnimations.DetachBatch(_handles.AsSpan(oldStart, leftEnd - oldStart));
            var rightStart = start < 0 ? oldStart : Math.Max(oldStart, newEnd);
            if (oldEnd > rightStart) _sprites.VisualAnimations.DetachBatch(_handles.AsSpan(rightStart, oldEnd - rightStart));
        }

        if (start >= 0)
        {
            var leftEnd = oldStart < 0 ? newEnd : Math.Min(newEnd, oldStart);
            if (leftEnd > start)
                _sprites.VisualAnimations.AttachBatch(_handles.AsSpan(start, leftEnd - start), _dirtyVisualClip, play: true, startTime: (start * 0.031f) % _dirtyVisualClip.Duration, phaseStepSeconds: 0.031f);
            var rightStart = oldStart < 0 ? start : Math.Max(start, oldEnd);
            if (newEnd > rightStart)
                _sprites.VisualAnimations.AttachBatch(_handles.AsSpan(rightStart, newEnd - rightStart), _dirtyVisualClip, play: true, startTime: (rightStart * 0.031f) % _dirtyVisualClip.Duration, phaseStepSeconds: 0.031f);
        }

        _appliedMotionStart = start;
        Volatile.Write(ref _appliedMotionCount, dirty);
        EngineLog2D.Information(
            "Demo.Animation",
            dirty > 0
                ? $"GPU keyframe visual animation attached to {dirty:N0} showcase sprites; transform/opacity sampling now runs in the vertex shader and steady playback publishes no SpriteStore mutations."
                : "GPU keyframe visual animation detached; no showcase sprite animation is active.");
    }

    private void ApplyPendingControlChanges()
    {
        if (Interlocked.Exchange(ref _resetCameraRequested, 0) != 0) ResetCameraCore();

        var requestedMode = (Stage6DemoMode2D)Volatile.Read(ref _requestedMode);
        if (requestedMode != _mode)
        {
            _mode = requestedMode;
            ConfigureMode();
        }

        var requestedCount = Volatile.Read(ref _requestedActiveSpriteCount);
        if (requestedCount != _activeSpriteCount)
        {
            var grew = requestedCount > _createdSpriteCount;
            if (grew) EnsureSpritesCreated(requestedCount);
            _activeSpriteCount = requestedCount;
            if (grew) ConfigureMode();
            else ApplyActiveSpriteLimit();
        }
    }

    private void ApplyActiveSpriteLimit()
    {
        for (var index = 0; index < _createdSpriteCount; index++)
        {
            var descriptor = _sprites.GetDescriptor(_handles[index]);
            var shouldBeVisible = index < _activeSpriteCount;
            var flags = shouldBeVisible ? descriptor.Flags | SpriteFlags2D.Visible : descriptor.Flags & ~SpriteFlags2D.Visible;
            if (flags != descriptor.Flags) _sprites.SetFlags(_handles[index], flags);
        }
    }

    private static Camera2D CreateCamera(Vector2 position)
    {
        var camera = new Camera2D
        {
            VirtualResolution = new Vector2(1280f, 720f),
            Position = position,
            Zoom = 1f,
            ScalingMode = CameraScalingMode2D.Fit,
            PixelSnapping = true
        };
        return camera;
    }

    private static byte[] CreatePatternPixels(int size, int seed)
    {
        var result = new byte[checked(size * size * 4)];
        var hue = (seed * 0.61803398875f) % 1f;
        var red = (byte)(64 + 191 * MathF.Abs(MathF.Sin(hue * 6.28318f)));
        var green = (byte)(64 + 191 * MathF.Abs(MathF.Sin((hue + 0.33f) * 6.28318f)));
        var blue = (byte)(64 + 191 * MathF.Abs(MathF.Sin((hue + 0.66f) * 6.28318f)));
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var offset = (y * size + x) * 4;
            var edge = Math.Min(Math.Min(x, y), Math.Min(size - 1 - x, size - 1 - y));
            var alpha = edge < 2 ? (byte)160 : (byte)255;
            result[offset] = red;
            result[offset + 1] = green;
            result[offset + 2] = blue;
            result[offset + 3] = alpha;
        }
        return result;
    }
}
