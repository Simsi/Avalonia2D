using System.Collections.Immutable;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics.Materials;

/// <summary>Portable GLSL ES 3.00 shader pair. The same source contract is consumed by OpenGL and WebGL2.</summary>
public sealed record ShaderAsset2D
{
    public ShaderAsset2D(string vertexSource, string fragmentSource, string? label = null)
    {
        // Constructing descriptors here makes validation identical to the eventual RHI creation path.
        _ = new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, vertexSource, $"{label}-vs");
        _ = new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, fragmentSource, $"{label}-fs");
        VertexSource = vertexSource;
        FragmentSource = fragmentSource;
        Label = label ?? string.Empty;
    }

    public string VertexSource { get; }
    public string FragmentSource { get; }
    public string Label { get; }
}

/// <summary>Immutable portable pipeline asset. GPU handles are created only by Material2D.</summary>
public sealed record MaterialPipelineAsset2D
{
    public MaterialPipelineAsset2D(
        ShaderAsset2D shaders,
        IEnumerable<RhiVertexBufferLayout2D> vertexBuffers,
        IEnumerable<RhiBindingLayoutEntry2D>? bindings = null,
        RhiPrimitiveTopology2D topology = RhiPrimitiveTopology2D.TriangleList,
        RhiCullMode2D cullMode = RhiCullMode2D.None,
        RhiFrontFace2D frontFace = RhiFrontFace2D.CounterClockwise,
        RhiBlendState2D? blend = null,
        RhiDepthStencilState2D? depthStencil = null,
        RhiColorWriteMask2D colorWriteMask = RhiColorWriteMask2D.All,
        RhiTextureFormat2D colorFormat = RhiTextureFormat2D.Rgba8Unorm,
        RhiTextureFormat2D? depthStencilFormat = null,
        string? label = null,
        IEnumerable<string>? transformFeedbackVaryings = null)
    {
        Shaders = shaders ?? throw new ArgumentNullException(nameof(shaders));
        VertexBuffers = vertexBuffers?.ToImmutableArray() ?? throw new ArgumentNullException(nameof(vertexBuffers));
        Bindings = bindings?.ToImmutableArray() ?? ImmutableArray<RhiBindingLayoutEntry2D>.Empty;
        Topology = topology;
        CullMode = cullMode;
        FrontFace = frontFace;
        Blend = blend ?? RhiBlendState2D.PremultipliedAlpha;
        DepthStencil = depthStencil ?? RhiDepthStencilState2D.Disabled;
        ColorWriteMask = colorWriteMask;
        ColorFormat = colorFormat;
        DepthStencilFormat = depthStencilFormat;
        Label = label ?? shaders.Label;
        TransformFeedbackVaryings = transformFeedbackVaryings?.ToImmutableArray() ?? ImmutableArray<string>.Empty;
        foreach (var varying in TransformFeedbackVaryings)
            if (string.IsNullOrWhiteSpace(varying)) throw new ArgumentException("Transform-feedback varying names cannot be empty.", nameof(transformFeedbackVaryings));
        if (TransformFeedbackVaryings.Distinct(StringComparer.Ordinal).Count() != TransformFeedbackVaryings.Length)
            throw new ArgumentException("Transform-feedback varying names must be unique.", nameof(transformFeedbackVaryings));
        foreach (var binding in Bindings) binding.Validate();
        if (Bindings.Select(static b => b.Binding).Distinct().Count() != Bindings.Length)
            throw new ArgumentException("Material binding slots must be unique.", nameof(bindings));
    }

    public ShaderAsset2D Shaders { get; }
    public ImmutableArray<RhiVertexBufferLayout2D> VertexBuffers { get; }
    public ImmutableArray<RhiBindingLayoutEntry2D> Bindings { get; }
    public RhiPrimitiveTopology2D Topology { get; }
    public RhiCullMode2D CullMode { get; }
    public RhiFrontFace2D FrontFace { get; }
    public RhiBlendState2D Blend { get; }
    public RhiDepthStencilState2D DepthStencil { get; }
    public RhiColorWriteMask2D ColorWriteMask { get; }
    public RhiTextureFormat2D ColorFormat { get; }
    public RhiTextureFormat2D? DepthStencilFormat { get; }
    public string Label { get; }
    public ImmutableArray<string> TransformFeedbackVaryings { get; }
}

