using System.Buffers;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Atlases;

public sealed class TextureAtlas2D : IDisposable
{
    private enum RegionState : byte { Free = 0, Active = 1 }

    private sealed class Page
    {
        public required int Index;
        public required int ArrayPoolIndex;
        public required SpriteTextureHandle2D Texture;
        public required int TextureLayer;
        public required TextureAtlasPageAllocator2D Allocator;
        public int ActiveRegionCount;
    }

    private sealed class ArrayPoolState
    {
        public required int Index;
        public SpriteTextureHandle2D Texture;
        public bool[] Layers = Array.Empty<bool>();
        public bool Active;
        public int UsedLayers;

        public bool TryAcquire(out int layer)
        {
            if (!Active) { layer = -1; return false; }
            for (var index = 0; index < Layers.Length; index++)
            {
                if (Layers[index]) continue;
                Layers[index] = true;
                UsedLayers++;
                layer = index;
                return true;
            }
            layer = -1;
            return false;
        }

        public void Release(int layer)
        {
            if (!Active || (uint)layer >= (uint)Layers.Length || !Layers[layer])
                throw new InvalidOperationException($"Atlas array layer {layer} is not allocated.");
            Layers[layer] = false;
            UsedLayers--;
            if (UsedLayers < 0) throw new InvalidOperationException("Atlas array-pool layer accounting underflow.");
        }
    }

    private static int s_nextAtlasId;
    private readonly object _gate = new();
    private readonly SpriteTextureRegistry2D _textures;
    private readonly TextureAtlasOptions2D _options;
    private readonly List<Page?> _pages = new();
    private readonly List<ArrayPoolState> _arrayPools = new();
    private RegionState[] _states = new RegionState[64];
    private uint[] _generations = new uint[64];
    private int[] _pageIndices = new int[64];
    private AtlasRect2D[] _allocationRects = new AtlasRect2D[64];
    private AtlasRect2D[] _contentRects = new AtlasRect2D[64];
    private string?[] _labels = new string?[64];
    private long[] _versions = new long[64];
    private int[] _freeSlots = new int[64];
    private int _freeCount;
    private int _nextUnusedSlot;
    private int _activeRegionCount;
    private long _changeVersion;
    private long _uploadedBytes;
    private long _uploadOperations;
    private long _runtimeMaximumArrayPoolBytes;
    private bool _sealed;
    private bool _disposed;

    public TextureAtlas2D(SpriteTextureRegistry2D textures, TextureAtlasOptions2D? options = null)
    {
        _textures = textures ?? throw new ArgumentNullException(nameof(textures));
        _options = options ?? new TextureAtlasOptions2D();
        _options.Validate();
        _runtimeMaximumArrayPoolBytes = _options.MaximumArrayPoolBytes;
        AtlasId = unchecked((uint)Interlocked.Increment(ref s_nextAtlasId));
        if (AtlasId == 0) AtlasId = unchecked((uint)Interlocked.Increment(ref s_nextAtlasId));
    }

    public event EventHandler? Changed;
    public uint AtlasId { get; }
    public TextureAtlasOptions2D Options => _options;
    public SpriteTextureRegistry2D Textures => _textures;

    public bool IsSealed
    {
        get { lock (_gate) return _sealed; }
    }

