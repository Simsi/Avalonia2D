using System.Text.Json;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Scene.Composition;

public readonly record struct ComponentTypeId2D
{
    public ComponentTypeId2D(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Component type id cannot be empty.", nameof(value));
        Value = value;
    }
    public string Value { get; }
    public override string ToString() => Value;
}

public readonly record struct SerializedComponent2D(ComponentTypeId2D TypeId, int Version, JsonElement Data);

public readonly record struct ComponentChangeReadResult2D(long CurrentVersion, int WrittenCount, int AvailableCount, bool HistoryGap, bool Truncated)
{
    public bool HasChanges => CurrentVersion != 0 && (WrittenCount != 0 || HistoryGap);
}

public interface IComponentCodec2D
{
    ComponentTypeId2D TypeId { get; }
    Type ComponentType { get; }
    int CurrentVersion { get; }
    void Write(Utf8JsonWriter writer, object value);
    object Read(JsonElement element, int storedVersion);
}

public sealed class ComponentCodec2D<T> : IComponentCodec2D where T : struct
{
    private readonly Action<Utf8JsonWriter, T> _write;
    private readonly Func<JsonElement, int, T> _read;

    public ComponentCodec2D(ComponentTypeId2D typeId, int currentVersion, Action<Utf8JsonWriter, T> write, Func<JsonElement, int, T> read)
    {
        if (currentVersion < 1) throw new ArgumentOutOfRangeException(nameof(currentVersion));
        TypeId = typeId;
        CurrentVersion = currentVersion;
        _write = write ?? throw new ArgumentNullException(nameof(write));
        _read = read ?? throw new ArgumentNullException(nameof(read));
    }

    public ComponentTypeId2D TypeId { get; }
    public Type ComponentType => typeof(T);
    public int CurrentVersion { get; }
    public void Write(Utf8JsonWriter writer, object value) => _write(writer, (T)value);
    public object Read(JsonElement element, int storedVersion) => _read(element, storedVersion);
}

public readonly record struct ComponentEntity2D(NodeHandle2D Node, ComponentWorld2D Components)
{
    public bool IsAlive => Components.World.IsAlive(Node);
    public void Add<T>(T value = default) where T : struct => Components.Add(Node, value);
    public void Set<T>(T value) where T : struct => Components.Set(Node, value);
    public bool Has<T>() where T : struct => Components.Has<T>(Node);
    public T Get<T>() where T : struct => Components.Get<T>(Node);
    public bool Remove<T>() where T : struct => Components.Remove<T>(Node);
}

public sealed class ComponentWorld2D : IDisposable
{
    private interface IStore
    {
        Type ComponentType { get; }
        int Count { get; }
        long ChangeVersion { get; }
        bool Has(NodeHandle2D node);
        bool Remove(NodeHandle2D node);
        bool TryGetBoxed(NodeHandle2D node, out object value);
        void SetBoxed(NodeHandle2D node, object value);
        void RemoveDead(World2D world);
        int CopyNodes(Span<NodeHandle2D> destination);
        ComponentChangeReadResult2D ReadChanges(long afterVersion, Span<NodeHandle2D> destination);
    }

    private sealed class Store<T> : IStore where T : struct
    {
        private NodeHandle2D[] _nodes = new NodeHandle2D[16];
        private T[] _values = new T[16];
        private int[] _sparse = CreateSparse(16);
        private readonly NodeHandle2D[] _changeJournal;
        private int _count;
        private long _changeVersion;

        public Store(int changeJournalCapacity)
        {
            if (changeJournalCapacity < 16) throw new ArgumentOutOfRangeException(nameof(changeJournalCapacity));
            _changeJournal = new NodeHandle2D[changeJournalCapacity];
        }

        public Type ComponentType => typeof(T);
        public int Count => _count;
        public long ChangeVersion => _changeVersion;
        public int CopyNodes(Span<NodeHandle2D> destination)
        {
            var written = global::System.Math.Min(_count, destination.Length);
            _nodes.AsSpan(0, written).CopyTo(destination);
            return written;
        }

