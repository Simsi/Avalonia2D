using System.Collections.Immutable;

namespace Avalonia2D.Graphics.Rhi;

public sealed record RhiBufferDescriptor2D
{
    public RhiBufferDescriptor2D(
        int sizeInBytes,
        RhiBufferUsage2D usage,
        string? label = null,
        RhiResourceResidency2D residency = RhiResourceResidency2D.Automatic)
    {
        if (sizeInBytes <= 0) throw new ArgumentOutOfRangeException(nameof(sizeInBytes));
        if (usage == RhiBufferUsage2D.None) throw new ArgumentOutOfRangeException(nameof(usage));
        if (!Enum.IsDefined(residency)) throw new ArgumentOutOfRangeException(nameof(residency));
        if (residency == RhiResourceResidency2D.GpuOnly &&
            (usage & (RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination)) != 0)
            throw new ArgumentException("GpuOnly buffers cannot declare CPU-write usage.", nameof(residency));
        SizeInBytes = sizeInBytes;
        Usage = usage;
        Residency = residency;
        Label = label ?? string.Empty;
    }

    public int SizeInBytes { get; }
    public RhiBufferUsage2D Usage { get; }
    public RhiResourceResidency2D Residency { get; }
    public string Label { get; }
}

public sealed record RhiTextureDescriptor2D
{
    public RhiTextureDescriptor2D(
        int width,
        int height,
        RhiTextureFormat2D format,
        RhiTextureUsage2D usage,
        RhiTextureDimension2D dimension = RhiTextureDimension2D.Texture2D,
        int arrayLayers = 1,
        int mipLevels = 1,
        int sampleCount = 1,
        string? label = null,
        RhiResourceResidency2D residency = RhiResourceResidency2D.Automatic)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (arrayLayers <= 0 || arrayLayers > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(arrayLayers));
        if (mipLevels <= 0 || mipLevels > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(mipLevels));
        var maximumMipLevels = 1 + (int)MathF.Floor(MathF.Log2(Math.Max(width, height)));
        if (mipLevels > maximumMipLevels)
            throw new ArgumentOutOfRangeException(nameof(mipLevels), $"Texture dimensions {width}x{height} support at most {maximumMipLevels} mip levels.");
        if (sampleCount is not (1 or 2 or 4 or 8))
            throw new ArgumentOutOfRangeException(nameof(sampleCount), "Portable MSAA sample count must be 1, 2, 4, or 8.");
        if (sampleCount > 1)
        {
            if (dimension != RhiTextureDimension2D.Texture2D || arrayLayers != 1 || mipLevels != 1)
                throw new NotSupportedException("Multisampled attachments must be single-layer, single-mip Texture2D resources.");
            if (usage != RhiTextureUsage2D.RenderTarget)
                throw new NotSupportedException("Portable multisampled resources are GPU-only render-target attachments. Resolve into a single-sample texture before sampling; no software fallback is permitted.");
            if (residency is not (RhiResourceResidency2D.Automatic or RhiResourceResidency2D.GpuOnly))
                throw new ArgumentException("Multisampled render-target attachments must use GPU-only residency.", nameof(residency));
        }
        if (dimension == RhiTextureDimension2D.Texture2D && arrayLayers != 1)
            throw new ArgumentException("Texture2D resources must have exactly one array layer.", nameof(arrayLayers));
        if (usage == RhiTextureUsage2D.None) throw new ArgumentOutOfRangeException(nameof(usage));
        if (format == RhiTextureFormat2D.Rgba32Float && (usage & RhiTextureUsage2D.RenderTarget) != 0)
            throw new NotSupportedException("Rgba32Float is a sampled/data-texture format in the portable engine contract; float render-target support is not assumed and no CPU fallback is permitted.");
        if (format == RhiTextureFormat2D.Depth24Stencil8)
        {
            if (dimension != RhiTextureDimension2D.Texture2D || arrayLayers != 1 || mipLevels != 1)
                throw new NotSupportedException("The portable Stage 2 depth/stencil texture contract requires a single-layer, single-mip Texture2D.");
            if (usage != RhiTextureUsage2D.RenderTarget)
                throw new NotSupportedException("Depth24Stencil8 textures are render-target attachments only in the portable Stage 2 contract.");
        }
        Width = width;
        Height = height;
        Format = format;
        Usage = usage;
        Dimension = dimension;
        ArrayLayers = arrayLayers;
        MipLevels = mipLevels;
        SampleCount = sampleCount;
        if (!Enum.IsDefined(residency)) throw new ArgumentOutOfRangeException(nameof(residency));
        if (residency == RhiResourceResidency2D.GpuOnly &&
            (usage & RhiTextureUsage2D.CopyDestination) != 0)
            throw new ArgumentException("GpuOnly textures cannot declare CopyDestination usage.", nameof(residency));
        Residency = residency;
        Label = label ?? string.Empty;
    }

    public int Width { get; }
    public int Height { get; }
    public RhiTextureFormat2D Format { get; }
    public RhiTextureUsage2D Usage { get; }
    public RhiTextureDimension2D Dimension { get; }
    public int ArrayLayers { get; }
    public int MipLevels { get; }
    public int SampleCount { get; }
    public RhiResourceResidency2D Residency { get; }
    public string Label { get; }

    public RhiColorSpace2D ColorSpace => Format == RhiTextureFormat2D.Rgba8UnormSrgb ? RhiColorSpace2D.Srgb : RhiColorSpace2D.Linear;

    public int BytesPerPixel => Format switch
    {
        RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb or RhiTextureFormat2D.Depth24Stencil8 => 4,
        RhiTextureFormat2D.R8Unorm => 1,
        RhiTextureFormat2D.Rgba32Float => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(Format))
    };

    public int GetMipWidth(int mipLevel) => Math.Max(1, Width >> ValidateMip(mipLevel));
    public int GetMipHeight(int mipLevel) => Math.Max(1, Height >> ValidateMip(mipLevel));

    public int GetSubresourceSize(int mipLevel)
        => checked(GetMipWidth(mipLevel) * GetMipHeight(mipLevel) * BytesPerPixel);

    public int GetTotalDataSize()
    {
        var total = 0;
        for (var mip = 0; mip < MipLevels; mip++) total = checked(total + GetSubresourceSize(mip) * ArrayLayers);
        return total;
    }

    /// <summary>Approximate physical attachment storage, including multisample storage.</summary>
    public long GetEstimatedGpuSize()
        => checked((long)GetTotalDataSize() * SampleCount);

    public int GetSubresourceOffset(int layer, int mipLevel)
    {
        if ((uint)layer >= (uint)ArrayLayers) throw new ArgumentOutOfRangeException(nameof(layer));
        ValidateMip(mipLevel);
        var offset = 0;
        for (var mip = 0; mip < mipLevel; mip++) offset = checked(offset + GetSubresourceSize(mip) * ArrayLayers);
        return checked(offset + GetSubresourceSize(mipLevel) * layer);
    }

    private int ValidateMip(int mipLevel)
    {
        if ((uint)mipLevel >= (uint)MipLevels) throw new ArgumentOutOfRangeException(nameof(mipLevel));
        return mipLevel;
    }
}

