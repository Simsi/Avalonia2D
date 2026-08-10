using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics;

/// <summary>Opaque logical texture owned by a compiled render graph.</summary>
public readonly record struct RenderGraphTexture2D(int Id)
{
    public bool IsValid => Id > 0;
}

/// <summary>Opaque logical buffer owned by a compiled render graph.</summary>
public readonly record struct RenderGraphBuffer2D(int Id)
{
    public bool IsValid => Id > 0;
}

public enum RenderGraphResourceLifetime2D : byte
{
    /// <summary>The compiler may alias physical storage when logical lifetimes do not overlap.</summary>
    Transient = 0,
    /// <summary>The texture keeps dedicated physical storage for the lifetime of the compiled graph allocation.</summary>
    Persistent = 1
}

public sealed record RenderGraphTextureDescriptor2D
{
    private RenderGraphTextureDescriptor2D(
        int width,
        int height,
        float widthScale,
        float heightScale,
        RhiTextureFormat2D format,
        RhiTextureUsage2D usage,
        string label,
        int sampleCount,
        RenderGraphResourceLifetime2D lifetime)
    {
        Width = width;
        Height = height;
        WidthScale = widthScale;
        HeightScale = heightScale;
        Format = format;
        Usage = usage;
        Label = label;
        SampleCount = sampleCount;
        Lifetime = lifetime;
    }

    public int Width { get; }
    public int Height { get; }
    public float WidthScale { get; }
    public float HeightScale { get; }
    public RhiTextureFormat2D Format { get; }
    public RhiTextureUsage2D Usage { get; }
    public string Label { get; }
    public int SampleCount { get; }
    public RenderGraphResourceLifetime2D Lifetime { get; }
    public bool IsSurfaceRelative => Width == 0 || Height == 0;

    public static RenderGraphTextureDescriptor2D Fixed(
        int width,
        int height,
        RhiTextureFormat2D format = RhiTextureFormat2D.Rgba8Unorm,
        RhiTextureUsage2D usage = RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled,
        string? label = null,
        int sampleCount = 1,
        RenderGraphResourceLifetime2D lifetime = RenderGraphResourceLifetime2D.Transient)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        ValidateFormatAndUsage(format, usage, sampleCount, lifetime);
        return new RenderGraphTextureDescriptor2D(width, height, 0f, 0f, format, usage, label ?? string.Empty, sampleCount, lifetime);
    }

    public static RenderGraphTextureDescriptor2D SurfaceRelative(
        float widthScale = 1f,
        float heightScale = 1f,
        RhiTextureFormat2D format = RhiTextureFormat2D.Rgba8Unorm,
        RhiTextureUsage2D usage = RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled,
        string? label = null,
        int sampleCount = 1,
        RenderGraphResourceLifetime2D lifetime = RenderGraphResourceLifetime2D.Transient)
    {
        if (!float.IsFinite(widthScale) || !float.IsFinite(heightScale) || widthScale <= 0f || heightScale <= 0f || widthScale > 4f || heightScale > 4f)
            throw new ArgumentOutOfRangeException(nameof(widthScale));
        ValidateFormatAndUsage(format, usage, sampleCount, lifetime);
        return new RenderGraphTextureDescriptor2D(0, 0, widthScale, heightScale, format, usage, label ?? string.Empty, sampleCount, lifetime);
    }

    internal (int Width, int Height) Resolve(int surfaceWidth, int surfaceHeight)
    {
        if (!IsSurfaceRelative) return (Width, Height);
        return (
            Math.Max(1, checked((int)MathF.Ceiling(surfaceWidth * WidthScale))),
            Math.Max(1, checked((int)MathF.Ceiling(surfaceHeight * HeightScale))));
    }

    internal bool CanAlias(RenderGraphTextureDescriptor2D other)
        => Lifetime == RenderGraphResourceLifetime2D.Transient &&
           other.Lifetime == RenderGraphResourceLifetime2D.Transient &&
           Width == other.Width && Height == other.Height &&
           WidthScale == other.WidthScale && HeightScale == other.HeightScale &&
           Format == other.Format && Usage == other.Usage && SampleCount == other.SampleCount;

    private static void ValidateFormatAndUsage(RhiTextureFormat2D format, RhiTextureUsage2D usage, int sampleCount, RenderGraphResourceLifetime2D lifetime)
    {
        if (!Enum.IsDefined(lifetime)) throw new ArgumentOutOfRangeException(nameof(lifetime));
        if ((usage & RhiTextureUsage2D.RenderTarget) == 0)
            throw new ArgumentException("Render-graph textures must include RenderTarget usage.", nameof(usage));
        if (format == RhiTextureFormat2D.Depth24Stencil8 && (usage & RhiTextureUsage2D.Sampled) != 0)
            throw new NotSupportedException("The portable RHI does not expose depth/stencil sampling; no backend-specific fallback is permitted.");
        if (sampleCount is not (1 or 2 or 4 or 8))
            throw new ArgumentOutOfRangeException(nameof(sampleCount), "RenderGraph sample count must be 1, 2, 4, or 8.");
        if (sampleCount > 1 && usage != RhiTextureUsage2D.RenderTarget)
            throw new NotSupportedException("Multisampled graph textures are GPU-only attachments. Resolve to a single-sample texture before sampling.");
    }
}


public sealed record RenderGraphBufferDescriptor2D
{
    public RenderGraphBufferDescriptor2D(
        int sizeInBytes,
        RhiBufferUsage2D usage,
        string? label = null,
        RenderGraphResourceLifetime2D lifetime = RenderGraphResourceLifetime2D.Transient,
        RhiResourceResidency2D residency = RhiResourceResidency2D.GpuMutable)
    {
        if (sizeInBytes <= 0) throw new ArgumentOutOfRangeException(nameof(sizeInBytes));
        if (usage == RhiBufferUsage2D.None) throw new ArgumentOutOfRangeException(nameof(usage));
        if (!Enum.IsDefined(lifetime)) throw new ArgumentOutOfRangeException(nameof(lifetime));
        if (!Enum.IsDefined(residency)) throw new ArgumentOutOfRangeException(nameof(residency));
        if (residency == RhiResourceResidency2D.GpuOnly && (usage & (RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination)) != 0)
            throw new ArgumentException("GpuOnly graph buffers cannot declare CPU-write usage.", nameof(residency));
        SizeInBytes = sizeInBytes;
        Usage = usage;
        Label = label ?? string.Empty;
        Lifetime = lifetime;
        Residency = residency;
    }

    public int SizeInBytes { get; }
    public RhiBufferUsage2D Usage { get; }
    public string Label { get; }
    public RenderGraphResourceLifetime2D Lifetime { get; }
    public RhiResourceResidency2D Residency { get; }

    internal bool CanAlias(RenderGraphBufferDescriptor2D other)
        => Lifetime == RenderGraphResourceLifetime2D.Transient &&
           other.Lifetime == RenderGraphResourceLifetime2D.Transient &&
           SizeInBytes == other.SizeInBytes && Usage == other.Usage && Residency == other.Residency;

