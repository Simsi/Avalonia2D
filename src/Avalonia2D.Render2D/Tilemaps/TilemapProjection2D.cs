using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Tilemaps;

public enum TilemapProjectionKind2D : byte
{
    Orthogonal = 1,
    IsometricDiamond = 2,
    // Source-level alias retained because older tests/tooling used this spelling; it is the exact same projection, not a fallback path.
    DiamondIsometric = IsometricDiamond,
    StaggeredIsometric = 3,
    Hexagonal = 4
}

public enum TilemapStaggerAxis2D : byte { X = 1, Y = 2 }
public enum TilemapStaggerIndex2D : byte { Odd = 1, Even = 2 }

public readonly record struct TilemapProjectionParameters2D(
    TilemapStaggerAxis2D StaggerAxis = TilemapStaggerAxis2D.Y,
    TilemapStaggerIndex2D StaggerIndex = TilemapStaggerIndex2D.Odd,
    float HexSideLength = 0f)
{
    public static TilemapProjectionParameters2D Default { get; } = new(TilemapStaggerAxis2D.Y, TilemapStaggerIndex2D.Odd, 0f);

    internal void Validate(TilemapProjectionKind2D projection, Vector2 tileSize)
    {
        if (projection is TilemapProjectionKind2D.StaggeredIsometric or TilemapProjectionKind2D.Hexagonal)
        {
            if (!Enum.IsDefined(StaggerAxis)) throw new ArgumentOutOfRangeException(nameof(StaggerAxis));
            if (!Enum.IsDefined(StaggerIndex)) throw new ArgumentOutOfRangeException(nameof(StaggerIndex));
        }
        if (!float.IsFinite(HexSideLength) || HexSideLength < 0f) throw new ArgumentOutOfRangeException(nameof(HexSideLength));
        if (projection == TilemapProjectionKind2D.Hexagonal)
        {
            var axisLength = StaggerAxis == TilemapStaggerAxis2D.X ? tileSize.X : tileSize.Y;
            if (HexSideLength <= 0f || HexSideLength >= axisLength)
                throw new ArgumentOutOfRangeException(nameof(HexSideLength), "HexSideLength must be positive and smaller than the tile extent on the stagger axis.");
        }
    }
}

/// <summary>Double-precision coordinate conversion used at large-world boundaries; GPU-facing positions remain rebased floats.</summary>
public static class TilemapProjection2D
{
    public static Vector2 TileToLocal(TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection)
        => TileToLocal(tile, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default);

    public static Vector2 TileToLocal(TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        Validate(tileSize, projection, parameters);
        var x = checked(tile.X - renderOrigin.X);
        var y = checked(tile.Y - renderOrigin.Y);
        if (projection is TilemapProjectionKind2D.Orthogonal or TilemapProjectionKind2D.IsometricDiamond)
            return TileOffsetToLocal(x, y, tileSize, projection);

        var tileStagger = IsStaggered(parameters.StaggerAxis == TilemapStaggerAxis2D.X ? tile.X : tile.Y, parameters.StaggerIndex) ? 1d : 0d;
        var originStagger = IsStaggered(parameters.StaggerAxis == TilemapStaggerAxis2D.X ? renderOrigin.X : renderOrigin.Y, parameters.StaggerIndex) ? 1d : 0d;
        if (parameters.StaggerAxis == TilemapStaggerAxis2D.X)
        {
            var stepX = projection == TilemapProjectionKind2D.Hexagonal ? (tileSize.X + parameters.HexSideLength) * .5d : tileSize.X * .5d;
            return new Vector2(
                ToFiniteFloat(x * stepX, nameof(tile)),
                ToFiniteFloat(y * (double)tileSize.Y + (tileStagger - originStagger) * tileSize.Y * .5d, nameof(tile)));
        }
        else
        {
            var stepY = projection == TilemapProjectionKind2D.Hexagonal ? (tileSize.Y + parameters.HexSideLength) * .5d : tileSize.Y * .5d;
            return new Vector2(
                ToFiniteFloat(x * (double)tileSize.X + (tileStagger - originStagger) * tileSize.X * .5d, nameof(tile)),
                ToFiniteFloat(y * stepY, nameof(tile)));
        }
    }

