using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Graphics.Materials;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Particles;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Input;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Demo.Scenes;

/// <summary>
/// Stage 10.1–10.8 showcase: retained core/unified rendering, texture arrays, Text 3.0, materials, sparse worlds,
/// Physics 3.0 retained contact topology and GPU-authoritative particles. The visual probes intentionally mutate
/// retained state while the renderer keeps one graphics pass per view and the physics world preserves manifolds.
/// </summary>
public sealed class Stage101102UnifiedEngineDemo2D : IDisposable
{
    private readonly Engine2D _engine;
    private readonly Entity2D _cameraEntity;
    private readonly Entity2D _movingEntity;
    private EngineStepResult2D _lastStepResult;
    private readonly ShapeComponent2D _valuePatchedShape;
    private readonly VectorComponent2D _valuePatchedVector;
    private readonly TextComponent2D _dynamicText;
    private readonly TextureAtlas2D _arrayAtlas;
    private double _time;
    private bool _ownsSimulation;
    private int _resetRequested;
    private int _lastTextTick = -1;

    public Stage101102UnifiedEngineDemo2D(RhiResourceRegistry2D resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        _engine = Engine2D.CreateBuilder()
            .WithInitialCapacity(256)
            .WithPhysics(new PhysicsWorldOptions2D
            {
                Gravity = new Vector2(0f, 260f),
                VelocityIterations = 8,
                PositionIterations = 4,
                WarmStarting = true,
                CcdIterations = 12,
                CcdSweepSamples = 16,
                MaxTranslationPerStep = 64f
            })
            .AddRenderFeature(static () => new Stage105MaterialFeature2D())
            .AddRenderFeature(static () => new GpuParticleRenderFeature2D(16_384, layer: 70, insertionPoint: RenderFeatureInsertionPoint2D.AfterVectors, orderInLayer: 10, label: "stage108-gpu-particles"))
            .Build();

        _cameraEntity = _engine.Scene.CreateEntity("Stage10 Camera");
        _cameraEntity.AddCamera(new Camera2D
        {
            VirtualResolution = new Vector2(1280f, 720f),
            PixelSnapping = false
        }, makePrimary: true);

        _engine.Scene.CreateEntity("Background").AddShape(new ShapeDescriptor2D
        {
            Kind = ShapeKind2D.RoundedRectangle,
            Position = Vector2.Zero,
            Size = new Vector2(1120f, 610f),
            Pivot = new Vector2(0.5f),
            CornerRadius = 30f,
            Fill = new ColorRgba2D(0.035f, 0.07f, 0.12f, 1f),
            Stroke = new ColorRgba2D(0.12f, 0.26f, 0.42f, 1f),
            StrokeWidth = 3f,
            Layer = -200
        });

        // Create the unified renderer early so the showcase can allocate one retained Texture2DArray
        // atlas pool and then bind its distinct layers to both sprites and tiles.
        Renderer = _engine.CreateRenderer(resources);
        ParticleFeature = FindParticleFeature(Renderer);
        ParticleFeature.Particles.Emitter = new GpuParticleEmitter2D
        {
            Position = new Vector2(0f, 80f),
            Acceleration = new Vector2(0f, 52f),
            MinimumLifetime = .7f, MaximumLifetime = 2.2f,
            MinimumSpeed = 38f, MaximumSpeed = 180f,
            MinimumSize = 2f, MaximumSize = 9f,
            SpawnDirectionRadians = -MathF.PI * .5f,
            SpawnSpreadRadians = MathF.PI * 1.6f,
            StartColor = new ColorRgba2D(.16f, .78f, 1f, .92f),
            EndColor = new ColorRgba2D(1f, .18f, .5f, 0f)
        };
        BuildPhysicsShowcase();
        _arrayAtlas = new TextureAtlas2D(Renderer.Textures, new TextureAtlasOptions2D
        {
            PageWidth = 64,
            PageHeight = 64,
            MaximumPages = 8,
            ArrayLayersPerPool = 8,
            PaddingPixels = 1,
            ExtrusionPixels = 1,
            UvInsetPixels = 0.5f,
            Sampling = SpriteSampling2D.Linear,
            Mutability = TextureAtlasMutability2D.Dynamic,
            Label = "stage10-array-atlas"
        });
        var cyanRegion = _arrayAtlas.GetRegionInfo(_arrayAtlas.AddRegion(60, 60, SolidRgba(60, 60, 28, 176, 242, 255), SpriteAlphaMode2D.Premultiplied, label: "cyan-layer"));
        var magentaRegion = _arrayAtlas.GetRegionInfo(_arrayAtlas.AddRegion(60, 60, SolidRgba(60, 60, 236, 70, 160, 255), SpriteAlphaMode2D.Premultiplied, label: "magenta-layer"));

        var gpuVisualClip = new AnimationClip2D("stage11-high-level-gpu-animation", 3f,
        [
            new AnimationTrack2D(AnimationProperty2D.Rotation,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(-0.18f), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(1.5f, AnimationValue2D.Float(0.18f), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(3f, AnimationValue2D.Float(-0.18f), AnimationInterpolation2D.SmoothStep)
            ]),
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.62f), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(1.5f, AnimationValue2D.Float(1f), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(3f, AnimationValue2D.Float(.62f), AnimationInterpolation2D.SmoothStep)
            ])
        ]);

        for (var index = 0; index < 18; index++)
        {
            var angle = index / 18f * MathF.Tau;
            var position = new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * new Vector2(330f, 205f);
            var entity = _engine.Scene.CreateEntity($"Sprite {index:D2}", transform: new Transform2D(position, -angle * 0.15f, Vector2.One, Vector2.Zero));
            var sprite = SpriteDescriptor2D.Default with
            {
                Position = Vector2.Zero,
                Size = new Vector2(88f, 52f),
                Pivot = new Vector2(0.5f),
                Layer = -20,
                OrderInLayer = index,
                Tint = new ColorRgba2D(0.72f + index * 0.012f, 0.82f, 1f - index * 0.01f, 0.92f)
            };
            entity.AddSprite(sprite.WithAtlasRegion((index & 1) == 0 ? cyanRegion : magentaRegion));
            if (index < 6)
            {
                var animation = entity.AddAnimation(gpuVisualClip);
                animation.Seek((index / 6f) * gpuVisualClip.Duration);
            }
        }

        var vectorPath = new VectorPath2D()
            .MoveTo(new Vector2(0f, -82f))
            .LineTo(new Vector2(25f, -24f))
            .LineTo(new Vector2(86f, -18f))
            .LineTo(new Vector2(38f, 20f))
            .LineTo(new Vector2(54f, 80f))
            .LineTo(new Vector2(0f, 46f))
            .LineTo(new Vector2(-54f, 80f))
            .LineTo(new Vector2(-38f, 20f))
            .LineTo(new Vector2(-86f, -18f))
            .LineTo(new Vector2(-25f, -24f))
            .Close();
        _valuePatchedVector = _engine.Scene.CreateEntity("Unified vector", transform: new Transform2D(new Vector2(0f, 12f), 0.08f, Vector2.One, Vector2.Zero)).AddVector(new VectorMeshDescriptor2D
        {
            Mesh = VectorPathTessellator2D.Fill(vectorPath, VectorFillRule2D.NonZero, .2f, antialiasFringe: 1.1f),
            Paint = VectorPaint2D.Radial(Vector2.Zero, 95f, new ColorRgba2D(1f, .9f, .18f, .96f), new ColorRgba2D(.95f, .16f, .55f, .88f)),
            Layer = 0
        });

        _movingEntity = _engine.Scene.CreateEntity("Node-bound overlay", transform: Transform2D.Identity);
        _valuePatchedShape = _movingEntity.AddShape(new ShapeDescriptor2D
        {
            Kind = ShapeKind2D.RoundedRectangle,
            Position = Vector2.Zero,
            Size = new Vector2(310f, 128f),
            Pivot = new Vector2(0.5f),
            CornerRadius = 22f,
            Fill = new ColorRgba2D(1f, 0.25f, 0.12f, 0.34f),
            Stroke = new ColorRgba2D(1f, 0.72f, 0.35f, 0.95f),
            StrokeWidth = 4f,
            Layer = 40
        });

        _engine.Scene.CreateEntity("Foreground marker", transform: new Transform2D(new Vector2(0f, -245f), 0f, Vector2.One, Vector2.Zero)).AddShape(new ShapeDescriptor2D
        {
            Kind = ShapeKind2D.Ellipse,
            Position = Vector2.Zero,
            Size = new Vector2(90f),
            Pivot = new Vector2(0.5f),
            Fill = new ColorRgba2D(0.35f, 1f, 0.65f, 0.88f),
            Layer = 120
        });

        var font = Stage68DemoFontFactory2D.Create();
        for (var row = 0; row < 6; row++)
        {
            _engine.Scene.CreateEntity($"Static retained text {row}").AddText(new TextBlockDescriptor2D
            {
                Spans = [new TextSpan2D("RETAINED CORE", font, new ColorRgba2D(.44f, .72f, 1f, .82f))],
                Position = new Vector2(-520f, -270f + row * 42f),
                FontSize = 22f,
                Layer = 150,
                OrderInLayer = row
            });
        }
        _dynamicText = _engine.Scene.CreateEntity("Dynamic retained text").AddText(new TextBlockDescriptor2D
        {
            Spans =
            [
                new TextSpan2D("ARRAY TEXT ", font, new ColorRgba2D(.72f, .95f, 1f, 1f)),
                new TextSpan2D("0", font, new ColorRgba2D(1f, .72f, .34f, 1f))
            ],
            Position = new Vector2(270f, 250f),
            FontSize = 28f,
            Effect = new TextEffect2D(new ColorRgba2D(.08f, .18f, .32f, .95f), 1.4f, new ColorRgba2D(0f, 0f, 0f, .55f), new Vector2(2f, 2f), .35f),
            Layer = 200,
            OrderInLayer = 0
        });

        var tileSet = new TileSet2D();
        tileSet.Set((new TileDefinition2D
        {
            TileId = 1,
            Texture = cyanRegion.PageTexture,
            Tint = new ColorRgba2D(.35f, .62f, .92f, .72f),
            Animation = new TileAnimation2D(2, 2.5f, Vector2.Zero, magentaRegion.TextureLayer - cyanRegion.TextureLayer)
        }).WithAtlasRegion(cyanRegion));
        tileSet.Set((new TileDefinition2D
        {
            TileId = 2,
            Texture = magentaRegion.PageTexture,
            Tint = new ColorRgba2D(.72f, .34f, .78f, .72f)
        }).WithAtlasRegion(magentaRegion));
        var tilemap = _engine.Scene.CreateEntity(
            "Unified tilemap",
            transform: new Transform2D(new Vector2(-336f, -192f), 0f, Vector2.One, Vector2.Zero))
            .AddTilemap(tileSet, new TilemapOptions2D
            {
                ChunkSize = 16,
                TileSize = new Vector2(48f),
                Projection = TilemapProjectionKind2D.Orthogonal
            });
        tilemap.RenderLayer = -80;
        var tileLayer = tilemap.AddLayer("Unified floor", 0, TileChunkMode2D.StaticRetained);
        var writes = new TileWrite2D[14 * 8];
        var writeIndex = 0;
        for (var y = 0; y < 8; y++)
        for (var x = 0; x < 14; x++)
            writes[writeIndex++] = new TileWrite2D(x, y, new TileCell2D(((x + y) & 1) == 0 ? 1 : 2));
        tilemap.SetTiles(tileLayer, writes);
        // Sparse huge-world sentinels allocate only two remote chunks; there is no dense coordinate walk.
        tilemap.SetTile(tileLayer, 1_000_000_000L, -1_000_000_000L, new TileCell2D(1));
        tilemap.SetTile(tileLayer, -1_000_000_000L, 1_000_000_000L, new TileCell2D(2));

        _engine.ReleaseSimulationOwnership();
    }

    public EngineRenderer2D Renderer { get; }
    public GpuParticleRenderFeature2D ParticleFeature { get; }
    public IRhiFrameSource2D FrameSource => Renderer;
    public UnifiedRenderStatistics2D Statistics => Renderer.Statistics;
    public TilemapRendererStatistics2D TilemapStatistics => Renderer.Tilemaps.Length == 0 ? default : Renderer.Tilemaps[0].LastStatistics;
    public GpuParticleStatistics2D ParticleStatistics => ParticleFeature.Particles.Statistics;
    public PhysicsStepStatistics2D PhysicsStatistics => _engine.Advanced.Physics.LastStatistics;
    public long StepNumber => _engine.Advanced.Scene.StepNumber;
    public EngineStepResult2D LastStepResult => _lastStepResult;

    public void Update(double deltaSeconds, InputSnapshot2D input)
    {
        if (!_ownsSimulation)
        {
            _engine.ClaimSimulationOwnership();
            _ownsSimulation = true;
        }
        if (Interlocked.Exchange(ref _resetRequested, 0) != 0) _time = 0d;
        _time += deltaSeconds;
        var t = (float)_time;
        _movingEntity.Transform = new Transform2D(
            new Vector2(MathF.Sin(t * 0.8f) * 215f, MathF.Cos(t * 1.1f) * 95f),
            MathF.Sin(t * 0.55f) * 0.22f,
            Vector2.One,
            Vector2.Zero);
        _cameraEntity.Transform = new Transform2D(
            new Vector2(MathF.Sin(t * 0.31f) * 34f, MathF.Cos(t * 0.27f) * 22f),
            MathF.Sin(t * 0.19f) * 0.025f,
            Vector2.One,
            Vector2.Zero);

        // Stage 10.1 hot-path probes: these are value-only mutations and therefore must not rebuild
        // global ordering. Only the touched retained shape/vector/text slots are repacked/uploaded.
        var shape = _valuePatchedShape.Descriptor;
        _valuePatchedShape.Descriptor = shape with
        {
            Fill = new ColorRgba2D(.82f + .16f * MathF.Sin(t), .19f, .08f, .34f),
            StrokeWidth = 3f + MathF.Sin(t * 1.7f) * .75f
        };
        var vector = _valuePatchedVector.Descriptor;
        _valuePatchedVector.Descriptor = vector with { Transform = Matrix3x2.CreateRotation(t * .18f) };

        // Text 3.0 probe: position/style/effect change every step but must reuse shaping/layout.
        // Only the low-frequency digit edit changes ContentRevision and is allowed to re-shape.
        var text = _dynamicText.Descriptor;
        var pulse = .5f + .5f * MathF.Sin(t * 2.1f);
        var textTick = (int)Math.Floor(_time * .5d);
        var spans = text.Spans;
        if (textTick != _lastTextTick)
        {
            _lastTextTick = textTick;
            spans =
            [
                new TextSpan2D(text.Spans[0].Text, text.Spans[0].Font, text.Spans[0].Color),
                new TextSpan2D($"{textTick % 10}", text.Spans[1].Font, text.Spans[1].Color)
            ];
        }
        _dynamicText.Descriptor = text with
        {
            Spans = spans,
            Position = new Vector2(270f + MathF.Sin(t * .7f) * 22f, 250f + MathF.Cos(t * .9f) * 10f),
            Effect = text.Effect with
            {
                OutlineColor = new ColorRgba2D(.08f + .12f * pulse, .18f, .32f, .95f),
                ShadowOffsetPixels = new Vector2(1.5f + pulse * 2f, 2f)
            }
        };
        _lastStepResult = _engine.Step(deltaSeconds, input);
    }

    public void RequestReset() => Interlocked.Exchange(ref _resetRequested, 1);

    /// <summary>Must execute on the current simulation owner thread.</summary>
    public void ReleaseSimulationOwnership()
    {
        if (!_ownsSimulation) return;
        _engine.ReleaseSimulationOwnership();
        _ownsSimulation = false;
    }

    public void Dispose()
    {
        _arrayAtlas.Dispose();
        Renderer.Dispose();
        _engine.Dispose();
    }


    private void BuildPhysicsShowcase()
    {
        AddPhysicsBox("Physics floor", new Vector2(0f, 292f), new Vector2(760f, 28f), PhysicsBodyComponent2D.StaticBox(new Vector2(760f, 28f)), new ColorRgba2D(.15f, .22f, .31f, .72f), 20);
        for (var i = 0; i < 7; i++)
        {
            var position = new Vector2(-175f + i * 58f, 105f - (i % 3) * 48f);
            var size = new Vector2(42f + (i & 1) * 8f, 34f);
            var body = PhysicsBodyComponent2D.DynamicBox(size, 1f) with { InitialAngularVelocity = (i - 3) * .12f };
            AddPhysicsBox($"Physics box {i}", position, size, body, new ColorRgba2D(.22f, .54f + i * .025f, .88f, .76f), 21);
        }

        var rotorSize = new Vector2(150f, 16f);
        var rotor = PhysicsBodyComponent2D.DynamicBox(rotorSize, 1f) with
        {
            InitialAngularVelocity = 7.5f,
            GravityScale = 0f,
            Continuous = true,
            LinearDamping = .02f,
            AngularDamping = .01f
        };
        AddPhysicsBox("Rotational CCD rotor", new Vector2(390f, -115f), rotorSize, rotor, new ColorRgba2D(1f, .54f, .16f, .82f), 22);
        var blocker = _engine.Scene.CreateEntity("Rotational CCD blocker", transform: new Transform2D(new Vector2(455f, -115f), 0f, Vector2.One, Vector2.Zero));
        blocker.AddShape(new ShapeDescriptor2D { Kind = ShapeKind2D.Ellipse, Position = Vector2.Zero, Size = new Vector2(34f), Pivot = new Vector2(.5f), Fill = new ColorRgba2D(1f, .24f, .4f, .92f), Layer = 23 });
        blocker.AddPhysics(PhysicsBodyComponent2D.StaticCircle(17f));
    }

    private void AddPhysicsBox(string name, Vector2 position, Vector2 size, PhysicsBodyComponent2D body, ColorRgba2D color, int layer)
    {
        var entity = _engine.Scene.CreateEntity(name, transform: new Transform2D(position, 0f, Vector2.One, Vector2.Zero));
        entity.AddShape(new ShapeDescriptor2D
        {
            Kind = ShapeKind2D.RoundedRectangle, Position = Vector2.Zero, Size = size, Pivot = new Vector2(.5f), CornerRadius = 5f,
            Fill = color, Stroke = new ColorRgba2D(.75f, .9f, 1f, .55f), StrokeWidth = 1.5f, Layer = layer
        });
        entity.AddPhysics(body);
    }

    private static GpuParticleRenderFeature2D FindParticleFeature(EngineRenderer2D renderer)
    {
        foreach (var feature in renderer.RenderFeatures)
            if (feature is GpuParticleRenderFeature2D particles) return particles;
        throw new InvalidOperationException("Stage 10.8 GPU particle render feature was not initialized.");
    }

    private static byte[] SolidRgba(int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[checked(width * height * 4)];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = r;
            pixels[offset + 1] = g;
            pixels[offset + 2] = b;
            pixels[offset + 3] = a;
        }
        return pixels;
    }

    private sealed class Stage105MaterialFeature2D()
        : RenderFeature2D(layer: 90, insertionPoint: RenderFeatureInsertionPoint2D.AfterVectors, orderInLayer: 0, label: "stage105-material-feature")
    {
        private Material2D? _material;
        private MaterialBinding2D? _binding;

        protected override void OnInitialize(in RenderFeatureInitializationContext2D context)
        {
            var shader = new ShaderAsset2D(
                "#version 300 es\nvoid main(){ vec2 p=gl_VertexID==0?vec2(-0.92,0.72):(gl_VertexID==1?vec2(-0.72,0.72):vec2(-0.82,0.90)); gl_Position=vec4(p,0,1); }",
                "#version 300 es\nprecision highp float; out vec4 c; void main(){ c=vec4(0.16,0.95,0.72,0.92); }",
                "stage105-demo-material");
            _material = new Material2D(context.Resources, new MaterialPipelineAsset2D(shader, Array.Empty<RhiVertexBufferLayout2D>(), label: "stage105-demo-material"));
            _binding = _material.CreateBinding(new MaterialParameterBlock2D(label: "stage105-demo-binding"));
        }

        protected override void OnRecord(RhiRenderPassEncoder2D pass, in RenderFeatureViewContext2D context)
        {
            _binding!.Apply(pass);
            pass.Draw(3);
        }

        protected override void OnDispose()
        {
            _binding?.Dispose();
            _material?.Dispose();
            _binding = null;
            _material = null;
        }
    }

}