    internal RhiBufferDescriptor2D ToRhiDescriptor(int physicalSlot)
        => new(SizeInBytes, Usage,
            string.IsNullOrWhiteSpace(Label) ? $"render-graph-buffer-pool-{physicalSlot + 1}" : $"{Label}-pool",
            Residency);
}

/// <summary>A reusable color/depth logical canvas whose attachments have identical dimensions and sample count.</summary>
public readonly record struct RenderGraphCanvas2D(RenderGraphTexture2D Color, RenderGraphTexture2D DepthStencil, int SampleCount)
{
    public bool HasDepthStencil => DepthStencil.IsValid;
}

public readonly record struct RenderGraphResourceStatistics2D(
    int LogicalTextures,
    int PhysicalTextures,
    int AliasedTextures,
    long EstimatedGpuBytes,
    int RenderTargets,
    int ResolvePasses,
    int LogicalRenderPasses,
    int PhysicalRenderPasses,
    int FusedRenderPasses,
    int LogicalBuffers = 0,
    int PhysicalBuffers = 0,
    int AliasedBuffers = 0,
    long EstimatedBufferBytes = 0,
    long SharedPoolRetainedBytes = 0);

/// <summary>Safe custom graph-pass extension. Configure declares every resource dependency before compilation.</summary>
public interface IRenderGraphPass2D
{
    void Configure(RenderGraphPassBuilder2D builder);
    void Record(RenderGraphPassContext2D context);
}

/// <summary>Composable group of graph resources/passes. Features build into the same dependency graph.</summary>
public interface IRenderGraphFeature2D
{
    void Build(RenderGraphBuilder2D builder);
}

public sealed class RenderGraphPassBuilder2D
{
    private readonly RenderGraphBuilder2D _owner;
    private readonly int _passIndex;

    internal RenderGraphPassBuilder2D(RenderGraphBuilder2D owner, int passIndex)
    {
        _owner = owner;
        _passIndex = passIndex;
    }

    public void Read(RenderGraphTexture2D texture) => _owner.AddRead(_passIndex, texture);
    public void Read(RenderGraphBuffer2D buffer) => _owner.AddBufferRead(_passIndex, buffer);
    public void Write(RenderGraphBuffer2D buffer) => _owner.AddBufferWrite(_passIndex, buffer);

    public void SetColorTarget(
        RenderGraphTexture2D texture,
        RhiLoadOperation2D loadOperation = RhiLoadOperation2D.Clear,
        RhiStoreOperation2D storeOperation = RhiStoreOperation2D.Store,
        ColorRgba2D? clearColor = null)
        => _owner.SetColorTarget(_passIndex, texture, loadOperation, storeOperation, clearColor ?? ColorRgba2D.Transparent);

    public void SetPresentationTarget(
        RhiLoadOperation2D loadOperation = RhiLoadOperation2D.Clear,
        RhiStoreOperation2D storeOperation = RhiStoreOperation2D.Store,
        ColorRgba2D? clearColor = null)
        => _owner.SetPresentationTarget(_passIndex, loadOperation, storeOperation, clearColor ?? ColorRgba2D.Transparent);

    public void SetDepthStencilTarget(
        RenderGraphTexture2D texture,
        RhiLoadOperation2D loadOperation = RhiLoadOperation2D.Clear,
        RhiStoreOperation2D storeOperation = RhiStoreOperation2D.Discard,
        float clearDepth = 1f,
        uint clearStencil = 0)
        => _owner.SetDepthTarget(_passIndex, texture, loadOperation, storeOperation, clearDepth, clearStencil);

    public void DependsOn(int passId) => _owner.AddExplicitDependency(_passIndex, passId);

    /// <summary>
    /// Allows the compiler to merge this logical pass with adjacent compatible render passes that
    /// target the exact same attachments. Fusion is opt-in because callbacks must treat BeginRenderPass()
    /// as a logical scope and fully establish the GPU state they require. The graph preserves that
    /// state-isolation contract even when the underlying hardware pass stays open.
    /// </summary>
    public void AllowPassFusion() => _owner.AllowPassFusion(_passIndex);
}

public sealed class RenderGraphBuilder2D
{
    private readonly List<TextureDefinition> _textures = new();
    private readonly List<BufferDefinition> _buffers = new();
    private readonly List<PassDefinition> _passes = new();

    public RenderGraphBuilder2D AddFeature(IRenderGraphFeature2D feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        feature.Build(this);
        return this;
    }

    public RenderGraphTexture2D CreateTexture(RenderGraphTextureDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _textures.Add(new TextureDefinition(descriptor));
        return new RenderGraphTexture2D(_textures.Count);
    }

    public RenderGraphBuffer2D CreateBuffer(RenderGraphBufferDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        _buffers.Add(new BufferDefinition(descriptor));
        return new RenderGraphBuffer2D(_buffers.Count);
    }

