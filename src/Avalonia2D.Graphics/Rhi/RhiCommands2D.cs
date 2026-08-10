namespace Avalonia2D.Graphics.Rhi;

public readonly record struct RhiRenderPassDescriptor2D
{
    public RhiRenderPassDescriptor2D()
        : this(
            renderTarget: default,
            colorLoadOperation: RhiLoadOperation2D.Clear,
            colorStoreOperation: RhiStoreOperation2D.Store,
            clearColor: null,
            depthStencilLoadOperation: RhiLoadOperation2D.Discard,
            depthStencilStoreOperation: RhiStoreOperation2D.Discard,
            clearDepth: 1f,
            clearStencil: 0,
            label: null)
    {
    }

    public RhiRenderPassDescriptor2D(ColorRgba2D clearColor, string? label = null)
        : this(
            default,
            RhiLoadOperation2D.Clear,
            RhiStoreOperation2D.Store,
            clearColor,
            RhiLoadOperation2D.Discard,
            RhiStoreOperation2D.Discard,
            1f,
            0,
            label)
    {
    }

    public RhiRenderPassDescriptor2D(
        RhiResourceHandle2D renderTarget,
        RhiLoadOperation2D colorLoadOperation = RhiLoadOperation2D.Clear,
        RhiStoreOperation2D colorStoreOperation = RhiStoreOperation2D.Store,
        ColorRgba2D? clearColor = null,
        RhiLoadOperation2D depthStencilLoadOperation = RhiLoadOperation2D.Discard,
        RhiStoreOperation2D depthStencilStoreOperation = RhiStoreOperation2D.Discard,
        float clearDepth = 1f,
        uint clearStencil = 0,
        string? label = null)
    {
        if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget)
            throw new ArgumentException("Render-pass target must be a RenderTarget handle or Invalid for the presentation surface.", nameof(renderTarget));
        if (!float.IsFinite(clearDepth) || clearDepth < 0f || clearDepth > 1f)
            throw new ArgumentOutOfRangeException(nameof(clearDepth));
        RenderTarget = renderTarget;
        ColorLoadOperation = colorLoadOperation;
        ColorStoreOperation = colorStoreOperation;
        ClearColor = (clearColor ?? ColorRgba2D.Transparent).Clamped();
        DepthStencilLoadOperation = depthStencilLoadOperation;
        DepthStencilStoreOperation = depthStencilStoreOperation;
        ClearDepth = clearDepth;
        ClearStencil = clearStencil;
        Label = label ?? string.Empty;
    }

    public RhiResourceHandle2D RenderTarget { get; }
    public RhiLoadOperation2D ColorLoadOperation { get; }
    public RhiStoreOperation2D ColorStoreOperation { get; }
    public ColorRgba2D ClearColor { get; }
    public RhiLoadOperation2D DepthStencilLoadOperation { get; }
    public RhiStoreOperation2D DepthStencilStoreOperation { get; }
    public float ClearDepth { get; }
    public uint ClearStencil { get; }
    public string Label { get; }
}

public interface IRhiFrameSource2D
{
    event EventHandler? Invalidated;
    void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context);
}

public readonly record struct RhiFrameContext2D(
    int PixelWidth,
    int PixelHeight,
    long FrameNumber,
    int ContextGeneration,
    long SurfaceVersion,
    ColorRgba2D ClearColor,
    double ElapsedSeconds = 0d);

/// <summary>
/// Reusable, allocation-stable command recorder. Command and reference storage grow only when
/// a workload exceeds the previous high-water mark; normal warm frames reuse those arrays.
/// </summary>
public sealed class RhiCommandEncoder2D
{
    private const int InitialCommandCapacity = 128;
    private const int InitialReferenceCapacity = 64;
    private const int InitialVertexSlotCapacity = 8;

    private readonly RhiResourceRegistry2D _resources;
    private RhiCommand2D[] _commands = new RhiCommand2D[InitialCommandCapacity];
    private RhiResourceHandle2D[] _references = new RhiResourceHandle2D[InitialReferenceCapacity];
    private RhiBufferSlice2D[] _vertexBuffers = new RhiBufferSlice2D[InitialVertexSlotCapacity];
    private bool[] _vertexBufferBound = new bool[InitialVertexSlotCapacity];
    private int[] _vertexElementCapacity = new int[InitialVertexSlotCapacity];
    private int[] _referenceMarks = new int[256];
    private int _referenceEpoch = 1;
    private int _commandCount;
    private int _referenceCount;
    private int _vertexBufferHighWater;
    private int _drawCallCount;
    private int _renderPassCount;
    private int _pipelineBindCount;
    private int _bindGroupBindCount;
    private bool _passActive;
    private bool _finished;
    private RhiResourceHandle2D _pipeline;
    private RhiRenderPipelineRecordingMetadata2D? _pipelineMetadata;
    private int _missingVertexBindings;
    private int _vertexCapacity = int.MaxValue;
    private int _instanceCapacity = int.MaxValue;
    private RhiResourceHandle2D _bindGroup;
    private RhiBufferSlice2D _indexBuffer;
    private RhiIndexFormat2D _indexFormat;
    private RhiTextureFormat2D _passColorFormat;
    private RhiTextureFormat2D? _passDepthStencilFormat;
    private RhiViewport2D? _viewport;
    private RhiScissorRect2D? _scissor;
    private bool _scissorEnabled;
    private ColorRgba2D _blendConstant = ColorRgba2D.Transparent;
    private uint _stencilReference;
    private RhiBufferSlice2D _transformFeedbackBuffer;
    private bool _transformFeedbackActive;

