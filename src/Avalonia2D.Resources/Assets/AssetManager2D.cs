using Avalonia2D.Core.Diagnostics;

namespace Avalonia2D.Resources.Assets;

public interface IAssetImporter2D
{
    Type AssetType { get; }
    bool CanImport(in AssetSource2D source);
    ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default);
}

public abstract class AssetImporter2D<T> : IAssetImporter2D where T : class
{
    public Type AssetType => typeof(T);
    public abstract bool CanImport(in AssetSource2D source);
    public abstract ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default);
}

public sealed class AssetManager2D : IDisposable
{
    private enum SlotState : byte { Free, Active }
    private static int s_nextManagerId;
    private readonly object _gate = new();
    private readonly List<IAssetProvider2D> _providers = new();
    private readonly Dictionary<Type, IAssetImporter2D> _importers = new();
    private readonly Dictionary<LookupKey, int> _keyIndex = new();
    private readonly Dictionary<ContentKey, int> _contentIndex = new();
    private readonly Dictionary<LookupKey, PendingLoad> _inflight = new();
    private readonly Dictionary<ResourceKey2D, HashSet<ResourceKey2D>> _dependentsByDependency = new();
    private readonly Dictionary<ResourceKey2D, HashSet<ResourceKey2D>> _dependenciesByAsset = new();
    private readonly Dictionary<ResourceKey2D, long> _invalidationRevisionByKey = new();
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private SlotState[] _states = new SlotState[64];
    private uint[] _generations = new uint[64];
    private Entry?[] _entries = new Entry?[64];
    private int[] _freeSlots = new int[64];
    private int _freeCount;
    private int _nextUnused;
    private long _residentBytes;
    private long _accessStamp;
    private long _cacheHits;
    private long _cacheMisses;
    private long _dedupeHits;
    private long _evictions;
    private long _invalidations;
    private long _invalidationRevision;
    private long _cpuBudgetBytes;
    private bool _disposed;

    public AssetManager2D(long cpuBudgetBytes = 256L * 1024L * 1024L)
    {
        if (cpuBudgetBytes < 1L * 1024L * 1024L) throw new ArgumentOutOfRangeException(nameof(cpuBudgetBytes));
        CpuBudgetBytes = cpuBudgetBytes;
        ManagerId = unchecked((uint)Interlocked.Increment(ref s_nextManagerId));
        if (ManagerId == 0) ManagerId = unchecked((uint)Interlocked.Increment(ref s_nextManagerId));
    }

    public event EventHandler<AssetSourceChangedEventArgs2D>? AssetInvalidated;
    public uint ManagerId { get; }
    public long CpuBudgetBytes
    {
        get => Volatile.Read(ref _cpuBudgetBytes);
        set
        {
            if (value < 1L * 1024L * 1024L) throw new ArgumentOutOfRangeException(nameof(value), "CPU asset budget must be at least 1 MiB.");
            Volatile.Write(ref _cpuBudgetBytes, value);
        }
    }