public sealed record RhiSamplerDescriptor2D(
    RhiFilterMode2D MinFilter,
    RhiFilterMode2D MagFilter,
    RhiMipmapFilterMode2D MipmapFilter,
    RhiAddressMode2D AddressU,
    RhiAddressMode2D AddressV,
    RhiAddressMode2D AddressW,
    float MaximumAnisotropy = 1f,
    string Label = "")
{
    public static RhiSamplerDescriptor2D LinearClamp { get; } = new(
        RhiFilterMode2D.Linear, RhiFilterMode2D.Linear, RhiMipmapFilterMode2D.Linear,
        RhiAddressMode2D.ClampToEdge, RhiAddressMode2D.ClampToEdge, RhiAddressMode2D.ClampToEdge);

    public static RhiSamplerDescriptor2D NearestClamp { get; } = new(
        RhiFilterMode2D.Nearest, RhiFilterMode2D.Nearest, RhiMipmapFilterMode2D.Nearest,
        RhiAddressMode2D.ClampToEdge, RhiAddressMode2D.ClampToEdge, RhiAddressMode2D.ClampToEdge);
}

public sealed record RhiShaderModuleDescriptor2D
{
    public RhiShaderModuleDescriptor2D(RhiShaderStage2D stage, string glslEs300Source, string? label = null)
    {
        if (string.IsNullOrWhiteSpace(glslEs300Source)) throw new ArgumentException("Shader source is required.", nameof(glslEs300Source));
        if (!glslEs300Source.TrimStart().StartsWith("#version 300 es", StringComparison.Ordinal))
            throw new ArgumentException("The portable shader contract requires '#version 300 es' as the first directive.", nameof(glslEs300Source));
        Stage = stage;
        GlslEs300Source = glslEs300Source;
        Label = label ?? string.Empty;
    }