    public RenderGraphCanvas2D CreateCanvas(RenderGraphTextureDescriptor2D colorDescriptor, bool depthStencil = true, string? label = null)
    {
        ArgumentNullException.ThrowIfNull(colorDescriptor);
        if (colorDescriptor.Format == RhiTextureFormat2D.Depth24Stencil8)
            throw new ArgumentException("Canvas color descriptor cannot be a depth/stencil format.", nameof(colorDescriptor));
        var color = CreateTexture(colorDescriptor);
        if (!depthStencil) return new RenderGraphCanvas2D(color, default, colorDescriptor.SampleCount);
        var depthLabel = string.IsNullOrWhiteSpace(label) ? "canvas-depth-stencil" : $"{label}-depth-stencil";
        var depth = colorDescriptor.IsSurfaceRelative
            ? CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(colorDescriptor.WidthScale, colorDescriptor.HeightScale, RhiTextureFormat2D.Depth24Stencil8, RhiTextureUsage2D.RenderTarget, depthLabel, colorDescriptor.SampleCount, colorDescriptor.Lifetime))
            : CreateTexture(RenderGraphTextureDescriptor2D.Fixed(colorDescriptor.Width, colorDescriptor.Height, RhiTextureFormat2D.Depth24Stencil8, RhiTextureUsage2D.RenderTarget, depthLabel, colorDescriptor.SampleCount, colorDescriptor.Lifetime));
        return new RenderGraphCanvas2D(color, depth, colorDescriptor.SampleCount);
    }

    /// <summary>Returns a stable pass id that can be used by later pass declarations.</summary>
    public int AddPass(string label, Action<RenderGraphPassBuilder2D> configure, Action<RenderGraphPassContext2D> record)
    {
        ArgumentNullException.ThrowIfNull(configure);
        ArgumentNullException.ThrowIfNull(record);
        var pass = new PassDefinition(_passes.Count + 1, NormalizeLabel(label, _passes.Count + 1), record, PassKind.Render);
        _passes.Add(pass);
        configure(new RenderGraphPassBuilder2D(this, _passes.Count - 1));
        ValidateRenderPassTarget(pass);
        return pass.Id;
    }

    public int AddPass(string label, IRenderGraphPass2D pass)
    {
        ArgumentNullException.ThrowIfNull(pass);
        return AddPass(label, pass.Configure, pass.Record);
    }

    /// <summary>Adds a hardware color resolve. No shader-copy or CPU fallback is used.</summary>
    public int AddResolvePass(string label, RenderGraphTexture2D multisampledSource, RenderGraphTexture2D singleSampleDestination)
    {
        ValidateTexture(multisampledSource);
        ValidateTexture(singleSampleDestination);
        var source = _textures[multisampledSource.Id - 1].Descriptor;
        var destination = _textures[singleSampleDestination.Id - 1].Descriptor;
        if (source.SampleCount <= 1 || destination.SampleCount != 1)
            throw new InvalidOperationException("Resolve source must be multisampled and destination must be single-sampled.");
        if (source.Format != destination.Format || source.Width != destination.Width || source.Height != destination.Height || source.WidthScale != destination.WidthScale || source.HeightScale != destination.HeightScale)
            throw new InvalidOperationException("Resolve source/destination must use matching format and dimensions.");
        var pass = new PassDefinition(_passes.Count + 1, NormalizeLabel(label, _passes.Count + 1), null, PassKind.Resolve)
        {
            ResolveSource = multisampledSource,
            ResolveDestination = singleSampleDestination,
            ColorStore = RhiStoreOperation2D.Store
        };
        _passes.Add(pass);
        return pass.Id;
    }

    public RenderGraph2D Compile(RhiResourceRegistry2D resources, RenderGraphResourcePool2D? resourcePool = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        if (resourcePool is not null && !ReferenceEquals(resourcePool.Resources, resources))
            throw new ArgumentException("RenderGraph resource pool must use the same RHI registry.", nameof(resourcePool));
        var textures = _textures.ToArray();
        var buffers = _buffers.ToArray();
        var passes = _passes.ToArray();
        var executionOrder = BuildExecutionOrder(textures, buffers, passes);
        var texturePlan = BuildPhysicalTexturePlan(textures, passes, executionOrder);
        var bufferPlan = BuildPhysicalBufferPlan(buffers, passes, executionOrder);
        return new RenderGraph2D(resources, resourcePool, textures, buffers, passes, executionOrder,
            texturePlan.TextureToSlot, texturePlan.SlotDescriptors, bufferPlan.BufferToSlot, bufferPlan.SlotDescriptors);
    }

    internal void AddRead(int passIndex, RenderGraphTexture2D texture)
    {
        ValidateTexture(texture);
        var descriptor = _textures[texture.Id - 1].Descriptor;
        if ((descriptor.Usage & RhiTextureUsage2D.Sampled) == 0 || descriptor.SampleCount != 1)
            throw new InvalidOperationException("A sampled graph read requires a single-sample texture with Sampled usage. Resolve MSAA attachments first.");
        var pass = _passes[passIndex];
        if (pass.ColorTarget == texture || pass.DepthTarget == texture)
            throw new InvalidOperationException("Portable render-graph passes cannot sample an attachment they are writing in the same pass.");
        if (!pass.Reads.Contains(texture.Id)) pass.Reads.Add(texture.Id);
    }

    internal void AddBufferRead(int passIndex, RenderGraphBuffer2D buffer)
    {
        ValidateBuffer(buffer);
        var pass = _passes[passIndex];
        if (pass.BufferWrites.Contains(buffer.Id))
            throw new InvalidOperationException("A render-graph pass cannot declare the same buffer as both Read and Write in the portable contract.");
        if (!pass.BufferReads.Contains(buffer.Id)) pass.BufferReads.Add(buffer.Id);
    }

    internal void AddBufferWrite(int passIndex, RenderGraphBuffer2D buffer)
    {
        ValidateBuffer(buffer);
        var pass = _passes[passIndex];
        if (pass.BufferReads.Contains(buffer.Id))
            throw new InvalidOperationException("A render-graph pass cannot declare the same buffer as both Read and Write in the portable contract.");
        if (!pass.BufferWrites.Contains(buffer.Id)) pass.BufferWrites.Add(buffer.Id);
    }

    internal void SetColorTarget(int passIndex, RenderGraphTexture2D texture, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clear)
    {
        ValidateTexture(texture);
        var descriptor = _textures[texture.Id - 1].Descriptor;
        if (descriptor.Format == RhiTextureFormat2D.Depth24Stencil8)
            throw new ArgumentException("Depth24Stencil8 cannot be used as a color target.", nameof(texture));
        var pass = _passes[passIndex];
        if (pass.PresentationTarget || pass.ColorTarget.IsValid) throw new InvalidOperationException("A render-graph pass can have only one color target.");
        if (pass.Reads.Contains(texture.Id)) throw new InvalidOperationException("Portable render-graph passes cannot sample an attachment they are writing in the same pass.");
        pass.ColorTarget = texture;
        pass.ColorLoad = load;
        pass.ColorStore = store;
        pass.ClearColor = clear.Clamped();
    }

    internal void SetPresentationTarget(int passIndex, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clear)
    {
        var pass = _passes[passIndex];
        if (pass.PresentationTarget || pass.ColorTarget.IsValid) throw new InvalidOperationException("A render-graph pass can have only one color target.");
        if (pass.DepthTarget.IsValid) throw new InvalidOperationException("The portable presentation surface does not expose a depth/stencil attachment contract.");
        pass.PresentationTarget = true;
        pass.ColorLoad = load;
        pass.ColorStore = store;
        pass.ClearColor = clear.Clamped();
    }

    internal void SetDepthTarget(int passIndex, RenderGraphTexture2D texture, RhiLoadOperation2D load, RhiStoreOperation2D store, float clearDepth, uint clearStencil)
    {
        ValidateTexture(texture);
        if (_textures[texture.Id - 1].Descriptor.Format != RhiTextureFormat2D.Depth24Stencil8)
            throw new ArgumentException("Depth/stencil graph targets must use Depth24Stencil8.", nameof(texture));
        if (!float.IsFinite(clearDepth) || clearDepth < 0f || clearDepth > 1f) throw new ArgumentOutOfRangeException(nameof(clearDepth));
        var pass = _passes[passIndex];
        if (pass.PresentationTarget) throw new InvalidOperationException("The portable presentation surface does not expose a depth/stencil attachment contract.");
        if (pass.DepthTarget.IsValid) throw new InvalidOperationException("A render-graph pass can have only one depth/stencil target.");
        if (pass.Reads.Contains(texture.Id)) throw new InvalidOperationException("Portable render-graph passes cannot sample an attachment they are writing in the same pass.");
        pass.DepthTarget = texture;
        pass.DepthLoad = load;
        pass.DepthStore = store;
        pass.ClearDepth = clearDepth;
        pass.ClearStencil = clearStencil;
    }

    internal void AllowPassFusion(int passIndex)
    {
        _passes[passIndex].AllowFusion = true;
    }

    internal void AddExplicitDependency(int passIndex, int passId)
    {
        if (passId <= 0 || passId > _passes.Count) throw new ArgumentOutOfRangeException(nameof(passId));
        if (passId == passIndex + 1) throw new InvalidOperationException("A render-graph pass cannot depend on itself.");
        var dependencies = _passes[passIndex].ExplicitDependencies;
        if (!dependencies.Contains(passId)) dependencies.Add(passId);
    }

    private void ValidateRenderPassTarget(PassDefinition pass)
    {
        if (!pass.PresentationTarget && !pass.ColorTarget.IsValid)
            throw new InvalidOperationException($"Render-graph pass '{pass.Label}' does not declare a color or presentation target.");
        if (pass.ColorTarget.IsValid && pass.DepthTarget.IsValid)
        {
            var color = _textures[pass.ColorTarget.Id - 1].Descriptor;
            var depth = _textures[pass.DepthTarget.Id - 1].Descriptor;
            if (color.SampleCount != depth.SampleCount)
                throw new InvalidOperationException($"Render-graph pass '{pass.Label}' color/depth sample counts differ.");
        }
    }

    private void ValidateTexture(RenderGraphTexture2D texture)
    {
        if (!texture.IsValid || texture.Id > _textures.Count) throw new ArgumentException("Unknown render-graph texture.", nameof(texture));
    }

    private void ValidateBuffer(RenderGraphBuffer2D buffer)
    {
        if (!buffer.IsValid || buffer.Id > _buffers.Count) throw new ArgumentException("Unknown render-graph buffer.", nameof(buffer));
    }

    private static string NormalizeLabel(string label, int id) => string.IsNullOrWhiteSpace(label) ? $"render-pass-{id}" : label;

    private static int[] BuildExecutionOrder(TextureDefinition[] textures, BufferDefinition[] buffers, PassDefinition[] passes)
    {
        var count = passes.Length;
        var edges = new HashSet<int>[count];
        var indegree = new int[count];
        for (var index = 0; index < count; index++) edges[index] = new HashSet<int>();
        var lastWriter = new int[textures.Length + 1];
        var lastStore = new RhiStoreOperation2D[textures.Length + 1];
        var readers = new List<int>[textures.Length + 1];
        for (var index = 1; index < readers.Length; index++) readers[index] = new List<int>();
        var lastBufferWriter = new int[buffers.Length + 1];
        var bufferReaders = new List<int>[buffers.Length + 1];
        for (var index = 1; index < bufferReaders.Length; index++) bufferReaders[index] = new List<int>();

        void Edge(int fromId, int toId)
        {
            if (fromId <= 0 || toId <= 0 || fromId == toId) return;
            var from = fromId - 1;
            var to = toId - 1;
            if (edges[from].Add(to)) indegree[to]++;
        }

        for (var passIndex = 0; passIndex < count; passIndex++)
        {
            var pass = passes[passIndex];
            foreach (var dependency in pass.ExplicitDependencies) Edge(dependency, pass.Id);
            foreach (var resourceId in pass.Reads) RegisterRead(resourceId, pass);
            foreach (var bufferId in pass.BufferReads) RegisterBufferRead(bufferId, pass);
            foreach (var bufferId in pass.BufferWrites) RegisterBufferWrite(bufferId, pass);
            if (pass.Kind == PassKind.Resolve)
            {
                RegisterRead(pass.ResolveSource.Id, pass);
                RegisterWrite(pass.ResolveDestination.Id, pass, RhiLoadOperation2D.Clear, RhiStoreOperation2D.Store);
                continue;
            }
            if (pass.ColorTarget.IsValid) RegisterWrite(pass.ColorTarget.Id, pass, pass.ColorLoad, pass.ColorStore);
            if (pass.DepthTarget.IsValid) RegisterWrite(pass.DepthTarget.Id, pass, pass.DepthLoad, pass.DepthStore);
        }

        void RegisterRead(int resourceId, PassDefinition reader)
        {
            if (lastWriter[resourceId] == 0)
                throw new InvalidOperationException($"Render-graph pass '{reader.Label}' reads transient texture {resourceId} before any pass writes it.");
            if (lastStore[resourceId] == RhiStoreOperation2D.Discard)
                throw new InvalidOperationException($"Render-graph pass '{reader.Label}' reads transient texture {resourceId} after its previous writer discarded the attachment.");
            Edge(lastWriter[resourceId], reader.Id);
            readers[resourceId].Add(reader.Id);
        }

        void RegisterWrite(int resourceId, PassDefinition writer, RhiLoadOperation2D load, RhiStoreOperation2D store)
        {
            if (load == RhiLoadOperation2D.Load)
            {
                if (lastWriter[resourceId] == 0)
                    throw new InvalidOperationException($"Render-graph pass '{writer.Label}' loads transient texture {resourceId} before it has defined contents.");
                if (lastStore[resourceId] == RhiStoreOperation2D.Discard)
                    throw new InvalidOperationException($"Render-graph pass '{writer.Label}' loads transient texture {resourceId} after its previous writer discarded the attachment.");
            }
            Edge(lastWriter[resourceId], writer.Id);
            foreach (var reader in readers[resourceId]) Edge(reader, writer.Id);
            readers[resourceId].Clear();
            lastWriter[resourceId] = writer.Id;
            lastStore[resourceId] = store;
        }

        void RegisterBufferRead(int resourceId, PassDefinition reader)
        {
            if (lastBufferWriter[resourceId] == 0)
                throw new InvalidOperationException($"Render-graph pass '{reader.Label}' reads transient buffer {resourceId} before any pass writes it.");
            Edge(lastBufferWriter[resourceId], reader.Id);
            bufferReaders[resourceId].Add(reader.Id);
        }

        void RegisterBufferWrite(int resourceId, PassDefinition writer)
        {
            Edge(lastBufferWriter[resourceId], writer.Id);
            foreach (var reader in bufferReaders[resourceId]) Edge(reader, writer.Id);
            bufferReaders[resourceId].Clear();
            lastBufferWriter[resourceId] = writer.Id;
        }

        var ready = new PriorityQueue<int, int>();
        for (var index = 0; index < count; index++) if (indegree[index] == 0) ready.Enqueue(index, index);
        var order = new int[count];
        var written = 0;
        while (ready.TryDequeue(out var passIndex, out _))
        {
            order[written++] = passIndex;
            foreach (var target in edges[passIndex]) if (--indegree[target] == 0) ready.Enqueue(target, target);
        }
        if (written != count) throw new InvalidOperationException("Render graph contains a cyclic pass dependency.");
        return order;
    }

    private static TexturePhysicalPlan BuildPhysicalTexturePlan(TextureDefinition[] textures, PassDefinition[] passes, int[] executionOrder)
    {
        var first = new int[textures.Length];
        var last = new int[textures.Length];
        Array.Fill(first, int.MaxValue);
        Array.Fill(last, -1);
        for (var orderIndex = 0; orderIndex < executionOrder.Length; orderIndex++)
        {
            var pass = passes[executionOrder[orderIndex]];
            foreach (var id in pass.Reads) Touch(id, orderIndex);
            if (pass.ColorTarget.IsValid) Touch(pass.ColorTarget.Id, orderIndex);
            if (pass.DepthTarget.IsValid) Touch(pass.DepthTarget.Id, orderIndex);
            if (pass.Kind == PassKind.Resolve)
            {
                Touch(pass.ResolveSource.Id, orderIndex);
                Touch(pass.ResolveDestination.Id, orderIndex);
            }
        }

        void Touch(int id, int order)
        {
            var index = id - 1;
            if (order < first[index]) first[index] = order;
            if (order > last[index]) last[index] = order;
        }

        var mapping = new int[textures.Length];
        var slots = new List<SlotPlan>();
        var logicalOrder = Enumerable.Range(0, textures.Length)
            .OrderBy(index => first[index] == int.MaxValue ? int.MaxValue : first[index])
            .ThenBy(index => index);
        foreach (var textureIndex in logicalOrder)
        {
            var descriptor = textures[textureIndex].Descriptor;
            if (first[textureIndex] == int.MaxValue)
            {
                // Keep unused logical resources dedicated: callers may retain them through a custom pass only if declared later.
                var slot = slots.Count;
                slots.Add(new SlotPlan(descriptor, int.MaxValue));
                mapping[textureIndex] = slot;
                continue;
            }
            var selected = -1;
            if (descriptor.Lifetime == RenderGraphResourceLifetime2D.Transient)
            {
                for (var slotIndex = 0; slotIndex < slots.Count; slotIndex++)
                {
                    var slot = slots[slotIndex];
                    if (slot.LastUse < first[textureIndex] && descriptor.CanAlias(slot.Descriptor))
                    {
                        selected = slotIndex;
                        break;
                    }
                }
            }
            if (selected < 0)
            {
                selected = slots.Count;
                slots.Add(new SlotPlan(descriptor, last[textureIndex]));
            }
            else slots[selected] = slots[selected] with { LastUse = last[textureIndex] };
            mapping[textureIndex] = selected;
        }
        return new TexturePhysicalPlan(mapping, slots.Select(static slot => slot.Descriptor).ToArray());
    }

    private static BufferPhysicalPlan BuildPhysicalBufferPlan(BufferDefinition[] buffers, PassDefinition[] passes, int[] executionOrder)
    {
        var first = new int[buffers.Length];
        var last = new int[buffers.Length];
        Array.Fill(first, int.MaxValue);
        Array.Fill(last, -1);
        for (var orderIndex = 0; orderIndex < executionOrder.Length; orderIndex++)
        {
            var pass = passes[executionOrder[orderIndex]];
            foreach (var id in pass.BufferReads) Touch(id, orderIndex);
            foreach (var id in pass.BufferWrites) Touch(id, orderIndex);
        }
        void Touch(int id, int order)
        {
            var index = id - 1;
            if (order < first[index]) first[index] = order;
            if (order > last[index]) last[index] = order;
        }

        var mapping = new int[buffers.Length];
        var slots = new List<BufferSlotPlan>();
        var logicalOrder = Enumerable.Range(0, buffers.Length)
            .OrderBy(index => first[index] == int.MaxValue ? int.MaxValue : first[index])
            .ThenBy(index => index);
        foreach (var bufferIndex in logicalOrder)
        {
            var descriptor = buffers[bufferIndex].Descriptor;
            if (first[bufferIndex] == int.MaxValue)
            {
                var slot = slots.Count;
                slots.Add(new BufferSlotPlan(descriptor, int.MaxValue));
                mapping[bufferIndex] = slot;
                continue;
            }
            var selected = -1;
            if (descriptor.Lifetime == RenderGraphResourceLifetime2D.Transient)
            {
                for (var slotIndex = 0; slotIndex < slots.Count; slotIndex++)
                {
                    var slot = slots[slotIndex];
                    if (slot.LastUse < first[bufferIndex] && descriptor.CanAlias(slot.Descriptor))
                    {
                        selected = slotIndex;
                        break;
                    }
                }
            }
            if (selected < 0)
            {
                selected = slots.Count;
                slots.Add(new BufferSlotPlan(descriptor, last[bufferIndex]));
            }
            else slots[selected] = slots[selected] with { LastUse = last[bufferIndex] };
            mapping[bufferIndex] = selected;
        }
        return new BufferPhysicalPlan(mapping, slots.Select(static slot => slot.Descriptor).ToArray());
    }

    internal sealed class TextureDefinition(RenderGraphTextureDescriptor2D descriptor)
    {
        public RenderGraphTextureDescriptor2D Descriptor { get; } = descriptor;
    }

    internal sealed class BufferDefinition(RenderGraphBufferDescriptor2D descriptor)
    {
        public RenderGraphBufferDescriptor2D Descriptor { get; } = descriptor;
    }

    internal enum PassKind : byte { Render, Resolve }

    internal sealed class PassDefinition(int id, string label, Action<RenderGraphPassContext2D>? record, PassKind kind)
    {
        public int Id { get; } = id;
        public string Label { get; } = label;
        public Action<RenderGraphPassContext2D>? Record { get; } = record;
        public PassKind Kind { get; } = kind;
        public List<int> Reads { get; } = new();
        public List<int> BufferReads { get; } = new();
        public List<int> BufferWrites { get; } = new();
        public List<int> ExplicitDependencies { get; } = new();
        public RenderGraphTexture2D ColorTarget;
        public RenderGraphTexture2D DepthTarget;
        public RenderGraphTexture2D ResolveSource;
        public RenderGraphTexture2D ResolveDestination;
        public bool PresentationTarget;
        public bool AllowFusion;
        public RhiLoadOperation2D ColorLoad = RhiLoadOperation2D.Clear;
        public RhiStoreOperation2D ColorStore = RhiStoreOperation2D.Store;
        public ColorRgba2D ClearColor = ColorRgba2D.Transparent;
        public RhiLoadOperation2D DepthLoad = RhiLoadOperation2D.Discard;
        public RhiStoreOperation2D DepthStore = RhiStoreOperation2D.Discard;
        public float ClearDepth = 1f;
        public uint ClearStencil;
    }

    private readonly record struct SlotPlan(RenderGraphTextureDescriptor2D Descriptor, int LastUse);
    private readonly record struct BufferSlotPlan(RenderGraphBufferDescriptor2D Descriptor, int LastUse);
    private readonly record struct TexturePhysicalPlan(int[] TextureToSlot, RenderGraphTextureDescriptor2D[] SlotDescriptors);
    private readonly record struct BufferPhysicalPlan(int[] BufferToSlot, RenderGraphBufferDescriptor2D[] SlotDescriptors);
}

