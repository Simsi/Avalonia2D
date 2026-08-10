using System.Buffers;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.Sprites;

public readonly record struct SpriteTextureInfo2D(
    SpriteTextureHandle2D Handle,
    int Width,
    int Height,
    int MipLevels,
    int ArrayLayers,
    RhiTextureFormat2D Format,
    RhiResourceHandle2D Texture,
    bool AutoGenerateMipmaps,
    string Label);

public sealed class SpriteTextureRegistry2D : IDisposable
{
    private enum SlotState : byte { Free = 0, Active = 1 }

    private static int s_nextRegistryId;
    private readonly RhiResourceRegistry2D _resources;
    private SlotState[] _states = new SlotState[16];
    private uint[] _generations = new uint[16];
    private RhiResourceHandle2D[] _textures = new RhiResourceHandle2D[16];
    private int[] _widths = new int[16];
    private int[] _heights = new int[16];
    private int[] _mipLevels = new int[16];
    private int[] _arrayLayers = new int[16];
    private bool[] _autoGenerateMipmaps = new bool[16];
    private bool[] _mipmapsDirty = new bool[16];
    private bool[] _mipmapQueued = new bool[16];
    private int[] _mipmapSlots = new int[16];
    private int[] _mipmapSlotPositions = new int[16];
    private int _mipmapSlotCount;
    private int[] _mipmapQueue = new int[16];
    private int _mipmapQueueHead;
    private int _mipmapQueueCount;
    private int _observedMipmapContext;
    private int[] _lastGeneratedContext = new int[16];
    private RhiTextureFormat2D[] _formats = new RhiTextureFormat2D[16];
    private string?[] _labels = new string?[16];
    private int[] _freeSlots = new int[16];
    private int _freeCount;
    private int _nextUnusedSlot;
    private bool _disposed;

