using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Engine;

/// <summary>
/// Lightweight high-level entity handle. Built-in components are O(1) sparse lookups into retained
/// engine stores; custom struct components remain data-oriented in ComponentWorld2D.
/// </summary>
public readonly struct Entity2D : IEquatable<Entity2D>
{
    private readonly Engine2D? _engine;

    internal Entity2D(Engine2D engine, NodeHandle2D node)
    {
        _engine = engine;
        Node = node;
    }

    public NodeHandle2D Node { get; }
    public bool IsValid => _engine is not null && Node.IsValid;
    public bool IsAlive => _engine is not null && _engine.IsEntityAlive(Node);
    public StableEntityId2D StableId => Engine.GetStableEntityId(AliveNode);

    public string? Name
    {
        get => Engine.Advanced.World.GetName(AliveNode);
        set => Engine.Advanced.World.SetName(AliveNode, value);
    }

    public Transform2D Transform
    {
        get => Engine.Advanced.World.GetTransform(AliveNode);
        set => Engine.Advanced.World.SetTransform(AliveNode, value);
    }

    public bool Enabled
    {
        get => Engine.Advanced.World.GetEnabled(AliveNode);
        set => Engine.Advanced.World.SetEnabled(AliveNode, value);
    }

    public Entity2D Parent
    {
        get
        {
            var parent = Engine.Advanced.World.GetParent(AliveNode);
            return parent.IsValid ? Engine.ResolveEntity(parent) : default;
        }
        set => Engine.Advanced.World.SetParent(AliveNode, value.IsValid ? Engine.RequireSameEngine(value) : default);
    }

    public Entity2D CreateChild(string? name = null, Transform2D? transform = null)
        => Engine.CreateEntity(name, this, transform);

    public void Destroy() => Engine.DestroyEntity(this);

    public SpriteComponent2D AddSprite(SpriteDescriptor2D descriptor = default)
        => Engine.AddSprite(this, descriptor);
    public bool HasSprite => Engine.HasSprite(this);
    public SpriteComponent2D Sprite => Engine.GetSprite(this);
    public bool RemoveSprite() => Engine.RemoveSprite(this);

    public TextComponent2D AddText(TextBlockDescriptor2D descriptor)
        => Engine.AddText(this, descriptor);
    public bool HasText => Engine.HasText(this);
    public TextComponent2D Text => Engine.GetText(this);
    public bool RemoveText() => Engine.RemoveText(this);

    public ShapeComponent2D AddShape(ShapeDescriptor2D descriptor)
        => Engine.AddShape(this, descriptor);
    public bool HasShape => Engine.HasShape(this);
    public ShapeComponent2D Shape => Engine.GetShape(this);
    public bool RemoveShape() => Engine.RemoveShape(this);

    public VectorComponent2D AddVector(VectorMeshDescriptor2D descriptor)
        => Engine.AddVector(this, descriptor);
    public bool HasVector => Engine.HasVector(this);
    public VectorComponent2D Vector => Engine.GetVector(this);
    public bool RemoveVector() => Engine.RemoveVector(this);

    public TilemapComponent2D AddTilemap(Tilemap2D tilemap)
        => Engine.AddTilemap(this, tilemap);
    public TilemapComponent2D AddTilemap(TileSet2D tileSet, TilemapOptions2D? options = null)
        => Engine.AddTilemap(this, new Tilemap2D(tileSet, options));
    public bool HasTilemap => Engine.HasTilemap(this);
    public TilemapComponent2D Tilemap => Engine.GetTilemap(this);
    public bool RemoveTilemap() => Engine.RemoveTilemap(this);

    public CameraComponent2D AddCamera(Camera2D? camera = null, bool makePrimary = false)
        => Engine.AddCamera(this, camera, makePrimary);
    public bool HasCamera => Engine.HasCamera(this);
    public CameraComponent2D Camera => Engine.GetCamera(this);
    public bool RemoveCamera() => Engine.RemoveCamera(this);

    public PhysicsComponent2D AddPhysics(PhysicsBodyComponent2D body)
        => Engine.AddPhysics(this, body);
    public bool HasPhysics => Engine.HasPhysics(this);
    public PhysicsComponent2D Physics => Engine.GetPhysics(this);
    public bool RemovePhysics() => Engine.RemovePhysics(this);

    public AnimationComponent2D AddAnimation(AnimationClip2D clip, bool play = true)
        => Engine.AddAnimation(this, clip, play);
    public bool HasAnimation => Engine.HasAnimation(this);
    public AnimationComponent2D Animation => Engine.GetAnimation(this);
    public bool RemoveAnimation() => Engine.RemoveAnimation(this);

    public void Add<T>(T value = default) where T : struct => Engine.AddCustomComponent(this, value);
    public void Set<T>(T value) where T : struct => Engine.SetCustomComponent(this, value);
    public bool Has<T>() where T : struct => Engine.HasCustomComponent<T>(this);
    public T Get<T>() where T : struct => Engine.GetCustomComponent<T>(this);
    public bool Remove<T>() where T : struct => Engine.RemoveCustomComponent<T>(this);

    public bool Equals(Entity2D other) => ReferenceEquals(_engine, other._engine) && Node == other.Node;
    public override bool Equals(object? obj) => obj is Entity2D other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(_engine, Node);
    public static bool operator ==(Entity2D left, Entity2D right) => left.Equals(right);
    public static bool operator !=(Entity2D left, Entity2D right) => !left.Equals(right);
    public override string ToString() => IsValid ? $"entity:{Node}" : "entity:invalid";

    internal Engine2D Owner => Engine;
    private Engine2D Engine => _engine ?? throw new InvalidOperationException("Entity handle is invalid.");
    private NodeHandle2D AliveNode => IsAlive ? Node : throw new InvalidOperationException($"Entity {Node} is stale.");
}