        public ref T Set(NodeHandle2D node, T value)
        {
            EnsureSparse(node.Index + 1);
            var dense = _sparse[node.Index];
            if ((uint)dense < (uint)_count && _nodes[dense] == node) { _values[dense] = value; RecordChange(node); return ref _values[dense]; }
            EnsureDense(_count + 1);
            dense = _count++;
            _nodes[dense] = node;
            _values[dense] = value;
            _sparse[node.Index] = dense;
            RecordChange(node);
            return ref _values[dense];
        }

        public ref T Get(NodeHandle2D node)
        {
            var dense = Resolve(node);
            if (dense < 0) throw new KeyNotFoundException($"Entity {node} has no {typeof(T).Name} component.");
            return ref _values[dense];
        }

        public bool Has(NodeHandle2D node) => Resolve(node) >= 0;
        public bool Remove(NodeHandle2D node)
        {
            var dense = Resolve(node);
            if (dense < 0) return false;
            var last = --_count;
            _sparse[node.Index] = -1;
            if (dense != last)
            {
                _nodes[dense] = _nodes[last];
                _values[dense] = _values[last];
                _sparse[_nodes[dense].Index] = dense;
            }
            _nodes[last] = default;
            _values[last] = default;
            RecordChange(node);
            return true;
        }

        public bool TryGetBoxed(NodeHandle2D node, out object value)
        {
            var dense = Resolve(node);
            if (dense < 0) { value = default(T); return false; }
            value = _values[dense];
            return true;
        }

        public void SetBoxed(NodeHandle2D node, object value) => Set(node, (T)value);
        public void RemoveDead(World2D world)
        {
            for (var i = _count - 1; i >= 0; i--) if (!world.IsAlive(_nodes[i])) Remove(_nodes[i]);
        }

        public ComponentChangeReadResult2D ReadChanges(long afterVersion, Span<NodeHandle2D> destination)
        {
            if (afterVersion < 0 || afterVersion > _changeVersion) throw new ArgumentOutOfRangeException(nameof(afterVersion));
            var current = _changeVersion;
            if (afterVersion == current) return new ComponentChangeReadResult2D(current, 0, 0, false, false);
            var availableLong = current - afterVersion;
            if (availableLong > _changeJournal.Length) return new ComponentChangeReadResult2D(current, 0, _changeJournal.Length, true, false);
            var available = checked((int)availableLong);
            var written = global::System.Math.Min(available, destination.Length);
            for (var i = 0; i < written; i++)
            {
                var version = afterVersion + i + 1;
                destination[i] = _changeJournal[(int)((version - 1) % _changeJournal.Length)];
            }
            return new ComponentChangeReadResult2D(current, written, available, false, written != available);
        }

        private void RecordChange(NodeHandle2D node)
        {
            var version = ++_changeVersion;
            _changeJournal[(int)((version - 1) % _changeJournal.Length)] = node;
        }

        private int Resolve(NodeHandle2D node)
        {
            if (!node.IsValid || (uint)node.Index >= (uint)_sparse.Length) return -1;
            var dense = _sparse[node.Index];
            return (uint)dense < (uint)_count && _nodes[dense] == node ? dense : -1;
        }
        private void EnsureDense(int required)
        {
            if (required <= _nodes.Length) return;
            var next = checked(_nodes.Length * 2);
            Array.Resize(ref _nodes, next);
            Array.Resize(ref _values, next);
        }
        private void EnsureSparse(int required)
        {
            if (required <= _sparse.Length) return;
            var old = _sparse.Length;
            var next = old;
            while (next < required) next = checked(next * 2);
            Array.Resize(ref _sparse, next);
            Array.Fill(_sparse, -1, old, next - old);
        }
        private static int[] CreateSparse(int size) { var value = new int[size]; Array.Fill(value, -1); return value; }
    }

    private readonly Dictionary<Type, IStore> _stores = new();
    private readonly Dictionary<ComponentTypeId2D, IComponentCodec2D> _codecsById = new();
    private readonly Dictionary<Type, IComponentCodec2D> _codecsByType = new();
    private bool _disposed;
    private int _ownerThreadId;
    private long _observedWorldStructureVersion;
    private readonly int _changeJournalCapacity;