    public RhiCommandEncoder2D(RhiResourceRegistry2D resources)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
    }

    public int CommandCapacity => _commands.Length;
    public int ReferenceCapacity => _references.Length;
    /// <summary>Commands recorded since the last Reset(), available before Finish() for instrumentation.</summary>
    public int RecordedCommandCount => _commandCount;
    public int RecordedDrawCallCount => _drawCallCount;
    public int RecordedRenderPassCount => _renderPassCount;
    public int RecordedPipelineBindCount => _pipelineBindCount;
    public int RecordedBindGroupBindCount => _bindGroupBindCount;

    /// <summary>Resets this encoder for another synchronous recording/submission cycle.</summary>
    public void Reset()
    {
        if (_passActive) throw new InvalidOperationException("Cannot reset an encoder with an active render pass.");
        if (_vertexBufferHighWater > 0)
        {
            Array.Clear(_vertexBufferBound, 0, _vertexBufferHighWater);
            Array.Clear(_vertexElementCapacity, 0, _vertexBufferHighWater);
        }
        _commandCount = 0;
        _referenceCount = 0;
        if (_referenceEpoch == int.MaxValue)
        {
            Array.Clear(_referenceMarks);
            _referenceEpoch = 1;
        }
        else _referenceEpoch++;
        _vertexBufferHighWater = 0;
        _drawCallCount = 0;
        _renderPassCount = 0;
        _pipelineBindCount = 0;
        _bindGroupBindCount = 0;
        _finished = false;
        _pipeline = default;
        _pipelineMetadata = null;
        _missingVertexBindings = 0;
        _vertexCapacity = int.MaxValue;
        _instanceCapacity = int.MaxValue;
        _bindGroup = default;
        _indexBuffer = default;
        _passDepthStencilFormat = null;
        _viewport = null;
        _scissor = null;
        _scissorEnabled = false;
        _blendConstant = ColorRgba2D.Transparent;
        _stencilReference = 0;
        _transformFeedbackBuffer = default;
        _transformFeedbackActive = false;
    }

    public RhiRenderPassEncoder2D BeginRenderPass(RhiRenderPassDescriptor2D descriptor)
    {
        ThrowIfFinished();
        if (_passActive) throw new InvalidOperationException("Nested render passes are not supported.");
        if (descriptor.RenderTarget.IsValid)
        {
            var target = _resources.GetRecordingDescriptor<RhiRenderTargetDescriptor2D>(descriptor.RenderTarget, RhiResourceKind2D.RenderTarget);
            AddReference(descriptor.RenderTarget);
            AddReference(target.ColorTexture);
            var color = _resources.GetRecordingDescriptor<RhiTextureDescriptor2D>(target.ColorTexture, RhiResourceKind2D.Texture);
            _passColorFormat = color.Format;
            if (target.DepthStencilTexture.IsValid)
            {
                AddReference(target.DepthStencilTexture);
                _passDepthStencilFormat = _resources.GetRecordingDescriptor<RhiTextureDescriptor2D>(target.DepthStencilTexture, RhiResourceKind2D.Texture).Format;
            }
            else _passDepthStencilFormat = null;
        }
        else
        {
            _passColorFormat = RhiTextureFormat2D.Rgba8Unorm;
            _passDepthStencilFormat = null;
        }
        if (_passDepthStencilFormat is null &&
            (descriptor.DepthStencilLoadOperation != RhiLoadOperation2D.Discard || descriptor.DepthStencilStoreOperation != RhiStoreOperation2D.Discard))
            throw new InvalidOperationException("A render pass without a depth/stencil attachment must use Discard/Discard depth semantics.");
        AddCommand(RhiCommand2D.BeginRenderPass(descriptor));
        _renderPassCount++;
        _passActive = true;
        ResetPassBindings();
        return new RhiRenderPassEncoder2D(this, ownsPass: true);
    }

    internal RhiRenderPassEncoder2D BorrowActiveRenderPass()
    {
        RequirePass();
        return new RhiRenderPassEncoder2D(this, ownsPass: false);
    }

    internal void ResetLogicalPassBindings()
    {
        RequirePass();
        if (_transformFeedbackActive)
            throw new InvalidOperationException("Transform feedback must be ended before a fused logical render pass completes.");
        ResetPassBindings();
    }

    public void CopyBufferToBuffer(RhiResourceHandle2D source, int sourceOffset, RhiResourceHandle2D destination, int destinationOffset, int size)
    {
        ThrowIfFinished();
        if (_passActive) throw new InvalidOperationException("Buffer copies must be recorded outside a render pass.");
        var sourceDescriptor = _resources.GetRecordingDescriptor<RhiBufferDescriptor2D>(source, RhiResourceKind2D.Buffer);
        var destinationDescriptor = _resources.GetRecordingDescriptor<RhiBufferDescriptor2D>(destination, RhiResourceKind2D.Buffer);
        if ((sourceDescriptor.Usage & RhiBufferUsage2D.CopySource) == 0)
            throw new InvalidOperationException($"Source buffer {source} is missing CopySource usage.");
        if ((destinationDescriptor.Usage & RhiBufferUsage2D.CopyDestination) == 0)
            throw new InvalidOperationException($"Destination buffer {destination} is missing CopyDestination usage.");
        if (sourceOffset < 0 || destinationOffset < 0 || size <= 0 ||
            size > sourceDescriptor.SizeInBytes || sourceOffset > sourceDescriptor.SizeInBytes - size ||
            size > destinationDescriptor.SizeInBytes || destinationOffset > destinationDescriptor.SizeInBytes - size)
            throw new ArgumentOutOfRangeException(nameof(size));
        AddReference(source);
        AddReference(destination);
        AddCommand(RhiCommand2D.CopyBuffer(source, sourceOffset, destination, destinationOffset, size));
    }

    /// <summary>Resolves a multisampled GPU render-target attachment into a single-sample render-target texture.</summary>
    public void ResolveTexture(RhiResourceHandle2D source, RhiResourceHandle2D destination)
    {
        ThrowIfFinished();
        if (_passActive) throw new InvalidOperationException("Texture resolves must be recorded outside a render pass.");
        var sourceDescriptor = _resources.GetRecordingDescriptor<RhiTextureDescriptor2D>(source, RhiResourceKind2D.Texture);
        var destinationDescriptor = _resources.GetRecordingDescriptor<RhiTextureDescriptor2D>(destination, RhiResourceKind2D.Texture);
        if (sourceDescriptor.SampleCount <= 1)
            throw new InvalidOperationException("Resolve source must be multisampled.");
        if (destinationDescriptor.SampleCount != 1)
            throw new InvalidOperationException("Resolve destination must be single-sampled.");
        if (sourceDescriptor.Width != destinationDescriptor.Width || sourceDescriptor.Height != destinationDescriptor.Height || sourceDescriptor.Format != destinationDescriptor.Format)
            throw new InvalidOperationException("Resolve source and destination must have identical dimensions and color format.");
        if (sourceDescriptor.Format == RhiTextureFormat2D.Depth24Stencil8)
            throw new NotSupportedException("The portable Stage 9.8 resolve contract currently resolves color attachments only.");
        if ((sourceDescriptor.Usage & RhiTextureUsage2D.RenderTarget) == 0 || (destinationDescriptor.Usage & RhiTextureUsage2D.RenderTarget) == 0)
            throw new InvalidOperationException("Resolve source and destination must both have RenderTarget usage.");
        AddReference(source);
        AddReference(destination);
        AddCommand(RhiCommand2D.ResolveTexture(source, destination));
    }

    public void GenerateMipmaps(RhiResourceHandle2D texture)
    {
        ThrowIfFinished();
        if (_passActive) throw new InvalidOperationException("Mipmap generation must be recorded outside a render pass.");
        var descriptor = _resources.GetRecordingDescriptor<RhiTextureDescriptor2D>(texture, RhiResourceKind2D.Texture);
        if (descriptor.MipLevels <= 1) throw new InvalidOperationException("Texture has only one mip level.");
        if ((descriptor.Usage & RhiTextureUsage2D.Sampled) == 0) throw new InvalidOperationException("Texture is not sampleable.");
        AddReference(texture);
        AddCommand(RhiCommand2D.Handle(RhiCommandKind2D.GenerateMipmaps, texture));
    }

    public RhiCommandBuffer2D Finish()
    {
        ThrowIfFinished();
        if (_passActive) throw new InvalidOperationException("The active render pass must be ended before finishing the command buffer.");
        _finished = true;
        return new RhiCommandBuffer2D(
            _commands,
            _commandCount,
            _references,
            _referenceCount,
            _drawCallCount,
            _renderPassCount,
            _pipelineBindCount,
            _bindGroupBindCount);
    }

    internal void EndRenderPass()
    {
        ThrowIfFinished();
        if (!_passActive) throw new InvalidOperationException("No render pass is active.");
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform feedback must be ended before ending the render pass.");
        AddCommand(RhiCommand2D.Empty(RhiCommandKind2D.EndRenderPass));
        _passActive = false;
        ResetPassBindings();
        _passDepthStencilFormat = null;
    }

    internal void SetPipeline(RhiResourceHandle2D pipeline)
    {
        RequirePass();
        if (_transformFeedbackActive) throw new InvalidOperationException("The pipeline cannot change while transform feedback is active.");
        if (_pipeline == pipeline) return;
        var metadata = _resources.GetRecordingMetadata<RhiRenderPipelineRecordingMetadata2D>(pipeline, RhiResourceKind2D.RenderPipeline);
        var descriptor = metadata.Descriptor;
        if (descriptor.ColorFormat != _passColorFormat)
            throw new InvalidOperationException($"Pipeline color format {descriptor.ColorFormat} is incompatible with active pass format {_passColorFormat}.");
        if (descriptor.DepthStencilFormat is { } requiredDepth && requiredDepth != _passDepthStencilFormat)
            throw new InvalidOperationException($"Pipeline depth/stencil format {requiredDepth} is incompatible with active pass format {_passDepthStencilFormat?.ToString() ?? "none"}.");
        _pipeline = pipeline;
        _pipelineMetadata = metadata;
        _bindGroup = default;
        ClearVertexBindings();
        _missingVertexBindings = metadata.Layouts.Length;
        _vertexCapacity = metadata.HasVertexStep ? 0 : int.MaxValue;
        _instanceCapacity = metadata.HasInstanceStep ? 0 : int.MaxValue;
        _indexBuffer = default;
        AddReference(pipeline);
        AddReference(descriptor.VertexShader);
        AddReference(descriptor.FragmentShader);
        AddCommand(RhiCommand2D.Handle(RhiCommandKind2D.SetPipeline, pipeline));
        _pipelineBindCount++;
    }

    internal void SetViewport(RhiViewport2D viewport)
    {
        RequirePass();
        viewport.Validate();
        if (_viewport == viewport) return;
        _viewport = viewport;
        AddCommand(RhiCommand2D.ViewportCommand(viewport));
    }

    internal void SetScissorRect(RhiScissorRect2D scissor)
    {
        RequirePass();
        scissor.Validate();
        if (_scissorEnabled && _scissor == scissor) return;
        _scissor = scissor;
        _scissorEnabled = true;
        AddCommand(RhiCommand2D.ScissorCommand(scissor));
    }

    internal void DisableScissor()
    {
        RequirePass();
        if (!_scissorEnabled) return;
        _scissorEnabled = false;
        AddCommand(RhiCommand2D.Empty(RhiCommandKind2D.DisableScissor));
    }

    internal void SetBlendConstant(ColorRgba2D color)
    {
        RequirePass();
        color = color.Clamped();
        if (_blendConstant == color) return;
        _blendConstant = color;
        AddCommand(RhiCommand2D.ColorCommand(color));
    }

    internal void SetStencilReference(uint reference)
    {
        RequirePass();
        if (_stencilReference == reference) return;
        _stencilReference = reference;
        AddCommand(RhiCommand2D.UIntCommand(RhiCommandKind2D.SetStencilReference, reference));
    }

    internal void SetVertexBuffer(int slot, RhiResourceHandle2D buffer, int offset, int size)
    {
        RequirePass();
        if (slot < 0) throw new ArgumentOutOfRangeException(nameof(slot));
        var descriptor = _resources.GetRecordingDescriptor<RhiBufferDescriptor2D>(buffer, RhiResourceKind2D.Buffer);
        if ((descriptor.Usage & RhiBufferUsage2D.Vertex) == 0) throw new InvalidOperationException($"Buffer {buffer} is missing Vertex usage.");
        if (offset < 0 || size <= 0 || size > descriptor.SizeInBytes || offset > descriptor.SizeInBytes - size)
            throw new ArgumentOutOfRangeException(nameof(offset));
        var pipeline = _pipelineMetadata ?? throw new InvalidOperationException("A render pipeline must be bound before setting a vertex buffer.");
        if (!pipeline.TryGetLayout(slot, out var layout))
            throw new InvalidOperationException($"The active pipeline does not define vertex-buffer slot {slot}.");
        EnsureVertexSlotCapacity(slot + 1);
        var slice = new RhiBufferSlice2D(buffer, offset, size);
        if (_vertexBufferBound[slot] && _vertexBuffers[slot] == slice) return;
        var wasBound = _vertexBufferBound[slot];
        _vertexBuffers[slot] = slice;
        _vertexBufferBound[slot] = true;
        _vertexElementCapacity[slot] = size / layout.Stride;
        _vertexBufferHighWater = Math.Max(_vertexBufferHighWater, slot + 1);
        if (!wasBound) _missingVertexBindings--;
        RecomputeDrawCapacities(pipeline);
        AddReference(buffer);
        AddCommand(RhiCommand2D.VertexBuffer(slot, slice));
    }

    internal void SetIndexBuffer(RhiResourceHandle2D buffer, RhiIndexFormat2D format, int offset, int size)
    {
        RequirePass();
        var descriptor = _resources.GetRecordingDescriptor<RhiBufferDescriptor2D>(buffer, RhiResourceKind2D.Buffer);
        if ((descriptor.Usage & RhiBufferUsage2D.Index) == 0) throw new InvalidOperationException($"Buffer {buffer} is missing Index usage.");
        if (offset < 0 || size <= 0 || size > descriptor.SizeInBytes || offset > descriptor.SizeInBytes - size)
            throw new ArgumentOutOfRangeException(nameof(offset));
        var indexSize = format == RhiIndexFormat2D.UInt16 ? 2 : 4;
        if (offset % indexSize != 0 || size % indexSize != 0)
            throw new ArgumentException("Index-buffer offset and size must be aligned to the selected index format.", nameof(offset));
        var slice = new RhiBufferSlice2D(buffer, offset, size);
        if (_indexBuffer == slice && _indexFormat == format) return;
        _indexBuffer = slice;
        _indexFormat = format;
        AddReference(buffer);
        AddCommand(RhiCommand2D.IndexBuffer(_indexBuffer, format));
    }

    internal void SetBindGroup(RhiResourceHandle2D bindGroup)
    {
        RequirePass();
        var pipeline = _pipelineMetadata ?? throw new InvalidOperationException("A render pipeline must be bound before setting a bind group.");
        if (_bindGroup == bindGroup) return;
        var metadata = _resources.GetRecordingMetadata<RhiBindGroupRecordingMetadata2D>(bindGroup, RhiResourceKind2D.BindGroup);
        if (!BindingLayoutMatches(metadata.Bindings, pipeline.Bindings))
            throw new InvalidOperationException("Bind group does not exactly match the active pipeline binding layout.");
        _bindGroup = bindGroup;
        AddReference(bindGroup);
        foreach (var texture in metadata.Descriptor.Textures)
        {
            AddReference(texture.Texture);
            AddReference(texture.Sampler);
        }
        foreach (var buffer in metadata.Descriptor.UniformBuffers) AddReference(buffer.Buffer);
        AddCommand(RhiCommand2D.Handle(RhiCommandKind2D.SetBindGroup, bindGroup));
        _bindGroupBindCount++;
    }

    internal void SetTransformFeedbackBuffer(RhiResourceHandle2D buffer, int offset, int size)
    {
        RequirePass();
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform-feedback destination cannot change while capture is active.");
        var descriptor = _resources.GetRecordingDescriptor<RhiBufferDescriptor2D>(buffer, RhiResourceKind2D.Buffer);
        if ((descriptor.Usage & RhiBufferUsage2D.TransformFeedback) == 0)
            throw new InvalidOperationException($"Buffer {buffer} is missing TransformFeedback usage.");
        if (offset < 0 || size <= 0 || size > descriptor.SizeInBytes || offset > descriptor.SizeInBytes - size ||
            (offset & 3) != 0 || (size & 3) != 0)
            throw new ArgumentOutOfRangeException(nameof(offset), "Transform-feedback ranges must be 4-byte aligned and inside the buffer.");
        var slice = new RhiBufferSlice2D(buffer, offset, size);
        if (_transformFeedbackBuffer == slice) return;
        _transformFeedbackBuffer = slice;
        AddReference(buffer);
        AddCommand(RhiCommand2D.TransformFeedbackBuffer(slice));
    }

    internal void BeginTransformFeedback()
    {
        RequireDrawState(indexed: false);
        if (_transformFeedbackActive) throw new InvalidOperationException("Transform feedback is already active.");
        var pipeline = (_pipelineMetadata ?? throw new InvalidOperationException("A render pipeline must be bound before transform feedback.")).Descriptor;
        if (!pipeline.UsesTransformFeedback)
            throw new InvalidOperationException("The active pipeline does not declare transform-feedback varyings.");
        if (!_transformFeedbackBuffer.Buffer.IsValid)
            throw new InvalidOperationException("A transform-feedback destination buffer must be bound before capture begins.");
        for (var slot = 0; slot < _vertexBufferHighWater; slot++)
        {
            if (!_vertexBufferBound[slot]) continue;
            var source = _vertexBuffers[slot];
            if (source.Buffer != _transformFeedbackBuffer.Buffer) continue;
            var sourceEnd = checked(source.Offset + source.Size);
            var destinationEnd = checked(_transformFeedbackBuffer.Offset + _transformFeedbackBuffer.Size);
            if (source.Offset < destinationEnd && _transformFeedbackBuffer.Offset < sourceEnd)
                throw new InvalidOperationException("Transform-feedback destination must not overlap a bound vertex-buffer source range.");
        }
        if (pipeline.Topology is RhiPrimitiveTopology2D.TriangleStrip or RhiPrimitiveTopology2D.LineStrip)
            throw new NotSupportedException("Portable transform feedback accepts PointList, LineList or TriangleList topology only.");
        _transformFeedbackActive = true;
        AddCommand(RhiCommand2D.Empty(RhiCommandKind2D.BeginTransformFeedback));
    }

    internal void EndTransformFeedback()
    {
        RequirePass();
        if (!_transformFeedbackActive) throw new InvalidOperationException("Transform feedback is not active.");
        AddCommand(RhiCommand2D.Empty(RhiCommandKind2D.EndTransformFeedback));
        _transformFeedbackActive = false;
    }

    internal void Draw(int vertexCount, int instanceCount, int firstVertex, int firstInstance)
    {
        RequireDrawState(indexed: false);
        if (vertexCount <= 0 || instanceCount <= 0 || firstVertex < 0 || firstInstance < 0)
            throw new ArgumentOutOfRangeException(nameof(vertexCount));
        if (firstInstance != 0)
            throw new NotSupportedException("Stage 2 portable OpenGL/WebGL2 contract requires firstInstance=0.");
        ValidateVertexRanges(vertexCount, instanceCount, firstVertex);
        AddCommand(RhiCommand2D.Draw(vertexCount, instanceCount, firstVertex, firstInstance));
        _drawCallCount++;
    }

    internal void DrawIndexed(int indexCount, int instanceCount, int firstIndex, int baseVertex, int firstInstance)
    {
        if (_transformFeedbackActive) throw new NotSupportedException("Indexed transform-feedback draws are outside the portable OpenGL/WebGL2 contract.");
        RequireDrawState(indexed: true);
        if (indexCount <= 0 || instanceCount <= 0 || firstIndex < 0 || firstInstance < 0)
            throw new ArgumentOutOfRangeException(nameof(indexCount));
        if (baseVertex != 0 || firstInstance != 0)
            throw new NotSupportedException("Stage 2 portable OpenGL/WebGL2 contract requires baseVertex=0 and firstInstance=0.");
        var indexSize = _indexFormat == RhiIndexFormat2D.UInt16 ? 2 : 4;
        if (((long)firstIndex + indexCount) * indexSize > _indexBuffer.Size)
            throw new ArgumentOutOfRangeException(nameof(indexCount), "Indexed draw exceeds the bound index-buffer slice.");
        ValidateInstanceRanges(instanceCount);
        AddCommand(RhiCommand2D.DrawIndexed(indexCount, instanceCount, firstIndex, baseVertex, firstInstance));
        _drawCallCount++;
    }

    private void ValidateVertexRanges(int vertexCount, int instanceCount, int firstVertex)
    {
        if (_vertexCapacity != int.MaxValue && checked(firstVertex + vertexCount) > _vertexCapacity)
            throw new InvalidOperationException($"Vertex draw requires {checked(firstVertex + vertexCount)} elements but the smallest bound vertex slice contains {_vertexCapacity} elements.");
        if (_instanceCapacity != int.MaxValue && instanceCount > _instanceCapacity)
            throw new InvalidOperationException($"Instanced draw requires {instanceCount} elements but the smallest bound instance slice contains {_instanceCapacity} elements.");
    }

    private void ValidateInstanceRanges(int instanceCount)
    {
        if (_instanceCapacity != int.MaxValue && instanceCount > _instanceCapacity)
            throw new InvalidOperationException($"Instanced draw requires {instanceCount} elements but the smallest bound instance slice contains {_instanceCapacity} elements.");
    }

    private static bool BindingLayoutMatches(RhiRecordingBindingKey2D[] actual, RhiRecordingBindingKey2D[] required)
    {
        if (actual.Length != required.Length) return false;
        for (var index = 0; index < actual.Length; index++)
            if (actual[index] != required[index]) return false;
        return true;
    }

    private void RecomputeDrawCapacities(RhiRenderPipelineRecordingMetadata2D pipeline)
    {
        var vertexCapacity = int.MaxValue;
        var instanceCapacity = int.MaxValue;
        foreach (var layout in pipeline.Layouts)
        {
            if ((uint)layout.Slot >= (uint)_vertexBufferBound.Length || !_vertexBufferBound[layout.Slot]) continue;
            var capacity = _vertexElementCapacity[layout.Slot];
            if (layout.StepMode == RhiVertexStepMode2D.Instance) instanceCapacity = Math.Min(instanceCapacity, capacity);
            else vertexCapacity = Math.Min(vertexCapacity, capacity);
        }
        _vertexCapacity = pipeline.HasVertexStep ? vertexCapacity : int.MaxValue;
        _instanceCapacity = pipeline.HasInstanceStep ? instanceCapacity : int.MaxValue;
    }

    private void RequireDrawState(bool indexed)
    {
        RequirePass();
        var pipeline = _pipelineMetadata ?? throw new InvalidOperationException("A render pipeline must be bound before drawing.");
        if (_missingVertexBindings != 0)
            throw new InvalidOperationException($"The active pipeline has {_missingVertexBindings} unbound vertex-buffer slot(s).");
        if (pipeline.RequiresBindGroup && !_bindGroup.IsValid)
            throw new InvalidOperationException("The active pipeline requires a bind group before drawing.");
        if (indexed && !_indexBuffer.Buffer.IsValid) throw new InvalidOperationException("An index buffer must be bound before DrawIndexed.");
    }

    private void AddCommand(in RhiCommand2D command)
    {
        if (_commandCount == _commands.Length)
            Array.Resize(ref _commands, checked(_commands.Length * 2));
        _commands[_commandCount++] = command;
    }

    private void AddReference(RhiResourceHandle2D handle)
    {
        if (!handle.IsValid) return;
        EnsureReferenceMarkCapacity(checked(handle.Id + 1));
        if (_referenceMarks[handle.Id] == _referenceEpoch) return;
        _referenceMarks[handle.Id] = _referenceEpoch;
        if (_referenceCount == _references.Length)
            Array.Resize(ref _references, checked(_references.Length * 2));
        _references[_referenceCount++] = handle;
    }

    private void EnsureReferenceMarkCapacity(int capacity)
    {
        if (_referenceMarks.Length >= capacity) return;
        var next = _referenceMarks.Length;
        while (next < capacity) next = checked(next * 2);
        Array.Resize(ref _referenceMarks, next);
    }

    private void EnsureVertexSlotCapacity(int capacity)
    {
        if (_vertexBuffers.Length >= capacity) return;
        var next = _vertexBuffers.Length;
        while (next < capacity) next = checked(next * 2);
        Array.Resize(ref _vertexBuffers, next);
        Array.Resize(ref _vertexBufferBound, next);
        Array.Resize(ref _vertexElementCapacity, next);
    }

    private void ClearVertexBindings()
    {
        if (_vertexBufferHighWater > 0)
        {
            Array.Clear(_vertexBufferBound, 0, _vertexBufferHighWater);
            Array.Clear(_vertexElementCapacity, 0, _vertexBufferHighWater);
        }
        _vertexBufferHighWater = 0;
    }

    private void ResetPassBindings()
    {
        _pipeline = default;
        _pipelineMetadata = null;
        _missingVertexBindings = 0;
        _vertexCapacity = int.MaxValue;
        _instanceCapacity = int.MaxValue;
        _bindGroup = default;
        ClearVertexBindings();
        _indexBuffer = default;
        _viewport = null;
        _scissor = null;
        _scissorEnabled = false;
        _blendConstant = ColorRgba2D.Transparent;
        _stencilReference = 0;
        _transformFeedbackBuffer = default;
        _transformFeedbackActive = false;
    }

    private void RequirePass()
    {
        ThrowIfFinished();
        if (!_passActive) throw new InvalidOperationException("A render pass must be active.");
    }

    private void ThrowIfFinished()
    {
        if (_finished) throw new InvalidOperationException("The command encoder has already been finished. Call Reset() before recording another command buffer.");
    }
}

