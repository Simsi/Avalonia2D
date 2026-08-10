using System.Numerics;

namespace Avalonia2D.Render2D.Tilemaps;

public readonly record struct TilemapOriginShift2D(TileCoordinate2D PreviousOrigin, TileCoordinate2D NewOrigin, Vector2 LocalWorldDelta)
{
    public bool Changed => PreviousOrigin != NewOrigin;
}

/// <summary>
/// Maintains a numerically small GPU/local coordinate window over an effectively unbounded long-coordinate tile world.
/// Callers apply LocalWorldDelta to other local-world objects/cameras atomically with the rebase; no hidden global transform
/// mutation is performed by the tilemap itself.
/// </summary>
public sealed class TilemapLargeWorldController2D
{
    private readonly Tilemap2D _tilemap;

    public TilemapLargeWorldController2D(Tilemap2D tilemap, long rebaseThresholdTiles = 4096, int originAlignmentTiles = 256)
    {
        _tilemap = tilemap ?? throw new ArgumentNullException(nameof(tilemap));
        if (rebaseThresholdTiles < 64) throw new ArgumentOutOfRangeException(nameof(rebaseThresholdTiles));
        if (originAlignmentTiles < 1 || (originAlignmentTiles & (originAlignmentTiles - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(originAlignmentTiles), "Origin alignment must be a power of two.");
        RebaseThresholdTiles = rebaseThresholdTiles; OriginAlignmentTiles = originAlignmentTiles;
    }

    public long RebaseThresholdTiles { get; }
    public int OriginAlignmentTiles { get; }

    public bool TryRebase(Vector2 localFocusPoint, out TilemapOriginShift2D shift)
    {
        var oldOrigin = _tilemap.RenderOrigin;
        var focusTile = TilemapProjection2D.WorldToTile(localFocusPoint, oldOrigin, _tilemap.Options.TileSize, _tilemap.Options.Projection, _tilemap.Options.ProjectionParameters);
        var dx = DistanceSaturated(focusTile.X, oldOrigin.X); var dy = DistanceSaturated(focusTile.Y, oldOrigin.Y);
        if (dx < (ulong)RebaseThresholdTiles && dy < (ulong)RebaseThresholdTiles) { shift = new TilemapOriginShift2D(oldOrigin, oldOrigin, Vector2.Zero); return false; }
        var next = new TileCoordinate2D(AlignDown(focusTile.X, OriginAlignmentTiles), AlignDown(focusTile.Y, OriginAlignmentTiles));
        var delta = _tilemap.RebaseRenderOrigin(next); shift = new TilemapOriginShift2D(oldOrigin, next, delta); return true;
    }

    private static long AlignDown(long value, int alignment)
    {
        var remainder = value % alignment; if (remainder < 0) remainder += alignment; return value - remainder;
    }
    private static ulong DistanceSaturated(long a, long b)
    {
        var difference = (decimal)a - b; if (difference < 0) difference = -difference; return difference > ulong.MaxValue ? ulong.MaxValue : (ulong)difference;
    }
}
