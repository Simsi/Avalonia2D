using System.Numerics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Physics.Dynamics;

public enum PhysicsBodyType2D : byte
{
    Static = 1,
    Kinematic = 2,
    Dynamic = 3
}

public enum ColliderShapeKind2D : byte
{
    Circle = 1,
    Box = 2,
    Capsule = 3,
    Polygon = 4,
    Segment = 5,
    Edge = 6,
    Chain = 7
}

public readonly record struct PhysicsBodyHandle2D(uint WorldId, int Index, uint Generation)
{
    public static PhysicsBodyHandle2D Invalid => default;
    public bool IsValid => WorldId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"body:{WorldId}/{Index}@{Generation}" : "body:invalid";
}

public readonly record struct PhysicsFixtureHandle2D(uint WorldId, int Index, uint Generation)
{
    public static PhysicsFixtureHandle2D Invalid => default;
    public bool IsValid => WorldId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"fixture:{WorldId}/{Index}@{Generation}" : "fixture:invalid";
}

public readonly record struct PhysicsJointHandle2D(uint WorldId, int Index, uint Generation)
{
    public static PhysicsJointHandle2D Invalid => default;
    public bool IsValid => WorldId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"joint:{WorldId}/{Index}@{Generation}" : "joint:invalid";
}

/// <summary>
/// Immutable local-space collider geometry. Polygon inputs are copied once and validated as convex;
/// chain inputs are copied once and may be open or closed. Collision rasterization is never involved.
/// </summary>
public readonly record struct ColliderShape2D
{
    private const int MaximumPolygonVertices = 32;
    private const int MaximumChainVertices = 65_536;

    private ColliderShape2D(
        ColliderShapeKind2D kind,
        Vector2 halfExtents,
        float radius,
        Vector2 pointA,
        Vector2 pointB,
        ReadOnlyMemory<Vector2> vertices,
        bool loop,
        bool oneSided)
    {
        Kind = kind;
        HalfExtents = halfExtents;
        Radius = radius;
        PointA = pointA;
        PointB = pointB;
        Vertices = vertices;
        Loop = loop;
        OneSided = oneSided;
    }

    public ColliderShapeKind2D Kind { get; }
    public Vector2 HalfExtents { get; }
    public float Radius { get; }
    public Vector2 PointA { get; }
    public Vector2 PointB { get; }
    public ReadOnlyMemory<Vector2> Vertices { get; }
    public bool Loop { get; }
    public bool OneSided { get; }

    public static ColliderShape2D Circle(float radius)
    {
        ValidatePositive(radius, nameof(radius));
        return new ColliderShape2D(ColliderShapeKind2D.Circle, Vector2.Zero, radius, default, default, default, false, false);
    }

    public static ColliderShape2D Box(Vector2 size)
    {
        if (!IsFinite(size) || size.X <= 0f || size.Y <= 0f) throw new ArgumentOutOfRangeException(nameof(size));
        return new ColliderShape2D(ColliderShapeKind2D.Box, size * 0.5f, 0f, default, default, default, false, false);
    }

    /// <summary>Creates a capsule around local-space segment [pointA, pointB].</summary>
    public static ColliderShape2D Capsule(Vector2 pointA, Vector2 pointB, float radius)
    {
        if (!IsFinite(pointA) || !IsFinite(pointB) || Vector2.DistanceSquared(pointA, pointB) <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(pointB), "Capsule axis must be finite and non-degenerate.");
        ValidatePositive(radius, nameof(radius));
        return new ColliderShape2D(ColliderShapeKind2D.Capsule, Vector2.Zero, radius, pointA, pointB, default, false, false);
    }

    public static ColliderShape2D Capsule(float halfHeight, float radius)
    {
        ValidatePositive(halfHeight, nameof(halfHeight));
        ValidatePositive(radius, nameof(radius));
        return Capsule(new Vector2(0f, -halfHeight), new Vector2(0f, halfHeight), radius);
    }

    public static ColliderShape2D Segment(Vector2 pointA, Vector2 pointB, float radius = 0f)
        => SegmentCore(ColliderShapeKind2D.Segment, pointA, pointB, radius, oneSided: false);

    public static ColliderShape2D Edge(Vector2 pointA, Vector2 pointB, bool oneSided = false, float radius = 0f)
        => SegmentCore(ColliderShapeKind2D.Edge, pointA, pointB, radius, oneSided);

    public static ColliderShape2D Polygon(ReadOnlySpan<Vector2> vertices)
    {
        if (vertices.Length is < 3 or > MaximumPolygonVertices)
            throw new ArgumentOutOfRangeException(nameof(vertices), $"Convex polygons require 3..{MaximumPolygonVertices} vertices.");
        var copy = vertices.ToArray();
        ValidateConvexPolygon(copy);
        return new ColliderShape2D(ColliderShapeKind2D.Polygon, Vector2.Zero, 0f, default, default, copy, false, false);
    }

    public static ColliderShape2D Polygon(IEnumerable<Vector2> vertices)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        return Polygon(vertices.ToArray().AsSpan());
    }

    public static ColliderShape2D Chain(ReadOnlySpan<Vector2> vertices, bool loop = false, float radius = 0f, bool oneSided = false)
    {
        var minimum = loop ? 3 : 2;
        if (vertices.Length < minimum || vertices.Length > MaximumChainVertices)
            throw new ArgumentOutOfRangeException(nameof(vertices), $"Chains require {minimum}..{MaximumChainVertices} vertices.");
        ValidateNonNegative(radius, nameof(radius));
        var copy = vertices.ToArray();
        for (var i = 0; i < copy.Length; i++)
        {
            if (!IsFinite(copy[i])) throw new ArgumentOutOfRangeException(nameof(vertices), "Chain vertices must be finite.");
            if (i > 0 && Vector2.DistanceSquared(copy[i - 1], copy[i]) <= 1e-12f)
                throw new ArgumentException("Adjacent chain vertices must not be identical.", nameof(vertices));
        }
        if (loop && Vector2.DistanceSquared(copy[^1], copy[0]) <= 1e-12f)
            throw new ArgumentException("Closed-chain terminal and first vertices must not be identical; closure is implicit.", nameof(vertices));
        return new ColliderShape2D(ColliderShapeKind2D.Chain, Vector2.Zero, radius, default, default, copy, loop, oneSided);
    }

    public static ColliderShape2D Chain(IEnumerable<Vector2> vertices, bool loop = false, float radius = 0f, bool oneSided = false)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        return Chain(vertices.ToArray().AsSpan(), loop, radius, oneSided);
    }

    public void Validate()
    {
        if (!Enum.IsDefined(Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        switch (Kind)
        {
            case ColliderShapeKind2D.Circle:
                ValidatePositive(Radius, nameof(Radius));
                break;
            case ColliderShapeKind2D.Box:
                if (!IsFinite(HalfExtents) || HalfExtents.X <= 0f || HalfExtents.Y <= 0f) throw new ArgumentOutOfRangeException(nameof(HalfExtents));
                break;
            case ColliderShapeKind2D.Capsule:
                ValidateSegment(PointA, PointB);
                ValidatePositive(Radius, nameof(Radius));
                break;
            case ColliderShapeKind2D.Segment:
            case ColliderShapeKind2D.Edge:
                ValidateSegment(PointA, PointB);
                ValidateNonNegative(Radius, nameof(Radius));
                break;
            case ColliderShapeKind2D.Polygon:
                ValidateConvexPolygon(Vertices.Span);
                break;
            case ColliderShapeKind2D.Chain:
                if (Vertices.Length < (Loop ? 3 : 2)) throw new ArgumentOutOfRangeException(nameof(Vertices));
                ValidateNonNegative(Radius, nameof(Radius));
                var chain = Vertices.Span;
                for (var i = 0; i < chain.Length; i++)
                {
                    if (!IsFinite(chain[i])) throw new ArgumentOutOfRangeException(nameof(Vertices));
                    if (i > 0 && Vector2.DistanceSquared(chain[i - 1], chain[i]) <= 1e-12f) throw new ArgumentException("Degenerate chain segment.", nameof(Vertices));
                }
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Kind));
        }
    }

    internal float ComputeArea()
    {
        return Kind switch
        {
            ColliderShapeKind2D.Circle => MathF.PI * Radius * Radius,
            ColliderShapeKind2D.Box => HalfExtents.X * HalfExtents.Y * 4f,
            ColliderShapeKind2D.Capsule => MathF.PI * Radius * Radius + 2f * Radius * Vector2.Distance(PointA, PointB),
            ColliderShapeKind2D.Polygon => MathF.Abs(PolygonSignedArea(Vertices.Span)),
            _ => 0f
        };
    }

    internal float ComputeUnitMassInertia()
    {
        return Kind switch
        {
            ColliderShapeKind2D.Circle => 0.5f * Radius * Radius,
            ColliderShapeKind2D.Box => ((HalfExtents.X * 2f) * (HalfExtents.X * 2f) + (HalfExtents.Y * 2f) * (HalfExtents.Y * 2f)) / 12f,
            ColliderShapeKind2D.Capsule => CapsuleUnitMassInertia(),
            ColliderShapeKind2D.Polygon => PolygonUnitMassInertia(Vertices.Span),
            _ => 0f
        };
    }

    internal void ComputeLocalBounds(out Vector2 min, out Vector2 max)
    {
        switch (Kind)
        {
            case ColliderShapeKind2D.Circle:
                min = new Vector2(-Radius); max = new Vector2(Radius); return;
            case ColliderShapeKind2D.Box:
                min = -HalfExtents; max = HalfExtents; return;
            case ColliderShapeKind2D.Capsule:
            case ColliderShapeKind2D.Segment:
            case ColliderShapeKind2D.Edge:
                var r = new Vector2(Radius);
                min = Vector2.Min(PointA, PointB) - r; max = Vector2.Max(PointA, PointB) + r; return;
            case ColliderShapeKind2D.Polygon:
            case ColliderShapeKind2D.Chain:
                var vertices = Vertices.Span;
                min = max = vertices[0];
                for (var i = 1; i < vertices.Length; i++) { min = Vector2.Min(min, vertices[i]); max = Vector2.Max(max, vertices[i]); }
                if (Radius > 0f) { var e = new Vector2(Radius); min -= e; max += e; }
                return;
            default:
                throw new InvalidOperationException("Collider shape is invalid.");
        }
    }

    private float CapsuleUnitMassInertia()
    {
        var length = Vector2.Distance(PointA, PointB);
        var width = Radius * 2f;
        var totalArea = ComputeArea();
        if (totalArea <= 1e-12f) return 0f;
        // Stable approximation: equivalent rectangle + disk, sufficient for solver inertia while collision remains exact.
        var rectangleArea = length * width;
        var diskArea = MathF.PI * Radius * Radius;
        var rectangleI = (length * length + width * width) / 12f;
        var diskI = 0.5f * Radius * Radius + length * length * 0.25f;
        var centered = (rectangleArea * rectangleI + diskArea * diskI) / totalArea;
        // Capsule geometry may be authored away from the body's local origin. The solver inertia is
        // about that body origin, so include the parallel-axis contribution of the capsule centroid.
        var centroid = (PointA + PointB) * 0.5f;
        return centered + centroid.LengthSquared();
    }

    private static float PolygonUnitMassInertia(ReadOnlySpan<Vector2> vertices)
    {
        double area2 = 0d;
        double numerator = 0d;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % vertices.Length];
            var cross = (double)a.X * b.Y - (double)a.Y * b.X;
            area2 += cross;
            numerator += cross * ((double)a.X * a.X + (double)a.X * b.X + (double)b.X * b.X + (double)a.Y * a.Y + (double)a.Y * b.Y + (double)b.Y * b.Y);
        }
        if (Math.Abs(area2) <= 1e-12) return 0f;
        var inertia = numerator / (6d * area2);
        return (float)Math.Abs(inertia);
    }

    private static ColliderShape2D SegmentCore(ColliderShapeKind2D kind, Vector2 pointA, Vector2 pointB, float radius, bool oneSided)
    {
        ValidateSegment(pointA, pointB);
        ValidateNonNegative(radius, nameof(radius));
        return new ColliderShape2D(kind, Vector2.Zero, radius, pointA, pointB, default, false, oneSided);
    }

    internal static ColliderShape2D SegmentUnchecked(Vector2 pointA, Vector2 pointB, float radius, bool oneSided)
        => new(ColliderShapeKind2D.Edge, Vector2.Zero, radius, pointA, pointB, default, false, oneSided);

    private static void ValidateSegment(Vector2 a, Vector2 b)
    {
        if (!IsFinite(a) || !IsFinite(b) || Vector2.DistanceSquared(a, b) <= 1e-12f)
            throw new ArgumentOutOfRangeException(nameof(b), "Segment endpoints must be finite and non-degenerate.");
    }

    private static void ValidateConvexPolygon(ReadOnlySpan<Vector2> vertices)
    {
        if (vertices.Length is < 3 or > MaximumPolygonVertices) throw new ArgumentOutOfRangeException(nameof(vertices));
        float sign = 0f;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % vertices.Length]; var c = vertices[(i + 2) % vertices.Length];
            if (!IsFinite(a)) throw new ArgumentOutOfRangeException(nameof(vertices), "Polygon vertices must be finite.");
            var edgeA = b - a; var edgeB = c - b;
            if (edgeA.LengthSquared() <= 1e-12f) throw new ArgumentException("Polygon contains a degenerate edge.", nameof(vertices));
            var cross = edgeA.X * edgeB.Y - edgeA.Y * edgeB.X;
            if (MathF.Abs(cross) <= 1e-7f) continue;
            var current = MathF.Sign(cross);
            if (sign == 0f) sign = current;
            else if (current != sign) throw new ArgumentException("Polygon must be convex and consistently wound.", nameof(vertices));
        }
        if (sign == 0f || MathF.Abs(PolygonSignedArea(vertices)) <= 1e-8f)
            throw new ArgumentException("Polygon area must be non-zero.", nameof(vertices));
    }

    private static float PolygonSignedArea(ReadOnlySpan<Vector2> vertices)
    {
        double sum = 0d;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % vertices.Length];
            sum += (double)a.X * b.Y - (double)a.Y * b.X;
        }
        return (float)(sum * 0.5d);
    }

    private static void ValidatePositive(float value, string parameter)
    {
        if (!float.IsFinite(value) || value <= 0f) throw new ArgumentOutOfRangeException(parameter);
    }

    private static void ValidateNonNegative(float value, string parameter)
    {
        if (!float.IsFinite(value) || value < 0f) throw new ArgumentOutOfRangeException(parameter);
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public readonly record struct PhysicsMaterial2D(float Friction, float Restitution)
{
    public static PhysicsMaterial2D Default => new(0.55f, 0.05f);

    public void Validate()
    {
        if (!float.IsFinite(Friction) || Friction < 0f || Friction > 4f) throw new ArgumentOutOfRangeException(nameof(Friction));
        if (!float.IsFinite(Restitution) || Restitution < 0f || Restitution > 1f) throw new ArgumentOutOfRangeException(nameof(Restitution));
    }
}

public readonly record struct PhysicsFixtureDescriptor2D(
    ColliderShape2D Shape,
    PhysicsMaterial2D Material,
    uint CollisionLayer = 1u,
    uint CollisionMask = uint.MaxValue,
    bool IsSensor = false,
    float Density = 1f)
{
    public static PhysicsFixtureDescriptor2D Create(ColliderShape2D shape)
        => new(shape, PhysicsMaterial2D.Default);

    public void Validate()
    {
        Shape.Validate();
        Material.Validate();
        if (CollisionLayer == 0u) throw new ArgumentOutOfRangeException(nameof(CollisionLayer), "At least one collision-layer bit must be set.");
        if (!float.IsFinite(Density) || Density < 0f || Density > 1_000_000f) throw new ArgumentOutOfRangeException(nameof(Density));
    }
}

public readonly record struct PhysicsBodyDescriptor2D(
    NodeHandle2D Node,
    PhysicsBodyType2D BodyType,
    ColliderShape2D Shape,
    Vector2 Position,
    float Rotation,
    Vector2 LinearVelocity,
    float AngularVelocity,
    float Mass,
    float LinearDamping,
    float AngularDamping,
    float GravityScale,
    PhysicsMaterial2D Material,
    uint CollisionLayer,
    uint CollisionMask,
    bool IsTrigger,
    bool AllowSleep)
{
    /// <summary>Optional multi-fixture definition. When empty, the legacy Shape/Material/filter fields define one fixture.</summary>
    public ReadOnlyMemory<PhysicsFixtureDescriptor2D> Fixtures { get; init; }
    public bool Continuous { get; init; }
    public bool FixedRotation { get; init; }
    public float SleepThresholdScale { get; init; } = 1f;

    public static PhysicsBodyDescriptor2D DynamicBox(NodeHandle2D node, Vector2 size, float mass = 1f) => new(
        node, PhysicsBodyType2D.Dynamic, ColliderShape2D.Box(size), Vector2.Zero, 0f, Vector2.Zero, 0f,
        mass, 0.01f, 0.01f, 1f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, true);

    public static PhysicsBodyDescriptor2D StaticBox(NodeHandle2D node, Vector2 size) => new(
        node, PhysicsBodyType2D.Static, ColliderShape2D.Box(size), Vector2.Zero, 0f, Vector2.Zero, 0f,
        0f, 0f, 0f, 0f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, false);

    public static PhysicsBodyDescriptor2D DynamicCircle(NodeHandle2D node, float radius, float mass = 1f) => new(
        node, PhysicsBodyType2D.Dynamic, ColliderShape2D.Circle(radius), Vector2.Zero, 0f, Vector2.Zero, 0f,
        mass, 0.01f, 0.01f, 1f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, true);

    public static PhysicsBodyDescriptor2D StaticCircle(NodeHandle2D node, float radius) => new(
        node, PhysicsBodyType2D.Static, ColliderShape2D.Circle(radius), Vector2.Zero, 0f, Vector2.Zero, 0f,
        0f, 0f, 0f, 0f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, false);

    public static PhysicsBodyDescriptor2D KinematicBox(NodeHandle2D node, Vector2 size, Vector2 velocity = default) => new(
        node, PhysicsBodyType2D.Kinematic, ColliderShape2D.Box(size), Vector2.Zero, 0f, velocity, 0f,
        0f, 0f, 0f, 0f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, false);

    public static PhysicsBodyDescriptor2D KinematicCircle(NodeHandle2D node, float radius, Vector2 velocity = default) => new(
        node, PhysicsBodyType2D.Kinematic, ColliderShape2D.Circle(radius), Vector2.Zero, 0f, velocity, 0f,
        0f, 0f, 0f, 0f, PhysicsMaterial2D.Default, 1u, uint.MaxValue, false, false);

    public static PhysicsBodyDescriptor2D Dynamic(NodeHandle2D node, ReadOnlyMemory<PhysicsFixtureDescriptor2D> fixtures, float mass = 1f)
        => DynamicBox(node, Vector2.One, mass) with { Fixtures = CopyFixtures(fixtures) };

    public static PhysicsBodyDescriptor2D Static(NodeHandle2D node, ReadOnlyMemory<PhysicsFixtureDescriptor2D> fixtures)
        => StaticBox(node, Vector2.One) with { Fixtures = CopyFixtures(fixtures) };

    public int FixtureCount => Fixtures.IsEmpty ? 1 : Fixtures.Length;

    public PhysicsFixtureDescriptor2D GetFixture(int index)
    {
        if ((uint)index >= (uint)FixtureCount) throw new ArgumentOutOfRangeException(nameof(index));
        return Fixtures.IsEmpty
            ? new PhysicsFixtureDescriptor2D(Shape, Material, CollisionLayer, CollisionMask, IsTrigger, 1f)
            : Fixtures.Span[index];
    }

    public void Validate()
    {
        if (!Enum.IsDefined(BodyType)) throw new ArgumentOutOfRangeException(nameof(BodyType));
        Material.Validate();
        if (!IsFinite(Position) || !float.IsFinite(Rotation) || !IsFinite(LinearVelocity) || !float.IsFinite(AngularVelocity))
            throw new ArgumentOutOfRangeException(nameof(Position), "Physics body transforms and velocities must be finite.");
        if (BodyType == PhysicsBodyType2D.Dynamic && (!float.IsFinite(Mass) || Mass <= 0f)) throw new ArgumentOutOfRangeException(nameof(Mass));
        if (BodyType != PhysicsBodyType2D.Dynamic && (!float.IsFinite(Mass) || Mass < 0f)) throw new ArgumentOutOfRangeException(nameof(Mass));
        if (!float.IsFinite(LinearDamping) || LinearDamping < 0f || LinearDamping > 100f) throw new ArgumentOutOfRangeException(nameof(LinearDamping));
        if (!float.IsFinite(AngularDamping) || AngularDamping < 0f || AngularDamping > 100f) throw new ArgumentOutOfRangeException(nameof(AngularDamping));
        if (!float.IsFinite(GravityScale) || MathF.Abs(GravityScale) > 100f) throw new ArgumentOutOfRangeException(nameof(GravityScale));
        if (!float.IsFinite(SleepThresholdScale) || SleepThresholdScale <= 0f || SleepThresholdScale > 100f) throw new ArgumentOutOfRangeException(nameof(SleepThresholdScale));
        if (FixtureCount > 4096) throw new ArgumentOutOfRangeException(nameof(Fixtures), "A body may contain at most 4096 fixtures.");
        var area = 0f;
        for (var i = 0; i < FixtureCount; i++)
        {
            var fixture = GetFixture(i);
            fixture.Validate();
            area += fixture.Shape.ComputeArea() * fixture.Density;
        }
        if (BodyType == PhysicsBodyType2D.Dynamic && area <= 1e-8f)
            throw new ArgumentException("Dynamic bodies require at least one fixture with non-zero area and density.", nameof(Fixtures));
    }

    private static ReadOnlyMemory<PhysicsFixtureDescriptor2D> CopyFixtures(ReadOnlyMemory<PhysicsFixtureDescriptor2D> fixtures)
    {
        if (fixtures.IsEmpty) throw new ArgumentException("At least one fixture is required.", nameof(fixtures));
        return fixtures.ToArray();
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public enum PhysicsContactPhase2D : byte
{
    Began = 1,
    Persisted = 2,
    Ended = 3
}

public readonly record struct PhysicsContactPoint2D(
    Vector2 Point,
    float Penetration,
    float NormalImpulse,
    float TangentImpulse)
{
    /// <summary>Stable narrow-phase feature identity used for point-wise warm starting.</summary>
    public uint FeatureId { get; init; }
}

public readonly record struct PhysicsContact2D(
    PhysicsBodyHandle2D BodyA,
    PhysicsBodyHandle2D BodyB,
    Vector2 Point,
    Vector2 Normal,
    float Penetration,
    bool IsTrigger)
{
    public PhysicsFixtureHandle2D FixtureA { get; init; }
    public PhysicsFixtureHandle2D FixtureB { get; init; }
    public int PointCount { get; init; } = 1;
    public PhysicsContactPoint2D Point0 { get; init; }
    public PhysicsContactPoint2D Point1 { get; init; }
}

public readonly record struct PhysicsContactEvent2D(PhysicsContactPhase2D Phase, PhysicsContact2D Contact);

public delegate void PhysicsContactEventHandler2D(object? sender, PhysicsContactEvent2D contact);

public readonly record struct PhysicsRaycastHit2D(PhysicsBodyHandle2D Body, Vector2 Point, Vector2 Normal, float Fraction)
{
    public PhysicsFixtureHandle2D Fixture { get; init; }
}

public readonly record struct PhysicsShapeCastHit2D(
    PhysicsBodyHandle2D Body,
    PhysicsFixtureHandle2D Fixture,
    Vector2 Point,
    Vector2 Normal,
    float Fraction);

public enum PhysicsJointType2D : byte
{
    Distance = 1,
    Revolute = 2,
    Weld = 3
}

public readonly record struct PhysicsJointDescriptor2D(
    PhysicsJointType2D Type,
    PhysicsBodyHandle2D BodyA,
    PhysicsBodyHandle2D BodyB,
    Vector2 LocalAnchorA,
    Vector2 LocalAnchorB,
    float ReferenceValue,
    float MinimumValue,
    float MaximumValue,
    float FrequencyHz,
    float DampingRatio,
    bool CollideConnected)
{
    public static PhysicsJointDescriptor2D Distance(
        PhysicsBodyHandle2D bodyA,
        PhysicsBodyHandle2D bodyB,
        Vector2 localAnchorA,
        Vector2 localAnchorB,
        float length,
        float minimumLength = 0f,
        float maximumLength = float.PositiveInfinity,
        float frequencyHz = 0f,
        float dampingRatio = 0f,
        bool collideConnected = false)
        => new(PhysicsJointType2D.Distance, bodyA, bodyB, localAnchorA, localAnchorB, length, minimumLength, maximumLength, frequencyHz, dampingRatio, collideConnected);

    public static PhysicsJointDescriptor2D Revolute(
        PhysicsBodyHandle2D bodyA,
        PhysicsBodyHandle2D bodyB,
        Vector2 localAnchorA,
        Vector2 localAnchorB,
        float referenceAngle = 0f,
        bool collideConnected = false)
        => new(PhysicsJointType2D.Revolute, bodyA, bodyB, localAnchorA, localAnchorB, referenceAngle, 0f, 0f, 0f, 0f, collideConnected);

    public static PhysicsJointDescriptor2D Weld(
        PhysicsBodyHandle2D bodyA,
        PhysicsBodyHandle2D bodyB,
        Vector2 localAnchorA,
        Vector2 localAnchorB,
        float referenceAngle,
        float frequencyHz = 0f,
        float dampingRatio = 0f,
        bool collideConnected = false)
        => new(PhysicsJointType2D.Weld, bodyA, bodyB, localAnchorA, localAnchorB, referenceAngle, 0f, 0f, frequencyHz, dampingRatio, collideConnected);

    public void Validate()
    {
        if (!Enum.IsDefined(Type)) throw new ArgumentOutOfRangeException(nameof(Type));
        if (!BodyA.IsValid || !BodyB.IsValid || BodyA == BodyB) throw new ArgumentException("Joints require two distinct valid bodies.");
        if (!IsFinite(LocalAnchorA) || !IsFinite(LocalAnchorB)) throw new ArgumentOutOfRangeException(nameof(LocalAnchorA));
        if (!float.IsFinite(ReferenceValue)) throw new ArgumentOutOfRangeException(nameof(ReferenceValue));
        if (!float.IsFinite(MinimumValue) || MinimumValue < 0f) throw new ArgumentOutOfRangeException(nameof(MinimumValue));
        if (!(float.IsFinite(MaximumValue) || float.IsPositiveInfinity(MaximumValue)) || MaximumValue < MinimumValue) throw new ArgumentOutOfRangeException(nameof(MaximumValue));
        if (!float.IsFinite(FrequencyHz) || FrequencyHz < 0f || FrequencyHz > 240f) throw new ArgumentOutOfRangeException(nameof(FrequencyHz));
        if (!float.IsFinite(DampingRatio) || DampingRatio < 0f || DampingRatio > 4f) throw new ArgumentOutOfRangeException(nameof(DampingRatio));
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public readonly record struct PhysicsStepStatistics2D(
    int ActiveBodies,
    int AwakeDynamicBodies,
    int BroadPhasePairs,
    int Contacts,
    int SolverIterations,
    int PublishedNodeTransforms,
    double StepMilliseconds)
{
    public int BroadPhaseProxies { get; init; }
    public int WarmStartedContacts { get; init; }
    public int JointConstraints { get; init; }
    public int ToiEvents { get; init; }
    public int ContactPoints { get; init; }
    public int IslandCount { get; init; }
    public int SleepingDynamicBodies { get; init; }
    public long PairTopologyRevision { get; init; }
}

public sealed class PhysicsWorldOptions2D
{
    public Vector2 Gravity { get; set; } = new(0f, 980f);
    public int VelocityIterations { get; set; } = 8;
    public int PositionIterations { get; set; } = 3;
    public float SleepLinearThreshold { get; set; } = 0.05f;
    public float SleepAngularThreshold { get; set; } = 0.02f;
    public float SleepSeconds { get; set; } = 0.5f;
    public float MaxTranslationPerStep { get; set; } = 128f;
    public float BroadPhaseFatMargin { get; set; } = 4f;
    public float LinearSlop { get; set; } = 0.005f;
    public float PositionCorrectionFactor { get; set; } = 0.28f;
    public bool WarmStarting { get; set; } = true;
    public int CcdIterations { get; set; } = 12;
    /// <summary>Temporal samples used to bracket rotational continuous-collision impacts before TOI bisection.</summary>
    public int CcdSweepSamples { get; set; } = 8;
    public int MaximumToiEventsPerStep { get; set; } = 64;

    internal void Validate()
    {
        if (!float.IsFinite(Gravity.X) || !float.IsFinite(Gravity.Y)) throw new ArgumentOutOfRangeException(nameof(Gravity));
        if (VelocityIterations is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(VelocityIterations));
        if (PositionIterations is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(PositionIterations));
        if (!float.IsFinite(SleepLinearThreshold) || SleepLinearThreshold < 0f) throw new ArgumentOutOfRangeException(nameof(SleepLinearThreshold));
        if (!float.IsFinite(SleepAngularThreshold) || SleepAngularThreshold < 0f) throw new ArgumentOutOfRangeException(nameof(SleepAngularThreshold));
        if (!float.IsFinite(SleepSeconds) || SleepSeconds < 0f) throw new ArgumentOutOfRangeException(nameof(SleepSeconds));
        if (!float.IsFinite(MaxTranslationPerStep) || MaxTranslationPerStep <= 0f) throw new ArgumentOutOfRangeException(nameof(MaxTranslationPerStep));
        if (!float.IsFinite(BroadPhaseFatMargin) || BroadPhaseFatMargin < 0f || BroadPhaseFatMargin > 10_000f) throw new ArgumentOutOfRangeException(nameof(BroadPhaseFatMargin));
        if (!float.IsFinite(LinearSlop) || LinearSlop <= 0f || LinearSlop > 1f) throw new ArgumentOutOfRangeException(nameof(LinearSlop));
        if (!float.IsFinite(PositionCorrectionFactor) || PositionCorrectionFactor <= 0f || PositionCorrectionFactor > 1f) throw new ArgumentOutOfRangeException(nameof(PositionCorrectionFactor));
        if (CcdIterations is < 4 or > 32) throw new ArgumentOutOfRangeException(nameof(CcdIterations));
        if (CcdSweepSamples is < 4 or > 64) throw new ArgumentOutOfRangeException(nameof(CcdSweepSamples));
        if (MaximumToiEventsPerStep is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(MaximumToiEventsPerStep));
    }
}