    public static Vector2 TileOffsetToLocal(long x, long y, Vector2 tileSize, TilemapProjectionKind2D projection)
    {
        Validate(tileSize, projection, TilemapProjectionParameters2D.Default);
        return projection switch
        {
            TilemapProjectionKind2D.Orthogonal => new Vector2(ToFiniteFloat(x * (double)tileSize.X, nameof(x)), ToFiniteFloat(y * (double)tileSize.Y, nameof(y))),
            TilemapProjectionKind2D.IsometricDiamond => new Vector2(
                ToFiniteFloat((x - (double)y) * tileSize.X * .5d, nameof(x)),
                ToFiniteFloat((x + (double)y) * tileSize.Y * .5d, nameof(y))),
            _ => throw new NotSupportedException("Staggered/hex projections require global parity. Use TileToLocal(tile, renderOrigin, ...) instead of offset-only conversion.")
        };
    }

    public static (double X, double Y) WorldToTileOffset64(Vector2 localWorld, Vector2 tileSize, TilemapProjectionKind2D projection)
        => WorldToTileOffset64(localWorld, tileSize, projection, TilemapProjectionParameters2D.Default);

    /// <summary>
    /// Continuous offsets are mathematically affine only for orthogonal/diamond-isometric layouts.
    /// Staggered/hex callers must use WorldToTile because row/column parity is part of the mapping.
    /// </summary>
    public static (double X, double Y) WorldToTileOffset64(Vector2 localWorld, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        Validate(tileSize, projection, parameters);
        if (!float.IsFinite(localWorld.X) || !float.IsFinite(localWorld.Y)) throw new ArgumentOutOfRangeException(nameof(localWorld));
        return projection switch
        {
            TilemapProjectionKind2D.Orthogonal => (localWorld.X / (double)tileSize.X, localWorld.Y / (double)tileSize.Y),
            TilemapProjectionKind2D.IsometricDiamond => InverseIsometricOffset64(localWorld, tileSize),
            _ => throw new NotSupportedException("Staggered/hex tile coordinates are parity-dependent and do not have one affine continuous inverse. Use WorldToTile().")
        };
    }

    public static Vector2 WorldToTileContinuous(Vector2 localWorld, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection)
        => WorldToTileContinuous(localWorld, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default);

    public static Vector2 WorldToTileContinuous(Vector2 localWorld, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        var offset = WorldToTileOffset64(localWorld, tileSize, projection, parameters);
        return new Vector2(ToFiniteFloat(renderOrigin.X + offset.X, nameof(renderOrigin)), ToFiniteFloat(renderOrigin.Y + offset.Y, nameof(renderOrigin)));
    }

    public static TileCoordinate2D WorldToTile(Vector2 localWorld, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection)
        => WorldToTile(localWorld, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default);

    public static TileCoordinate2D WorldToTile(Vector2 localWorld, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        Validate(tileSize, projection, parameters);
        if (!float.IsFinite(localWorld.X) || !float.IsFinite(localWorld.Y)) throw new ArgumentOutOfRangeException(nameof(localWorld));
        if (projection is TilemapProjectionKind2D.Orthogonal or TilemapProjectionKind2D.IsometricDiamond)
        {
            var offset = WorldToTileOffset64(localWorld, tileSize, projection, parameters);
            return new TileCoordinate2D(checked(renderOrigin.X + (long)Math.Floor(offset.X)), checked(renderOrigin.Y + (long)Math.Floor(offset.Y)));
        }

        var best = renderOrigin;
        var bestDistance = double.PositiveInfinity;
        var foundInside = false;
        var stepX = parameters.StaggerAxis == TilemapStaggerAxis2D.X
            ? (projection == TilemapProjectionKind2D.Hexagonal ? (tileSize.X + parameters.HexSideLength) * .5d : tileSize.X * .5d)
            : tileSize.X;
        var stepY = parameters.StaggerAxis == TilemapStaggerAxis2D.Y
            ? (projection == TilemapProjectionKind2D.Hexagonal ? (tileSize.Y + parameters.HexSideLength) * .5d : tileSize.Y * .5d)
            : tileSize.Y;
        var approximateX = checked(renderOrigin.X + (long)Math.Floor(localWorld.X / stepX));
        var approximateY = checked(renderOrigin.Y + (long)Math.Floor(localWorld.Y / stepY));
        for (var oy = -2; oy <= 2; oy++)
        {
            if (!TryOffset(approximateY, oy, out var y)) continue;
            for (var ox = -2; ox <= 2; ox++)
            {
                if (!TryOffset(approximateX, ox, out var x)) continue;
                var tile = new TileCoordinate2D(x, y);
                var topLeft = TileToLocal(tile, renderOrigin, tileSize, projection, parameters);
                var p = localWorld - topLeft;
                var inside = ContainsProjectedTile(p, tileSize, projection, parameters);
                var dx = p.X - tileSize.X * .5d;
                var dy = p.Y - tileSize.Y * .5d;
                var distance = dx * dx + dy * dy;
                if ((inside && !foundInside) || (inside == foundInside && distance < bestDistance))
                {
                    foundInside = inside;
                    bestDistance = distance;
                    best = tile;
                }
            }
        }
        return best;
    }