    public RhiShaderStage2D Stage { get; }
    public string GlslEs300Source { get; }
    public string Label { get; }
}

public readonly record struct RhiVertexAttribute2D(string Name, int ShaderLocation, RhiVertexFormat2D Format, int Offset)
{
    public void Validate(int stride)
    {
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("Vertex attribute name is required.", nameof(Name));
        if (ShaderLocation < 0) throw new ArgumentOutOfRangeException(nameof(ShaderLocation));
        // Use subtraction rather than Offset + SizeInBytes so adversarial large offsets cannot
        // wrap a signed int and accidentally pass validation.
        if (Offset < 0 || SizeInBytes > stride || Offset > stride - SizeInBytes)
            throw new ArgumentOutOfRangeException(nameof(Offset));
    }

    public int SizeInBytes => Format switch
    {
        RhiVertexFormat2D.Float => 4,
        RhiVertexFormat2D.Float2 => 8,
        RhiVertexFormat2D.Float3 => 12,
        RhiVertexFormat2D.Float4 => 16,
        RhiVertexFormat2D.UByte4Normalized or RhiVertexFormat2D.UInt => 4,
        RhiVertexFormat2D.UInt2 => 8,
        RhiVertexFormat2D.UInt4 => 16,
        _ => throw new ArgumentOutOfRangeException(nameof(Format))
    };
}

public sealed record RhiVertexBufferLayout2D
{
    public RhiVertexBufferLayout2D(int slot, int stride, RhiVertexStepMode2D stepMode, IEnumerable<RhiVertexAttribute2D> attributes)
    {
        if (slot < 0) throw new ArgumentOutOfRangeException(nameof(slot));
        if (stride <= 0) throw new ArgumentOutOfRangeException(nameof(stride));
        Slot = slot;
        Stride = stride;
        StepMode = stepMode;
        Attributes = RhiImmutable2D.Copy(attributes);
        if (Attributes.IsDefaultOrEmpty) throw new ArgumentException("At least one vertex attribute is required.", nameof(attributes));
        foreach (var attribute in Attributes) attribute.Validate(stride);
        if (Attributes.Select(static item => item.ShaderLocation).Distinct().Count() != Attributes.Length)
            throw new ArgumentException("Vertex attribute shader locations must be unique within a layout.", nameof(attributes));
    }

    public int Slot { get; }
    public int Stride { get; }
    public RhiVertexStepMode2D StepMode { get; }
    public ImmutableArray<RhiVertexAttribute2D> Attributes { get; }
}

public readonly record struct RhiBlendComponent2D(RhiBlendFactor2D SourceFactor, RhiBlendFactor2D DestinationFactor, RhiBlendOperation2D Operation)
{
    public static RhiBlendComponent2D Replace => new(RhiBlendFactor2D.One, RhiBlendFactor2D.Zero, RhiBlendOperation2D.Add);
    public static RhiBlendComponent2D PremultipliedAlpha => new(RhiBlendFactor2D.One, RhiBlendFactor2D.OneMinusSourceAlpha, RhiBlendOperation2D.Add);
}

public sealed record RhiBlendState2D(bool Enabled, RhiBlendComponent2D Color, RhiBlendComponent2D Alpha)
{
    public static RhiBlendState2D Disabled { get; } = new(false, RhiBlendComponent2D.Replace, RhiBlendComponent2D.Replace);
    public static RhiBlendState2D Opaque => Disabled;
    public static RhiBlendState2D PremultipliedAlpha { get; } = new(true, RhiBlendComponent2D.PremultipliedAlpha, RhiBlendComponent2D.PremultipliedAlpha);
    public static RhiBlendState2D Additive { get; } = new(
        true,
        new RhiBlendComponent2D(RhiBlendFactor2D.One, RhiBlendFactor2D.One, RhiBlendOperation2D.Add),
        new RhiBlendComponent2D(RhiBlendFactor2D.One, RhiBlendFactor2D.One, RhiBlendOperation2D.Add));
    public static RhiBlendState2D Multiply { get; } = new(
        true,
        new RhiBlendComponent2D(RhiBlendFactor2D.DestinationColor, RhiBlendFactor2D.OneMinusSourceAlpha, RhiBlendOperation2D.Add),
        RhiBlendComponent2D.PremultipliedAlpha);
    public static RhiBlendState2D Screen { get; } = new(
        true,
        new RhiBlendComponent2D(RhiBlendFactor2D.One, RhiBlendFactor2D.OneMinusSourceColor, RhiBlendOperation2D.Add),
        RhiBlendComponent2D.PremultipliedAlpha);
}

