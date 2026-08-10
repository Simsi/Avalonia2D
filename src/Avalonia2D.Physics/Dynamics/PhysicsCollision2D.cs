using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Physics.Dynamics;

internal readonly record struct PhysicsCollisionPoint2D(Vector2 Point, float Penetration, uint FeatureId);

internal readonly record struct PhysicsCollisionResult2D
{
    public PhysicsCollisionResult2D(Vector2 point, Vector2 normal, float penetration)
    {
        Point = point;
        Normal = normal;
        Penetration = penetration;
        PointCount = 1;
        Point0 = new PhysicsCollisionPoint2D(point, penetration, 0u);
        Point1 = default;
    }

    public Vector2 Point { get; init; }
    public Vector2 Normal { get; init; }
    public float Penetration { get; init; }
    public int PointCount { get; init; }
    public PhysicsCollisionPoint2D Point0 { get; init; }
    public PhysicsCollisionPoint2D Point1 { get; init; }

    public static PhysicsCollisionResult2D TwoPoint(Vector2 normal, PhysicsCollisionPoint2D point0, PhysicsCollisionPoint2D point1)
    {
        var representative = (point0.Point + point1.Point) * 0.5f;
        return new PhysicsCollisionResult2D(representative, normal, MathF.Max(point0.Penetration, point1.Penetration))
        {
            PointCount = 2,
            Point0 = point0,
            Point1 = point1,
        };
    }
}

internal static class PhysicsCollision2D
{
    private const float Epsilon = 1e-7f;

    public static void ComputeAabb(in ColliderShape2D shape, Vector2 position, float rotation, out Vector2 min, out Vector2 max)
    {
        switch (shape.Kind)
        {
            case ColliderShapeKind2D.Circle:
                var radius = new Vector2(shape.Radius);
                min = position - radius; max = position + radius; return;
            case ColliderShapeKind2D.Box:
                GetAxes(rotation, out var x, out var y);
                var extent = new Vector2(
                    MathF.Abs(x.X) * shape.HalfExtents.X + MathF.Abs(y.X) * shape.HalfExtents.Y,
                    MathF.Abs(x.Y) * shape.HalfExtents.X + MathF.Abs(y.Y) * shape.HalfExtents.Y);
                min = position - extent; max = position + extent; return;
            case ColliderShapeKind2D.Capsule:
            case ColliderShapeKind2D.Segment:
            case ColliderShapeKind2D.Edge:
                var a = position + Rotate(shape.PointA, rotation);
                var b = position + Rotate(shape.PointB, rotation);
                var r = new Vector2(shape.Radius);
                min = Vector2.Min(a, b) - r; max = Vector2.Max(a, b) + r; return;
            case ColliderShapeKind2D.Polygon:
            case ColliderShapeKind2D.Chain:
                var vertices = shape.Vertices.Span;
                var first = position + Rotate(vertices[0], rotation);
                min = max = first;
                for (var i = 1; i < vertices.Length; i++)
                {
                    var world = position + Rotate(vertices[i], rotation);
                    min = Vector2.Min(min, world); max = Vector2.Max(max, world);
                }
                if (shape.Radius > 0f)
                {
                    var e = new Vector2(shape.Radius); min -= e; max += e;
                }
                return;
            default:
                throw new InvalidOperationException("Unknown collider shape.");
        }
    }

    public static RectF2D ComputeRect(in ColliderShape2D shape, Vector2 position, float rotation)
    {
        ComputeAabb(shape, position, rotation, out var min, out var max);
        return new RectF2D(min.X, min.Y, max.X - min.X, max.Y - min.Y);
    }

