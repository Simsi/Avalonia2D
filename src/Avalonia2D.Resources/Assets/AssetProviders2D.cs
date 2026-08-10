using System.Reflection;

namespace Avalonia2D.Resources.Assets;

public interface IAssetProvider2D
{
    string Name { get; }
    ValueTask<AssetSource2D?> TryLoadAsync(ResourceKey2D key, CancellationToken cancellationToken = default);
}

public interface IAssetChangeSource2D
{
    event EventHandler<AssetSourceChangedEventArgs2D>? SourceChanged;
}

public sealed class AssetSourceChangedEventArgs2D : EventArgs
{
    public AssetSourceChangedEventArgs2D(ResourceKey2D key) => Key = key;
    public ResourceKey2D Key { get; }
}

public sealed class MemoryAssetProvider2D : IAssetProvider2D, IAssetChangeSource2D
{
    private readonly object _gate = new();
    private readonly Dictionary<ResourceKey2D, Entry> _entries = new();
    private long _version;

    public string Name => "memory";
    public event EventHandler<AssetSourceChangedEventArgs2D>? SourceChanged;

    public void Set(ResourceKey2D key, ReadOnlySpan<byte> bytes, string contentType = "application/octet-stream")
    {
        if (bytes.IsEmpty) throw new ArgumentException("Memory asset bytes cannot be empty.", nameof(bytes));
        var copy = bytes.ToArray();
        lock (_gate) _entries[key] = new Entry(copy, contentType ?? string.Empty, Interlocked.Increment(ref _version).ToString());
        SourceChanged?.Invoke(this, new AssetSourceChangedEventArgs2D(key));
    }

    public bool Remove(ResourceKey2D key)
    {
        bool removed;
        lock (_gate) removed = _entries.Remove(key);
        if (removed) SourceChanged?.Invoke(this, new AssetSourceChangedEventArgs2D(key));
        return removed;
    }

    public ValueTask<AssetSource2D?> TryLoadAsync(ResourceKey2D key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry)) return ValueTask.FromResult<AssetSource2D?>(null);
            return ValueTask.FromResult<AssetSource2D?>(new AssetSource2D(key, entry.Bytes, entry.ContentType, entry.VersionToken, Name));
        }
    }

    private readonly record struct Entry(byte[] Bytes, string ContentType, string VersionToken);
}

public sealed class HttpAssetProvider2D : IAssetProvider2D, IDisposable
{
    private readonly HttpClient _client;
    private readonly Uri? _baseUri;
    private readonly bool _ownsClient;

    public HttpAssetProvider2D(Uri? baseUri = null, HttpClient? client = null)
    {
        if (baseUri is not null)
        {
            if (!baseUri.IsAbsoluteUri) throw new ArgumentException("HTTP asset base URI must be absolute.", nameof(baseUri));
            if (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps)
                throw new ArgumentException("HTTP asset base URI must use http or https.", nameof(baseUri));
        }
        _baseUri = baseUri;
        _client = client ?? new HttpClient();
        _ownsClient = client is null;
    }

    public string Name => "http";

    public async ValueTask<AssetSource2D?> TryLoadAsync(ResourceKey2D key, CancellationToken cancellationToken = default)
    {
        Uri uri;
        if (Uri.TryCreate(key.Value, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps) return null;
            uri = absolute;
        }
        else
        {
            if (_baseUri is null) return null;
            uri = new Uri(_baseUri, key.Value);
        }

        using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream";
        var version = response.Headers.ETag?.Tag ?? response.Content.Headers.LastModified?.UtcDateTime.Ticks.ToString() ?? bytes.Length.ToString();
        return new AssetSource2D(key, bytes, contentType, version, Name);
    }

    public void Dispose()
    {
        if (_ownsClient) _client.Dispose();
    }
}

public sealed class EmbeddedAssetProvider2D : IAssetProvider2D
{
    private readonly Assembly _assembly;
    private readonly string _prefix;

