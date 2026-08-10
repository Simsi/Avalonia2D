using System.Numerics;
using System.Text.Json;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Physics.Dynamics;

/// <summary>Serializable authoring data for a PhysicsWorld2D body. Runtime handles are kept by PhysicsComponentSystem2D, not serialized.</summary>
public record struct PhysicsBodyComponent2D
{
    public PhysicsBodyType2D BodyType;
    public ColliderShape2D Shape;
    public Vector2 InitialVelocity;
    public float InitialAngularVelocity;
    public float Mass;
    public float LinearDamping;
    public float AngularDamping;
    public float GravityScale;
    public PhysicsMaterial2D Material;
    public uint CollisionLayer;
    public uint CollisionMask;
    public bool IsTrigger;
    public bool AllowSleep;
    public ReadOnlyMemory<PhysicsFixtureDescriptor2D> Fixtures;
    public bool Continuous;
    public bool FixedRotation;
    public float SleepThresholdScale;

    public static PhysicsBodyComponent2D DynamicBox(Vector2 size, float mass = 1f) => Dynamic(ColliderShape2D.Box(size), mass);
    public static PhysicsBodyComponent2D DynamicCircle(float radius, float mass = 1f) => Dynamic(ColliderShape2D.Circle(radius), mass);
    public static PhysicsBodyComponent2D StaticBox(Vector2 size) => Static(ColliderShape2D.Box(size));
    public static PhysicsBodyComponent2D StaticCircle(float radius) => Static(ColliderShape2D.Circle(radius));
    public static PhysicsBodyComponent2D KinematicBox(Vector2 size, Vector2 velocity = default) => Kinematic(ColliderShape2D.Box(size), velocity);
    public static PhysicsBodyComponent2D KinematicCircle(float radius, Vector2 velocity = default) => Kinematic(ColliderShape2D.Circle(radius), velocity);

    public static PhysicsBodyComponent2D DynamicFixtures(ReadOnlySpan<PhysicsFixtureDescriptor2D> fixtures, float mass = 1f)
        => Dynamic(ColliderShape2D.Box(Vector2.One), mass) with { Fixtures = fixtures.ToArray() };

    public static PhysicsBodyComponent2D StaticFixtures(ReadOnlySpan<PhysicsFixtureDescriptor2D> fixtures)
        => Static(ColliderShape2D.Box(Vector2.One)) with { Fixtures = fixtures.ToArray() };

    private static PhysicsBodyComponent2D Dynamic(ColliderShape2D shape, float mass) => new()
    {
        BodyType = PhysicsBodyType2D.Dynamic, Shape = shape, Mass = mass, LinearDamping = 0.01f, AngularDamping = 0.01f, GravityScale = 1f,
        Material = PhysicsMaterial2D.Default, CollisionLayer = 1u, CollisionMask = uint.MaxValue, AllowSleep = true, SleepThresholdScale = 1f
    };

    private static PhysicsBodyComponent2D Static(ColliderShape2D shape) => new()
    {
        BodyType = PhysicsBodyType2D.Static, Shape = shape, Material = PhysicsMaterial2D.Default, CollisionLayer = 1u, CollisionMask = uint.MaxValue, SleepThresholdScale = 1f
    };

    private static PhysicsBodyComponent2D Kinematic(ColliderShape2D shape, Vector2 velocity) => new()
    {
        BodyType = PhysicsBodyType2D.Kinematic, Shape = shape, InitialVelocity = velocity, Material = PhysicsMaterial2D.Default, CollisionLayer = 1u, CollisionMask = uint.MaxValue, SleepThresholdScale = 1f
    };

    public readonly PhysicsBodyDescriptor2D ToDescriptor(NodeHandle2D node)
    {
        Validate();
        return new PhysicsBodyDescriptor2D(node, BodyType, Shape, Vector2.Zero, 0f, InitialVelocity, InitialAngularVelocity,
            Mass, LinearDamping, AngularDamping, GravityScale, Material, CollisionLayer, CollisionMask, IsTrigger, AllowSleep)
        {
            Fixtures = Fixtures.IsEmpty ? default : Fixtures.ToArray(),
            Continuous = Continuous,
            FixedRotation = FixedRotation,
            SleepThresholdScale = SleepThresholdScale == 0f ? 1f : SleepThresholdScale
        };
    }