    public SpriteTextureRegistry2D(RhiResourceRegistry2D resources)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        RegistryId = unchecked((uint)Interlocked.Increment(ref s_nextRegistryId));
        if (RegistryId == 0) RegistryId = unchecked((uint)Interlocked.Increment(ref s_nextRegistryId));
        NearestSampler = resources.CreateSampler(RhiSamplerDescriptor2D.NearestClamp with { Label = "sprite-nearest-clamp" });
        LinearSampler = resources.CreateSampler(RhiSamplerDescriptor2D.LinearClamp with { Label = "sprite-linear-clamp" });
        White = CreateRgba8(1, 1, new byte[] { 255, 255, 255, 255 }, SpriteAlphaMode2D.Premultiplied, false, "sprite-white");
    }

    public event EventHandler? Changed;
    internal event Action<SpriteTextureHandle2D>? Destroying;
    public uint RegistryId { get; }
    internal RhiResourceRegistry2D Resources => _resources;
    public SpriteTextureHandle2D White { get; }
    public RhiResourceHandle2D NearestSampler { get; }
    public RhiResourceHandle2D LinearSampler { get; }
    /// <summary>Active hardware array-layer limit, or the WebGL2/OpenGL portable floor before device initialization.</summary>
    public int MaximumTextureArrayLayers => Math.Clamp(_resources.DeviceCapabilities?.Limits.MaximumTextureArrayLayers ?? 256, 1, ushort.MaxValue);

    public SpriteTextureHandle2D CreateRgba8(
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        bool srgb = false,
        string? label = null)
        => CreateRgba8Core(width, height, pixels, alphaMode, srgb, arrayLayers: 1, mipLevels: 1, autoGenerateMipmaps: false, label, requireBasePixels: true, RhiResourceResidency2D.Retained);

    public SpriteTextureHandle2D CreateEmptyRgba8(
        int width,
        int height,
        bool srgb = false,
        int mipLevels = 1,
        bool autoGenerateMipmaps = false,
        string? label = null)
        => CreateRgba8Core(width, height, ReadOnlySpan<byte>.Empty, SpriteAlphaMode2D.Premultiplied, srgb,
            arrayLayers: 1, mipLevels, autoGenerateMipmaps, label, requireBasePixels: false, RhiResourceResidency2D.Retained);

    /// <summary>Creates a portable GPU Texture2DArray used by atlas/page pools. No 2D-texture fallback is created.</summary>
    public SpriteTextureHandle2D CreateEmptyRgba8Array(
        int width,
        int height,
        int arrayLayers,
        bool srgb = false,
        int mipLevels = 1,
        bool autoGenerateMipmaps = false,
        string? label = null,
        RhiResourceResidency2D residency = RhiResourceResidency2D.Retained)
        => CreateRgba8Core(width, height, ReadOnlySpan<byte>.Empty, SpriteAlphaMode2D.Premultiplied, srgb,
            arrayLayers, mipLevels, autoGenerateMipmaps, label, requireBasePixels: false, residency);

    public SpriteTextureHandle2D CreateMipmappedRgba8(
        int width,
        int height,
        ReadOnlySpan<byte> baseLevelPixels,
        int mipLevels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        bool srgb = false,
        string? label = null)
        => CreateRgba8Core(width, height, baseLevelPixels, alphaMode, srgb, arrayLayers: 1, mipLevels, autoGenerateMipmaps: true, label, requireBasePixels: true, RhiResourceResidency2D.Retained);

    public void UpdateRgba8Region(
        SpriteTextureHandle2D handle,
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0)
        => UpdateRgba8ArrayRegion(handle, 0, x, y, width, height, pixels, alphaMode, sourceRowPitch);

    /// <summary>Updates mip level zero of one retained texture-array layer.</summary>
    public void UpdateRgba8ArrayRegion(
        SpriteTextureHandle2D handle,
        int layer,
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0)
        => UpdateRgba8ArrayMipRegion(handle, layer, 0, x, y, width, height, pixels, alphaMode, sourceRowPitch);

    /// <summary>Updates one explicit mip/layer subresource. Compiled assets use this path without runtime mip generation.</summary>
    public void UpdateRgba8ArrayMipRegion(
        SpriteTextureHandle2D handle,
        int layer,
        int mipLevel,
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0)
    {
        ThrowIfDisposed();
        var index = RequireActive(handle);
        ValidateUpdate(index, layer, mipLevel, x, y, width, height, pixels, alphaMode, ref sourceRowPitch);
        if (_autoGenerateMipmaps[index] && mipLevel != 0)
            throw new InvalidOperationException("Explicit non-base mip uploads are not allowed for GPU-autogenerated mip textures.");
        var tightPitch = checked(width * 4);
        if (alphaMode == SpriteAlphaMode2D.Premultiplied && sourceRowPitch == tightPitch)
            _resources.WriteTextureRegion(_textures[index], layer, mipLevel, x, y, width, height, pixels[..checked(tightPitch * height)], tightPitch);
        else
        {
            var byteCount = checked(tightPitch * height);
            var upload = ArrayPool<byte>.Shared.Rent(byteCount);
            try
            {
                CopyAndPremultiplyInto(pixels, width, height, sourceRowPitch, alphaMode, _formats[index] == RhiTextureFormat2D.Rgba8UnormSrgb, upload.AsSpan(0, byteCount));
                _resources.WriteTextureRegion(_textures[index], layer, mipLevel, x, y, width, height, upload.AsSpan(0, byteCount), tightPitch);
            }
            finally { ArrayPool<byte>.Shared.Return(upload); }
        }
        if (_autoGenerateMipmaps[index] && mipLevel == 0) MarkMipmapsDirty(index);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Allocation-free atlas upload path. Caller supplies tightly packed premultiplied RGBA8 staging memory.</summary>
    internal void UpdatePremultipliedRgba8ArrayRegion(
        SpriteTextureHandle2D handle, int layer, int x, int y, int width, int height, ReadOnlySpan<byte> premultipliedPixels)
        => UpdatePremultipliedRgba8ArrayMipRegion(handle, layer, 0, x, y, width, height, premultipliedPixels);

    internal void UpdatePremultipliedRgba8ArrayMipRegion(
        SpriteTextureHandle2D handle, int layer, int mipLevel, int x, int y, int width, int height, ReadOnlySpan<byte> premultipliedPixels)
    {
        ThrowIfDisposed();
        var index = RequireActive(handle);
        if (_autoGenerateMipmaps[index] && mipLevel != 0)
            throw new InvalidOperationException("Explicit non-base mip uploads are not allowed for GPU-autogenerated mip textures.");
        var rowPitch = checked(width * 4);
        ValidateUpdate(index, layer, mipLevel, x, y, width, height, premultipliedPixels, SpriteAlphaMode2D.Premultiplied, ref rowPitch);
        _resources.WriteTextureRegion(_textures[index], layer, mipLevel, x, y, width, height, premultipliedPixels[..checked(rowPitch * height)], rowPitch);
        if (_autoGenerateMipmaps[index] && mipLevel == 0) MarkMipmapsDirty(index);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public SpriteTextureInfo2D GetInfo(SpriteTextureHandle2D handle)
    {
        var index = RequireActive(handle);
        return new SpriteTextureInfo2D(handle, _widths[index], _heights[index], _mipLevels[index], _arrayLayers[index], _formats[index],
            _textures[index], _autoGenerateMipmaps[index], _labels[index] ?? string.Empty);
    }

    public bool IsAlive(SpriteTextureHandle2D handle)
        => !_disposed && handle.IsValid && handle.RegistryId == RegistryId && (uint)handle.Index < (uint)_states.Length &&
           _states[handle.Index] == SlotState.Active && _generations[handle.Index] == handle.Generation;

    public void Destroy(SpriteTextureHandle2D handle)
    {
        ThrowIfDisposed();
        if (handle == White) throw new InvalidOperationException("The built-in white sprite texture cannot be destroyed independently.");
        var index = RequireActive(handle);
        Destroying?.Invoke(handle);
        DestroySlot(index);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    internal RhiResourceHandle2D ResolveTexture(SpriteTextureHandle2D handle)
    {
        if (!handle.IsValid) handle = White;
        return _textures[RequireActive(handle)];
    }

    internal RhiResourceHandle2D ResolveSampler(SpriteSampling2D sampling) => sampling switch
    {
        SpriteSampling2D.Nearest => NearestSampler,
        SpriteSampling2D.Linear => LinearSampler,
        _ => throw new ArgumentOutOfRangeException(nameof(sampling))
    };

    internal int RecordPendingMipmaps(RhiCommandEncoder2D encoder, int contextGeneration)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ThrowIfDisposed();
        if (contextGeneration <= 0) throw new ArgumentOutOfRangeException(nameof(contextGeneration));

        // Context restoration is cold-path O(M) over mipmapped textures; steady-state work is O(K)
        // over textures whose base level actually changed since the previous frame.
        if (_observedMipmapContext != contextGeneration)
        {
            _observedMipmapContext = contextGeneration;
            for (var mipIndex = 0; mipIndex < _mipmapSlotCount; mipIndex++) MarkMipmapsDirty(_mipmapSlots[mipIndex]);
        }

        var generated = 0;
        while (_mipmapQueueCount != 0)
        {
            var index = DequeueMipmapSlot();
            if (_states[index] != SlotState.Active || !_autoGenerateMipmaps[index]) continue;
            if (!_mipmapsDirty[index] && _lastGeneratedContext[index] == contextGeneration) continue;
            encoder.GenerateMipmaps(_textures[index]);
            _mipmapsDirty[index] = false;
            _lastGeneratedContext[index] = contextGeneration;
            generated++;
        }
        return generated;
    }

    public void Dispose()
    {
        if (_disposed) return;
        for (var index = 0; index < _nextUnusedSlot; index++)
        {
            if (_states[index] != SlotState.Active) continue;
            Destroying?.Invoke(HandleFor(index));
            if (_resources.IsAlive(_textures[index])) _resources.Destroy(_textures[index]);
            _states[index] = SlotState.Free;
        }
        if (_resources.IsAlive(NearestSampler)) _resources.Destroy(NearestSampler);
        if (_resources.IsAlive(LinearSampler)) _resources.Destroy(LinearSampler);
        _disposed = true;
        Changed = null;
        Destroying = null;
    }

    private SpriteTextureHandle2D CreateRgba8Core(
        int width,
        int height,
        ReadOnlySpan<byte> baseLevelPixels,
        SpriteAlphaMode2D alphaMode,
        bool srgb,
        int arrayLayers,
        int mipLevels,
        bool autoGenerateMipmaps,
        string? label,
        bool requireBasePixels,
        RhiResourceResidency2D residency)
    {
        ThrowIfDisposed();
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!Enum.IsDefined(alphaMode)) throw new ArgumentOutOfRangeException(nameof(alphaMode));
        var expectedBaseBytes = checked(width * height * 4);
        if (requireBasePixels && baseLevelPixels.Length != expectedBaseBytes)
            throw new ArgumentException($"Expected exactly {expectedBaseBytes} base-level RGBA bytes.", nameof(baseLevelPixels));
        if (!requireBasePixels && !baseLevelPixels.IsEmpty)
            throw new ArgumentException("Empty texture creation cannot include pixel data.", nameof(baseLevelPixels));
        if (arrayLayers < 1 || arrayLayers > MaximumTextureArrayLayers)
            throw new ArgumentOutOfRangeException(nameof(arrayLayers), $"Texture arrays are limited to {MaximumTextureArrayLayers} layers by the active/portable RHI contract.");
        if (mipLevels < 1) throw new ArgumentOutOfRangeException(nameof(mipLevels));
        if (autoGenerateMipmaps && mipLevels <= 1)
            throw new ArgumentException("Automatic mipmap generation requires more than one mip level.", nameof(autoGenerateMipmaps));
        var maximumMipLevels = 1 + (int)MathF.Floor(MathF.Log2(Math.Max(width, height)));
        if (mipLevels > maximumMipLevels) throw new ArgumentOutOfRangeException(nameof(mipLevels));

        var format = srgb ? RhiTextureFormat2D.Rgba8UnormSrgb : RhiTextureFormat2D.Rgba8Unorm;
        if (residency is not (RhiResourceResidency2D.Retained or RhiResourceResidency2D.GpuMutable))
            throw new ArgumentOutOfRangeException(nameof(residency), "Sprite textures with CPU upload usage must be Retained or GpuMutable.");
        var descriptor = new RhiTextureDescriptor2D(
            width,
            height,
            format,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            dimension: RhiTextureDimension2D.Texture2DArray,
            arrayLayers: arrayLayers,
            mipLevels: mipLevels,
            label: label ?? "sprite-texture",
            residency: residency);
        byte[] initialData;
        if (baseLevelPixels.IsEmpty)
        {
            initialData = Array.Empty<byte>();
        }
        else
        {
            initialData = new byte[descriptor.GetTotalDataSize()];
            var baseOffset = descriptor.GetSubresourceOffset(0, 0);
            CopyAndPremultiplyInto(baseLevelPixels, width, height, width * 4, alphaMode, srgb, initialData.AsSpan(baseOffset, expectedBaseBytes));
        }
        var texture = _resources.CreateTexture(descriptor, initialData);
        var index = AllocateSlot();
        _textures[index] = texture;
        _widths[index] = width;
        _heights[index] = height;
        _mipLevels[index] = mipLevels;
        _arrayLayers[index] = arrayLayers;
        _autoGenerateMipmaps[index] = autoGenerateMipmaps;
        _mipmapsDirty[index] = false;
        _lastGeneratedContext[index] = 0;
        if (autoGenerateMipmaps)
        {
            AddMipmapSlot(index);
            MarkMipmapsDirty(index);
        }
        _formats[index] = format;
        _labels[index] = label ?? "sprite-texture";
        var handle = HandleFor(index);
        Changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    private void ValidateUpdate(
        int index, int layer, int mipLevel, int x, int y, int width, int height, ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode, ref int sourceRowPitch)
    {
        if (!Enum.IsDefined(alphaMode)) throw new ArgumentOutOfRangeException(nameof(alphaMode));
        if ((uint)layer >= (uint)_arrayLayers[index]) throw new ArgumentOutOfRangeException(nameof(layer));
        if ((uint)mipLevel >= (uint)_mipLevels[index]) throw new ArgumentOutOfRangeException(nameof(mipLevel));
        var mipWidth = Math.Max(1, _widths[index] >> mipLevel);
        var mipHeight = Math.Max(1, _heights[index] >> mipLevel);
        if (width <= 0 || height <= 0 || x < 0 || y < 0 || x > mipWidth - width || y > mipHeight - height)
            throw new ArgumentOutOfRangeException(nameof(width));
        var tightPitch = checked(width * 4);
        if (sourceRowPitch == 0) sourceRowPitch = tightPitch;
        if (sourceRowPitch < tightPitch) throw new ArgumentOutOfRangeException(nameof(sourceRowPitch));
        var requiredBytes = checked((height - 1) * sourceRowPitch + tightPitch);
        if (pixels.Length < requiredBytes) throw new ArgumentException("Texture update data is smaller than the requested region.", nameof(pixels));
    }

    private int AllocateSlot()
    {
        int index;
        if (_freeCount > 0) index = _freeSlots[--_freeCount];
        else
        {
            if (_nextUnusedSlot == _states.Length) Grow();
            index = _nextUnusedSlot++;
        }
        if (_generations[index] == 0) _generations[index] = 1;
        _states[index] = SlotState.Active;
        return index;
    }

    private void DestroySlot(int index)
    {
        if (_resources.IsAlive(_textures[index])) _resources.Destroy(_textures[index]);
        _states[index] = SlotState.Free;
        _textures[index] = default;
        _widths[index] = 0;
        _heights[index] = 0;
        _mipLevels[index] = 0;
        _arrayLayers[index] = 0;
        if (_autoGenerateMipmaps[index]) RemoveMipmapSlot(index);
        _autoGenerateMipmaps[index] = false;
        _mipmapsDirty[index] = false;
        _mipmapQueued[index] = false;
        _lastGeneratedContext[index] = 0;
        _formats[index] = default;
        _labels[index] = null;
        _generations[index] = _generations[index] == uint.MaxValue ? 1u : _generations[index] + 1u;
        if (_freeCount == _freeSlots.Length) Array.Resize(ref _freeSlots, checked(_freeSlots.Length * 2));
        _freeSlots[_freeCount++] = index;
    }

    private int RequireActive(SpriteTextureHandle2D handle)
    {
        ThrowIfDisposed();
        if (!IsAlive(handle)) throw new InvalidOperationException($"Sprite texture handle is stale, foreign or inactive: {handle}.");
        return handle.Index;
    }

    private SpriteTextureHandle2D HandleFor(int index) => new(RegistryId, index, _generations[index]);

    private void Grow()
    {
        var next = checked(_states.Length * 2);
        Array.Resize(ref _states, next);
        Array.Resize(ref _generations, next);
        Array.Resize(ref _textures, next);
        Array.Resize(ref _widths, next);
        Array.Resize(ref _heights, next);
        Array.Resize(ref _mipLevels, next);
        Array.Resize(ref _arrayLayers, next);
        Array.Resize(ref _autoGenerateMipmaps, next);
        Array.Resize(ref _mipmapsDirty, next);
        Array.Resize(ref _mipmapQueued, next);
        Array.Resize(ref _mipmapSlots, next);
        Array.Resize(ref _mipmapSlotPositions, next);
        Array.Resize(ref _lastGeneratedContext, next);
        Array.Resize(ref _formats, next);
        Array.Resize(ref _labels, next);
        Array.Resize(ref _freeSlots, next);
    }

    private void AddMipmapSlot(int index)
    {
        if (_mipmapSlotCount == _mipmapSlots.Length) Array.Resize(ref _mipmapSlots, checked(_mipmapSlots.Length * 2));
        _mipmapSlotPositions[index] = _mipmapSlotCount;
        _mipmapSlots[_mipmapSlotCount++] = index;
    }

    private void RemoveMipmapSlot(int index)
    {
        var position = _mipmapSlotPositions[index];
        var lastPosition = --_mipmapSlotCount;
        if (position != lastPosition)
        {
            var moved = _mipmapSlots[lastPosition];
            _mipmapSlots[position] = moved;
            _mipmapSlotPositions[moved] = position;
        }
        _mipmapSlots[lastPosition] = 0;
        _mipmapSlotPositions[index] = 0;
    }

    private void MarkMipmapsDirty(int index)
    {
        _mipmapsDirty[index] = true;
        if (_mipmapQueued[index]) return;
        EnsureMipmapQueueCapacity(_mipmapQueueCount + 1);
        var tail = (_mipmapQueueHead + _mipmapQueueCount) % _mipmapQueue.Length;
        _mipmapQueue[tail] = index;
        _mipmapQueueCount++;
        _mipmapQueued[index] = true;
    }

    private int DequeueMipmapSlot()
    {
        var index = _mipmapQueue[_mipmapQueueHead];
        _mipmapQueueHead = (_mipmapQueueHead + 1) % _mipmapQueue.Length;
        _mipmapQueueCount--;
        _mipmapQueued[index] = false;
        if (_mipmapQueueCount == 0) _mipmapQueueHead = 0;
        return index;
    }

    private void EnsureMipmapQueueCapacity(int required)
    {
        if (_mipmapQueue.Length >= required) return;
        var replacement = new int[checked(_mipmapQueue.Length * 2)];
        for (var index = 0; index < _mipmapQueueCount; index++)
            replacement[index] = _mipmapQueue[(_mipmapQueueHead + index) % _mipmapQueue.Length];
        _mipmapQueue = replacement;
        _mipmapQueueHead = 0;
    }

    private static void CopyAndPremultiplyInto(
        ReadOnlySpan<byte> pixels,
        int width,
        int height,
        int sourceRowPitch,
        SpriteAlphaMode2D alphaMode,
        bool srgb,
        Span<byte> destination)
    {
        var tightPitch = checked(width * 4);
        var byteCount = checked(tightPitch * height);
        if (destination.Length < byteCount) throw new ArgumentException("Destination staging span is too small.", nameof(destination));
        destination = destination[..byteCount];
        for (var row = 0; row < height; row++)
            pixels.Slice(row * sourceRowPitch, tightPitch).CopyTo(destination.Slice(row * tightPitch, tightPitch));
        if (alphaMode == SpriteAlphaMode2D.Straight) PremultiplyInPlace(destination, srgb);
    }

    private static void PremultiplyInPlace(Span<byte> rgba, bool srgb)
    {
        for (var offset = 0; offset < rgba.Length; offset += 4)
        {
            var alpha = rgba[offset + 3];
            rgba[offset] = PremultiplyByte(rgba[offset], alpha, srgb);
            rgba[offset + 1] = PremultiplyByte(rgba[offset + 1], alpha, srgb);
            rgba[offset + 2] = PremultiplyByte(rgba[offset + 2], alpha, srgb);
        }
    }

    internal static byte PremultiplyByte(byte value, byte alpha, bool srgb)
        => srgb ? SrgbPremultiplyTable.Values[(alpha << 8) | value] : (byte)((value * alpha + 127) / 255);

    private static class SrgbPremultiplyTable
    {
        public static readonly byte[] Values = Create();

        private static byte[] Create()
        {
            var result = new byte[ushort.MaxValue + 1];
            for (var alpha = 0; alpha <= byte.MaxValue; alpha++)
            {
                var normalizedAlpha = alpha / 255d;
                for (var value = 0; value <= byte.MaxValue; value++)
                {
                    var encoded = value / 255d;
                    var linear = encoded <= 0.04045d ? encoded / 12.92d : Math.Pow((encoded + 0.055d) / 1.055d, 2.4d);
                    var premultiplied = linear * normalizedAlpha;
                    var output = premultiplied <= 0.0031308d
                        ? premultiplied * 12.92d
                        : 1.055d * Math.Pow(premultiplied, 1d / 2.4d) - 0.055d;
                    result[(alpha << 8) | value] = (byte)Math.Clamp((int)Math.Round(output * 255d, MidpointRounding.AwayFromZero), 0, 255);
                }
            }
            return result;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