public readonly record struct MaterialTextureParameter2D(int Binding, RhiResourceHandle2D Texture, RhiResourceHandle2D Sampler);

public sealed class MaterialUniformParameter2D
{
    private readonly byte[] _data;
    public MaterialUniformParameter2D(int binding, ReadOnlySpan<byte> data)
    {
        if (binding < 0) throw new ArgumentOutOfRangeException(nameof(binding));
        if (data.IsEmpty) throw new ArgumentException("Uniform parameter data cannot be empty.", nameof(data));
        if ((data.Length & 15) != 0) throw new ArgumentException("Portable uniform blocks must be 16-byte aligned for the cross-platform std140 contract.", nameof(data));
        Binding = binding;
        _data = data.ToArray();
    }
    public int Binding { get; }
    public ReadOnlySpan<byte> Data => _data;
    public int SizeInBytes => _data.Length;
}

/// <summary>
/// Immutable CPU parameter block. Parameters are canonicalized by binding so structurally identical blocks
/// can share one packed GPU parameter table and one bind group.
/// </summary>
public sealed class MaterialParameterBlock2D
{
    public MaterialParameterBlock2D(
        IEnumerable<MaterialTextureParameter2D>? textures = null,
        IEnumerable<MaterialUniformParameter2D>? uniforms = null,
        string? label = null)
    {
        Textures = textures?.OrderBy(static value => value.Binding).ToImmutableArray() ?? ImmutableArray<MaterialTextureParameter2D>.Empty;
        Uniforms = uniforms?.OrderBy(static value => value.Binding).ToImmutableArray() ?? ImmutableArray<MaterialUniformParameter2D>.Empty;
        Label = label ?? string.Empty;
        var bindings = new HashSet<int>();
        foreach (var texture in Textures)
        {
            if (texture.Binding < 0 || !texture.Texture.IsValid || texture.Texture.Kind != RhiResourceKind2D.Texture ||
                !texture.Sampler.IsValid || texture.Sampler.Kind != RhiResourceKind2D.Sampler)
                throw new ArgumentException("Material texture parameters require valid texture/sampler handles.", nameof(textures));
            if (!bindings.Add(texture.Binding)) throw new ArgumentException($"Duplicate material binding {texture.Binding}.");
        }
        foreach (var uniform in Uniforms)
        {
            ArgumentNullException.ThrowIfNull(uniform);
            if (!bindings.Add(uniform.Binding)) throw new ArgumentException($"Duplicate material binding {uniform.Binding}.");
        }
        SignatureHash = ComputeSignatureHash();
    }

    public ImmutableArray<MaterialTextureParameter2D> Textures { get; }
    public ImmutableArray<MaterialUniformParameter2D> Uniforms { get; }
    public string Label { get; }
    internal ulong SignatureHash { get; }

    internal bool ContentEquals(MaterialParameterBlock2D other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Textures.Length != other.Textures.Length || Uniforms.Length != other.Uniforms.Length) return false;
        for (var index = 0; index < Textures.Length; index++) if (Textures[index] != other.Textures[index]) return false;
        for (var index = 0; index < Uniforms.Length; index++)
        {
            var a = Uniforms[index]; var b = other.Uniforms[index];
            if (a.Binding != b.Binding || a.SizeInBytes != b.SizeInBytes || !a.Data.SequenceEqual(b.Data)) return false;
        }
        return true;
    }

    private ulong ComputeSignatureHash()
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        var hash = offset;
        static ulong Mix(ulong current, ulong value)
        {
            const ulong p = 1099511628211UL;
            current ^= value; return current * p;
        }
        foreach (var texture in Textures)
        {
            hash = Mix(hash, unchecked((uint)texture.Binding));
            hash = Mix(hash, unchecked((uint)texture.Texture.Id)); hash = Mix(hash, unchecked((uint)texture.Texture.Generation));
            hash = Mix(hash, unchecked((uint)texture.Sampler.Id)); hash = Mix(hash, unchecked((uint)texture.Sampler.Generation));
        }
        foreach (var uniform in Uniforms)
        {
            hash = Mix(hash, unchecked((uint)uniform.Binding));
            hash = Mix(hash, unchecked((uint)uniform.SizeInBytes));
            foreach (var value in uniform.Data) { hash ^= value; hash *= prime; }
        }
        return hash;
    }
}

