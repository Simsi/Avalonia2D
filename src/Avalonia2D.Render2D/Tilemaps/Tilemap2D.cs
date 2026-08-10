using System.Buffers;
using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Tilemaps;

public sealed record TilemapOptions2D
{
    public int ChunkSize { get; init; } = 32;
    public Vector2 TileSize { get; init; } = new(32f, 32f);
    public TilemapProjectionKind2D Projection { get; init; } = TilemapProjectionKind2D.Orthogonal;
    public TilemapProjectionParameters2D ProjectionParameters { get; init; } = TilemapProjectionParameters2D.Default;

    internal void Validate()
    {
        if (ChunkSize is not (16 or 32 or 64 or 128)) throw new ArgumentOutOfRangeException(nameof(ChunkSize), "ChunkSize must be 16, 32, 64 or 128.");
        if (!float.IsFinite(TileSize.X) || !float.IsFinite(TileSize.Y) || TileSize.X <= 0f || TileSize.Y <= 0f)
            throw new ArgumentOutOfRangeException(nameof(TileSize));
        if (!Enum.IsDefined(Projection)) throw new ArgumentOutOfRangeException(nameof(Projection));
        ProjectionParameters.Validate(Projection, TileSize);
    }
}

public sealed class Tilemap2D
{
    private readonly object _gate = new();
    private readonly Dictionary<int, Layer> _layers = new();
    private readonly Queue<DirtyChunkEntry> _dirtyChunks = new();
    private long _version;
    private long _publicationVersion;
    private int _nextLayerId;
    private TileCoordinate2D _renderOrigin;
    private Layer[] _orderedLayers = Array.Empty<Layer>();
    private bool _layerOrderDirty = true;
    private int _renderLayer;
    private long _renderLayerVersion;

    public Tilemap2D(TileSet2D tileSet, TilemapOptions2D? options = null)
    {
        TileSet = tileSet ?? throw new ArgumentNullException(nameof(tileSet));
        Options = options ?? new TilemapOptions2D();
        Options.Validate();
    }

    public event EventHandler? Changed;
    public TileSet2D TileSet { get; }
    public TilemapOptions2D Options { get; }
    public long Version { get { lock (_gate) return _version; } }
    public int PendingDirtyChunkCount { get { lock (_gate) return _dirtyChunks.Count; } }
    public TileCoordinate2D RenderOrigin { get { lock (_gate) return _renderOrigin; } }
    /// <summary>Global engine render layer for this tilemap. Internal tilemap layers keep their own local order.</summary>
    public int RenderLayer { get { lock (_gate) return _renderLayer; } }
    public long RenderLayerVersion { get { lock (_gate) return _renderLayerVersion; } }