    public readonly void Validate()
    {
        if (!Enum.IsDefined(BodyType)) throw new ArgumentOutOfRangeException(nameof(BodyType));
        Material.Validate();
        if (!IsFinite(InitialVelocity) || !float.IsFinite(InitialAngularVelocity)) throw new ArgumentOutOfRangeException(nameof(InitialVelocity));
        if (BodyType == PhysicsBodyType2D.Dynamic && (!float.IsFinite(Mass) || Mass <= 0f)) throw new ArgumentOutOfRangeException(nameof(Mass));
        if (BodyType != PhysicsBodyType2D.Dynamic && (!float.IsFinite(Mass) || Mass < 0f)) throw new ArgumentOutOfRangeException(nameof(Mass));
        if (!float.IsFinite(LinearDamping) || LinearDamping < 0f || LinearDamping > 100f) throw new ArgumentOutOfRangeException(nameof(LinearDamping));
        if (!float.IsFinite(AngularDamping) || AngularDamping < 0f || AngularDamping > 100f) throw new ArgumentOutOfRangeException(nameof(AngularDamping));
        if (!float.IsFinite(GravityScale) || MathF.Abs(GravityScale) > 100f) throw new ArgumentOutOfRangeException(nameof(GravityScale));
        var sleepScale = SleepThresholdScale == 0f ? 1f : SleepThresholdScale;
        if (!float.IsFinite(sleepScale) || sleepScale <= 0f || sleepScale > 100f) throw new ArgumentOutOfRangeException(nameof(SleepThresholdScale));
        if (Fixtures.IsEmpty)
        {
            Shape.Validate();
            if (CollisionLayer == 0u) throw new ArgumentOutOfRangeException(nameof(CollisionLayer));
        }
        else
        {
            if (Fixtures.Length > 4096) throw new ArgumentOutOfRangeException(nameof(Fixtures));
            var area = 0f;
            foreach (var fixture in Fixtures.Span)
            {
                fixture.Validate();
                area += fixture.Shape.ComputeArea() * fixture.Density;
            }
            if (BodyType == PhysicsBodyType2D.Dynamic && area <= 1e-8f) throw new ArgumentException("Dynamic body fixtures have no positive mass area.", nameof(Fixtures));
        }
    }

    public static ComponentCodec2D<PhysicsBodyComponent2D> CreateCodec() => new(new ComponentTypeId2D("physics.body"), 2,
        static (writer, value) =>
        {
            value.Validate();
            writer.WriteStartObject();
            writer.WriteString("type", value.BodyType.ToString());
            writer.WriteStartArray("velocity"); writer.WriteNumberValue(value.InitialVelocity.X); writer.WriteNumberValue(value.InitialVelocity.Y); writer.WriteEndArray();
            writer.WriteNumber("angularVelocity", value.InitialAngularVelocity); writer.WriteNumber("mass", value.Mass); writer.WriteNumber("linearDamping", value.LinearDamping);
            writer.WriteNumber("angularDamping", value.AngularDamping); writer.WriteNumber("gravityScale", value.GravityScale);
            writer.WriteBoolean("sleep", value.AllowSleep); writer.WriteBoolean("continuous", value.Continuous); writer.WriteBoolean("fixedRotation", value.FixedRotation);
            writer.WriteNumber("sleepThresholdScale", value.SleepThresholdScale == 0f ? 1f : value.SleepThresholdScale);
            writer.WriteStartArray("fixtures");
            if (value.Fixtures.IsEmpty)
                WriteFixture(writer, new PhysicsFixtureDescriptor2D(value.Shape, value.Material, value.CollisionLayer, value.CollisionMask, value.IsTrigger, 1f));
            else
                foreach (var fixture in value.Fixtures.Span) WriteFixture(writer, fixture);
            writer.WriteEndArray();
            writer.WriteEndObject();
        },
        static (element, version) =>
        {
            if (version is < 1 or > 2) throw new InvalidDataException($"Unsupported physics.body component version {version}.");
            if (!Enum.TryParse<PhysicsBodyType2D>(element.GetProperty("type").GetString(), true, out var type) || !Enum.IsDefined(type))
                throw new InvalidDataException("Physics body type is invalid.");
            PhysicsBodyComponent2D value;
            if (version == 1) value = ReadVersion1(element, type);
            else
            {
                var fixturesElement = element.GetProperty("fixtures");
                if (fixturesElement.ValueKind != JsonValueKind.Array || fixturesElement.GetArrayLength() == 0) throw new InvalidDataException("Physics body requires at least one fixture.");
                var fixtures = new PhysicsFixtureDescriptor2D[fixturesElement.GetArrayLength()];
                var index = 0; foreach (var item in fixturesElement.EnumerateArray()) fixtures[index++] = ReadFixture(item);
                value = new PhysicsBodyComponent2D
                {
                    BodyType = type, Shape = fixtures[0].Shape, Fixtures = fixtures, InitialVelocity = ReadVector2(element.GetProperty("velocity")),
                    InitialAngularVelocity = element.GetProperty("angularVelocity").GetSingle(), Mass = element.GetProperty("mass").GetSingle(),
                    LinearDamping = element.GetProperty("linearDamping").GetSingle(), AngularDamping = element.GetProperty("angularDamping").GetSingle(),
                    GravityScale = element.GetProperty("gravityScale").GetSingle(), Material = fixtures[0].Material, CollisionLayer = fixtures[0].CollisionLayer,
                    CollisionMask = fixtures[0].CollisionMask, IsTrigger = fixtures[0].IsSensor, AllowSleep = element.GetProperty("sleep").GetBoolean(),
                    Continuous = element.TryGetProperty("continuous", out var continuous) && continuous.GetBoolean(),
                    FixedRotation = element.TryGetProperty("fixedRotation", out var fixedRotation) && fixedRotation.GetBoolean(),
                    SleepThresholdScale = element.TryGetProperty("sleepThresholdScale", out var scale) ? scale.GetSingle() : 1f
                };
            }
            try { value.Validate(); }
            catch (ArgumentException exception) { throw new InvalidDataException("Physics component contains invalid values.", exception); }
            return value;
        });

