using System.Diagnostics;
using System.Numerics;
using Avalonia2D.Scene.Math;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Physics.Dynamics;

/// <summary>
/// Owner-thread, data-oriented rigid-body world. Physics 3.0 uses retained dynamic-tree pair topology,
/// stable two-point warm-start manifolds, island sleep propagation, rotational CCD and retained joints.
/// </summary>
public sealed class PhysicsWorld2D : IDisposable
{
    private enum SlotState : byte { Free, Active }

    private struct BodySlot
    {
        public SlotState State;
        public uint Generation;
        public NodeHandle2D Node;
        public PhysicsBodyType2D Type;
        public Vector2 Position;
        public Vector2 PreviousPosition;
        public float Rotation;
        public float PreviousRotation;
        public Vector2 Velocity;
        public float AngularVelocity;
        public float InverseMass;
        public float InverseInertia;
        public float LinearDamping;
        public float AngularDamping;
        public float GravityScale;
        public bool AllowSleep;
        public bool Awake;
        public bool Continuous;
        public bool FixedRotation;
        public float SleepThresholdScale;
        public float SleepTimer;
        public int FirstFixture;
        public int FixtureCount;
    }

    private struct FixtureSlot
    {
        public SlotState State;
        public uint Generation;
        public int BodyIndex;
        public int NextBodyFixture;
        public ColliderShape2D Shape;
        public PhysicsMaterial2D Material;
        public uint Layer;
        public uint Mask;
        public bool Sensor;
        public float Density;
        public PhysicsProxyHandle2D Proxy;
        public Vector2 AabbMin;
        public Vector2 AabbMax;
    }

    private struct JointSlot
    {
        public SlotState State;
        public uint Generation;
        public PhysicsJointType2D Type;
        public int A;
        public int B;
        public Vector2 LocalAnchorA;
        public Vector2 LocalAnchorB;
        public float ReferenceValue;
        public float MinimumValue;
        public float MaximumValue;
        public float FrequencyHz;
        public float DampingRatio;
        public bool CollideConnected;
        public float AccumulatedScalarImpulse;
        public Vector2 AccumulatedVectorImpulse;
        public float AccumulatedAngularImpulse;
    }

    private struct ContactPointConstraint
    {
        public Vector2 Point;
        public float Penetration;
        public uint FeatureId;
        public float NormalImpulse;
        public float TangentImpulse;
    }

    private struct ContactConstraint
    {
        public int FixtureA;
        public int FixtureB;
        public int A;
        public int B;
        public Vector2 Normal;
        public float Friction;
        public float Restitution;
        public bool Trigger;
        public ulong PairKey;
        public int PointCount;
        public ContactPointConstraint Point0;
        public ContactPointConstraint Point1;
    }

    private readonly record struct ManifoldPointCache(Vector2 Point, uint FeatureId, float NormalImpulse, float TangentImpulse);
    private readonly record struct ManifoldCache(Vector2 Normal, int PointCount, ManifoldPointCache Point0, ManifoldPointCache Point1);

    private static int s_nextWorldId;
    private readonly World2D _world;
    private readonly PhysicsWorldOptions2D _options;
    private readonly PhysicsBroadPhaseTree2D _broadPhase;
    private BodySlot[] _bodies;
    private FixtureSlot[] _fixtures;
    private JointSlot[] _joints;
    private int[] _freeBodies;
    private int[] _freeFixtures;
    private int[] _freeJoints;
    private int _freeBodyCount;
    private int _freeFixtureCount;
    private int _freeJointCount;
    private int _nextBody;
    private int _nextFixture;
    private int _nextJoint;
    private int _activeBodyCount;
    private int _activeFixtureCount;
    private int _activeJointCount;
    private ContactConstraint[] _contacts;
    private int _contactCount;
    private int[] _queryScratch;
    private int[] _queryBodyMarks;
    private int _queryBodyStamp;
    private ulong[] _pairScratch;
    private readonly PhysicsPairManager2D _pairManager = new();
    private int[] _movedFixtures;
    private bool[] _movedFixtureMarks;
    private int _movedFixtureCount;
    private int[] _islandParents;
    private byte[] _islandRanks;
    private bool[] _islandActive;
    private bool[] _islandRootSeen;
    private bool[] _islandCanSleep;
    private bool[] _islandHasMotion;
    private float[] _islandMinimumSleepTimer;
    private readonly Dictionary<ulong, ManifoldCache> _manifoldCache = new();
    private readonly Dictionary<ulong, PhysicsContact2D> _lastContacts = new();
    private readonly HashSet<ulong> _noCollideBodyPairs = new();
    private readonly List<PhysicsContactEvent2D> _events = new(128);
    private readonly List<ulong> _pairRemovalScratch = new(64);
    private readonly List<ulong> _stalePotentialPairs = new(64);
    private WorldTransformUpdate2D[] _worldUpdateScratch;
    private bool _disposed;
    private int _ownerThreadId;

    private int _statisticsSequence;
    private int _statisticsActiveBodies;
    private int _statisticsAwakeDynamicBodies;
    private int _statisticsBroadPhasePairs;
    private int _statisticsContacts;
    private int _statisticsSolverIterations;
    private int _statisticsPublishedNodeTransforms;
    private int _statisticsBroadPhaseProxies;
    private int _statisticsWarmStartedContacts;
    private int _statisticsJointConstraints;
    private int _statisticsToiEvents;
    private int _statisticsContactPoints;
    private int _statisticsIslandCount;
    private int _statisticsSleepingDynamicBodies;
    private long _statisticsPairTopologyRevision;
    private long _statisticsStepMillisecondsBits;

    public PhysicsWorld2D(World2D world, PhysicsWorldOptions2D? options = null, int initialCapacity = 128)
    {
        _world = world ?? throw new ArgumentNullException(nameof(world));
        if (initialCapacity < 1) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        var source = options ?? new PhysicsWorldOptions2D();
        source.Validate();
        _options = new PhysicsWorldOptions2D
        {
            Gravity = source.Gravity,
            VelocityIterations = source.VelocityIterations,
            PositionIterations = source.PositionIterations,
            SleepLinearThreshold = source.SleepLinearThreshold,
            SleepAngularThreshold = source.SleepAngularThreshold,
            SleepSeconds = source.SleepSeconds,
            MaxTranslationPerStep = source.MaxTranslationPerStep,
            BroadPhaseFatMargin = source.BroadPhaseFatMargin,
            LinearSlop = source.LinearSlop,
            PositionCorrectionFactor = source.PositionCorrectionFactor,
            WarmStarting = source.WarmStarting,
            CcdIterations = source.CcdIterations,
            CcdSweepSamples = source.CcdSweepSamples,
            MaximumToiEventsPerStep = source.MaximumToiEventsPerStep
        };
        var capacity = RoundCapacity(initialCapacity);
        _bodies = new BodySlot[capacity];
        _fixtures = new FixtureSlot[checked(capacity * 2)];
        _joints = new JointSlot[Math.Max(32, capacity / 2)];
        _freeBodies = new int[capacity];
        _freeFixtures = new int[_fixtures.Length];
        _freeJoints = new int[_joints.Length];
        _contacts = new ContactConstraint[Math.Max(128, capacity * 2)];
        _queryScratch = new int[Math.Max(128, capacity)];
        _queryBodyMarks = new int[capacity];
        _pairScratch = new ulong[Math.Max(128, capacity * 2)];
        _movedFixtures = new int[Math.Max(128, capacity * 2)];
        _movedFixtureMarks = new bool[_fixtures.Length];
        _islandParents = new int[capacity];
        _islandRanks = new byte[capacity];
        _islandActive = new bool[capacity];
        _islandRootSeen = new bool[capacity];
        _islandCanSleep = new bool[capacity];
        _islandHasMotion = new bool[capacity];
        _islandMinimumSleepTimer = new float[capacity];
        _worldUpdateScratch = new WorldTransformUpdate2D[Math.Max(64, capacity)];
        _broadPhase = new PhysicsBroadPhaseTree2D(_options.BroadPhaseFatMargin);
        WorldId = unchecked((uint)Interlocked.Increment(ref s_nextWorldId));
        if (WorldId == 0) WorldId = unchecked((uint)Interlocked.Increment(ref s_nextWorldId));
        _ownerThreadId = Environment.CurrentManagedThreadId;
    }

    public event PhysicsContactEventHandler2D? ContactChanged;
    public World2D World => _world;
    public uint WorldId { get; }
    public int Count { get { EnsureOwner(); return _activeBodyCount; } }
    public int FixtureCount { get { EnsureOwner(); return _activeFixtureCount; } }
    public int JointCount { get { EnsureOwner(); return _activeJointCount; } }
    public Vector2 Gravity
    {
        get { EnsureOwner(); return _options.Gravity; }
        set { EnsureOwner(); if (!Finite(value)) throw new ArgumentOutOfRangeException(nameof(value)); _options.Gravity = value; WakeAll(); }
    }
    public PhysicsStepStatistics2D LastStatistics => CaptureStatistics();
    public int OwnerThreadId => Volatile.Read(ref _ownerThreadId);

    public void ReleaseOwnership()
    {
        EnsureOwner();
        Volatile.Write(ref _ownerThreadId, 0);
    }