public readonly record struct MaterialStatistics2D(
    int CachedParameterTables,
    int ActiveBindingLeases,
    long BindingCacheHits,
    long BindingCacheMisses,
    long PackedUniformBytes,
    long GpuRestoreUploads);

/// <summary>
/// Compiled retained GPU material. Structurally equal parameter blocks share a bind group and one packed
/// uniform-buffer table. The table is GpuMutable because MaterialParameterBlock2D is already the authoritative
/// CPU representation; context recovery repopulates it without keeping a second RHI byte mirror.
/// </summary>
public sealed class Material2D : IDisposable
{
    private const int MaximumCachedParameterTables = 1024;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D _fragmentShader;
    private readonly RhiResourceHandle2D _pipeline;
    private readonly object _bindingGate = new();
    private readonly Dictionary<ulong, List<SharedBindingResources>> _bindingCache = new();
    private long _useStamp;
    private long _bindingCacheHits;
    private long _bindingCacheMisses;
    private long _gpuRestoreUploads;
    private int _cachedBindingCount;
    private int _activeBindingLeases;
    private volatile bool _disposed;

    public Material2D(RhiResourceRegistry2D resources, MaterialPipelineAsset2D asset)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        _vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, asset.Shaders.VertexSource, $"{asset.Label}-vs"));
        try
        {
            _fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, asset.Shaders.FragmentSource, $"{asset.Label}-fs"));
            try
            {
                _pipeline = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                    _vertexShader, _fragmentShader, asset.VertexBuffers, asset.Bindings, asset.Topology,
                    asset.CullMode, asset.FrontFace, asset.Blend, asset.DepthStencil, asset.ColorWriteMask,
                    asset.ColorFormat, asset.DepthStencilFormat, asset.Label, asset.TransformFeedbackVaryings));
            }
            catch
            {
                if (resources.IsAlive(_fragmentShader)) resources.Destroy(_fragmentShader);
                throw;
            }
        }
        catch
        {
            if (resources.IsAlive(_vertexShader)) resources.Destroy(_vertexShader);
            throw;
        }
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public MaterialPipelineAsset2D Asset { get; }
    public RhiResourceHandle2D Pipeline { get { ObjectDisposedException.ThrowIf(_disposed, this); return _pipeline; } }

    public MaterialBinding2D CreateBinding(MaterialParameterBlock2D parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(parameters);
        ValidateCoverage(Asset.Bindings, parameters);
        lock (_bindingGate)
        {
            // Hold the lifetime lock through lease construction. Dispose therefore linearizes either before
            // this operation (and the re-check throws) or after a fully constructed binding is returned.
            ObjectDisposedException.ThrowIf(_disposed, this);
            var shared = AcquireBinding(parameters);
            return new MaterialBinding2D(this, shared, parameters);
        }
    }

    public MaterialStatistics2D GetStatistics()
    {
        lock (_bindingGate)
        {
            long packedBytes = 0;
            foreach (var bucket in _bindingCache.Values)
                foreach (var shared in bucket) packedBytes += shared.PackedUniformData.Length;
            return new MaterialStatistics2D(_cachedBindingCount, _activeBindingLeases, _bindingCacheHits, _bindingCacheMisses, packedBytes, _gpuRestoreUploads);
        }
    }

    internal void ReleaseBinding(SharedBindingResources shared)
    {
        lock (_bindingGate)
        {
            // A lease may legitimately outlive Material2D.Dispose(). Dispose destroys the shared
            // GPU resources and resets aggregate counters; a late lease release must therefore be
            // a no-op instead of driving ActiveBindingLeases negative or touching a torn-down cache.
            if (_disposed || shared.Leases <= 0) return;
            shared.Leases--;
            _activeBindingLeases--;
            shared.LastUseStamp = ++_useStamp;
            TrimBindingCacheLocked();
        }
    }

    public void Dispose()
    {
        lock (_bindingGate)
        {
            if (_disposed) return;
            _disposed = true;
            _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
            foreach (var bucket in _bindingCache.Values)
                foreach (var shared in bucket) DestroyShared(shared);
            _bindingCache.Clear();
            _cachedBindingCount = 0;
            _activeBindingLeases = 0;
        }
        if (_resources.IsAlive(_pipeline)) _resources.Destroy(_pipeline);
        if (_resources.IsAlive(_fragmentShader)) _resources.Destroy(_fragmentShader);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
    }

    private SharedBindingResources AcquireBinding(MaterialParameterBlock2D parameters)
    {
        lock (_bindingGate)
        {
            // CreateBinding owns _bindingGate across this acquisition and lease construction; this defensive
            // re-check keeps the internal cache helper safe and can never create GPU resources after teardown.
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_bindingCache.TryGetValue(parameters.SignatureHash, out var bucket))
            {
                foreach (var candidate in bucket)
                {
                    if (!candidate.Parameters.ContentEquals(parameters)) continue;
                    candidate.Leases++;
                    candidate.LastUseStamp = ++_useStamp;
                    _activeBindingLeases++;
                    _bindingCacheHits++;
                    return candidate;
                }
            }
            _bindingCacheMisses++;
            var created = CreateShared(parameters);
            if (!_bindingCache.TryGetValue(parameters.SignatureHash, out bucket))
                _bindingCache.Add(parameters.SignatureHash, bucket = new List<SharedBindingResources>(1));
            bucket.Add(created);
            _cachedBindingCount++;
            created.Leases = 1;
            created.LastUseStamp = ++_useStamp;
            _activeBindingLeases++;
            TrimBindingCacheLocked();
            return created;
        }
    }

    private SharedBindingResources CreateShared(MaterialParameterBlock2D parameters)
    {
        var textureBindings = new RhiTextureBinding2D[parameters.Textures.Length];
        for (var index = 0; index < parameters.Textures.Length; index++)
        {
            var item = parameters.Textures[index];
            textureBindings[index] = new RhiTextureBinding2D(item.Binding, item.Texture, item.Sampler);
        }

        var uniformAlignment = Math.Max(16, _resources.DeviceCapabilities?.Limits.UniformBufferOffsetAlignment ?? 256);
        var uniformOffsets = parameters.Uniforms.Length == 0 ? Array.Empty<int>() : new int[parameters.Uniforms.Length];
        var totalUniformBytes = 0;
        for (var index = 0; index < parameters.Uniforms.Length; index++)
        {
            totalUniformBytes = AlignUp(totalUniformBytes, uniformAlignment);
            uniformOffsets[index] = totalUniformBytes;
            totalUniformBytes = checked(totalUniformBytes + parameters.Uniforms[index].SizeInBytes);
        }
        var packed = totalUniformBytes == 0 ? Array.Empty<byte>() : new byte[totalUniformBytes];
        var uniformBindings = new RhiUniformBufferBinding2D[parameters.Uniforms.Length];
        RhiResourceHandle2D parameterBuffer = default;
        RhiResourceHandle2D bindGroup = default;
        try
        {
            if (packed.Length != 0)
            {
                for (var index = 0; index < parameters.Uniforms.Length; index++)
                {
                    var uniform = parameters.Uniforms[index];
                    uniform.Data.CopyTo(packed.AsSpan(uniformOffsets[index], uniform.SizeInBytes));
                }
                parameterBuffer = _resources.CreateBuffer(new RhiBufferDescriptor2D(
                    packed.Length, RhiBufferUsage2D.Uniform | RhiBufferUsage2D.CopyDestination,
                    $"material-{Asset.Label}-parameter-table", RhiResourceResidency2D.GpuMutable), packed);
                for (var index = 0; index < parameters.Uniforms.Length; index++)
                {
                    var uniform = parameters.Uniforms[index];
                    uniformBindings[index] = new RhiUniformBufferBinding2D(uniform.Binding, parameterBuffer, uniformOffsets[index], uniform.SizeInBytes);
                }
            }
            if (Asset.Bindings.Length != 0)
            {
                bindGroup = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(textureBindings, uniformBindings,
                    string.IsNullOrWhiteSpace(parameters.Label) ? $"material-{Asset.Label}-binding" : parameters.Label));
            }
            return new SharedBindingResources(parameters, packed, parameterBuffer, bindGroup);
        }
        catch
        {
            if (bindGroup.IsValid && _resources.IsAlive(bindGroup)) _resources.Destroy(bindGroup);
            if (parameterBuffer.IsValid && _resources.IsAlive(parameterBuffer)) _resources.Destroy(parameterBuffer);
            throw;
        }
    }

    private void TrimBindingCacheLocked()
    {
        while (_cachedBindingCount > MaximumCachedParameterTables)
        {
            SharedBindingResources? victim = null;
            ulong victimHash = 0;
            foreach (var pair in _bindingCache)
            foreach (var candidate in pair.Value)
            {
                if (candidate.Leases != 0 || (victim is not null && candidate.LastUseStamp >= victim.LastUseStamp)) continue;
                victim = candidate;
                victimHash = pair.Key;
            }
            if (victim is null) break;
            var bucket = _bindingCache[victimHash];
            bucket.Remove(victim);
            if (bucket.Count == 0) _bindingCache.Remove(victimHash);
            _cachedBindingCount--;
            DestroyShared(victim);
        }
    }

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        if (_disposed) return;
        lock (_bindingGate)
        {
            foreach (var bucket in _bindingCache.Values)
            foreach (var shared in bucket)
            {
                if (shared.PackedUniformData.Length == 0 || !shared.ParameterBuffer.IsValid || !_resources.IsAlive(shared.ParameterBuffer)) continue;
                _resources.WriteBuffer(shared.ParameterBuffer, 0, shared.PackedUniformData);
                _gpuRestoreUploads++;
            }
        }
    }

    private void DestroyShared(SharedBindingResources shared)
    {
        if (shared.BindGroup.IsValid && _resources.IsAlive(shared.BindGroup)) _resources.Destroy(shared.BindGroup);
        if (shared.ParameterBuffer.IsValid && _resources.IsAlive(shared.ParameterBuffer)) _resources.Destroy(shared.ParameterBuffer);
    }

    private static int AlignUp(int value, int alignment)
    {
        if (alignment <= 1) return value;
        var remainder = value % alignment;
        return remainder == 0 ? value : checked(value + alignment - remainder);
    }

    private static void ValidateCoverage(ImmutableArray<RhiBindingLayoutEntry2D> layout, MaterialParameterBlock2D parameters)
    {
        if (layout.Length != parameters.Textures.Length + parameters.Uniforms.Length)
            throw new ArgumentException("Material parameter block does not cover the complete pipeline binding layout.");
        var textureIndex = 0; var uniformIndex = 0;
        foreach (var required in layout.OrderBy(static entry => entry.Binding))
        {
            var found = required.Kind switch
            {
                RhiBindingKind2D.SampledTexture => textureIndex < parameters.Textures.Length && parameters.Textures[textureIndex++].Binding == required.Binding,
                RhiBindingKind2D.UniformBuffer => uniformIndex < parameters.Uniforms.Length && parameters.Uniforms[uniformIndex++].Binding == required.Binding,
                _ => false
            };
            if (!found) throw new ArgumentException($"Material parameter block is missing binding {required.Binding} ({required.Kind}).");
        }
    }

    internal sealed class SharedBindingResources
    {
        public SharedBindingResources(MaterialParameterBlock2D parameters, byte[] packedUniformData, RhiResourceHandle2D parameterBuffer, RhiResourceHandle2D bindGroup)
        { Parameters = parameters; PackedUniformData = packedUniformData; ParameterBuffer = parameterBuffer; BindGroup = bindGroup; }
        public MaterialParameterBlock2D Parameters { get; }
        public byte[] PackedUniformData { get; }
        public RhiResourceHandle2D ParameterBuffer { get; }
        public RhiResourceHandle2D BindGroup { get; }
        public int Leases;
        public long LastUseStamp;
    }
}

/// <summary>Lease over a cached immutable material parameter table/bind group.</summary>
public sealed class MaterialBinding2D : IDisposable
{
    private readonly Material2D _material;
    private Material2D.SharedBindingResources? _shared;
    private bool _disposed;

    internal MaterialBinding2D(Material2D material, Material2D.SharedBindingResources shared, MaterialParameterBlock2D parameters)
    { _material = material; _shared = shared; Parameters = parameters; }

    public MaterialParameterBlock2D Parameters { get; }
    public bool HasBindGroup => !_disposed && _shared is not null && _shared.BindGroup.IsValid;
    public RhiResourceHandle2D BindGroup
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _shared?.BindGroup ?? default;
        }
    }

    public void Apply(RhiRenderPassEncoder2D pass)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        pass.SetPipeline(_material.Pipeline);
        var bindGroup = _shared?.BindGroup ?? default;
        if (bindGroup.IsValid) pass.SetBindGroup(bindGroup);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var shared = _shared;
        _shared = null;
        if (shared is not null) _material.ReleaseBinding(shared);
    }
}