    public ComponentWorld2D(World2D world, int changeJournalCapacity = 4096)
    {
        World = world ?? throw new ArgumentNullException(nameof(world));
        if (changeJournalCapacity < 16) throw new ArgumentOutOfRangeException(nameof(changeJournalCapacity));
        _changeJournalCapacity = changeJournalCapacity;
        _observedWorldStructureVersion = world.StructureVersion;
        _ownerThreadId = Environment.CurrentManagedThreadId;
    }
    public World2D World { get; }
    public int OwnerThreadId => Volatile.Read(ref _ownerThreadId);
    public int RegisteredTypeCount { get { EnsureOwnerThread(); return _stores.Count; } }

    /// <summary>Releases the mutable component stores so a simulation worker can claim them.</summary>
    public void ReleaseOwnership()
    {
        EnsureOwnerThread();
        Volatile.Write(ref _ownerThreadId, 0);
    }

    /// <summary>Claims mutable component-store ownership on the current thread.</summary>
    public void ClaimOwnership()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var owner = Interlocked.CompareExchange(ref _ownerThreadId, current, 0);
        if (owner != 0 && owner != current)
            throw new InvalidOperationException($"ComponentWorld2D is owned by thread {owner}; thread {current} cannot claim it.");
    }

    public void Register<T>(IComponentCodec2D? codec = null) where T : struct
    {
        EnsureOwnerThread();
        if (!_stores.ContainsKey(typeof(T))) _stores.Add(typeof(T), new Store<T>(_changeJournalCapacity));
        if (codec is null) return;
        if (codec.ComponentType != typeof(T)) throw new ArgumentException("Codec component type does not match registration type.", nameof(codec));
        if (_codecsById.TryGetValue(codec.TypeId, out var existing) && existing.ComponentType != typeof(T)) throw new InvalidOperationException($"Component type id '{codec.TypeId}' is already registered for {existing.ComponentType.Name}.");
        _codecsById[codec.TypeId] = codec;
        _codecsByType[typeof(T)] = codec;
    }

    public ComponentEntity2D CreateEntity(string? name = null, NodeHandle2D parent = default, Transform2D? transform = null)
    {
        EnsureOwnerThread();
        return new ComponentEntity2D(World.CreateNode(name, parent, transform).Handle, this);
    }

    public ComponentEntity2D Resolve(NodeHandle2D node)
    {
        EnsureOwnerThread();
        EnsureAlive(node);
        return new ComponentEntity2D(node, this);
    }

    public void Add<T>(NodeHandle2D node, T value = default) where T : struct
    {
        EnsureOwnerThread(); EnsureAlive(node);
        var store = GetStore<T>(true)!;
        if (store.Has(node)) throw new InvalidOperationException($"Entity {node} already has {typeof(T).Name}.");
        store.Set(node, value);
    }

    public void Set<T>(NodeHandle2D node, T value = default) where T : struct
    {
        EnsureOwnerThread(); EnsureAlive(node);
        GetStore<T>(true)!.Set(node, value);
    }
    public int Count<T>() where T : struct { EnsureOwnerThread(); return GetStore<T>(false)?.Count ?? 0; }
    public long GetChangeVersion<T>() where T : struct { EnsureOwnerThread(); return GetStore<T>(false)?.ChangeVersion ?? 0L; }
    public bool Has<T>(NodeHandle2D node) where T : struct { EnsureOwnerThread(); return GetStore<T>(false)?.Has(node) == true; }
    public int CopyNodesWith<T>(Span<NodeHandle2D> destination) where T : struct
    {
        EnsureOwnerThread();
        var store = GetStore<T>(false);
        return store?.CopyNodes(destination) ?? 0;
    }
    public ComponentChangeReadResult2D ReadChanges<T>(long afterVersion, Span<NodeHandle2D> destination) where T : struct
    {
        EnsureOwnerThread();
        if (afterVersion < 0) throw new ArgumentOutOfRangeException(nameof(afterVersion));
        var store = GetStore<T>(false);
        if (store is null)
        {
            if (afterVersion != 0) throw new ArgumentOutOfRangeException(nameof(afterVersion));
            return default;
        }
        return store.ReadChanges(afterVersion, destination);
    }
    public T Get<T>(NodeHandle2D node) where T : struct
    {
        EnsureOwnerThread();
        EnsureAlive(node);
        var store = GetStore<T>(false) ?? throw new InvalidOperationException($"Component {typeof(T).Name} is not registered.");
        return store.Get(node);
    }
    public bool Remove<T>(NodeHandle2D node) where T : struct
    {
        EnsureOwnerThread();
        return GetStore<T>(false)?.Remove(node) == true;
    }

    public void RemoveAll(NodeHandle2D node)
    {
        EnsureOwnerThread();
        foreach (var store in _stores.Values) store.Remove(node);
    }


    /// <summary>Removes components whose nodes were destroyed. The dense stores are scanned only after a world create/destroy publication.</summary>
    public int SynchronizeLifetime()
    {
        EnsureOwnerThread();
        var version = World.StructureVersion;
        if (version == _observedWorldStructureVersion) return 0;
        var removed = CollectGarbage();
        _observedWorldStructureVersion = version;
        return removed;
    }
    public int CollectGarbage()
    {
        EnsureOwnerThread();
        var before = _stores.Values.Sum(static store => store.Count);
        foreach (var store in _stores.Values) store.RemoveDead(World);
        return before - _stores.Values.Sum(static store => store.Count);
    }

    public SerializedComponent2D[] Serialize(NodeHandle2D node)
    {
        EnsureOwnerThread(); EnsureAlive(node);
        var result = new List<SerializedComponent2D>();
        foreach (var pair in _stores)
        {
            if (!pair.Value.TryGetBoxed(node, out var value) || !_codecsByType.TryGetValue(pair.Key, out var codec)) continue;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream)) codec.Write(writer, value);
            using var document = JsonDocument.Parse(stream.ToArray());
            result.Add(new SerializedComponent2D(codec.TypeId, codec.CurrentVersion, document.RootElement.Clone()));
        }
        result.Sort(static (a, b) => string.CompareOrdinal(a.TypeId.Value, b.TypeId.Value));
        return result.ToArray();
    }

    public void ValidateSerialized(in SerializedComponent2D serialized)
    {
        EnsureOwnerThread();
        _ = DecodeSerialized(serialized, out _);
    }

    public void Deserialize(NodeHandle2D node, in SerializedComponent2D serialized)
    {
        EnsureOwnerThread(); EnsureAlive(node);
        var value = DecodeSerialized(serialized, out var store);
        store.SetBoxed(node, value);
    }

    public IReadOnlyList<ComponentTypeId2D> GetComponentTypes(NodeHandle2D node)
    {
        EnsureOwnerThread(); EnsureAlive(node);
        var result = new List<ComponentTypeId2D>();
        foreach (var pair in _codecsByType) if (_stores[pair.Key].Has(node)) result.Add(pair.Value.TypeId);
        result.Sort(static (a, b) => string.CompareOrdinal(a.Value, b.Value));
        return result;
    }

    public void Dispose() { if (_disposed) return; _disposed = true; _stores.Clear(); _codecsById.Clear(); _codecsByType.Clear(); }

    private object DecodeSerialized(in SerializedComponent2D serialized, out IStore store)
    {
        if (!_codecsById.TryGetValue(serialized.TypeId, out var codec)) throw new InvalidDataException($"No codec is registered for component '{serialized.TypeId}'.");
        if (!_stores.TryGetValue(codec.ComponentType, out store!)) throw new InvalidOperationException($"Component store for {codec.ComponentType.Name} is not registered.");
        return codec.Read(serialized.Data, serialized.Version);
    }

    private Store<T>? GetStore<T>(bool create) where T : struct
    {
        if (_stores.TryGetValue(typeof(T), out var store)) return (Store<T>)store;
        if (!create) return null;
        var typed = new Store<T>(_changeJournalCapacity); _stores.Add(typeof(T), typed); return typed;
    }
    private void EnsureAlive(NodeHandle2D node) { if (!World.IsAlive(node)) throw new InvalidOperationException($"Entity node {node} is not alive."); }
    private void EnsureOwnerThread()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var owner = Volatile.Read(ref _ownerThreadId);
        if (owner == 0) throw new InvalidOperationException("ComponentWorld2D has no owner. Call ClaimOwnership on the simulation thread.");
        if (owner != current)
            throw new InvalidOperationException($"ComponentWorld2D access requires owner thread {owner}; current thread is {current}.");
    }
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
