using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.OpenGL;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Backends.OpenGL;

internal sealed class OpenGlRhiDevice2D : IDisposable
{
    private const int GlArrayBuffer = 0x8892;
    private const int GlElementArrayBuffer = 0x8893;
    private const int GlUniformBuffer = 0x8A11;
    private const int GlTransformFeedbackBuffer = 0x8C8E;
    private const int GlInterleavedAttribs = 0x8C8C;
    private const int GlRasterizerDiscard = 0x8C89;
    private const int GlCopyReadBuffer = 0x8F36;
    private const int GlCopyWriteBuffer = 0x8F37;
    private const int GlStaticDraw = 0x88E4;
    private const int GlDynamicDraw = 0x88E8;
    private const int GlTexture2D = 0x0DE1;
    private const int GlTexture2DArray = 0x8C1A;
    private const int GlTexture0 = 0x84C0;
    private const int GlTextureMinFilter = 0x2801;
    private const int GlTextureMagFilter = 0x2800;
    private const int GlTextureWrapS = 0x2802;
    private const int GlTextureWrapT = 0x2803;
    private const int GlTextureWrapR = 0x8072;
    private const int GlTextureMaxLevel = 0x813D;
    private const int GlUnpackAlignment = 0x0CF5;
    private const int GlUnpackRowLength = 0x0CF2;
    private const int GlRgba = 0x1908;
    private const int GlRed = 0x1903;
    private const int GlDepthStencil = 0x84F9;
    private const int GlRgba8 = 0x8058;
    private const int GlRgba32f = 0x8814;
    private const int GlSrgb8Alpha8 = 0x8C43;
    private const int GlR8 = 0x8229;
    private const int GlDepth24Stencil8 = 0x88F0;
    private const int GlUnsignedByte = 0x1401;
    private const int GlUnsignedShort = 0x1403;
    private const int GlUnsignedInt = 0x1405;
    private const int GlUnsignedInt248 = 0x84FA;
    private const int GlFloat = 0x1406;
    private const int GlVertexShader = 0x8B31;
    private const int GlFragmentShader = 0x8B30;
    private const int GlFramebuffer = 0x8D40;
    private const int GlReadFramebuffer = 0x8CA8;
    private const int GlDrawFramebuffer = 0x8CA9;
    private const int GlRenderbuffer = 0x8D41;
    private const int GlFramebufferComplete = 0x8CD5;
    private const int GlColorAttachment0 = 0x8CE0;
    private const int GlDepthStencilAttachment = 0x821A;
    private const int GlDepthAttachment = 0x8D00;
    private const int GlStencilAttachment = 0x8D20;
    private const int GlColor = 0x1800;
    private const int GlDepth = 0x1801;
    private const int GlStencil = 0x1802;
    private const int GlColorBufferBit = 0x00004000;
    private const int GlDepthBufferBit = 0x00000100;
    private const int GlStencilBufferBit = 0x00000400;
    private const int GlBlend = 0x0BE2;
    private const int GlDepthTest = 0x0B71;
    private const int GlStencilTest = 0x0B90;
    private const int GlCullFace = 0x0B44;
    private const int GlScissorTest = 0x0C11;
    private const int GlFramebufferSrgb = 0x8DB9;
    private const int GlFront = 0x0404;
    private const int GlBack = 0x0405;
    private const int GlCw = 0x0900;
    private const int GlCcw = 0x0901;
    private const int GlPoints = 0x0000;
    private const int GlTriangles = 0x0004;
    private const int GlTriangleStrip = 0x0005;
    private const int GlLines = 0x0001;
    private const int GlLineStrip = 0x0003;
    private const int GlNever = 0x0200;
    private const int GlLess = 0x0201;
    private const int GlEqual = 0x0202;
    private const int GlLessEqual = 0x0203;
    private const int GlGreater = 0x0204;
    private const int GlNotEqual = 0x0205;
    private const int GlGreaterEqual = 0x0206;
    private const int GlAlways = 0x0207;
    private const int GlKeep = 0x1E00;
    private const int GlReplace = 0x1E01;
    private const int GlIncrement = 0x1E02;
    private const int GlDecrement = 0x1E03;
    private const int GlInvert = 0x150A;
    private const int GlIncrementWrap = 0x8507;
    private const int GlDecrementWrap = 0x8508;
    private const int GlZero = 0;
    private const int GlOne = 1;
    private const int GlSourceColor = 0x0300;
    private const int GlOneMinusSourceColor = 0x0301;
    private const int GlSourceAlpha = 0x0302;
    private const int GlOneMinusSourceAlpha = 0x0303;
    private const int GlDestinationAlpha = 0x0304;
    private const int GlOneMinusDestinationAlpha = 0x0305;
    private const int GlDestinationColor = 0x0306;
    private const int GlOneMinusDestinationColor = 0x0307;
    private const int GlSourceAlphaSaturate = 0x0308;
    private const int GlConstantColor = 0x8001;
    private const int GlOneMinusConstantColor = 0x8002;
    private const int GlConstantAlpha = 0x8003;
    private const int GlOneMinusConstantAlpha = 0x8004;
    private const int GlFuncAdd = 0x8006;
    private const int GlMin = 0x8007;
    private const int GlMax = 0x8008;
    private const int GlFuncSubtract = 0x800A;
    private const int GlFuncReverseSubtract = 0x800B;
    private const int GlNearest = 0x2600;
    private const int GlLinear = 0x2601;
    private const int GlNearestMipmapNearest = 0x2700;
    private const int GlLinearMipmapNearest = 0x2701;
    private const int GlNearestMipmapLinear = 0x2702;
    private const int GlLinearMipmapLinear = 0x2703;
    private const int GlRepeat = 0x2901;
    private const int GlClampToEdge = 0x812F;
    private const int GlMirroredRepeat = 0x8370;
    private const int GlRenderer = 0x1F01;
    private const int GlVersion = 0x1F02;
    private const int GlMaxTextureSize = 0x0D33;
    private const int GlMaxArrayTextureLayers = 0x88FF;
    private const int GlMaxVertexAttribs = 0x8869;
    private const int GlMaxCombinedTextureImageUnits = 0x8B4D;
    private const int GlMaxUniformBufferBindings = 0x8A2F;
    private const int GlUniformBufferOffsetAlignment = 0x8A34;
    private const int GlMaxColorAttachments = 0x8CDF;
    private const int GlMaxSamples = 0x8D57;
    private const int GlSyncGpuCommandsComplete = 0x9117;
    private const int GlTimeElapsed = 0x88BF;
    private const int GlQueryResultAvailable = 0x8867;
    private const int GlQueryResult = 0x8866;
    private const int GlGpuDisjointExt = 0x8FBB;
    private const int GlAlreadySignaled = 0x911A;
    private const int GlConditionSatisfied = 0x911C;
    private const int GlWaitFailed = 0x911D;
    private const uint GlInvalidIndex = uint.MaxValue;

    private readonly GlInterface _gl;
    private readonly OpenGlRhiNative2D _native;
    private readonly RhiRegistryDeltaBuffer2D _deltaBuffer = new(256);
    private readonly Dictionary<RhiResourceHandle2D, GlResource> _resources = new();
    private readonly Queue<(long Fence, IntPtr Sync)> _fences = new();
    private readonly Queue<int> _timerQueries = new();
    private readonly List<Action> _pendingDeletes = new();
    private readonly List<(long Fence, Action Delete)> _deferredDeletes = new();
    private readonly bool _isOpenGlEs;
    private long _registrySerial;
    private long _submittedFence;
    private long _completedFence;
    // Every fresh OpenGL device owns a fresh context namespace. The first submission must rebuild
    // the entire registry even when the previous device already ACKed and trimmed its journal.
    private bool _forceFullSnapshot = true;
    private bool _disposed;
    private bool _passActive;
    private int _passWidth;
    private int _passHeight;
    private bool _passIsDefaultFramebuffer;
    private bool _passHasDepthStencil;
    private RhiTextureFormat2D _passColorFormat = RhiTextureFormat2D.Rgba8Unorm;
    private bool? _framebufferSrgbEnabled;
    private RhiRenderPassDescriptor2D _passDescriptor;
    private PipelineResource? _pipeline;
    private PipelineResource? _boundPipeline;
    private bool _pipelineStateDirty = true;
    private RhiResourceHandle2D _boundBindGroup;
    private RhiViewport2D? _boundViewport;
    private RhiScissorRect2D? _boundScissor;
    private bool _scissorEnabled;
    private BufferResource? _indexBuffer;
    private int _indexOffset;
    private RhiIndexFormat2D _indexFormat;
    private uint _stencilReference;
    private ColorRgba2D? _boundBlendConstant;
    private BufferResource? _transformFeedbackBuffer;
    private bool _transformFeedbackActive;
    private double _lastGpuMilliseconds = -1d;
    private int _streamUploadBufferId;
    private int _streamUploadTexture2DId;
    private int _streamUploadTextureArrayId;
    private readonly int[] _resolveFramebuffers = new int[2];
    private static readonly int[] ColorAttachment = [GlColorAttachment0];
    private static readonly int[] DepthStencilAttachments = [GlDepthAttachment, GlStencilAttachment];
    private static readonly int[] ColorDepthStencilAttachments = [GlColorAttachment0, GlDepthAttachment, GlStencilAttachment];
    private static readonly int[] DefaultColorAttachment = [GlColor];
    private static readonly int[] DefaultDepthStencilAttachments = [GlDepth, GlStencil];
    private static readonly int[] DefaultColorDepthStencilAttachments = [GlColor, GlDepth, GlStencil];

