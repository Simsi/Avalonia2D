using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Tilemaps;

public readonly record struct SpatialQueryResult2D(int WrittenCount, int MatchCount, int VisitedTiles, bool BudgetExceeded)
{
    public bool Truncated => WrittenCount < MatchCount;
}

public interface ISpatialIndex2D<THit>
{
    bool TryQueryPoint(Vector2 worldPoint, out THit hit);
    SpatialQueryResult2D QueryArea(RectF2D worldBounds, Span<THit> destination, int maximumTileVisits = 65_536);
    bool Raycast(Vector2 origin, Vector2 direction, float maximumDistance, out THit hit, int maximumTileVisits = 65_536);
}

/// <summary>Collision-oriented spatial view over a Tilemap2D. Queries use the same published chunk state as rendering.</summary>
public sealed class TilemapSpatialIndex2D(Tilemap2D tilemap, bool collisionOnly = true) : ISpatialIndex2D<TilemapHit2D>
{
    private readonly Tilemap2D _tilemap = tilemap ?? throw new ArgumentNullException(nameof(tilemap));
    public bool CollisionOnly { get; set; } = collisionOnly;
    public bool AlphaTest { get; set; }

    public bool TryQueryPoint(Vector2 worldPoint, out TilemapHit2D hit)
        => _tilemap.TryQueryPoint(worldPoint, CollisionOnly, AlphaTest, out hit);

    public SpatialQueryResult2D QueryArea(RectF2D worldBounds, Span<TilemapHit2D> destination, int maximumTileVisits = 65_536)
        => _tilemap.QueryArea(worldBounds, destination, CollisionOnly, maximumTileVisits);

    public bool Raycast(Vector2 origin, Vector2 direction, float maximumDistance, out TilemapHit2D hit, int maximumTileVisits = 65_536)
        => _tilemap.Raycast(origin, direction, maximumDistance, CollisionOnly, out hit, maximumTileVisits);
}