    public static bool TryCollide(
        in ColliderShape2D shapeA,
        Vector2 positionA,
        float rotationA,
        in ColliderShape2D shapeB,
        Vector2 positionB,
        float rotationB,
        float linearSlop,
        out PhysicsCollisionResult2D result)
    {
        if (shapeA.Kind == ColliderShapeKind2D.Chain)
            return ChainAgainst(shapeA, positionA, rotationA, shapeB, positionB, rotationB, linearSlop, flip: false, out result);
        if (shapeB.Kind == ColliderShapeKind2D.Chain)
            return ChainAgainst(shapeB, positionB, rotationB, shapeA, positionA, rotationA, linearSlop, flip: true, out result);

        var kindA = PrimitiveKind(shapeA.Kind);
        var kindB = PrimitiveKind(shapeB.Kind);
        if (kindA == Primitive.Circle && kindB == Primitive.Circle)
            return CircleCircle(positionA, shapeA.Radius, positionB, shapeB.Radius, out result);
        if (kindA == Primitive.Circle && kindB == Primitive.Polygon)
            return CirclePolygon(positionA, shapeA.Radius, shapeB, positionB, rotationB, false, out result);
        if (kindA == Primitive.Polygon && kindB == Primitive.Circle)
            return CirclePolygon(positionB, shapeB.Radius, shapeA, positionA, rotationA, true, out result);
        if (kindA == Primitive.Polygon && kindB == Primitive.Polygon)
            return PolygonPolygon(shapeA, positionA, rotationA, shapeB, positionB, rotationB, out result);

        GetCapsule(shapeA, positionA, rotationA, linearSlop, out var a0, out var a1, out var ar, out var aOneSided);
        GetCapsule(shapeB, positionB, rotationB, linearSlop, out var b0, out var b1, out var br, out var bOneSided);

        if (kindA == Primitive.Capsule && kindB == Primitive.Circle)
            return CapsuleCircle(a0, a1, ar, aOneSided, positionB, shapeB.Radius, out result);
        if (kindA == Primitive.Circle && kindB == Primitive.Capsule)
        {
            if (!CapsuleCircle(b0, b1, br, bOneSided, positionA, shapeA.Radius, out result)) return false;
            result = result with { Normal = -result.Normal };
            return true;
        }
        if (kindA == Primitive.Capsule && kindB == Primitive.Capsule)
            return CapsuleCapsule(a0, a1, ar, aOneSided, b0, b1, br, bOneSided, out result);
        if (kindA == Primitive.Capsule && kindB == Primitive.Polygon)
            return CapsulePolygon(a0, a1, ar, aOneSided, shapeB, positionB, rotationB, false, out result);
        if (kindA == Primitive.Polygon && kindB == Primitive.Capsule)
            return CapsulePolygon(b0, b1, br, bOneSided, shapeA, positionA, rotationA, true, out result);

        result = default;
        return false;
    }

    public static bool Raycast(
        in ColliderShape2D shape,
        Vector2 position,
        float rotation,
        Vector2 origin,
        Vector2 direction,
        float maximumDistance,
        float linearSlop,
        out float fraction,
        out Vector2 normal)
    {
        if (shape.Kind == ColliderShapeKind2D.Chain)
        {
            var best = float.PositiveInfinity;
            var bestNormal = default(Vector2);
            var vertices = shape.Vertices.Span;
            var segmentCount = shape.Loop ? vertices.Length : vertices.Length - 1;
            for (var i = 0; i < segmentCount; i++)
            {
                var localA = vertices[i]; var localB = vertices[(i + 1) % vertices.Length];
                var segment = ColliderShape2D.SegmentUnchecked(localA, localB, shape.Radius, shape.OneSided);
                if (!Raycast(segment, position, rotation, origin, direction, maximumDistance, linearSlop, out var current, out var n) || current >= best) continue;
                best = current; bestNormal = n;
            }
            fraction = best;
            normal = bestNormal;
            return best < float.PositiveInfinity;
        }

        var primitive = PrimitiveKind(shape.Kind);
        if (primitive == Primitive.Circle)
            return RayCircle(origin, direction, maximumDistance, position, shape.Radius, out fraction, out normal);
        if (primitive == Primitive.Polygon)
            return RayPolygon(shape, position, rotation, origin, direction, maximumDistance, out fraction, out normal);
        GetCapsule(shape, position, rotation, linearSlop, out var a, out var b, out var radius, out var oneSided);
        return RayCapsule(origin, direction, maximumDistance, a, b, radius, oneSided, out fraction, out normal);
    }

    public static bool SweepAabb(RectF2D movingStart, Vector2 translation, RectF2D target, out float fraction, out Vector2 normal)
    {
        if (Intersects(movingStart, target)) { fraction = 0f; normal = Vector2.Zero; return true; }
        var expanded = new RectF2D(
            target.X - movingStart.Width,
            target.Y - movingStart.Height,
            target.Width + movingStart.Width,
            target.Height + movingStart.Height);
        var origin = new Vector2(movingStart.X, movingStart.Y);
        var entry = 0f; var exit = 1f; var hitNormal = Vector2.Zero;
        if (!SweepAxis(origin.X, translation.X, expanded.Left, expanded.Right, ref entry, ref exit, Vector2.UnitX, ref hitNormal) ||
            !SweepAxis(origin.Y, translation.Y, expanded.Top, expanded.Bottom, ref entry, ref exit, Vector2.UnitY, ref hitNormal))
        {
            fraction = 0f; normal = default; return false;
        }
        if (entry < 0f || entry > 1f) { fraction = 0f; normal = default; return false; }
        fraction = entry; normal = hitNormal; return true;
    }