    public AtlasRegionHandle2D AddRegion(
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0,
        string? label = null)
    {
        AtlasRegionHandle2D handle;
        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureCanAdd();
            ValidatePixels(width, height, pixels, alphaMode, ref sourceRowPitch);
            var allocationWidth = checked(width + 2 * BorderPixels);
            var allocationHeight = checked(height + 2 * BorderPixels);
            if (allocationWidth > _options.PageWidth || allocationHeight > _options.PageHeight)
                throw new TextureAtlasCapacityException2D(
                    $"Region {width}x{height} with {_options.PaddingPixels}px padding and {_options.ExtrusionPixels}px extrusion does not fit page {_options.PageWidth}x{_options.PageHeight}.");

            var page = FindOrCreatePage(allocationWidth, allocationHeight, out var allocation);
            var content = new AtlasRect2D(
                checked(allocation.X + BorderPixels),
                checked(allocation.Y + BorderPixels),
                width,
                height);
            var uploadBytes = checked(allocation.Width * allocation.Height * 4);
            var nextUploadedBytes = checked(_uploadedBytes + uploadBytes);
            var nextUploadOperations = checked(_uploadOperations + 1);
            var committed = false;
            try
            {
                UploadAllocation(page, allocation, width, height, pixels, sourceRowPitch, alphaMode);

                var index = AllocateRegionSlot();
                _pageIndices[index] = page.Index;
                _allocationRects[index] = allocation;
                _contentRects[index] = content;
                _labels[index] = string.IsNullOrWhiteSpace(label) ? $"region-{index}" : label;
                _versions[index] = ++_changeVersion;
                page.ActiveRegionCount++;
                _activeRegionCount++;
                _uploadedBytes = nextUploadedBytes;
                _uploadOperations = nextUploadOperations;
                handle = HandleFor(index);
                committed = true;
            }
            finally
            {
                if (!committed)
                {
                    page.Allocator.Free(allocation);
                    if (page.ActiveRegionCount == 0) DestroyEmptyPage(page.Index);
                }
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    public void UpdateRegion(
        AtlasRegionHandle2D handle,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureCanMutateExisting();
            var index = RequireActive(handle);
            var content = _contentRects[index];
            ValidatePixels(content.Width, content.Height, pixels, alphaMode, ref sourceRowPitch);
            var allocation = _allocationRects[index];
            var page = RequirePage(_pageIndices[index]);
            var uploadBytes = checked(allocation.Width * allocation.Height * 4);
            var nextUploadedBytes = checked(_uploadedBytes + uploadBytes);
            var nextUploadOperations = checked(_uploadOperations + 1);
            UploadAllocation(page, allocation, content.Width, content.Height, pixels, sourceRowPitch, alphaMode);
            _versions[index] = ++_changeVersion;
            _uploadedBytes = nextUploadedBytes;
            _uploadOperations = nextUploadOperations;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveRegion(AtlasRegionHandle2D handle)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            EnsureCanRemove();
            var index = RequireActive(handle);
            var pageIndex = _pageIndices[index];
            var page = RequirePage(pageIndex);
            var allocation = _allocationRects[index];
            // Invalid atlas handles are never legal sampling sources. Clearing a freed
            // allocation would allocate a temporary zero buffer and upload dead pixels,
            // which is particularly harmful when the residency budget evicts many assets.
            // The allocator keeps the region unreachable until a later AddRegion fully
            // overwrites its padded/extruded allocation.
            page.Allocator.Free(allocation);
            page.ActiveRegionCount--;
            ReleaseRegionSlot(index);
            _changeVersion++;
            _activeRegionCount--;
            if (page.ActiveRegionCount == 0)
                DestroyEmptyPage(pageIndex);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Seal()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_options.Mutability != TextureAtlasMutability2D.Static)
                throw new InvalidOperationException("Dynamic atlases cannot be sealed.");
            if (_sealed) return;
            _sealed = true;
            _changeVersion++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsAlive(AtlasRegionHandle2D handle)
    {
        lock (_gate)
            return !_disposed && handle.IsValid && handle.AtlasId == AtlasId && (uint)handle.Index < (uint)_states.Length &&
                   _states[handle.Index] == RegionState.Active && _generations[handle.Index] == handle.Generation;
    }

    public AtlasRegionInfo2D GetRegionInfo(AtlasRegionHandle2D handle)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var page = RequirePage(_pageIndices[index]);
            var content = _contentRects[index];
            var inset = _options.UvInsetPixels;
            var u0 = (content.X + inset) / _options.PageWidth;
            var v0 = (content.Y + inset) / _options.PageHeight;
            var u1 = (content.Right - inset) / _options.PageWidth;
            var v1 = (content.Bottom - inset) / _options.PageHeight;
            return new AtlasRegionInfo2D(
                handle,
                page.Index,
                page.ArrayPoolIndex,
                page.Texture,
                page.TextureLayer,
                _allocationRects[index],
                content,
                new SpriteUvRect2D(u0, v0, u1, v1),
                _options.Sampling,
                content.Width,
                content.Height,
                _labels[index] ?? string.Empty,
                _versions[index]);
        }
    }