/// <summary>Stack-only render-pass facade; using it does not allocate a managed object.</summary>
public ref struct RhiRenderPassEncoder2D
{
    private RhiCommandEncoder2D? _owner;
    private readonly bool _ownsPass;

    internal RhiRenderPassEncoder2D(RhiCommandEncoder2D owner, bool ownsPass)
    {
        _owner = owner;
        _ownsPass = ownsPass;
    }

    public void SetPipeline(RhiResourceHandle2D pipeline) => Owner.SetPipeline(pipeline);
    public void SetViewport(RhiViewport2D viewport) => Owner.SetViewport(viewport);
    public void SetScissorRect(RhiScissorRect2D scissor) => Owner.SetScissorRect(scissor);
    public void DisableScissor() => Owner.DisableScissor();
    public void SetBlendConstant(ColorRgba2D color) => Owner.SetBlendConstant(color);
    public void SetStencilReference(uint reference) => Owner.SetStencilReference(reference);
    public void SetVertexBuffer(int slot, RhiResourceHandle2D buffer, int offset, int size) => Owner.SetVertexBuffer(slot, buffer, offset, size);
    public void SetIndexBuffer(RhiResourceHandle2D buffer, RhiIndexFormat2D format, int offset, int size) => Owner.SetIndexBuffer(buffer, format, offset, size);
    public void SetBindGroup(RhiResourceHandle2D bindGroup) => Owner.SetBindGroup(bindGroup);
    public void SetTransformFeedbackBuffer(RhiResourceHandle2D buffer, int offset, int size) => Owner.SetTransformFeedbackBuffer(buffer, offset, size);
    public void BeginTransformFeedback() => Owner.BeginTransformFeedback();
    public void EndTransformFeedback() => Owner.EndTransformFeedback();
    public void Draw(int vertexCount, int instanceCount = 1, int firstVertex = 0, int firstInstance = 0) => Owner.Draw(vertexCount, instanceCount, firstVertex, firstInstance);
    public void DrawIndexed(int indexCount, int instanceCount = 1, int firstIndex = 0, int baseVertex = 0, int firstInstance = 0) => Owner.DrawIndexed(indexCount, instanceCount, firstIndex, baseVertex, firstInstance);

    public void Dispose()
    {
        var owner = _owner;
        _owner = null;
        if (_ownsPass) owner?.EndRenderPass();
    }

    private RhiCommandEncoder2D Owner => _owner ?? throw new ObjectDisposedException(nameof(RhiRenderPassEncoder2D));
}