    private static bool ChainAgainst(
        in ColliderShape2D chain,
        Vector2 chainPosition,
        float chainRotation,
        in ColliderShape2D other,
        Vector2 otherPosition,
        float otherRotation,
        float slop,
        bool flip,
        out PhysicsCollisionResult2D result)
    {
        var vertices = chain.Vertices.Span;
        var segmentCount = chain.Loop ? vertices.Length : vertices.Length - 1;
        var best = default(PhysicsCollisionResult2D);
        var bestPenetration = float.NegativeInfinity;
        for (var i = 0; i < segmentCount; i++)
        {
            var segment = ColliderShape2D.SegmentUnchecked(vertices[i], vertices[(i + 1) % vertices.Length], chain.Radius, chain.OneSided);
            if (!TryCollide(segment, chainPosition, chainRotation, other, otherPosition, otherRotation, slop, out var current)) continue;
            if (current.Penetration <= bestPenetration) continue;
            bestPenetration = current.Penetration;
            best = current;
        }
        if (bestPenetration < 0f) { result = default; return false; }
        result = flip ? best with { Normal = -best.Normal } : best;
        return true;
    }

    private static bool CircleCircle(Vector2 a, float ar, Vector2 b, float br, out PhysicsCollisionResult2D result)
    {
        var delta = b - a;
        var radius = ar + br;
        var distanceSquared = delta.LengthSquared();
        if (distanceSquared >= radius * radius) { result = default; return false; }
        var distance = MathF.Sqrt(distanceSquared);
        var normal = distance > Epsilon ? delta / distance : Vector2.UnitX;
        var penetration = radius - distance;
        var point = a + normal * (ar - penetration * 0.5f);
        result = new PhysicsCollisionResult2D(point, normal, penetration);
        return true;
    }

