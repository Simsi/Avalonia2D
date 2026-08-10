using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;

namespace Avalonia2D.Demo.Scenes;

public sealed class Stage70SystemsDemo2D : IDisposable
{
    private readonly Scene2D _scene;
    private readonly ComponentWorld2D _components;
    private readonly PhysicsComponentSystem2D _physicsComponents;
    private readonly ShapeScene2D _shapes = new();
    private readonly ShapeRenderer2D _renderer;
    private readonly NodeHandle2D[] _nodes;
    private readonly ShapeHandle2D[] _shapeHandles;
    private readonly SceneSerializer2D _serializer = new();
    private readonly SceneAssetReferenceTable2D _assets = new();
    private bool _serialized;
    private int _serializedBytes;
    private int _componentCount;
    private int _resetRequested;

    public Stage70SystemsDemo2D(Scene2D scene, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _components = new ComponentWorld2D(scene.World);
        Physics = new PhysicsWorld2D(scene.World, new PhysicsWorldOptions2D
        {
            Gravity = new Vector2(0f, 420f),
            VelocityIterations = 8,
            PositionIterations = 4,
            MaxTranslationPerStep = 48f
        }, initialCapacity: 256);
        _physicsComponents = new PhysicsComponentSystem2D(_components, Physics);
        _renderer = new ShapeRenderer2D(scene, _shapes, resources) { LoadOperation = RhiLoadOperation2D.Clear, ClearColor = new ColorRgba2D(0.035f, 0.05f, 0.08f, 1f) };
        scene.Camera.Position = new Vector2(0f, 120f);
        scene.Camera.Zoom = scene.Camera.VirtualResolution.Y / 520f;

        var nodes = new List<NodeHandle2D>();
        var handles = new List<ShapeHandle2D>();
        AddBody("ground", new Vector2(0, 340), new Vector2(760, 34), PhysicsBodyType2D.Static, 0f, new ColorRgba2D(0.16f, 0.22f, 0.30f, 1f), nodes, handles);
        AddBody("left-wall", new Vector2(-380, 130), new Vector2(28, 450), PhysicsBodyType2D.Static, 0f, new ColorRgba2D(0.13f, 0.19f, 0.27f, 1f), nodes, handles);
        AddBody("right-wall", new Vector2(380, 130), new Vector2(28, 450), PhysicsBodyType2D.Static, 0f, new ColorRgba2D(0.13f, 0.19f, 0.27f, 1f), nodes, handles);
        for (var i = 0; i < 96; i++)
        {
            var column = i % 12;
            var row = i / 12;
            var size = new Vector2(22 + i % 3 * 4, 22 + (i + 1) % 3 * 4);
            var color = new ColorRgba2D(0.20f + 0.035f * (i % 5), 0.48f + 0.025f * (i % 4), 0.82f - 0.03f * (i % 6), 1f);
            AddBody($"dynamic-{i:D3}", new Vector2(-230 + column * 42, -260 + row * 38), size, PhysicsBodyType2D.Dynamic, 1f, color, nodes, handles, i * 0.015f);
        }
        _nodes = nodes.ToArray();
        _shapeHandles = handles.ToArray();
        _assets.Set("demo.checker", new StableAssetReference2D("texture", new ResourceKey2D("demo://stage70/checker")));
        _componentCount = _components.Count<PhysicsBodyComponent2D>();
        _shapes.PublishChanges();
    }

    public PhysicsWorld2D Physics { get; }
    public ComponentWorld2D Components => _components;
    public IRhiFrameSource2D FrameSource => _renderer;
    public PhysicsStepStatistics2D PhysicsStatistics => Physics.LastStatistics;
    public PhysicsComponentSynchronizationStatistics2D ComponentSynchronization => _physicsComponents.LastStatistics;
    public int SerializedBytes => Volatile.Read(ref _serializedBytes);
    public int ComponentCount => Volatile.Read(ref _componentCount);

    public void Update(double deltaSeconds)
    {
        if (Interlocked.Exchange(ref _resetRequested, 0) != 0) ResetCore();
        _physicsComponents.Synchronize();
        Volatile.Write(ref _componentCount, _components.Count<PhysicsBodyComponent2D>());
        Physics.Step((float)deltaSeconds);
        // Stage 9.3: shapes are structurally bound to Node2D. Physics publishes changed world slots;
        // ShapeRenderer2D patches only affected retained instances from the world journal.
        _shapes.PublishChanges();
        if (!_serialized && _scene.StepNumber > 2)
        {
            using var stream = new MemoryStream();
            _serializer.Save(_scene, _components, stream, _assets, false);
            Volatile.Write(ref _serializedBytes, checked((int)stream.Length));
            _serialized = true;
        }
    }

    /// <summary>May be called by the Avalonia UI thread; the actual physics mutation is applied by the simulation owner.</summary>
    public void Reset() => Interlocked.Exchange(ref _resetRequested, 1);

    private void ResetCore()
    {
        for (var i = 3; i < _nodes.Length; i++)
        {
            var column = (i - 3) % 12;
            var row = (i - 3) / 12;
            if (_physicsComponents.TryGetBody(_nodes[i], out var body)) Physics.Teleport(body, new Vector2(-230 + column * 42, -260 + row * 38), (i - 3) * 0.015f, true);
        }
    }

    public void Dispose()
    {
        _renderer.Dispose();
        Physics.Dispose();
        _physicsComponents.Dispose();
        _components.Dispose();
    }

    private void AddBody(string name, Vector2 position, Vector2 size, PhysicsBodyType2D type, float mass, ColorRgba2D color, List<NodeHandle2D> nodes, List<ShapeHandle2D> handles, float rotation = 0f)
    {
        var node = _scene.World.CreateNode(name, transform: new Transform2D(position, rotation, Vector2.One, Vector2.Zero)).Handle;
        var component = type == PhysicsBodyType2D.Dynamic ? PhysicsBodyComponent2D.DynamicBox(size, mass) : PhysicsBodyComponent2D.StaticBox(size);
        _components.Set(node, component);
        nodes.Add(node);
        handles.Add(_shapes.Create(new ShapeDescriptor2D
        {
            Kind = ShapeKind2D.RoundedRectangle,
            Node = node,
            Position = Vector2.Zero,
            Size = size,
            Rotation = 0f,
            Pivot = new Vector2(0.5f),
            CornerRadius = MathF.Min(5f, MathF.Min(size.X, size.Y) * 0.2f),
            Fill = color,
            Stroke = new ColorRgba2D(0.82f, 0.9f, 1f, 0.45f),
            StrokeWidth = 1f
        }));
    }
}
