using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Engine;

internal readonly record struct EngineTilemapBinding2D(NodeHandle2D Node, Tilemap2D Tilemap);

internal sealed class EngineComponentRegistry2D
{
    private readonly Engine2D _engine;
    private readonly object _tilemapGate = new();
    private NodeHandle2D[] _nodes;
    private SpriteHandle2D[] _sprites;
    private TextBlockHandle2D[] _texts;
    private ShapeHandle2D[] _shapes;
    private VectorMeshHandle2D[] _vectors;
    private Tilemap2D?[] _tilemaps;
    private Camera2D?[] _cameras;
    private readonly Dictionary<Camera2D, NodeHandle2D> _cameraNodes = new();
    private VisualAnimationPlayer2D?[] _animations;
    private int[] _animationDenseBySlot;
    private AnimationEntry[] _animationDense;
    private int _animationCount;
    private int[] _tilemapDenseBySlot;
    private EngineTilemapBinding2D[] _tilemapDense;
    private int _tilemapCount;
    private readonly WorldChange2D[] _worldChanges;
    private long _observedWorldChangeVersion;
    private long _topologyVersion;
    private long _tilemapTopologyVersion;

    public EngineComponentRegistry2D(Engine2D engine, int initialCapacity, int worldChangeScratchCapacity = 4096)
    {
        _engine = engine;
        var capacity = RoundCapacity(initialCapacity);
        _nodes = new NodeHandle2D[capacity];
        _sprites = new SpriteHandle2D[capacity];
        _texts = new TextBlockHandle2D[capacity];
        _shapes = new ShapeHandle2D[capacity];
        _vectors = new VectorMeshHandle2D[capacity];
        _tilemaps = new Tilemap2D?[capacity];
        _cameras = new Camera2D?[capacity];
        _animations = new VisualAnimationPlayer2D?[capacity];
        _animationDenseBySlot = CreateSparse(capacity);
        _animationDense = new AnimationEntry[Math.Max(16, capacity / 4)];
        _tilemapDenseBySlot = CreateSparse(capacity);
        _tilemapDense = new EngineTilemapBinding2D[Math.Max(8, capacity / 8)];
        _worldChanges = new WorldChange2D[Math.Max(64, worldChangeScratchCapacity)];
        _observedWorldChangeVersion = engine.Advanced.World.ChangeVersion;
    }

    public long TopologyVersion => Volatile.Read(ref _topologyVersion);
    public long TilemapTopologyVersion => Volatile.Read(ref _tilemapTopologyVersion);
    public int AnimationCount => _animationCount;
    public int TilemapCount => _tilemapCount;

