using System.Collections.Concurrent;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Assets;

public sealed class TextureAssetManager2D : IDisposable
{
    private enum SlotState : byte { Free, Active }
    private static int s_nextManagerId;
    private readonly object _gate = new();
    private readonly AssetManager2D _assets;
    private readonly SpriteTextureRegistry2D _textures;
    private readonly AtlasManager2D _atlases;
    private readonly bool _ownsAtlases;
    private readonly ConcurrentQueue<PendingUpload> _pending = new();
    private readonly Dictionary<ResourceKey2D, int> _keyIndex = new();
    private readonly Dictionary<AtlasPolicy, TextureAtlas2D> _policyAtlases = new();
    private readonly Dictionary<GpuContentKey, GpuContentEntry> _gpuContent = new();
    private SlotState[] _states = new SlotState[64];
    private uint[] _generations = new uint[64];
    private Entry?[] _entries = new Entry?[64];
    private int[] _free = new int[64];
    private int _freeCount;
    private int _nextUnused;
    private long _accessStamp;
    private long _uploadedBytes;
    private long _uploads;
    private long _gpuDedupeHits;
    private long _evictions;
    private long _hotReloads;
    private long _budgetAdmissionFailures;
    private long _gpuRestores;
    private long _gpuBudgetBytes;
    private bool _disposed;

    public TextureAssetManager2D(AssetManager2D assets, SpriteTextureRegistry2D textures, AtlasManager2D? atlases = null, long gpuBudgetBytes = 256L * 1024L * 1024L)
    {
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _textures = textures ?? throw new ArgumentNullException(nameof(textures));
        if (gpuBudgetBytes < 4L * 1024L * 1024L) throw new ArgumentOutOfRangeException(nameof(gpuBudgetBytes));
        GpuBudgetBytes = gpuBudgetBytes;
        _atlases = atlases ?? new AtlasManager2D(textures);
        _ownsAtlases = atlases is null;
        ManagerId = unchecked((uint)Interlocked.Increment(ref s_nextManagerId));
        if (ManagerId == 0) ManagerId = unchecked((uint)Interlocked.Increment(ref s_nextManagerId));
        _assets.RegisterImporter(new TextureAssetImporter2D());
        _assets.RegisterImporter(new CompiledTextureAssetImporter2D());
        _assets.RegisterImporter(new CompiledTextureAtlasAssetImporter2D());
        _assets.AssetInvalidated += OnAssetInvalidated;
        _textures.Resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public event EventHandler? Changed;
    public uint ManagerId { get; }
    public long GpuBudgetBytes
    {
        get => Volatile.Read(ref _gpuBudgetBytes);
        set
        {
            if (value < 4L * 1024L * 1024L) throw new ArgumentOutOfRangeException(nameof(value), "GPU texture budget must be at least 4 MiB.");

            var evicted = 0;
            var rejected = false;
            long residentBytes = 0;
            lock (_gate)
            {
                // Construction sets the budget before atlas ownership is established. No residency exists yet.
                if (_gpuBudgetBytes == 0)
                {
                    Volatile.Write(ref _gpuBudgetBytes, value);
                    return;
                }

                ThrowIfDisposed();
                var previous = _gpuBudgetBytes;
                if (value >= previous)
                {
                    Volatile.Write(ref _gpuBudgetBytes, value);
                    UpdateAtlasPoolLimitsLocked(value);
                    return;
                }

                // A hard physical budget must never become smaller than live residency merely because the
                // caller changed the property. Evict every unreferenced resident LRU candidate first; if
                // referenced content still prevents the target, keep the previous budget and fail explicitly.
                evicted = TrimToBudgetLocked(value);
                residentBytes = EstimateGpuBytesLocked();
                rejected = residentBytes > value;
                if (!rejected)
                {
                    Volatile.Write(ref _gpuBudgetBytes, value);
                    UpdateAtlasPoolLimitsLocked(value);
                }
            }

            if (evicted > 0) Changed?.Invoke(this, EventArgs.Empty);
            if (rejected)
                throw new TextureResidencyBudgetException2D(
                    $"Cannot lower GPU texture budget to {value:N0} bytes while {residentBytes:N0} physical GPU bytes remain referenced/resident. " +
                    "Release unused textures first or choose a budget at least as large as live residency. No CPU/software fallback is permitted.");
        }
    }
    public AssetManager2D Assets => _assets;
    public AtlasManager2D Atlases => _atlases;
    public SpriteTextureRegistry2D Textures => _textures;

    public async ValueTask<TextureAssetHandle2D> LoadAsync(ResourceKey2D key, TextureAssetLoadOptions2D options = default, CancellationToken cancellationToken = default)
    {
        options.Validate();
        int slot;
        long revision;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_keyIndex.TryGetValue(key, out slot) && IsActive(slot))
            {
                var cached = _entries[slot]!;
                if (cached.Options != options) throw new InvalidOperationException($"Texture asset '{key}' is already loaded with a different atlas policy. Use a distinct ResourceKey2D for a distinct GPU policy.");
                cached.ReferenceCount++;
                cached.LastAccessStamp = ++_accessStamp;
                return HandleFor(slot);
            }
            slot = AllocateSlot();
            revision = 1;
            _states[slot] = SlotState.Active;
            _entries[slot] = new Entry(key, options, ++_accessStamp);
            _keyIndex.Add(key, slot);
        }

