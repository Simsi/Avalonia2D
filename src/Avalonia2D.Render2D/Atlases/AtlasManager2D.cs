using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Atlases;

public readonly record struct AtlasManagerStatistics2D(
    int AtlasCount,
    int PageCount,
    int RegionCount,
    long CapacityPixels,
    long AllocatedPixels,
    long UploadedBytes,
    long UploadOperations);

public sealed class AtlasManager2D : IDisposable
{
    private readonly object _gate = new();
    private readonly SpriteTextureRegistry2D _textures;
    private readonly Dictionary<string, TextureAtlas2D> _atlases = new(StringComparer.Ordinal);
    private bool _disposed;

    public AtlasManager2D(SpriteTextureRegistry2D textures)
        => _textures = textures ?? throw new ArgumentNullException(nameof(textures));

    public event EventHandler? Changed;
    public SpriteTextureRegistry2D Textures => _textures;

    public TextureAtlas2D CreateDynamic(string name, TextureAtlasOptions2D? options = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Atlas name is required.", nameof(name));
        options ??= new TextureAtlasOptions2D();
        options = options with { Mutability = TextureAtlasMutability2D.Dynamic, Label = name };
        return AddOwned(name, new TextureAtlas2D(_textures, options));
    }

    public TextureAtlasBuildResult2D BuildStatic(string name, TextureAtlasBuilder2D builder, TextureAtlasOptions2D? options = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Atlas name is required.", nameof(name));
        ArgumentNullException.ThrowIfNull(builder);
        options ??= new TextureAtlasOptions2D();
        options = options with { Mutability = TextureAtlasMutability2D.Static, Label = name };
        TextureAtlasBuildResult2D result;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_atlases.ContainsKey(name)) throw new InvalidOperationException($"Atlas '{name}' already exists.");
            result = builder.Build(_textures, options);
            try
            {
                _atlases.Add(name, result.Atlas);
                result.Atlas.Changed += OnAtlasChanged;
            }
            catch
            {
                result.Atlas.Dispose();
                throw;
            }
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public TextureAtlas2D Get(string name)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _atlases.TryGetValue(name, out var atlas)
                ? atlas
                : throw new KeyNotFoundException($"Atlas '{name}' does not exist.");
        }
    }

    public bool TryGet(string name, out TextureAtlas2D? atlas)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                atlas = null;
                return false;
            }
            return _atlases.TryGetValue(name, out atlas);
        }
    }

    public bool Remove(string name)
    {
        TextureAtlas2D? atlas;
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!_atlases.Remove(name, out atlas)) return false;
            atlas.Changed -= OnAtlasChanged;
        }
        atlas!.Dispose();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public string[] CaptureNames()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _atlases.Keys.OrderBy(static value => value, StringComparer.Ordinal).ToArray();
        }
    }

    public AtlasManagerStatistics2D GetStatistics()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var pageCount = 0;
            var regionCount = 0;
            long capacity = 0;
            long allocated = 0;
            long uploadedBytes = 0;
            long uploads = 0;
            foreach (var atlas in _atlases.Values)
            {
                var stats = atlas.GetStatistics();
                pageCount += stats.PageCount;
                regionCount += stats.RegionCount;
                capacity += stats.CapacityPixels;
                allocated += stats.AllocatedPixels;
                uploadedBytes += stats.UploadedBytes;
                uploads += stats.UploadOperations;
            }
            return new AtlasManagerStatistics2D(_atlases.Count, pageCount, regionCount, capacity, allocated, uploadedBytes, uploads);
        }
    }

    public void Dispose()
    {
        TextureAtlas2D[] atlases;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            atlases = _atlases.Values.ToArray();
            _atlases.Clear();
            foreach (var atlas in atlases) atlas.Changed -= OnAtlasChanged;
        }
        foreach (var atlas in atlases) atlas.Dispose();
        Changed = null;
    }

    private TextureAtlas2D AddOwned(string name, TextureAtlas2D atlas)
    {
        try
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                if (_atlases.ContainsKey(name))
                    throw new InvalidOperationException($"Atlas '{name}' already exists.");
                _atlases.Add(name, atlas);
                atlas.Changed += OnAtlasChanged;
            }
        }
        catch
        {
            atlas.Dispose();
            throw;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return atlas;
    }

    private void OnAtlasChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