public readonly struct RenderGraphPassContext2D
{
    private readonly RenderGraph2D _graph;
    private readonly RhiCommandEncoder2D _encoder;
    private readonly int _passIndex;
    private readonly bool _borrowActiveRenderPass;

    internal RenderGraphPassContext2D(
        RenderGraph2D graph,
        RhiCommandEncoder2D encoder,
        int passIndex,
        in RhiFrameContext2D frame,
        bool borrowActiveRenderPass = false)
    {
        _graph = graph;
        _encoder = encoder;
        _passIndex = passIndex;
        _borrowActiveRenderPass = borrowActiveRenderPass;
        Frame = frame;
    }

    public RhiFrameContext2D Frame { get; }
    public RhiResourceHandle2D GetTexture(RenderGraphTexture2D texture) => _graph.ResolveTextureForPass(_passIndex, texture);
    public (int Width, int Height) GetTextureSize(RenderGraphTexture2D texture) => _graph.ResolveTextureSize(texture);
    public RhiResourceHandle2D GetBuffer(RenderGraphBuffer2D buffer) => _graph.ResolveBufferForPass(_passIndex, buffer);
    public RhiResourceHandle2D RenderTarget => _graph.ResolvePassTarget(_passIndex);

    public RhiRenderPassEncoder2D BeginRenderPass()
        => _borrowActiveRenderPass
            ? _encoder.BorrowActiveRenderPass()
            : _encoder.BeginRenderPass(_graph.CreatePassDescriptor(_passIndex));
}