        try
        {
            await QueueDecodedAsync(slot, revision, key, options, cancellationToken).ConfigureAwait(false);
            return HandleFor(slot);
        }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (IsActive(slot) && _entries[slot] is { } entry && entry.Revision == revision)
                {
                    entry.State = TextureAssetResidencyState2D.Faulted;
                    entry.Error = exception.ToString();
                    entry.Residency.TrySetException(exception);
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            throw;
        }
    }

    public ValueTask WaitUntilResidentAsync(TextureAssetHandle2D handle, CancellationToken cancellationToken = default)
    {
        Task task;
        lock (_gate)
        {
            var entry = _entries[RequireActive(handle)]!;
            if (entry.State == TextureAssetResidencyState2D.Resident) return ValueTask.CompletedTask;
            if (entry.State == TextureAssetResidencyState2D.Faulted) throw new InvalidOperationException(entry.Error ?? $"Texture asset {handle} failed.");
            task = entry.Residency.Task;
        }
        return new ValueTask(task.WaitAsync(cancellationToken));
    }

    /// <summary>Commits decoded images to atlas GPU resources. Call from the renderer/RHI owner path, never from async decode continuations.</summary>
    public int ProcessGpuUploads(int maximumItems = 32, long maximumBytes = 16L * 1024L * 1024L)
    {
        if (maximumItems < 1) throw new ArgumentOutOfRangeException(nameof(maximumItems));
        if (maximumBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        ThrowIfDisposed();
        var processed = 0;
        long bytes = 0;
        while (processed < maximumItems && _pending.TryPeek(out var next))
        {
            var decodedBytes = next.Decoded.Pixels.LongLength;
            if (processed > 0 && bytes + decodedBytes > maximumBytes) break;
            if (!_pending.TryDequeue(out var upload)) continue;
            try
            {
                CommitUpload(upload);
                bytes += decodedBytes;
                processed++;
            }
            catch (Exception exception)
            {
                FailUpload(upload, exception);
                throw;
            }
            finally
            {
                _assets.Release(upload.SourceHandle);
            }
        }
        if (processed > 0)
        {
            TrimToGpuBudget();
            Changed?.Invoke(this, EventArgs.Empty);
        }
        return processed;
    }

    public TextureAssetInfo2D GetInfo(TextureAssetHandle2D handle)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var entry = _entries[index]!;
            entry.LastAccessStamp = ++_accessStamp;
            return ToInfo(index, entry);
        }
    }

    public AtlasRegionInfo2D GetRegion(TextureAssetHandle2D handle)
    {
        lock (_gate)
        {
            var entry = _entries[RequireActive(handle)]!;
            if (entry.State != TextureAssetResidencyState2D.Resident || !entry.Region.Handle.IsValid)
                throw new InvalidOperationException($"Texture asset {handle} is not GPU-resident (state {entry.State}).");
            entry.LastAccessStamp = ++_accessStamp;
            return entry.Region;
        }
    }

    public bool TryGetRegion(TextureAssetHandle2D handle, out AtlasRegionInfo2D region)
    {
        lock (_gate)
        {
            if (!IsValid(handle)) { region = default; return false; }
            var entry = _entries[handle.Index]!;
            if (entry.State != TextureAssetResidencyState2D.Resident || !entry.Region.Handle.IsValid) { region = default; return false; }
            entry.LastAccessStamp = ++_accessStamp;
            region = entry.Region;
            return true;
        }
    }

    public void Release(TextureAssetHandle2D handle)
    {
        lock (_gate)
        {
            var entry = _entries[RequireActive(handle)]!;
            if (entry.ReferenceCount <= 0) throw new InvalidOperationException($"Texture asset {handle} has no references to release.");
            entry.ReferenceCount--;
            entry.LastAccessStamp = ++_accessStamp;
        }
        TrimToGpuBudget();
    }

    public int TrimToGpuBudget()
    {
        int evicted;
        lock (_gate)
        {
            ThrowIfDisposed();
            evicted = TrimToBudgetLocked(_gpuBudgetBytes);
        }
        if (evicted > 0) Changed?.Invoke(this, EventArgs.Empty);
        return evicted;
    }

    public TextureAssetManagerStatistics2D GetStatistics()
    {
        lock (_gate)
        {
            var active = 0;
            var resident = 0;
            for (var i = 0; i < _nextUnused; i++)
            {
                if (!IsActive(i)) continue;
                active++;
                if (_entries[i]!.State == TextureAssetResidencyState2D.Resident) resident++;
            }
            return new TextureAssetManagerStatistics2D(active, resident, _pending.Count, _gpuContent.Count, EstimateGpuBytesLocked(), GpuBudgetBytes,
                _uploadedBytes, _uploads, _gpuDedupeHits, _evictions, _hotReloads, _budgetAdmissionFailures, _gpuRestores);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _assets.AssetInvalidated -= OnAssetInvalidated;
            _textures.Resources.GpuStateInvalidated -= OnGpuStateInvalidated;
            for (var i = 0; i < _nextUnused; i++) if (IsActive(i)) ReleaseGpuContentLocked(_entries[i]!);
            _keyIndex.Clear();
            _gpuContent.Clear();
            _policyAtlases.Clear();
            Array.Clear(_entries);
            Array.Clear(_states);
            while (_pending.TryDequeue(out var pending)) _assets.Release(pending.SourceHandle);
        }
        if (_ownsAtlases) _atlases.Dispose();
        Changed = null;
    }

    private async ValueTask QueueDecodedAsync(int slot, long revision, ResourceKey2D key, TextureAssetLoadOptions2D options, CancellationToken cancellationToken)
    {
        var sourceHandle = await _assets.LoadAsync<DecodedTextureAsset2D>(key, cancellationToken).ConfigureAwait(false);
        var decoded = _assets.Get(sourceHandle);
        lock (_gate)
        {
            if (!IsActive(slot) || _entries[slot]!.Revision != revision)
            {
                _assets.Release(sourceHandle);
                return;
            }
            var entry = _entries[slot]!;
            entry.State = TextureAssetResidencyState2D.PendingGpuUpload;
            entry.ContentId = decoded.ContentId;
            entry.Width = decoded.Width;
            entry.Height = decoded.Height;
        }
        _pending.Enqueue(new PendingUpload(slot, _generations[slot], revision, sourceHandle, decoded, options));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitUpload(in PendingUpload upload)
    {
        lock (_gate)
        {
            if (!IsActive(upload.Slot) || _generations[upload.Slot] != upload.Generation) return;
            var entry = _entries[upload.Slot]!;
            if (entry.Revision != upload.Revision) return;
            var contentKey = new GpuContentKey(upload.Decoded.ContentId, upload.Options);
            AtlasRegionInfo2D region;
            if (_gpuContent.TryGetValue(contentKey, out var shared))
            {
                if (shared.NeedsRestore)
                {
                    shared.Atlas.UpdateRegion(shared.Region, upload.Decoded.Pixels, upload.Decoded.AlphaMode, upload.Decoded.Width * 4);
                    shared.NeedsRestore = false;
                    _uploadedBytes = checked(_uploadedBytes + upload.Decoded.Pixels.LongLength);
                    _uploads++;
                    _gpuRestores++;
                }
                shared.Users++;
                _gpuContent[contentKey] = shared;
                region = shared.Atlas.GetRegionInfo(shared.Region);
                _gpuDedupeHits++;
            }
            else
            {
                var atlas = GetOrCreateAtlasLocked(upload.Options);
                EnsureBudgetForRegionLocked(atlas, upload.Decoded.Width, upload.Decoded.Height, upload.Slot);
                var handle = atlas.AddRegion(upload.Decoded.Width, upload.Decoded.Height, upload.Decoded.Pixels,
                    upload.Decoded.AlphaMode, upload.Decoded.Width * 4, upload.Decoded.Label);
                region = atlas.GetRegionInfo(handle);
                _gpuContent.Add(contentKey, new GpuContentEntry(atlas, handle, 1));
                _uploadedBytes = checked(_uploadedBytes + upload.Decoded.Pixels.LongLength);
                _uploads++;
            }
            ReleaseGpuContentLocked(entry);
            entry.GpuKey = contentKey;
            entry.HasGpuKey = true;
            entry.Region = region;
            entry.ContentId = upload.Decoded.ContentId;
            entry.Width = upload.Decoded.Width;
            entry.Height = upload.Decoded.Height;
            entry.State = TextureAssetResidencyState2D.Resident;
            entry.Error = null;
            entry.LastAccessStamp = ++_accessStamp;
            entry.Residency.TrySetResult(true);
        }
    }

    private TextureAtlas2D GetOrCreateAtlasLocked(TextureAssetLoadOptions2D options)
    {
        var policy = new AtlasPolicy(options.Srgb, options.Sampling, options.Mipmapped);
        if (_policyAtlases.TryGetValue(policy, out var atlas))
        {
            atlas.SetRuntimeArrayPoolByteLimit(AssetAtlasPoolByteLimit(options.Mipmapped, _gpuBudgetBytes));
            return atlas;
        }
        var suffix = $"{(options.Srgb ? "srgb" : "linear")}-{options.Sampling.ToString().ToLowerInvariant()}-{(options.Mipmapped ? "mip" : "nomip")}";
        var mipLevels = options.Mipmapped ? 4 : 1;
        atlas = _atlases.CreateDynamic($"asset-{suffix}", new TextureAtlasOptions2D
        {
            PageWidth = 2048,
            PageHeight = 2048,
            MaximumPages = 64,
            MaximumArrayPoolBytes = 64L * 1024L * 1024L,
            PageResidency = Avalonia2D.Graphics.Rhi.RhiResourceResidency2D.GpuMutable,
            Srgb = options.Srgb,
            Sampling = options.Sampling,
            MipPolicy = options.Mipmapped ? TextureAtlasMipPolicy2D.Generate : TextureAtlasMipPolicy2D.Disabled,
            MipLevels = mipLevels,
            PaddingPixels = 1,
            ExtrusionPixels = options.Mipmapped ? 8 : 1,
            UvInsetPixels = 0.5f,
            Label = $"asset-{suffix}"
        });
        atlas.SetRuntimeArrayPoolByteLimit(AssetAtlasPoolByteLimit(options.Mipmapped, _gpuBudgetBytes));
        _policyAtlases.Add(policy, atlas);
        return atlas;
    }

    private void OnAssetInvalidated(object? sender, AssetSourceChangedEventArgs2D e)
    {
        int slot;
        long revision;
        TextureAssetLoadOptions2D options;
        lock (_gate)
        {
            if (_disposed || !_keyIndex.TryGetValue(e.Key, out slot) || !IsActive(slot)) return;
            var entry = _entries[slot]!;
            revision = ++entry.Revision;
            options = entry.Options;
            entry.State = TextureAssetResidencyState2D.Loading;
            entry.Error = null;
            entry.Residency = NewResidencySource();
            _hotReloads++;
        }
        _ = ReloadInvalidatedAsync(slot, revision, e.Key, options);
    }

    private async Task ReloadInvalidatedAsync(int slot, long revision, ResourceKey2D key, TextureAssetLoadOptions2D options)
    {
        try { await QueueDecodedAsync(slot, revision, key, options, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception)
        {
            lock (_gate)
            {
                if (IsActive(slot) && _entries[slot] is { } entry && entry.Revision == revision)
                {
                    entry.State = TextureAssetResidencyState2D.Faulted;
                    entry.Error = exception.ToString();
                    entry.Residency.TrySetException(exception);
                }
            }
            EngineLog2D.Error("Assets.HotReload", $"Failed to reload texture '{key}'.", exception);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnGpuStateInvalidated(object? sender, Avalonia2D.Graphics.Rhi.RhiGpuStateInvalidatedEventArgs2D e)
    {
        List<(int Slot, long Revision, ResourceKey2D Key, TextureAssetLoadOptions2D Options)> restores = new();
        lock (_gate)
        {
            if (_disposed) return;
            if (_gpuContent.Count != 0)
            {
                var keys = _gpuContent.Keys.ToArray();
                foreach (var key in keys)
                {
                    var content = _gpuContent[key];
                    content.NeedsRestore = true;
                    _gpuContent[key] = content;
                }
            }
            for (var slot = 0; slot < _nextUnused; slot++)
            {
                if (!IsActive(slot)) continue;
                var entry = _entries[slot]!;
                if (entry.State != TextureAssetResidencyState2D.Resident || !entry.HasGpuKey) continue;
                entry.State = TextureAssetResidencyState2D.Loading;
                entry.Error = null;
                entry.Residency = NewResidencySource();
                restores.Add((slot, entry.Revision, entry.Key, entry.Options));
            }
        }
        foreach (var restore in restores)
            _ = ReloadInvalidatedAsync(restore.Slot, restore.Revision, restore.Key, restore.Options);
        if (restores.Count != 0)
            EngineLog2D.Information("TextureAsset.Restore", $"Queued {restores.Count} texture assets for GPU-only atlas restoration after context generation {e.ContextGeneration}.");
    }

    private void ReleaseGpuContentLocked(Entry entry)
    {
        if (!entry.HasGpuKey) return;
        if (_gpuContent.TryGetValue(entry.GpuKey, out var content))
        {
            content.Users--;
            if (content.Users <= 0)
            {
                if (content.Atlas.IsAlive(content.Region)) content.Atlas.RemoveRegion(content.Region);
                _gpuContent.Remove(entry.GpuKey);
            }
            else _gpuContent[entry.GpuKey] = content;
        }
        entry.HasGpuKey = false;
        entry.GpuKey = default;
        entry.Region = default;
    }

    private void EvictSlotLocked(int slot)
    {
        var entry = _entries[slot]!;
        ReleaseGpuContentLocked(entry);
        _keyIndex.Remove(entry.Key);
        entry.Residency.TrySetException(new InvalidOperationException($"Texture asset '{entry.Key}' was evicted before becoming resident."));
        _entries[slot] = null;
        _states[slot] = SlotState.Free;
        var generation = unchecked(_generations[slot] + 1u);
        _generations[slot] = generation == 0 ? 1u : generation;
        if (_freeCount == _free.Length) Array.Resize(ref _free, checked(_free.Length * 2));
        _free[_freeCount++] = slot;
        _evictions++;
    }

    private static long AssetAtlasPoolByteLimit(bool mipmapped, long totalBudgetBytes)
        => Math.Min(64L * 1024L * 1024L, Math.Max(AssetAtlasPageBytes(mipmapped), totalBudgetBytes / 4));

    private void UpdateAtlasPoolLimitsLocked(long totalBudgetBytes)
    {
        foreach (var pair in _policyAtlases)
            pair.Value.SetRuntimeArrayPoolByteLimit(AssetAtlasPoolByteLimit(pair.Key.Mipmapped, totalBudgetBytes));
    }

    private static long AssetAtlasPageBytes(bool mipmapped)
    {
        const int size = 2048;
        var levels = mipmapped ? 4 : 1;
        long bytes = 0;
        for (var mip = 0; mip < levels; mip++)
            bytes = checked(bytes + (long)Math.Max(1, size >> mip) * Math.Max(1, size >> mip) * 4L);
        return bytes;
    }

    private long EstimateGpuBytesLocked()
    {
        long bytes = 0;
        foreach (var atlas in _policyAtlases.Values)
            bytes = checked(bytes + atlas.GetStatistics().ResidentGpuBytes);
        return bytes;
    }

    private int TrimToBudgetLocked(long targetBudgetBytes)
    {
        var evicted = 0;
        while (EstimateGpuBytesLocked() > targetBudgetBytes)
        {
            var candidate = -1;
            var oldest = long.MaxValue;
            for (var i = 0; i < _nextUnused; i++)
            {
                if (!IsActive(i)) continue;
                var entry = _entries[i]!;
                if (entry.ReferenceCount != 0 || entry.State != TextureAssetResidencyState2D.Resident || entry.LastAccessStamp >= oldest) continue;
                candidate = i;
                oldest = entry.LastAccessStamp;
            }
            if (candidate < 0) break;
            EvictSlotLocked(candidate);
            evicted++;
        }
        return evicted;
    }

    private void EnsureBudgetForRegionLocked(TextureAtlas2D atlas, int width, int height, int protectedSlot)
    {
        while (true)
        {
            var current = EstimateGpuBytesLocked();
            var additional = atlas.EstimateAdditionalResidentBytesForRegion(width, height);
            if (additional <= GpuBudgetBytes && current <= GpuBudgetBytes - additional) return;

            var candidate = -1;
            var oldest = long.MaxValue;
            for (var i = 0; i < _nextUnused; i++)
            {
                if (i == protectedSlot || !IsActive(i)) continue;
                var entry = _entries[i]!;
                if (entry.ReferenceCount != 0 || entry.State != TextureAssetResidencyState2D.Resident || entry.LastAccessStamp >= oldest) continue;
                candidate = i;
                oldest = entry.LastAccessStamp;
            }
            if (candidate < 0)
            {
                _budgetAdmissionFailures++;
                throw new TextureResidencyBudgetException2D(
                    $"Texture residency admission requires {additional:N0} additional GPU bytes with {current:N0}/{GpuBudgetBytes:N0} already resident. " +
                    "No unreferenced resident asset can be evicted; increase GpuBudgetBytes or release unused textures. No CPU/software fallback is permitted.");
            }
            EvictSlotLocked(candidate);
        }
    }

    private void FailUpload(in PendingUpload upload, Exception exception)
    {
        lock (_gate)
        {
            if (!IsActive(upload.Slot) || _generations[upload.Slot] != upload.Generation) return;
            var entry = _entries[upload.Slot]!;
            if (entry.Revision != upload.Revision) return;
            entry.State = TextureAssetResidencyState2D.Faulted;
            entry.Error = exception.ToString();
            entry.Residency.TrySetException(exception);
        }
        EngineLog2D.Error("TextureAsset.Upload", $"GPU texture upload failed for slot {upload.Slot}: {exception.Message}", exception);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private TextureAssetInfo2D ToInfo(int index, Entry entry)
        => new(HandleFor(index), entry.Key, entry.ContentId, entry.State, entry.Width, entry.Height, entry.ReferenceCount,
            entry.Region, entry.Options, entry.Revision, entry.Error);

    private int AllocateSlot()
    {
        if (_freeCount > 0) return _free[--_freeCount];
        if (_nextUnused == _states.Length)
        {
            var next = checked(_states.Length * 2);
            Array.Resize(ref _states, next);
            Array.Resize(ref _generations, next);
            Array.Resize(ref _entries, next);
            Array.Resize(ref _free, next);
        }
        var slot = _nextUnused++;
        if (_generations[slot] == 0) _generations[slot] = 1;
        return slot;
    }

    private TextureAssetHandle2D HandleFor(int slot) => new(ManagerId, slot, _generations[slot]);
    private bool IsActive(int slot) => (uint)slot < (uint)_states.Length && _states[slot] == SlotState.Active;
    private bool IsValid(TextureAssetHandle2D handle) => handle.IsValid && handle.ManagerId == ManagerId && IsActive(handle.Index) && _generations[handle.Index] == handle.Generation;
    private int RequireActive(TextureAssetHandle2D handle)
    {
        ThrowIfDisposed();
        if (!IsValid(handle)) throw new InvalidOperationException($"Texture asset handle {handle} is invalid or stale.");
        return handle.Index;
    }
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
    private static TaskCompletionSource<bool> NewResidencySource() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly record struct PendingUpload(int Slot, uint Generation, long Revision, AssetHandle2D<DecodedTextureAsset2D> SourceHandle, DecodedTextureAsset2D Decoded, TextureAssetLoadOptions2D Options);
    private readonly record struct AtlasPolicy(bool Srgb, SpriteSampling2D Sampling, bool Mipmapped);
    private readonly record struct GpuContentKey(AssetContentId2D ContentId, TextureAssetLoadOptions2D Options);
    private struct GpuContentEntry
    {
        public GpuContentEntry(TextureAtlas2D atlas, AtlasRegionHandle2D region, int users) { Atlas = atlas; Region = region; Users = users; NeedsRestore = false; }
        public TextureAtlas2D Atlas;
        public AtlasRegionHandle2D Region;
        public int Users;
        public bool NeedsRestore;
    }

    private sealed class Entry
    {
        public Entry(ResourceKey2D key, TextureAssetLoadOptions2D options, long accessStamp)
        {
            Key = key;
            Options = options;
            State = TextureAssetResidencyState2D.Loading;
            ReferenceCount = 1;
            Revision = 1;
            LastAccessStamp = accessStamp;
            Residency = NewResidencySource();
        }
        public ResourceKey2D Key;
        public TextureAssetLoadOptions2D Options;
        public AssetContentId2D ContentId;
        public TextureAssetResidencyState2D State;
        public int Width;
        public int Height;
        public int ReferenceCount;
        public AtlasRegionInfo2D Region;
        public long Revision;
        public long LastAccessStamp;
        public string? Error;
        public bool HasGpuKey;
        public GpuContentKey GpuKey;
        public TaskCompletionSource<bool> Residency;
    }
}