internal enum RhiCommandKind2D : byte
{
    BeginRenderPass = 1,
    EndRenderPass = 2,
    SetPipeline = 3,
    SetViewport = 4,
    SetScissorRect = 5,
    DisableScissor = 6,
    SetBlendConstant = 7,
    SetStencilReference = 8,
    SetVertexBuffer = 9,
    SetIndexBuffer = 10,
    SetBindGroup = 11,
    Draw = 12,
    DrawIndexed = 13,
    CopyBuffer = 14,
    GenerateMipmaps = 15,
    SetTransformFeedbackBuffer = 16,
    BeginTransformFeedback = 17,
    EndTransformFeedback = 18,
    ResolveTexture = 19
}

/// <summary>
/// Typed command payload. Deliberately avoids object payloads/boxing. The wider value type is
/// cheaper than allocating one boxed payload per command and remains cache-friendly at 2D pass sizes.
/// </summary>
internal readonly struct RhiCommand2D
{
    private RhiCommand2D(
        RhiCommandKind2D kind,
        RhiRenderPassDescriptor2D renderPass = default,
        RhiResourceHandle2D handle0 = default,
        RhiResourceHandle2D handle1 = default,
        RhiBufferSlice2D slice = default,
        RhiViewport2D viewport = default,
        RhiScissorRect2D scissor = default,
        ColorRgba2D color = default,
        RhiIndexFormat2D indexFormat = default,
        int i0 = 0,
        int i1 = 0,
        int i2 = 0,
        int i3 = 0,
        int i4 = 0,
        uint u0 = 0)
    {
        Kind = kind;
        RenderPass = renderPass;
        Handle0 = handle0;
        Handle1 = handle1;
        Slice = slice;
        Viewport = viewport;
        Scissor = scissor;
        Color = color;
        IndexFormat = indexFormat;
        I0 = i0;
        I1 = i1;
        I2 = i2;
        I3 = i3;
        I4 = i4;
        U0 = u0;
    }

    public RhiCommandKind2D Kind { get; }
    public RhiRenderPassDescriptor2D RenderPass { get; }
    public RhiResourceHandle2D Handle0 { get; }
    public RhiResourceHandle2D Handle1 { get; }
    public RhiBufferSlice2D Slice { get; }
    public RhiViewport2D Viewport { get; }
    public RhiScissorRect2D Scissor { get; }
    public ColorRgba2D Color { get; }
    public RhiIndexFormat2D IndexFormat { get; }
    public int I0 { get; }
    public int I1 { get; }
    public int I2 { get; }
    public int I3 { get; }
    public int I4 { get; }
    public uint U0 { get; }

    public static RhiCommand2D Empty(RhiCommandKind2D kind) => new(kind);
    public static RhiCommand2D BeginRenderPass(RhiRenderPassDescriptor2D descriptor) => new(RhiCommandKind2D.BeginRenderPass, renderPass: descriptor);
    public static RhiCommand2D Handle(RhiCommandKind2D kind, RhiResourceHandle2D handle) => new(kind, handle0: handle);
    public static RhiCommand2D ViewportCommand(RhiViewport2D viewport) => new(RhiCommandKind2D.SetViewport, viewport: viewport);
    public static RhiCommand2D ScissorCommand(RhiScissorRect2D scissor) => new(RhiCommandKind2D.SetScissorRect, scissor: scissor);
    public static RhiCommand2D ColorCommand(ColorRgba2D color) => new(RhiCommandKind2D.SetBlendConstant, color: color);
    public static RhiCommand2D UIntCommand(RhiCommandKind2D kind, uint value) => new(kind, u0: value);
    public static RhiCommand2D VertexBuffer(int slot, RhiBufferSlice2D slice) => new(RhiCommandKind2D.SetVertexBuffer, slice: slice, i0: slot);
    public static RhiCommand2D IndexBuffer(RhiBufferSlice2D slice, RhiIndexFormat2D format) => new(RhiCommandKind2D.SetIndexBuffer, slice: slice, indexFormat: format);
    public static RhiCommand2D Draw(int vertexCount, int instanceCount, int firstVertex, int firstInstance)
        => new(RhiCommandKind2D.Draw, i0: vertexCount, i1: instanceCount, i2: firstVertex, i3: firstInstance);
    public static RhiCommand2D DrawIndexed(int indexCount, int instanceCount, int firstIndex, int baseVertex, int firstInstance)
        => new(RhiCommandKind2D.DrawIndexed, i0: indexCount, i1: instanceCount, i2: firstIndex, i3: baseVertex, i4: firstInstance);
    public static RhiCommand2D CopyBuffer(RhiResourceHandle2D source, int sourceOffset, RhiResourceHandle2D destination, int destinationOffset, int size)
        => new(RhiCommandKind2D.CopyBuffer, handle0: source, handle1: destination, i0: sourceOffset, i1: destinationOffset, i2: size);
    public static RhiCommand2D TransformFeedbackBuffer(RhiBufferSlice2D slice)
        => new(RhiCommandKind2D.SetTransformFeedbackBuffer, slice: slice);
    public static RhiCommand2D ResolveTexture(RhiResourceHandle2D source, RhiResourceHandle2D destination)
        => new(RhiCommandKind2D.ResolveTexture, handle0: source, handle1: destination);
}