/// <summary>
/// Compiled GPU render graph. Dependency/lifetime analysis occurs once. Transient logical textures
/// with non-overlapping lifetimes alias retained physical GPU attachments; resize rebuilds the pool.
/// </summary>
public sealed class RenderGraph2D : IRhiFrameSource2D, IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly RenderGraphResourcePool2D _resourcePool;
    private readonly bool _ownsResourcePool;
    private readonly RenderGraphBuilder2D.TextureDefinition[] _textures;
    private readonly RenderGraphBuilder2D.BufferDefinition[] _buffers;
    private readonly RenderGraphBuilder2D.PassDefinition[] _passes;
    private readonly int[] _executionOrder;
    private readonly int[] _textureToSlot;
    private readonly RenderGraphTextureDescriptor2D[] _slotDescriptors;
    private readonly RhiResourceHandle2D[] _physicalTextures;
    private readonly RhiResourceHandle2D[] _textureHandles;
    private readonly int[] _bufferToSlot;
    private readonly RenderGraphBufferDescriptor2D[] _bufferSlotDescriptors;
    private readonly RhiResourceHandle2D[] _physicalBuffers;
    private readonly RhiResourceHandle2D[] _bufferHandles;
    private readonly int[] _textureWidths;
    private readonly int[] _textureHeights;
    private readonly RhiResourceHandle2D[] _passTargets;
    private readonly int[] _fusionRunLengths;
    private int _surfaceWidth;
    private int _surfaceHeight;
    private bool _disposed;
    private RenderGraphResourceStatistics2D _resourceStatistics;

    internal RenderGraph2D(
        RhiResourceRegistry2D resources,
        RenderGraphResourcePool2D? resourcePool,
        RenderGraphBuilder2D.TextureDefinition[] textures,
        RenderGraphBuilder2D.BufferDefinition[] buffers,
        RenderGraphBuilder2D.PassDefinition[] passes,
        int[] executionOrder,
        int[] textureToSlot,
        RenderGraphTextureDescriptor2D[] slotDescriptors,
        int[] bufferToSlot,
        RenderGraphBufferDescriptor2D[] bufferSlotDescriptors)
    {
        _resources = resources;
        _resourcePool = resourcePool ?? new RenderGraphResourcePool2D(resources);
        _ownsResourcePool = resourcePool is null;
        _textures = textures;
        _buffers = buffers;
        _passes = passes;
        _executionOrder = executionOrder;
        _textureToSlot = textureToSlot;
        _slotDescriptors = slotDescriptors;
        _physicalTextures = new RhiResourceHandle2D[slotDescriptors.Length];
        _textureHandles = new RhiResourceHandle2D[textures.Length];
        _bufferToSlot = bufferToSlot;
        _bufferSlotDescriptors = bufferSlotDescriptors;
        _physicalBuffers = new RhiResourceHandle2D[bufferSlotDescriptors.Length];
        _bufferHandles = new RhiResourceHandle2D[buffers.Length];
        _textureWidths = new int[textures.Length];
        _textureHeights = new int[textures.Length];
        _passTargets = new RhiResourceHandle2D[passes.Length];
        _fusionRunLengths = BuildFusionRunLengths(passes, executionOrder);
        var logicalRenderPasses = passes.Count(static p => p.Kind == RenderGraphBuilder2D.PassKind.Render);
        var physicalRenderPasses = CountPhysicalRenderPasses(passes, executionOrder, _fusionRunLengths);
        _resourceStatistics = new RenderGraphResourceStatistics2D(
            textures.Length,
            slotDescriptors.Length,
            textures.Length - slotDescriptors.Length,
            0,
            0,
            passes.Count(static p => p.Kind == RenderGraphBuilder2D.PassKind.Resolve),
            logicalRenderPasses,
            physicalRenderPasses,
            logicalRenderPasses - physicalRenderPasses,
            buffers.Length,
            bufferSlotDescriptors.Length,
            buffers.Length - bufferSlotDescriptors.Length,
            bufferSlotDescriptors.Sum(static descriptor => (long)descriptor.SizeInBytes),
            _resourcePool.RetainedBytes);
    }

    public event EventHandler? Invalidated;
    public event EventHandler? ResourcesReleasing;
    public int PassCount => _passes.Length;
    public int TextureCount => _textures.Length;
    public int BufferCount => _buffers.Length;
    public RenderGraphResourceStatistics2D ResourceStatistics => _resourceStatistics with { SharedPoolRetainedBytes = _resourcePool.RetainedBytes };

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(encoder);
        EnsureResources(context.PixelWidth, context.PixelHeight);
        for (var orderIndex = 0; orderIndex < _executionOrder.Length;)
        {
            var passIndex = _executionOrder[orderIndex];
            var pass = _passes[passIndex];
            if (pass.Kind == RenderGraphBuilder2D.PassKind.Resolve)
            {
                encoder.ResolveTexture(ResolveTexture(pass.ResolveSource), ResolveTexture(pass.ResolveDestination));
                orderIndex++;
                continue;
            }

            var runLength = _fusionRunLengths[orderIndex];
            if (runLength <= 1)
            {
                pass.Record!(new RenderGraphPassContext2D(this, encoder, passIndex, context));
                orderIndex++;
                continue;
            }

            var lastPassIndex = _executionOrder[orderIndex + runLength - 1];
            using (var physicalPass = encoder.BeginRenderPass(CreateFusedPassDescriptor(passIndex, lastPassIndex, runLength)))
            {
                for (var fusedOffset = 0; fusedOffset < runLength; fusedOffset++)
                {
                    var logicalPassIndex = _executionOrder[orderIndex + fusedOffset];
                    if (fusedOffset != 0) encoder.ResetLogicalPassBindings();
                    _passes[logicalPassIndex].Record!(new RenderGraphPassContext2D(this, encoder, logicalPassIndex, context, borrowActiveRenderPass: true));
                }
            }
            orderIndex += runLength;
        }
    }

    public void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResourcesReleasing?.Invoke(this, EventArgs.Empty);
        DestroyGpuResources();
        if (_ownsResourcePool) _resourcePool.Dispose();
        Invalidated = null;
        ResourcesReleasing = null;
    }

    internal RhiResourceHandle2D ResolveTexture(RenderGraphTexture2D texture)
    {
        if (!texture.IsValid || texture.Id > _textureHandles.Length) throw new ArgumentException("Unknown render-graph texture.", nameof(texture));
        var handle = _textureHandles[texture.Id - 1];
        if (!handle.IsValid) throw new InvalidOperationException("Render-graph resources have not been allocated for the current frame yet.");
        return handle;
    }

    internal RhiResourceHandle2D ResolveTextureForPass(int passIndex, RenderGraphTexture2D texture)
    {
        if ((uint)passIndex >= (uint)_passes.Length) throw new ArgumentOutOfRangeException(nameof(passIndex));
        if (!texture.IsValid || texture.Id > _textures.Length) throw new ArgumentException("Unknown render-graph texture.", nameof(texture));
        var pass = _passes[passIndex];
        if (!pass.Reads.Contains(texture.Id) && pass.ColorTarget != texture && pass.DepthTarget != texture)
            throw new InvalidOperationException($"Render-graph pass '{pass.Label}' accessed texture {texture.Id} without declaring Read() or attachment ownership. Undeclared access would invalidate lifetime aliasing.");
        return ResolveTexture(texture);
    }

    internal RhiResourceHandle2D ResolveBufferForPass(int passIndex, RenderGraphBuffer2D buffer)
    {
        if ((uint)passIndex >= (uint)_passes.Length) throw new ArgumentOutOfRangeException(nameof(passIndex));
        if (!buffer.IsValid || buffer.Id > _bufferHandles.Length) throw new ArgumentException("Unknown render-graph buffer.", nameof(buffer));
        var pass = _passes[passIndex];
        if (!pass.BufferReads.Contains(buffer.Id) && !pass.BufferWrites.Contains(buffer.Id))
            throw new InvalidOperationException($"Render-graph pass '{pass.Label}' accessed buffer {buffer.Id} without declaring Read() or Write(). Undeclared access would invalidate lifetime aliasing.");
        var handle = _bufferHandles[buffer.Id - 1];
        if (!handle.IsValid) throw new InvalidOperationException("Render-graph resources have not been allocated for the current frame yet.");
        return handle;
    }

    internal (int Width, int Height) ResolveTextureSize(RenderGraphTexture2D texture)
    {
        if (!texture.IsValid || texture.Id > _textureHandles.Length) throw new ArgumentException("Unknown render-graph texture.", nameof(texture));
        return (_textureWidths[texture.Id - 1], _textureHeights[texture.Id - 1]);
    }

    internal RhiResourceHandle2D ResolvePassTarget(int passIndex) => _passTargets[passIndex];

    internal RhiRenderPassDescriptor2D CreatePassDescriptor(int passIndex)
    {
        var pass = _passes[passIndex];
        if (pass.Kind != RenderGraphBuilder2D.PassKind.Render) throw new InvalidOperationException("Resolve passes do not expose render-pass encoders.");
        return new RhiRenderPassDescriptor2D(
            pass.PresentationTarget ? default : _passTargets[passIndex],
            pass.ColorLoad,
            pass.ColorStore,
            pass.ClearColor,
            pass.DepthLoad,
            pass.DepthStore,
            pass.ClearDepth,
            pass.ClearStencil,
            pass.Label);
    }

    private RhiRenderPassDescriptor2D CreateFusedPassDescriptor(int firstPassIndex, int lastPassIndex, int runLength)
    {
        var first = _passes[firstPassIndex];
        var last = _passes[lastPassIndex];
        return new RhiRenderPassDescriptor2D(
            first.PresentationTarget ? default : _passTargets[firstPassIndex],
            first.ColorLoad,
            last.ColorStore,
            first.ClearColor,
            first.DepthLoad,
            last.DepthStore,
            first.ClearDepth,
            first.ClearStencil,
            $"{first.Label}+{runLength - 1}-fused");
    }

    private static int[] BuildFusionRunLengths(RenderGraphBuilder2D.PassDefinition[] passes, int[] executionOrder)
    {
        var runLengths = new int[executionOrder.Length];
        for (var orderIndex = 0; orderIndex < executionOrder.Length;)
        {
            var firstIndex = executionOrder[orderIndex];
            if (passes[firstIndex].Kind != RenderGraphBuilder2D.PassKind.Render)
            {
                runLengths[orderIndex++] = 1;
                continue;
            }

            var length = 1;
            while (orderIndex + length < executionOrder.Length)
            {
                var previous = passes[executionOrder[orderIndex + length - 1]];
                var next = passes[executionOrder[orderIndex + length]];
                if (!CanFuse(previous, next)) break;
                length++;
            }
            runLengths[orderIndex] = length;
            orderIndex += length;
        }
        return runLengths;
    }

    private static int CountPhysicalRenderPasses(
        RenderGraphBuilder2D.PassDefinition[] passes,
        int[] executionOrder,
        int[] fusionRunLengths)
    {
        var count = 0;
        for (var orderIndex = 0; orderIndex < executionOrder.Length;)
        {
            if (passes[executionOrder[orderIndex]].Kind == RenderGraphBuilder2D.PassKind.Render) count++;
            orderIndex += Math.Max(1, fusionRunLengths[orderIndex]);
        }
        return count;
    }

    private static bool CanFuse(RenderGraphBuilder2D.PassDefinition previous, RenderGraphBuilder2D.PassDefinition next)
    {
        if (previous.Kind != RenderGraphBuilder2D.PassKind.Render || next.Kind != RenderGraphBuilder2D.PassKind.Render) return false;
        if (!previous.AllowFusion || !next.AllowFusion) return false;
        if (previous.PresentationTarget != next.PresentationTarget) return false;
        if (!previous.PresentationTarget && previous.ColorTarget != next.ColorTarget) return false;
        if (previous.DepthTarget != next.DepthTarget) return false;
        if (previous.ColorStore != RhiStoreOperation2D.Store || next.ColorLoad != RhiLoadOperation2D.Load) return false;
        if (previous.DepthTarget.IsValid &&
            (previous.DepthStore != RhiStoreOperation2D.Store || next.DepthLoad != RhiLoadOperation2D.Load)) return false;
        return true;
    }

    private void EnsureResources(int surfaceWidth, int surfaceHeight)
    {
        if (surfaceWidth <= 0 || surfaceHeight <= 0) throw new ArgumentOutOfRangeException(nameof(surfaceWidth));
        var requiresRebuild = _surfaceWidth == 0 || _surfaceHeight == 0;
        for (var index = 0; index < _textures.Length && !requiresRebuild; index++)
        {
            var size = _textures[index].Descriptor.Resolve(surfaceWidth, surfaceHeight);
            requiresRebuild = size.Width != _textureWidths[index] || size.Height != _textureHeights[index];
        }
        if (!requiresRebuild) return;

        if (_surfaceWidth != 0 || _surfaceHeight != 0) ResourcesReleasing?.Invoke(this, EventArgs.Empty);
        DestroyGpuResources();
        _surfaceWidth = surfaceWidth;
        _surfaceHeight = surfaceHeight;
        long estimatedBytes = 0;

        for (var slot = 0; slot < _bufferSlotDescriptors.Length; slot++)
        {
            var descriptor = _bufferSlotDescriptors[slot];
            _physicalBuffers[slot] = _resourcePool.AcquireBuffer(descriptor.ToRhiDescriptor(slot));
        }
        for (var index = 0; index < _buffers.Length; index++)
            _bufferHandles[index] = _physicalBuffers[_bufferToSlot[index]];

        for (var slot = 0; slot < _slotDescriptors.Length; slot++)
        {
            var descriptor = _slotDescriptors[slot];
            var size = descriptor.Resolve(surfaceWidth, surfaceHeight);
            _physicalTextures[slot] = _resourcePool.AcquireTexture(new RhiTextureDescriptor2D(
                size.Width,
                size.Height,
                descriptor.Format,
                descriptor.Usage,
                sampleCount: descriptor.SampleCount,
                label: string.IsNullOrWhiteSpace(descriptor.Label) ? $"render-graph-pool-{slot + 1}" : $"{descriptor.Label}-pool",
                residency: descriptor.SampleCount > 1 ? RhiResourceResidency2D.GpuOnly : RhiResourceResidency2D.Automatic));
            estimatedBytes = checked(estimatedBytes + (long)size.Width * size.Height * BytesPerPixel(descriptor.Format) * descriptor.SampleCount);
        }

        for (var index = 0; index < _textures.Length; index++)
        {
            var descriptor = _textures[index].Descriptor;
            var size = descriptor.Resolve(surfaceWidth, surfaceHeight);
            _textureWidths[index] = size.Width;
            _textureHeights[index] = size.Height;
            _textureHandles[index] = _physicalTextures[_textureToSlot[index]];
        }

        var renderTargetCount = 0;
        for (var passIndex = 0; passIndex < _passes.Length; passIndex++)
        {
            var pass = _passes[passIndex];
            if (pass.Kind != RenderGraphBuilder2D.PassKind.Render || pass.PresentationTarget) continue;
            var color = ResolveTexture(pass.ColorTarget);
            var depth = pass.DepthTarget.IsValid ? ResolveTexture(pass.DepthTarget) : default;
            if (depth.IsValid)
            {
                var colorIndex = pass.ColorTarget.Id - 1;
                var depthIndex = pass.DepthTarget.Id - 1;
                if (_textureWidths[colorIndex] != _textureWidths[depthIndex] || _textureHeights[colorIndex] != _textureHeights[depthIndex])
                    throw new InvalidOperationException($"Render-graph pass '{pass.Label}' color/depth targets resolve to different dimensions.");
                if (_textures[colorIndex].Descriptor.SampleCount != _textures[depthIndex].Descriptor.SampleCount)
                    throw new InvalidOperationException($"Render-graph pass '{pass.Label}' color/depth targets resolve to different sample counts.");
            }
            _passTargets[passIndex] = _resources.CreateRenderTarget(new RhiRenderTargetDescriptor2D(color, depth, label: $"render-graph-target-{pass.Label}"));
            renderTargetCount++;
        }
        _resourceStatistics = _resourceStatistics with
        {
            EstimatedGpuBytes = estimatedBytes,
            EstimatedBufferBytes = _bufferSlotDescriptors.Sum(static descriptor => (long)descriptor.SizeInBytes),
            RenderTargets = renderTargetCount,
            SharedPoolRetainedBytes = _resourcePool.RetainedBytes
        };
    }

    private static int BytesPerPixel(RhiTextureFormat2D format) => format switch
    {
        RhiTextureFormat2D.R8Unorm => 1,
        RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb or RhiTextureFormat2D.Depth24Stencil8 => 4,
        RhiTextureFormat2D.Rgba32Float => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private void DestroyGpuResources()
    {
        for (var index = 0; index < _passTargets.Length; index++)
        {
            var handle = _passTargets[index];
            if (handle.IsValid && _resources.IsAlive(handle)) _resources.Destroy(handle);
            _passTargets[index] = default;
        }
        for (var index = 0; index < _physicalTextures.Length; index++)
        {
            var handle = _physicalTextures[index];
            if (handle.IsValid)
            {
                var descriptor = _slotDescriptors[index];
                var size = descriptor.Resolve(Math.Max(1, _surfaceWidth), Math.Max(1, _surfaceHeight));
                _resourcePool.ReleaseTexture(handle, new RhiTextureDescriptor2D(
                    size.Width, size.Height, descriptor.Format, descriptor.Usage, sampleCount: descriptor.SampleCount,
                    label: string.IsNullOrWhiteSpace(descriptor.Label) ? $"render-graph-pool-{index + 1}" : $"{descriptor.Label}-pool",
                    residency: descriptor.SampleCount > 1 ? RhiResourceResidency2D.GpuOnly : RhiResourceResidency2D.Automatic));
            }
            _physicalTextures[index] = default;
        }
        for (var index = 0; index < _physicalBuffers.Length; index++)
        {
            var handle = _physicalBuffers[index];
            if (handle.IsValid) _resourcePool.ReleaseBuffer(handle, _bufferSlotDescriptors[index].ToRhiDescriptor(index));
            _physicalBuffers[index] = default;
        }
        Array.Clear(_textureHandles, 0, _textureHandles.Length);
        Array.Clear(_bufferHandles, 0, _bufferHandles.Length);
        Array.Clear(_textureWidths, 0, _textureWidths.Length);
        Array.Clear(_textureHeights, 0, _textureHeights.Length);
        _resourceStatistics = _resourceStatistics with { EstimatedGpuBytes = 0, EstimatedBufferBytes = 0, RenderTargets = 0, SharedPoolRetainedBytes = _resourcePool.RetainedBytes };
    }
}
