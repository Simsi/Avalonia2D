using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;

namespace Avalonia2D.Render2D.Tilemaps;

public sealed record TiledTilemapImportOptions2D
{
    public int ChunkSize { get; init; } = 32;
    public bool PublishAfterImport { get; init; } = true;
}

public readonly record struct TiledTilesetReference2D(int FirstGid, string Source, string Name = "");
public readonly record struct TiledObject2D(long Id, string Name, string Type, double X, double Y, double Width, double Height, double Rotation, bool Visible, uint? Gid, string Template);
public sealed record TiledObjectLayer2D(string Name, int Order, bool Visible, TiledObject2D[] Objects);
public sealed record TiledImageLayer2D(string Name, int Order, bool Visible, string ImageSource, float Opacity, double OffsetX, double OffsetY);

public readonly record struct TiledTilemapImportResult2D(
    Tilemap2D Tilemap,
    int ImportedLayers,
    int ImportedTiles,
    IReadOnlyList<TiledTilesetReference2D>? Tilesets = null,
    IReadOnlyList<TiledObjectLayer2D>? ObjectLayers = null,
    IReadOnlyList<TiledImageLayer2D>? ImageLayers = null);

/// <summary>
/// Imports orthogonal, diamond-isometric, staggered-isometric and hexagonal Tiled JSON maps, including infinite-map chunks,
/// object/image layer metadata, external tileset references, base64 zlib/gzip payloads and standard H/V/diagonal GID flags.
/// Tile definitions must already exist in TileSet2D using global Tiled GIDs; external tileset references are retained for an offline/tooling resolver.
/// </summary>
public static class TiledJsonTilemapImporter2D
{
    private const uint FlipHorizontal = 0x8000_0000u;
    private const uint FlipVertical = 0x4000_0000u;
    private const uint FlipDiagonal = 0x2000_0000u;
    private const uint RotateHex120 = 0x1000_0000u;
    private const uint IdMask = 0x0FFF_FFFFu;

    public static TiledTilemapImportResult2D Import(ReadOnlySpan<byte> utf8Json, TileSet2D tileSet, TiledTilemapImportOptions2D? options = null)
    {
        ArgumentNullException.ThrowIfNull(tileSet);
        options ??= new TiledTilemapImportOptions2D();
        // JsonDocument's stable .NET 8 overload accepts ReadOnlyMemory<byte> rather than
        // ReadOnlySpan<byte>. Import is deliberately off the render hot path, so one
        // bounded materialization here is preferable to exposing framework-specific
        // overload assumptions in the public importer contract.
        using var document = JsonDocument.Parse(utf8Json.ToArray());
        var root = document.RootElement;
        var orientation = root.TryGetProperty("orientation", out var orientationElement) ? orientationElement.GetString() : "orthogonal";
        var projection = orientation?.ToLowerInvariant() switch
        {
            null or "orthogonal" => TilemapProjectionKind2D.Orthogonal,
            "isometric" => TilemapProjectionKind2D.IsometricDiamond,
            "staggered" => TilemapProjectionKind2D.StaggeredIsometric,
            "hexagonal" => TilemapProjectionKind2D.Hexagonal,
            _ => throw new NotSupportedException($"Tiled orientation '{orientation}' is not supported.")
        };
        var tileWidth = RequiredPositiveInt(root, "tilewidth");
        var tileHeight = RequiredPositiveInt(root, "tileheight");
        var projectionParameters = ReadProjectionParameters(root, projection, tileWidth, tileHeight);
        var map = new Tilemap2D(tileSet, new TilemapOptions2D
        {
            ChunkSize = options.ChunkSize, TileSize = new(tileWidth, tileHeight), Projection = projection, ProjectionParameters = projectionParameters
        });
        var state = new ImportState(map);
        ImportTilesets(root, state);
        if (root.TryGetProperty("layers", out var layers) && layers.ValueKind == JsonValueKind.Array)
            ImportLayers(layers, state, 0);
        if (options.PublishAfterImport) map.PublishChanges();
        return new TiledTilemapImportResult2D(map, state.LayerCount, state.TileCount, state.Tilesets.ToArray(), state.ObjectLayers.ToArray(), state.ImageLayers.ToArray());
    }