    public OpenGlRhiDevice2D(GlInterface gl)
    {
        _gl = gl ?? throw new ArgumentNullException(nameof(gl));
        _native = new OpenGlRhiNative2D(gl);
        var version = _native.GetStringValue(GlVersion);
        _isOpenGlEs = version.Contains("OpenGL ES", StringComparison.OrdinalIgnoreCase);
        Capabilities = new RhiDeviceCapabilities2D(
            BackendKind2D.OpenGlDesktop,
            EmptyFallback(_native.GetStringValue(GlRenderer), "OpenGL adapter"),
            EmptyFallback(version, "OpenGL 3.3 / OpenGL ES 3.0"),
            RhiFeature2D.Instancing | RhiFeature2D.TextureArrays | RhiFeature2D.SamplerObjects |
            RhiFeature2D.RenderTargets | RhiFeature2D.DepthStencil | RhiFeature2D.DynamicBufferUpdates |
            RhiFeature2D.TextureSubregionUpdates | RhiFeature2D.GpuFences | RhiFeature2D.SrgbTextures |
            RhiFeature2D.MultipleRenderPasses | RhiFeature2D.DepthRange | RhiFeature2D.RenderGraph | RhiFeature2D.TransformFeedback |
            RhiFeature2D.MultisampleRenderTargets | RhiFeature2D.FramebufferResolve |
            (_native.SupportsFramebufferInvalidation ? RhiFeature2D.FramebufferInvalidation : RhiFeature2D.None) |
            (_native.SupportsTimerQueries ? RhiFeature2D.GpuTimers : RhiFeature2D.None),
            new RhiDeviceLimits2D(
                PositiveOr(_native.GetInteger(GlMaxTextureSize), 4096),
                PositiveOr(_native.GetInteger(GlMaxArrayTextureLayers), 256),
                PositiveOr(_native.GetInteger(GlMaxVertexAttribs), 16),
                8,
                PositiveOr(_native.GetInteger(GlMaxCombinedTextureImageUnits), 16),
                PositiveOr(_native.GetInteger(GlMaxUniformBufferBindings), 12),
                PositiveOr(_native.GetInteger(GlUniformBufferOffsetAlignment), 256),
                PositiveOr(_native.GetInteger(GlMaxColorAttachments), 4),
                PositiveOr(_native.GetInteger(GlMaxSamples), 1)));
        EngineLog2D.Information("RHI.OpenGL", $"Initialized {Capabilities.AdapterName}; API={Capabilities.ApiVersion}.");
    }

    public RhiDeviceCapabilities2D Capabilities { get; }

    public RhiBackendSubmissionResult2D Submit(
        RhiResourceRegistry2D registry,
        RhiCommandBuffer2D commandBuffer,
        int defaultFramebuffer,
        int pixelWidth,
        int pixelHeight,
        bool forceFullSnapshot = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(registry);
        if (pixelWidth <= 0 || pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth));

        PollFences();
        PollTimerQueries();

        var gpuTiming = EngineDiagnostics2D.GpuTimingEnabled;
        if (!gpuTiming) _lastGpuMilliseconds = -1d;
        var timerQuery = gpuTiming ? _native.BeginTimeElapsedQuery(GlTimeElapsed) : 0;

        long uploadedBytes;
        int resourceChangeCount;
        double registryDeltaMilliseconds;
        double backendPrepareMilliseconds;
        double backendExecuteMilliseconds;
        long submittedSerial;

        try
        {
            var phaseStart = Stopwatch.GetTimestamp();
            var delta = registry.CaptureSubmissionDelta(
                _registrySerial,
                forceFullSnapshot || _forceFullSnapshot,
                _deltaBuffer,
                commandBuffer.ReferencedResources);
            registryDeltaMilliseconds = ElapsedMilliseconds(phaseStart);
            resourceChangeCount = delta.ChangeCount;

            phaseStart = Stopwatch.GetTimestamp();
            uploadedBytes = ApplyDelta(delta);
            backendPrepareMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            Execute(commandBuffer, defaultFramebuffer, pixelWidth, pixelHeight);
            backendExecuteMilliseconds = ElapsedMilliseconds(phaseStart);

            submittedSerial = delta.EndSerial;
            registry.AcknowledgeSubmission(submittedSerial);
            _registrySerial = submittedSerial;
            _forceFullSnapshot = false;
        }
        finally
        {
            // The GL calls above consume upload bytes synchronously. The registry journal remains the
            // retry/source-of-truth owner until ACK, so backend scratch never needs to pin staging
            // pages across frames. Releasing here lets the next RecordFrame reuse a large upload page.
            _deltaBuffer.Release();
            if (timerQuery != 0)
            {
                _native.EndTimeElapsedQuery(GlTimeElapsed);
                _timerQueries.Enqueue(timerQuery);
            }
        }

        InsertRetirementFenceIfNeeded();
        PollFences();
        PollTimerQueries();