    public EmbeddedAssetProvider2D(Assembly assembly, string resourcePrefix = "")
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        _prefix = resourcePrefix ?? string.Empty;
    }

    public string Name => "embedded";

    public async ValueTask<AssetSource2D?> TryLoadAsync(ResourceKey2D key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = _prefix + key.Value.Replace('/', '.').Replace('\\', '.');
        await using var stream = _assembly.GetManifestResourceStream(name);
        if (stream is null) return null;
        using var memory = new MemoryStream(stream.CanSeek ? checked((int)Math.Min(int.MaxValue, stream.Length)) : 0);
        await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        return new AssetSource2D(key, memory.ToArray(), "application/octet-stream", _assembly.ManifestModule.ModuleVersionId.ToString("N"), Name);
    }
}

public sealed class FileAssetProvider2D : IAssetProvider2D, IAssetChangeSource2D, IDisposable
{
    private readonly string _root;
    private readonly FileSystemWatcher? _watcher;
    private bool _disposed;

    public FileAssetProvider2D(string rootDirectory, bool watchForChanges = true)
    {
        if (OperatingSystem.IsBrowser()) throw new PlatformNotSupportedException("FileAssetProvider2D is desktop-only. Browser builds must use HTTP, embedded or memory providers.");
        if (string.IsNullOrWhiteSpace(rootDirectory)) throw new ArgumentException("Root directory is required.", nameof(rootDirectory));
        _root = Path.GetFullPath(rootDirectory);
        if (!Directory.Exists(_root)) throw new DirectoryNotFoundException(_root);
        if (watchForChanges)
        {
            _watcher = new FileSystemWatcher(_root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };
            _watcher.Changed += OnChanged;
            _watcher.Created += OnChanged;
            _watcher.Deleted += OnChanged;
            _watcher.Renamed += OnRenamed;
        }
    }

    public string Name => "file";
    public event EventHandler<AssetSourceChangedEventArgs2D>? SourceChanged;

    public async ValueTask<AssetSource2D?> TryLoadAsync(ResourceKey2D key, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var path = ResolvePath(key);
        if (!File.Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var info = new FileInfo(path);
        return new AssetSource2D(key, bytes, ContentTypeFor(path), $"{info.LastWriteTimeUtc.Ticks:x16}:{info.Length:x}", Name);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnChanged;
            _watcher.Created -= OnChanged;
            _watcher.Deleted -= OnChanged;
            _watcher.Renamed -= OnRenamed;
            _watcher.Dispose();
        }
        SourceChanged = null;
    }

    private string ResolvePath(ResourceKey2D key)
    {
        var relative = key.Value.Replace('/', Path.DirectorySeparatorChar);
        var path = Path.GetFullPath(Path.Combine(_root, relative));
        var rootPrefix = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!path.StartsWith(rootPrefix, comparison) && !string.Equals(path, _root, comparison))
            throw new InvalidOperationException($"Asset key '{key}' escapes the configured asset root.");
        return path;
    }

    private void OnChanged(object sender, FileSystemEventArgs e) => RaiseForPath(e.FullPath);
    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        RaiseForPath(e.OldFullPath);
        RaiseForPath(e.FullPath);
    }

    private void RaiseForPath(string path)
    {
        if (_disposed) return;
        var relative = Path.GetRelativePath(_root, path).Replace(Path.DirectorySeparatorChar, '/');
        if (relative.StartsWith("..", StringComparison.Ordinal)) return;
        SourceChanged?.Invoke(this, new AssetSourceChangedEventArgs2D(new ResourceKey2D(relative)));
    }

    private static string ContentTypeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".qoi" => "image/qoi",
        ".png" => "image/png",
        ".rgba" => "image/x-avalonia2d-rgba8",
        ".json" => "application/json",
        ".txt" => "text/plain",
        _ => "application/octet-stream"
    };
}