    public SpriteHandle2D AddSprite(NodeHandle2D node, SpriteDescriptor2D descriptor)
    {
        EnsureNode(node);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_sprites[node.Index].IsValid && _engine.Advanced.Sprites.IsAlive(_sprites[node.Index]))
            throw new InvalidOperationException($"Entity {node} already has a Sprite component.");
        var value = descriptor == default ? SpriteDescriptor2D.Default : descriptor;
        var handle = _engine.Advanced.Sprites.CreateHandle(value with { Node = node });
        _sprites[node.Index] = handle;
        TopologyChanged();
        return handle;
    }

    public bool HasSprite(NodeHandle2D node)
        => IsCurrent(node) && _sprites[node.Index].IsValid && _engine.Advanced.Sprites.IsAlive(_sprites[node.Index]);

    public SpriteHandle2D GetSprite(NodeHandle2D node)
        => HasSprite(node) ? _sprites[node.Index] : throw Missing(node, "Sprite");

    public bool RemoveSprite(NodeHandle2D node)
    {
        if (!IsCurrent(node)) return false;
        var handle = _sprites[node.Index];
        if (!handle.IsValid) return false;
        _sprites[node.Index] = default;
        var removed = _engine.Advanced.Sprites.IsAlive(handle);
        if (removed) _engine.Advanced.Sprites.Destroy(handle);
        if (removed) TopologyChanged();
        RemoveAnimation(node);
        return removed;
    }

    public TextBlockHandle2D AddText(NodeHandle2D node, TextBlockDescriptor2D descriptor)
    {
        EnsureNode(node);
        ArgumentNullException.ThrowIfNull(descriptor);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_texts[node.Index].IsValid && _engine.Advanced.Text.IsAlive(_texts[node.Index]))
            throw new InvalidOperationException($"Entity {node} already has a Text component.");
        var handle = _engine.Advanced.Text.Create(descriptor with { Node = node });
        _texts[node.Index] = handle;
        TopologyChanged();
        return handle;
    }

    public bool HasText(NodeHandle2D node) => IsCurrent(node) && _texts[node.Index].IsValid && _engine.Advanced.Text.IsAlive(_texts[node.Index]);
    public TextBlockHandle2D GetText(NodeHandle2D node) => HasText(node) ? _texts[node.Index] : throw Missing(node, "Text");
    public bool RemoveText(NodeHandle2D node)
    {
        if (!IsCurrent(node)) return false;
        var handle = _texts[node.Index];
        if (!handle.IsValid) return false;
        _texts[node.Index] = default;
        var removed = _engine.Advanced.Text.Destroy(handle);
        if (removed) TopologyChanged();
        return removed;
    }

    public ShapeHandle2D AddShape(NodeHandle2D node, ShapeDescriptor2D descriptor)
    {
        EnsureNode(node);
        ArgumentNullException.ThrowIfNull(descriptor);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_shapes[node.Index].IsValid && _engine.Advanced.Shapes.IsAlive(_shapes[node.Index]))
            throw new InvalidOperationException($"Entity {node} already has a Shape component.");
        var handle = _engine.Advanced.Shapes.Create(descriptor with { Node = node });
        _shapes[node.Index] = handle;
        TopologyChanged();
        return handle;
    }

    public bool HasShape(NodeHandle2D node) => IsCurrent(node) && _shapes[node.Index].IsValid && _engine.Advanced.Shapes.IsAlive(_shapes[node.Index]);
    public ShapeHandle2D GetShape(NodeHandle2D node) => HasShape(node) ? _shapes[node.Index] : throw Missing(node, "Shape");
    public bool RemoveShape(NodeHandle2D node)
    {
        if (!IsCurrent(node)) return false;
        var handle = _shapes[node.Index];
        if (!handle.IsValid) return false;
        _shapes[node.Index] = default;
        var removed = _engine.Advanced.Shapes.Destroy(handle);
        if (removed) TopologyChanged();
        return removed;
    }

    public VectorMeshHandle2D AddVector(NodeHandle2D node, VectorMeshDescriptor2D descriptor)
    {
        EnsureNode(node);
        ArgumentNullException.ThrowIfNull(descriptor);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_vectors[node.Index].IsValid && _engine.Advanced.Vectors.IsAlive(_vectors[node.Index]))
            throw new InvalidOperationException($"Entity {node} already has a Vector component.");
        var handle = _engine.Advanced.Vectors.Create(descriptor with { Node = node });
        _vectors[node.Index] = handle;
        TopologyChanged();
        return handle;
    }

    public bool HasVector(NodeHandle2D node) => IsCurrent(node) && _vectors[node.Index].IsValid && _engine.Advanced.Vectors.IsAlive(_vectors[node.Index]);
    public VectorMeshHandle2D GetVector(NodeHandle2D node) => HasVector(node) ? _vectors[node.Index] : throw Missing(node, "Vector");
    public bool RemoveVector(NodeHandle2D node)
    {
        if (!IsCurrent(node)) return false;
        var handle = _vectors[node.Index];
        if (!handle.IsValid) return false;
        _vectors[node.Index] = default;
        var removed = _engine.Advanced.Vectors.Destroy(handle);
        if (removed) TopologyChanged();
        return removed;
    }

    public Tilemap2D AddTilemap(NodeHandle2D node, Tilemap2D tilemap)
    {
        EnsureNode(node);
        ArgumentNullException.ThrowIfNull(tilemap);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_tilemaps[node.Index] is not null) throw new InvalidOperationException($"Entity {node} already has a Tilemap component.");
        lock (_tilemapGate)
        {
            _tilemaps[node.Index] = tilemap;
            AddTilemapDense(node, tilemap);
        }
        TopologyChanged(tilemapTopologyChanged: true);
        return tilemap;
    }

    public bool HasTilemap(NodeHandle2D node) => IsCurrent(node) && _tilemaps[node.Index] is not null;
    public Tilemap2D GetTilemap(NodeHandle2D node) => HasTilemap(node) ? _tilemaps[node.Index]! : throw Missing(node, "Tilemap");
    public bool RemoveTilemap(NodeHandle2D node)
    {
        if (!IsCurrent(node) || _tilemaps[node.Index] is null) return false;
        lock (_tilemapGate)
        {
            _tilemaps[node.Index] = null;
            RemoveTilemapDense(node.Index);
        }
        TopologyChanged(tilemapTopologyChanged: true);
        return true;
    }

    public Camera2D AddCamera(NodeHandle2D node, Camera2D? camera)
    {
        EnsureNode(node);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_cameras[node.Index] is not null) throw new InvalidOperationException($"Entity {node} already has a Camera component.");
        camera ??= new Camera2D();
        if (_cameraNodes.ContainsKey(camera)) throw new InvalidOperationException("A Camera2D instance can be structurally attached to only one entity.");
        _cameras[node.Index] = camera;
        _cameraNodes.Add(camera, node);
        TopologyChanged();
        return camera;
    }

    public bool HasCamera(NodeHandle2D node) => IsCurrent(node) && _cameras[node.Index] is not null;
    public Camera2D GetCamera(NodeHandle2D node) => HasCamera(node) ? _cameras[node.Index]! : throw Missing(node, "Camera");
    public bool TryGetCameraNode(Camera2D camera, out NodeHandle2D node)
    {
        ArgumentNullException.ThrowIfNull(camera);
        return _cameraNodes.TryGetValue(camera, out node) && IsCurrent(node);
    }
    public bool RemoveCamera(NodeHandle2D node)
    {
        if (!IsCurrent(node) || _cameras[node.Index] is null) return false;
        var camera = _cameras[node.Index]!;
        _cameras[node.Index] = null;
        _cameraNodes.Remove(camera);
        if (ReferenceEquals(camera, _engine.Advanced.Scene.Camera)) _engine.ResetPrimaryCamera();
        TopologyChanged();
        return true;
    }

    public VisualAnimationPlayer2D AddAnimation(NodeHandle2D node, AnimationClip2D clip, bool play)
    {
        EnsureNode(node);
        ArgumentNullException.ThrowIfNull(clip);
        EnsureSlot(node.Index + 1);
        TrackNode(node);
        if (_animations[node.Index] is not null) throw new InvalidOperationException($"Entity {node} already has an Animation component.");
        var sprite = GetSprite(node);
        var player = _engine.Advanced.Sprites.VisualAnimations.CreatePlayer(sprite, clip, play);
        _animations[node.Index] = player;
        AddAnimationDense(node, player);
        TopologyChanged();
        return player;
    }

    public bool HasAnimation(NodeHandle2D node) => IsCurrent(node) && _animations[node.Index] is not null;
    public VisualAnimationPlayer2D GetAnimation(NodeHandle2D node) => HasAnimation(node) ? _animations[node.Index]! : throw Missing(node, "Animation");
    public bool RemoveAnimation(NodeHandle2D node)
    {
        if (!IsCurrent(node) || _animations[node.Index] is null) return false;
        _animations[node.Index]!.Destroy();
        _animations[node.Index] = null;
        RemoveAnimationDense(node.Index);
        TopologyChanged();
        return true;
    }

    public void UpdateAnimations(float deltaSeconds)
    {
        _ = deltaSeconds; // visual playback uses the monotonic render clock; simulation only dispatches subscribed events.
        _engine.Advanced.Sprites.VisualAnimations.DispatchEvents();
    }

    public EngineTilemapBinding2D[] CaptureTilemapBindings()
    {
        lock (_tilemapGate)
        {
            var result = new EngineTilemapBinding2D[_tilemapCount];
            Array.Copy(_tilemapDense, result, _tilemapCount);
            return result;
        }
    }

    /// <summary>Copies retained tilemap bindings into reusable caller storage without steady-state allocations.</summary>
    public int CopyTilemapBindings(ref EngineTilemapBinding2D[] destination)
    {
        lock (_tilemapGate)
        {
            ArgumentNullException.ThrowIfNull(destination);
            if (destination.Length < _tilemapCount)
            {
                var capacity = Math.Max(8, destination.Length);
                while (capacity < _tilemapCount) capacity = checked(capacity * 2);
                Array.Resize(ref destination, capacity);
            }
            Array.Copy(_tilemapDense, destination, _tilemapCount);
            return _tilemapCount;
        }
    }

    public int PublishTilemaps()
    {
        var published = 0;
        for (var index = 0; index < _tilemapCount; index++)
            published += _tilemapDense[index].Tilemap.PublishChanges();
        return published;
    }

    public int SynchronizeLifetime()
    {
        var removed = 0;
        while (true)
        {
            var read = _engine.Advanced.World.ReadChanges(_observedWorldChangeVersion, _worldChanges);
            if (read.HasGap)
            {
                removed += FullSweepDeadBindings();
                _observedWorldChangeVersion = read.LatestVersion;
                return removed;
            }
            if (read.Count == 0)
            {
                _observedWorldChangeVersion = read.LatestVersion;
                return removed;
            }
            for (var index = 0; index < read.Count; index++)
            {
                ref readonly var change = ref _worldChanges[index];
                if (change.Kind == WorldChangeKind2D.NodeDestroyed)
                    removed += RemoveAllForDestroyedNode(change.Node);
                _observedWorldChangeVersion = change.Version;
            }
            if (_observedWorldChangeVersion >= read.LatestVersion) return removed;
        }
    }

    public int RemoveAll(NodeHandle2D node)
    {
        if (!node.IsValid || node.Index < 0 || node.Index >= _sprites.Length) return 0;
        var removed = 0;
        if (RemoveAnimation(node)) removed++;
        if (RemoveSprite(node)) removed++;
        if (RemoveText(node)) removed++;
        if (RemoveShape(node)) removed++;
        if (RemoveVector(node)) removed++;
        if (RemoveTilemap(node)) removed++;
        if (RemoveCamera(node)) removed++;
        return removed;
    }

    private int RemoveAllForDestroyedNode(NodeHandle2D node)
    {
        if (!node.IsValid || node.Index < 0 || node.Index >= _sprites.Length) return 0;
        var slot = node.Index;
        // World slots are generational. A delayed NodeDestroyed journal record for generation N
        // must never delete components already attached to generation N+1 in the same sparse slot.
        if (_nodes[slot] != node) return 0;
        var removed = 0;
        var animation = _animations[slot];
        if (animation is not null)
        {
            animation.Destroy();
            _animations[slot] = null;
            RemoveAnimationDense(slot);
            removed++;
        }
        var sprite = _sprites[slot];
        if (sprite.IsValid)
        {
            _sprites[slot] = default;
            if (_engine.Advanced.Sprites.IsAlive(sprite)) _engine.Advanced.Sprites.Destroy(sprite);
            removed++;
        }
        var text = _texts[slot];
        if (text.IsValid)
        {
            _texts[slot] = default;
            _engine.Advanced.Text.Destroy(text);
            removed++;
        }
        var shape = _shapes[slot];
        if (shape.IsValid)
        {
            _shapes[slot] = default;
            _engine.Advanced.Shapes.Destroy(shape);
            removed++;
        }
        var vector = _vectors[slot];
        if (vector.IsValid)
        {
            _vectors[slot] = default;
            _engine.Advanced.Vectors.Destroy(vector);
            removed++;
        }
        var tilemapRemoved = false;
        if (_tilemaps[slot] is not null)
        {
            lock (_tilemapGate)
            {
                _tilemaps[slot] = null;
                RemoveTilemapDense(slot);
            }
            tilemapRemoved = true;
            removed++;
        }
        var camera = _cameras[slot];
        if (camera is not null)
        {
            _cameras[slot] = null;
            _cameraNodes.Remove(camera);
            if (ReferenceEquals(camera, _engine.Advanced.Scene.Camera)) _engine.ResetPrimaryCamera();
            removed++;
        }
        if (removed > 0) TopologyChanged(tilemapRemoved);
        _nodes[slot] = default;
        return removed;
    }

    private int FullSweepDeadBindings()
    {
        var removed = 0;
        for (var slot = 0; slot < _sprites.Length; slot++)
        {
            var hasAny = _sprites[slot].IsValid || _texts[slot].IsValid || _shapes[slot].IsValid || _vectors[slot].IsValid || _tilemaps[slot] is not null || _cameras[slot] is not null || _animations[slot] is not null;
            if (!hasAny) continue;
            var node = _nodes[slot];
            if (!node.IsValid || !_engine.Advanced.World.IsAlive(node)) removed += RemoveAllForDestroyedNode(node);
        }
        return removed;
    }

    private void AddAnimationDense(NodeHandle2D node, VisualAnimationPlayer2D player)
    {
        EnsureAnimationDense(_animationCount + 1);
        _animationDenseBySlot[node.Index] = _animationCount;
        _animationDense[_animationCount++] = new AnimationEntry(node, player);
    }

    private void RemoveAnimationDense(int slot)
    {
        if ((uint)slot >= (uint)_animationDenseBySlot.Length) return;
        var dense = _animationDenseBySlot[slot];
        if ((uint)dense >= (uint)_animationCount) return;
        var last = --_animationCount;
        if (dense != last)
        {
            _animationDense[dense] = _animationDense[last];
            _animationDenseBySlot[_animationDense[dense].Node.Index] = dense;
        }
        _animationDense[last] = default;
        _animationDenseBySlot[slot] = -1;
    }

    private void AddTilemapDense(NodeHandle2D node, Tilemap2D tilemap)
    {
        EnsureTilemapDense(_tilemapCount + 1);
        _tilemapDenseBySlot[node.Index] = _tilemapCount;
        _tilemapDense[_tilemapCount++] = new EngineTilemapBinding2D(node, tilemap);
    }

    private void RemoveTilemapDense(int slot)
    {
        if ((uint)slot >= (uint)_tilemapDenseBySlot.Length) return;
        var dense = _tilemapDenseBySlot[slot];
        if ((uint)dense >= (uint)_tilemapCount) return;
        var last = --_tilemapCount;
        if (dense != last)
        {
            _tilemapDense[dense] = _tilemapDense[last];
            _tilemapDenseBySlot[_tilemapDense[dense].Node.Index] = dense;
        }
        _tilemapDense[last] = default;
        _tilemapDenseBySlot[slot] = -1;
    }


    private void TrackNode(NodeHandle2D node)
    {
        var existing = _nodes[node.Index];
        if (existing.IsValid && existing != node)
        {
            // Advanced World2D access can recycle a node slot before the high-level registry has
            // consumed the old destroy journal record. Purge exactly that stale generation now;
            // the later destroy record is ignored by RemoveAllForDestroyedNode's generation check.
            RemoveAllForDestroyedNode(existing);
        }
        _nodes[node.Index] = node;
    }
    private bool IsCurrent(NodeHandle2D node)
        => node.IsValid &&
           (uint)node.Index < (uint)_sprites.Length &&
           _nodes[node.Index] == node &&
           _engine.Advanced.World.IsAlive(node);

    private void EnsureNode(NodeHandle2D node)
    {
        if (!node.IsValid || !_engine.Advanced.World.IsAlive(node)) throw new InvalidOperationException($"Entity node {node} is stale.");
    }

    private void EnsureSlot(int required)
    {
        if (required <= _sprites.Length) return;
        var old = _sprites.Length;
        var next = RoundCapacity(required);
        Array.Resize(ref _nodes, next);
        Array.Resize(ref _sprites, next);
        Array.Resize(ref _texts, next);
        Array.Resize(ref _shapes, next);
        Array.Resize(ref _vectors, next);
        Array.Resize(ref _tilemaps, next);
        Array.Resize(ref _cameras, next);
        Array.Resize(ref _animations, next);
        Array.Resize(ref _animationDenseBySlot, next);
        Array.Fill(_animationDenseBySlot, -1, old, next - old);
        Array.Resize(ref _tilemapDenseBySlot, next);
        Array.Fill(_tilemapDenseBySlot, -1, old, next - old);
    }

    private void EnsureAnimationDense(int required)
    {
        if (required <= _animationDense.Length) return;
        Array.Resize(ref _animationDense, RoundCapacity(required));
    }

    private void EnsureTilemapDense(int required)
    {
        if (required <= _tilemapDense.Length) return;
        Array.Resize(ref _tilemapDense, RoundCapacity(required));
    }

    private void TopologyChanged(bool tilemapTopologyChanged = false)
    {
        Interlocked.Increment(ref _topologyVersion);
        if (tilemapTopologyChanged)
        {
            Interlocked.Increment(ref _tilemapTopologyVersion);
            _engine.NotifyTilemapTopologyChanged();
        }
    }

    private static InvalidOperationException Missing(NodeHandle2D node, string component)
        => new($"Entity {node} does not have a {component} component.");

    private static int RoundCapacity(int required)
    {
        var capacity = 16;
        while (capacity < required) capacity = checked(capacity * 2);
        return capacity;
    }

    private static int[] CreateSparse(int length)
    {
        var result = new int[length];
        Array.Fill(result, -1);
        return result;
    }

    private readonly record struct AnimationEntry(NodeHandle2D Node, VisualAnimationPlayer2D Player);
}