    public void SetRenderLayer(int layer)
    {
        lock (_gate)
        {
            if (_renderLayer == layer) return;
            _renderLayer = layer;
            _renderLayerVersion++;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public int AddLayer(string name, int order = 0, TileChunkMode2D mode = TileChunkMode2D.StaticRetained)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Layer name is required.", nameof(name));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        int id;
        lock (_gate)
        {
            id = checked(++_nextLayerId);
            _layers.Add(id, new Layer(id, name, order, mode));
            _layerOrderDirty = true;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return id;
    }

    public void RemoveLayer(int layerId)
    {
        lock (_gate)
        {
            if (!_layers.Remove(layerId)) throw new KeyNotFoundException($"Tilemap layer {layerId} does not exist.");
            _layerOrderDirty = true;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetLayerVisibility(int layerId, bool visible)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            if (layer.Visible == visible) return;
            layer.Visible = visible;
            layer.Version++;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetLayerOrder(int layerId, int order)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            if (layer.Order == order) return;
            layer.Order = order;
            _layerOrderDirty = true;
            layer.Version++;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetTile(int layerId, long x, long y, TileCell2D cell)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            if (!SetTileLocked(layer, x, y, cell)) return;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Applies many tile mutations under one lock and emits one invalidation event. GPU rebuild still occurs only for dirty chunks after PublishChanges().</summary>
    public int SetTiles(int layerId, ReadOnlySpan<TileWrite2D> writes)
    {
        var changed = 0;
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            for (var i = 0; i < writes.Length; i++)
            {
                ref readonly var write = ref writes[i];
                if (SetTileLocked(layer, write.X, write.Y, write.Cell)) changed++;
            }
        }
        if (changed > 0) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    /// <summary>Replaces one complete chunk under one lock. Intended for chunk streaming/import paths; no per-tile object allocation is required.</summary>
    public int SetChunk(int layerId, TileChunkCoordinate2D coordinate, ReadOnlySpan<TileCell2D> cells)
    {
        var changed = SetChunkCore(layerId, coordinate, cells);
        if (changed > 0) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    /// <summary>Marks a whole chunk empty. The published chunk is retired by the next PublishChanges call so active render leases stay valid.</summary>
    public bool ClearChunk(int layerId, TileChunkCoordinate2D coordinate)
    {
        var changed = ClearChunkCore(layerId, coordinate);
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public TileCell2D GetTile(int layerId, long x, long y)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            var chunkCoord = GetChunkCoordinate(x, y);
            if (!layer.Chunks.TryGetValue(chunkCoord, out var chunk)) return TileCell2D.Empty;
            return chunk.WorkingCells[checked(PositiveModulo(y, Options.ChunkSize) * Options.ChunkSize + PositiveModulo(x, Options.ChunkSize))];
        }
    }

    /// <summary>Publishes only chunks that transitioned to dirty; work is O(K) for K changed chunks rather than O(all resident chunks).</summary>
    public int PublishChanges()
    {
        var published = 0;
        lock (_gate)
        {
            while (_dirtyChunks.Count != 0)
            {
                var entry = _dirtyChunks.Peek();
                if (!_layers.TryGetValue(entry.LayerId, out var layer) ||
                    !layer.Chunks.TryGetValue(entry.Chunk.Coordinate, out var current) ||
                    !ReferenceEquals(current, entry.Chunk) || !entry.Chunk.Dirty)
                {
                    _dirtyChunks.Dequeue();
                    continue;
                }
                // Publish may fail while all triple buffers are leased. Keep the queue head intact so a later call retries it.
                entry.Chunk.Publish();
                _dirtyChunks.Dequeue();
                published++;
                if (entry.Chunk.PendingRemoval) layer.RemoveChunk(entry.Chunk.Coordinate);
            }
            if (published > 0) _publicationVersion++;
        }
        if (published > 0) Changed?.Invoke(this, EventArgs.Empty);
        return published;
    }

    public Vector2 RebaseRenderOrigin(TileCoordinate2D newOrigin)
    {
        Vector2 delta;
        lock (_gate)
        {
            var old = _renderOrigin;
            if (old == newOrigin) return Vector2.Zero;
            delta = TilemapProjection2D.TileToLocal(old, newOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
            _renderOrigin = newOrigin;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return delta;
    }

    /// <summary>
    /// Rebases the floating-point render origin near a local focus point once it drifts farther than the
    /// requested chunk radius. The new origin is chunk-aligned, so resident chunk coordinates and compiled
    /// streaming keys remain stable. Returns the local-space delta callers should apply to camera-relative
    /// state; no scene/tile data is rebuilt.
    /// </summary>
    public bool TryRebaseRenderOriginNear(Vector2 localWorldFocus, int thresholdChunks, out Vector2 localDelta)
    {
        if (!float.IsFinite(localWorldFocus.X) || !float.IsFinite(localWorldFocus.Y)) throw new ArgumentOutOfRangeException(nameof(localWorldFocus));
        if (thresholdChunks < 1 || thresholdChunks > 1_048_576) throw new ArgumentOutOfRangeException(nameof(thresholdChunks));
        TileCoordinate2D origin;
        lock (_gate) origin = _renderOrigin;
        var focusTile = TilemapProjection2D.WorldToTile(localWorldFocus, origin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
        var originChunkX = FloorDiv(origin.X, Options.ChunkSize);
        var originChunkY = FloorDiv(origin.Y, Options.ChunkSize);
        var focusChunkX = FloorDiv(focusTile.X, Options.ChunkSize);
        var focusChunkY = FloorDiv(focusTile.Y, Options.ChunkSize);
        if (WithinChunkThreshold(originChunkX, focusChunkX, thresholdChunks) && WithinChunkThreshold(originChunkY, focusChunkY, thresholdChunks))
        {
            localDelta = Vector2.Zero;
            return false;
        }
        var newOrigin = new TileCoordinate2D(checked(focusChunkX * Options.ChunkSize), checked(focusChunkY * Options.ChunkSize));
        localDelta = RebaseRenderOrigin(newOrigin);
        return true;
    }

    public bool TryQueryPoint(Vector2 localWorldPoint, bool collisionOnly, bool alphaTest, out TilemapHit2D hit)
    {
        if (!float.IsFinite(localWorldPoint.X) || !float.IsFinite(localWorldPoint.Y)) throw new ArgumentOutOfRangeException(nameof(localWorldPoint));
        lock (_gate)
        {
            var tile = TilemapProjection2D.WorldToTile(localWorldPoint, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
            var uv = TilemapProjection2D.WorldToTileUv(localWorldPoint, tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
            return TryCreateTopHitLocked(tile.X, tile.Y, uv, collisionOnly, alphaTest, out hit);
        }
    }

    public SpatialQueryResult2D QueryArea(RectF2D localWorldBounds, Span<TilemapHit2D> destination, bool collisionOnly = false, int maximumTileVisits = 65_536)
    {
        if (localWorldBounds.Width < 0f || localWorldBounds.Height < 0f || !float.IsFinite(localWorldBounds.X) || !float.IsFinite(localWorldBounds.Y) ||
            !float.IsFinite(localWorldBounds.Width) || !float.IsFinite(localWorldBounds.Height)) throw new ArgumentOutOfRangeException(nameof(localWorldBounds));
        if (maximumTileVisits <= 0) throw new ArgumentOutOfRangeException(nameof(maximumTileVisits));
        lock (_gate)
        {
            TilemapProjection2D.WorldBoundsToTileRange(localWorldBounds, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters,
                out var minX, out var minY, out var maxX, out var maxY);
            var minChunkX = FloorDiv(minX, Options.ChunkSize);
            var minChunkY = FloorDiv(minY, Options.ChunkSize);
            var maxChunkX = FloorDiv(maxX, Options.ChunkSize);
            var maxChunkY = FloorDiv(maxY, Options.ChunkSize);
            var written = 0; var matches = 0; var visited = 0;
            EnsureLayerOrderLocked();
            // Iterate only sparse resident chunks intersecting the query. Empty world coordinates are never visited.
            for (var layerIndex = _orderedLayers.Length - 1; layerIndex >= 0; layerIndex--)
            {
                var layer = _orderedLayers[layerIndex];
                if (!layer.Visible) continue;
                for (var rowIndex = layer.FindFirstRow(minChunkY); rowIndex < layer.RowCount; rowIndex++)
                {
                    var cy = layer.RowAt(rowIndex);
                    if (cy > maxChunkY) break;
                    for (var columnIndex = layer.FindFirstColumn(cy, minChunkX); columnIndex < layer.ColumnCount(cy); columnIndex++)
                    {
                        var cx = layer.ColumnAt(cy, columnIndex);
                        if (cx > maxChunkX) break;
                        var chunk = layer.Chunks[new TileChunkCoordinate2D(cx, cy)];
                        if (chunk.PublishedNonEmptyCount == 0) continue;
                        var baseX = checked(cx * Options.ChunkSize);
                        var baseY = checked(cy * Options.ChunkSize);
                        var localMinX = (int)Math.Max(0L, minX - baseX);
                        var localMinY = (int)Math.Max(0L, minY - baseY);
                        var localMaxX = (int)Math.Min(Options.ChunkSize - 1L, maxX - baseX);
                        var localMaxY = (int)Math.Min(Options.ChunkSize - 1L, maxY - baseY);
                        for (var ly = localMinY; ly <= localMaxY; ly++)
                        {
                            for (var lx = localMinX; lx <= localMaxX; lx++)
                            {
                                if (++visited > maximumTileVisits) return new SpatialQueryResult2D(written, matches, maximumTileVisits, true);
                                var cell = chunk.PublishedCells[checked(ly * Options.ChunkSize + lx)];
                                if (cell.IsEmpty || !TileSet.TryGet(cell.TileId, out var definition) || definition is null) continue;
                                if (collisionOnly && !definition.Collision.Solid) continue;
                                var tile = new TileCoordinate2D(checked(baseX + lx), checked(baseY + ly));
                                var bounds = TilemapProjection2D.TileWorldBounds(tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
                                if (bounds.Right < localWorldBounds.Left || bounds.Left > localWorldBounds.Right || bounds.Bottom < localWorldBounds.Top || bounds.Top > localWorldBounds.Bottom) continue;
                                matches++;
                                if (written < destination.Length)
                                    destination[written++] = new TilemapHit2D(layer.Id, tile, cell, definition, new Vector2(.5f), bounds);
                            }
                        }
                    }
                }
            }
            return new SpatialQueryResult2D(written, matches, visited, false);
        }
    }

    public bool Raycast(Vector2 origin, Vector2 direction, float maximumDistance, bool collisionOnly, out TilemapHit2D hit, int maximumTileVisits = 65_536)
    {
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || direction == Vector2.Zero) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!float.IsFinite(maximumDistance) || maximumDistance < 0f) throw new ArgumentOutOfRangeException(nameof(maximumDistance));
        if (maximumTileVisits <= 0) throw new ArgumentOutOfRangeException(nameof(maximumTileVisits));
        direction = Vector2.Normalize(direction);
        lock (_gate)
        {
            if (Options.Projection is TilemapProjectionKind2D.StaggeredIsometric or TilemapProjectionKind2D.Hexagonal)
                return RaycastSparseProjectedLocked(origin, direction, maximumDistance, collisionOnly, out hit, maximumTileVisits);
            // Projection is affine, so DDA in continuous tile coordinates preserves the same world-distance parameter t.
            // This gives exact tile-boundary traversal for both orthogonal and diamond-isometric maps without world-space stepping.
            var gridOrigin = TilemapProjection2D.WorldToTileOffset64(origin, Options.TileSize, Options.Projection);
            // The projection is linear in rebased world space. Transform the unit world direction directly instead
            // of subtracting two large projected points, which would lose precision at large local coordinates.
            var gridDirection = TilemapProjection2D.WorldToTileOffset64(direction, Options.TileSize, Options.Projection);
            var gridDirectionX = gridDirection.X; var gridDirectionY = gridDirection.Y;
            var localCellX = (long)Math.Floor(gridOrigin.X); var localCellY = (long)Math.Floor(gridOrigin.Y);
            var gx = checked(_renderOrigin.X + localCellX); var gy = checked(_renderOrigin.Y + localCellY);
            var stepX = gridDirectionX > 0d ? 1L : gridDirectionX < 0d ? -1L : 0L;
            var stepY = gridDirectionY > 0d ? 1L : gridDirectionY < 0d ? -1L : 0L;
            var nextBoundaryX = localCellX + (stepX > 0 ? 1d : 0d);
            var nextBoundaryY = localCellY + (stepY > 0 ? 1d : 0d);
            var tMaxX = stepX == 0 ? double.PositiveInfinity : (nextBoundaryX - gridOrigin.X) / gridDirectionX;
            var tMaxY = stepY == 0 ? double.PositiveInfinity : (nextBoundaryY - gridOrigin.Y) / gridDirectionY;
            if (tMaxX < 0d) tMaxX = 0d; if (tMaxY < 0d) tMaxY = 0d;
            var tDeltaX = stepX == 0 ? double.PositiveInfinity : 1d / Math.Abs(gridDirectionX);
            var tDeltaY = stepY == 0 ? double.PositiveInfinity : 1d / Math.Abs(gridDirectionY);
            var distance = 0d;
            for (var visited = 0; visited < maximumTileVisits && distance <= maximumDistance; visited++)
            {
                var sample = origin + direction * (float)Math.Min(distance + .0001d, maximumDistance);
                var tile = new TileCoordinate2D(gx, gy);
                var uv = TilemapProjection2D.WorldToTileUv(sample, tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
                if (TryCreateTopHitLocked(gx, gy, uv, collisionOnly, false, out hit)) return true;
                if (tMaxX < tMaxY)
                {
                    distance = tMaxX; tMaxX += tDeltaX;
                    if (!TryStepCoordinate(ref gx, stepX)) break;
                }
                else
                {
                    distance = tMaxY; tMaxY += tDeltaY;
                    if (!TryStepCoordinate(ref gy, stepY)) break;
                }
            }
        }
        hit = default;
        return false;
    }

    private bool RaycastSparseProjectedLocked(Vector2 origin, Vector2 direction, float maximumDistance, bool collisionOnly, out TilemapHit2D hit, int maximumTileVisits)
    {
        var end = origin + direction * maximumDistance;
        var minWX = MathF.Min(origin.X, end.X); var minWY = MathF.Min(origin.Y, end.Y);
        var maxWX = MathF.Max(origin.X, end.X); var maxWY = MathF.Max(origin.Y, end.Y);
        var queryBounds = new RectF2D(minWX, minWY, maxWX - minWX, maxWY - minWY);
        TilemapProjection2D.WorldBoundsToTileRange(queryBounds, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters,
            out var minTileX, out var minTileY, out var maxTileX, out var maxTileY);
        var minChunkX = FloorDiv(minTileX, Options.ChunkSize); var minChunkY = FloorDiv(minTileY, Options.ChunkSize);
        var maxChunkX = FloorDiv(maxTileX, Options.ChunkSize); var maxChunkY = FloorDiv(maxTileY, Options.ChunkSize);
        var bestDistance = double.PositiveInfinity;
        var best = default(TilemapHit2D);
        var visited = 0;
        EnsureLayerOrderLocked();
        for (var layerIndex = _orderedLayers.Length - 1; layerIndex >= 0; layerIndex--)
        {
            var layer = _orderedLayers[layerIndex];
            if (!layer.Visible) continue;
            for (var rowIndex = layer.FindFirstRow(minChunkY); rowIndex < layer.RowCount; rowIndex++)
            {
                var cy = layer.RowAt(rowIndex); if (cy > maxChunkY) break;
                for (var columnIndex = layer.FindFirstColumn(cy, minChunkX); columnIndex < layer.ColumnCount(cy); columnIndex++)
                {
                    var cx = layer.ColumnAt(cy, columnIndex); if (cx > maxChunkX) break;
                    var chunk = layer.Chunks[new TileChunkCoordinate2D(cx, cy)];
                    if (chunk.PublishedNonEmptyCount == 0) continue;
                    var baseX = checked(cx * Options.ChunkSize); var baseY = checked(cy * Options.ChunkSize);
                    for (var i = 0; i < chunk.PublishedCells.Length; i++)
                    {
                        var cell = chunk.PublishedCells[i];
                        if (cell.IsEmpty) continue;
                        if (++visited > maximumTileVisits) { hit = best; return bestDistance <= maximumDistance; }
                        if (!TileSet.TryGet(cell.TileId, out var definition) || definition is null) continue;
                        if (collisionOnly && !definition.Collision.Solid) continue;
                        var tile = new TileCoordinate2D(checked(baseX + i % Options.ChunkSize), checked(baseY + i / Options.ChunkSize));
                        if (!TryIntersectProjectedTile(origin, direction, maximumDistance, tile, out var distance)) continue;
                        if (distance >= bestDistance) continue;
                        var point = origin + direction * (float)distance;
                        var uv = TilemapProjection2D.WorldToTileUv(point, tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
                        var bounds = TilemapProjection2D.TileWorldBounds(tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
                        bestDistance = distance;
                        best = new TilemapHit2D(layer.Id, tile, cell, definition, ApplyInverseTransform(uv, cell.Transform), bounds);
                    }
                }
            }
        }
        hit = best;
        return bestDistance <= maximumDistance;
    }

    private bool TryIntersectProjectedTile(Vector2 rayOrigin, Vector2 rayDirection, float maximumDistance, TileCoordinate2D tile, out double distance)
    {
        var topLeft = TilemapProjection2D.TileToLocal(tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
        var localOrigin = rayOrigin - topLeft;
        if (TilemapProjection2D.ContainsProjectedTile(localOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters))
        {
            distance = 0d;
            return true;
        }
        Span<Vector2> polygon = stackalloc Vector2[6];
        var count = BuildProjectedPolygon(polygon);
        var best = double.PositiveInfinity;
        for (var i = 0; i < count; i++)
        {
            var a = topLeft + polygon[i];
            var b = topLeft + polygon[(i + 1) % count];
            if (!TryRaySegmentIntersection(rayOrigin, rayDirection, a, b, out var t)) continue;
            if (t >= 0d && t <= maximumDistance && t < best) best = t;
        }
        distance = best;
        return double.IsFinite(best);
    }

    private int BuildProjectedPolygon(Span<Vector2> destination)
    {
        var w = Options.TileSize.X; var h = Options.TileSize.Y;
        if (Options.Projection == TilemapProjectionKind2D.StaggeredIsometric)
        {
            destination[0] = new Vector2(w * .5f, 0f); destination[1] = new Vector2(w, h * .5f);
            destination[2] = new Vector2(w * .5f, h); destination[3] = new Vector2(0f, h * .5f);
            return 4;
        }
        var side = Options.ProjectionParameters.HexSideLength;
        if (Options.ProjectionParameters.StaggerAxis == TilemapStaggerAxis2D.X)
        {
            var cut = (w - side) * .5f;
            destination[0] = new Vector2(cut, 0f); destination[1] = new Vector2(w - cut, 0f); destination[2] = new Vector2(w, h * .5f);
            destination[3] = new Vector2(w - cut, h); destination[4] = new Vector2(cut, h); destination[5] = new Vector2(0f, h * .5f);
        }
        else
        {
            var cut = (h - side) * .5f;
            destination[0] = new Vector2(w * .5f, 0f); destination[1] = new Vector2(w, cut); destination[2] = new Vector2(w, h - cut);
            destination[3] = new Vector2(w * .5f, h); destination[4] = new Vector2(0f, h - cut); destination[5] = new Vector2(0f, cut);
        }
        return 6;
    }

    private static bool TryRaySegmentIntersection(Vector2 origin, Vector2 direction, Vector2 a, Vector2 b, out double distance)
    {
        var edge = b - a;
        var denominator = Cross(direction, edge);
        if (Math.Abs(denominator) < 1e-10d) { distance = 0d; return false; }
        var delta = a - origin;
        var t = Cross(delta, edge) / denominator;
        var u = Cross(delta, direction) / denominator;
        if (t < 0d || u < -1e-7d || u > 1d + 1e-7d) { distance = 0d; return false; }
        distance = t;
        return true;
    }

    private static double Cross(Vector2 a, Vector2 b) => (double)a.X * b.Y - (double)a.Y * b.X;

    public bool TryPick(Vector2 localWorldPoint, bool alphaTest, out TilemapHit2D hit)
        => TryQueryPoint(localWorldPoint, collisionOnly: false, alphaTest, out hit);

    internal TilemapRenderSnapshot2D CaptureVisible(RectF2D localWorldBounds)
    {
        lock (_gate)
        {
            TilemapProjection2D.WorldBoundsToTileRange(localWorldBounds, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters, out var minTileX, out var minTileY, out var maxTileX, out var maxTileY);
            var minChunkX = FloorDiv(minTileX, Options.ChunkSize);
            var minChunkY = FloorDiv(minTileY, Options.ChunkSize);
            var maxChunkX = FloorDiv(maxTileX, Options.ChunkSize);
            var maxChunkY = FloorDiv(maxTileY, Options.ChunkSize);
            var chunks = ArrayPool<TilemapChunkSnapshot2D>.Shared.Rent(64);
            var leases = ArrayPool<TileChunkBufferLease2D>.Shared.Rent(64);
            var count = 0;
            EnsureLayerOrderLocked();
            foreach (var layer in _orderedLayers)
            {
                if (!layer.Visible) continue;
                for (var rowIndex = layer.FindFirstRow(minChunkY); rowIndex < layer.RowCount; rowIndex++)
                {
                    var cy = layer.RowAt(rowIndex);
                    if (cy > maxChunkY) break;
                    for (var columnIndex = layer.FindFirstColumn(cy, minChunkX); columnIndex < layer.ColumnCount(cy); columnIndex++)
                    {
                        var cx = layer.ColumnAt(cy, columnIndex);
                        if (cx > maxChunkX) break;
                        var coordinate = new TileChunkCoordinate2D(cx, cy);
                        var chunk = layer.Chunks[coordinate];
                        if (count == chunks.Length)
                        {
                            var grownChunks = ArrayPool<TilemapChunkSnapshot2D>.Shared.Rent(checked(chunks.Length * 2));
                            var grownLeases = ArrayPool<TileChunkBufferLease2D>.Shared.Rent(checked(leases.Length * 2));
                            Array.Copy(chunks, grownChunks, count);
                            Array.Copy(leases, grownLeases, count);
                            ArrayPool<TilemapChunkSnapshot2D>.Shared.Return(chunks);
                            ArrayPool<TileChunkBufferLease2D>.Shared.Return(leases);
                            chunks = grownChunks; leases = grownLeases;
                        }
                        var bufferIndex = chunk.AcquirePublishedBuffer();
                        chunks[count] = new TilemapChunkSnapshot2D(layer.Id, layer.Order, layer.Mode, coordinate, chunk.Buffers[bufferIndex], chunk.PublishedNonEmptyCount, chunk.PublishedVersion);
                        leases[count] = new TileChunkBufferLease2D(chunk, bufferIndex);
                        count++;
                    }
                }
            }
            return new TilemapRenderSnapshot2D(chunks, leases, count, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters, Options.ChunkSize, _publicationVersion);
        }
    }

    public TileChunkInfo2D[] CaptureChunks()
    {
        lock (_gate)
        {
            return _layers.Values.SelectMany(layer => layer.Chunks.Values.Select(chunk => new TileChunkInfo2D(layer.Id, layer.Order, layer.Mode, chunk.Coordinate, chunk.NonEmptyCount, chunk.Version))).ToArray();
        }
    }

    /// <summary>Captures stable authoring metadata for every tile layer in deterministic id order.</summary>
    public TilemapLayerInfo2D[] CaptureLayers()
    {
        lock (_gate)
            return _layers.Values.OrderBy(static layer => layer.Id)
                .Select(static layer => new TilemapLayerInfo2D(layer.Id, layer.Name, layer.Order, layer.Mode, layer.Visible, layer.Version))
                .ToArray();
    }

    /// <summary>Copies one complete working chunk for serialization/tooling. The returned array is detached from retained render buffers.</summary>
    public TilemapChunkData2D CaptureChunk(int layerId, TileChunkCoordinate2D coordinate)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            if (!layer.Chunks.TryGetValue(coordinate, out var chunk)) throw new KeyNotFoundException($"Tilemap chunk {coordinate} does not exist in layer {layerId}.");
            var cells = new TileCell2D[chunk.WorkingCells.Length];
            Array.Copy(chunk.WorkingCells, cells, cells.Length);
            return new TilemapChunkData2D { LayerId = layerId, Coordinate = coordinate, Cells = cells, Version = chunk.Version };
        }
    }

    private static bool TryStepCoordinate(ref long coordinate, long step)
    {
        if (step == 0) return true;
        if ((step > 0 && coordinate == long.MaxValue) || (step < 0 && coordinate == long.MinValue)) return false;
        coordinate += step;
        return true;
    }

    private bool TryCreateTopHitLocked(long globalX, long globalY, Vector2 localUv, bool collisionOnly, bool alphaTest, out TilemapHit2D hit)
    {
        EnsureLayerOrderLocked();
        for (var layerIndex = _orderedLayers.Length - 1; layerIndex >= 0; layerIndex--)
            if (TryCreateHitLocked(_orderedLayers[layerIndex], globalX, globalY, localUv, collisionOnly, alphaTest, out hit)) return true;
        hit = default;
        return false;
    }

    private bool TryCreateHitLocked(Layer layer, long globalX, long globalY, Vector2 localUv, bool collisionOnly, bool alphaTest, out TilemapHit2D hit)
    {
        hit = default;
        if (!layer.Visible) return false;
        var chunkCoord = GetChunkCoordinate(globalX, globalY);
        if (!layer.Chunks.TryGetValue(chunkCoord, out var chunk)) return false;
        var cell = chunk.PublishedCells[checked(PositiveModulo(globalY, Options.ChunkSize) * Options.ChunkSize + PositiveModulo(globalX, Options.ChunkSize))];
        if (cell.IsEmpty || !TileSet.TryGet(cell.TileId, out var definition) || definition is null) return false;
        if (collisionOnly && !definition.Collision.Solid) return false;
        var uv = ApplyInverseTransform(localUv, cell.Transform);
        if (alphaTest && definition.AlphaMask is { } mask && !mask.Hit(uv.X, uv.Y)) return false;
        var tile = new TileCoordinate2D(globalX, globalY);
        var bounds = TilemapProjection2D.TileWorldBounds(tile, _renderOrigin, Options.TileSize, Options.Projection, Options.ProjectionParameters);
        hit = new TilemapHit2D(layer.Id, tile, cell, definition, uv, bounds);
        return true;
    }

    private static float PositiveFraction(float value)
    {
        var floor = MathF.Floor(value);
        return value - floor;
    }

    private void EnsureLayerOrderLocked()
    {
        if (!_layerOrderDirty) return;
        _orderedLayers = _layers.Values.ToArray();
        Array.Sort(_orderedLayers, static (a, b) =>
        {
            var order = a.Order.CompareTo(b.Order);
            return order != 0 ? order : a.Id.CompareTo(b.Id);
        });
        _layerOrderDirty = false;
    }

    private bool SetTileLocked(Layer layer, long x, long y, TileCell2D cell)
    {
        if (!cell.IsEmpty && !TileSet.TryGet(cell.TileId, out _)) throw new KeyNotFoundException($"Tile id {cell.TileId} is not defined.");
        var chunkCoord = GetChunkCoordinate(x, y);
        if (!layer.Chunks.TryGetValue(chunkCoord, out var chunk))
        {
            if (cell.IsEmpty) return false;
            chunk = new Chunk(chunkCoord, Options.ChunkSize);
            layer.AddChunk(chunk);
        }
        var localX = PositiveModulo(x, Options.ChunkSize);
        var localY = PositiveModulo(y, Options.ChunkSize);
        var index = checked(localY * Options.ChunkSize + localX);
        var previous = chunk.WorkingCells[index];
        if (previous == cell) return false;
        chunk.WorkingCells[index] = cell;
        if (previous.IsEmpty && !cell.IsEmpty) chunk.NonEmptyCount++;
        else if (!previous.IsEmpty && cell.IsEmpty) chunk.NonEmptyCount--;
        chunk.Version++; chunk.PendingRemoval = chunk.NonEmptyCount == 0;
        MarkChunkDirtyLocked(layer, chunk);
        layer.Version++; _version++;
        return true;
    }

    internal int SetChunkForStreaming(int layerId, TileChunkCoordinate2D coordinate, ReadOnlySpan<TileCell2D> cells)
        => SetChunkCore(layerId, coordinate, cells);

    internal bool ClearChunkForStreaming(int layerId, TileChunkCoordinate2D coordinate)
        => ClearChunkCore(layerId, coordinate);

    private int SetChunkCore(int layerId, TileChunkCoordinate2D coordinate, ReadOnlySpan<TileCell2D> cells)
    {
        var requiredLength = checked(Options.ChunkSize * Options.ChunkSize);
        if (cells.Length != requiredLength) throw new ArgumentException($"Chunk data must contain exactly {requiredLength} cells.", nameof(cells));
        var changed = 0;
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            var nonEmpty = 0;
            for (var i = 0; i < cells.Length; i++)
            {
                ref readonly var cell = ref cells[i];
                if (cell.IsEmpty) continue;
                if (!TileSet.TryGet(cell.TileId, out _)) throw new KeyNotFoundException($"Tile id {cell.TileId} is not defined.");
                nonEmpty++;
            }

            if (!layer.Chunks.TryGetValue(coordinate, out var chunk))
            {
                if (nonEmpty == 0) return 0;
                chunk = new Chunk(coordinate, Options.ChunkSize);
                layer.AddChunk(chunk);
            }

            for (var i = 0; i < cells.Length; i++) if (chunk.WorkingCells[i] != cells[i]) changed++;
            if (changed == 0) return 0;
            cells.CopyTo(chunk.WorkingCells);
            chunk.NonEmptyCount = nonEmpty;
            chunk.Version++;
            chunk.PendingRemoval = nonEmpty == 0;
            MarkChunkDirtyLocked(layer, chunk);
            layer.Version++;
            _version++;
        }
        return changed;
    }

    private bool ClearChunkCore(int layerId, TileChunkCoordinate2D coordinate)
    {
        lock (_gate)
        {
            var layer = RequireLayer(layerId);
            if (!layer.Chunks.TryGetValue(coordinate, out var chunk) || chunk.NonEmptyCount == 0) return false;
            Array.Clear(chunk.WorkingCells);
            chunk.NonEmptyCount = 0;
            chunk.Version++;
            chunk.PendingRemoval = true;
            MarkChunkDirtyLocked(layer, chunk);
            layer.Version++;
            _version++;
            return true;
        }
    }

    private void MarkChunkDirtyLocked(Layer layer, Chunk chunk)
    {
        if (chunk.Dirty) return;
        chunk.Dirty = true;
        _dirtyChunks.Enqueue(new DirtyChunkEntry(layer.Id, chunk));
    }

    private readonly record struct DirtyChunkEntry(int LayerId, Chunk Chunk);

    private Layer RequireLayer(int layerId) => _layers.TryGetValue(layerId, out var layer) ? layer : throw new KeyNotFoundException($"Tilemap layer {layerId} does not exist.");
    private TileChunkCoordinate2D GetChunkCoordinate(long x, long y) => new(FloorDiv(x, Options.ChunkSize), FloorDiv(y, Options.ChunkSize));
    private static int PositiveModulo(long value, int divisor) { var r = value % divisor; return (int)(r < 0 ? r + divisor : r); }
    private static long FloorDiv(long value, int divisor) { var q = value / divisor; var r = value % divisor; return r < 0 ? q - 1 : q; }
    private static bool WithinChunkThreshold(long a, long b, int threshold)
        => Int128.Abs((Int128)a - b) <= threshold;
    private static Vector2 ApplyInverseTransform(Vector2 uv, TileTransformFlags2D flags)
    {
        // Rendering applies diagonal transpose first, then X/Y flips. Inverse order is required for hit testing.
        if ((flags & TileTransformFlags2D.FlipX) != 0) uv.X = 1f - uv.X;
        if ((flags & TileTransformFlags2D.FlipY) != 0) uv.Y = 1f - uv.Y;
        if ((flags & TileTransformFlags2D.FlipDiagonal) != 0) uv = new Vector2(1f - uv.Y, 1f - uv.X);
        return uv;
    }

    private sealed class Layer
    {
        private readonly List<long> _rowKeys = new();
        private readonly Dictionary<long, List<long>> _columnsByRow = new();
        public Layer(int id, string name, int order, TileChunkMode2D mode) { Id = id; Name = name; Order = order; Mode = mode; }
        public int Id;
        public string Name;
        public int Order;
        public TileChunkMode2D Mode;
        public bool Visible = true;
        public long Version;
        public Dictionary<TileChunkCoordinate2D, Chunk> Chunks = new();
        public int RowCount => _rowKeys.Count;
        public long RowAt(int index) => _rowKeys[index];
        public int ColumnCount(long row) => _columnsByRow.TryGetValue(row, out var columns) ? columns.Count : 0;
        public long ColumnAt(long row, int index) => _columnsByRow[row][index];
        public int FindFirstRow(long minimum) => LowerBound(_rowKeys, minimum);
        public int FindFirstColumn(long row, long minimum) => _columnsByRow.TryGetValue(row, out var columns) ? LowerBound(columns, minimum) : 0;
        public void AddChunk(Chunk chunk)
        {
            Chunks.Add(chunk.Coordinate, chunk);
            if (!_columnsByRow.TryGetValue(chunk.Coordinate.Y, out var columns))
            {
                columns = new List<long>(8);
                _columnsByRow.Add(chunk.Coordinate.Y, columns);
                _rowKeys.Insert(LowerBound(_rowKeys, chunk.Coordinate.Y), chunk.Coordinate.Y);
            }
            columns.Insert(LowerBound(columns, chunk.Coordinate.X), chunk.Coordinate.X);
        }
        public void RemoveChunk(TileChunkCoordinate2D coordinate)
        {
            if (!Chunks.Remove(coordinate)) return;
            if (!_columnsByRow.TryGetValue(coordinate.Y, out var columns)) return;
            var columnIndex = columns.BinarySearch(coordinate.X);
            if (columnIndex >= 0) columns.RemoveAt(columnIndex);
            if (columns.Count != 0) return;
            _columnsByRow.Remove(coordinate.Y);
            var rowIndex = _rowKeys.BinarySearch(coordinate.Y);
            if (rowIndex >= 0) _rowKeys.RemoveAt(rowIndex);
        }
        private static int LowerBound(List<long> values, long target)
        {
            var low = 0; var high = values.Count;
            while (low < high)
            {
                var middle = low + ((high - low) >> 1);
                if (values[middle] < target) low = middle + 1; else high = middle;
            }
            return low;
        }
    }

    internal sealed class Chunk
    {
        public Chunk(TileChunkCoordinate2D coordinate, int size)
        {
            Coordinate = coordinate;
            var length = checked(size * size);
            Buffers = [new TileCell2D[length], new TileCell2D[length], new TileCell2D[length]];
            PublishedIndex = 0;
            WorkingIndex = 1;
        }
        public TileChunkCoordinate2D Coordinate;
        public TileCell2D[][] Buffers;
        public int[] Readers = new int[3];
        public int PublishedIndex;
        public int WorkingIndex;
        public TileCell2D[] WorkingCells => Buffers[WorkingIndex];
        public TileCell2D[] PublishedCells => Buffers[PublishedIndex];
        public int NonEmptyCount;
        public int PublishedNonEmptyCount;
        public long Version;
        public long PublishedVersion;
        public bool Dirty;
        public bool PendingRemoval;

        public int AcquirePublishedBuffer() { var index = PublishedIndex; Interlocked.Increment(ref Readers[index]); return index; }
        public void ReleaseBuffer(int index)
        {
            if ((uint)index >= 3u || Interlocked.Decrement(ref Readers[index]) < 0) throw new InvalidOperationException("Tile chunk publication lease is unbalanced.");
        }
        public void Publish()
        {
            var nextPublished = WorkingIndex;
            var nextWorking = -1;
            for (var i = 0; i < 3; i++)
            {
                if (i == nextPublished || Volatile.Read(ref Readers[i]) != 0) continue;
                nextWorking = i;
                break;
            }
            if (nextWorking < 0) throw new InvalidOperationException("All tile chunk publication buffers are leased; renderer must release snapshots before another publication.");
            PublishedIndex = nextPublished;
            PublishedVersion = Version;
            PublishedNonEmptyCount = NonEmptyCount;
            Array.Copy(Buffers[PublishedIndex], Buffers[nextWorking], Buffers[PublishedIndex].Length);
            WorkingIndex = nextWorking;
            Dirty = false;
        }
    }
}

public readonly record struct TileChunkInfo2D(int LayerId, int LayerOrder, TileChunkMode2D Mode, TileChunkCoordinate2D Coordinate, int TileCount, long Version);
internal readonly record struct TilemapChunkSnapshot2D(int LayerId, int LayerOrder, TileChunkMode2D Mode, TileChunkCoordinate2D Coordinate, TileCell2D[] Cells, int TileCount, long Version);
internal readonly record struct TileChunkBufferLease2D(Tilemap2D.Chunk Chunk, int BufferIndex);
internal ref struct TilemapRenderSnapshot2D
{
    private TilemapChunkSnapshot2D[]? _chunks;
    private TileChunkBufferLease2D[]? _leases;
    public TilemapRenderSnapshot2D(TilemapChunkSnapshot2D[] chunks, TileChunkBufferLease2D[] leases, int count, TileCoordinate2D renderOrigin, Vector2 tileSize, TilemapProjectionKind2D projection, TilemapProjectionParameters2D projectionParameters, int chunkSize, long version)
    { _chunks = chunks; _leases = leases; Count = count; RenderOrigin = renderOrigin; TileSize = tileSize; Projection = projection; ProjectionParameters = projectionParameters; ChunkSize = chunkSize; Version = version; }
    public int Count { get; }
    public ReadOnlySpan<TilemapChunkSnapshot2D> Chunks => _chunks is null ? ReadOnlySpan<TilemapChunkSnapshot2D>.Empty : _chunks.AsSpan(0, Count);
    public TileCoordinate2D RenderOrigin { get; }
    public Vector2 TileSize { get; }
    public TilemapProjectionKind2D Projection { get; }
    public TilemapProjectionParameters2D ProjectionParameters { get; }
    public int ChunkSize { get; }
    public long Version { get; }
    public void Dispose()
    {
        var chunks = _chunks;
        var leases = _leases;
        _chunks = null; _leases = null;
        if (leases is not null)
        {
            for (var i = 0; i < Count; i++) leases[i].Chunk.ReleaseBuffer(leases[i].BufferIndex);
            ArrayPool<TileChunkBufferLease2D>.Shared.Return(leases, clearArray: true);
        }
        if (chunks is not null) ArrayPool<TilemapChunkSnapshot2D>.Shared.Return(chunks, clearArray: true);
    }
}