    public AtlasRegionInfo2D[] CaptureRegions()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var result = new AtlasRegionInfo2D[_activeRegionCount];
            var output = 0;
            for (var index = 0; index < _nextUnusedSlot; index++)
            {
                if (_states[index] != RegionState.Active) continue;
                result[output++] = GetRegionInfoLocked(index);
            }
            return result;
        }
    }

    public TextureAtlasPageInfo2D[] CapturePages()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var result = new List<TextureAtlasPageInfo2D>(_pages.Count);
            foreach (var page in _pages)
            {
                if (page is null) continue;
                result.Add(new TextureAtlasPageInfo2D(
                    page.Index,
                    page.ArrayPoolIndex,
                    page.Texture,
                    page.TextureLayer,
                    page.ActiveRegionCount,
                    page.Allocator.UsedArea,
                    page.Allocator.FreeArea,
                    page.Allocator.LargestFreeRectArea,
                    page.Allocator.Fragmentation));
            }
            return result.ToArray();
        }
    }

    /// <summary>Changes the byte cap used only for future array-pool allocations. Existing physical pools remain unchanged.</summary>
    internal void SetRuntimeArrayPoolByteLimit(long maximumBytes)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var oneLayerBytes = PageGpuBytes();
            if (maximumBytes < oneLayerBytes)
                throw new ArgumentOutOfRangeException(nameof(maximumBytes), $"Runtime atlas pool limit must hold at least one physical page ({oneLayerBytes:N0} bytes).");
            _runtimeMaximumArrayPoolBytes = Math.Min(_options.MaximumArrayPoolBytes, maximumBytes);
        }
    }

    /// <summary>Returns additional physical GPU bytes required to place a region without mutating the atlas.</summary>
    internal long EstimateAdditionalResidentBytesForRegion(int width, int height)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var allocationWidth = checked(width + 2 * BorderPixels);
            var allocationHeight = checked(height + 2 * BorderPixels);
            if (allocationWidth > _options.PageWidth || allocationHeight > _options.PageHeight)
                throw new TextureAtlasCapacityException2D($"Region {width}x{height} does not fit atlas page {_options.PageWidth}x{_options.PageHeight}.");
            foreach (var page in _pages)
                if (page is not null && page.Allocator.CanAllocate(allocationWidth, allocationHeight)) return 0;
            var activePages = 0;
            foreach (var page in _pages) if (page is not null) activePages++;
            if (activePages >= _options.MaximumPages)
                throw new TextureAtlasCapacityException2D($"Atlas '{_options.Label}' exhausted {_options.MaximumPages} pages.");
            foreach (var pool in _arrayPools)
                if (pool.Active && pool.UsedLayers < pool.Layers.Length) return 0;

            // A new physical array pool is capped by the logical pages that can still be represented.
            // Admission must estimate the exact allocation shape that AcquireArrayLayer() will create;
            // otherwise a nearly-full atlas can overestimate one final page as a whole pool and
            // spuriously evict assets or reject a request that actually fits the GPU budget.
            var representedLayers = 0;
            foreach (var pool in _arrayPools)
                if (pool.Active) representedLayers = checked(representedLayers + pool.Layers.Length);
            var remaining = _options.MaximumPages - representedLayers;
            if (remaining <= 0)
                throw new TextureAtlasCapacityException2D($"Atlas '{_options.Label}' exhausted its array-pool page budget.");
            var layerCount = Math.Min(remaining, DetermineNewPoolLayerCount());
            return checked(PageGpuBytes() * layerCount);
        }
    }

    public TextureAtlasStatistics2D GetStatistics()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            long contentPixels = 0;
            long allocationPixels = 0;
            for (var index = 0; index < _nextUnusedSlot; index++)
            {
                if (_states[index] != RegionState.Active) continue;
                contentPixels += _contentRects[index].Area;
                allocationPixels += _allocationRects[index].Area;
            }
            var pageCount = 0;
            foreach (var page in _pages) if (page is not null) pageCount++;
            var activePools = 0;
            var residentLayers = 0;
            foreach (var pool in _arrayPools)
            {
                if (!pool.Active) continue;
                activePools++;
                residentLayers += pool.Layers.Length;
            }
            return new TextureAtlasStatistics2D(
                pageCount,
                activePools,
                _activeRegionCount,
                _options.PageWidth,
                _options.PageHeight,
                contentPixels,
                allocationPixels,
                checked((long)pageCount * _options.PageWidth * _options.PageHeight),
                residentLayers,
                checked((long)residentLayers * PageGpuBytes()),
                _uploadedBytes,
                _uploadOperations,
                _changeVersion,
                _sealed);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var pool in _arrayPools)
                if (pool.Active && _textures.IsAlive(pool.Texture)) _textures.Destroy(pool.Texture);
            _arrayPools.Clear();
            _pages.Clear();
            _activeRegionCount = 0;
            _disposed = true;
        }
        Changed = null;
    }

    internal byte[] BuildAllocationUploadForTests(int width, int height, ReadOnlySpan<byte> pixels, int sourceRowPitch = 0, SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight)
    {
        ValidatePixels(width, height, pixels, alphaMode, ref sourceRowPitch);
        var allocationWidth = checked(width + 2 * BorderPixels);
        var allocationHeight = checked(height + 2 * BorderPixels);
        var result = new byte[checked(allocationWidth * allocationHeight * 4)];
        FillAllocationUpload(result, width, height, pixels, sourceRowPitch, alphaMode);
        return result;
    }

    private int BorderPixels => checked(_options.PaddingPixels + _options.ExtrusionPixels);

    private void EnsureCanAdd()
    {
        if (_options.Mutability == TextureAtlasMutability2D.Static && _sealed)
            throw new InvalidOperationException("Static atlas is sealed and cannot accept more regions.");
    }

    private void EnsureCanMutateExisting()
    {
        if (_options.Mutability == TextureAtlasMutability2D.Static && _sealed)
            throw new InvalidOperationException("Static atlas is sealed and its pixels are immutable.");
    }

    private void EnsureCanRemove()
    {
        if (_options.Mutability == TextureAtlasMutability2D.Static && _sealed)
            throw new InvalidOperationException("Static atlas is sealed and its regions are immutable.");
    }

    private Page FindOrCreatePage(int width, int height, out AtlasRect2D allocation)
    {
        foreach (var page in _pages)
            if (page is not null && page.Allocator.TryAllocate(width, height, out allocation)) return page;

        var activePages = 0;
        foreach (var page in _pages) if (page is not null) activePages++;
        if (activePages >= _options.MaximumPages)
            throw new TextureAtlasCapacityException2D($"Atlas '{_options.Label}' exhausted {_options.MaximumPages} pages while allocating {width}x{height}.");

        var pageIndex = -1;
        for (var index = 0; index < _pages.Count; index++)
            if (_pages[index] is null) { pageIndex = index; break; }
        if (pageIndex < 0) { pageIndex = _pages.Count; _pages.Add(null); }

        var (pool, layer) = AcquireArrayLayer();
        var created = new Page
        {
            Index = pageIndex, ArrayPoolIndex = pool.Index, Texture = pool.Texture, TextureLayer = layer,
            Allocator = new TextureAtlasPageAllocator2D(_options.PageWidth, _options.PageHeight)
        };
        _pages[pageIndex] = created;
        if (!created.Allocator.TryAllocate(width, height, out allocation))
            throw new InvalidOperationException("New atlas page rejected a region already validated against its dimensions.");
        EngineLog2D.Information("TextureAtlas.Page", $"Created logical atlas page {pageIndex} in array pool {pool.Index}, layer {layer} for '{_options.Label}'.");
        return created;
    }

    private (ArrayPoolState Pool, int Layer) AcquireArrayLayer()
    {
        foreach (var pool in _arrayPools)
            if (pool.TryAcquire(out var layer)) return (pool, layer);

        var representedLayers = 0;
        foreach (var pool in _arrayPools) if (pool.Active) representedLayers += pool.Layers.Length;
        var remaining = _options.MaximumPages - representedLayers;
        if (remaining <= 0) throw new TextureAtlasCapacityException2D($"Atlas '{_options.Label}' exhausted its array-pool page budget.");
        var layerCount = Math.Min(remaining, DetermineNewPoolLayerCount());
        if (layerCount <= 0) throw new TextureAtlasCapacityException2D($"Atlas '{_options.Label}' cannot allocate a legal texture-array layer pool.");
        var mipLevels = _options.MipPolicy == TextureAtlasMipPolicy2D.Generate ? _options.MipLevels : 1;
        var texture = _textures.CreateEmptyRgba8Array(_options.PageWidth, _options.PageHeight, layerCount, _options.Srgb, mipLevels,
            _options.MipPolicy == TextureAtlasMipPolicy2D.Generate, $"{_options.Label}-array", _options.PageResidency);
        ArrayPoolState created;
        var reusedIndex = -1;
        for (var index = 0; index < _arrayPools.Count; index++)
            if (!_arrayPools[index].Active) { reusedIndex = index; break; }
        if (reusedIndex >= 0)
        {
            created = _arrayPools[reusedIndex];
            created.Texture = texture;
            created.Layers = new bool[layerCount];
            created.Active = true;
            created.UsedLayers = 0;
        }
        else
        {
            created = new ArrayPoolState { Index = _arrayPools.Count, Texture = texture, Layers = new bool[layerCount], Active = true };
            _arrayPools.Add(created);
        }
        if (!created.TryAcquire(out var acquired)) throw new InvalidOperationException("New texture-array pool has no free layer.");
        EngineLog2D.Information("TextureAtlas.ArrayPool", $"Created array pool {created.Index} for '{_options.Label}' with {layerCount} layers / {checked(PageGpuBytes() * layerCount):N0} bytes.");
        return (created, acquired);
    }

    private int DetermineNewPoolLayerCount()
    {
        var hardwareLayers = _textures.MaximumTextureArrayLayers;
        var configuredLayers = _options.ArrayLayersPerPool == 0 ? hardwareLayers : Math.Min(_options.ArrayLayersPerPool, hardwareLayers);
        var bytesPerLayer = PageGpuBytes();
        var budgetLayers = Math.Max(1L, _runtimeMaximumArrayPoolBytes / Math.Max(1L, bytesPerLayer));
        return (int)Math.Max(1L, Math.Min(configuredLayers, budgetLayers));
    }

    private long PageGpuBytes()
    {
        var levels = _options.MipPolicy == TextureAtlasMipPolicy2D.Generate ? _options.MipLevels : 1;
        long pixels = 0;
        for (var mip = 0; mip < levels; mip++)
            pixels = checked(pixels + (long)Math.Max(1, _options.PageWidth >> mip) * Math.Max(1, _options.PageHeight >> mip));
        return checked(pixels * 4L);
    }

    private void DestroyEmptyPage(int pageIndex)
    {
        var page = RequirePage(pageIndex);
        if (page.ActiveRegionCount != 0) return;
        var pool = _arrayPools[page.ArrayPoolIndex];
        pool.Release(page.TextureLayer);
        _pages[pageIndex] = null;
        if (pool.UsedLayers == 0)
        {
            if (_textures.IsAlive(pool.Texture)) _textures.Destroy(pool.Texture);
            pool.Texture = default;
            pool.Layers = Array.Empty<bool>();
            pool.Active = false;
            EngineLog2D.Information("TextureAtlas.ArrayPool", $"Destroyed empty array pool {pool.Index} for '{_options.Label}'.");
        }
        else EngineLog2D.Information("TextureAtlas.Page", $"Released logical atlas page {pageIndex} (pool {page.ArrayPoolIndex}, layer {page.TextureLayer}).");
    }

    private void UploadAllocation(Page page, AtlasRect2D allocation, int width, int height, ReadOnlySpan<byte> pixels, int sourceRowPitch, SpriteAlphaMode2D alphaMode)
    {
        var byteCount = checked(allocation.Width * allocation.Height * 4);
        var rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var destination = rented.AsSpan(0, byteCount);
            FillAllocationUpload(destination, width, height, pixels, sourceRowPitch, alphaMode);
            _textures.UpdatePremultipliedRgba8ArrayRegion(page.Texture, page.TextureLayer, allocation.X, allocation.Y, allocation.Width, allocation.Height, destination);
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private void FillAllocationUpload(Span<byte> result, int width, int height, ReadOnlySpan<byte> pixels, int sourceRowPitch, SpriteAlphaMode2D alphaMode)
    {
        var allocationWidth = checked(width + 2 * BorderPixels);
        var allocationHeight = checked(height + 2 * BorderPixels);
        var required = checked(allocationWidth * allocationHeight * 4);
        if (result.Length < required) throw new ArgumentException("Destination staging span is too small.", nameof(result));
        result[..required].Clear();
        var contentX = BorderPixels; var contentY = BorderPixels;
        var destinationPitch = checked(allocationWidth * 4); var tightSourcePitch = checked(width * 4);
        for (var row = 0; row < height; row++)
        {
            var src = pixels.Slice(row * sourceRowPitch, tightSourcePitch);
            var dst = result.Slice(checked((contentY + row) * destinationPitch + contentX * 4), tightSourcePitch);
            if (alphaMode == SpriteAlphaMode2D.Premultiplied) src.CopyTo(dst);
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var si=x*4; var a=src[si+3]; var di=si;
                    dst[di]=SpriteTextureRegistry2D.PremultiplyByte(src[si],a,_options.Srgb);
                    dst[di+1]=SpriteTextureRegistry2D.PremultiplyByte(src[si+1],a,_options.Srgb);
                    dst[di+2]=SpriteTextureRegistry2D.PremultiplyByte(src[si+2],a,_options.Srgb);
                    dst[di+3]=a;
                }
            }
        }
        var extrusion=_options.ExtrusionPixels; if(extrusion==0) return;
        var left=contentX-extrusion; var top=contentY-extrusion; var right=contentX+width+extrusion; var bottom=contentY+height+extrusion;
        for(var y=top;y<bottom;y++)
        {
            var sy=Math.Clamp(y,contentY,contentY+height-1);
            for(var x=left;x<right;x++)
            {
                if(x>=contentX&&x<contentX+width&&y>=contentY&&y<contentY+height) continue;
                var sx=Math.Clamp(x,contentX,contentX+width-1);
                result.Slice(sy*destinationPitch+sx*4,4).CopyTo(result.Slice(y*destinationPitch+x*4,4));
            }
        }
    }

    private void ValidatePixels(int width, int height, ReadOnlySpan<byte> pixels, SpriteAlphaMode2D alphaMode, ref int sourceRowPitch)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!Enum.IsDefined(alphaMode)) throw new ArgumentOutOfRangeException(nameof(alphaMode));
        var tightPitch = checked(width * 4);
        if (sourceRowPitch == 0) sourceRowPitch = tightPitch;
        if (sourceRowPitch < tightPitch) throw new ArgumentOutOfRangeException(nameof(sourceRowPitch));
        var required = checked((height - 1) * sourceRowPitch + tightPitch);
        if (pixels.Length < required)
            throw new ArgumentException($"Region requires at least {required} source bytes.", nameof(pixels));
    }

    private int AllocateRegionSlot()
    {
        int index;
        if (_freeCount > 0) index = _freeSlots[--_freeCount];
        else
        {
            if (_nextUnusedSlot == _states.Length) GrowRegions();
            index = _nextUnusedSlot++;
        }
        if (_generations[index] == 0) _generations[index] = 1;
        _states[index] = RegionState.Active;
        return index;
    }

    private void ReleaseRegionSlot(int index)
    {
        _states[index] = RegionState.Free;
        _pageIndices[index] = 0;
        _allocationRects[index] = default;
        _contentRects[index] = default;
        _labels[index] = null;
        _versions[index] = 0;
        _generations[index] = _generations[index] == uint.MaxValue ? 1u : _generations[index] + 1u;
        if (_freeCount == _freeSlots.Length) Array.Resize(ref _freeSlots, checked(_freeSlots.Length * 2));
        _freeSlots[_freeCount++] = index;
    }

    private int RequireActive(AtlasRegionHandle2D handle)
    {
        ThrowIfDisposed();
        if (!handle.IsValid || handle.AtlasId != AtlasId || (uint)handle.Index >= (uint)_states.Length ||
            _states[handle.Index] != RegionState.Active || _generations[handle.Index] != handle.Generation)
            throw new InvalidOperationException($"Atlas region handle is stale, foreign or inactive: {handle}.");
        return handle.Index;
    }

    private Page RequirePage(int pageIndex)
    {
        if ((uint)pageIndex >= (uint)_pages.Count || _pages[pageIndex] is not { } page)
            throw new InvalidOperationException($"Atlas page {pageIndex} is not active.");
        return page;
    }

    private AtlasRegionHandle2D HandleFor(int index) => new(AtlasId, index, _generations[index]);

    private AtlasRegionInfo2D GetRegionInfoLocked(int index)
    {
        var page = RequirePage(_pageIndices[index]);
        var content = _contentRects[index];
        var inset = _options.UvInsetPixels;
        return new AtlasRegionInfo2D(
            HandleFor(index),
            page.Index,
            page.ArrayPoolIndex,
            page.Texture,
            page.TextureLayer,
            _allocationRects[index],
            content,
            new SpriteUvRect2D(
                (content.X + inset) / _options.PageWidth,
                (content.Y + inset) / _options.PageHeight,
                (content.Right - inset) / _options.PageWidth,
                (content.Bottom - inset) / _options.PageHeight),
            _options.Sampling,
            content.Width,
            content.Height,
            _labels[index] ?? string.Empty,
            _versions[index]);
    }

    private void GrowRegions()
    {
        var next = checked(_states.Length * 2);
        Array.Resize(ref _states, next);
        Array.Resize(ref _generations, next);
        Array.Resize(ref _pageIndices, next);
        Array.Resize(ref _allocationRects, next);
        Array.Resize(ref _contentRects, next);
        Array.Resize(ref _labels, next);
        Array.Resize(ref _versions, next);
        Array.Resize(ref _freeSlots, next);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