public readonly record struct RhiStencilFaceState2D(
    RhiCompareFunction2D Compare,
    RhiStencilOperation2D FailOperation,
    RhiStencilOperation2D DepthFailOperation,
    RhiStencilOperation2D PassOperation)
{
    public static RhiStencilFaceState2D AlwaysKeep => new(
        RhiCompareFunction2D.Always, RhiStencilOperation2D.Keep, RhiStencilOperation2D.Keep, RhiStencilOperation2D.Keep);
}

public sealed record RhiDepthStencilState2D(
    bool DepthTestEnabled,
    bool DepthWriteEnabled,
    RhiCompareFunction2D DepthCompare,
    bool StencilEnabled,
    RhiStencilFaceState2D Front,
    RhiStencilFaceState2D Back,
    uint StencilReadMask,
    uint StencilWriteMask)
{
    public static RhiDepthStencilState2D Disabled { get; } = new(
        false, false, RhiCompareFunction2D.Always, false,
        RhiStencilFaceState2D.AlwaysKeep, RhiStencilFaceState2D.AlwaysKeep, uint.MaxValue, uint.MaxValue);
}

public readonly record struct RhiBindingLayoutEntry2D(
    int Binding,
    string Name,
    RhiBindingKind2D Kind,
    RhiShaderStageMask2D Visibility)
{
    public void Validate()
    {
        if (Binding < 0) throw new ArgumentOutOfRangeException(nameof(Binding));
        if (string.IsNullOrWhiteSpace(Name)) throw new ArgumentException("Binding name is required.", nameof(Name));
        if (Visibility == RhiShaderStageMask2D.None) throw new ArgumentOutOfRangeException(nameof(Visibility));
    }
}

public sealed record RhiRenderPipelineDescriptor2D
{
    public RhiRenderPipelineDescriptor2D(
        RhiResourceHandle2D vertexShader,
        RhiResourceHandle2D fragmentShader,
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
        RequireKind(vertexShader, RhiResourceKind2D.ShaderModule, nameof(vertexShader));
        RequireKind(fragmentShader, RhiResourceKind2D.ShaderModule, nameof(fragmentShader));
        VertexShader = vertexShader;
        FragmentShader = fragmentShader;
        VertexBuffers = RhiImmutable2D.Copy(vertexBuffers);
        Bindings = RhiImmutable2D.Copy(bindings);
        Topology = topology;
        CullMode = cullMode;
        FrontFace = frontFace;
        Blend = blend ?? RhiBlendState2D.Disabled;
        DepthStencil = depthStencil ?? RhiDepthStencilState2D.Disabled;
        ColorWriteMask = colorWriteMask;
        if (colorFormat == RhiTextureFormat2D.Depth24Stencil8)
            throw new ArgumentException("A render pipeline color format cannot be a depth/stencil format.", nameof(colorFormat));
        ColorFormat = colorFormat;
        DepthStencilFormat = depthStencilFormat;
        Label = label ?? string.Empty;
        TransformFeedbackVaryings = RhiImmutable2D.Copy(transformFeedbackVaryings);
        foreach (var varying in TransformFeedbackVaryings)
            if (string.IsNullOrWhiteSpace(varying)) throw new ArgumentException("Transform-feedback varying names cannot be empty.", nameof(transformFeedbackVaryings));
        if (TransformFeedbackVaryings.Distinct(StringComparer.Ordinal).Count() != TransformFeedbackVaryings.Length)
            throw new ArgumentException("Transform-feedback varying names must be unique.", nameof(transformFeedbackVaryings));
        if (VertexBuffers.Select(static item => item.Slot).Distinct().Count() != VertexBuffers.Length)
            throw new ArgumentException("Vertex buffer slots must be unique.", nameof(vertexBuffers));
        var allLocations = VertexBuffers.SelectMany(static item => item.Attributes).Select(static item => item.ShaderLocation).ToArray();
        if (allLocations.Distinct().Count() != allLocations.Length)
            throw new ArgumentException("Shader locations must be unique across all vertex buffers.", nameof(vertexBuffers));
        foreach (var binding in Bindings) binding.Validate();
        if (Bindings.Select(static item => item.Binding).Distinct().Count() != Bindings.Length)
            throw new ArgumentException("Binding indices must be unique.", nameof(bindings));
        if ((DepthStencil.DepthTestEnabled || DepthStencil.DepthWriteEnabled || DepthStencil.StencilEnabled) && DepthStencilFormat is null)
            throw new ArgumentException("A depth/stencil format is required when depth or stencil state is enabled.", nameof(depthStencilFormat));
        if (DepthStencilFormat is not null && DepthStencilFormat != RhiTextureFormat2D.Depth24Stencil8)
            throw new ArgumentException("Stage 2 supports Depth24Stencil8 as the portable depth/stencil format.", nameof(depthStencilFormat));
    }