        var statistics = new RhiSubmissionStatistics2D(
            commandBuffer.CommandCount,
            commandBuffer.RenderPassCount,
            commandBuffer.DrawCallCount,
            resourceChangeCount,
            uploadedBytes,
            new RhiSubmissionFence2D(_submittedFence),
            new RhiSubmissionFence2D(_completedFence),
            registryDeltaMilliseconds,
            backendPrepareMilliseconds,
            backendExecuteMilliseconds,
            _lastGpuMilliseconds,
            PipelineBindCount: commandBuffer.PipelineBindCount,
            BindGroupBindCount: commandBuffer.BindGroupBindCount);
        return new RhiBackendSubmissionResult2D(statistics, _registrySerial);
    }

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    public void Abandon()
    {
        if (_disposed) return;
        _disposed = true;
        _fences.Clear();
        _timerQueries.Clear();
        _pendingDeletes.Clear();
        _deferredDeletes.Clear();
        _resources.Clear();
        _resolveFramebuffers[0] = _resolveFramebuffers[1] = 0;
        _deltaBuffer.Release();
        EngineLog2D.Warning("RHI.OpenGL", "GPU resource handles abandoned after context loss; no calls were issued against the lost context.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        while (_fences.TryDequeue(out var fence)) _native.DeleteSync(fence.Sync);
        while (_timerQueries.TryDequeue(out var query)) _native.DeleteQuery(query);
        foreach (var delete in _pendingDeletes) delete();
        _pendingDeletes.Clear();
        foreach (var item in _deferredDeletes) item.Delete();
        _deferredDeletes.Clear();
        foreach (var resource in _resources.Values.OrderByDescending(static resource => resource.DestructionOrder)) resource.Delete(_gl, _native);
        _resources.Clear();
        if (_resolveFramebuffers[0] != 0 || _resolveFramebuffers[1] != 0)
        {
            _native.DeleteFramebuffers(2, _resolveFramebuffers);
            _resolveFramebuffers[0] = _resolveFramebuffers[1] = 0;
        }
        _deltaBuffer.Release();
        EngineLog2D.Information("RHI.OpenGL", "RHI device disposed and all GPU resources released.");
    }

    private long ApplyDelta(RhiRegistryDelta2D delta)
    {
        if (delta.IsFullSnapshot)
        {
            foreach (var resource in _resources.Values.OrderByDescending(static resource => resource.DestructionOrder))
                _pendingDeletes.Add(() => resource.Delete(_gl, _native));
            _resources.Clear();
            _registrySerial = 0;
        }

        _streamUploadBufferId = 0;
        _streamUploadTexture2DId = 0;
        _streamUploadTextureArrayId = 0;
        long uploaded = 0;
        try
        {
            var changes = delta.Changes;
            for (var changeIndex = 0; changeIndex < changes.Count; changeIndex++)
            {
                ref readonly var change = ref changes[changeIndex];
                switch (change.Kind)
                {
                    case RhiRegistryChangeKind2D.Create:
                        uploaded += CreateResource(change.Handle, change.CreatePayload);
                        break;
                    case RhiRegistryChangeKind2D.UpdateBuffer:
                        uploaded += UpdateBuffer(change.Handle, change.BufferUpdate);
                        break;
                    case RhiRegistryChangeKind2D.UpdateTexture:
                        uploaded += UpdateTexture(change.Handle, change.TextureUpdate);
                        break;
                    case RhiRegistryChangeKind2D.Destroy:
                        DestroyResource(change.Handle);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(change.Kind));
                }
            }
            return uploaded;
        }
        finally
        {
            ResetStreamUploadBindings();
        }
    }

    private long CreateResource(RhiResourceHandle2D handle, RhiResourceCreate2D create)
    {
        if (_resources.ContainsKey(handle)) throw new InvalidOperationException($"GPU resource {handle} already exists.");
        GlResource resource = handle.Kind switch
        {
            RhiResourceKind2D.Buffer => CreateBuffer((RhiBufferDescriptor2D)create.Descriptor, create.Data),
            RhiResourceKind2D.Texture => CreateTexture((RhiTextureDescriptor2D)create.Descriptor, create.Data),
            RhiResourceKind2D.Sampler => CreateSampler((RhiSamplerDescriptor2D)create.Descriptor),
            RhiResourceKind2D.ShaderModule => CreateShader((RhiShaderModuleDescriptor2D)create.Descriptor),
            RhiResourceKind2D.RenderPipeline => CreatePipeline((RhiRenderPipelineDescriptor2D)create.Descriptor),
            RhiResourceKind2D.BindGroup => new BindGroupResource((RhiBindGroupDescriptor2D)create.Descriptor),
            RhiResourceKind2D.RenderTarget => CreateRenderTarget((RhiRenderTargetDescriptor2D)create.Descriptor),
            _ => throw new NotSupportedException($"Unsupported RHI resource kind {handle.Kind}.")
        };
        _resources.Add(handle, resource);
        return create.Length;
    }

    private unsafe BufferResource CreateBuffer(RhiBufferDescriptor2D descriptor, ReadOnlySpan<byte> data)
    {
        var id = _gl.GenBuffer();
        if (id == 0) throw new InvalidOperationException($"OpenGL returned buffer handle 0 for '{descriptor.Label}'.");
        _gl.BindBuffer(GlArrayBuffer, id);
        _streamUploadBufferId = id;
        var usage = (descriptor.Usage & RhiBufferUsage2D.Dynamic) != 0 ? GlDynamicDraw : GlStaticDraw;
        fixed (byte* pointer = data)
        {
            if (data.Length == descriptor.SizeInBytes)
            {
                _gl.BufferData(GlArrayBuffer, new IntPtr(descriptor.SizeInBytes), (IntPtr)pointer, usage);
            }
            else
            {
                _gl.BufferData(GlArrayBuffer, new IntPtr(descriptor.SizeInBytes), IntPtr.Zero, usage);
                if (data.Length != 0)
                    _native.BufferSubData(GlArrayBuffer, IntPtr.Zero, new IntPtr(data.Length), (IntPtr)pointer);
            }
        }
        return new BufferResource(id, descriptor);
    }

    private unsafe TextureResource CreateTexture(RhiTextureDescriptor2D descriptor, ReadOnlySpan<byte> data)
    {
        ValidateTextureLimits(descriptor);
        if (descriptor.SampleCount > 1)
        {
            if (descriptor.SampleCount > Capabilities.Limits.MaximumSampleCount)
                throw new NotSupportedException($"OpenGL supports at most {Capabilities.Limits.MaximumSampleCount} samples; '{descriptor.Label}' requests {descriptor.SampleCount}. No software fallback is permitted.");
            if (!data.IsEmpty)
                throw new InvalidOperationException("Multisampled attachments cannot receive CPU initial data.");
            var ids = new int[1];
            _native.GenRenderbuffers(1, ids);
            if (ids[0] == 0) throw new InvalidOperationException($"OpenGL returned renderbuffer handle 0 for multisampled attachment '{descriptor.Label}'.");
            var multisampleFormat = GetTextureFormat(descriptor.Format);
            _native.BindRenderbuffer(GlRenderbuffer, ids[0]);
            try
            {
                _native.RenderbufferStorageMultisample(GlRenderbuffer, descriptor.SampleCount, multisampleFormat.InternalFormat, descriptor.Width, descriptor.Height);
            }
            finally { _native.BindRenderbuffer(GlRenderbuffer, 0); }
            return new TextureResource(ids[0], descriptor, true);
        }
        var id = _gl.GenTexture();
        if (id == 0) throw new InvalidOperationException($"OpenGL returned texture handle 0 for '{descriptor.Label}'.");
        var target = ToTextureTarget(descriptor.Dimension);
        var format = GetTextureFormat(descriptor.Format);
        BindStreamTexture(target, id);
        _native.PixelStorei(GlUnpackAlignment, 1);
        _native.PixelStorei(GlUnpackRowLength, 0);
        var defaultNearest = descriptor.Format == RhiTextureFormat2D.Rgba32Float;
        _gl.TexParameteri(target, GlTextureMinFilter, defaultNearest ? GlNearest : descriptor.MipLevels > 1 ? GlLinearMipmapLinear : GlLinear);
        _gl.TexParameteri(target, GlTextureMagFilter, defaultNearest ? GlNearest : GlLinear);
        _gl.TexParameteri(target, GlTextureWrapS, GlClampToEdge);
        _gl.TexParameteri(target, GlTextureWrapT, GlClampToEdge);
        if (descriptor.Dimension == RhiTextureDimension2D.Texture2DArray) _gl.TexParameteri(target, GlTextureWrapR, GlClampToEdge);
        _gl.TexParameteri(target, GlTextureMaxLevel, descriptor.MipLevels - 1);
        fixed (byte* basePointer = data)
        {
            for (var mip = 0; mip < descriptor.MipLevels; mip++)
            {
                var offset = descriptor.GetSubresourceOffset(0, mip);
                var pointer = data.Length == 0 || descriptor.Format == RhiTextureFormat2D.Depth24Stencil8
                    ? IntPtr.Zero
                    : (IntPtr)(basePointer + offset);
                var width = descriptor.GetMipWidth(mip);
                var height = descriptor.GetMipHeight(mip);
                if (descriptor.Dimension == RhiTextureDimension2D.Texture2D)
                    _gl.TexImage2D(target, mip, format.InternalFormat, width, height, 0, format.Format, format.Type, pointer);
                else
                    _native.TexImage3D(target, mip, format.InternalFormat, width, height, descriptor.ArrayLayers, 0, format.Format, format.Type, pointer);
            }
        }
        return new TextureResource(id, descriptor, false);
    }

    private SamplerResource CreateSampler(RhiSamplerDescriptor2D descriptor)
    {
        if (descriptor.MaximumAnisotropy > 1f)
            throw new NotSupportedException("Anisotropic sampling is not part of the Stage 2 portable RHI capability contract.");
        var ids = new int[1];
        _native.GenSamplers(1, ids);
        if (ids[0] == 0) throw new InvalidOperationException($"OpenGL returned sampler handle 0 for '{descriptor.Label}'.");
        var id = ids[0];
        _native.SamplerParameteri(id, GlTextureMinFilter, ToMinFilter(descriptor));
        _native.SamplerParameteri(id, GlTextureMagFilter, descriptor.MagFilter == RhiFilterMode2D.Nearest ? GlNearest : GlLinear);
        _native.SamplerParameteri(id, GlTextureWrapS, ToAddressMode(descriptor.AddressU));
        _native.SamplerParameteri(id, GlTextureWrapT, ToAddressMode(descriptor.AddressV));
        _native.SamplerParameteri(id, GlTextureWrapR, ToAddressMode(descriptor.AddressW));
        return new SamplerResource(id, descriptor);
    }

    private ShaderResource CreateShader(RhiShaderModuleDescriptor2D descriptor)
    {
        var type = descriptor.Stage == RhiShaderStage2D.Vertex ? GlVertexShader : GlFragmentShader;
        var id = _gl.CreateShader(type);
        var source = TransformShaderSource(descriptor.GlslEs300Source);
        var error = _gl.CompileShaderAndGetError(id, source);
        if (!string.IsNullOrWhiteSpace(error))
        {
            _gl.DeleteShader(id);
            throw new InvalidOperationException($"OpenGL {descriptor.Stage} shader '{descriptor.Label}' compilation failed: {error}");
        }
        return new ShaderResource(id, descriptor);
    }

    private PipelineResource CreatePipeline(RhiRenderPipelineDescriptor2D descriptor)
    {
        foreach (var layout in descriptor.VertexBuffers)
        {
            if (layout.Slot >= Capabilities.Limits.MaximumVertexBuffers)
                throw new InvalidOperationException($"Vertex-buffer slot {layout.Slot} exceeds device limit {Capabilities.Limits.MaximumVertexBuffers}.");
            foreach (var attribute in layout.Attributes)
                if (attribute.ShaderLocation >= Capabilities.Limits.MaximumVertexAttributes)
                    throw new InvalidOperationException($"Vertex attribute location {attribute.ShaderLocation} exceeds device limit {Capabilities.Limits.MaximumVertexAttributes}.");
        }
        foreach (var binding in descriptor.Bindings)
        {
            var limit = binding.Kind == RhiBindingKind2D.SampledTexture
                ? Capabilities.Limits.MaximumSampledTexturesPerStage
                : Capabilities.Limits.MaximumUniformBufferBindings;
            if (binding.Binding >= limit)
                throw new InvalidOperationException($"Pipeline binding {binding.Binding} ({binding.Kind}) exceeds device limit {limit}.");
        }

        var vertex = Get<ShaderResource>(descriptor.VertexShader);
        var fragment = Get<ShaderResource>(descriptor.FragmentShader);
        if (vertex.Descriptor.Stage != RhiShaderStage2D.Vertex || fragment.Descriptor.Stage != RhiShaderStage2D.Fragment)
            throw new InvalidOperationException("Render pipeline shader stages are invalid.");
        var program = _gl.CreateProgram();
        _gl.AttachShader(program, vertex.Id);
        _gl.AttachShader(program, fragment.Id);
        foreach (var attribute in descriptor.VertexBuffers.SelectMany(static layout => layout.Attributes))
            _gl.BindAttribLocationString(program, attribute.ShaderLocation, attribute.Name);
        if (descriptor.UsesTransformFeedback)
            _native.ConfigureTransformFeedbackVaryings(program, descriptor.TransformFeedbackVaryings, GlInterleavedAttribs);
        var linkError = _gl.LinkProgramAndGetError(program);
        if (!string.IsNullOrWhiteSpace(linkError))
        {
            _gl.DeleteProgram(program);
            throw new InvalidOperationException($"OpenGL pipeline '{descriptor.Label}' link failed: {linkError}");
        }
        var vaos = new int[1];
        _native.GenVertexArrays(1, vaos);
        if (vaos[0] == 0)
        {
            _gl.DeleteProgram(program);
            throw new InvalidOperationException($"OpenGL failed to allocate a vertex array for pipeline '{descriptor.Label}'.");
        }
        _native.BindVertexArray(vaos[0]);
        foreach (var layout in descriptor.VertexBuffers)
        {
            foreach (var attribute in layout.Attributes)
            {
                _gl.EnableVertexAttribArray(attribute.ShaderLocation);
                _native.VertexAttribDivisor(attribute.ShaderLocation, layout.StepMode == RhiVertexStepMode2D.Instance ? 1 : 0);
            }
        }
        _native.BindVertexArray(0);

        var bindings = new Dictionary<int, PipelineBinding>();
        _gl.UseProgram(program);
        foreach (var binding in descriptor.Bindings)
        {
            if (binding.Kind == RhiBindingKind2D.SampledTexture)
            {
                var location = _gl.GetUniformLocationString(program, binding.Name);
                if (location < 0) throw new InvalidOperationException($"Pipeline binding '{binding.Name}' was not found in linked shader '{descriptor.Label}'.");
                _native.Uniform1i(location, binding.Binding);
                bindings.Add(binding.Binding, new PipelineBinding(binding.Kind, location, 0));
            }
            else
            {
                var blockIndex = _native.GetUniformBlockIndex(program, binding.Name);
                if (blockIndex == GlInvalidIndex) throw new InvalidOperationException($"Uniform block '{binding.Name}' was not found in pipeline '{descriptor.Label}'.");
                _native.UniformBlockBinding(program, blockIndex, (uint)binding.Binding);
                bindings.Add(binding.Binding, new PipelineBinding(binding.Kind, -1, blockIndex));
            }
        }
        _gl.UseProgram(0);
        return new PipelineResource(program, vaos[0], descriptor, bindings);
    }

    private BindGroupResource GetBindGroup(RhiResourceHandle2D handle) => Get<BindGroupResource>(handle);

    private RenderTargetResource CreateRenderTarget(RhiRenderTargetDescriptor2D descriptor)
    {
        var color = Get<TextureResource>(descriptor.ColorTexture);
        TextureResource? depth = descriptor.DepthStencilTexture.IsValid ? Get<TextureResource>(descriptor.DepthStencilTexture) : null;
        var ids = new int[1];
        _native.GenFramebuffers(1, ids);
        if (ids[0] == 0) throw new InvalidOperationException($"OpenGL failed to allocate framebuffer '{descriptor.Label}'.");
        var framebuffer = ids[0];
        _gl.BindFramebuffer(GlFramebuffer, framebuffer);
        AttachTexture(color, descriptor.ColorLayer, GlColorAttachment0);
        if (depth is not null) AttachTexture(depth, descriptor.DepthStencilLayer, GlDepthStencilAttachment);
        var status = _native.CheckFramebufferStatus(GlFramebuffer);
        _gl.BindFramebuffer(GlFramebuffer, 0);
        if (status != GlFramebufferComplete)
        {
            _native.DeleteFramebuffers(1, [framebuffer]);
            throw new InvalidOperationException($"Framebuffer '{descriptor.Label}' is incomplete (0x{status:X}).");
        }
        return new RenderTargetResource(framebuffer, descriptor, color.Descriptor.Width, color.Descriptor.Height);
    }

    private unsafe long UpdateBuffer(RhiResourceHandle2D handle, RhiBufferUpdate2D update)
    {
        var buffer = Get<BufferResource>(handle);
        if (update.Offset < 0 || update.Length < 0 || update.Length > buffer.Descriptor.SizeInBytes ||
            update.Offset > buffer.Descriptor.SizeInBytes - update.Length ||
            update.SourceOffset < 0 || update.Length > update.Source.Length || update.SourceOffset > update.Source.Length - update.Length)
            throw new InvalidOperationException($"Buffer update for {handle} exceeds its allocation.");
        BindStreamBuffer(buffer.Id);
        fixed (byte* source = update.Source)
            _native.BufferSubData(GlArrayBuffer, new IntPtr(update.Offset), new IntPtr(update.Length), (IntPtr)(source + update.SourceOffset));
        return update.Length;
    }

    private unsafe long UpdateTexture(RhiResourceHandle2D handle, RhiTextureUpdate2D update)
    {
        var texture = Get<TextureResource>(handle);
        var descriptor = texture.Descriptor;
        var target = ToTextureTarget(descriptor.Dimension);
        var format = GetTextureFormat(descriptor.Format);
        var expectedTightPitch = checked(update.Width * descriptor.BytesPerPixel);
        var requiredEnd = checked(update.SourceOffset + (update.Height - 1) * update.SourceRowPitch + update.TightRowPitch);
        if (update.TightRowPitch != expectedTightPitch || update.SourceRowPitch < update.TightRowPitch ||
            update.SourceOffset < 0 || requiredEnd > update.Source.Length)
            throw new InvalidOperationException($"Texture update for {handle} has invalid retained-mirror stride or bounds.");

        BindStreamTexture(target, texture.Id);
        _native.PixelStorei(GlUnpackAlignment, 1);
        _native.PixelStorei(GlUnpackRowLength,
            update.SourceRowPitch == update.TightRowPitch ? 0 : update.SourceRowPitch / descriptor.BytesPerPixel);
        try
        {
            fixed (byte* source = update.Source)
            {
                var pointer = (IntPtr)(source + update.SourceOffset);
                if (descriptor.Dimension == RhiTextureDimension2D.Texture2D)
                    _native.TexSubImage2D(target, update.MipLevel, update.X, update.Y, update.Width, update.Height, format.Format, format.Type, pointer);
                else
                    _native.TexSubImage3D(target, update.MipLevel, update.X, update.Y, update.Layer, update.Width, update.Height, 1, format.Format, format.Type, pointer);
            }
        }
        finally
        {
            if (update.SourceRowPitch != update.TightRowPitch) _native.PixelStorei(GlUnpackRowLength, 0);
        }
        return update.DataLength;
    }

    private void BindStreamBuffer(int id)
    {
        if (_streamUploadBufferId == id) return;
        _gl.BindBuffer(GlArrayBuffer, id);
        _streamUploadBufferId = id;
    }

    private void BindStreamTexture(int target, int id)
    {
        if (target == GlTexture2D)
        {
            if (_streamUploadTexture2DId == id) return;
            _gl.BindTexture(target, id);
            _streamUploadTexture2DId = id;
            return;
        }
        if (_streamUploadTextureArrayId == id) return;
        _gl.BindTexture(target, id);
        _streamUploadTextureArrayId = id;
    }

    private void ResetStreamUploadBindings()
    {
        if (_streamUploadBufferId != 0)
        {
            _gl.BindBuffer(GlArrayBuffer, 0);
            _streamUploadBufferId = 0;
        }
        if (_streamUploadTexture2DId != 0)
        {
            _gl.BindTexture(GlTexture2D, 0);
            _streamUploadTexture2DId = 0;
        }
        if (_streamUploadTextureArrayId != 0)
        {
            _gl.BindTexture(GlTexture2DArray, 0);
            _streamUploadTextureArrayId = 0;
        }
    }

    private void DestroyResource(RhiResourceHandle2D handle)
    {
        if (!_resources.Remove(handle, out var resource)) return;
        _pendingDeletes.Add(() => resource.Delete(_gl, _native));
    }

    private void InsertRetirementFenceIfNeeded()
    {
        if (_pendingDeletes.Count == 0) return;

        var fenceValue = checked(++_submittedFence);
        var sync = _native.FenceSync(GlSyncGpuCommandsComplete, 0);
        if (sync == IntPtr.Zero)
            throw new InvalidOperationException("OpenGL failed to create a GPU retirement fence.");

        _fences.Enqueue((fenceValue, sync));
        foreach (var delete in _pendingDeletes)
            _deferredDeletes.Add((fenceValue, delete));
        _pendingDeletes.Clear();

        // A flush is only required when a retirement fence must make progress. Ordinary frames do
        // not create a sync object and do not force a driver flush.
        _native.Flush();
    }

    private void Execute(RhiCommandBuffer2D commandBuffer, int defaultFramebuffer, int pixelWidth, int pixelHeight)
    {
        _passActive = false;
        _pipeline = null;
        _boundPipeline = null; // Avalonia owns the surrounding GL context; never trust cross-submission bindings.
        _boundBindGroup = default;
        _boundBlendConstant = null;
        _framebufferSrgbEnabled = null;
        _indexBuffer = null;
        _transformFeedbackBuffer = null;
        _transformFeedbackActive = false;
        try
        {
            foreach (var command in commandBuffer.Commands)
            {
                switch (command.Kind)
            {
                case RhiCommandKind2D.BeginRenderPass:
                    BeginRenderPass(command.RenderPass, defaultFramebuffer, pixelWidth, pixelHeight);
                    break;
                case RhiCommandKind2D.EndRenderPass:
                    EndRenderPass();
                    break;
                case RhiCommandKind2D.SetPipeline:
                    SetPipeline(command.Handle0);
                    break;
                case RhiCommandKind2D.SetViewport:
                    SetViewport(command.Viewport);
                    break;
                case RhiCommandKind2D.SetScissorRect:
                    SetScissor(command.Scissor);
                    break;
                case RhiCommandKind2D.DisableScissor:
                    if (_scissorEnabled)
                    {
                        _native.Disable(GlScissorTest);
                        _scissorEnabled = false;
                        _boundScissor = null;
                    }
                    break;
                case RhiCommandKind2D.SetBlendConstant:
                    SetBlendConstant(command.Color);
                    break;
                case RhiCommandKind2D.SetStencilReference:
                    _stencilReference = command.U0;
                    if (_pipeline?.Descriptor.DepthStencil.StencilEnabled == true) ApplyStencil(_pipeline.Descriptor.DepthStencil);
                    break;
                case RhiCommandKind2D.SetVertexBuffer:
                    SetVertexBuffer(new RhiSetVertexBufferCommand2D(command.I0, command.Slice));
                    break;
                case RhiCommandKind2D.SetIndexBuffer:
                    SetIndexBuffer(new RhiSetIndexBufferCommand2D(command.Slice, command.IndexFormat));
                    break;
                case RhiCommandKind2D.SetBindGroup:
                    SetBindGroup(command.Handle0);
                    break;
                case RhiCommandKind2D.Draw:
                    Draw(new RhiDrawCommand2D(command.I0, command.I1, command.I2, command.I3));
                    break;
                case RhiCommandKind2D.DrawIndexed:
                    DrawIndexed(new RhiDrawIndexedCommand2D(command.I0, command.I1, command.I2, command.I3, command.I4));
                    break;
                case RhiCommandKind2D.CopyBuffer:
                    CopyBuffer(new RhiCopyBufferCommand2D(command.Handle0, command.I0, command.Handle1, command.I1, command.I2));
                    break;
                case RhiCommandKind2D.GenerateMipmaps:
                    GenerateMipmaps(command.Handle0);
                    break;
                case RhiCommandKind2D.ResolveTexture:
                    ResolveTexture(command.Handle0, command.Handle1);
                    break;
                case RhiCommandKind2D.SetTransformFeedbackBuffer:
                    SetTransformFeedbackBuffer(command.Slice);
                    break;
                case RhiCommandKind2D.BeginTransformFeedback:
                    BeginTransformFeedback();
                    break;
                case RhiCommandKind2D.EndTransformFeedback:
                    EndTransformFeedback();
                    break;
                default:
                    throw new NotSupportedException($"Unsupported OpenGL RHI command {command.Kind}.");
                }
            }
            if (_transformFeedbackActive) throw new InvalidOperationException("RHI command buffer ended with active transform feedback.");
            if (_passActive) throw new InvalidOperationException("RHI command buffer ended with an active render pass.");
        }
        catch
        {
            if (_transformFeedbackActive)
            {
                try { _native.EndTransformFeedback(); } catch { }
                try { _native.Disable(GlRasterizerDiscard); } catch { }
                _transformFeedbackActive = false;
            }
            throw;
        }
    }

    private void ResolveTexture(RhiResourceHandle2D sourceHandle, RhiResourceHandle2D destinationHandle)
    {
        if (_passActive) throw new InvalidOperationException("Cannot resolve a texture while a render pass is active.");
        var source = Get<TextureResource>(sourceHandle);
        var destination = Get<TextureResource>(destinationHandle);
        if (!source.IsRenderbuffer || source.Descriptor.SampleCount <= 1 || destination.IsRenderbuffer || destination.Descriptor.SampleCount != 1)
            throw new InvalidOperationException("Resolve requires a multisampled renderbuffer source and a single-sample texture destination.");
        EnsureResolveFramebuffers();
        try
        {
            _gl.BindFramebuffer(GlReadFramebuffer, _resolveFramebuffers[0]);
            _native.FramebufferRenderbuffer(GlReadFramebuffer, GlColorAttachment0, GlRenderbuffer, source.Id);
            if (_native.CheckFramebufferStatus(GlReadFramebuffer) != GlFramebufferComplete)
                throw new InvalidOperationException("Multisample resolve source framebuffer is incomplete.");
            _gl.BindFramebuffer(GlDrawFramebuffer, _resolveFramebuffers[1]);
            _native.FramebufferTexture2D(GlDrawFramebuffer, GlColorAttachment0, GlTexture2D, destination.Id, 0);
            if (_native.CheckFramebufferStatus(GlDrawFramebuffer) != GlFramebufferComplete)
                throw new InvalidOperationException("Multisample resolve destination framebuffer is incomplete.");
            _native.BlitFramebuffer(0, 0, source.Descriptor.Width, source.Descriptor.Height, 0, 0, destination.Descriptor.Width, destination.Descriptor.Height, GlColorBufferBit, GlNearest);
        }
        finally
        {
            _gl.BindFramebuffer(GlReadFramebuffer, 0);
            _gl.BindFramebuffer(GlDrawFramebuffer, 0);
            _boundPipeline = null;
            _boundBindGroup = default;
        }
    }

    private void EnsureResolveFramebuffers()
    {
        if (_resolveFramebuffers[0] != 0 && _resolveFramebuffers[1] != 0) return;
        _native.GenFramebuffers(2, _resolveFramebuffers);
        if (_resolveFramebuffers[0] != 0 && _resolveFramebuffers[1] != 0) return;
        if (_resolveFramebuffers[0] != 0 || _resolveFramebuffers[1] != 0) _native.DeleteFramebuffers(2, _resolveFramebuffers);
        _resolveFramebuffers[0] = _resolveFramebuffers[1] = 0;
        throw new InvalidOperationException("OpenGL failed to allocate persistent resolve framebuffers.");
    }

    private void BeginRenderPass(RhiRenderPassDescriptor2D descriptor, int defaultFramebuffer, int pixelWidth, int pixelHeight)
    {
        if (_passActive) throw new InvalidOperationException("Nested render pass execution is invalid.");
        _passDescriptor = descriptor;
        _passIsDefaultFramebuffer = !descriptor.RenderTarget.IsValid;
        _passHasDepthStencil = false;
        if (descriptor.RenderTarget.IsValid)
        {
            var target = Get<RenderTargetResource>(descriptor.RenderTarget);
            _gl.BindFramebuffer(GlFramebuffer, target.Id);
            _passWidth = target.Width;
            _passHeight = target.Height;
            _passHasDepthStencil = target.Descriptor.DepthStencilTexture.IsValid;
            _passColorFormat = Get<TextureResource>(target.Descriptor.ColorTexture).Descriptor.Format;
        }
        else
        {
            _gl.BindFramebuffer(GlFramebuffer, defaultFramebuffer);
            _passWidth = pixelWidth;
            _passHeight = pixelHeight;
            _passColorFormat = RhiTextureFormat2D.Rgba8Unorm;
        }
        ApplyFramebufferColorSpace();
        _passActive = true;
        _pipeline = null;
        _indexBuffer = null;
        // Texture/sampler/UBO bindings are framebuffer-independent. Keep the backend bind-group
        // cache across passes when the same pipeline remains bound; SetPipeline invalidates it.
        _boundViewport = null;
        _boundScissor = null;
        _scissorEnabled = false;
        _pipelineStateDirty = true;
        _stencilReference = 0;
        _transformFeedbackBuffer = null;
        _transformFeedbackActive = false;
        SetBlendConstant(ColorRgba2D.Transparent);
        _native.Disable(GlScissorTest);
        _native.ColorMask(1, 1, 1, 1);
        _native.DepthMask(1);
        _native.StencilMaskSeparate(GlFront, uint.MaxValue);
        _native.StencilMaskSeparate(GlBack, uint.MaxValue);
        _gl.Viewport(0, 0, _passWidth, _passHeight);
        _native.SetDepthRange(0f, 1f);
        InvalidateLoadAttachments(descriptor);

        var clearMask = 0;
        if (descriptor.ColorLoadOperation == RhiLoadOperation2D.Clear)
        {
            var color = descriptor.ClearColor;
            _gl.ClearColor(color.R, color.G, color.B, color.A);
            clearMask |= GlColorBufferBit;
        }
        if (descriptor.DepthStencilLoadOperation == RhiLoadOperation2D.Clear)
        {
            _native.SetClearDepth(descriptor.ClearDepth);
            _native.ClearStencil(unchecked((int)descriptor.ClearStencil));
            clearMask |= GlDepthBufferBit | GlStencilBufferBit;
        }
        if (clearMask != 0) _gl.Clear(clearMask);
    }

    private void EndRenderPass()
    {
        RequirePass();
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform feedback must end before the render pass.");
        InvalidateStoreAttachments(_passDescriptor);
        _pipeline = null;
        _indexBuffer = null;
        _passActive = false;
    }


    private void ApplyFramebufferColorSpace()
    {
        // OpenGL ES/WebGL2 performs sRGB attachment conversion from the attachment encoding itself.
        // Desktop OpenGL requires GL_FRAMEBUFFER_SRGB for linear-space blending/encoding.
        if (_isOpenGlEs) return;
        var enabled = _passColorFormat == RhiTextureFormat2D.Rgba8UnormSrgb;
        if (_framebufferSrgbEnabled is { } current && enabled == current) return;
        if (enabled) _native.Enable(GlFramebufferSrgb);
        else _native.Disable(GlFramebufferSrgb);
        _framebufferSrgbEnabled = enabled;
    }

    private void InvalidateLoadAttachments(in RhiRenderPassDescriptor2D descriptor)
    {
        if (!_native.SupportsFramebufferInvalidation) return;
        InvalidateAttachments(
            descriptor.ColorLoadOperation == RhiLoadOperation2D.Discard,
            _passHasDepthStencil && descriptor.DepthStencilLoadOperation == RhiLoadOperation2D.Discard);
    }

    private void InvalidateStoreAttachments(in RhiRenderPassDescriptor2D descriptor)
    {
        if (!_native.SupportsFramebufferInvalidation) return;
        InvalidateAttachments(
            descriptor.ColorStoreOperation == RhiStoreOperation2D.Discard,
            _passHasDepthStencil && descriptor.DepthStencilStoreOperation == RhiStoreOperation2D.Discard);
    }

    private void InvalidateAttachments(bool color, bool depthStencil)
    {
        if (!color && !depthStencil) return;
        if (_passIsDefaultFramebuffer)
        {
            _native.InvalidateFramebuffer(GlFramebuffer, color && depthStencil ? DefaultColorDepthStencilAttachments : color ? DefaultColorAttachment : DefaultDepthStencilAttachments);
            return;
        }
        _native.InvalidateFramebuffer(GlFramebuffer, color && depthStencil ? ColorDepthStencilAttachments : color ? ColorAttachment : DepthStencilAttachments);
    }

    private void SetPipeline(RhiResourceHandle2D handle)
    {
        RequirePass();
        var pipeline = Get<PipelineResource>(handle);
        _pipeline = pipeline;
        if (!ReferenceEquals(_boundPipeline, pipeline))
        {
            _boundBindGroup = default;
            _native.BindVertexArray(pipeline.VertexArray);
            _gl.UseProgram(pipeline.Id);
            _boundPipeline = pipeline;
            _pipelineStateDirty = true;
        }
        if (_pipelineStateDirty)
        {
            ApplyPipelineState(pipeline.Descriptor);
            _pipelineStateDirty = false;
        }
    }

    private void SetBlendConstant(ColorRgba2D color)
    {
        if (_boundBlendConstant is { } current && current == color) return;
        _native.BlendColor(color.R, color.G, color.B, color.A);
        _boundBlendConstant = color;
    }

    private void SetViewport(RhiViewport2D viewport)
    {
        RequirePass();
        if (_boundViewport == viewport) return;
        var y = checked((int)MathF.Round(_passHeight - viewport.Y - viewport.Height));
        _gl.Viewport((int)MathF.Round(viewport.X), y, (int)MathF.Round(viewport.Width), (int)MathF.Round(viewport.Height));
        _native.SetDepthRange(viewport.MinimumDepth, viewport.MaximumDepth);
        _boundViewport = viewport;
    }

    private void SetScissor(RhiScissorRect2D scissor)
    {
        RequirePass();
        if (!_scissorEnabled)
        {
            _native.Enable(GlScissorTest);
            _scissorEnabled = true;
        }
        if (_boundScissor == scissor) return;
        _native.Scissor(scissor.X, _passHeight - scissor.Y - scissor.Height, scissor.Width, scissor.Height);
        _boundScissor = scissor;
    }

    private void SetVertexBuffer(RhiSetVertexBufferCommand2D command)
    {
        RequirePipeline();
        var pipeline = _pipeline!;
        if ((uint)command.Slot >= (uint)pipeline.VertexLayouts.Length || pipeline.VertexLayouts[command.Slot] is not { } layout)
            throw new InvalidOperationException($"Pipeline does not define vertex-buffer slot {command.Slot}.");
        if (pipeline.ConfiguredVertexBufferValid[command.Slot] && pipeline.ConfiguredVertexBuffers[command.Slot] == command.Slice) return;
        var buffer = Get<BufferResource>(command.Slice.Buffer);
        _gl.BindBuffer(GlArrayBuffer, buffer.Id);
        foreach (var attribute in layout.Attributes)
        {
            var format = attribute.Format;
            var pointer = new IntPtr(command.Slice.Offset + attribute.Offset);
            if (format.Integer)
                _native.VertexAttribIPointer(attribute.ShaderLocation, format.Components, format.Type, layout.Stride, pointer);
            else
                _gl.VertexAttribPointer(attribute.ShaderLocation, format.Components, format.Type, format.Normalized ? 1 : 0, layout.Stride, pointer);
        }
        pipeline.ConfiguredVertexBuffers[command.Slot] = command.Slice;
        pipeline.ConfiguredVertexBufferValid[command.Slot] = true;
    }

    private void SetIndexBuffer(RhiSetIndexBufferCommand2D command)
    {
        RequirePipeline();
        _indexBuffer = Get<BufferResource>(command.Slice.Buffer);
        _indexOffset = command.Slice.Offset;
        _indexFormat = command.Format;
        if (_pipeline!.ConfiguredIndexBuffer != command.Slice.Buffer)
        {
            _gl.BindBuffer(GlElementArrayBuffer, _indexBuffer.Id);
            _pipeline.ConfiguredIndexBuffer = command.Slice.Buffer;
        }
    }

    private void SetBindGroup(RhiResourceHandle2D handle)
    {
        RequirePipeline();
        if (_boundBindGroup == handle) return;
        var group = GetBindGroup(handle).Descriptor;
        var pipeline = _pipeline!;
        foreach (var textureBinding in group.Textures)
        {
            if ((uint)textureBinding.Binding >= (uint)pipeline.Bindings.Length || pipeline.Bindings[textureBinding.Binding] is not { } binding || binding.Kind != RhiBindingKind2D.SampledTexture)
                throw new InvalidOperationException($"Pipeline does not define sampled-texture binding {textureBinding.Binding}.");
            if (textureBinding.Binding >= Capabilities.Limits.MaximumSampledTexturesPerStage)
                throw new InvalidOperationException($"Texture binding {textureBinding.Binding} exceeds the device limit.");
            var texture = Get<TextureResource>(textureBinding.Texture);
            if (texture.IsRenderbuffer || texture.Descriptor.SampleCount != 1)
                throw new InvalidOperationException($"Multisampled attachment {textureBinding.Texture} must be resolved before sampling.");
            var sampler = Get<SamplerResource>(textureBinding.Sampler);
            _gl.ActiveTexture(GlTexture0 + textureBinding.Binding);
            _gl.BindTexture(ToTextureTarget(texture.Descriptor.Dimension), texture.Id);
            _native.BindSampler(textureBinding.Binding, sampler.Id);
        }
        foreach (var bufferBinding in group.UniformBuffers)
        {
            if ((uint)bufferBinding.Binding >= (uint)pipeline.Bindings.Length || pipeline.Bindings[bufferBinding.Binding] is not { } binding || binding.Kind != RhiBindingKind2D.UniformBuffer)
                throw new InvalidOperationException($"Pipeline does not define uniform-buffer binding {bufferBinding.Binding}.");
            var buffer = Get<BufferResource>(bufferBinding.Buffer);
            var alignment = Capabilities.Limits.UniformBufferOffsetAlignment;
            if (bufferBinding.Offset % alignment != 0)
                throw new InvalidOperationException($"Uniform buffer offset {bufferBinding.Offset} is not aligned to {alignment} bytes.");
            _native.BindBufferRange(GlUniformBuffer, bufferBinding.Binding, buffer.Id, new IntPtr(bufferBinding.Offset), new IntPtr(bufferBinding.Size));
        }
        _gl.ActiveTexture(GlTexture0);
        _boundBindGroup = handle;
    }

    private void SetTransformFeedbackBuffer(RhiBufferSlice2D slice)
    {
        RequirePipeline();
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform-feedback destination cannot change while capture is active.");
        var buffer = Get<BufferResource>(slice.Buffer);
        if ((buffer.Descriptor.Usage & RhiBufferUsage2D.TransformFeedback) == 0)
            throw new InvalidOperationException($"Buffer {slice.Buffer} is missing TransformFeedback usage.");
        _native.BindBufferRange(GlTransformFeedbackBuffer, 0, buffer.Id, new IntPtr(slice.Offset), new IntPtr(slice.Size));
        _transformFeedbackBuffer = buffer;
    }

    private void BeginTransformFeedback()
    {
        RequirePipeline();
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform feedback is already active.");
        if (_transformFeedbackBuffer is null) throw new InvalidOperationException("Transform-feedback destination is not bound.");
        if (!_pipeline!.Descriptor.UsesTransformFeedback) throw new InvalidOperationException("Pipeline declares no transform-feedback varyings.");
        _native.Enable(GlRasterizerDiscard);
        try
        {
            _native.BeginTransformFeedback(ToTransformFeedbackPrimitive(_pipeline.Descriptor.Topology));
            _transformFeedbackActive = true;
        }
        catch
        {
            _native.Disable(GlRasterizerDiscard);
            throw;
        }
    }

    private void EndTransformFeedback()
    {
        if (!_transformFeedbackActive) throw new InvalidOperationException("Transform feedback is not active.");
        _native.EndTransformFeedback();
        _native.Disable(GlRasterizerDiscard);
        _transformFeedbackActive = false;
    }

    private void Draw(RhiDrawCommand2D command)
    {
        RequirePipeline();
        _native.DrawArraysInstanced(ToTopology(_pipeline!.Descriptor.Topology), command.FirstVertex, command.VertexCount, command.InstanceCount);
    }

    private void DrawIndexed(RhiDrawIndexedCommand2D command)
    {
        RequirePipeline();
        if (_indexBuffer is null) throw new InvalidOperationException("No index buffer is bound.");
        var type = _indexFormat == RhiIndexFormat2D.UInt16 ? GlUnsignedShort : GlUnsignedInt;
        var indexSize = _indexFormat == RhiIndexFormat2D.UInt16 ? 2 : 4;
        var pointer = new IntPtr(checked(_indexOffset + command.FirstIndex * indexSize));
        _native.DrawElementsInstanced(ToTopology(_pipeline!.Descriptor.Topology), command.IndexCount, type, pointer, command.InstanceCount);
    }

    private void CopyBuffer(RhiCopyBufferCommand2D command)
    {
        if (_passActive) throw new InvalidOperationException("Buffer copies cannot execute inside a render pass.");
        var source = Get<BufferResource>(command.Source);
        var destination = Get<BufferResource>(command.Destination);
        _gl.BindBuffer(GlCopyReadBuffer, source.Id);
        _gl.BindBuffer(GlCopyWriteBuffer, destination.Id);
        _native.CopyBufferSubData(GlCopyReadBuffer, GlCopyWriteBuffer, new IntPtr(command.SourceOffset), new IntPtr(command.DestinationOffset), new IntPtr(command.Size));
        _gl.BindBuffer(GlCopyReadBuffer, 0);
        _gl.BindBuffer(GlCopyWriteBuffer, 0);
    }

    private void GenerateMipmaps(RhiResourceHandle2D handle)
    {
        if (_passActive) throw new InvalidOperationException("Mipmap generation cannot execute inside a render pass.");
        var texture = Get<TextureResource>(handle);
        var target = ToTextureTarget(texture.Descriptor.Dimension);
        _gl.BindTexture(target, texture.Id);
        _native.GenerateMipmap(target);
        _gl.BindTexture(target, 0);
    }

    private void ApplyPipelineState(RhiRenderPipelineDescriptor2D descriptor)
    {
        if (descriptor.Blend.Enabled)
        {
            _native.Enable(GlBlend);
            _native.BlendFuncSeparate(
                ToBlendFactor(descriptor.Blend.Color.SourceFactor),
                ToBlendFactor(descriptor.Blend.Color.DestinationFactor),
                ToBlendFactor(descriptor.Blend.Alpha.SourceFactor),
                ToBlendFactor(descriptor.Blend.Alpha.DestinationFactor));
            _native.BlendEquationSeparate(ToBlendOperation(descriptor.Blend.Color.Operation), ToBlendOperation(descriptor.Blend.Alpha.Operation));
        }
        else _native.Disable(GlBlend);

        var depthStencil = descriptor.DepthStencil;
        if (depthStencil.DepthTestEnabled)
        {
            _native.Enable(GlDepthTest);
            _native.DepthFunc(ToCompare(depthStencil.DepthCompare));
        }
        else _native.Disable(GlDepthTest);
        _native.DepthMask(depthStencil.DepthWriteEnabled ? (byte)1 : (byte)0);

        if (depthStencil.StencilEnabled)
        {
            _native.Enable(GlStencilTest);
            ApplyStencil(depthStencil);
        }
        else _native.Disable(GlStencilTest);

        if (descriptor.CullMode == RhiCullMode2D.None) _native.Disable(GlCullFace);
        else
        {
            _native.Enable(GlCullFace);
            _native.CullFace(descriptor.CullMode == RhiCullMode2D.Front ? GlFront : GlBack);
        }
        _native.FrontFace(descriptor.FrontFace == RhiFrontFace2D.Clockwise ? GlCw : GlCcw);
        var mask = descriptor.ColorWriteMask;
        _native.ColorMask(
            (mask & RhiColorWriteMask2D.Red) != 0 ? (byte)1 : (byte)0,
            (mask & RhiColorWriteMask2D.Green) != 0 ? (byte)1 : (byte)0,
            (mask & RhiColorWriteMask2D.Blue) != 0 ? (byte)1 : (byte)0,
            (mask & RhiColorWriteMask2D.Alpha) != 0 ? (byte)1 : (byte)0);
    }

    private void ApplyStencil(RhiDepthStencilState2D state)
    {
        ApplyStencilFace(GlFront, state.Front, state.StencilReadMask, state.StencilWriteMask);
        ApplyStencilFace(GlBack, state.Back, state.StencilReadMask, state.StencilWriteMask);
    }

    private void ApplyStencilFace(int face, RhiStencilFaceState2D state, uint readMask, uint writeMask)
    {
        _native.StencilFuncSeparate(face, ToCompare(state.Compare), unchecked((int)_stencilReference), readMask);
        _native.StencilOpSeparate(face, ToStencilOperation(state.FailOperation), ToStencilOperation(state.DepthFailOperation), ToStencilOperation(state.PassOperation));
        _native.StencilMaskSeparate(face, writeMask);
    }

    private void AttachTexture(TextureResource texture, int layer, int attachment)
    {
        if (texture.IsRenderbuffer)
        {
            _native.FramebufferRenderbuffer(GlFramebuffer, attachment, GlRenderbuffer, texture.Id);
            return;
        }
        if (texture.Descriptor.Dimension == RhiTextureDimension2D.Texture2D)
            _native.FramebufferTexture2D(GlFramebuffer, attachment, GlTexture2D, texture.Id, 0);
        else
            _native.FramebufferTextureLayer(GlFramebuffer, attachment, texture.Id, 0, layer);
    }

    private void PollTimerQueries()
    {
        while (_timerQueries.TryPeek(out var query))
        {
            if (!_native.TryGetQueryResult(query, GlQueryResultAvailable, GlQueryResult, out var nanoseconds)) break;
            _timerQueries.Dequeue();
            _native.DeleteQuery(query);
            if (_isOpenGlEs && _native.GetInteger(GlGpuDisjointExt) != 0)
            {
                _lastGpuMilliseconds = -1d;
                continue;
            }
            _lastGpuMilliseconds = nanoseconds / 1_000_000d;
        }
    }

    private void PollFences()
    {
        while (_fences.TryPeek(out var fence))
        {
            var result = _native.ClientWaitSync(fence.Sync, 0, 0);
            if (result == GlWaitFailed) throw new InvalidOperationException("OpenGL GPU fence wait failed.");
            if (result is not (GlAlreadySignaled or GlConditionSatisfied)) break;
            _fences.Dequeue();
            _native.DeleteSync(fence.Sync);
            _completedFence = fence.Fence;
        }
        for (var index = _deferredDeletes.Count - 1; index >= 0; index--)
        {
            if (_deferredDeletes[index].Fence > _completedFence) continue;
            _deferredDeletes[index].Delete();
            _deferredDeletes.RemoveAt(index);
        }
    }

    private T Get<T>(RhiResourceHandle2D handle) where T : GlResource
    {
        if (!_resources.TryGetValue(handle, out var resource) || resource is not T typed)
            throw new InvalidOperationException($"GPU resource {handle} is missing or has an unexpected type.");
        return typed;
    }

    private void RequirePass()
    {
        if (!_passActive) throw new InvalidOperationException("No OpenGL render pass is active.");
    }

    private void RequirePipeline()
    {
        RequirePass();
        if (_pipeline is null) throw new InvalidOperationException("No OpenGL render pipeline is bound.");
    }

    private void ValidateTextureLimits(RhiTextureDescriptor2D descriptor)
    {
        if (descriptor.Width > Capabilities.Limits.MaximumTextureSize || descriptor.Height > Capabilities.Limits.MaximumTextureSize)
            throw new InvalidOperationException($"Texture '{descriptor.Label}' exceeds maximum size {Capabilities.Limits.MaximumTextureSize}.");
        if (descriptor.ArrayLayers > Capabilities.Limits.MaximumTextureArrayLayers)
            throw new InvalidOperationException($"Texture '{descriptor.Label}' exceeds maximum array layers {Capabilities.Limits.MaximumTextureArrayLayers}.");
    }

    private string TransformShaderSource(string source)
    {
        if (_isOpenGlEs) return source;
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var output = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            if (line.TrimStart().StartsWith("#version 300 es", StringComparison.Ordinal)) output.Add("#version 330 core");
            else if (line.TrimStart().StartsWith("precision ", StringComparison.Ordinal)) continue;
            else output.Add(line);
        }
        return string.Join('\n', output);
    }

    private static int ToTextureTarget(RhiTextureDimension2D dimension) => dimension switch
    {
        RhiTextureDimension2D.Texture2D => GlTexture2D,
        RhiTextureDimension2D.Texture2DArray => GlTexture2DArray,
        _ => throw new ArgumentOutOfRangeException(nameof(dimension))
    };

    private static TextureFormatInfo GetTextureFormat(RhiTextureFormat2D format) => format switch
    {
        RhiTextureFormat2D.Rgba8Unorm => new(GlRgba8, GlRgba, GlUnsignedByte),
        RhiTextureFormat2D.Rgba8UnormSrgb => new(GlSrgb8Alpha8, GlRgba, GlUnsignedByte),
        RhiTextureFormat2D.R8Unorm => new(GlR8, GlRed, GlUnsignedByte),
        RhiTextureFormat2D.Rgba32Float => new(GlRgba32f, GlRgba, GlFloat),
        RhiTextureFormat2D.Depth24Stencil8 => new(GlDepth24Stencil8, GlDepthStencil, GlUnsignedInt248),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static VertexFormatInfo GetVertexFormat(RhiVertexFormat2D format) => format switch
    {
        RhiVertexFormat2D.Float => new(1, GlFloat, false, false),
        RhiVertexFormat2D.Float2 => new(2, GlFloat, false, false),
        RhiVertexFormat2D.Float3 => new(3, GlFloat, false, false),
        RhiVertexFormat2D.Float4 => new(4, GlFloat, false, false),
        RhiVertexFormat2D.UByte4Normalized => new(4, GlUnsignedByte, true, false),
        RhiVertexFormat2D.UInt => new(1, GlUnsignedInt, false, true),
        RhiVertexFormat2D.UInt2 => new(2, GlUnsignedInt, false, true),
        RhiVertexFormat2D.UInt4 => new(4, GlUnsignedInt, false, true),
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static int ToTopology(RhiPrimitiveTopology2D topology) => topology switch
    {
        RhiPrimitiveTopology2D.TriangleList => GlTriangles,
        RhiPrimitiveTopology2D.TriangleStrip => GlTriangleStrip,
        RhiPrimitiveTopology2D.LineList => GlLines,
        RhiPrimitiveTopology2D.LineStrip => GlLineStrip,
        RhiPrimitiveTopology2D.PointList => GlPoints,
        _ => throw new ArgumentOutOfRangeException(nameof(topology))
    };

    private static int ToTransformFeedbackPrimitive(RhiPrimitiveTopology2D topology) => topology switch
    {
        RhiPrimitiveTopology2D.PointList => GlPoints,
        RhiPrimitiveTopology2D.LineList or RhiPrimitiveTopology2D.LineStrip => GlLines,
        RhiPrimitiveTopology2D.TriangleList or RhiPrimitiveTopology2D.TriangleStrip => GlTriangles,
        _ => throw new ArgumentOutOfRangeException(nameof(topology))
    };

    private static int ToCompare(RhiCompareFunction2D compare) => compare switch
    {
        RhiCompareFunction2D.Never => GlNever,
        RhiCompareFunction2D.Less => GlLess,
        RhiCompareFunction2D.LessEqual => GlLessEqual,
        RhiCompareFunction2D.Equal => GlEqual,
        RhiCompareFunction2D.GreaterEqual => GlGreaterEqual,
        RhiCompareFunction2D.Greater => GlGreater,
        RhiCompareFunction2D.NotEqual => GlNotEqual,
        RhiCompareFunction2D.Always => GlAlways,
        _ => throw new ArgumentOutOfRangeException(nameof(compare))
    };

    private static int ToStencilOperation(RhiStencilOperation2D operation) => operation switch
    {
        RhiStencilOperation2D.Keep => GlKeep,
        RhiStencilOperation2D.Zero => GlZero,
        RhiStencilOperation2D.Replace => GlReplace,
        RhiStencilOperation2D.IncrementClamp => GlIncrement,
        RhiStencilOperation2D.DecrementClamp => GlDecrement,
        RhiStencilOperation2D.Invert => GlInvert,
        RhiStencilOperation2D.IncrementWrap => GlIncrementWrap,
        RhiStencilOperation2D.DecrementWrap => GlDecrementWrap,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static int ToBlendFactor(RhiBlendFactor2D factor) => factor switch
    {
        RhiBlendFactor2D.Zero => GlZero,
        RhiBlendFactor2D.One => GlOne,
        RhiBlendFactor2D.SourceColor => GlSourceColor,
        RhiBlendFactor2D.OneMinusSourceColor => GlOneMinusSourceColor,
        RhiBlendFactor2D.DestinationColor => GlDestinationColor,
        RhiBlendFactor2D.OneMinusDestinationColor => GlOneMinusDestinationColor,
        RhiBlendFactor2D.SourceAlpha => GlSourceAlpha,
        RhiBlendFactor2D.OneMinusSourceAlpha => GlOneMinusSourceAlpha,
        RhiBlendFactor2D.DestinationAlpha => GlDestinationAlpha,
        RhiBlendFactor2D.OneMinusDestinationAlpha => GlOneMinusDestinationAlpha,
        RhiBlendFactor2D.ConstantColor => GlConstantColor,
        RhiBlendFactor2D.OneMinusConstantColor => GlOneMinusConstantColor,
        RhiBlendFactor2D.ConstantAlpha => GlConstantAlpha,
        RhiBlendFactor2D.OneMinusConstantAlpha => GlOneMinusConstantAlpha,
        RhiBlendFactor2D.SourceAlphaSaturated => GlSourceAlphaSaturate,
        _ => throw new ArgumentOutOfRangeException(nameof(factor))
    };

    private static int ToBlendOperation(RhiBlendOperation2D operation) => operation switch
    {
        RhiBlendOperation2D.Add => GlFuncAdd,
        RhiBlendOperation2D.Subtract => GlFuncSubtract,
        RhiBlendOperation2D.ReverseSubtract => GlFuncReverseSubtract,
        RhiBlendOperation2D.Minimum => GlMin,
        RhiBlendOperation2D.Maximum => GlMax,
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static int ToAddressMode(RhiAddressMode2D mode) => mode switch
    {
        RhiAddressMode2D.ClampToEdge => GlClampToEdge,
        RhiAddressMode2D.Repeat => GlRepeat,
        RhiAddressMode2D.MirrorRepeat => GlMirroredRepeat,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static int ToMinFilter(RhiSamplerDescriptor2D descriptor) => (descriptor.MinFilter, descriptor.MipmapFilter) switch
    {
        (RhiFilterMode2D.Nearest, RhiMipmapFilterMode2D.Nearest) => GlNearestMipmapNearest,
        (RhiFilterMode2D.Linear, RhiMipmapFilterMode2D.Nearest) => GlLinearMipmapNearest,
        (RhiFilterMode2D.Nearest, RhiMipmapFilterMode2D.Linear) => GlNearestMipmapLinear,
        _ => GlLinearMipmapLinear
    };

    private static int PositiveOr(int value, int fallback) => value > 0 ? value : fallback;
    private static string EmptyFallback(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    private readonly record struct TextureFormatInfo(int InternalFormat, int Format, int Type);
    private readonly record struct VertexFormatInfo(int Components, int Type, bool Normalized, bool Integer);
    private readonly record struct VertexAttributePlan(int ShaderLocation, int Offset, VertexFormatInfo Format);
    private sealed record VertexLayoutPlan(int Stride, VertexAttributePlan[] Attributes);
    private readonly record struct PipelineBinding(RhiBindingKind2D Kind, int UniformLocation, uint BlockIndex);

    private abstract class GlResource
    {
        public abstract int DestructionOrder { get; }
        public abstract void Delete(GlInterface gl, OpenGlRhiNative2D native);
    }

    private sealed class BufferResource(int id, RhiBufferDescriptor2D descriptor) : GlResource
    {
        public int Id { get; } = id;
        public RhiBufferDescriptor2D Descriptor { get; } = descriptor;
        public override int DestructionOrder => 1;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native) => gl.DeleteBuffer(Id);
    }

    private sealed class TextureResource(int id, RhiTextureDescriptor2D descriptor, bool isRenderbuffer) : GlResource
    {
        public int Id { get; } = id;
        public RhiTextureDescriptor2D Descriptor { get; } = descriptor;
        public bool IsRenderbuffer { get; } = isRenderbuffer;
        public override int DestructionOrder => 2;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native)
        {
            if (IsRenderbuffer) native.DeleteRenderbuffers(1, [Id]);
            else gl.DeleteTexture(Id);
        }
    }

    private sealed class SamplerResource(int id, RhiSamplerDescriptor2D descriptor) : GlResource
    {
        public int Id { get; } = id;
        public RhiSamplerDescriptor2D Descriptor { get; } = descriptor;
        public override int DestructionOrder => 3;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native) => native.DeleteSamplers(1, [Id]);
    }

    private sealed class ShaderResource(int id, RhiShaderModuleDescriptor2D descriptor) : GlResource
    {
        public int Id { get; } = id;
        public RhiShaderModuleDescriptor2D Descriptor { get; } = descriptor;
        public override int DestructionOrder => 4;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native) => gl.DeleteShader(Id);
    }

    private sealed class PipelineResource : GlResource
    {
        public PipelineResource(int id, int vertexArray, RhiRenderPipelineDescriptor2D descriptor, Dictionary<int, PipelineBinding> bindings)
        {
            Id = id;
            VertexArray = vertexArray;
            Descriptor = descriptor;
            var maxVertexSlot = descriptor.VertexBuffers.Length == 0 ? -1 : descriptor.VertexBuffers.Max(static layout => layout.Slot);
            VertexLayouts = new VertexLayoutPlan?[maxVertexSlot + 1];
            ConfiguredVertexBuffers = new RhiBufferSlice2D[maxVertexSlot + 1];
            ConfiguredVertexBufferValid = new bool[maxVertexSlot + 1];
            foreach (var layout in descriptor.VertexBuffers)
            {
                var attributes = new VertexAttributePlan[layout.Attributes.Length];
                for (var index = 0; index < attributes.Length; index++)
                {
                    var attribute = layout.Attributes[index];
                    attributes[index] = new VertexAttributePlan(attribute.ShaderLocation, attribute.Offset, GetVertexFormat(attribute.Format));
                }
                VertexLayouts[layout.Slot] = new VertexLayoutPlan(layout.Stride, attributes);
            }
            var maxBinding = bindings.Count == 0 ? -1 : bindings.Keys.Max();
            Bindings = new PipelineBinding?[maxBinding + 1];
            foreach (var pair in bindings) Bindings[pair.Key] = pair.Value;
        }

        public int Id { get; }
        public int VertexArray { get; }
        public RhiRenderPipelineDescriptor2D Descriptor { get; }
        public PipelineBinding?[] Bindings { get; }
        public VertexLayoutPlan?[] VertexLayouts { get; }
        public RhiBufferSlice2D[] ConfiguredVertexBuffers { get; }
        public bool[] ConfiguredVertexBufferValid { get; }
        public RhiResourceHandle2D ConfiguredIndexBuffer { get; set; }
        public override int DestructionOrder => 5;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native)
        {
            native.DeleteVertexArrays(1, [VertexArray]);
            gl.DeleteProgram(Id);
        }
    }

    private sealed class BindGroupResource(RhiBindGroupDescriptor2D descriptor) : GlResource
    {
        public RhiBindGroupDescriptor2D Descriptor { get; } = descriptor;
        public override int DestructionOrder => 6;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native) { }
    }

    private sealed class RenderTargetResource(int id, RhiRenderTargetDescriptor2D descriptor, int width, int height) : GlResource
    {
        public int Id { get; } = id;
        public RhiRenderTargetDescriptor2D Descriptor { get; } = descriptor;
        public int Width { get; } = width;
        public int Height { get; } = height;
        public override int DestructionOrder => 7;
        public override void Delete(GlInterface gl, OpenGlRhiNative2D native) => native.DeleteFramebuffers(1, [Id]);
    }
}
