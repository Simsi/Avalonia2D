using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;

namespace Avalonia2D.Engine.Rendering;

/// <summary>
/// Allocation-stable merged draw schedule. Built-in retained layer streams and immutable render-feature
/// schedules are merged without per-frame hashing/sorting. Same-layer ordering is explicit and stable.
/// </summary>
internal sealed class UnifiedRenderQueue2D
{
    private UnifiedRenderPacket2D[] _packets = Array.Empty<UnifiedRenderPacket2D>();

    public int Count { get; private set; }
    public int LayerCount { get; private set; }
    public ref readonly UnifiedRenderPacket2D this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return ref _packets[index];
        }
    }

    public void Build(
        SpriteRenderer2D sprites,
        ShapeRenderer2D shapes,
        VectorMeshRenderer2D vectors,
        TextRenderer2D text,
        ReadOnlySpan<int> tilemapOrder,
        ReadOnlySpan<int> tilemapLayers,
        ReadOnlySpan<RenderFeature2D> features)
    {
        ArgumentNullException.ThrowIfNull(sprites);
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentNullException.ThrowIfNull(vectors);
        ArgumentNullException.ThrowIfNull(text);

        Count = 0;
        LayerCount = 0;
        var sprite = 0;
        var shape = 0;
        var vector = 0;
        var textIndex = 0;
        var tilemap = 0;
        var feature = 0;

        while (true)
        {
            while (feature < features.Length && !features[feature].Enabled) feature++;
            var next = int.MaxValue;
            var hasValue = false;
            if (sprite < sprites.PreparedLayerCount) { next = Math.Min(next, sprites.GetPreparedLayer(sprite)); hasValue = true; }
            if (shape < shapes.PreparedLayerCount) { next = Math.Min(next, shapes.GetPreparedLayer(shape)); hasValue = true; }
            if (vector < vectors.PreparedLayerCount) { next = Math.Min(next, vectors.GetPreparedLayer(vector)); hasValue = true; }
            if (textIndex < text.PreparedLayerCount) { next = Math.Min(next, text.GetPreparedLayer(textIndex)); hasValue = true; }
            if (tilemap < tilemapOrder.Length)
            {
                var index = tilemapOrder[tilemap];
                if ((uint)index >= (uint)tilemapLayers.Length) throw new InvalidOperationException("Tilemap render order is inconsistent with the retained layer table.");
                next = Math.Min(next, tilemapLayers[index]);
                hasValue = true;
            }
            if (feature < features.Length) { next = Math.Min(next, features[feature].Layer); hasValue = true; }
            if (!hasValue) break;

            LayerCount++;
            var featureEnd = feature;
            while (featureEnd < features.Length && features[featureEnd].Layer == next) featureEnd++;

            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.BeforeSprites);
            if (sprite < sprites.PreparedLayerCount && sprites.GetPreparedLayer(sprite) == next)
            {
                // SourceIndex carries the already-prepared layer ordinal. The canonical renderer can
                // therefore dispatch directly to the precomputed sprite batch span without searching by layer.
                Add(new UnifiedRenderPacket2D(next, UnifiedRenderFamily2D.Sprite, sprite));
                sprite++;
            }
            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.AfterSprites);
            while (tilemap < tilemapOrder.Length && tilemapLayers[tilemapOrder[tilemap]] == next)
            {
                Add(new UnifiedRenderPacket2D(next, UnifiedRenderFamily2D.Tilemap, tilemapOrder[tilemap]));
                tilemap++;
            }
            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.AfterTilemaps);
            if (shape < shapes.PreparedLayerCount && shapes.GetPreparedLayer(shape) == next)
            {
                Add(new UnifiedRenderPacket2D(next, UnifiedRenderFamily2D.Shape, -1));
                shape++;
            }
            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.AfterShapes);
            if (vector < vectors.PreparedLayerCount && vectors.GetPreparedLayer(vector) == next)
            {
                Add(new UnifiedRenderPacket2D(next, UnifiedRenderFamily2D.Vector, -1));
                vector++;
            }
            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.AfterVectors);
            if (textIndex < text.PreparedLayerCount && text.GetPreparedLayer(textIndex) == next)
            {
                Add(new UnifiedRenderPacket2D(next, UnifiedRenderFamily2D.Text, -1));
                textIndex++;
            }
            AddFeatures(features, feature, featureEnd, next, RenderFeatureInsertionPoint2D.AfterText);
            feature = featureEnd;
        }
    }

    private void AddFeatures(ReadOnlySpan<RenderFeature2D> features, int start, int end, int layer, RenderFeatureInsertionPoint2D insertion)
    {
        for (var index = start; index < end; index++)
        {
            var item = features[index];
            if (!item.Enabled || item.InsertionPoint != insertion) continue;
            Add(new UnifiedRenderPacket2D(layer, UnifiedRenderFamily2D.CustomFeature, index));
        }
    }

    private void Add(in UnifiedRenderPacket2D packet)
    {
        if (Count == _packets.Length)
        {
            var capacity = Math.Max(16, _packets.Length);
            Array.Resize(ref _packets, checked(capacity * 2));
        }
        _packets[Count++] = packet;
    }
}

internal enum UnifiedRenderFamily2D : byte
{
    Sprite = 0,
    Tilemap = 1,
    Shape = 2,
    Vector = 3,
    Text = 4,
    CustomFeature = 5
}

internal readonly record struct UnifiedRenderPacket2D(int Layer, UnifiedRenderFamily2D Family, int SourceIndex);