    private static void ImportLayers(JsonElement layers, ImportState state, int orderBase)
    {
        var order = orderBase;
        foreach (var layer in layers.EnumerateArray())
        {
            var type = layer.TryGetProperty("type", out var typeElement) ? typeElement.GetString() : null;
            if (string.Equals(type, "group", StringComparison.OrdinalIgnoreCase))
            {
                if (layer.TryGetProperty("layers", out var children) && children.ValueKind == JsonValueKind.Array)
                    ImportLayers(children, state, checked(order * 1024));
                order++;
                continue;
            }
            if (string.Equals(type, "objectgroup", StringComparison.OrdinalIgnoreCase))
            {
                ImportObjectLayer(layer, state, order);
                order++;
                continue;
            }
            if (string.Equals(type, "imagelayer", StringComparison.OrdinalIgnoreCase))
            {
                ImportImageLayer(layer, state, order);
                order++;
                continue;
            }
            if (!string.Equals(type, "tilelayer", StringComparison.OrdinalIgnoreCase)) { order++; continue; }
            var name = layer.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var layerId = state.Map.AddLayer(string.IsNullOrWhiteSpace(name) ? $"Layer {state.LayerCount + 1}" : name!, order);
            state.LayerCount++;
            if (layer.TryGetProperty("visible", out var visibleElement) && visibleElement.ValueKind is JsonValueKind.False)
                state.Map.SetLayerVisibility(layerId, false);
            if (layer.TryGetProperty("chunks", out var chunks) && chunks.ValueKind == JsonValueKind.Array)
                ImportChunks(layerId, layer, chunks, state);
            else
                ImportFiniteLayer(layerId, layer, state);
            order++;
        }
    }

    private static void ImportChunks(int layerId, JsonElement layer, JsonElement chunks, ImportState state)
    {
        foreach (var chunk in chunks.EnumerateArray())
        {
            var x = RequiredInt(chunk, "x"); var y = RequiredInt(chunk, "y");
            var width = RequiredPositiveInt(chunk, "width"); var height = RequiredPositiveInt(chunk, "height");
            if (!chunk.TryGetProperty("data", out var data)) throw new InvalidDataException("Tiled chunk is missing tile data.");
            ImportData(layerId, x, y, width, height, data, layer, state);
        }
    }

    private static void ImportFiniteLayer(int layerId, JsonElement layer, ImportState state)
    {
        if (!layer.TryGetProperty("data", out var data)) return;
        var width = RequiredPositiveInt(layer, "width"); var height = RequiredPositiveInt(layer, "height");
        var x = layer.TryGetProperty("x", out var xElement) ? xElement.GetInt64() : 0L;
        var y = layer.TryGetProperty("y", out var yElement) ? yElement.GetInt64() : 0L;
        ImportData(layerId, x, y, width, height, data, layer, state);
    }

    private static void ImportData(int layerId, long baseX, long baseY, int width, int height, JsonElement data, JsonElement layer, ImportState state)
    {
        var expected = checked(width * height);
        if (data.ValueKind == JsonValueKind.Array)
        {
            if (data.GetArrayLength() != expected) throw new InvalidDataException($"Tiled layer data has {data.GetArrayLength()} entries but {expected} were expected.");
            var writes = new TileWrite2D[Math.Min(expected, 4096)]; var writeCount = 0; var index = 0;
            foreach (var gidElement in data.EnumerateArray())
            {
                WriteGid(layerId, baseX, baseY, width, gidElement.GetUInt32(), index++, writes, ref writeCount, state);
            }
            Flush(layerId, writes, ref writeCount, state);
            return;
        }
        if (data.ValueKind != JsonValueKind.String) throw new NotSupportedException("Tiled tile data must be a JSON array or base64 string.");
        var encoding = layer.TryGetProperty("encoding", out var encodingElement) ? encodingElement.GetString() : null;
        if (!string.Equals(encoding, "base64", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"Tiled string encoding '{encoding ?? "<none>"}' is unsupported; use base64 or JSON arrays.");
        var compression = layer.TryGetProperty("compression", out var compressionElement) ? compressionElement.GetString() : null;
        var bytes = DecodeBase64(data.GetString()!, compression, checked(expected * sizeof(uint)));
        var buffered = new TileWrite2D[Math.Min(expected, 4096)]; var count = 0;
        for (var index = 0; index < expected; index++)
        {
            var raw = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(index * sizeof(uint), sizeof(uint)));
            WriteGid(layerId, baseX, baseY, width, raw, index, buffered, ref count, state);
        }
        Flush(layerId, buffered, ref count, state);
    }

