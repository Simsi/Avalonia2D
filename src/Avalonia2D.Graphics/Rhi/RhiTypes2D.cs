using System.Collections.Immutable;

namespace Avalonia2D.Graphics.Rhi;

public enum RhiResourceKind2D : byte
{
    Invalid = 0,
    Buffer = 1,
    Texture = 2,
    Sampler = 3,
    ShaderModule = 4,
    RenderPipeline = 5,
    BindGroup = 6,
    RenderTarget = 7
}

[Flags]
public enum RhiBufferUsage2D : uint
{
    None = 0,
    Vertex = 1 << 0,
    Index = 1 << 1,
    Uniform = 1 << 2,
    CopySource = 1 << 3,
    CopyDestination = 1 << 4,
    Dynamic = 1 << 5,
    /// <summary>Buffer may be bound as a GPU transform-feedback destination.</summary>
    TransformFeedback = 1 << 6
}

[Flags]
public enum RhiTextureUsage2D : uint
{
    None = 0,
    Sampled = 1 << 0,
    RenderTarget = 1 << 1,
    CopySource = 1 << 2,
    CopyDestination = 1 << 3
}

/// <summary>
/// CPU/GPU residency contract for an RHI resource. Retained keeps authoritative CPU state for
/// exact reconstruction. Streaming keeps only bounded immutable uploads and is repopulated by its
/// owner after context loss. GpuMutable is authoritative on the GPU and must be explicitly reseeded
/// after context loss. GpuOnly has no CPU payload.
/// </summary>
public enum RhiResourceResidency2D : byte
{
    Automatic = 0,
    Retained = 1,
    Streaming = 2,
    GpuOnly = 3,
    GpuMutable = 4
}

public enum RhiTextureDimension2D : byte
{
    Texture2D = 1,
    Texture2DArray = 2
}

public enum RhiTextureFormat2D : byte
{
    Rgba8Unorm = 1,
    Rgba8UnormSrgb = 2,
    R8Unorm = 3,
    Depth24Stencil8 = 4,
    /// <summary>32-bit floating-point RGBA sampled texture. Intended for GPU data textures; not a portable render-target format.</summary>
    Rgba32Float = 5
}

public enum RhiColorSpace2D : byte
{
    Linear = 1,
    Srgb = 2
}

public enum RhiShaderStage2D : byte
{
    Vertex = 1,
    Fragment = 2
}

[Flags]
public enum RhiShaderStageMask2D : byte
{
    None = 0,
    Vertex = 1,
    Fragment = 2,
    AllGraphics = Vertex | Fragment
}

public enum RhiPrimitiveTopology2D : byte
{
    TriangleList = 1,
    TriangleStrip = 2,
    LineList = 3,
    LineStrip = 4,
    PointList = 5
}

public enum RhiIndexFormat2D : byte
{
    UInt16 = 1,
    UInt32 = 2
}

public enum RhiVertexStepMode2D : byte
{
    Vertex = 1,
    Instance = 2
}

public enum RhiVertexFormat2D : byte
{
    Float = 1,
    Float2 = 2,
    Float3 = 3,
    Float4 = 4,
    UByte4Normalized = 5,
    UInt = 6,
    UInt2 = 7,
    UInt4 = 8
}

public enum RhiCullMode2D : byte
{
    None = 0,
    Front = 1,
    Back = 2
}

public enum RhiFrontFace2D : byte
{
    CounterClockwise = 1,
    Clockwise = 2
}

public enum RhiCompareFunction2D : byte
{
    Never = 1,
    Less = 2,
    LessEqual = 3,
    Equal = 4,
    GreaterEqual = 5,
    Greater = 6,
    NotEqual = 7,
    Always = 8
}

public enum RhiStencilOperation2D : byte
{
    Keep = 1,
    Zero = 2,
    Replace = 3,
    IncrementClamp = 4,
    DecrementClamp = 5,
    Invert = 6,
    IncrementWrap = 7,
    DecrementWrap = 8
}

public enum RhiBlendFactor2D : byte
{
    Zero = 1,
    One = 2,
    SourceColor = 3,
    OneMinusSourceColor = 4,
    DestinationColor = 5,
    OneMinusDestinationColor = 6,
    SourceAlpha = 7,
    OneMinusSourceAlpha = 8,
    DestinationAlpha = 9,
    OneMinusDestinationAlpha = 10,
    ConstantColor = 11,
    OneMinusConstantColor = 12,
    ConstantAlpha = 13,
    OneMinusConstantAlpha = 14,
    SourceAlphaSaturated = 15
}

public enum RhiBlendOperation2D : byte
{
    Add = 1,
    Subtract = 2,
    ReverseSubtract = 3,
    Minimum = 4,
    Maximum = 5
}

[Flags]
public enum RhiColorWriteMask2D : byte
{
    None = 0,
    Red = 1,
    Green = 2,
    Blue = 4,
    Alpha = 8,
    All = Red | Green | Blue | Alpha
}

public enum RhiFilterMode2D : byte
{
    Nearest = 1,
    Linear = 2
}

public enum RhiMipmapFilterMode2D : byte
{
    Nearest = 1,
    Linear = 2
}