    private static PhysicsBodyComponent2D ReadVersion1(JsonElement element, PhysicsBodyType2D type)
    {
        if (!Enum.TryParse<ColliderShapeKind2D>(element.GetProperty("shape").GetString(), true, out var kind) || kind is not (ColliderShapeKind2D.Circle or ColliderShapeKind2D.Box))
            throw new InvalidDataException("Legacy physics collider shape kind is invalid.");
        var extent = ReadVector2(element.GetProperty("halfExtents"));
        var shape = kind == ColliderShapeKind2D.Circle ? ColliderShape2D.Circle(element.GetProperty("radius").GetSingle()) : ColliderShape2D.Box(extent * 2f);
        return new PhysicsBodyComponent2D
        {
            BodyType = type, Shape = shape, InitialVelocity = ReadVector2(element.GetProperty("velocity")), InitialAngularVelocity = element.GetProperty("angularVelocity").GetSingle(),
            Mass = element.GetProperty("mass").GetSingle(), LinearDamping = element.GetProperty("linearDamping").GetSingle(), AngularDamping = element.GetProperty("angularDamping").GetSingle(),
            GravityScale = element.GetProperty("gravityScale").GetSingle(), Material = new PhysicsMaterial2D(element.GetProperty("friction").GetSingle(), element.GetProperty("restitution").GetSingle()),
            CollisionLayer = element.GetProperty("layer").GetUInt32(), CollisionMask = element.GetProperty("mask").GetUInt32(), IsTrigger = element.GetProperty("trigger").GetBoolean(),
            AllowSleep = element.GetProperty("sleep").GetBoolean(), SleepThresholdScale = 1f
        };
    }

    private static void WriteFixture(Utf8JsonWriter writer, in PhysicsFixtureDescriptor2D fixture)
    {
        writer.WriteStartObject();
        writer.WritePropertyName("shape"); WriteShape(writer, fixture.Shape);
        writer.WriteNumber("friction", fixture.Material.Friction); writer.WriteNumber("restitution", fixture.Material.Restitution);
        writer.WriteNumber("layer", fixture.CollisionLayer); writer.WriteNumber("mask", fixture.CollisionMask); writer.WriteBoolean("sensor", fixture.IsSensor); writer.WriteNumber("density", fixture.Density);
        writer.WriteEndObject();
    }

    private static PhysicsFixtureDescriptor2D ReadFixture(JsonElement element)
        => new(ReadShape(element.GetProperty("shape")), new PhysicsMaterial2D(element.GetProperty("friction").GetSingle(), element.GetProperty("restitution").GetSingle()),
            element.GetProperty("layer").GetUInt32(), element.GetProperty("mask").GetUInt32(), element.GetProperty("sensor").GetBoolean(), element.GetProperty("density").GetSingle());