    private static byte[] DecodeBase64(string encoded, string? compression, int expectedBytes)
    {
        byte[] source;
        try { source = Convert.FromBase64String(encoded); }
        catch (FormatException exception) { throw new InvalidDataException("Tiled base64 tile payload is invalid.", exception); }
        if (string.IsNullOrWhiteSpace(compression))
        {
            if (source.Length != expectedBytes) throw new InvalidDataException($"Tiled base64 payload contains {source.Length} bytes; expected {expectedBytes}.");
            return source;
        }
        using var input = new MemoryStream(source, writable: false);
        using Stream decoder = compression.ToLowerInvariant() switch
        {
            "zlib" => new ZLibStream(input, CompressionMode.Decompress, leaveOpen: false),
            "gzip" => new GZipStream(input, CompressionMode.Decompress, leaveOpen: false),
            "zstd" => throw new NotSupportedException("Tiled zstd payloads require an offline importer/plugin; the runtime does not ship a native/WASM zstd dependency."),
            var other => throw new NotSupportedException($"Tiled compression '{other}' is unsupported.")
        };
        var output = new byte[expectedBytes]; var offset = 0;
        while (offset < output.Length)
        {
            var read = decoder.Read(output, offset, output.Length - offset); if (read == 0) break; offset += read;
        }
        if (offset != output.Length || decoder.ReadByte() != -1)
            throw new InvalidDataException($"Tiled decompressed payload length does not match the expected {expectedBytes} bytes.");
        return output;
    }

    private static void WriteGid(int layerId, long baseX, long baseY, int width, uint raw, int index, TileWrite2D[] writes, ref int writeCount, ImportState state)
    {
        if (raw == 0) return;
        var hexagonal = state.Map.Options.Projection == TilemapProjectionKind2D.Hexagonal;
        if (hexagonal && (raw & (FlipDiagonal | RotateHex120)) != 0)
            throw new NotSupportedException("Tiled per-tile 60/120-degree hex rotation requires the upcoming generalized tile-transform ABI; map-level hexagonal projection itself is supported.");
        var id = raw & IdMask; if (id > int.MaxValue) throw new InvalidDataException($"Tiled GID {id} exceeds the TileId range.");
        var flags = TileTransformFlags2D.None;
        if ((raw & FlipHorizontal) != 0) flags |= TileTransformFlags2D.FlipX;
        if ((raw & FlipVertical) != 0) flags |= TileTransformFlags2D.FlipY;
        if (!hexagonal && (raw & FlipDiagonal) != 0) flags |= TileTransformFlags2D.FlipDiagonal;
        if (writeCount == writes.Length) Flush(layerId, writes, ref writeCount, state);
        var localX = index % width; var localY = index / width;
        writes[writeCount++] = new TileWrite2D(checked(baseX + localX), checked(baseY + localY), new TileCell2D((int)id, flags));
    }

    private static void Flush(int layerId, TileWrite2D[] writes, ref int writeCount, ImportState state)
    {
        if (writeCount <= 0) return;
        state.TileCount += state.Map.SetTiles(layerId, writes.AsSpan(0, writeCount)); writeCount = 0;
    }

    private static TilemapProjectionParameters2D ReadProjectionParameters(JsonElement root, TilemapProjectionKind2D projection, int tileWidth, int tileHeight)
    {
        if (projection is not (TilemapProjectionKind2D.StaggeredIsometric or TilemapProjectionKind2D.Hexagonal)) return default;
        var axisText = root.TryGetProperty("staggeraxis", out var axisElement) ? axisElement.GetString() : "y";
        var indexText = root.TryGetProperty("staggerindex", out var indexElement) ? indexElement.GetString() : "odd";
        var axis = axisText?.ToLowerInvariant() switch { "x" => TilemapStaggerAxis2D.X, "y" => TilemapStaggerAxis2D.Y, _ => throw new InvalidDataException($"Invalid Tiled staggeraxis '{axisText}'.") };
        var staggerIndex = indexText?.ToLowerInvariant() switch { "odd" => TilemapStaggerIndex2D.Odd, "even" => TilemapStaggerIndex2D.Even, _ => throw new InvalidDataException($"Invalid Tiled staggerindex '{indexText}'.") };
        var side = 0f;
        if (projection == TilemapProjectionKind2D.Hexagonal)
        {
            if (!root.TryGetProperty("hexsidelength", out var sideElement) || !sideElement.TryGetSingle(out side))
                throw new InvalidDataException("Hexagonal Tiled maps require hexsidelength.");
        }
        return new TilemapProjectionParameters2D(axis, staggerIndex, side);
    }