    public void AddProvider(IAssetProvider2D provider, bool prepend = false)
    {
        ArgumentNullException.ThrowIfNull(provider);
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_providers.Contains(provider)) return;
            if (prepend) _providers.Insert(0, provider); else _providers.Add(provider);
            if (provider is IAssetChangeSource2D changes) changes.SourceChanged += OnSourceChanged;
        }
    }

    public void RegisterImporter(IAssetImporter2D importer)
    {
        ArgumentNullException.ThrowIfNull(importer);
        lock (_gate)
        {
            ThrowIfDisposed();
            _importers[importer.AssetType] = importer;
        }
    }

    public async ValueTask<AssetHandle2D<T>> LoadAsync<T>(ResourceKey2D key, CancellationToken cancellationToken = default) where T : class
    {
        var lookup = new LookupKey(typeof(T), key);
        PendingLoad pending;
        var startLoad = false;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_keyIndex.TryGetValue(lookup, out var existing) && IsActive(existing))
            {
                var entry = _entries[existing]!;
                entry.ReferenceCount++;
                entry.LastAccessStamp = ++_accessStamp;
                _cacheHits++;
                return HandleFor<T>(existing);
            }
            _cacheMisses++;
            if (!_inflight.TryGetValue(lookup, out pending!))
            {
                pending = new PendingLoad();
                _inflight.Add(lookup, pending);
                startLoad = true;
            }
            pending.WaiterCount = checked(pending.WaiterCount + 1);
        }

        // The shared load belongs to the manager lifetime, not to whichever caller happened to create it.
        // Each caller can independently cancel its wait without poisoning other waiters for the same asset.
        if (startLoad) _ = LoadIntoCacheAsync<T>(lookup, key, pending);

        try
        {
            var resolved = await pending.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                ThrowIfDisposed();
                if (!IsActive(resolved)) throw new InvalidOperationException($"Asset '{key}' was evicted while its load was completing.");
                var entry = _entries[resolved]!;
                entry.ReferenceCount++;
                entry.LastAccessStamp = ++_accessStamp;
                return HandleFor<T>(resolved);
            }
        }
        finally
        {
            FinishWaiter(lookup, pending);
        }
    }

    private async Task LoadIntoCacheAsync<T>(LookupKey lookup, ResourceKey2D key, PendingLoad pending) where T : class
    {
        object? importedValue = null;
        try
        {
            var cancellationToken = _lifetimeCancellation.Token;
            IAssetImporter2D importer;
            lock (_gate)
            {
                ThrowIfDisposed();
                importer = _importers.TryGetValue(typeof(T), out var registered)
                    ? registered
                    : throw new AssetImporterNotFoundException2D(typeof(T));
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long loadRevision;
                lock (_gate)
                {
                    ThrowIfDisposed();
                    loadRevision = _invalidationRevision;
                }

                var source = await ResolveSourceAsync(key, cancellationToken).ConfigureAwait(false);
                if (!importer.CanImport(in source))
                    throw new InvalidDataException($"Importer '{importer.GetType().Name}' cannot import '{key}' ({source.ContentType}).");
                var contentId = source.ContentId;
                var imported = await importer.ImportAsync(source, new AssetImportContext2D(key, contentId, source.ContentType), cancellationToken).ConfigureAwait(false);
                importedValue = imported.Value;
                if (importedValue is null)
                    throw new InvalidDataException($"Importer '{importer.GetType().Name}' returned null for requested '{typeof(T).FullName}'.");
                if (imported.EstimatedBytes < 0)
                    throw new InvalidDataException($"Importer '{importer.GetType().Name}' returned a negative estimated byte count.");
                if (!typeof(T).IsInstanceOfType(importedValue))
                    throw new InvalidDataException($"Importer '{importer.GetType().Name}' returned '{importedValue.GetType().FullName}' for requested '{typeof(T).FullName}'.");
                var dependencies = imported.Dependencies is null || imported.Dependencies.Count == 0
                    ? Array.Empty<ResourceKey2D>()
                    : imported.Dependencies.Distinct().ToArray();
                if (dependencies.Contains(key))
                    throw new InvalidDataException($"Importer '{importer.GetType().Name}' declared '{key}' as its own dependency.");

                int slot;
                var retry = false;
                lock (_gate)
                {
                    ThrowIfDisposed();
                    if (WasInvalidatedSinceLocked(key, dependencies, loadRevision))
                    {
                        retry = true;
                        slot = -1;
                    }
                    else
                    {
                        var contentKey = new ContentKey(typeof(T), contentId);
                        if (_contentIndex.TryGetValue(contentKey, out var deduped) && IsActive(deduped) && DependenciesMatchLocked(_entries[deduped]!.PrimaryKey, dependencies))
                        {
                            slot = deduped;
                            var entry = _entries[slot]!;
                            entry.LastAccessStamp = ++_accessStamp;
                            entry.Keys.Add(key);
                            _keyIndex[lookup] = slot;
                            _dedupeHits++;
                        }
                        else
                        {
                            // Validate arithmetic before mutating slot/index state so an overflow cannot leave a half-published cache entry.
                            var nextResidentBytes = checked(_residentBytes + imported.EstimatedBytes);
                            slot = AllocateSlot();
                            _states[slot] = SlotState.Active;
                            _entries[slot] = new Entry(importedValue, typeof(T), contentId, imported.EstimatedBytes, source.VersionToken, key, ++_accessStamp);
                            _residentBytes = nextResidentBytes;
                            _keyIndex[lookup] = slot;
                            _contentIndex[contentKey] = slot;
                            importedValue = null; // cache owns the imported value only after every throwing operation above succeeded
                        }
                        SetDependenciesLocked(key, dependencies);
                        pending.PublishedSlot = slot;
                        pending.ProducerCompleted = true;
                        pending.Completion.TrySetResult(slot);
                    }
                }

                if (retry)
                {
                    // Source/dependency hot reload raced this import. The just-created object never becomes observable.
                    // Dispose it and restart against the newest source revision instead of resurrecting stale cache state.
                    DisposeValue(importedValue);
                    importedValue = null;
                    continue;
                }

                FinishProducer(lookup, pending);
                // Content-deduplicated values are redundant and must not leak.
                DisposeValue(importedValue);
                importedValue = null;
                return;
            }
        }
        catch (Exception exception)
        {
            DisposeValue(importedValue);
            lock (_gate) pending.ProducerCompleted = true;
            pending.Completion.TrySetException(exception);
            FinishProducer(lookup, pending);
        }
    }

    public T Get<T>(AssetHandle2D<T> handle) where T : class
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var entry = _entries[index]!;
            entry.LastAccessStamp = ++_accessStamp;
            return (T)entry.Value;
        }
    }

    public bool TryGet<T>(AssetHandle2D<T> handle, out T? value) where T : class
    {
        lock (_gate)
        {
            if (_disposed || !IsValid(handle)) { value = null; return false; }
            var entry = _entries[handle.Index]!;
            entry.LastAccessStamp = ++_accessStamp;
            value = (T)entry.Value;
            return true;
        }
    }

    public AssetInfo2D GetInfo<T>(AssetHandle2D<T> handle) where T : class
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var entry = _entries[index]!;
            return new AssetInfo2D(entry.PrimaryKey, entry.AssetType, entry.ContentId, entry.ReferenceCount, entry.Pinned,
                entry.EstimatedBytes, entry.LastAccessStamp, entry.VersionToken);
        }
    }

    public void Release<T>(AssetHandle2D<T> handle) where T : class
    {
        object? dispose = null;
        lock (_gate)
        {
            var index = RequireActive(handle);
            var entry = _entries[index]!;
            if (entry.ReferenceCount <= 0) throw new InvalidOperationException($"Asset {handle} has no references to release.");
            entry.ReferenceCount--;
            entry.LastAccessStamp = ++_accessStamp;
            if (entry.ReferenceCount == 0 && entry.Keys.Count == 0 && !entry.Pinned) dispose = EvictLocked(index);
        }
        if (dispose is not null) DisposeValue(dispose);
        else TrimToBudget();
    }

    public void SetPinned<T>(AssetHandle2D<T> handle, bool pinned) where T : class
    {
        object? dispose = null;
        lock (_gate)
        {
            var index = RequireActive(handle);
            var entry = _entries[index]!;
            entry.Pinned = pinned;
            if (!pinned && entry.ReferenceCount == 0 && entry.Keys.Count == 0) dispose = EvictLocked(index);
        }
        if (dispose is not null) DisposeValue(dispose);
        else if (!pinned) TrimToBudget();
    }

    public int TrimToBudget()
    {
        List<object>? dispose = null;
        var evicted = 0;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_residentBytes <= CpuBudgetBytes) return 0;
            while (_residentBytes > CpuBudgetBytes)
            {
                var candidate = -1;
                var oldest = long.MaxValue;
                for (var i = 0; i < _nextUnused; i++)
                {
                    if (!IsActive(i)) continue;
                    var entry = _entries[i]!;
                    if (entry.ReferenceCount != 0 || entry.Pinned || IsReservedByPendingLoadLocked(i) || entry.LastAccessStamp >= oldest) continue;
                    candidate = i;
                    oldest = entry.LastAccessStamp;
                }
                if (candidate < 0) break;
                var value = EvictLocked(candidate);
                (dispose ??= new List<object>()).Add(value);
                evicted++;
            }
        }
        if (dispose is not null) foreach (var value in dispose) DisposeValue(value);
        return evicted;
    }

    public AssetManagerStatistics2D GetStatistics()
    {
        lock (_gate)
        {
            var active = 0;
            for (var i = 0; i < _nextUnused; i++) if (IsActive(i)) active++;
            return new AssetManagerStatistics2D(active, _keyIndex.Count, _inflight.Count, _residentBytes, CpuBudgetBytes,
                _cacheHits, _cacheMisses, _dedupeHits, _evictions, _invalidations);
        }
    }

    /// <summary>Replaces the dependency set of an imported/derived asset. Hot reload invalidates dependents transitively.</summary>
    public void SetDependencies(ResourceKey2D asset, ReadOnlySpan<ResourceKey2D> dependencies)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            SetDependenciesLocked(asset, dependencies);
        }
    }

    private void SetDependenciesLocked(ResourceKey2D asset, ReadOnlySpan<ResourceKey2D> dependencies)
    {
        RemoveDependencyEdgesLocked(asset);
        if (dependencies.IsEmpty) return;
        var unique = new HashSet<ResourceKey2D>();
        for (var i = 0; i < dependencies.Length; i++)
        {
            var dependency = dependencies[i];
            if (dependency == asset) throw new ArgumentException("An asset cannot depend on itself.", nameof(dependencies));
            if (!unique.Add(dependency)) continue;
            if (!_dependentsByDependency.TryGetValue(dependency, out var dependents)) _dependentsByDependency.Add(dependency, dependents = new HashSet<ResourceKey2D>());
            dependents.Add(asset);
        }
        _dependenciesByAsset[asset] = unique;
    }

    public void ClearDependencies(ResourceKey2D asset)
    {
        lock (_gate) { ThrowIfDisposed(); RemoveDependencyEdgesLocked(asset); }
    }

    public ResourceKey2D[] CaptureDependencies(ResourceKey2D asset)
    {
        lock (_gate) return _dependenciesByAsset.TryGetValue(asset, out var set) ? set.OrderBy(static item => item.Value, StringComparer.Ordinal).ToArray() : Array.Empty<ResourceKey2D>();
    }

    public void Invalidate(ResourceKey2D key)
    {
        List<ResourceKey2D> changed = new();
        List<object>? dispose = null;
        lock (_gate)
        {
            ThrowIfDisposed();
            var queue = new Queue<ResourceKey2D>();
            var visited = new HashSet<ResourceKey2D>();
            queue.Enqueue(key);
            while (queue.Count != 0)
            {
                var current = queue.Dequeue();
                if (!visited.Add(current)) continue;
                var revision = checked(++_invalidationRevision);
                _invalidationRevisionByKey[current] = revision;
                var aliases = _keyIndex.Keys.Where(item => item.Key == current).ToArray();
                foreach (var lookup in aliases)
                {
                    if (!_keyIndex.Remove(lookup, out var slot) || !IsActive(slot)) continue;
                    var entry = _entries[slot]!;
                    entry.Keys.Remove(current);
                    if (entry.PrimaryKey == current && entry.Keys.Count != 0)
                        entry.PrimaryKey = SelectDeterministicPrimaryKey(entry.Keys);
                    // A dependency-invalidated derived asset must not be rediscovered through content dedupe
                    // when its own source bytes/content id are unchanged. Existing handles remain valid, but
                    // every subsequent lookup is forced through the importer against the new dependency state.
                    RemoveContentIndexIfOwnedLocked(entry, slot);
                    if (entry.Keys.Count == 0 && entry.ReferenceCount == 0 && !entry.Pinned && !IsReservedByPendingLoadLocked(slot))
                        (dispose ??= new List<object>()).Add(EvictLocked(slot));
                }
                // Dependency invalidation is semantic even when the derived asset is currently evicted:
                // listeners (GPU caches/import pipelines) still need to discard their own derived residency.
                changed.Add(current);
                if (_dependentsByDependency.TryGetValue(current, out var dependents))
                    foreach (var dependent in dependents.OrderBy(static item => item.Value, StringComparer.Ordinal)) queue.Enqueue(dependent);
            }
            if (changed.Count != 0) _invalidations = checked(_invalidations + changed.Count);
        }
        if (dispose is not null) foreach (var value in dispose) DisposeValue(value);
        foreach (var changedKey in changed)
        {
            EngineLog2D.Information("Assets.HotReload", $"Invalidated asset source '{changedKey}'.");
            AssetInvalidated?.Invoke(this, new AssetSourceChangedEventArgs2D(changedKey));
        }
    }

    public void Dispose()
    {
        List<object> values = new();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var provider in _providers)
                if (provider is IAssetChangeSource2D changes) changes.SourceChanged -= OnSourceChanged;
            for (var i = 0; i < _nextUnused; i++) if (IsActive(i) && _entries[i] is { } entry) values.Add(entry.Value);
            foreach (var pending in _inflight.Values) pending.Completion.TrySetException(new ObjectDisposedException(nameof(AssetManager2D)));
            _providers.Clear();
            _importers.Clear();
            _keyIndex.Clear();
            _contentIndex.Clear();
            _inflight.Clear();
            _dependentsByDependency.Clear();
            _dependenciesByAsset.Clear();
            _invalidationRevisionByKey.Clear();
            Array.Clear(_entries);
            Array.Clear(_states);
            _residentBytes = 0;
        }
        _lifetimeCancellation.Cancel();
        foreach (var value in values) DisposeValue(value);
        _lifetimeCancellation.Dispose();
        AssetInvalidated = null;
    }

    private async ValueTask<AssetSource2D> ResolveSourceAsync(ResourceKey2D key, CancellationToken cancellationToken)
    {
        IAssetProvider2D[] providers;
        lock (_gate) providers = _providers.ToArray();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = await provider.TryLoadAsync(key, cancellationToken).ConfigureAwait(false);
            if (source is { } resolved)
            {
                if (resolved.Bytes.IsEmpty) throw new InvalidDataException($"Provider '{provider.Name}' returned an empty source for '{key}'.");
                return resolved;
            }
        }
        throw new AssetNotFoundException2D(key);
    }

    private void OnSourceChanged(object? sender, AssetSourceChangedEventArgs2D e)
    {
        try { Invalidate(e.Key); }
        catch (ObjectDisposedException) { }
    }

    private void FinishWaiter(LookupKey lookup, PendingLoad pending)
    {
        var shouldTrim = false;
        object? dispose = null;
        lock (_gate)
        {
            if (pending.WaiterCount <= 0)
                throw new InvalidOperationException("Asset load waiter accounting underflowed.");
            pending.WaiterCount--;
            if (pending.WaiterCount == 0 && pending.ProducerCompleted)
            {
                if (_inflight.TryGetValue(lookup, out var current) && ReferenceEquals(current, pending))
                    _inflight.Remove(lookup);
                if (!_disposed && IsActive(pending.PublishedSlot))
                {
                    var entry = _entries[pending.PublishedSlot]!;
                    if (entry.ReferenceCount == 0 && entry.Keys.Count == 0 && !entry.Pinned)
                        dispose = EvictLocked(pending.PublishedSlot);
                }
                shouldTrim = !_disposed;
            }
        }
        if (dispose is not null) DisposeValue(dispose);
        if (shouldTrim) TryTrimToBudget();
    }

    private bool IsReservedByPendingLoadLocked(int slot)
    {
        foreach (var pending in _inflight.Values)
            if (pending.ProducerCompleted && pending.WaiterCount > 0 && pending.PublishedSlot == slot) return true;
        return false;
    }

    private void FinishProducer(LookupKey lookup, PendingLoad pending)
    {
        var shouldTrim = false;
        lock (_gate)
        {
            if (pending.WaiterCount == 0)
            {
                if (_inflight.TryGetValue(lookup, out var current) && ReferenceEquals(current, pending))
                    _inflight.Remove(lookup);
                shouldTrim = !_disposed;
            }
        }
        if (shouldTrim) TryTrimToBudget();
    }

    private void TryTrimToBudget()
    {
        try { TrimToBudget(); }
        catch (ObjectDisposedException) { }
    }


    private bool WasInvalidatedSinceLocked(ResourceKey2D key, ReadOnlySpan<ResourceKey2D> dependencies, long revision)
    {
        if (_invalidationRevisionByKey.TryGetValue(key, out var ownRevision) && ownRevision > revision) return true;
        for (var i = 0; i < dependencies.Length; i++)
            if (_invalidationRevisionByKey.TryGetValue(dependencies[i], out var dependencyRevision) && dependencyRevision > revision) return true;
        return false;
    }

    private static ResourceKey2D SelectDeterministicPrimaryKey(HashSet<ResourceKey2D> keys)
    {
        ResourceKey2D selected = default;
        var hasSelected = false;
        foreach (var key in keys)
        {
            if (hasSelected && string.CompareOrdinal(key.Value, selected.Value) >= 0) continue;
            selected = key;
            hasSelected = true;
        }
        if (!hasSelected) throw new InvalidOperationException("Cannot select a primary key from an empty asset alias set.");
        return selected;
    }

    private bool DependenciesMatchLocked(ResourceKey2D existingAsset, ReadOnlySpan<ResourceKey2D> dependencies)
    {
        if (!_dependenciesByAsset.TryGetValue(existingAsset, out var existing)) return dependencies.IsEmpty;
        if (existing.Count != dependencies.Length) return false;
        for (var i = 0; i < dependencies.Length; i++) if (!existing.Contains(dependencies[i])) return false;
        return true;
    }

    private void RemoveDependencyEdgesLocked(ResourceKey2D asset)
    {
        if (!_dependenciesByAsset.Remove(asset, out var dependencies)) return;
        foreach (var dependency in dependencies)
        {
            if (!_dependentsByDependency.TryGetValue(dependency, out var dependents)) continue;
            dependents.Remove(asset);
            if (dependents.Count == 0) _dependentsByDependency.Remove(dependency);
        }
    }

    private void RemoveContentIndexIfOwnedLocked(Entry entry, int slot)
    {
        var contentKey = new ContentKey(entry.AssetType, entry.ContentId);
        if (_contentIndex.TryGetValue(contentKey, out var mappedSlot) && mappedSlot == slot) _contentIndex.Remove(contentKey);
    }

    private object EvictLocked(int slot)
    {
        var entry = _entries[slot]!;
        foreach (var key in entry.Keys) _keyIndex.Remove(new LookupKey(entry.AssetType, key));
        RemoveContentIndexIfOwnedLocked(entry, slot);
        _residentBytes -= entry.EstimatedBytes;
        _entries[slot] = null;
        _states[slot] = SlotState.Free;
        var generation = unchecked(_generations[slot] + 1u);
        _generations[slot] = generation == 0 ? 1u : generation;
        EnsureFreeCapacity();
        _freeSlots[_freeCount++] = slot;
        _evictions++;
        return entry.Value;
    }

    private int AllocateSlot()
    {
        if (_freeCount > 0) return _freeSlots[--_freeCount];
        if (_nextUnused == _states.Length) Grow();
        var slot = _nextUnused++;
        if (_generations[slot] == 0) _generations[slot] = 1;
        return slot;
    }

    private AssetHandle2D<T> HandleFor<T>(int slot) where T : class => new(ManagerId, slot, _generations[slot]);
    private bool IsActive(int slot) => (uint)slot < (uint)_states.Length && _states[slot] == SlotState.Active;
    private bool IsValid<T>(AssetHandle2D<T> handle) where T : class
        => handle.IsValid && handle.ManagerId == ManagerId && (uint)handle.Index < (uint)_states.Length && _states[handle.Index] == SlotState.Active && _generations[handle.Index] == handle.Generation && _entries[handle.Index]!.AssetType == typeof(T);

    private int RequireActive<T>(AssetHandle2D<T> handle) where T : class
    {
        ThrowIfDisposed();
        if (!IsValid(handle)) throw new InvalidOperationException($"Asset handle {handle} is invalid or stale.");
        return handle.Index;
    }

    private void Grow()
    {
        var next = checked(_states.Length * 2);
        Array.Resize(ref _states, next);
        Array.Resize(ref _generations, next);
        Array.Resize(ref _entries, next);
        Array.Resize(ref _freeSlots, next);
    }

    private void EnsureFreeCapacity()
    {
        if (_freeCount < _freeSlots.Length) return;
        Array.Resize(ref _freeSlots, checked(_freeSlots.Length * 2));
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private static void DisposeValue(object? value)
    {
        try
        {
            switch (value)
            {
                case IAsyncDisposable asyncDisposable:
                    var disposal = asyncDisposable.DisposeAsync();
                    if (!disposal.IsCompletedSuccessfully) _ = ObserveAsyncDisposal(disposal);
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }
        catch (Exception exception)
        {
            // Asset cleanup must never strand shared-load waiters or abort cache teardown.
            EngineLog2D.Error("Assets.Lifetime", "Synchronous asset disposal failed.", exception);
        }
    }

    private static async Task ObserveAsyncDisposal(ValueTask disposal)
    {
        try { await disposal.ConfigureAwait(false); }
        catch (Exception exception) { EngineLog2D.Error("Assets.Lifetime", "Asynchronous asset disposal failed.", exception); }
    }

    private sealed class PendingLoad
    {
        public readonly TaskCompletionSource<int> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WaiterCount;
        public bool ProducerCompleted;
        public int PublishedSlot = -1;
    }

    private readonly record struct LookupKey(Type AssetType, ResourceKey2D Key);
    private readonly record struct ContentKey(Type AssetType, AssetContentId2D ContentId);

    private sealed class Entry
    {
        public Entry(object value, Type assetType, AssetContentId2D contentId, long estimatedBytes, string versionToken, ResourceKey2D key, long accessStamp)
        {
            Value = value;
            AssetType = assetType;
            ContentId = contentId;
            EstimatedBytes = estimatedBytes;
            VersionToken = versionToken;
            PrimaryKey = key;
            Keys = new HashSet<ResourceKey2D> { key };
            ReferenceCount = 0;
            LastAccessStamp = accessStamp;
        }
        public object Value;
        public Type AssetType;
        public AssetContentId2D ContentId;
        public long EstimatedBytes;
        public string VersionToken;
        public ResourceKey2D PrimaryKey;
        public HashSet<ResourceKey2D> Keys;
        public int ReferenceCount;
        public bool Pinned;
        public long LastAccessStamp;
    }
}