    private static void WriteShape(Utf8JsonWriter writer, in ColliderShape2D shape)
    {
        writer.WriteStartObject(); writer.WriteString("kind", shape.Kind.ToString());
        switch (shape.Kind)
        {
            case ColliderShapeKind2D.Circle: writer.WriteNumber("radius", shape.Radius); break;
            case ColliderShapeKind2D.Box: WriteVector2(writer, "halfExtents", shape.HalfExtents); break;
            case ColliderShapeKind2D.Capsule:
            case ColliderShapeKind2D.Segment:
            case ColliderShapeKind2D.Edge:
                WriteVector2(writer, "a", shape.PointA); WriteVector2(writer, "b", shape.PointB); writer.WriteNumber("radius", shape.Radius); writer.WriteBoolean("oneSided", shape.OneSided); break;
            case ColliderShapeKind2D.Polygon:
            case ColliderShapeKind2D.Chain:
                writer.WriteStartArray("vertices"); foreach (var point in shape.Vertices.Span) { writer.WriteStartArray(); writer.WriteNumberValue(point.X); writer.WriteNumberValue(point.Y); writer.WriteEndArray(); } writer.WriteEndArray();
                writer.WriteNumber("radius", shape.Radius); writer.WriteBoolean("loop", shape.Loop); writer.WriteBoolean("oneSided", shape.OneSided); break;
            default: throw new InvalidDataException($"Unsupported collider shape {shape.Kind}.");
        }
        writer.WriteEndObject();
    }

    private static ColliderShape2D ReadShape(JsonElement element)
    {
        if (!Enum.TryParse<ColliderShapeKind2D>(element.GetProperty("kind").GetString(), true, out var kind) || !Enum.IsDefined(kind)) throw new InvalidDataException("Collider shape kind is invalid.");
        return kind switch
        {
            ColliderShapeKind2D.Circle => ColliderShape2D.Circle(element.GetProperty("radius").GetSingle()),
            ColliderShapeKind2D.Box => ColliderShape2D.Box(ReadVector2(element.GetProperty("halfExtents")) * 2f),
            ColliderShapeKind2D.Capsule => ColliderShape2D.Capsule(ReadVector2(element.GetProperty("a")), ReadVector2(element.GetProperty("b")), element.GetProperty("radius").GetSingle()),
            ColliderShapeKind2D.Segment => ColliderShape2D.Segment(ReadVector2(element.GetProperty("a")), ReadVector2(element.GetProperty("b")), element.GetProperty("radius").GetSingle()),
            ColliderShapeKind2D.Edge => ColliderShape2D.Edge(ReadVector2(element.GetProperty("a")), ReadVector2(element.GetProperty("b")), element.GetProperty("oneSided").GetBoolean(), element.GetProperty("radius").GetSingle()),
            ColliderShapeKind2D.Polygon => ColliderShape2D.Polygon(ReadVertices(element.GetProperty("vertices")).AsSpan()),
            ColliderShapeKind2D.Chain => ColliderShape2D.Chain(ReadVertices(element.GetProperty("vertices")).AsSpan(), element.GetProperty("loop").GetBoolean(), element.GetProperty("radius").GetSingle(), element.GetProperty("oneSided").GetBoolean()),
            _ => throw new InvalidDataException("Collider shape kind is unsupported.")
        };
    }

    private static Vector2[] ReadVertices(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Collider vertices must be an array.");
        var values = new Vector2[array.GetArrayLength()]; var i = 0; foreach (var item in array.EnumerateArray()) values[i++] = ReadVector2(item); return values;
    }

    private static void WriteVector2(Utf8JsonWriter writer, string name, Vector2 value)
    { writer.WriteStartArray(name); writer.WriteNumberValue(value.X); writer.WriteNumberValue(value.Y); writer.WriteEndArray(); }