    public void ClaimOwnership()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var current = Environment.CurrentManagedThreadId;
        var owner = Interlocked.CompareExchange(ref _ownerThreadId, current, 0);
        if (owner != 0 && owner != current) throw new InvalidOperationException($"PhysicsWorld2D is owned by thread {owner}; thread {current} cannot claim it.");
    }

    public PhysicsBodyHandle2D CreateBody(PhysicsBodyDescriptor2D descriptor)
    {
        EnsureOwner();
        descriptor.Validate();
        if (descriptor.Node.IsValid && !_world.IsAlive(descriptor.Node)) throw new ArgumentException("Physics body node must be alive in the bound World2D.", nameof(descriptor));
        var index = AllocateBody();
        ref var body = ref _bodies[index];
        body.State = SlotState.Active;
        body.Generation = NextGeneration(body.Generation);
        body.Node = descriptor.Node;
        body.Type = descriptor.BodyType;
        body.Position = descriptor.Position;
        body.Rotation = descriptor.Rotation;
        if (descriptor.Node.IsValid)
        {
            var transform = _world.GetTransform(descriptor.Node);
            body.Position = transform.Position;
            body.Rotation = transform.Rotation;
        }
        body.PreviousPosition = body.Position;
        body.PreviousRotation = body.Rotation;
        body.Velocity = descriptor.LinearVelocity;
        body.AngularVelocity = descriptor.AngularVelocity;
        body.LinearDamping = descriptor.LinearDamping;
        body.AngularDamping = descriptor.AngularDamping;
        body.GravityScale = descriptor.GravityScale;
        body.AllowSleep = descriptor.AllowSleep;
        body.Awake = descriptor.BodyType != PhysicsBodyType2D.Static;
        body.Continuous = descriptor.Continuous;
        body.FixedRotation = descriptor.FixedRotation;
        body.SleepThresholdScale = descriptor.SleepThresholdScale;
        body.FirstFixture = -1;
        body.FixtureCount = 0;
        body.SleepTimer = 0f;
        _activeBodyCount++;

        try
        {
            // Insert in reverse so descriptor order is preserved while using a singly-linked fixture list.
            for (var fixtureIndex = descriptor.FixtureCount - 1; fixtureIndex >= 0; fixtureIndex--)
                CreateFixtureCore(index, descriptor.GetFixture(fixtureIndex));
            ComputeMass(index, descriptor.Mass);
            return HandleBody(index);
        }
        catch
        {
            DestroyAllFixtures(index, emitEvents: false);
            var generation = body.Generation;
            body = new BodySlot { Generation = generation };
            FreeBody(index);
            _activeBodyCount--;
            throw;
        }
    }

    public PhysicsFixtureHandle2D CreateFixture(PhysicsBodyHandle2D bodyHandle, PhysicsFixtureDescriptor2D descriptor, bool recomputeMass = true)
    {
        EnsureOwner();
        descriptor.Validate();
        var bodyIndex = RequireBody(bodyHandle);
        var handle = CreateFixtureCore(bodyIndex, descriptor);
        if (recomputeMass && _bodies[bodyIndex].Type == PhysicsBodyType2D.Dynamic)
        {
            var mass = _bodies[bodyIndex].InverseMass > 0f ? 1f / _bodies[bodyIndex].InverseMass : 1f;
            ComputeMass(bodyIndex, mass);
        }
        Wake(ref _bodies[bodyIndex]);
        return handle;
    }

    public void DestroyFixture(PhysicsFixtureHandle2D handle, bool recomputeMass = true)
    {
        EnsureOwner();
        var fixtureIndex = RequireFixture(handle);
        var bodyIndex = _fixtures[fixtureIndex].BodyIndex;
        if (_bodies[bodyIndex].FixtureCount <= 1) throw new InvalidOperationException("A live physics body must retain at least one fixture.");
        RemoveFixtureFromBody(bodyIndex, fixtureIndex);
        DestroyFixtureCore(fixtureIndex, emitEvents: true);
        if (recomputeMass && _bodies[bodyIndex].Type == PhysicsBodyType2D.Dynamic)
        {
            var mass = _bodies[bodyIndex].InverseMass > 0f ? 1f / _bodies[bodyIndex].InverseMass : 1f;
            ComputeMass(bodyIndex, mass);
        }
        Wake(ref _bodies[bodyIndex]);
    }

    public int CopyFixtures(PhysicsBodyHandle2D bodyHandle, Span<PhysicsFixtureHandle2D> destination)
    {
        EnsureOwner();
        var bodyIndex = RequireBody(bodyHandle);
        var written = 0;
        for (var fixture = _bodies[bodyIndex].FirstFixture; fixture >= 0; fixture = _fixtures[fixture].NextBodyFixture)
        {
            if (written < destination.Length) destination[written] = HandleFixture(fixture);
            written++;
        }
        return written;
    }

    public bool IsAlive(PhysicsBodyHandle2D handle)
    {
        if (_disposed) return false;
        EnsureOwner();
        return TryResolveBody(handle, out _);
    }

    public bool IsAlive(PhysicsFixtureHandle2D handle)
    {
        if (_disposed) return false;
        EnsureOwner();
        return TryResolveFixture(handle, out _);
    }

    public bool IsAlive(PhysicsJointHandle2D handle)
    {
        if (_disposed) return false;
        EnsureOwner();
        return TryResolveJoint(handle, out _);
    }

    public void DestroyBody(PhysicsBodyHandle2D handle)
    {
        EnsureOwner();
        var index = RequireBody(handle);
        DestroyJointsForBody(index);
        DestroyAllFixtures(index, emitEvents: true);
        var generation = _bodies[index].Generation;
        _bodies[index] = new BodySlot { Generation = generation };
        FreeBody(index);
        _activeBodyCount--;
    }

    public PhysicsBodyDescriptor2D GetDescriptor(PhysicsBodyHandle2D handle)
    {
        EnsureOwner();
        var index = RequireBody(handle);
        ref var body = ref _bodies[index];
        var fixtures = new PhysicsFixtureDescriptor2D[body.FixtureCount];
        var cursor = 0;
        for (var fixture = body.FirstFixture; fixture >= 0; fixture = _fixtures[fixture].NextBodyFixture)
        {
            ref var f = ref _fixtures[fixture];
            fixtures[cursor++] = new PhysicsFixtureDescriptor2D(f.Shape, f.Material, f.Layer, f.Mask, f.Sensor, f.Density);
        }
        var first = fixtures[0];
        var mass = body.InverseMass > 0f ? 1f / body.InverseMass : 0f;
        return new PhysicsBodyDescriptor2D(body.Node, body.Type, first.Shape, body.Position, body.Rotation, body.Velocity, body.AngularVelocity,
            mass, body.LinearDamping, body.AngularDamping, body.GravityScale, first.Material, first.CollisionLayer, first.CollisionMask, first.IsSensor, body.AllowSleep)
        {
            Fixtures = fixtures,
            Continuous = body.Continuous,
            FixedRotation = body.FixedRotation,
            SleepThresholdScale = body.SleepThresholdScale
        };
    }

    public void SetVelocity(PhysicsBodyHandle2D handle, Vector2 linear, float angular = 0f)
    {
        EnsureOwner();
        if (!Finite(linear) || !float.IsFinite(angular)) throw new ArgumentOutOfRangeException(nameof(linear));
        ref var body = ref _bodies[RequireBody(handle)];
        if (body.Type == PhysicsBodyType2D.Static) throw new InvalidOperationException("Static bodies cannot have velocity.");
        body.Velocity = linear;
        body.AngularVelocity = body.FixedRotation ? 0f : angular;
        Wake(ref body);
    }

    public void AddImpulse(PhysicsBodyHandle2D handle, Vector2 impulse, Vector2? worldPoint = null)
    {
        EnsureOwner();
        if (!Finite(impulse)) throw new ArgumentOutOfRangeException(nameof(impulse));
        ref var body = ref _bodies[RequireBody(handle)];
        if (body.Type != PhysicsBodyType2D.Dynamic) return;
        body.Velocity += impulse * body.InverseMass;
        if (!body.FixedRotation && worldPoint is { } point)
        {
            if (!Finite(point)) throw new ArgumentOutOfRangeException(nameof(worldPoint));
            body.AngularVelocity += Cross(point - body.Position, impulse) * body.InverseInertia;
        }
        Wake(ref body);
    }

    public void Teleport(PhysicsBodyHandle2D handle, Vector2 position, float rotation, bool clearVelocity = false)
    {
        EnsureOwner();
        if (!Finite(position) || !float.IsFinite(rotation)) throw new ArgumentOutOfRangeException(nameof(position));
        var index = RequireBody(handle);
        ref var body = ref _bodies[index];
        body.Position = body.PreviousPosition = position;
        body.Rotation = body.PreviousRotation = rotation;
        if (clearVelocity) { body.Velocity = Vector2.Zero; body.AngularVelocity = 0f; }
        Wake(ref body);
        UpdateBodyProxies(index, Vector2.Zero);
        PublishNodeImmediate(ref body);
    }

    public void SynchronizeFromWorld(PhysicsBodyHandle2D handle, bool clearVelocity = false)
    {
        EnsureOwner();
        var index = RequireBody(handle);
        ref var body = ref _bodies[index];
        if (!body.Node.IsValid || !_world.IsAlive(body.Node)) return;
        var transform = _world.GetTransform(body.Node);
        var displacement = transform.Position - body.Position;
        body.Position = body.PreviousPosition = transform.Position;
        body.Rotation = body.PreviousRotation = transform.Rotation;
        if (clearVelocity) { body.Velocity = Vector2.Zero; body.AngularVelocity = 0f; }
        Wake(ref body);
        UpdateBodyProxies(index, displacement);
    }

    public PhysicsJointHandle2D CreateJoint(PhysicsJointDescriptor2D descriptor)
    {
        EnsureOwner();
        descriptor.Validate();
        var a = RequireBody(descriptor.BodyA);
        var b = RequireBody(descriptor.BodyB);
        if (a == b) throw new ArgumentException("A joint cannot connect a body to itself.", nameof(descriptor));
        var index = AllocateJoint();
        ref var joint = ref _joints[index];
        joint.State = SlotState.Active;
        joint.Generation = NextGeneration(joint.Generation);
        joint.Type = descriptor.Type;
        joint.A = a;
        joint.B = b;
        joint.LocalAnchorA = descriptor.LocalAnchorA;
        joint.LocalAnchorB = descriptor.LocalAnchorB;
        joint.ReferenceValue = descriptor.ReferenceValue;
        joint.MinimumValue = descriptor.MinimumValue;
        joint.MaximumValue = descriptor.MaximumValue;
        joint.FrequencyHz = descriptor.FrequencyHz;
        joint.DampingRatio = descriptor.DampingRatio;
        joint.CollideConnected = descriptor.CollideConnected;
        _activeJointCount++;
        if (!joint.CollideConnected) _noCollideBodyPairs.Add(BodyPairKey(a, b));
        Wake(ref _bodies[a]); Wake(ref _bodies[b]);
        return HandleJoint(index);
    }

    public PhysicsJointDescriptor2D GetJointDescriptor(PhysicsJointHandle2D handle)
    {
        EnsureOwner();
        ref var joint = ref _joints[RequireJoint(handle)];
        return new PhysicsJointDescriptor2D(joint.Type, HandleBody(joint.A), HandleBody(joint.B), joint.LocalAnchorA, joint.LocalAnchorB,
            joint.ReferenceValue, joint.MinimumValue, joint.MaximumValue, joint.FrequencyHz, joint.DampingRatio, joint.CollideConnected);
    }

    public void DestroyJoint(PhysicsJointHandle2D handle)
    {
        EnsureOwner();
        DestroyJointCore(RequireJoint(handle));
    }

    public PhysicsStepStatistics2D Step(float deltaSeconds)
    {
        EnsureOwner();
        if (!float.IsFinite(deltaSeconds) || deltaSeconds <= 0f || deltaSeconds > 0.25f) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        var start = Stopwatch.GetTimestamp();
        var toiEvents = 0;

        Integrate(deltaSeconds);
        for (var bodyIndex = 0; bodyIndex < _nextBody; bodyIndex++)
        {
            ref var body = ref _bodies[bodyIndex];
            if (body.State != SlotState.Active || body.Type == PhysicsBodyType2D.Static) continue;
            if (body.Continuous && body.Awake && toiEvents < _options.MaximumToiEventsPerStep)
                toiEvents += ApplyContinuousCollision(bodyIndex);
            UpdateBodyProxies(bodyIndex, body.Position - body.PreviousPosition);
        }

        var broadPhasePairs = BuildContacts();
        var warmStarted = WarmStartContacts();
        WarmStartJoints();
        for (var iteration = 0; iteration < _options.VelocityIterations; iteration++)
        {
            for (var index = 0; index < _contactCount; index++) SolveVelocity(ref _contacts[index]);
            for (var joint = 0; joint < _nextJoint; joint++) if (_joints[joint].State == SlotState.Active) SolveJointVelocity(ref _joints[joint], deltaSeconds);
        }
        for (var iteration = 0; iteration < _options.PositionIterations; iteration++)
        {
            for (var index = 0; index < _contactCount; index++) SolvePosition(ref _contacts[index]);
            for (var joint = 0; joint < _nextJoint; joint++) if (_joints[joint].State == SlotState.Active) SolveJointPosition(ref _joints[joint]);
        }
        // Position constraints may move bodies after the initial broad-phase update. Keep fixture tight bounds
        // and tree proxies coherent for queries performed between simulation steps.
        for (var bodyIndex = 0; bodyIndex < _nextBody; bodyIndex++)
        {
            ref var body = ref _bodies[bodyIndex];
            if (body.State == SlotState.Active && body.Type != PhysicsBodyType2D.Static) UpdateBodyProxies(bodyIndex, Vector2.Zero);
        }
        StoreManifoldImpulses();
        var islandCount = UpdateSleepIslands(deltaSeconds, out var sleepingBodies);

        var awake = 0;
        var updateCount = 0;
        EnsureWorldUpdateCapacity(_activeBodyCount);
        for (var i = 0; i < _nextBody; i++)
        {
            ref var body = ref _bodies[i];
            if (body.State != SlotState.Active) continue;
            if (body.Type == PhysicsBodyType2D.Dynamic && body.Awake) awake++;
            if (body.Type == PhysicsBodyType2D.Static || !body.Node.IsValid || !_world.IsAlive(body.Node)) continue;
            var transform = _world.GetTransform(body.Node);
            if (transform.Position == body.Position && transform.Rotation == body.Rotation) continue;
            _worldUpdateScratch[updateCount++] = new WorldTransformUpdate2D(body.Node, transform with { Position = body.Position, Rotation = body.Rotation });
        }
        var published = updateCount == 0 ? 0 : _world.SetTransforms(_worldUpdateScratch.AsSpan(0, updateCount));
        PublishContactEvents();
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var statistics = new PhysicsStepStatistics2D(
            _activeBodyCount, awake, broadPhasePairs, _contactCount,
            _options.VelocityIterations + _options.PositionIterations, published, elapsed)
        {
            BroadPhaseProxies = _broadPhase.Count,
            WarmStartedContacts = warmStarted,
            JointConstraints = _activeJointCount,
            ToiEvents = toiEvents,
            ContactPoints = CountContactPoints(),
            IslandCount = islandCount,
            SleepingDynamicBodies = sleepingBodies,
            PairTopologyRevision = _pairManager.TopologyRevision
        };
        PublishStatistics(statistics);
        return statistics;
    }

    public int OverlapAabb(Vector2 min, Vector2 max, Span<PhysicsBodyHandle2D> destination, uint layerMask = uint.MaxValue)
    {
        EnsureOwner();
        if (!Finite(min) || !Finite(max) || min.X > max.X || min.Y > max.Y) throw new ArgumentOutOfRangeException(nameof(max));
        var bounds = new RectF2D(min.X, min.Y, max.X - min.X, max.Y - min.Y);
        var candidates = QueryBroadPhase(bounds);
        var stamp = BeginBodyQuery();
        var written = 0;
        // Tree order is intentionally irrelevant; sort fixture slots so returned bodies are deterministic.
        Array.Sort(_queryScratch, 0, candidates);
        for (var i = 0; i < candidates; i++)
        {
            var fixtureIndex = _queryScratch[i];
            ref var fixture = ref _fixtures[fixtureIndex];
            if (fixture.State != SlotState.Active || (fixture.Layer & layerMask) == 0u) continue;
            var bodyIndex = fixture.BodyIndex;
            if (_queryBodyMarks[bodyIndex] == stamp) continue;
            _queryBodyMarks[bodyIndex] = stamp;
            if (written == destination.Length) break;
            destination[written++] = HandleBody(bodyIndex);
        }
        return written;
    }

    public int OverlapShape(in ColliderShape2D shape, Vector2 position, float rotation, Span<PhysicsBodyHandle2D> destination, uint layerMask = uint.MaxValue)
    {
        EnsureOwner();
        shape.Validate();
        if (!Finite(position) || !float.IsFinite(rotation)) throw new ArgumentOutOfRangeException(nameof(position));
        var bounds = PhysicsCollision2D.ComputeRect(shape, position, rotation);
        var candidates = QueryBroadPhase(bounds);
        var stamp = BeginBodyQuery();
        var written = 0;
        Array.Sort(_queryScratch, 0, candidates);
        for (var i = 0; i < candidates; i++)
        {
            var fixtureIndex = _queryScratch[i];
            ref var fixture = ref _fixtures[fixtureIndex];
            if ((fixture.Layer & layerMask) == 0u) continue;
            ref var body = ref _bodies[fixture.BodyIndex];
            if (_queryBodyMarks[fixture.BodyIndex] == stamp) continue;
            if (!PhysicsCollision2D.TryCollide(shape, position, rotation, fixture.Shape, body.Position, body.Rotation, _options.LinearSlop, out _)) continue;
            _queryBodyMarks[fixture.BodyIndex] = stamp;
            if (written == destination.Length) break;
            destination[written++] = HandleBody(fixture.BodyIndex);
        }
        return written;
    }

    public bool Raycast(Vector2 origin, Vector2 direction, float maximumDistance, out PhysicsRaycastHit2D hit, uint layerMask = uint.MaxValue)
    {
        EnsureOwner();
        if (!Finite(origin) || !Finite(direction) || direction.LengthSquared() < 1e-12f) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!float.IsFinite(maximumDistance) || maximumDistance <= 0f) throw new ArgumentOutOfRangeException(nameof(maximumDistance));
        direction = Vector2.Normalize(direction);
        var candidates = RayQueryBroadPhase(origin, direction, maximumDistance);
        var best = float.PositiveInfinity;
        var bestFixture = int.MaxValue;
        var bestHit = default(PhysicsRaycastHit2D);
        for (var i = 0; i < candidates; i++)
        {
            var fixtureIndex = _queryScratch[i];
            ref var fixture = ref _fixtures[fixtureIndex];
            if ((fixture.Layer & layerMask) == 0u) continue;
            ref var body = ref _bodies[fixture.BodyIndex];
            if (!PhysicsCollision2D.Raycast(fixture.Shape, body.Position, body.Rotation, origin, direction, maximumDistance, _options.LinearSlop, out var fraction, out var normal)) continue;
            if (fraction > best || (fraction == best && fixtureIndex >= bestFixture)) continue;
            best = fraction;
            bestFixture = fixtureIndex;
            bestHit = new PhysicsRaycastHit2D(HandleBody(fixture.BodyIndex), origin + direction * (fraction * maximumDistance), normal, fraction)
            {
                Fixture = HandleFixture(fixtureIndex)
            };
        }
        hit = bestHit;
        return best < float.PositiveInfinity;
    }

    public bool ShapeCast(
        in ColliderShape2D shape,
        Vector2 startPosition,
        float startRotation,
        Vector2 translation,
        out PhysicsShapeCastHit2D hit,
        uint layerMask = uint.MaxValue)
    {
        EnsureOwner();
        shape.Validate();
        if (!Finite(startPosition) || !float.IsFinite(startRotation) || !Finite(translation)) throw new ArgumentOutOfRangeException(nameof(startPosition));
        var startBounds = PhysicsCollision2D.ComputeRect(shape, startPosition, startRotation);
        var endBounds = new RectF2D(startBounds.X + translation.X, startBounds.Y + translation.Y, startBounds.Width, startBounds.Height);
        var swept = Union(startBounds, endBounds);
        var candidates = QueryBroadPhase(swept);
        var best = 1f;
        var bestFixture = int.MaxValue;
        var hasHit = false;
        var bestHit = default(PhysicsShapeCastHit2D);
        for (var i = 0; i < candidates; i++)
        {
            var fixtureIndex = _queryScratch[i];
            ref var fixture = ref _fixtures[fixtureIndex];
            if ((fixture.Layer & layerMask) == 0u) continue;
            ref var body = ref _bodies[fixture.BodyIndex];
            var targetBounds = new RectF2D(fixture.AabbMin.X, fixture.AabbMin.Y, fixture.AabbMax.X - fixture.AabbMin.X, fixture.AabbMax.Y - fixture.AabbMin.Y);
            if (!PhysicsCollision2D.SweepAabb(startBounds, translation, targetBounds, out var fraction, out var normal) || fraction > best) continue;
            // Refine from the conservative AABB entry. A false-positive remains conservative; a real overlap supplies a geometric normal.
            var low = MathF.Max(0f, fraction - 0.05f);
            var high = MathF.Min(1f, fraction + 0.05f);
            var found = false;
            PhysicsCollisionResult2D collision = default;
            for (var iteration = 0; iteration < _options.CcdIterations; iteration++)
            {
                var mid = (low + high) * 0.5f;
                var position = startPosition + translation * mid;
                if (PhysicsCollision2D.TryCollide(shape, position, startRotation, fixture.Shape, body.Position, body.Rotation, _options.LinearSlop, out collision))
                {
                    found = true; high = mid;
                }
                else low = mid;
            }
            var resolved = found ? high : fraction;
            if (resolved > best || (resolved == best && fixtureIndex >= bestFixture)) continue;
            best = resolved;
            bestFixture = fixtureIndex;
            hasHit = true;
            if (found) normal = collision.Normal;
            var point = found ? collision.Point : startPosition + translation * resolved;
            bestHit = new PhysicsShapeCastHit2D(HandleBody(fixture.BodyIndex), HandleFixture(fixtureIndex), point, normal, resolved);
        }
        hit = bestHit;
        return hasHit;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ContactChanged = null;
        Array.Clear(_bodies);
        Array.Clear(_fixtures);
        Array.Clear(_joints);
        _broadPhase.Clear();
        _pairManager.Clear();
        _movedFixtureCount = 0;
        Array.Clear(_movedFixtureMarks);
        _manifoldCache.Clear();
        _lastContacts.Clear();
        _noCollideBodyPairs.Clear();
        _events.Clear();
        _pairRemovalScratch.Clear();
    }

    private void Integrate(float dt)
    {
        for (var i = 0; i < _nextBody; i++)
        {
            ref var body = ref _bodies[i];
            if (body.State != SlotState.Active) continue;
            body.PreviousPosition = body.Position;
            body.PreviousRotation = body.Rotation;
            if (body.Type == PhysicsBodyType2D.Dynamic && body.Awake)
            {
                body.Velocity += _options.Gravity * (body.GravityScale * dt);
                body.Velocity *= 1f / (1f + body.LinearDamping * dt);
                if (!body.FixedRotation) body.AngularVelocity *= 1f / (1f + body.AngularDamping * dt);
                else body.AngularVelocity = 0f;
            }
            if (body.Type == PhysicsBodyType2D.Static || !body.Awake) continue;
            var translation = body.Velocity * dt;
            var length = translation.Length();
            if (length > _options.MaxTranslationPerStep) translation *= _options.MaxTranslationPerStep / length;
            body.Position += translation;
            if (!body.FixedRotation) body.Rotation += body.AngularVelocity * dt;
        }
    }

    private int ApplyContinuousCollision(int bodyIndex)
    {
        ref var body = ref _bodies[bodyIndex];
        var translation = body.Position - body.PreviousPosition;
        var rotationDelta = body.Rotation - body.PreviousRotation;
        if (translation.LengthSquared() <= _options.LinearSlop * _options.LinearSlop && MathF.Abs(rotationDelta) <= 1e-5f)
            return 0;

        var bestFraction = 1f;
        var bestNormal = Vector2.Zero;
        for (var fixtureIndex = body.FirstFixture; fixtureIndex >= 0; fixtureIndex = _fixtures[fixtureIndex].NextBodyFixture)
        {
            ref var moving = ref _fixtures[fixtureIndex];
            var sweepRadius = ComputeSweepRadius(in moving.Shape);
            var startBounds = PhysicsCollision2D.ComputeRect(moving.Shape, body.PreviousPosition, body.PreviousRotation);
            var endBounds = PhysicsCollision2D.ComputeRect(moving.Shape, body.Position, body.Rotation);
            var swept = Union(startBounds, endBounds);
            var conservativeStart = new RectF2D(body.PreviousPosition.X - sweepRadius, body.PreviousPosition.Y - sweepRadius, sweepRadius * 2f, sweepRadius * 2f);
            var conservativeEnd = new RectF2D(body.Position.X - sweepRadius, body.Position.Y - sweepRadius, sweepRadius * 2f, sweepRadius * 2f);
            swept = Union(swept, Union(conservativeStart, conservativeEnd));
            var candidateCount = QueryBroadPhase(swept, fixtureIndex);

            var angularTravel = MathF.Abs(rotationDelta) * MathF.Max(sweepRadius, _options.LinearSlop);
            var adaptiveSamples = (int)MathF.Ceiling(angularTravel / MathF.Max(_options.LinearSlop * 4f, 0.01f));
            var samples = Math.Clamp(Math.Max(_options.CcdSweepSamples, adaptiveSamples), 4, 64);

            for (var i = 0; i < candidateCount; i++)
            {
                var otherFixtureIndex = _queryScratch[i];
                ref var other = ref _fixtures[otherFixtureIndex];
                if (other.State != SlotState.Active || other.BodyIndex == bodyIndex || other.Sensor || !FiltersAllow(in moving, in other)) continue;
                ref var otherBody = ref _bodies[other.BodyIndex];
                if (otherBody.Type == PhysicsBodyType2D.Dynamic && otherBody.Continuous) continue;
                if (_noCollideBodyPairs.Contains(BodyPairKey(bodyIndex, other.BodyIndex))) continue;

                var low = 0f;
                var high = 1f;
                var bracketed = false;
                PhysicsCollisionResult2D collision = default;
                for (var sample = 1; sample <= samples; sample++)
                {
                    var fraction = sample / (float)samples;
                    if (fraction >= bestFraction) break;
                    if (!CollideAtFraction(fixtureIndex, otherFixtureIndex, fraction, out collision))
                    {
                        low = fraction;
                        continue;
                    }
                    high = fraction;
                    bracketed = true;
                    break;
                }
                if (!bracketed) continue;

                for (var iteration = 0; iteration < _options.CcdIterations; iteration++)
                {
                    var mid = (low + high) * 0.5f;
                    if (CollideAtFraction(fixtureIndex, otherFixtureIndex, mid, out collision)) high = mid;
                    else low = mid;
                }
                if (high >= bestFraction) continue;
                bestFraction = high;
                bestNormal = collision.Normal;
            }
        }

        if (bestFraction >= 1f) return 0;
        var safeFraction = MathF.Max(0f, bestFraction - 0.001f);
        body.Position = Vector2.Lerp(body.PreviousPosition, body.Position, safeFraction);
        body.Rotation = body.PreviousRotation + rotationDelta * safeFraction;
        if (bestNormal != Vector2.Zero)
        {
            var into = Vector2.Dot(body.Velocity, bestNormal);
            if (into < 0f) body.Velocity -= bestNormal * into;
        }
        return 1;
    }

    private bool CollideAtFraction(int movingFixtureIndex, int otherFixtureIndex, float fraction, out PhysicsCollisionResult2D collision)
    {
        ref var moving = ref _fixtures[movingFixtureIndex];
        ref var other = ref _fixtures[otherFixtureIndex];
        ref var movingBody = ref _bodies[moving.BodyIndex];
        ref var otherBody = ref _bodies[other.BodyIndex];
        var movingPosition = Vector2.Lerp(movingBody.PreviousPosition, movingBody.Position, fraction);
        var movingRotation = movingBody.PreviousRotation + (movingBody.Rotation - movingBody.PreviousRotation) * fraction;
        var otherPosition = Vector2.Lerp(otherBody.PreviousPosition, otherBody.Position, fraction);
        var otherRotation = otherBody.PreviousRotation + (otherBody.Rotation - otherBody.PreviousRotation) * fraction;
        return PhysicsCollision2D.TryCollide(moving.Shape, movingPosition, movingRotation, other.Shape, otherPosition, otherRotation, _options.LinearSlop, out collision);
    }

    private static float ComputeSweepRadius(in ColliderShape2D shape)
    {
        return shape.Kind switch
        {
            ColliderShapeKind2D.Circle => shape.Radius,
            ColliderShapeKind2D.Box => shape.HalfExtents.Length(),
            ColliderShapeKind2D.Capsule or ColliderShapeKind2D.Segment or ColliderShapeKind2D.Edge
                => MathF.Max(shape.PointA.Length(), shape.PointB.Length()) + shape.Radius,
            ColliderShapeKind2D.Polygon or ColliderShapeKind2D.Chain => ComputeVertexSweepRadius(shape.Vertices.Span, shape.Radius),
            _ => shape.Radius,
        };
    }

    private static float ComputeVertexSweepRadius(ReadOnlySpan<Vector2> vertices, float radius)
    {
        var maximum = 0f;
        for (var index = 0; index < vertices.Length; index++) maximum = MathF.Max(maximum, vertices[index].Length());
        return maximum + radius;
    }

    private int BuildContacts()
    {
        _contactCount = 0;
        _pairManager.BeginStep();
        DiscoverPotentialPairs();
        _stalePotentialPairs.Clear();
        var orderedPairs = _pairManager.OrderedKeys;
        for (var index = 0; index < orderedPairs.Length; index++)
        {
            var key = orderedPairs[index];
            DecodePairKey(key, out var fixtureA, out var fixtureB);
            if (!CanRetainPotentialPair(fixtureA, fixtureB))
            {
                _stalePotentialPairs.Add(key);
                continue;
            }
            if (!TryCollide(fixtureA, fixtureB, out var contact)) continue;
            EnsureContactCapacity(_contactCount + 1);
            _contacts[_contactCount++] = contact;
            _pairManager.MarkTouching(key);
            _lastContacts[key] = ToPublic(in contact);
        }
        return _pairManager.Count;
    }

    private void DiscoverPotentialPairs()
    {
        for (var movedIndex = 0; movedIndex < _movedFixtureCount; movedIndex++)
        {
            var fixtureIndex = _movedFixtures[movedIndex];
            _movedFixtureMarks[fixtureIndex] = false;
            if ((uint)fixtureIndex >= (uint)_nextFixture) continue;
            ref var fixture = ref _fixtures[fixtureIndex];
            if (fixture.State != SlotState.Active) continue;
            ref var body = ref _bodies[fixture.BodyIndex];
            if (body.Type == PhysicsBodyType2D.Static && !body.Awake) { /* static proxies can still discover against moved dynamics */ }
            var bounds = new RectF2D(fixture.AabbMin.X, fixture.AabbMin.Y, fixture.AabbMax.X - fixture.AabbMin.X, fixture.AabbMax.Y - fixture.AabbMin.Y);
            var count = QueryBroadPhase(bounds, fixtureIndex);
            for (var index = 0; index < count; index++)
            {
                var otherIndex = _queryScratch[index];
                if ((uint)otherIndex >= (uint)_nextFixture || otherIndex == fixtureIndex) continue;
                ref var other = ref _fixtures[otherIndex];
                if (other.State != SlotState.Active || other.BodyIndex == fixture.BodyIndex) continue;
                if (_bodies[fixture.BodyIndex].Type == PhysicsBodyType2D.Static && _bodies[other.BodyIndex].Type == PhysicsBodyType2D.Static) continue;
                if (!FiltersAllow(in fixture, in other)) continue;
                if (_noCollideBodyPairs.Contains(BodyPairKey(fixture.BodyIndex, other.BodyIndex))) continue;
                _pairManager.Add(FixturePairKey(fixtureIndex, otherIndex));
            }
        }
        _movedFixtureCount = 0;
    }

    private bool CanRetainPotentialPair(int fixtureAIndex, int fixtureBIndex)
    {
        if ((uint)fixtureAIndex >= (uint)_nextFixture || (uint)fixtureBIndex >= (uint)_nextFixture) return false;
        ref var fixtureA = ref _fixtures[fixtureAIndex];
        ref var fixtureB = ref _fixtures[fixtureBIndex];
        if (fixtureA.State != SlotState.Active || fixtureB.State != SlotState.Active || fixtureA.BodyIndex == fixtureB.BodyIndex) return false;
        if (_bodies[fixtureA.BodyIndex].Type == PhysicsBodyType2D.Static && _bodies[fixtureB.BodyIndex].Type == PhysicsBodyType2D.Static) return false;
        if (!FiltersAllow(in fixtureA, in fixtureB)) return false;
        if (_noCollideBodyPairs.Contains(BodyPairKey(fixtureA.BodyIndex, fixtureB.BodyIndex))) return false;
        return fixtureA.AabbMin.X <= fixtureB.AabbMax.X && fixtureA.AabbMax.X >= fixtureB.AabbMin.X
            && fixtureA.AabbMin.Y <= fixtureB.AabbMax.Y && fixtureA.AabbMax.Y >= fixtureB.AabbMin.Y;
    }

    private bool TryCollide(int fixtureAIndex, int fixtureBIndex, out ContactConstraint contact)
    {
        ref var fixtureA = ref _fixtures[fixtureAIndex];
        ref var fixtureB = ref _fixtures[fixtureBIndex];
        ref var a = ref _bodies[fixtureA.BodyIndex];
        ref var b = ref _bodies[fixtureB.BodyIndex];
        if (!PhysicsCollision2D.TryCollide(fixtureA.Shape, a.Position, a.Rotation, fixtureB.Shape, b.Position, b.Rotation, _options.LinearSlop, out var collision))
        {
            contact = default;
            return false;
        }
        var key = FixturePairKey(fixtureAIndex, fixtureBIndex);
        var point0 = CreateContactPoint(collision.Point0);
        var point1 = collision.PointCount > 1 ? CreateContactPoint(collision.Point1) : default;
        if (_options.WarmStarting && _manifoldCache.TryGetValue(key, out var cached) && Vector2.Dot(cached.Normal, collision.Normal) > 0.75f)
        {
            RestoreCachedImpulse(ref point0, in cached);
            if (collision.PointCount > 1) RestoreCachedImpulse(ref point1, in cached);
        }
        contact = new ContactConstraint
        {
            FixtureA = fixtureAIndex,
            FixtureB = fixtureBIndex,
            A = fixtureA.BodyIndex,
            B = fixtureB.BodyIndex,
            Normal = collision.Normal,
            Friction = MathF.Sqrt(fixtureA.Material.Friction * fixtureB.Material.Friction),
            Restitution = MathF.Max(fixtureA.Material.Restitution, fixtureB.Material.Restitution),
            Trigger = fixtureA.Sensor || fixtureB.Sensor,
            PairKey = key,
            PointCount = collision.PointCount,
            Point0 = point0,
            Point1 = point1,
        };
        return true;
    }

    private static ContactPointConstraint CreateContactPoint(in PhysicsCollisionPoint2D point)
        => new() { Point = point.Point, Penetration = point.Penetration, FeatureId = point.FeatureId };

    private static void RestoreCachedImpulse(ref ContactPointConstraint point, in ManifoldCache cached)
    {
        var cachedPoint0 = cached.Point0;
        var cachedPoint1 = cached.Point1;
        if (TryMatch(in point, in cachedPoint0, out var matched) || cached.PointCount > 1 && TryMatch(in point, in cachedPoint1, out matched))
        {
            point.NormalImpulse = matched.NormalImpulse;
            point.TangentImpulse = matched.TangentImpulse;
        }
    }

    private static bool TryMatch(in ContactPointConstraint point, in ManifoldPointCache cached, out ManifoldPointCache matched)
    {
        if (point.FeatureId == cached.FeatureId || point.FeatureId == 0u && cached.FeatureId == 0u && Vector2.DistanceSquared(point.Point, cached.Point) <= 0.04f)
        {
            matched = cached;
            return true;
        }
        matched = default;
        return false;
    }

    private int WarmStartContacts()
    {
        if (!_options.WarmStarting) return 0;
        var count = 0;
        for (var index = 0; index < _contactCount; index++)
        {
            ref var contact = ref _contacts[index];
            if (contact.Trigger) continue;
            var applied = WarmStartPoint(ref contact, ref contact.Point0);
            if (contact.PointCount > 1) applied |= WarmStartPoint(ref contact, ref contact.Point1);
            if (applied) count++;
        }
        return count;
    }

    private bool WarmStartPoint(ref ContactConstraint contact, ref ContactPointConstraint point)
    {
        if (MathF.Abs(point.NormalImpulse) <= 1e-8f && MathF.Abs(point.TangentImpulse) <= 1e-8f) return false;
        ref var a = ref _bodies[contact.A]; ref var b = ref _bodies[contact.B];
        var tangent = new Vector2(-contact.Normal.Y, contact.Normal.X);
        var impulse = contact.Normal * point.NormalImpulse + tangent * point.TangentImpulse;
        ApplyImpulse(ref a, -impulse, point.Point - a.Position);
        ApplyImpulse(ref b, impulse, point.Point - b.Position);
        return true;
    }

    private void SolveVelocity(ref ContactConstraint contact)
    {
        if (contact.Trigger) return;
        if (contact.PointCount == 2) SolveBlockNormal(ref contact);
        else SolvePointNormal(ref contact, ref contact.Point0);
        SolvePointFriction(ref contact, ref contact.Point0);
        if (contact.PointCount > 1) SolvePointFriction(ref contact, ref contact.Point1);
    }

    private void SolvePointNormal(ref ContactConstraint contact, ref ContactPointConstraint point)
    {
        ref var a = ref _bodies[contact.A]; ref var b = ref _bodies[contact.B];
        var ra = point.Point - a.Position; var rb = point.Point - b.Position;
        var relativeVelocity = VelocityAtPoint(in b, rb) - VelocityAtPoint(in a, ra);
        var normalVelocity = Vector2.Dot(relativeVelocity, contact.Normal);
        var denominator = EffectiveMass(in a, in b, ra, rb, contact.Normal);
        if (denominator <= 1e-8f) return;
        var restitution = MathF.Abs(normalVelocity) < 1f ? 0f : contact.Restitution;
        var lambda = -(1f + restitution) * normalVelocity / denominator;
        var previous = point.NormalImpulse;
        point.NormalImpulse = MathF.Max(previous + lambda, 0f);
        lambda = point.NormalImpulse - previous;
        var impulse = contact.Normal * lambda;
        ApplyImpulse(ref a, -impulse, ra); ApplyImpulse(ref b, impulse, rb);
    }

    private void SolveBlockNormal(ref ContactConstraint contact)
    {
        ref var a = ref _bodies[contact.A]; ref var b = ref _bodies[contact.B];
        ref var p0 = ref contact.Point0; ref var p1 = ref contact.Point1;
        var ra0 = p0.Point - a.Position; var rb0 = p0.Point - b.Position;
        var ra1 = p1.Point - a.Position; var rb1 = p1.Point - b.Position;
        var n = contact.Normal;
        var rnA0 = Cross(ra0, n); var rnB0 = Cross(rb0, n);
        var rnA1 = Cross(ra1, n); var rnB1 = Cross(rb1, n);
        var inverseMass = a.InverseMass + b.InverseMass;
        var k11 = inverseMass + a.InverseInertia * rnA0 * rnA0 + b.InverseInertia * rnB0 * rnB0;
        var k22 = inverseMass + a.InverseInertia * rnA1 * rnA1 + b.InverseInertia * rnB1 * rnB1;
        var k12 = inverseMass + a.InverseInertia * rnA0 * rnA1 + b.InverseInertia * rnB0 * rnB1;
        var determinant = k11 * k22 - k12 * k12;
        if (k11 <= 1e-8f || k22 <= 1e-8f || determinant <= 1e-8f)
        {
            SolvePointNormal(ref contact, ref p0);
            SolvePointNormal(ref contact, ref p1);
            return;
        }

        var rv0 = VelocityAtPoint(in b, rb0) - VelocityAtPoint(in a, ra0);
        var rv1 = VelocityAtPoint(in b, rb1) - VelocityAtPoint(in a, ra1);
        var vn0 = Vector2.Dot(rv0, n);
        var vn1 = Vector2.Dot(rv1, n);
        var bias0 = vn0 < -1f ? -contact.Restitution * vn0 : 0f;
        var bias1 = vn1 < -1f ? -contact.Restitution * vn1 : 0f;
        var old0 = p0.NormalImpulse;
        var old1 = p1.NormalImpulse;
        var b0 = vn0 - bias0 - (k11 * old0 + k12 * old1);
        var b1 = vn1 - bias1 - (k12 * old0 + k22 * old1);

        var x0 = (-k22 * b0 + k12 * b1) / determinant;
        var x1 = (k12 * b0 - k11 * b1) / determinant;
        if (x0 < 0f || x1 < 0f)
        {
            x0 = 0f;
            x1 = -b1 / k22;
            if (x1 < 0f || k12 * x1 + b0 < 0f)
            {
                x1 = 0f;
                x0 = -b0 / k11;
                if (x0 < 0f || k12 * x0 + b1 < 0f)
                {
                    x0 = 0f;
                    x1 = 0f;
                    if (b0 < 0f || b1 < 0f)
                    {
                        SolvePointNormal(ref contact, ref p0);
                        SolvePointNormal(ref contact, ref p1);
                        return;
                    }
                }
            }
        }

        var delta0 = x0 - old0;
        var delta1 = x1 - old1;
        p0.NormalImpulse = x0;
        p1.NormalImpulse = x1;
        var impulse0 = n * delta0;
        var impulse1 = n * delta1;
        ApplyImpulse(ref a, -impulse0, ra0); ApplyImpulse(ref b, impulse0, rb0);
        ApplyImpulse(ref a, -impulse1, ra1); ApplyImpulse(ref b, impulse1, rb1);
    }

    private void SolvePointFriction(ref ContactConstraint contact, ref ContactPointConstraint point)
    {
        ref var a = ref _bodies[contact.A]; ref var b = ref _bodies[contact.B];
        var ra = point.Point - a.Position; var rb = point.Point - b.Position;
        var tangent = new Vector2(-contact.Normal.Y, contact.Normal.X);
        var relativeVelocity = VelocityAtPoint(in b, rb) - VelocityAtPoint(in a, ra);
        var denominator = EffectiveMass(in a, in b, ra, rb, tangent);
        if (denominator <= 1e-8f) return;
        var lambda = -Vector2.Dot(relativeVelocity, tangent) / denominator;
        var maximum = contact.Friction * point.NormalImpulse;
        var previous = point.TangentImpulse;
        point.TangentImpulse = Math.Clamp(previous + lambda, -maximum, maximum);
        lambda = point.TangentImpulse - previous;
        var impulse = tangent * lambda;
        ApplyImpulse(ref a, -impulse, ra); ApplyImpulse(ref b, impulse, rb);
    }

    private void SolvePosition(ref ContactConstraint contact)
    {
        if (contact.Trigger) return;
        SolvePositionPoint(ref contact, ref contact.Point0);
        if (contact.PointCount > 1) SolvePositionPoint(ref contact, ref contact.Point1);
    }

    private void SolvePositionPoint(ref ContactConstraint contact, ref ContactPointConstraint point)
    {
        ref var a = ref _bodies[contact.A]; ref var b = ref _bodies[contact.B];
        var remaining = MathF.Max(point.Penetration - _options.LinearSlop, 0f);
        if (remaining <= 0f) return;
        var ra = point.Point - a.Position; var rb = point.Point - b.Position;
        var denominator = EffectiveMass(in a, in b, ra, rb, contact.Normal);
        if (denominator <= 1e-8f) return;
        var magnitude = remaining / denominator * _options.PositionCorrectionFactor;
        var impulse = contact.Normal * magnitude;
        ApplyPositionImpulse(ref a, -impulse, ra);
        ApplyPositionImpulse(ref b, impulse, rb);
        point.Penetration = MathF.Max(0f, point.Penetration - magnitude * denominator);
    }

    private static void ApplyPositionImpulse(ref BodySlot body, Vector2 impulse, Vector2 r)
    {
        if (body.Type != PhysicsBodyType2D.Dynamic) return;
        body.Position += impulse * body.InverseMass;
        if (!body.FixedRotation) body.Rotation += Cross(r, impulse) * body.InverseInertia;
    }

    private void StoreManifoldImpulses()
    {
        for (var index = 0; index < _contactCount; index++)
        {
            ref var contact = ref _contacts[index];
            if (!contact.Trigger)
            {
                _manifoldCache[contact.PairKey] = new ManifoldCache(
                    contact.Normal,
                    contact.PointCount,
                    new ManifoldPointCache(contact.Point0.Point, contact.Point0.FeatureId, contact.Point0.NormalImpulse, contact.Point0.TangentImpulse),
                    contact.PointCount > 1
                        ? new ManifoldPointCache(contact.Point1.Point, contact.Point1.FeatureId, contact.Point1.NormalImpulse, contact.Point1.TangentImpulse)
                        : default);
            }
            _lastContacts[contact.PairKey] = ToPublic(in contact);
        }

        _pairRemovalScratch.Clear();
        foreach (var pair in _manifoldCache.Keys) if (!_pairManager.IsTouching(pair)) _pairRemovalScratch.Add(pair);
        for (var index = 0; index < _pairRemovalScratch.Count; index++) _manifoldCache.Remove(_pairRemovalScratch[index]);
    }

    private void WarmStartJoints()
    {
        if (!_options.WarmStarting) return;
        for (var i = 0; i < _nextJoint; i++)
        {
            ref var joint = ref _joints[i];
            if (joint.State != SlotState.Active) continue;
            ref var a = ref _bodies[joint.A]; ref var b = ref _bodies[joint.B];
            var ra = Rotate(joint.LocalAnchorA, a.Rotation); var rb = Rotate(joint.LocalAnchorB, b.Rotation);
            if (joint.Type == PhysicsJointType2D.Distance)
            {
                var pa = a.Position + ra; var pb = b.Position + rb;
                var n = NormalizeOr(pb - pa, Vector2.UnitX);
                var impulse = n * joint.AccumulatedScalarImpulse;
                ApplyImpulse(ref a, -impulse, ra); ApplyImpulse(ref b, impulse, rb);
            }
            else
            {
                ApplyImpulse(ref a, -joint.AccumulatedVectorImpulse, ra); ApplyImpulse(ref b, joint.AccumulatedVectorImpulse, rb);
                if (joint.Type == PhysicsJointType2D.Weld)
                {
                    if (a.Type == PhysicsBodyType2D.Dynamic && !a.FixedRotation) a.AngularVelocity -= joint.AccumulatedAngularImpulse * a.InverseInertia;
                    if (b.Type == PhysicsBodyType2D.Dynamic && !b.FixedRotation) b.AngularVelocity += joint.AccumulatedAngularImpulse * b.InverseInertia;
                }
            }
        }
    }

    private void SolveJointVelocity(ref JointSlot joint, float dt)
    {
        ref var a = ref _bodies[joint.A]; ref var b = ref _bodies[joint.B];
        var ra = Rotate(joint.LocalAnchorA, a.Rotation); var rb = Rotate(joint.LocalAnchorB, b.Rotation);
        var pa = a.Position + ra; var pb = b.Position + rb;
        if (joint.Type == PhysicsJointType2D.Distance)
        {
            var delta = pb - pa; var length = delta.Length(); var n = length > 1e-7f ? delta / length : Vector2.UnitX;
            var target = Math.Clamp(joint.ReferenceValue, joint.MinimumValue, joint.MaximumValue);
            if (length < joint.MinimumValue) target = joint.MinimumValue;
            else if (length > joint.MaximumValue) target = joint.MaximumValue;
            var error = length - target;
            var relative = Vector2.Dot(VelocityAtPoint(in b, rb) - VelocityAtPoint(in a, ra), n);
            var denominator = EffectiveMass(in a, in b, ra, rb, n);
            if (denominator <= 1e-8f) return;
            var bias = 0f;
            var gamma = 0f;
            if (joint.FrequencyHz > 0f)
            {
                var omega = 2f * MathF.PI * joint.FrequencyHz;
                var stiffness = omega * omega;
                var damping = 2f * joint.DampingRatio * omega;
                gamma = dt * (damping + dt * stiffness);
                gamma = gamma > 0f ? 1f / gamma : 0f;
                bias = error * dt * stiffness * gamma;
            }
            else bias = error * 0.2f / MathF.Max(dt, 1e-5f);
            var lambda = -(relative + bias + gamma * joint.AccumulatedScalarImpulse) / (denominator + gamma);
            joint.AccumulatedScalarImpulse += lambda;
            var impulse = n * lambda;
            ApplyImpulse(ref a, -impulse, ra); ApplyImpulse(ref b, impulse, rb);
            return;
        }

        var errorVelocity = VelocityAtPoint(in b, rb) - VelocityAtPoint(in a, ra);
        var inverseMass = a.InverseMass + b.InverseMass;
        if (inverseMass > 1e-8f)
        {
            var impulse = -errorVelocity / inverseMass;
            joint.AccumulatedVectorImpulse += impulse;
            ApplyImpulse(ref a, -impulse, ra); ApplyImpulse(ref b, impulse, rb);
        }
        if (joint.Type == PhysicsJointType2D.Weld)
        {
            var angularDenominator = a.InverseInertia + b.InverseInertia;
            if (angularDenominator > 1e-8f)
            {
                var angularError = (b.AngularVelocity - a.AngularVelocity) + ((b.Rotation - a.Rotation) - joint.ReferenceValue) * 0.2f / MathF.Max(dt, 1e-5f);
                var impulse = -angularError / angularDenominator;
                joint.AccumulatedAngularImpulse += impulse;
                if (a.Type == PhysicsBodyType2D.Dynamic && !a.FixedRotation) a.AngularVelocity -= impulse * a.InverseInertia;
                if (b.Type == PhysicsBodyType2D.Dynamic && !b.FixedRotation) b.AngularVelocity += impulse * b.InverseInertia;
            }
        }
    }

    private void SolveJointPosition(ref JointSlot joint)
    {
        ref var a = ref _bodies[joint.A]; ref var b = ref _bodies[joint.B];
        var ra = Rotate(joint.LocalAnchorA, a.Rotation); var rb = Rotate(joint.LocalAnchorB, b.Rotation);
        var pa = a.Position + ra; var pb = b.Position + rb;
        if (joint.Type == PhysicsJointType2D.Distance)
        {
            var delta = pb - pa; var length = delta.Length(); if (length <= 1e-7f) return;
            var target = Math.Clamp(joint.ReferenceValue, joint.MinimumValue, joint.MaximumValue);
            if (length < joint.MinimumValue) target = joint.MinimumValue; else if (length > joint.MaximumValue) target = joint.MaximumValue;
            var error = length - target; if (MathF.Abs(error) <= _options.LinearSlop) return;
            var inverseMass = a.InverseMass + b.InverseMass; if (inverseMass <= 1e-8f) return;
            var correction = delta / length * (error * 0.25f / inverseMass);
            if (a.Type == PhysicsBodyType2D.Dynamic) a.Position += correction * a.InverseMass;
            if (b.Type == PhysicsBodyType2D.Dynamic) b.Position -= correction * b.InverseMass;
            return;
        }
        var anchorError = pb - pa;
        var mass = a.InverseMass + b.InverseMass;
        if (mass > 1e-8f)
        {
            var correction = anchorError * (0.25f / mass);
            if (a.Type == PhysicsBodyType2D.Dynamic) a.Position += correction * a.InverseMass;
            if (b.Type == PhysicsBodyType2D.Dynamic) b.Position -= correction * b.InverseMass;
        }
        if (joint.Type == PhysicsJointType2D.Weld)
        {
            var angularMass = a.InverseInertia + b.InverseInertia;
            if (angularMass > 1e-8f)
            {
                var error = (b.Rotation - a.Rotation) - joint.ReferenceValue;
                var correction = error * 0.2f / angularMass;
                if (a.Type == PhysicsBodyType2D.Dynamic && !a.FixedRotation) a.Rotation += correction * a.InverseInertia;
                if (b.Type == PhysicsBodyType2D.Dynamic && !b.FixedRotation) b.Rotation -= correction * b.InverseInertia;
            }
        }
    }

    private PhysicsFixtureHandle2D CreateFixtureCore(int bodyIndex, PhysicsFixtureDescriptor2D descriptor)
    {
        descriptor.Validate();
        var index = AllocateFixture();
        ref var fixture = ref _fixtures[index];
        fixture.State = SlotState.Active;
        fixture.Generation = NextGeneration(fixture.Generation);
        fixture.BodyIndex = bodyIndex;
        fixture.Shape = descriptor.Shape;
        fixture.Material = descriptor.Material;
        fixture.Layer = descriptor.CollisionLayer;
        fixture.Mask = descriptor.CollisionMask;
        fixture.Sensor = descriptor.IsSensor;
        fixture.Density = descriptor.Density;
        fixture.NextBodyFixture = _bodies[bodyIndex].FirstFixture;
        ComputeFixtureAabb(index);
        fixture.Proxy = _broadPhase.Insert(new RectF2D(fixture.AabbMin.X, fixture.AabbMin.Y, fixture.AabbMax.X - fixture.AabbMin.X, fixture.AabbMax.Y - fixture.AabbMin.Y), index);
        _bodies[bodyIndex].FirstFixture = index;
        _bodies[bodyIndex].FixtureCount++;
        _activeFixtureCount++;
        MarkFixtureMoved(index);
        return HandleFixture(index);
    }

    private void DestroyAllFixtures(int bodyIndex, bool emitEvents)
    {
        var fixture = _bodies[bodyIndex].FirstFixture;
        while (fixture >= 0)
        {
            var next = _fixtures[fixture].NextBodyFixture;
            DestroyFixtureCore(fixture, emitEvents);
            fixture = next;
        }
        _bodies[bodyIndex].FirstFixture = -1;
        _bodies[bodyIndex].FixtureCount = 0;
    }

    private void DestroyFixtureCore(int fixtureIndex, bool emitEvents)
    {
        if (emitEvents) RemoveContactPairsForFixture(fixtureIndex);
        else RemovePairCachesForFixture(fixtureIndex);
        ref var fixture = ref _fixtures[fixtureIndex];
        if (fixture.Proxy.IsValid) _broadPhase.Remove(fixture.Proxy);
        var generation = fixture.Generation;
        fixture = new FixtureSlot { Generation = generation, NextBodyFixture = -1 };
        FreeFixture(fixtureIndex);
        _activeFixtureCount--;
    }

    private void RemoveFixtureFromBody(int bodyIndex, int fixtureIndex)
    {
        var previous = -1;
        for (var current = _bodies[bodyIndex].FirstFixture; current >= 0; current = _fixtures[current].NextBodyFixture)
        {
            if (current != fixtureIndex) { previous = current; continue; }
            if (previous < 0) _bodies[bodyIndex].FirstFixture = _fixtures[current].NextBodyFixture;
            else _fixtures[previous].NextBodyFixture = _fixtures[current].NextBodyFixture;
            _bodies[bodyIndex].FixtureCount--;
            return;
        }
        throw new InvalidOperationException("Fixture is not attached to its owning body.");
    }

    private void ComputeMass(int bodyIndex, float mass)
    {
        ref var body = ref _bodies[bodyIndex];
        if (body.Type != PhysicsBodyType2D.Dynamic)
        {
            body.InverseMass = 0f; body.InverseInertia = 0f; return;
        }
        var weightedArea = 0f; var weightedInertia = 0f;
        for (var fixture = body.FirstFixture; fixture >= 0; fixture = _fixtures[fixture].NextBodyFixture)
        {
            ref var f = ref _fixtures[fixture];
            var area = f.Shape.ComputeArea() * f.Density;
            weightedArea += area;
            weightedInertia += area * f.Shape.ComputeUnitMassInertia();
        }
        if (weightedArea <= 1e-8f) throw new InvalidOperationException("Dynamic body fixtures have no positive mass area.");
        body.InverseMass = 1f / mass;
        var inertia = mass * (weightedInertia / weightedArea);
        body.InverseInertia = !body.FixedRotation && inertia > 1e-8f ? 1f / inertia : 0f;
    }

    private void ComputeFixtureAabb(int fixtureIndex)
    {
        ref var fixture = ref _fixtures[fixtureIndex];
        ref var body = ref _bodies[fixture.BodyIndex];
        PhysicsCollision2D.ComputeAabb(fixture.Shape, body.Position, body.Rotation, out fixture.AabbMin, out fixture.AabbMax);
    }

    private void UpdateBodyProxies(int bodyIndex, Vector2 displacement)
    {
        ref var body = ref _bodies[bodyIndex];
        var rotated = body.Rotation != body.PreviousRotation;
        for (var fixtureIndex = body.FirstFixture; fixtureIndex >= 0; fixtureIndex = _fixtures[fixtureIndex].NextBodyFixture)
        {
            ref var fixture = ref _fixtures[fixtureIndex];
            var previousMin = fixture.AabbMin;
            var previousMax = fixture.AabbMax;
            ComputeFixtureAabb(fixtureIndex);
            var bounds = new RectF2D(fixture.AabbMin.X, fixture.AabbMin.Y, fixture.AabbMax.X - fixture.AabbMin.X, fixture.AabbMax.Y - fixture.AabbMin.Y);
            var reinserted = _broadPhase.Update(fixture.Proxy, bounds, displacement);
            if (reinserted || rotated || previousMin != fixture.AabbMin || previousMax != fixture.AabbMax) MarkFixtureMoved(fixtureIndex);
        }
    }

    private void MarkFixtureMoved(int fixtureIndex)
    {
        EnsureMovedFixtureCapacity(fixtureIndex + 1);
        if (_movedFixtureMarks[fixtureIndex]) return;
        if (_movedFixtureCount == _movedFixtures.Length) Array.Resize(ref _movedFixtures, checked(_movedFixtures.Length * 2));
        _movedFixtureMarks[fixtureIndex] = true;
        _movedFixtures[_movedFixtureCount++] = fixtureIndex;
    }

    private void MarkBodyFixturesMoved(int bodyIndex)
    {
        if ((uint)bodyIndex >= (uint)_nextBody || _bodies[bodyIndex].State != SlotState.Active) return;
        for (var fixture = _bodies[bodyIndex].FirstFixture; fixture >= 0; fixture = _fixtures[fixture].NextBodyFixture) MarkFixtureMoved(fixture);
    }

    private void EnsureMovedFixtureCapacity(int required)
    {
        if (required <= _movedFixtureMarks.Length) return;
        Array.Resize(ref _movedFixtureMarks, RoundCapacity(required));
    }

    private int BeginBodyQuery()
    {
        if (_queryBodyMarks.Length < _nextBody) Array.Resize(ref _queryBodyMarks, RoundCapacity(_nextBody));
        if (_queryBodyStamp == int.MaxValue)
        {
            Array.Clear(_queryBodyMarks);
            _queryBodyStamp = 1;
        }
        else _queryBodyStamp++;
        return _queryBodyStamp;
    }

    private int QueryBroadPhase(RectF2D bounds, int excludeFixture = -1)
    {
        while (true)
        {
            var count = _broadPhase.Query(bounds, _queryScratch, excludeFixture);
            if (count <= _queryScratch.Length) return count;
            Array.Resize(ref _queryScratch, RoundCapacity(count));
        }
    }

    private int RayQueryBroadPhase(Vector2 origin, Vector2 direction, float maximumDistance)
    {
        while (true)
        {
            var count = _broadPhase.RayQuery(origin, direction, maximumDistance, _queryScratch);
            if (count <= _queryScratch.Length) return count;
            Array.Resize(ref _queryScratch, RoundCapacity(count));
        }
    }

    private int UpdateSleepIslands(float dt, out int sleepingDynamicBodies)
    {
        EnsureIslandCapacity(_nextBody);
        Array.Clear(_islandActive, 0, _nextBody);
        Array.Clear(_islandRanks, 0, _nextBody);
        Array.Clear(_islandRootSeen, 0, _nextBody);
        Array.Clear(_islandCanSleep, 0, _nextBody);
        Array.Clear(_islandHasMotion, 0, _nextBody);
        Array.Fill(_islandMinimumSleepTimer, float.PositiveInfinity, 0, _nextBody);

        for (var index = 0; index < _nextBody; index++)
        {
            ref var body = ref _bodies[index];
            if (body.State != SlotState.Active || body.Type != PhysicsBodyType2D.Dynamic) continue;
            _islandActive[index] = true;
            _islandParents[index] = index;
            var linear = _options.SleepLinearThreshold * body.SleepThresholdScale;
            var angular = _options.SleepAngularThreshold * body.SleepThresholdScale;
            var moving = body.Velocity.LengthSquared() > linear * linear || MathF.Abs(body.AngularVelocity) > angular;
            if (!body.AllowSleep || moving)
            {
                body.SleepTimer = 0f;
                body.Awake = true;
            }
            else if (body.Awake)
            {
                body.SleepTimer += dt;
            }
        }

        for (var index = 0; index < _contactCount; index++)
        {
            ref var contact = ref _contacts[index];
            if (contact.Trigger || !_islandActive[contact.A] || !_islandActive[contact.B]) continue;
            UnionIsland(contact.A, contact.B);
        }
        for (var index = 0; index < _nextJoint; index++)
        {
            ref var joint = ref _joints[index];
            if (joint.State != SlotState.Active || !_islandActive[joint.A] || !_islandActive[joint.B]) continue;
            UnionIsland(joint.A, joint.B);
        }

        var islandCount = 0;
        for (var index = 0; index < _nextBody; index++)
        {
            if (!_islandActive[index]) continue;
            var root = FindIsland(index);
            if (!_islandRootSeen[root])
            {
                _islandRootSeen[root] = true;
                _islandCanSleep[root] = true;
                _islandMinimumSleepTimer[root] = float.PositiveInfinity;
                islandCount++;
            }
            ref var body = ref _bodies[index];
            var linear = _options.SleepLinearThreshold * body.SleepThresholdScale;
            var angular = _options.SleepAngularThreshold * body.SleepThresholdScale;
            var moving = body.Velocity.LengthSquared() > linear * linear || MathF.Abs(body.AngularVelocity) > angular;
            if (!body.AllowSleep) _islandCanSleep[root] = false;
            if (moving) _islandHasMotion[root] = true;
            _islandMinimumSleepTimer[root] = MathF.Min(_islandMinimumSleepTimer[root], body.SleepTimer);
        }

        sleepingDynamicBodies = 0;
        for (var index = 0; index < _nextBody; index++)
        {
            if (!_islandActive[index]) continue;
            ref var body = ref _bodies[index];
            var root = FindIsland(index);
            var sleepIsland = _islandCanSleep[root] && !_islandHasMotion[root] && _islandMinimumSleepTimer[root] >= _options.SleepSeconds;
            if (sleepIsland)
            {
                body.Awake = false;
                body.Velocity = Vector2.Zero;
                body.AngularVelocity = 0f;
                sleepingDynamicBodies++;
            }
            else
            {
                body.Awake = true;
            }
        }
        return islandCount;
    }

    private void EnsureIslandCapacity(int required)
    {
        if (required <= _islandParents.Length) return;
        var capacity = RoundCapacity(required);
        Array.Resize(ref _islandParents, capacity);
        Array.Resize(ref _islandRanks, capacity);
        Array.Resize(ref _islandActive, capacity);
        Array.Resize(ref _islandRootSeen, capacity);
        Array.Resize(ref _islandCanSleep, capacity);
        Array.Resize(ref _islandHasMotion, capacity);
        Array.Resize(ref _islandMinimumSleepTimer, capacity);
    }

    private int FindIsland(int index)
    {
        var root = index;
        while (_islandParents[root] != root) root = _islandParents[root];
        while (_islandParents[index] != index)
        {
            var parent = _islandParents[index];
            _islandParents[index] = root;
            index = parent;
        }
        return root;
    }

    private void UnionIsland(int a, int b)
    {
        var rootA = FindIsland(a);
        var rootB = FindIsland(b);
        if (rootA == rootB) return;
        if (_islandRanks[rootA] < _islandRanks[rootB]) (rootA, rootB) = (rootB, rootA);
        _islandParents[rootB] = rootA;
        if (_islandRanks[rootA] == _islandRanks[rootB]) _islandRanks[rootA]++;
    }

    private bool PublishNodeImmediate(ref BodySlot body)
    {
        if (!body.Node.IsValid || !_world.IsAlive(body.Node)) return false;
        var transform = _world.GetTransform(body.Node);
        if (transform.Position == body.Position && transform.Rotation == body.Rotation) return false;
        _world.SetTransform(body.Node, transform with { Position = body.Position, Rotation = body.Rotation });
        return true;
    }

    private void PublishContactEvents()
    {
        _events.Clear();
        var ordered = _pairManager.OrderedKeys;
        for (var index = 0; index < ordered.Length; index++)
        {
            var key = ordered[index];
            if (_pairManager.IsTouching(key))
            {
                if (_lastContacts.TryGetValue(key, out var contact))
                    _events.Add(new PhysicsContactEvent2D(_pairManager.WasTouching(key) ? PhysicsContactPhase2D.Persisted : PhysicsContactPhase2D.Began, contact));
            }
            else if (_pairManager.WasTouching(key))
            {
                if (_lastContacts.TryGetValue(key, out var contact)) _events.Add(new PhysicsContactEvent2D(PhysicsContactPhase2D.Ended, contact));
                _lastContacts.Remove(key);
                _manifoldCache.Remove(key);
            }
        }
        var handler = ContactChanged;
        if (handler is not null) for (var index = 0; index < _events.Count; index++) handler(this, _events[index]);
        for (var index = 0; index < _stalePotentialPairs.Count; index++)
        {
            var key = _stalePotentialPairs[index];
            _pairManager.Remove(key);
            _lastContacts.Remove(key);
            _manifoldCache.Remove(key);
        }
        _stalePotentialPairs.Clear();
    }

    private void RemoveContactPairsForFixture(int fixtureIndex)
    {
        _pairRemovalScratch.Clear();
        var ordered = _pairManager.OrderedKeys;
        for (var index = 0; index < ordered.Length; index++) if (PairContains(ordered[index], fixtureIndex)) _pairRemovalScratch.Add(ordered[index]);
        var handler = ContactChanged;
        for (var index = 0; index < _pairRemovalScratch.Count; index++)
        {
            var key = _pairRemovalScratch[index];
            if (handler is not null && (_pairManager.IsTouching(key) || _pairManager.WasTouching(key)) && _lastContacts.TryGetValue(key, out var contact))
                handler(this, new PhysicsContactEvent2D(PhysicsContactPhase2D.Ended, contact));
            _pairManager.Remove(key);
            _lastContacts.Remove(key);
            _manifoldCache.Remove(key);
        }
    }

    private void RemovePairCachesForFixture(int fixtureIndex)
    {
        _pairRemovalScratch.Clear();
        var ordered = _pairManager.OrderedKeys;
        for (var index = 0; index < ordered.Length; index++) if (PairContains(ordered[index], fixtureIndex)) _pairRemovalScratch.Add(ordered[index]);
        for (var index = 0; index < _pairRemovalScratch.Count; index++)
        {
            var key = _pairRemovalScratch[index];
            _pairManager.Remove(key);
            _manifoldCache.Remove(key);
            _lastContacts.Remove(key);
        }
    }

    private PhysicsContact2D ToPublic(in ContactConstraint contact)
    {
        var point0 = new PhysicsContactPoint2D(contact.Point0.Point, contact.Point0.Penetration, contact.Point0.NormalImpulse, contact.Point0.TangentImpulse) { FeatureId = contact.Point0.FeatureId };
        var point1 = contact.PointCount > 1
            ? new PhysicsContactPoint2D(contact.Point1.Point, contact.Point1.Penetration, contact.Point1.NormalImpulse, contact.Point1.TangentImpulse) { FeatureId = contact.Point1.FeatureId }
            : default;
        var representative = contact.PointCount > 1 ? (contact.Point0.Point + contact.Point1.Point) * 0.5f : contact.Point0.Point;
        var penetration = contact.PointCount > 1 ? MathF.Max(contact.Point0.Penetration, contact.Point1.Penetration) : contact.Point0.Penetration;
        return new PhysicsContact2D(HandleBody(contact.A), HandleBody(contact.B), representative, contact.Normal, penetration, contact.Trigger)
        {
            FixtureA = HandleFixture(contact.FixtureA),
            FixtureB = HandleFixture(contact.FixtureB),
            PointCount = contact.PointCount,
            Point0 = point0,
            Point1 = point1,
        };
    }

    private int CountContactPoints()
    {
        var count = 0;
        for (var index = 0; index < _contactCount; index++) count += _contacts[index].PointCount;
        return count;
    }

    private void DestroyJointsForBody(int bodyIndex)
    {
        for (var i = _nextJoint - 1; i >= 0; i--)
            if (_joints[i].State == SlotState.Active && (_joints[i].A == bodyIndex || _joints[i].B == bodyIndex)) DestroyJointCore(i);
    }

    private void DestroyJointCore(int index)
    {
        ref var joint = ref _joints[index];
        if (!joint.CollideConnected)
        {
            var key = BodyPairKey(joint.A, joint.B);
            var stillBlocked = false;
            for (var i = 0; i < _nextJoint; i++)
            {
                if (i == index || _joints[i].State != SlotState.Active || _joints[i].CollideConnected) continue;
                if (BodyPairKey(_joints[i].A, _joints[i].B) == key) { stillBlocked = true; break; }
            }
            if (!stillBlocked)
            {
                _noCollideBodyPairs.Remove(key);
                MarkBodyFixturesMoved(joint.A);
                MarkBodyFixturesMoved(joint.B);
            }
        }
        var generation = joint.Generation;
        joint = new JointSlot { Generation = generation };
        FreeJoint(index);
        _activeJointCount--;
    }

    private void PublishStatistics(in PhysicsStepStatistics2D value)
    {
        var sequence = Interlocked.Increment(ref _statisticsSequence);
        Volatile.Write(ref _statisticsActiveBodies, value.ActiveBodies);
        Volatile.Write(ref _statisticsAwakeDynamicBodies, value.AwakeDynamicBodies);
        Volatile.Write(ref _statisticsBroadPhasePairs, value.BroadPhasePairs);
        Volatile.Write(ref _statisticsContacts, value.Contacts);
        Volatile.Write(ref _statisticsSolverIterations, value.SolverIterations);
        Volatile.Write(ref _statisticsPublishedNodeTransforms, value.PublishedNodeTransforms);
        Volatile.Write(ref _statisticsBroadPhaseProxies, value.BroadPhaseProxies);
        Volatile.Write(ref _statisticsWarmStartedContacts, value.WarmStartedContacts);
        Volatile.Write(ref _statisticsJointConstraints, value.JointConstraints);
        Volatile.Write(ref _statisticsToiEvents, value.ToiEvents);
        Volatile.Write(ref _statisticsContactPoints, value.ContactPoints);
        Volatile.Write(ref _statisticsIslandCount, value.IslandCount);
        Volatile.Write(ref _statisticsSleepingDynamicBodies, value.SleepingDynamicBodies);
        Volatile.Write(ref _statisticsPairTopologyRevision, value.PairTopologyRevision);
        Volatile.Write(ref _statisticsStepMillisecondsBits, BitConverter.DoubleToInt64Bits(value.StepMilliseconds));
        Volatile.Write(ref _statisticsSequence, unchecked(sequence + 1));
    }

    private PhysicsStepStatistics2D CaptureStatistics()
    {
        while (true)
        {
            var before = Volatile.Read(ref _statisticsSequence);
            if ((before & 1) != 0) { Thread.SpinWait(1); continue; }
            var value = new PhysicsStepStatistics2D(
                Volatile.Read(ref _statisticsActiveBodies), Volatile.Read(ref _statisticsAwakeDynamicBodies),
                Volatile.Read(ref _statisticsBroadPhasePairs), Volatile.Read(ref _statisticsContacts),
                Volatile.Read(ref _statisticsSolverIterations), Volatile.Read(ref _statisticsPublishedNodeTransforms),
                BitConverter.Int64BitsToDouble(Volatile.Read(ref _statisticsStepMillisecondsBits)))
            {
                BroadPhaseProxies = Volatile.Read(ref _statisticsBroadPhaseProxies),
                WarmStartedContacts = Volatile.Read(ref _statisticsWarmStartedContacts),
                JointConstraints = Volatile.Read(ref _statisticsJointConstraints),
                ToiEvents = Volatile.Read(ref _statisticsToiEvents),
                ContactPoints = Volatile.Read(ref _statisticsContactPoints),
                IslandCount = Volatile.Read(ref _statisticsIslandCount),
                SleepingDynamicBodies = Volatile.Read(ref _statisticsSleepingDynamicBodies),
                PairTopologyRevision = Volatile.Read(ref _statisticsPairTopologyRevision)
            };
            var after = Volatile.Read(ref _statisticsSequence);
            if (before == after && (after & 1) == 0) return value;
        }
    }

    private static bool FiltersAllow(in FixtureSlot a, in FixtureSlot b) => (a.Mask & b.Layer) != 0u && (b.Mask & a.Layer) != 0u;
    private static Vector2 VelocityAtPoint(in BodySlot body, Vector2 r) => body.Velocity + Cross(body.AngularVelocity, r);
    private static float EffectiveMass(in BodySlot a, in BodySlot b, Vector2 ra, Vector2 rb, Vector2 direction)
    {
        var raCross = Cross(ra, direction); var rbCross = Cross(rb, direction);
        return a.InverseMass + b.InverseMass + raCross * raCross * a.InverseInertia + rbCross * rbCross * b.InverseInertia;
    }
    private static void ApplyImpulse(ref BodySlot body, Vector2 impulse, Vector2 r)
    {
        if (body.Type != PhysicsBodyType2D.Dynamic) return;
        body.Velocity += impulse * body.InverseMass;
        if (!body.FixedRotation) body.AngularVelocity += Cross(r, impulse) * body.InverseInertia;
        Wake(ref body);
    }
    private static void Wake(ref BodySlot body) { if (body.Type == PhysicsBodyType2D.Static) return; body.Awake = true; body.SleepTimer = 0f; }
    private void WakeAll() { for (var i = 0; i < _nextBody; i++) if (_bodies[i].State == SlotState.Active && _bodies[i].Type == PhysicsBodyType2D.Dynamic) Wake(ref _bodies[i]); }

    private int AllocateBody()
    {
        if (_freeBodyCount > 0) return _freeBodies[--_freeBodyCount];
        if (_nextBody == _bodies.Length)
        {
            var next = checked(_bodies.Length * 2);
            Array.Resize(ref _bodies, next); Array.Resize(ref _freeBodies, next);
            EnsureWorldUpdateCapacity(next);
        }
        return _nextBody++;
    }
    private int AllocateFixture()
    {
        if (_freeFixtureCount > 0) return _freeFixtures[--_freeFixtureCount];
        if (_nextFixture == _fixtures.Length)
        {
            var next = checked(_fixtures.Length * 2);
            Array.Resize(ref _fixtures, next); Array.Resize(ref _freeFixtures, next); Array.Resize(ref _movedFixtureMarks, next);
        }
        return _nextFixture++;
    }
    private int AllocateJoint()
    {
        if (_freeJointCount > 0) return _freeJoints[--_freeJointCount];
        if (_nextJoint == _joints.Length)
        {
            var next = checked(_joints.Length * 2);
            Array.Resize(ref _joints, next); Array.Resize(ref _freeJoints, next);
        }
        return _nextJoint++;
    }
    private void FreeBody(int index) { if (_freeBodyCount == _freeBodies.Length) Array.Resize(ref _freeBodies, checked(_freeBodies.Length * 2)); _freeBodies[_freeBodyCount++] = index; }
    private void FreeFixture(int index) { if (_freeFixtureCount == _freeFixtures.Length) Array.Resize(ref _freeFixtures, checked(_freeFixtures.Length * 2)); _freeFixtures[_freeFixtureCount++] = index; }
    private void FreeJoint(int index) { if (_freeJointCount == _freeJoints.Length) Array.Resize(ref _freeJoints, checked(_freeJoints.Length * 2)); _freeJoints[_freeJointCount++] = index; }

    private void EnsureContactCapacity(int count) { if (count > _contacts.Length) Array.Resize(ref _contacts, Math.Max(count, checked(_contacts.Length * 2))); }
    private void EnsurePairCapacity(int count) { if (count > _pairScratch.Length) Array.Resize(ref _pairScratch, Math.Max(count, checked(_pairScratch.Length * 2))); }
    private void EnsureWorldUpdateCapacity(int count) { if (count > _worldUpdateScratch.Length) Array.Resize(ref _worldUpdateScratch, RoundCapacity(count)); }

    private PhysicsBodyHandle2D HandleBody(int index) => new(WorldId, index, _bodies[index].Generation);
    private PhysicsFixtureHandle2D HandleFixture(int index) => new(WorldId, index, _fixtures[index].Generation);
    private PhysicsJointHandle2D HandleJoint(int index) => new(WorldId, index, _joints[index].Generation);
    private bool TryResolveBody(PhysicsBodyHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.WorldId == WorldId && (uint)index < (uint)_nextBody && _bodies[index].State == SlotState.Active && _bodies[index].Generation == handle.Generation;
    }
    private bool TryResolveFixture(PhysicsFixtureHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.WorldId == WorldId && (uint)index < (uint)_nextFixture && _fixtures[index].State == SlotState.Active && _fixtures[index].Generation == handle.Generation;
    }
    private bool TryResolveJoint(PhysicsJointHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.WorldId == WorldId && (uint)index < (uint)_nextJoint && _joints[index].State == SlotState.Active && _joints[index].Generation == handle.Generation;
    }
    private int RequireBody(PhysicsBodyHandle2D handle) => TryResolveBody(handle, out var index) ? index : throw new InvalidOperationException($"Physics body {handle} is not alive.");
    private int RequireFixture(PhysicsFixtureHandle2D handle) => TryResolveFixture(handle, out var index) ? index : throw new InvalidOperationException($"Physics fixture {handle} is not alive.");
    private int RequireJoint(PhysicsJointHandle2D handle) => TryResolveJoint(handle, out var index) ? index : throw new InvalidOperationException($"Physics joint {handle} is not alive.");

    private static uint NextGeneration(uint generation) => generation == uint.MaxValue ? 1u : generation + 1u;
    private static int RoundCapacity(int required) { var value = 16; while (value < required) value = checked(value * 2); return value; }
    private void EnsureOwner()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var current = Environment.CurrentManagedThreadId;
        if (_ownerThreadId != current) throw new InvalidOperationException($"PhysicsWorld2D is owned by thread {_ownerThreadId}; thread {current} cannot mutate it.");
    }

    private static ulong FixturePairKey(int a, int b) { var min = (uint)Math.Min(a, b); var max = (uint)Math.Max(a, b); return ((ulong)min << 32) | max; }
    private static ulong BodyPairKey(int a, int b) { var min = (uint)Math.Min(a, b); var max = (uint)Math.Max(a, b); return ((ulong)min << 32) | max; }
    private static void DecodePairKey(ulong key, out int a, out int b) { a = unchecked((int)(uint)(key >> 32)); b = unchecked((int)(uint)key); }
    private static bool PairContains(ulong key, int slot) => unchecked((int)(uint)(key >> 32)) == slot || unchecked((int)(uint)key) == slot;
    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    private static Vector2 Cross(float scalar, Vector2 value) => new(-scalar * value.Y, scalar * value.X);
    private static Vector2 Rotate(Vector2 value, float radians) { var c = MathF.Cos(radians); var s = MathF.Sin(radians); return new Vector2(value.X * c - value.Y * s, value.X * s + value.Y * c); }
    private static Vector2 NormalizeOr(Vector2 value, Vector2 fallback) { var ls = value.LengthSquared(); return ls > 1e-12f ? value / MathF.Sqrt(ls) : fallback; }
    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
    private static RectF2D Union(RectF2D a, RectF2D b)
    {
        var x = MathF.Min(a.Left, b.Left); var y = MathF.Min(a.Top, b.Top); var right = MathF.Max(a.Right, b.Right); var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new RectF2D(x, y, right - x, bottom - y);
    }
}