    public static Vector2 WorldToTileUv(Vector2 localWorld, TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection)
        => WorldToTileUv(localWorld, tile, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default);

    public static Vector2 WorldToTileUv(Vector2 localWorld, TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        if (projection is TilemapProjectionKind2D.Orthogonal or TilemapProjectionKind2D.IsometricDiamond)
        {
            var offset = WorldToTileOffset64(localWorld, tileSize, projection, parameters);
            var tileOffsetX = checked(tile.X - renderOrigin.X);
            var tileOffsetY = checked(tile.Y - renderOrigin.Y);
            return new Vector2(ToFiniteFloat(offset.X - tileOffsetX, nameof(tile)), ToFiniteFloat(offset.Y - tileOffsetY, nameof(tile)));
        }
        var origin = TileToLocal(tile, renderOrigin, tileSize, projection, parameters);
        return new Vector2((localWorld.X - origin.X) / tileSize.X, (localWorld.Y - origin.Y) / tileSize.Y);
    }

    public static RectF2D TileWorldBounds(TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection)
        => TileWorldBounds(tile, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default);

    public static RectF2D TileWorldBounds(TileCoordinate2D tile, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        var origin = TileToLocal(tile, renderOrigin, tileSize, projection, parameters);
        return new RectF2D(origin.X, origin.Y, tileSize.X, tileSize.Y);
    }

    public static void WorldBoundsToTileRange(RectF2D bounds, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection,
        out long minX, out long minY, out long maxX, out long maxY)
        => WorldBoundsToTileRange(bounds, renderOrigin, tileSize, projection, TilemapProjectionParameters2D.Default, out minX, out minY, out maxX, out maxY);