    private static Vector2 ReadVector2(JsonElement array)
    {
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != 2) throw new InvalidDataException("Expected an exact two-element numeric vector.");
        var enumerator = array.EnumerateArray(); enumerator.MoveNext(); var x = enumerator.Current.GetSingle(); enumerator.MoveNext(); var y = enumerator.Current.GetSingle();
        if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidDataException("Physics vectors must contain finite numbers."); return new Vector2(x, y);
    }
    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public readonly record struct PhysicsComponentSynchronizationStatistics2D(
    long ComponentVersion,
    int ChangeRecords,
    int BodiesCreated,
    int BodiesRecreated,
    int BodiesRemoved,
    bool FullScan,
    bool HistoryGap);

/// <summary>Keeps serializable physics components and runtime body handles in sync without creating one object per entity.</summary>
public sealed class PhysicsComponentSystem2D : IDisposable
{
    private readonly ComponentWorld2D _components;
    private readonly PhysicsWorld2D _physics;
    private readonly Dictionary<NodeHandle2D, PhysicsBodyHandle2D> _bodies = new();
    private readonly Dictionary<NodeHandle2D, PhysicsBodyComponent2D> _applied = new();
    private NodeHandle2D[] _scratch = new NodeHandle2D[64];
    private readonly HashSet<NodeHandle2D> _seen = new();
    private readonly List<NodeHandle2D> _removeScratch = new(64);
    private bool _disposed;
    private long _observedComponentVersion = -1;
    private int _statisticsSequence;
    private long _statisticsComponentVersion;
    private int _statisticsChangeRecords;
    private int _statisticsBodiesCreated;
    private int _statisticsBodiesRecreated;
    private int _statisticsBodiesRemoved;
    private int _statisticsFullScan;
    private int _statisticsHistoryGap;

    public PhysicsComponentSystem2D(ComponentWorld2D components, PhysicsWorld2D physics)
    {
        _components = components ?? throw new ArgumentNullException(nameof(components));
        _physics = physics ?? throw new ArgumentNullException(nameof(physics));
        if (!ReferenceEquals(_components.World, _physics.World)) throw new ArgumentException("PhysicsWorld2D and ComponentWorld2D must bind the same World2D.", nameof(physics));
        _components.Register<PhysicsBodyComponent2D>(PhysicsBodyComponent2D.CreateCodec());
    }

    public int BoundBodyCount { get { EnsureOwner(); return _bodies.Count; } }
    public PhysicsComponentSynchronizationStatistics2D LastStatistics => CaptureStatistics();

    public PhysicsComponentSynchronizationStatistics2D Synchronize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _components.SynchronizeLifetime();
        var version = _components.GetChangeVersion<PhysicsBodyComponent2D>();
        if (_observedComponentVersion == version)
        {
            var unchanged = new PhysicsComponentSynchronizationStatistics2D(version, 0, 0, 0, 0, false, false);
            PublishStatistics(unchanged);
            return unchanged;
        }

        if (_observedComponentVersion < 0)
            return FullSynchronize(version, false);

        var read = _components.ReadChanges<PhysicsBodyComponent2D>(_observedComponentVersion, _scratch);
        if (read.HistoryGap)
            return FullSynchronize(version, true);
        if (read.Truncated)
        {
            if (_scratch.Length < read.AvailableCount) Array.Resize(ref _scratch, Round(read.AvailableCount));
            read = _components.ReadChanges<PhysicsBodyComponent2D>(_observedComponentVersion, _scratch);
            if (read.HistoryGap || read.Truncated) return FullSynchronize(version, read.HistoryGap);
        }

