using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;

namespace Avalonia2D.Demo.Scenes;

public sealed class Stage5TextureAtlasDemo2D : IDisposable
{
    private const int SpriteCount = 20_000;
    private const int StaticRegionCount = 256;
    private const int DynamicRegionCount = 64;
    private const int MultiPageRegionCount = 72;
    private readonly Scene2D _scene;
    private readonly SpriteStore2D _sprites;
    private readonly SpriteHandle2D[] _handles = new SpriteHandle2D[SpriteCount];
    private readonly Vector2[] _basePositions = new Vector2[SpriteCount];
    private readonly AtlasManager2D _atlases;
    private readonly TextureAtlas2D _staticAtlas;
    private readonly TextureAtlas2D _dynamicAtlas;
    private readonly TextureAtlas2D _multiPageAtlas;
    private readonly AtlasRegionInfo2D[] _staticRegions;
    private readonly AtlasRegionInfo2D[] _dynamicRegions;
    private readonly AtlasRegionInfo2D[] _multiPageRegions;
    private readonly byte[] _dynamicPixels = new byte[48 * 48 * 4];
    private Stage5DemoMode2D _mode;
    private double _elapsed;
    private int _dynamicFrame;
    private bool _disposed;

    public Stage5TextureAtlasDemo2D(Scene2D scene, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _sprites = new SpriteStore2D(SpriteCount);
        Renderer = new SpriteRenderer2D(scene, _sprites, resources, options: new SpriteRendererOptions2D
        {
            InitialSpriteCapacity = SpriteCount,
            FramesInFlight = 3
        });
        _atlases = new AtlasManager2D(Renderer.Textures);
        _staticAtlas = BuildStaticAtlas();
        _dynamicAtlas = BuildDynamicAtlas();
        _multiPageAtlas = BuildMultiPageAtlas();
        _staticRegions = _staticAtlas.CaptureRegions().OrderBy(static region => region.Label, StringComparer.Ordinal).ToArray();
        _dynamicRegions = _dynamicAtlas.CaptureRegions().OrderBy(static region => region.Label, StringComparer.Ordinal).ToArray();
        _multiPageRegions = _multiPageAtlas.CaptureRegions().OrderBy(static region => region.PageIndex).ThenBy(static region => region.Label, StringComparer.Ordinal).ToArray();
        CreateSprites();
        _scene.FixedUpdating += OnFixedUpdating;
        ConfigureMode();
        _sprites.PublishSnapshot();
    }

    public SpriteRenderer2D Renderer { get; }
    public SpriteStore2D Sprites => _sprites;
    public AtlasManagerStatistics2D AtlasStatistics => _atlases.GetStatistics();

    public Stage5DemoMode2D Mode
    {
        get => _mode;
        set
        {
            if (_mode == value) return;
            _mode = value;
            ConfigureMode();
            _sprites.PublishSnapshot();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scene.FixedUpdating -= OnFixedUpdating;
        _atlases.Dispose();
        Renderer.Dispose();
        _sprites.Dispose();
    }

    private TextureAtlas2D BuildStaticAtlas()
    {
        var builder = new TextureAtlasBuilder2D();
        for (var index = 0; index < StaticRegionCount; index++)
            builder.Add($"static-{index:D3}", 24, 24, CreatePatternPixels(24, index, softAlpha: true), SpriteAlphaMode2D.Straight);
        return _atlases.BuildStatic("demo-static-mip-atlas", builder, new TextureAtlasOptions2D
        {
            PageWidth = 1024,
            PageHeight = 1024,
            MaximumPages = 1,
            PaddingPixels = 2,
            ExtrusionPixels = 8,
            UvInsetPixels = 0.5f,
            Srgb = true,
            Sampling = SpriteSampling2D.Linear,
            MipPolicy = TextureAtlasMipPolicy2D.Generate,
            MipLevels = 4,
            PackingPolicy = TextureAtlasPackingPolicy2D.BestAreaFitDescending
        }).Atlas;
    }

    private TextureAtlas2D BuildDynamicAtlas()
    {
        var atlas = _atlases.CreateDynamic("demo-dynamic-atlas", new TextureAtlasOptions2D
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
        });
        for (var index = 0; index < DynamicRegionCount; index++)
            atlas.AddRegion(48, 48, CreatePatternPixels(48, index + 700, softAlpha: true), SpriteAlphaMode2D.Straight, label: $"dynamic-{index:D3}");
        return atlas;
    }