    /// <summary>Returns a conservative integer tile range covering a local-world AABB.</summary>
    public static void WorldBoundsToTileRange(RectF2D bounds, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters,
        out long minX, out long minY, out long maxX, out long maxY)
    {
        Validate(tileSize, projection, parameters);
        if (projection is TilemapProjectionKind2D.StaggeredIsometric or TilemapProjectionKind2D.Hexagonal)
        {
            var a = WorldToTile(new Vector2(bounds.Left, bounds.Top), renderOrigin, tileSize, projection, parameters);
            var b = WorldToTile(new Vector2(bounds.Right, bounds.Top), renderOrigin, tileSize, projection, parameters);
            var c = WorldToTile(new Vector2(bounds.Left, bounds.Bottom), renderOrigin, tileSize, projection, parameters);
            var d = WorldToTile(new Vector2(bounds.Right, bounds.Bottom), renderOrigin, tileSize, projection, parameters);
            minX = SaturatingSubtract(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)), 2);
            minY = SaturatingSubtract(Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)), 2);
            maxX = SaturatingAdd(Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)), 2);
            maxY = SaturatingAdd(Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)), 2);
            return;
        }
        var oa = WorldToTileOffset64(new Vector2(bounds.Left, bounds.Top), tileSize, projection, parameters);
        var ob = WorldToTileOffset64(new Vector2(bounds.Right, bounds.Top), tileSize, projection, parameters);
        var oc = WorldToTileOffset64(new Vector2(bounds.Left, bounds.Bottom), tileSize, projection, parameters);
        var od = WorldToTileOffset64(new Vector2(bounds.Right, bounds.Bottom), tileSize, projection, parameters);
        var minFx = Math.Min(Math.Min(oa.X, ob.X), Math.Min(oc.X, od.X)); var maxFx = Math.Max(Math.Max(oa.X, ob.X), Math.Max(oc.X, od.X));
        var minFy = Math.Min(Math.Min(oa.Y, ob.Y), Math.Min(oc.Y, od.Y)); var maxFy = Math.Max(Math.Max(oa.Y, ob.Y), Math.Max(oc.Y, od.Y));
        var guard = projection == TilemapProjectionKind2D.IsometricDiamond ? 1L : 0L;
        minX = checked(renderOrigin.X + (long)Math.Floor(minFx) - guard); minY = checked(renderOrigin.Y + (long)Math.Floor(minFy) - guard);
        maxX = checked(renderOrigin.X + (long)Math.Floor(maxFx) + guard); maxY = checked(renderOrigin.Y + (long)Math.Floor(maxFy) + guard);
    }

    internal static bool ContainsProjectedTile(Vector2 localPoint, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        if (localPoint.X < 0f || localPoint.Y < 0f || localPoint.X > tileSize.X || localPoint.Y > tileSize.Y) return false;
        if (projection == TilemapProjectionKind2D.StaggeredIsometric)
        {
            var nx = Math.Abs((localPoint.X - tileSize.X * .5d) / (tileSize.X * .5d));
            var ny = Math.Abs((localPoint.Y - tileSize.Y * .5d) / (tileSize.Y * .5d));
            return nx + ny <= 1d + 1e-7d;
        }
        if (projection != TilemapProjectionKind2D.Hexagonal) return true;
        var s = parameters.HexSideLength;
        if (parameters.StaggerAxis == TilemapStaggerAxis2D.X)
        {
            var cut = (tileSize.X - s) * .5f;
            if (localPoint.X >= cut && localPoint.X <= tileSize.X - cut) return true;
            var halfH = tileSize.Y * .5f;
            var normalizedX = localPoint.X < cut ? localPoint.X / cut : (tileSize.X - localPoint.X) / cut;
            return Math.Abs(localPoint.Y - halfH) <= halfH * normalizedX + 1e-5f;
        }
        else
        {
            var cut = (tileSize.Y - s) * .5f;
            if (localPoint.Y >= cut && localPoint.Y <= tileSize.Y - cut) return true;
            var halfW = tileSize.X * .5f;
            var normalizedY = localPoint.Y < cut ? localPoint.Y / cut : (tileSize.Y - localPoint.Y) / cut;
            return Math.Abs(localPoint.X - halfW) <= halfW * normalizedY + 1e-5f;
        }
    }

    private static bool IsStaggered(long coordinate, TilemapStaggerIndex2D index)
        => ((coordinate & 1L) != 0L) == (index == TilemapStaggerIndex2D.Odd);

    private static bool TryOffset(long value, int offset, out long result)
    {
        if (offset > 0 && value > long.MaxValue - offset) { result = 0; return false; }
        if (offset < 0 && value < long.MinValue - offset) { result = 0; return false; }
        result = value + offset;
        return true;
    }

    private static (double X, double Y) InverseIsometricOffset64(Vector2 localWorld, Vector2 tileSize)
    {
        var a = localWorld.X / (tileSize.X * .5d); var b = localWorld.Y / (tileSize.Y * .5d);
        return ((a + b) * .5d, (b - a) * .5d);
    }

    private static float ToFiniteFloat(double value, string parameterName)
    {
        if (!double.IsFinite(value) || value < -float.MaxValue || value > float.MaxValue)
            throw new ArgumentOutOfRangeException(parameterName, "Projected coordinate exceeds the finite float range. Rebase the tilemap render origin before converting to a GPU-facing position.");
        return (float)value;
    }

    private static long SaturatingAdd(long value, int amount) => value > long.MaxValue - amount ? long.MaxValue : value + amount;
    private static long SaturatingSubtract(long value, int amount) => value < long.MinValue + amount ? long.MinValue : value - amount;

    private static void Validate(Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D parameters)
    {
        if (!float.IsFinite(tileSize.X) || !float.IsFinite(tileSize.Y) || tileSize.X <= 0f || tileSize.Y <= 0f) throw new ArgumentOutOfRangeException(nameof(tileSize));
        if (!Enum.IsDefined(projection)) throw new ArgumentOutOfRangeException(nameof(projection));
        parameters.Validate(projection, tileSize);
    }
}