        var created = 0;
        var recreated = 0;
        var removed = 0;
        for (var i = 0; i < read.WrittenCount; i++) ApplyChangedNode(_scratch[i], ref created, ref recreated, ref removed);
        _observedComponentVersion = read.CurrentVersion;
        var statistics = new PhysicsComponentSynchronizationStatistics2D(read.CurrentVersion, read.WrittenCount, created, recreated, removed, false, false);
        PublishStatistics(statistics);
        return statistics;
    }

    public bool TryGetBody(NodeHandle2D node, out PhysicsBodyHandle2D body)
    {
        EnsureOwner();
        return _bodies.TryGetValue(node, out body) && _physics.IsAlive(body);
    }

    public void Dispose()
    {
        if (_disposed) return; _disposed = true;
        foreach (var body in _bodies.Values) if (_physics.IsAlive(body)) _physics.DestroyBody(body);
        _bodies.Clear(); _applied.Clear(); _seen.Clear(); _removeScratch.Clear();
    }

    private PhysicsComponentSynchronizationStatistics2D FullSynchronize(long version, bool historyGap)
    {
        var count = _components.Count<PhysicsBodyComponent2D>();
        if (_scratch.Length < count) Array.Resize(ref _scratch, Round(count));
        var written = _components.CopyNodesWith<PhysicsBodyComponent2D>(_scratch);
        _seen.Clear();
        var created = 0;
        var recreated = 0;
        var removed = 0;
        for (var i = 0; i < written; i++)
        {
            var node = _scratch[i];
            _seen.Add(node);
            ApplyPresentNode(node, ref created, ref recreated);
        }
        if (_bodies.Count != _seen.Count)
        {
            _removeScratch.Clear();
            foreach (var pair in _bodies) if (!_seen.Contains(pair.Key)) _removeScratch.Add(pair.Key);
            for (var i = 0; i < _removeScratch.Count; i++)
            {
                RemoveBinding(_removeScratch[i]);
                removed++;
            }
        }
        _observedComponentVersion = version;
        var statistics = new PhysicsComponentSynchronizationStatistics2D(version, written, created, recreated, removed, true, historyGap);
        PublishStatistics(statistics);
        return statistics;
    }

    private void PublishStatistics(in PhysicsComponentSynchronizationStatistics2D value)
    {
        var sequence = Interlocked.Increment(ref _statisticsSequence);
        Volatile.Write(ref _statisticsComponentVersion, value.ComponentVersion);
        Volatile.Write(ref _statisticsChangeRecords, value.ChangeRecords);
        Volatile.Write(ref _statisticsBodiesCreated, value.BodiesCreated);
        Volatile.Write(ref _statisticsBodiesRecreated, value.BodiesRecreated);
        Volatile.Write(ref _statisticsBodiesRemoved, value.BodiesRemoved);
        Volatile.Write(ref _statisticsFullScan, value.FullScan ? 1 : 0);
        Volatile.Write(ref _statisticsHistoryGap, value.HistoryGap ? 1 : 0);
        Volatile.Write(ref _statisticsSequence, unchecked(sequence + 1));
    }

    private PhysicsComponentSynchronizationStatistics2D CaptureStatistics()
    {
        while (true)
        {
            var before = Volatile.Read(ref _statisticsSequence);
            if ((before & 1) != 0) { Thread.SpinWait(1); continue; }
            var value = new PhysicsComponentSynchronizationStatistics2D(
                Volatile.Read(ref _statisticsComponentVersion),
                Volatile.Read(ref _statisticsChangeRecords),
                Volatile.Read(ref _statisticsBodiesCreated),
                Volatile.Read(ref _statisticsBodiesRecreated),
                Volatile.Read(ref _statisticsBodiesRemoved),
                Volatile.Read(ref _statisticsFullScan) != 0,
                Volatile.Read(ref _statisticsHistoryGap) != 0);
            var after = Volatile.Read(ref _statisticsSequence);
            if (before == after && (after & 1) == 0) return value;
        }
    }

    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ = _components.RegisteredTypeCount;
        _ = _physics.Count;
    }

    private void ApplyChangedNode(NodeHandle2D node, ref int created, ref int recreated, ref int removed)
    {
        if (!_components.World.IsAlive(node) || !_components.Has<PhysicsBodyComponent2D>(node))
        {
            if (_bodies.ContainsKey(node)) { RemoveBinding(node); removed++; }
            return;
        }
        ApplyPresentNode(node, ref created, ref recreated);
    }

    private void ApplyPresentNode(NodeHandle2D node, ref int created, ref int recreated)
    {
        var component = _components.Get<PhysicsBodyComponent2D>(node);
        var hadBinding = _bodies.TryGetValue(node, out var body);
        if (hadBinding && _physics.IsAlive(body) && _applied.TryGetValue(node, out var applied) && applied == component) return;
        if (hadBinding && _physics.IsAlive(body)) _physics.DestroyBody(body);
        _bodies[node] = _physics.CreateBody(component.ToDescriptor(node));
        _applied[node] = component;
        if (hadBinding) recreated++; else created++;
    }

    private void RemoveBinding(NodeHandle2D node)
    {
        if (_bodies.TryGetValue(node, out var body) && _physics.IsAlive(body)) _physics.DestroyBody(body);
        _bodies.Remove(node);
        _applied.Remove(node);
    }

    private static int Round(int value) { var result = 64; while (result < value) result = checked(result * 2); return result; }
}