public enum RhiAddressMode2D : byte
{
    ClampToEdge = 1,
    Repeat = 2,
    MirrorRepeat = 3
}

public enum RhiLoadOperation2D : byte
{
    Load = 1,
    Clear = 2,
    Discard = 3
}

public enum RhiStoreOperation2D : byte
{
    Store = 1,
    Discard = 2
}

public enum RhiBindingKind2D : byte
{
    SampledTexture = 1,
    UniformBuffer = 2
}

[Flags]
public enum RhiFeature2D : ulong
{
    None = 0,
    Instancing = 1UL << 0,
    TextureArrays = 1UL << 1,
    SamplerObjects = 1UL << 2,
    RenderTargets = 1UL << 3,
    DepthStencil = 1UL << 4,
    DynamicBufferUpdates = 1UL << 5,
    TextureSubregionUpdates = 1UL << 6,
    GpuFences = 1UL << 7,
    GpuTimers = 1UL << 8,
    SrgbTextures = 1UL << 9,
    MultipleRenderPasses = 1UL << 10,
    FramebufferInvalidation = 1UL << 11,
    DepthRange = 1UL << 12,
    RenderGraph = 1UL << 13,
    /// <summary>GPU vertex-stream simulation through OpenGL/WebGL2 transform feedback.</summary>
    TransformFeedback = 1UL << 14,
    /// <summary>GPU-only multisampled render-target attachments and framebuffer resolves.</summary>
    MultisampleRenderTargets = 1UL << 15,
    /// <summary>GPU framebuffer-to-framebuffer color resolve/blit support.</summary>
    FramebufferResolve = 1UL << 16
}

public readonly record struct RhiResourceHandle2D(int Id, int Generation, RhiResourceKind2D Kind)
{
    public static RhiResourceHandle2D Invalid => default;
    public bool IsValid => Id > 0 && Generation > 0 && Kind != RhiResourceKind2D.Invalid;
    public override string ToString() => IsValid ? $"{Kind}:{Id}@{Generation}" : "Invalid";
}

public readonly record struct RhiViewport2D(float X, float Y, float Width, float Height, float MinimumDepth = 0f, float MaximumDepth = 1f)
{
    public void Validate()
    {
        if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Width) || !float.IsFinite(Height) ||
            !float.IsFinite(MinimumDepth) || !float.IsFinite(MaximumDepth) || Width < 0f || Height < 0f ||
            MinimumDepth < 0f || MaximumDepth > 1f || MinimumDepth > MaximumDepth)
            throw new ArgumentOutOfRangeException(nameof(RhiViewport2D), "Viewport values are invalid.");
    }
}

public readonly record struct RhiScissorRect2D(int X, int Y, int Width, int Height)
{
    public void Validate()
    {
        if (X < 0 || Y < 0 || Width < 0 || Height < 0)
            throw new ArgumentOutOfRangeException(nameof(RhiScissorRect2D), "Scissor values must be non-negative.");
    }
}

/// <summary>One source-to-destination range used by a bulk dynamic-buffer upload transaction.</summary>
public readonly record struct RhiBufferUploadRange2D(int SourceOffset, int DestinationOffset, int Length)
{
    public void Validate(int sourceLength, int destinationLength)
    {
        if (SourceOffset < 0 || DestinationOffset < 0 || Length <= 0 ||
            Length > sourceLength || SourceOffset > sourceLength - Length ||
            Length > destinationLength || DestinationOffset > destinationLength - Length)
            throw new ArgumentOutOfRangeException(nameof(RhiBufferUploadRange2D), "Bulk buffer upload range exceeds source or destination bounds.");
    }
}

public readonly record struct RhiBufferSlice2D(RhiResourceHandle2D Buffer, int Offset, int Size)
{
    public void Validate(RhiResourceKind2D expectedKind = RhiResourceKind2D.Buffer)
    {
        if (!Buffer.IsValid || Buffer.Kind != expectedKind) throw new ArgumentException("Invalid buffer handle.", nameof(Buffer));
        if (Offset < 0 || Size < 0) throw new ArgumentOutOfRangeException(nameof(Offset));
    }
}

public sealed record RhiDeviceLimits2D(
    int MaximumTextureSize,
    int MaximumTextureArrayLayers,
    int MaximumVertexAttributes,
    int MaximumVertexBuffers,
    int MaximumSampledTexturesPerStage,
    int MaximumUniformBufferBindings,
    int UniformBufferOffsetAlignment,
    int MaximumColorAttachments,
    int MaximumSampleCount = 1);

public sealed record RhiDeviceCapabilities2D(
    BackendKind2D Backend,
    string AdapterName,
    string ApiVersion,
    RhiFeature2D Features,
    RhiDeviceLimits2D Limits)
{
    public bool Supports(RhiFeature2D feature) => (Features & feature) == feature;

    public void Require(RhiFeature2D feature, string operation)
    {
        if (!Supports(feature))
            throw new NotSupportedException($"{Backend} does not support required RHI feature {feature} for {operation}.");
    }
}

internal static class RhiImmutable2D
{
    public static ImmutableArray<T> Copy<T>(IEnumerable<T>? source)
        => source is null ? ImmutableArray<T>.Empty : ImmutableArray.CreateRange(source);
}
