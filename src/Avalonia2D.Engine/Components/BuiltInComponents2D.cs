using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Engine;

public readonly struct SpriteComponent2D
{
    private readonly Engine2D _engine;
    internal SpriteComponent2D(Engine2D engine, NodeHandle2D node, SpriteHandle2D handle) { _engine = engine; EntityNode = node; Handle = handle; }
    public NodeHandle2D EntityNode { get; }
    public SpriteHandle2D Handle { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.Advanced.Sprites.IsAlive(Handle);
    public SpriteDescriptor2D Descriptor
    {
        get => Store.GetDescriptor(Handle);
        set
        {
            var descriptor = value == default ? SpriteDescriptor2D.Default : value;
            Store.SetDescriptor(Handle, descriptor with { Node = EntityNode });
        }
    }
    public Vector2 Position { get => Descriptor.Position; set => Store.SetPosition(Handle, value); }
    public Vector2 Size { get => Descriptor.Size; set => Store.SetSize(Handle, value); }
    public float Rotation { get => Descriptor.Rotation; set => Store.SetRotation(Handle, value); }
    public Vector2 Pivot { get => Descriptor.Pivot; set => Store.SetPivot(Handle, value); }
    public SpriteUvRect2D UvRect { get => Descriptor.UvRect; set => Store.SetUvRect(Handle, value); }
    public ColorRgba2D Tint { get => Descriptor.Tint; set => Store.SetTint(Handle, value); }
    public float Opacity { get => Descriptor.Opacity; set => Store.SetOpacity(Handle, value); }
    public int Layer { get => Descriptor.Layer; set => Store.SetLayerOrder(Handle, value, Descriptor.OrderInLayer); }
    public int OrderInLayer { get => Descriptor.OrderInLayer; set => Store.SetLayerOrder(Handle, Descriptor.Layer, value); }
    public SpriteTextureHandle2D Texture { get => Descriptor.Texture; set => Store.SetTexture(Handle, value, Descriptor.TextureLayer, Descriptor.Sampling); }
    public int TextureLayer { get => Descriptor.TextureLayer; set => Store.SetTexture(Handle, Descriptor.Texture, value, Descriptor.Sampling); }
    public SpriteSampling2D Sampling { get => Descriptor.Sampling; set => Store.SetTexture(Handle, Descriptor.Texture, Descriptor.TextureLayer, value); }
    public SpriteFlags2D Flags { get => Descriptor.Flags; set => Store.SetFlags(Handle, value); }
    public void SetTransform(Vector2 position, Vector2 size, float rotation = 0f, Vector2? pivot = null) => Store.SetTransform(Handle, position, size, rotation, pivot ?? new Vector2(0.5f));
    public void Destroy() => _engine.RemoveSprite(_engine.ResolveEntity(EntityNode));
    private SpriteStore2D Store => IsAlive ? _engine.Advanced.Sprites : throw new InvalidOperationException("Sprite component is stale.");
}

public readonly struct TextComponent2D
{
    private readonly Engine2D _engine;
    internal TextComponent2D(Engine2D engine, NodeHandle2D node, TextBlockHandle2D handle) { _engine = engine; EntityNode = node; Handle = handle; }
    public NodeHandle2D EntityNode { get; }
    public TextBlockHandle2D Handle { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.Advanced.Text.IsAlive(Handle);
    public TextBlockDescriptor2D Descriptor
    {
        get { _engine.EnsureSimulationOwner(); return Scene.Get(Handle); }
        set { _engine.EnsureSimulationOwner(); Scene.Update(Handle, value with { Node = EntityNode }); }
    }
    public void Destroy() => _engine.RemoveText(_engine.ResolveEntity(EntityNode));
    private TextScene2D Scene => IsAlive ? _engine.Advanced.Text : throw new InvalidOperationException("Text component is stale.");
}

public readonly struct ShapeComponent2D
{
    private readonly Engine2D _engine;
    internal ShapeComponent2D(Engine2D engine, NodeHandle2D node, ShapeHandle2D handle) { _engine = engine; EntityNode = node; Handle = handle; }
    public NodeHandle2D EntityNode { get; }
    public ShapeHandle2D Handle { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.Advanced.Shapes.IsAlive(Handle);
    public ShapeDescriptor2D Descriptor
    {
        get { _engine.EnsureSimulationOwner(); return Scene.Get(Handle); }
        set { _engine.EnsureSimulationOwner(); Scene.Update(Handle, value with { Node = EntityNode }); }
    }
    public void Destroy() => _engine.RemoveShape(_engine.ResolveEntity(EntityNode));
    private ShapeScene2D Scene => IsAlive ? _engine.Advanced.Shapes : throw new InvalidOperationException("Shape component is stale.");
}

public readonly struct VectorComponent2D
{
    private readonly Engine2D _engine;
    internal VectorComponent2D(Engine2D engine, NodeHandle2D node, VectorMeshHandle2D handle) { _engine = engine; EntityNode = node; Handle = handle; }
    public NodeHandle2D EntityNode { get; }
    public VectorMeshHandle2D Handle { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.Advanced.Vectors.IsAlive(Handle);
    public VectorMeshDescriptor2D Descriptor
    {
        get { _engine.EnsureSimulationOwner(); return Scene.Get(Handle); }
        set { _engine.EnsureSimulationOwner(); Scene.Update(Handle, value with { Node = EntityNode }); }
    }
    public void Destroy() => _engine.RemoveVector(_engine.ResolveEntity(EntityNode));
    private VectorScene2D Scene => IsAlive ? _engine.Advanced.Vectors : throw new InvalidOperationException("Vector component is stale.");
}

public readonly struct TilemapComponent2D
{
    private readonly Engine2D _engine;
    internal TilemapComponent2D(Engine2D engine, NodeHandle2D node, Tilemap2D tilemap) { _engine = engine; EntityNode = node; Value = tilemap; }
    public NodeHandle2D EntityNode { get; }
    public Tilemap2D Value { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.HasTilemap(_engine.ResolveEntity(EntityNode));
    public int RenderLayer { get => Require().RenderLayer; set => Require().SetRenderLayer(value); }
    public int AddLayer(string name, int order = 0, TileChunkMode2D mode = TileChunkMode2D.StaticRetained) => Require().AddLayer(name, order, mode);
    public void SetTile(int layerId, long x, long y, TileCell2D cell) => Require().SetTile(layerId, x, y, cell);
    public int SetTiles(int layerId, ReadOnlySpan<TileWrite2D> writes) => Require().SetTiles(layerId, writes);
    public void Destroy() => _engine.RemoveTilemap(_engine.ResolveEntity(EntityNode));
    private Tilemap2D Require()
    {
        _engine.EnsureSimulationOwner();
        return IsAlive ? Value : throw new InvalidOperationException("Tilemap component is stale.");
    }
}

public readonly struct CameraComponent2D
{
    private readonly Engine2D _engine;
    internal CameraComponent2D(Engine2D engine, NodeHandle2D node, Camera2D camera) { _engine = engine; EntityNode = node; Value = camera; }
    public NodeHandle2D EntityNode { get; }
    public Camera2D Value { get; }
    internal Engine2D Owner => _engine;
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.HasCamera(_engine.ResolveEntity(EntityNode));
    public bool IsPrimary => IsAlive && ReferenceEquals(Value, _engine.Advanced.Scene.Camera);
    public void MakePrimary() { _engine.EnsureSimulationOwner(); _engine.SetPrimaryCamera(this); }
    public void Destroy() => _engine.RemoveCamera(_engine.ResolveEntity(EntityNode));
}

public readonly struct PhysicsComponent2D
{
    private readonly Engine2D _engine;
    internal PhysicsComponent2D(Engine2D engine, NodeHandle2D node) { _engine = engine; EntityNode = node; }
    public NodeHandle2D EntityNode { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.Advanced.Components.Has<PhysicsBodyComponent2D>(EntityNode);
    public PhysicsBodyComponent2D Descriptor { get => Components.Get<PhysicsBodyComponent2D>(EntityNode); set => Components.Set(EntityNode, value); }
    public void Destroy() => _engine.RemovePhysics(_engine.ResolveEntity(EntityNode));
    private Avalonia2D.Scene.Composition.ComponentWorld2D Components => IsAlive ? _engine.Advanced.Components : throw new InvalidOperationException("Physics component is stale.");
}

public readonly struct AnimationComponent2D
{
    private readonly Engine2D _engine;
    internal AnimationComponent2D(Engine2D engine, NodeHandle2D node, VisualAnimationPlayer2D player) { _engine = engine; EntityNode = node; Player = player; }
    public NodeHandle2D EntityNode { get; }
    public VisualAnimationPlayer2D Player { get; }
    public bool IsAlive => _engine.IsEntityAlive(EntityNode) && _engine.HasAnimation(_engine.ResolveEntity(EntityNode));
    public bool IsPlaying => Require().IsPlaying;
    public float Speed { get => Require().Speed; set => Require().Speed = value; }
    public void Play(AnimationClip2D clip, float startTime = 0f) => Require().Play(clip, startTime);
    public void CrossFade(AnimationClip2D clip, float duration, float startTime = 0f, AnimationPropertyMask2D mask = AnimationPropertyMask2D.AllVisual)
        => Require().CrossFade(clip, duration, startTime, mask);
    public void Stop() => Require().Stop();
    public void Seek(float time) => Require().Seek(time);
    public void Destroy() => _engine.RemoveAnimation(_engine.ResolveEntity(EntityNode));
    private VisualAnimationPlayer2D Require()
    {
        _engine.EnsureSimulationOwner();
        return IsAlive ? Player : throw new InvalidOperationException("Animation component is stale.");
    }
}