    private static void ImportTilesets(JsonElement root, ImportState state)
    {
        if (!root.TryGetProperty("tilesets", out var tilesets) || tilesets.ValueKind != JsonValueKind.Array) return;
        foreach (var tileset in tilesets.EnumerateArray())
        {
            var firstGid64 = RequiredInt(tileset, "firstgid");
            if (firstGid64 <= 0 || firstGid64 > int.MaxValue) throw new InvalidDataException("Tiled firstgid must fit positive Int32.");
            var source = tileset.TryGetProperty("source", out var sourceElement) ? sourceElement.GetString() ?? string.Empty : string.Empty;
            var name = tileset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
            state.Tilesets.Add(new TiledTilesetReference2D((int)firstGid64, source, name));
        }
    }

    private static void ImportObjectLayer(JsonElement layer, ImportState state, int order)
    {
        var name = layer.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? $"Objects {state.ObjectLayers.Count + 1}" : $"Objects {state.ObjectLayers.Count + 1}";
        var visible = !layer.TryGetProperty("visible", out var visibleElement) || visibleElement.ValueKind != JsonValueKind.False;
        if (!layer.TryGetProperty("objects", out var objects) || objects.ValueKind != JsonValueKind.Array)
        {
            state.ObjectLayers.Add(new TiledObjectLayer2D(name, order, visible, Array.Empty<TiledObject2D>()));
            return;
        }
        var output = new TiledObject2D[objects.GetArrayLength()];
        var index = 0;
        foreach (var item in objects.EnumerateArray())
        {
            var id = item.TryGetProperty("id", out var idElement) && idElement.TryGetInt64(out var idValue) ? idValue : 0L;
            var objectName = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var type = item.TryGetProperty("type", out var t) ? t.GetString() ?? string.Empty : string.Empty;
            var x = ReadDouble(item, "x"); var y = ReadDouble(item, "y");
            var width = ReadDouble(item, "width"); var height = ReadDouble(item, "height");
            var rotation = ReadDouble(item, "rotation");
            var objectVisible = !item.TryGetProperty("visible", out var ov) || ov.ValueKind != JsonValueKind.False;
            uint? gid = item.TryGetProperty("gid", out var gidElement) && gidElement.TryGetUInt32(out var gidValue) ? gidValue : null;
            var template = item.TryGetProperty("template", out var templateElement) ? templateElement.GetString() ?? string.Empty : string.Empty;
            output[index++] = new TiledObject2D(id, objectName, type, x, y, width, height, rotation, objectVisible, gid, template);
        }
        state.ObjectLayers.Add(new TiledObjectLayer2D(name, order, visible, output));
    }

    private static void ImportImageLayer(JsonElement layer, ImportState state, int order)
    {
        var name = layer.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? $"Image {state.ImageLayers.Count + 1}" : $"Image {state.ImageLayers.Count + 1}";
        var visible = !layer.TryGetProperty("visible", out var visibleElement) || visibleElement.ValueKind != JsonValueKind.False;
        var image = layer.TryGetProperty("image", out var imageElement) ? imageElement.GetString() ?? string.Empty : string.Empty;
        var opacity = layer.TryGetProperty("opacity", out var opacityElement) && opacityElement.TryGetSingle(out var opacityValue) ? opacityValue : 1f;
        var offsetX = ReadDouble(layer, "offsetx"); var offsetY = ReadDouble(layer, "offsety");
        state.ImageLayers.Add(new TiledImageLayer2D(name, order, visible, image, opacity, offsetX, offsetY));
    }

    private static double ReadDouble(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) && property.TryGetDouble(out var value) ? value : 0d;

    private static int RequiredPositiveInt(JsonElement element, string name)
    {
        var value = RequiredInt(element, name);
        if (value <= 0 || value > int.MaxValue) throw new InvalidDataException($"Tiled '{name}' must be a positive Int32 value.");
        return (int)value;
    }

    private static long RequiredInt(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var property) || !property.TryGetInt64(out var value))
            throw new InvalidDataException($"Tiled '{name}' is missing or invalid.");
        return value;
    }

    private sealed class ImportState(Tilemap2D map)
    {
        public Tilemap2D Map { get; } = map;
        public int LayerCount;
        public int TileCount;
        public List<TiledTilesetReference2D> Tilesets { get; } = new();
        public List<TiledObjectLayer2D> ObjectLayers { get; } = new();
        public List<TiledImageLayer2D> ImageLayers { get; } = new();
    }
}