    private TextureAtlas2D BuildMultiPageAtlas()
    {
        var builder = new TextureAtlasBuilder2D();
        for (var index = 0; index < MultiPageRegionCount; index++)
            builder.Add($"page-{index:D3}", 60, 60, CreatePatternPixels(60, index + 1_400, softAlpha: false), SpriteAlphaMode2D.Straight);
        return _atlases.BuildStatic("demo-multipage-atlas", builder, new TextureAtlasOptions2D
        {
            PageWidth = 256,
            PageHeight = 256,
            MaximumPages = 8,
            PaddingPixels = 2,
            ExtrusionPixels = 2,
            UvInsetPixels = 0f,
            Srgb = false,
            Sampling = SpriteSampling2D.Nearest,
            MipPolicy = TextureAtlasMipPolicy2D.Disabled,
            PackingPolicy = TextureAtlasPackingPolicy2D.BestAreaFitDescending
        }).Atlas;
    }

    private void CreateSprites()
    {
        for (var index = 0; index < SpriteCount; index++)
        {
            var x = index % 200;
            var y = index / 200;
            var position = new Vector2(-620f + x * 6.2f, -310f + y * 6.2f);
            _basePositions[index] = position;
            _handles[index] = _sprites.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = position,
                Size = new Vector2(5.4f),
                Pivot = new Vector2(0.5f),
                Tint = ColorRgba2D.White,
                Opacity = 0.92f,
                Layer = 0,
                OrderInLayer = index,
                Flags = SpriteFlags2D.Visible
            });
        }
        _scene.Camera.VirtualResolution = new Vector2(1280f, 720f);
        _scene.Camera.Position = Vector2.Zero;
        _scene.Camera.Zoom = 1f;
    }

    private void ConfigureMode()
    {
        _scene.Camera.Position = Vector2.Zero;
        _scene.Camera.Zoom = 1f;
        for (var index = 0; index < SpriteCount; index++)
        {
            var descriptor = SpriteDescriptor2D.Default with { Flags = SpriteFlags2D.None };
            switch (_mode)
            {
                case Stage5DemoMode2D.StaticAtlasBatching:
                    descriptor = (descriptor with
                    {
                        Position = _basePositions[index],
                        Size = new Vector2(5.8f),
                        Pivot = new Vector2(0.5f),
                        Tint = ColorRgba2D.White,
                        Opacity = 0.95f,
                        Layer = 0,
                        OrderInLayer = index,
                        Flags = SpriteFlags2D.Visible
                    }).WithAtlasRegion(_staticRegions[index % _staticRegions.Length]);
                    break;
                case Stage5DemoMode2D.DynamicAtlasUploads:
                    if (index < 4_096)
                    {
                        var column = index % 64;
                        var row = index / 64;
                        descriptor = (descriptor with
                        {
                            Position = new Vector2(-605f + column * 19.2f, -335f + row * 10.6f),
                            Size = new Vector2(17.5f, 9.5f),
                            Pivot = new Vector2(0.5f),
                            Tint = ColorRgba2D.White,
                            Opacity = 0.97f,
                            Layer = 0,
                            OrderInLayer = index,
                            Flags = SpriteFlags2D.Visible
                        }).WithAtlasRegion(_dynamicRegions[index % _dynamicRegions.Length]);
                    }
                    break;
                case Stage5DemoMode2D.MultiPageAndBleed:
                    if (index < 4_608)
                    {
                        var column = index % 96;
                        var row = index / 96;
                        descriptor = (descriptor with
                        {
                            Position = new Vector2(-620f + column * 13.05f, -305f + row * 12.9f),
                            Size = new Vector2(11.8f),
                            Pivot = new Vector2(0.5f),
                            Tint = ColorRgba2D.White,
                            Opacity = 1f,
                            Layer = 0,
                            OrderInLayer = index,
                            Flags = SpriteFlags2D.Visible | SpriteFlags2D.PixelSnap
                        }).WithAtlasRegion(_multiPageRegions[(index / 64) % _multiPageRegions.Length]);
                    }
                    break;
            }
            _sprites.SetDescriptor(_handles[index], descriptor);
        }
    }

    private void OnFixedUpdating(object? sender, SceneFixedUpdateEventArgs2D e)
    {
        _elapsed += e.DeltaSeconds;
        if (_mode == Stage5DemoMode2D.DynamicAtlasUploads) UpdateDynamicRegions();
        var animateCount = _mode == Stage5DemoMode2D.StaticAtlasBatching ? 1_024 : 512;
        for (var index = 0; index < animateCount; index++)
        {
            var descriptor = _sprites.GetDescriptor(_handles[index]);
            if ((descriptor.Flags & SpriteFlags2D.Visible) == 0) continue;
            var phase = (float)_elapsed * (0.42f + (index % 13) * 0.01f) + index * 0.035f;
            var position = _mode == Stage5DemoMode2D.StaticAtlasBatching
                ? _basePositions[index] + new Vector2(MathF.Sin(phase) * 0.45f, MathF.Cos(phase * 1.3f) * 0.45f)
                : descriptor.Position;
            _sprites.SetTransform(_handles[index], position, descriptor.Size, descriptor.Rotation + (float)e.DeltaSeconds * 0.15f, descriptor.Pivot);
        }
        _sprites.PublishSnapshot();
    }

    private void UpdateDynamicRegions()
    {
        for (var update = 0; update < 4; update++)
        {
            var regionIndex = (_dynamicFrame * 4 + update) % _dynamicRegions.Length;
            FillPatternPixels(_dynamicPixels, 48, regionIndex + _dynamicFrame * 11, softAlpha: true);
            _dynamicAtlas.UpdateRegion(_dynamicRegions[regionIndex].Handle, _dynamicPixels, SpriteAlphaMode2D.Straight);
        }
        _dynamicFrame++;
    }

    private static byte[] CreatePatternPixels(int size, int seed, bool softAlpha)
    {
        var result = new byte[checked(size * size * 4)];
        FillPatternPixels(result, size, seed, softAlpha);
        return result;
    }

    private static void FillPatternPixels(Span<byte> result, int size, int seed, bool softAlpha)
    {
        var center = (size - 1) * 0.5f;
        var color = ColorFor(seed);
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var offset = (y * size + x) * 4;
            var stripe = ((x + y + seed) / Math.Max(2, size / 8)) & 1;
            var scale = stripe == 0 ? 1f : 0.58f;
            var dx = (x - center) / Math.Max(1f, center);
            var dy = (y - center) / Math.Max(1f, center);
            var distance = MathF.Sqrt(dx * dx + dy * dy);
            var alpha = softAlpha ? 1f - Math.Clamp((distance - 0.62f) / 0.34f, 0f, 1f) : 1f;
            result[offset] = (byte)Math.Clamp((int)MathF.Round(color.X * scale * 255f), 0, 255);
            result[offset + 1] = (byte)Math.Clamp((int)MathF.Round(color.Y * scale * 255f), 0, 255);
            result[offset + 2] = (byte)Math.Clamp((int)MathF.Round(color.Z * scale * 255f), 0, 255);
            result[offset + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
        }
    }

    private static Vector3 ColorFor(int index)
    {
        var hue = (index * 0.61803398875f) % 1f;
        var h = hue * 6f;
        var sector = (int)MathF.Floor(h);
        var fraction = h - sector;
        const float saturation = 0.72f;
        const float value = 0.98f;
        var p = value * (1f - saturation);
        var q = value * (1f - saturation * fraction);
        var t = value * (1f - saturation * (1f - fraction));
        return (sector % 6) switch
        {
            0 => new Vector3(value, t, p),
            1 => new Vector3(q, value, p),
            2 => new Vector3(p, value, t),
            3 => new Vector3(p, q, value),
            4 => new Vector3(t, p, value),
            _ => new Vector3(value, p, q)
        };
    }
}
