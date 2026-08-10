using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.Rendering;


/// <summary>
/// Destination canvas for unified 2D rendering. Invalid RenderTarget means the presentation surface.
/// Viewport/scissor are optional and are validated against the resolved target dimensions by the coordinator.
/// </summary>
public sealed record RenderCanvasTarget2D
{
    public RenderCanvasTarget2D(RhiResourceHandle2D renderTarget = default, RhiViewport2D? viewport = null, RhiScissorRect2D? scissor = null, uint stencilReference = 0)
    {
        if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget)
            throw new ArgumentException("Canvas target must be an RHI render-target handle or Invalid for the presentation surface.", nameof(renderTarget));
        if (stencilReference > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(stencilReference), "Portable stencil references are 0..255.");
        if (stencilReference != 0 && !renderTarget.IsValid)
            throw new ArgumentException("Stencil-clipped canvases require an explicit render target with a Depth24Stencil8 attachment; the presentation surface has no portable stencil guarantee.", nameof(renderTarget));
        viewport?.Validate();
        scissor?.Validate();
        RenderTarget = renderTarget;
        Viewport = viewport;
        Scissor = scissor;
        StencilReference = stencilReference;
    }

    public RhiResourceHandle2D RenderTarget { get; }
    public RhiViewport2D? Viewport { get; }
    public RhiScissorRect2D? Scissor { get; }
    /// <summary>Non-zero selects the nested GPU stencil mask value that all built-in content renderers must pass.</summary>
    public uint StencilReference { get; }
    public bool UsesStencil => StencilReference != 0;
    public static RenderCanvasTarget2D Surface { get; } = new();
}