    public RhiResourceHandle2D VertexShader { get; }
    public RhiResourceHandle2D FragmentShader { get; }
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
    /// <summary>Vertex-shader outputs captured interleaved into the bound transform-feedback buffer.</summary>
    public ImmutableArray<string> TransformFeedbackVaryings { get; }
    public bool UsesTransformFeedback => !TransformFeedbackVaryings.IsDefaultOrEmpty;

    private static void RequireKind(RhiResourceHandle2D handle, RhiResourceKind2D kind, string parameter)
    {
        if (!handle.IsValid || handle.Kind != kind) throw new ArgumentException($"Expected a valid {kind} handle.", parameter);
    }
}

public readonly record struct RhiTextureBinding2D(int Binding, RhiResourceHandle2D Texture, RhiResourceHandle2D Sampler)
{
    public void Validate()
    {
        if (Binding < 0) throw new ArgumentOutOfRangeException(nameof(Binding));
        if (!Texture.IsValid || Texture.Kind != RhiResourceKind2D.Texture) throw new ArgumentException("Invalid texture handle.", nameof(Texture));
        if (!Sampler.IsValid || Sampler.Kind != RhiResourceKind2D.Sampler) throw new ArgumentException("Invalid sampler handle.", nameof(Sampler));
    }
}

public readonly record struct RhiUniformBufferBinding2D(int Binding, RhiResourceHandle2D Buffer, int Offset, int Size)
{
    public void Validate()
    {
        if (Binding < 0) throw new ArgumentOutOfRangeException(nameof(Binding));
        if (!Buffer.IsValid || Buffer.Kind != RhiResourceKind2D.Buffer) throw new ArgumentException("Invalid buffer handle.", nameof(Buffer));
        if (Offset < 0 || Size <= 0) throw new ArgumentOutOfRangeException(nameof(Offset));
    }
}

public sealed record RhiBindGroupDescriptor2D
{
    public RhiBindGroupDescriptor2D(
        IEnumerable<RhiTextureBinding2D>? textures = null,
        IEnumerable<RhiUniformBufferBinding2D>? uniformBuffers = null,
        string? label = null)
    {
        Textures = RhiImmutable2D.Copy(textures);
        UniformBuffers = RhiImmutable2D.Copy(uniformBuffers);
        Label = label ?? string.Empty;
        foreach (var item in Textures) item.Validate();
        foreach (var item in UniformBuffers) item.Validate();
        if (Textures.Select(static item => item.Binding).Concat(UniformBuffers.Select(static item => item.Binding)).Distinct().Count() != Textures.Length + UniformBuffers.Length)
            throw new ArgumentException("Bind-group binding indices must be unique.");
    }

    public ImmutableArray<RhiTextureBinding2D> Textures { get; }
    public ImmutableArray<RhiUniformBufferBinding2D> UniformBuffers { get; }
    public string Label { get; }
}

public sealed record RhiRenderTargetDescriptor2D
{
    public RhiRenderTargetDescriptor2D(
        RhiResourceHandle2D colorTexture,
        RhiResourceHandle2D depthStencilTexture = default,
        int colorLayer = 0,
        int depthStencilLayer = 0,
        string? label = null)
    {
        if (!colorTexture.IsValid || colorTexture.Kind != RhiResourceKind2D.Texture)
            throw new ArgumentException("A valid color texture is required.", nameof(colorTexture));
        if (depthStencilTexture.IsValid && depthStencilTexture.Kind != RhiResourceKind2D.Texture)
            throw new ArgumentException("Depth/stencil attachment must be a texture.", nameof(depthStencilTexture));
        if (colorLayer < 0 || depthStencilLayer < 0) throw new ArgumentOutOfRangeException(nameof(colorLayer));
        ColorTexture = colorTexture;
        DepthStencilTexture = depthStencilTexture;
        ColorLayer = colorLayer;
        DepthStencilLayer = depthStencilLayer;
        Label = label ?? string.Empty;
    }

    public RhiResourceHandle2D ColorTexture { get; }
    public RhiResourceHandle2D DepthStencilTexture { get; }
    public int ColorLayer { get; }
    public int DepthStencilLayer { get; }
    public string Label { get; }
}