internal readonly record struct RhiSetVertexBufferCommand2D(int Slot, RhiBufferSlice2D Slice);
internal readonly record struct RhiSetIndexBufferCommand2D(RhiBufferSlice2D Slice, RhiIndexFormat2D Format);
internal readonly record struct RhiDrawCommand2D(int VertexCount, int InstanceCount, int FirstVertex, int FirstInstance);
internal readonly record struct RhiDrawIndexedCommand2D(int IndexCount, int InstanceCount, int FirstIndex, int BaseVertex, int FirstInstance);
internal readonly record struct RhiCopyBufferCommand2D(RhiResourceHandle2D Source, int SourceOffset, RhiResourceHandle2D Destination, int DestinationOffset, int Size);

/// <summary>
/// Non-owning view over a finished reusable encoder. Submit it synchronously before Reset() is called.
/// </summary>
public readonly struct RhiCommandBuffer2D
{
    private readonly RhiCommand2D[]? _commands;
    private readonly RhiResourceHandle2D[]? _references;
    private readonly int _commandCount;
    private readonly int _referenceCount;

    internal RhiCommandBuffer2D(
        RhiCommand2D[] commands,
        int commandCount,
        RhiResourceHandle2D[] references,
        int referenceCount,
        int drawCallCount,
        int renderPassCount,
        int pipelineBindCount,
        int bindGroupBindCount)
    {
        _commands = commands;
        _references = references;
        _commandCount = commandCount;
        _referenceCount = referenceCount;
        DrawCallCount = drawCallCount;
        RenderPassCount = renderPassCount;
        PipelineBindCount = pipelineBindCount;
        BindGroupBindCount = bindGroupBindCount;
    }

    internal ReadOnlySpan<RhiCommand2D> Commands => (_commands ?? Array.Empty<RhiCommand2D>()).AsSpan(0, _commandCount);
    internal ReadOnlySpan<RhiResourceHandle2D> ReferencedResources => (_references ?? Array.Empty<RhiResourceHandle2D>()).AsSpan(0, _referenceCount);
    public int CommandCount => _commandCount;
    public int DrawCallCount { get; }
    public int RenderPassCount { get; }
    public int PipelineBindCount { get; }
    public int BindGroupBindCount { get; }
}