/// <summary>
/// Global render layer shared by every built-in 2D primitive family. Lower layers are recorded first.
/// OrderInLayer remains a primitive-local stable order; use distinct global layers whenever unlike
/// primitive families must be interleaved without ambiguity.
/// </summary>
public readonly record struct RenderLayer2D(int Value) : IComparable<RenderLayer2D>
{
    public static RenderLayer2D Background => new(-1000);
    public static RenderLayer2D World => new(0);
    public static RenderLayer2D Foreground => new(1000);
    public static RenderLayer2D Overlay => new(10_000);

    public int CompareTo(RenderLayer2D other) => Value.CompareTo(other.Value);
    public static implicit operator RenderLayer2D(int value) => new(value);
    public static implicit operator int(RenderLayer2D layer) => layer.Value;
    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>Per-frame counters emitted by EngineRenderer2D's unified layer coordinator.</summary>
public readonly record struct UnifiedRenderStatistics2D(
    int LayerCount,
    int RenderPassCount,
    int RenderPacketCount,
    int SpriteLayers,
    int TilemapLayers,
    int ShapeLayers,
    int VectorLayers,
    int TextLayers,
    long RetainedGpuBytes,
    long DirtyTrackingCpuBytes,
    long UploadedBytes,
    int DrawCalls,
    int BatchCount,
    int PipelineTransitions,
    int TextureTransitions,
    int CustomFeaturePackets = 0,
    int CustomFeatureDrawCalls = 0);

internal readonly record struct DirtyIndexRange2D(int Start, int Count);

/// <summary>
/// Allocation-stable dirty-index tracker backed by one bit per retained element. It replaces the
/// old bool[] + int[] + Array.Sort(K) path and therefore reduces CPU mirror metadata substantially.
/// </summary>
internal sealed class DirtyIndexSet2D
{
    private ulong[] _bits = Array.Empty<ulong>();
    private ulong[] _summary = Array.Empty<ulong>();
    private int _minimumWord = int.MaxValue;
    private int _maximumWord = -1;

    public int Count { get; private set; }
    public long AllocatedBytes => checked(((long)_bits.Length + _summary.Length) * sizeof(ulong));

    public void EnsureCapacity(int elementCount)
    {
        if (elementCount < 0) throw new ArgumentOutOfRangeException(nameof(elementCount));
        var words = (elementCount + 63) >> 6;
        if (_bits.Length < words)
        {
            var capacity = Math.Max(4, _bits.Length);
            while (capacity < words) capacity = checked(capacity * 2);
            Array.Resize(ref _bits, capacity);
        }
        var summaryWords = (_bits.Length + 63) >> 6;
        if (_summary.Length < summaryWords)
        {
            var capacity = Math.Max(1, _summary.Length);
            while (capacity < summaryWords) capacity = checked(capacity * 2);
            Array.Resize(ref _summary, capacity);
        }
    }

    public void AddRange(int start, int count)
    {
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
        if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return;
        var end = checked(start + count);
        EnsureCapacity(end);

        var firstWord = start >> 6;
        var lastWord = (end - 1) >> 6;
        var firstBit = start & 63;
        var lastBit = (end - 1) & 63;
        if (firstWord == lastWord)
        {
            var mask = (ulong.MaxValue << firstBit) & (ulong.MaxValue >> (63 - lastBit));
            AddWordMask(firstWord, mask);
            return;
        }

        AddWordMask(firstWord, ulong.MaxValue << firstBit);
        for (var wordIndex = firstWord + 1; wordIndex < lastWord; wordIndex++)
            AddWordMask(wordIndex, ulong.MaxValue);
        AddWordMask(lastWord, ulong.MaxValue >> (63 - lastBit));
    }

    private void AddWordMask(int wordIndex, ulong mask)
    {
        var previous = _bits[wordIndex];
        var added = mask & ~previous;
        if (added == 0) return;
        _bits[wordIndex] = previous | mask;
        if (previous == 0)
        {
            _summary[wordIndex >> 6] |= 1UL << (wordIndex & 63);
            if (wordIndex < _minimumWord) _minimumWord = wordIndex;
            if (wordIndex > _maximumWord) _maximumWord = wordIndex;
        }
        Count = checked(Count + System.Numerics.BitOperations.PopCount(added));
    }

    public bool Add(int index)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        EnsureCapacity(index + 1);
        var wordIndex = index >> 6;
        var mask = 1UL << (index & 63);
        var previous = _bits[wordIndex];
        if ((previous & mask) != 0) return false;
        _bits[wordIndex] = previous | mask;
        if (previous == 0)
        {
            _summary[wordIndex >> 6] |= 1UL << (wordIndex & 63);
            if (wordIndex < _minimumWord) _minimumWord = wordIndex;
            if (wordIndex > _maximumWord) _maximumWord = wordIndex;
        }
        Count++;
        return true;
    }

    public int BuildRanges(ref DirtyIndexRange2D[] ranges, int mergeGap, int maximumRanges = int.MaxValue)
    {
        if (mergeGap < 0) throw new ArgumentOutOfRangeException(nameof(mergeGap));
        if (maximumRanges < 1) throw new ArgumentOutOfRangeException(nameof(maximumRanges));
        if (Count == 0) return 0;

        var rangeCount = 0;
        var rangeStart = -1;
        var lastDirty = -1;
        var summaryStart = _minimumWord >> 6;
        var summaryEnd = _maximumWord >> 6;
        for (var summaryIndex = summaryStart; summaryIndex <= summaryEnd; summaryIndex++)
        {
            var summaryWord = _summary[summaryIndex];
            while (summaryWord != 0)
            {
                var wordBit = System.Numerics.BitOperations.TrailingZeroCount(summaryWord);
                summaryWord &= summaryWord - 1;
                var wordIndex = (summaryIndex << 6) + wordBit;
                var word = _bits[wordIndex];
                while (word != 0)
                {
                    var bit = System.Numerics.BitOperations.TrailingZeroCount(word);
                    word &= word - 1;
                    var index = (wordIndex << 6) + bit;
                    if (rangeStart < 0)
                    {
                        rangeStart = lastDirty = index;
                        continue;
                    }
                    if (index - lastDirty - 1 <= mergeGap)
                    {
                        lastDirty = index;
                        continue;
                    }
                    EnsureRangeCapacity(ref ranges, rangeCount + 1);
                    ranges[rangeCount++] = new DirtyIndexRange2D(rangeStart, lastDirty - rangeStart + 1);
                    if (rangeCount > maximumRanges) return rangeCount;
                    rangeStart = lastDirty = index;
                }
            }
        }

        EnsureRangeCapacity(ref ranges, rangeCount + 1);
        ranges[rangeCount++] = new DirtyIndexRange2D(rangeStart, lastDirty - rangeStart + 1);
        return rangeCount;
    }

    public void Clear()
    {
        if (Count == 0) return;
        var summaryStart = _minimumWord >> 6;
        var summaryEnd = _maximumWord >> 6;
        for (var summaryIndex = summaryStart; summaryIndex <= summaryEnd; summaryIndex++)
        {
            var summaryWord = _summary[summaryIndex];
            while (summaryWord != 0)
            {
                var wordBit = System.Numerics.BitOperations.TrailingZeroCount(summaryWord);
                summaryWord &= summaryWord - 1;
                _bits[(summaryIndex << 6) + wordBit] = 0;
            }
            _summary[summaryIndex] = 0;
        }
        Count = 0;
        _minimumWord = int.MaxValue;
        _maximumWord = -1;
    }

    private static void EnsureRangeCapacity(ref DirtyIndexRange2D[] ranges, int required)
    {
        if (ranges.Length >= required) return;
        var capacity = Math.Max(16, ranges.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref ranges, capacity);
    }
}