    private static bool CirclePolygon(Vector2 circle, float radius, in ColliderShape2D polygon, Vector2 position, float rotation, bool flip, out PhysicsCollisionResult2D result)
    {
        Span<Vector2> vertices = stackalloc Vector2[32];
        var count = FillPolygon(polygon, position, rotation, vertices);
        var inside = PointInConvex(circle, vertices[..count]);
        var closest = default(Vector2);
        var bestDistanceSquared = float.PositiveInfinity;
        var nearestEdgeNormal = Vector2.UnitX;
        for (var i = 0; i < count; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % count];
            var candidate = ClosestPointOnSegment(circle, a, b);
            var distanceSquared = Vector2.DistanceSquared(circle, candidate);
            if (distanceSquared >= bestDistanceSquared) continue;
            bestDistanceSquared = distanceSquared;
            closest = candidate;
            var edge = b - a;
            nearestEdgeNormal = NormalizeOr(new Vector2(edge.Y, -edge.X), Vector2.UnitX);
        }
        var distance = MathF.Sqrt(bestDistanceSquared);
        if (!inside && distance > radius) { result = default; return false; }
        Vector2 normal;
        float penetration;
        if (distance > Epsilon)
        {
            normal = (closest - circle) / distance;
            penetration = inside ? radius + distance : radius - distance;
        }
        else
        {
            var center = PolygonCenter(vertices[..count]);
            normal = NormalizeOr(center - circle, nearestEdgeNormal);
            penetration = radius;
        }
        if (flip) normal = -normal;
        result = new PhysicsCollisionResult2D(closest, normal, penetration);
        return true;
    }

    private static bool PolygonPolygon(in ColliderShape2D aShape, Vector2 aPosition, float aRotation, in ColliderShape2D bShape, Vector2 bPosition, float bRotation, out PhysicsCollisionResult2D result)
    {
        Span<Vector2> a = stackalloc Vector2[32];
        Span<Vector2> b = stackalloc Vector2[32];
        var ac = FillPolygon(aShape, aPosition, aRotation, a);
        var bc = FillPolygon(bShape, bPosition, bRotation, b);
        var aPolygon = a[..ac];
        var bPolygon = b[..bc];
        var centerDelta = PolygonCenter(bPolygon) - PolygonCenter(aPolygon);

        if (!FindReferenceAxis(aPolygon, bPolygon, centerDelta, out var overlapA, out var edgeA, out var normalA) ||
            !FindReferenceAxis(bPolygon, aPolygon, -centerDelta, out var overlapB, out var edgeB, out var normalB))
        {
            result = default;
            return false;
        }

        var referenceIsB = overlapB < overlapA;
        var reference = referenceIsB ? bPolygon : aPolygon;
        var incident = referenceIsB ? aPolygon : bPolygon;
        var referenceEdge = referenceIsB ? edgeB : edgeA;
        var referenceNormal = referenceIsB ? normalB : normalA; // reference -> incident
        var outputNormal = referenceIsB ? -referenceNormal : referenceNormal; // A -> B
        var incidentEdge = FindIncidentEdge(incident, referenceNormal);

        var r0 = reference[referenceEdge];
        var r1 = reference[(referenceEdge + 1) % reference.Length];
        var i0 = incident[incidentEdge];
        var i1 = incident[(incidentEdge + 1) % incident.Length];
        var tangent = NormalizeOr(r1 - r0, Vector2.UnitX);

        Span<ClipVertex> input = stackalloc ClipVertex[2];
        Span<ClipVertex> output = stackalloc ClipVertex[2];
        input[0] = new ClipVertex(i0, 0u);
        input[1] = new ClipVertex(i1, 1u);

        var count = ClipSegmentToLine(input, output, -tangent, -Vector2.Dot(tangent, r0));
        if (count < 2)
        {
            result = default;
            return false;
        }

        input[0] = output[0];
        input[1] = output[1];
        count = ClipSegmentToLine(input, output, tangent, Vector2.Dot(tangent, r1));
        if (count == 0)
        {
            result = default;
            return false;
        }

        var faceOffset = Vector2.Dot(referenceNormal, r0);
        Span<PhysicsCollisionPoint2D> points = stackalloc PhysicsCollisionPoint2D[2];
        var pointCount = 0;
        for (var index = 0; index < count && pointCount < 2; index++)
        {
            var separation = Vector2.Dot(referenceNormal, output[index].Point) - faceOffset;
            if (separation > Epsilon)
                continue;

            var penetration = -separation;
            var contactPoint = output[index].Point - referenceNormal * (separation * 0.5f);
            var feature = MakePolygonFeatureId(referenceIsB, referenceEdge, incidentEdge, output[index].Endpoint);
            points[pointCount++] = new PhysicsCollisionPoint2D(contactPoint, penetration, feature);
        }

        if (pointCount == 0)
        {
            result = default;
            return false;
        }

        if (pointCount == 1)
        {
            var point = points[0];
            result = new PhysicsCollisionResult2D(point.Point, outputNormal, point.Penetration) { Point0 = point };
            return true;
        }

        result = PhysicsCollisionResult2D.TwoPoint(outputNormal, points[0], points[1]);
        return true;
    }

    private static bool CapsuleCircle(Vector2 a, Vector2 b, float radius, bool oneSided, Vector2 circle, float circleRadius, out PhysicsCollisionResult2D result)
    {
        if (oneSided && IsBehindEdge(a, b, circle)) { result = default; return false; }
        var closest = ClosestPointOnSegment(circle, a, b);
        var delta = circle - closest;
        var combined = radius + circleRadius;
        var distanceSquared = delta.LengthSquared();
        if (distanceSquared >= combined * combined) { result = default; return false; }
        var distance = MathF.Sqrt(distanceSquared);
        var normal = distance > Epsilon ? delta / distance : NormalizeOr(Perp(b - a), Vector2.UnitX);
        var penetration = combined - distance;
        result = new PhysicsCollisionResult2D(closest + normal * (radius - penetration * 0.5f), normal, penetration);
        return true;
    }

    private static bool CapsuleCapsule(Vector2 a0, Vector2 a1, float ar, bool aOneSided, Vector2 b0, Vector2 b1, float br, bool bOneSided, out PhysicsCollisionResult2D result)
    {
        ClosestPointsSegments(a0, a1, b0, b1, out var pa, out var pb);
        if (aOneSided && IsBehindEdge(a0, a1, pb) || bOneSided && IsBehindEdge(b0, b1, pa)) { result = default; return false; }
        var delta = pb - pa;
        var combined = ar + br;
        var distanceSquared = delta.LengthSquared();
        if (distanceSquared >= combined * combined) { result = default; return false; }
        var distance = MathF.Sqrt(distanceSquared);
        var normal = distance > Epsilon ? delta / distance : NormalizeOr(Perp(a1 - a0), Vector2.UnitX);
        var penetration = combined - distance;
        result = new PhysicsCollisionResult2D((pa + normal * ar + pb - normal * br) * 0.5f, normal, penetration);
        return true;
    }

    private static bool CapsulePolygon(Vector2 a, Vector2 b, float radius, bool oneSided, in ColliderShape2D polygon, Vector2 position, float rotation, bool flip, out PhysicsCollisionResult2D result)
    {
        Span<Vector2> vertices = stackalloc Vector2[32];
        var count = FillPolygon(polygon, position, rotation, vertices);
        var polygonCenter = PolygonCenter(vertices[..count]);
        if (oneSided && IsBehindEdge(a, b, polygonCenter)) { result = default; return false; }
        var capsuleCenter = (a + b) * 0.5f;
        var centerDelta = polygonCenter - capsuleCenter;
        var penetration = float.PositiveInfinity;
        var bestAxis = Vector2.UnitX;

        for (var i = 0; i < count; i++)
        {
            var edge = vertices[(i + 1) % count] - vertices[i];
            var axis = NormalizeOr(Perp(edge), Vector2.UnitX);
            if (!OverlapCapsulePolygonAxis(a, b, radius, vertices[..count], axis, centerDelta, ref penetration, ref bestAxis)) { result = default; return false; }
        }
        var closestVertex = vertices[0];
        var closestPoint = ClosestPointOnSegment(closestVertex, a, b);
        var closestDistance = Vector2.DistanceSquared(closestVertex, closestPoint);
        for (var i = 1; i < count; i++)
        {
            var candidatePoint = ClosestPointOnSegment(vertices[i], a, b);
            var distance = Vector2.DistanceSquared(vertices[i], candidatePoint);
            if (distance >= closestDistance) continue;
            closestDistance = distance; closestVertex = vertices[i]; closestPoint = candidatePoint;
        }
        var vertexAxis = closestVertex - closestPoint;
        if (vertexAxis.LengthSquared() > Epsilon * Epsilon)
        {
            vertexAxis = Vector2.Normalize(vertexAxis);
            if (!OverlapCapsulePolygonAxis(a, b, radius, vertices[..count], vertexAxis, centerDelta, ref penetration, ref bestAxis)) { result = default; return false; }
        }

        var pointA = ClosestPointOnSegment(polygonCenter, a, b) + bestAxis * radius;
        var pointB = Support(vertices[..count], -bestAxis);
        var normal = flip ? -bestAxis : bestAxis;
        result = new PhysicsCollisionResult2D((pointA + pointB) * 0.5f, normal, penetration);
        return true;
    }

    private static bool OverlapCapsulePolygonAxis(Vector2 a, Vector2 b, float radius, ReadOnlySpan<Vector2> polygon, Vector2 axis, Vector2 centerDelta, ref float penetration, ref Vector2 bestAxis)
    {
        ProjectPolygon(polygon, axis, out var pMin, out var pMax);
        var aa = Vector2.Dot(a, axis); var ab = Vector2.Dot(b, axis);
        var cMin = MathF.Min(aa, ab) - radius; var cMax = MathF.Max(aa, ab) + radius;
        var overlap = MathF.Min(cMax, pMax) - MathF.Max(cMin, pMin);
        if (overlap <= 0f) return false;
        if (overlap < penetration)
        {
            penetration = overlap;
            bestAxis = Vector2.Dot(centerDelta, axis) < 0f ? -axis : axis;
        }
        return true;
    }

    private static bool FindReferenceAxis(
        ReadOnlySpan<Vector2> reference,
        ReadOnlySpan<Vector2> other,
        Vector2 centerDelta,
        out float penetration,
        out int edgeIndex,
        out Vector2 normal)
    {
        penetration = float.PositiveInfinity;
        edgeIndex = -1;
        normal = Vector2.UnitX;
        var center = PolygonCenter(reference);
        for (var i = 0; i < reference.Length; i++)
        {
            var edge = reference[(i + 1) % reference.Length] - reference[i];
            var axis = NormalizeOr(Perp(edge), Vector2.UnitX);
            if (Vector2.Dot(center - reference[i], axis) > 0f) axis = -axis; // geometric outward normal for this exact face

            ProjectPolygon(reference, axis, out var referenceMin, out var referenceMax);
            ProjectPolygon(other, axis, out var otherMin, out var otherMax);
            var overlap = MathF.Min(referenceMax, otherMax) - MathF.Max(referenceMin, otherMin);
            if (overlap <= 0f) return false;

            // Opposite parallel faces encode the same SAT axis. Only the face looking toward the incident
            // polygon may become the clipping reference; otherwise the selected edge and normal disagree.
            if (Vector2.Dot(centerDelta, axis) < -Epsilon || overlap >= penetration) continue;
            penetration = overlap;
            edgeIndex = i;
            normal = axis;
        }

        return edgeIndex >= 0;
    }

    private static int FindIncidentEdge(ReadOnlySpan<Vector2> polygon, Vector2 referenceNormal)
    {
        var center = PolygonCenter(polygon);
        var bestIndex = 0;
        var bestDot = float.PositiveInfinity;
        for (var i = 0; i < polygon.Length; i++)
        {
            var a = polygon[i];
            var edge = polygon[(i + 1) % polygon.Length] - a;
            var outward = NormalizeOr(Perp(edge), Vector2.UnitX);
            if (Vector2.Dot(center - a, outward) > 0f)
                outward = -outward;
            var dot = Vector2.Dot(referenceNormal, outward);
            if (dot >= bestDot)
                continue;
            bestDot = dot;
            bestIndex = i;
        }
        return bestIndex;
    }

    private static int ClipSegmentToLine(ReadOnlySpan<ClipVertex> input, Span<ClipVertex> output, Vector2 normal, float offset)
    {
        var distance0 = Vector2.Dot(normal, input[0].Point) - offset;
        var distance1 = Vector2.Dot(normal, input[1].Point) - offset;
        var count = 0;
        if (distance0 <= 0f) output[count++] = input[0];
        if (distance1 <= 0f && count < 2) output[count++] = input[1];

        if (distance0 * distance1 < 0f && count < 2)
        {
            var t = distance0 / (distance0 - distance1);
            var point = Vector2.Lerp(input[0].Point, input[1].Point, t);
            var endpoint = distance0 > 0f ? input[0].Endpoint : input[1].Endpoint;
            output[count++] = new ClipVertex(point, endpoint);
        }
        return count;
    }

    private static uint MakePolygonFeatureId(bool referenceIsB, int referenceEdge, int incidentEdge, uint endpoint)
        => (referenceIsB ? 1u << 31 : 0u)
            | ((uint)(referenceEdge & 0x3f) << 16)
            | ((uint)(incidentEdge & 0x3f) << 8)
            | (endpoint & 0xffu);

    private readonly record struct ClipVertex(Vector2 Point, uint Endpoint);

    private static int FillPolygon(in ColliderShape2D shape, Vector2 position, float rotation, Span<Vector2> destination)
    {
        if (shape.Kind == ColliderShapeKind2D.Box)
        {
            var h = shape.HalfExtents;
            destination[0] = position + Rotate(new Vector2(-h.X, -h.Y), rotation);
            destination[1] = position + Rotate(new Vector2(h.X, -h.Y), rotation);
            destination[2] = position + Rotate(new Vector2(h.X, h.Y), rotation);
            destination[3] = position + Rotate(new Vector2(-h.X, h.Y), rotation);
            return 4;
        }
        var vertices = shape.Vertices.Span;
        if (vertices.Length > destination.Length) throw new InvalidOperationException("Polygon exceeds collision scratch capacity.");
        for (var i = 0; i < vertices.Length; i++) destination[i] = position + Rotate(vertices[i], rotation);
        return vertices.Length;
    }

    private static bool RayCircle(Vector2 origin, Vector2 direction, float maxDistance, Vector2 center, float radius, out float fraction, out Vector2 normal)
    {
        var m = origin - center;
        var b = Vector2.Dot(m, direction);
        var c = Vector2.Dot(m, m) - radius * radius;
        if (c > 0f && b > 0f) { fraction = 0f; normal = default; return false; }
        var discriminant = b * b - c;
        if (discriminant < 0f) { fraction = 0f; normal = default; return false; }
        var distance = MathF.Max(0f, -b - MathF.Sqrt(discriminant));
        if (distance > maxDistance) { fraction = 0f; normal = default; return false; }
        fraction = distance / maxDistance;
        var point = origin + direction * distance;
        normal = NormalizeOr(point - center, -direction);
        return true;
    }

    private static bool RayPolygon(in ColliderShape2D shape, Vector2 position, float rotation, Vector2 origin, Vector2 direction, float maxDistance, out float fraction, out Vector2 normal)
    {
        Span<Vector2> vertices = stackalloc Vector2[32];
        var count = FillPolygon(shape, position, rotation, vertices);
        var lower = 0f; var upper = maxDistance; var hitNormal = Vector2.Zero;
        var center = PolygonCenter(vertices[..count]);
        for (var i = 0; i < count; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % count];
            var edge = b - a;
            var n = NormalizeOr(Perp(edge), Vector2.UnitX);
            if (Vector2.Dot(center - a, n) > 0f) n = -n;
            var numerator = Vector2.Dot(a - origin, n);
            var denominator = Vector2.Dot(direction, n);
            if (MathF.Abs(denominator) <= Epsilon)
            {
                if (numerator < 0f) { fraction = 0f; normal = default; return false; }
                continue;
            }
            var t = numerator / denominator;
            if (denominator < 0f)
            {
                if (t > lower) { lower = t; hitNormal = n; }
            }
            else upper = MathF.Min(upper, t);
            if (lower > upper) { fraction = 0f; normal = default; return false; }
        }
        if (lower < 0f || lower > maxDistance) { fraction = 0f; normal = default; return false; }
        fraction = lower / maxDistance;
        normal = hitNormal == Vector2.Zero ? -direction : hitNormal;
        return true;
    }

    private static bool RayCapsule(Vector2 origin, Vector2 direction, float maxDistance, Vector2 a, Vector2 b, float radius, bool oneSided, out float fraction, out Vector2 normal)
    {
        // Ray vs capsule = ray vs swept segment body plus end circles. The body is solved in segment local coordinates.
        var segment = b - a;
        var length = segment.Length();
        var axis = segment / length;
        var tangent = new Vector2(-axis.Y, axis.X);
        var relative = origin - a;
        var ox = Vector2.Dot(relative, axis); var oy = Vector2.Dot(relative, tangent);
        var dx = Vector2.Dot(direction, axis); var dy = Vector2.Dot(direction, tangent);
        var bestDistance = float.PositiveInfinity; var bestNormal = default(Vector2);
        if (MathF.Abs(dy) > Epsilon)
        {
            for (var sign = -1; sign <= 1; sign += 2)
            {
                var t = (sign * radius - oy) / dy;
                if (t < 0f || t > maxDistance) continue;
                var x = ox + dx * t;
                if (x < 0f || x > length) continue;
                var n = tangent * sign;
                if (oneSided && Vector2.Dot(n, Perp(segment)) < 0f) continue;
                if (t < bestDistance) { bestDistance = t; bestNormal = n; }
            }
        }
        if (RayCircle(origin, direction, maxDistance, a, radius, out var fa, out var na))
        {
            var distance = fa * maxDistance;
            if (distance < bestDistance) { bestDistance = distance; bestNormal = na; }
        }
        if (RayCircle(origin, direction, maxDistance, b, radius, out var fb, out var nb))
        {
            var distance = fb * maxDistance;
            if (distance < bestDistance) { bestDistance = distance; bestNormal = nb; }
        }
        if (bestDistance == float.PositiveInfinity) { fraction = 0f; normal = default; return false; }
        if (oneSided && IsBehindEdge(a, b, origin + direction * bestDistance)) { fraction = 0f; normal = default; return false; }
        fraction = bestDistance / maxDistance; normal = bestNormal; return true;
    }

    private static void GetCapsule(in ColliderShape2D shape, Vector2 position, float rotation, float slop, out Vector2 a, out Vector2 b, out float radius, out bool oneSided)
    {
        if (PrimitiveKind(shape.Kind) != Primitive.Capsule) { a = b = default; radius = 0f; oneSided = false; return; }
        a = position + Rotate(shape.PointA, rotation);
        b = position + Rotate(shape.PointB, rotation);
        radius = shape.Kind == ColliderShapeKind2D.Capsule ? shape.Radius : MathF.Max(shape.Radius, slop);
        oneSided = shape.OneSided;
    }

    private static Primitive PrimitiveKind(ColliderShapeKind2D kind) => kind switch
    {
        ColliderShapeKind2D.Circle => Primitive.Circle,
        ColliderShapeKind2D.Box or ColliderShapeKind2D.Polygon => Primitive.Polygon,
        ColliderShapeKind2D.Capsule or ColliderShapeKind2D.Segment or ColliderShapeKind2D.Edge => Primitive.Capsule,
        _ => Primitive.Other
    };

    private static bool IsBehindEdge(Vector2 a, Vector2 b, Vector2 point)
    {
        var front = NormalizeOr(Perp(b - a), Vector2.UnitY);
        return Vector2.Dot(point - a, front) < 0f;
    }

    private static Vector2 Perp(Vector2 value) => new(value.Y, -value.X);
    private static Vector2 NormalizeOr(Vector2 value, Vector2 fallback)
    {
        var lengthSquared = value.LengthSquared();
        return lengthSquared > Epsilon * Epsilon ? value / MathF.Sqrt(lengthSquared) : fallback;
    }
    private static Vector2 Rotate(Vector2 value, float radians)
    {
        var c = MathF.Cos(radians); var s = MathF.Sin(radians);
        return new Vector2(value.X * c - value.Y * s, value.X * s + value.Y * c);
    }
    private static void GetAxes(float rotation, out Vector2 x, out Vector2 y)
    {
        var c = MathF.Cos(rotation); var s = MathF.Sin(rotation);
        x = new Vector2(c, s); y = new Vector2(-s, c);
    }
    private static Vector2 PolygonCenter(ReadOnlySpan<Vector2> vertices)
    {
        var sum = Vector2.Zero;
        for (var i = 0; i < vertices.Length; i++) sum += vertices[i];
        return sum / vertices.Length;
    }
    private static void ProjectPolygon(ReadOnlySpan<Vector2> vertices, Vector2 axis, out float min, out float max)
    {
        min = max = Vector2.Dot(vertices[0], axis);
        for (var i = 1; i < vertices.Length; i++)
        {
            var p = Vector2.Dot(vertices[i], axis);
            min = MathF.Min(min, p); max = MathF.Max(max, p);
        }
    }
    private static Vector2 Support(ReadOnlySpan<Vector2> vertices, Vector2 direction)
    {
        var best = vertices[0]; var dot = Vector2.Dot(best, direction);
        for (var i = 1; i < vertices.Length; i++)
        {
            var current = Vector2.Dot(vertices[i], direction);
            if (current <= dot) continue;
            dot = current; best = vertices[i];
        }
        return best;
    }
    private static bool PointInConvex(Vector2 point, ReadOnlySpan<Vector2> vertices)
    {
        float sign = 0f;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i]; var b = vertices[(i + 1) % vertices.Length];
            var e = b - a; var p = point - a; var cross = e.X * p.Y - e.Y * p.X;
            if (MathF.Abs(cross) <= Epsilon) continue;
            var current = MathF.Sign(cross);
            if (sign == 0f) sign = current; else if (sign != current) return false;
        }
        return true;
    }
    private static Vector2 ClosestPointOnSegment(Vector2 point, Vector2 a, Vector2 b)
    {
        var ab = b - a; var denominator = ab.LengthSquared();
        if (denominator <= Epsilon) return a;
        var t = Math.Clamp(Vector2.Dot(point - a, ab) / denominator, 0f, 1f);
        return a + ab * t;
    }
    private static void ClosestPointsSegments(Vector2 p1, Vector2 q1, Vector2 p2, Vector2 q2, out Vector2 c1, out Vector2 c2)
    {
        var d1 = q1 - p1; var d2 = q2 - p2; var r = p1 - p2;
        var a = Vector2.Dot(d1, d1); var e = Vector2.Dot(d2, d2); var f = Vector2.Dot(d2, r);
        float s, t;
        if (a <= Epsilon && e <= Epsilon) { c1 = p1; c2 = p2; return; }
        if (a <= Epsilon) { s = 0f; t = Math.Clamp(f / e, 0f, 1f); }
        else
        {
            var c = Vector2.Dot(d1, r);
            if (e <= Epsilon) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
            else
            {
                var b = Vector2.Dot(d1, d2); var denominator = a * e - b * b;
                s = denominator != 0f ? Math.Clamp((b * f - c * e) / denominator, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Math.Clamp(-c / a, 0f, 1f); }
                else if (t > 1f) { t = 1f; s = Math.Clamp((b - c) / a, 0f, 1f); }
            }
        }
        c1 = p1 + d1 * s; c2 = p2 + d2 * t;
    }
    private static bool SweepAxis(float origin, float translation, float min, float max, ref float entry, ref float exit, Vector2 axis, ref Vector2 normal)
    {
        if (MathF.Abs(translation) <= Epsilon) return origin >= min && origin <= max;
        var inverse = 1f / translation;
        var a = (min - origin) * inverse; var b = (max - origin) * inverse;
        var axisNormal = -axis * MathF.Sign(translation);
        if (a > b) (a, b) = (b, a);
        if (a > entry) { entry = a; normal = axisNormal; }
        exit = MathF.Min(exit, b);
        return entry <= exit;
    }
    private static bool Intersects(RectF2D a, RectF2D b) => a.Left <= b.Right && a.Right >= b.Left && a.Top <= b.Bottom && a.Bottom >= b.Top;

    private enum Primitive : byte { Other, Circle, Polygon, Capsule }
}
