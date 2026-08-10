using System.Buffers.Binary;
using System.Text;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Backends.WebGL;

internal sealed class WebGlRhiPacketWriter2D
{
    internal const uint Magic = 0x32494852;
    internal const ushort Version = 6;
    private const ushort FlagFullSnapshot = 1;
    private const ushort FlagGpuTiming = 2;
    private const ushort FlagRetirementFence = 4;
    private const ushort FlagReuseCommandStream = 8;
    private const ushort FlagDefineCommandStream = 16;
    private const int CommandStreamCacheSize = 8;

    private readonly CachedCommandStream[] _commandStreams = Enumerable.Range(0, CommandStreamCacheSize).Select(static _ => new CachedCommandStream()).ToArray();
    private byte[] _buffer = new byte[4096];
    private int _position;
    private int _nextCommandStreamSlot;

    public bool LastCommandStreamReused { get; private set; }

    public void ResetCommandCache()
    {
        foreach (var stream in _commandStreams) stream.Count = 0;
        _nextCommandStreamSlot = 0;
        LastCommandStreamReused = false;
    }

    public byte[] Write(
        RhiRegistryDelta2D delta,
        RhiCommandBuffer2D commandBuffer,
        long submissionFence,
        bool enableGpuTiming,
        bool requireRetirementFence,
        out int packetLength,
        out long uploadedBytes)
    {
        _position = 0;
        uploadedBytes = 0;
        var commandFingerprint = ComputeCommandFingerprint(commandBuffer.Commands);
        var commandCacheSlot = FindCachedCommandStream(commandBuffer.Commands, commandFingerprint);
        LastCommandStreamReused = commandCacheSlot >= 0 && commandBuffer.CommandCount != 0;
        if (commandBuffer.CommandCount != 0 && commandCacheSlot < 0)
            commandCacheSlot = _nextCommandStreamSlot++ % CommandStreamCacheSize;

        WriteUInt32(Magic);
        WriteUInt16(Version);
        var flags = (ushort)0;
        if (delta.IsFullSnapshot) flags |= FlagFullSnapshot;
        if (enableGpuTiming) flags |= FlagGpuTiming;
        if (requireRetirementFence) flags |= FlagRetirementFence;
        if (LastCommandStreamReused) flags |= FlagReuseCommandStream;
        else if (commandBuffer.CommandCount != 0) flags |= FlagDefineCommandStream;
        WriteUInt16(flags);
        WriteInt32(delta.ChangeCount);
        WriteInt32(commandBuffer.CommandCount);
        WriteInt64(delta.EndSerial);
        WriteInt64(submissionFence);
        WriteInt32(commandCacheSlot);
        var changes = delta.Changes;
        for (var changeIndex = 0; changeIndex < changes.Count; changeIndex++)
        {
            ref readonly var change = ref changes[changeIndex];
            WriteChange(in change, ref uploadedBytes);
        }
        if (!LastCommandStreamReused)
        {
            foreach (var command in commandBuffer.Commands) WriteCommand(command);
            if (commandBuffer.CommandCount != 0) StoreCommandStream(commandCacheSlot, commandBuffer.Commands, commandFingerprint);
        }
        packetLength = _position;
        // Keep the geometric high-water buffer. JavaScript receives packetLength and never parses the unused tail.
        // This deliberately favors allocation/CPU stability over exact-capacity byte[] churn when dirty ranges cause
        // packet sizes to fluctuate from frame to frame. The buffer grows only when a new packet high-water mark is hit.
        return _buffer;
    }

    private int FindCachedCommandStream(ReadOnlySpan<RhiCommand2D> commands, int fingerprint)
    {
        if (commands.IsEmpty) return -1;
        for (var slot = 0; slot < _commandStreams.Length; slot++)
        {
            var cached = _commandStreams[slot];
            if (cached.Count != commands.Length || cached.Fingerprint != fingerprint) continue;
            var equal = true;
            for (var index = 0; index < commands.Length; index++)
            {
                if (CommandTransportEquals(in cached.Commands[index], in commands[index])) continue;
                equal = false;
                break;
            }
            if (equal) return slot;
        }
        return -1;
    }

    private void StoreCommandStream(int slot, ReadOnlySpan<RhiCommand2D> commands, int fingerprint)
    {
        var cached = _commandStreams[slot];
        if (cached.Commands.Length < commands.Length)
        {
            var capacity = Math.Max(16, cached.Commands.Length);
            while (capacity < commands.Length) capacity = checked(capacity * 2);
            Array.Resize(ref cached.Commands, capacity);
        }
        commands.CopyTo(cached.Commands);
        cached.Count = commands.Length;
        cached.Fingerprint = fingerprint;
    }

    private static int ComputeCommandFingerprint(ReadOnlySpan<RhiCommand2D> commands)
    {
        var hash = new HashCode();
        hash.Add(commands.Length);
        for (var index = 0; index < commands.Length; index++)
        {
            ref readonly var command = ref commands[index];
            hash.Add((byte)command.Kind);
            hash.Add(command.RenderPass.RenderTarget);
            hash.Add(command.RenderPass.ColorLoadOperation);
            hash.Add(command.RenderPass.ColorStoreOperation);
            hash.Add(command.RenderPass.ClearColor);
            hash.Add(command.RenderPass.DepthStencilLoadOperation);
            hash.Add(command.RenderPass.DepthStencilStoreOperation);
            hash.Add(command.RenderPass.ClearDepth);
            hash.Add(command.RenderPass.ClearStencil);
            hash.Add(command.Handle0);
            hash.Add(command.Handle1);
            hash.Add(command.Slice);
            hash.Add(command.Viewport);
            hash.Add(command.Scissor);
            hash.Add(command.Color);
            hash.Add(command.IndexFormat);
            hash.Add(command.I0); hash.Add(command.I1); hash.Add(command.I2); hash.Add(command.I3); hash.Add(command.I4); hash.Add(command.U0);
        }
        return hash.ToHashCode();
    }

    private static bool CommandTransportEquals(in RhiCommand2D left, in RhiCommand2D right)
    {
        if (left.Kind != right.Kind) return false;
        return left.Kind switch
        {
            RhiCommandKind2D.BeginRenderPass =>
                left.RenderPass.RenderTarget == right.RenderPass.RenderTarget &&
                left.RenderPass.ColorLoadOperation == right.RenderPass.ColorLoadOperation &&
                left.RenderPass.ColorStoreOperation == right.RenderPass.ColorStoreOperation &&
                left.RenderPass.ClearColor == right.RenderPass.ClearColor &&
                left.RenderPass.DepthStencilLoadOperation == right.RenderPass.DepthStencilLoadOperation &&
                left.RenderPass.DepthStencilStoreOperation == right.RenderPass.DepthStencilStoreOperation &&
                left.RenderPass.ClearDepth == right.RenderPass.ClearDepth &&
                left.RenderPass.ClearStencil == right.RenderPass.ClearStencil,
            RhiCommandKind2D.EndRenderPass or RhiCommandKind2D.DisableScissor or
                RhiCommandKind2D.BeginTransformFeedback or RhiCommandKind2D.EndTransformFeedback => true,
            RhiCommandKind2D.SetPipeline or RhiCommandKind2D.SetBindGroup or RhiCommandKind2D.GenerateMipmaps => left.Handle0 == right.Handle0,
            RhiCommandKind2D.ResolveTexture => left.Handle0 == right.Handle0 && left.Handle1 == right.Handle1,
            RhiCommandKind2D.SetTransformFeedbackBuffer => left.Slice == right.Slice,
            RhiCommandKind2D.SetViewport => left.Viewport == right.Viewport,
            RhiCommandKind2D.SetScissorRect => left.Scissor == right.Scissor,
            RhiCommandKind2D.SetBlendConstant => left.Color == right.Color,
            RhiCommandKind2D.SetStencilReference => left.U0 == right.U0,
            RhiCommandKind2D.SetVertexBuffer => left.I0 == right.I0 && left.Slice == right.Slice,
            RhiCommandKind2D.SetIndexBuffer => left.Slice == right.Slice && left.IndexFormat == right.IndexFormat,
            RhiCommandKind2D.Draw => left.I0 == right.I0 && left.I1 == right.I1 && left.I2 == right.I2 && left.I3 == right.I3,
            RhiCommandKind2D.DrawIndexed => left.I0 == right.I0 && left.I1 == right.I1 && left.I2 == right.I2 && left.I3 == right.I3 && left.I4 == right.I4,
            RhiCommandKind2D.CopyBuffer => left.Handle0 == right.Handle0 && left.I0 == right.I0 && left.Handle1 == right.Handle1 && left.I1 == right.I1 && left.I2 == right.I2,
            _ => false
        };
    }

    private void WriteChange(in RhiRegistryChange2D change, ref long uploadedBytes)
    {
        WriteByte((byte)change.Kind);
        WriteByte((byte)change.Handle.Kind);
        WriteUInt16(0);
        WriteInt32(change.Handle.Id);
        WriteInt32(change.Handle.Generation);
        switch (change.Kind)
        {
            case RhiRegistryChangeKind2D.Create:
                WriteCreate(change.Handle.Kind, change.CreatePayload, ref uploadedBytes);
                break;
            case RhiRegistryChangeKind2D.UpdateBuffer:
                var buffer = change.BufferUpdate;
                WriteInt32(buffer.Offset);
                WriteBytes(buffer.Data);
                uploadedBytes += buffer.Length;
                break;
            case RhiRegistryChangeKind2D.UpdateTexture:
                var texture = change.TextureUpdate;
                WriteInt32(texture.Layer);
                WriteInt32(texture.MipLevel);
                WriteInt32(texture.X);
                WriteInt32(texture.Y);
                WriteInt32(texture.Width);
                WriteInt32(texture.Height);
                WriteInt32(texture.TightRowPitch);
                WriteStridedBytes(texture.Source, texture.SourceOffset, texture.SourceRowPitch, texture.TightRowPitch, texture.Height);
                uploadedBytes += texture.DataLength;
                break;
            case RhiRegistryChangeKind2D.Destroy:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change.Kind));
        }
    }

    private void WriteCreate(RhiResourceKind2D kind, RhiResourceCreate2D create, ref long uploadedBytes)
    {
        switch (kind)
        {
            case RhiResourceKind2D.Buffer:
                var buffer = (RhiBufferDescriptor2D)create.Descriptor;
                WriteInt32(buffer.SizeInBytes);
                WriteUInt32((uint)buffer.Usage);
                WriteString(buffer.Label);
                WriteBytes(create.Data);
                uploadedBytes += create.Length;
                break;
            case RhiResourceKind2D.Texture:
                var texture = (RhiTextureDescriptor2D)create.Descriptor;
                WriteByte((byte)texture.Dimension);
                WriteByte((byte)texture.Format);
                WriteUInt16((ushort)texture.ArrayLayers);
                WriteUInt16((ushort)texture.MipLevels);
                WriteUInt16((ushort)texture.SampleCount);
                WriteUInt32((uint)texture.Usage);
                WriteInt32(texture.Width);
                WriteInt32(texture.Height);
                WriteString(texture.Label);
                WriteBytes(create.Data);
                uploadedBytes += create.Length;
                break;
            case RhiResourceKind2D.Sampler:
                var sampler = (RhiSamplerDescriptor2D)create.Descriptor;
                WriteByte((byte)sampler.MinFilter);
                WriteByte((byte)sampler.MagFilter);
                WriteByte((byte)sampler.MipmapFilter);
                WriteByte((byte)sampler.AddressU);
                WriteByte((byte)sampler.AddressV);
                WriteByte((byte)sampler.AddressW);
                WriteFloat(sampler.MaximumAnisotropy);
                WriteString(sampler.Label);
                break;
            case RhiResourceKind2D.ShaderModule:
                var shader = (RhiShaderModuleDescriptor2D)create.Descriptor;
                WriteByte((byte)shader.Stage);
                WriteString(shader.Label);
                WriteString(shader.GlslEs300Source);
                break;
            case RhiResourceKind2D.RenderPipeline:
                WritePipeline((RhiRenderPipelineDescriptor2D)create.Descriptor);
                break;
            case RhiResourceKind2D.BindGroup:
                WriteBindGroup((RhiBindGroupDescriptor2D)create.Descriptor);
                break;
            case RhiResourceKind2D.RenderTarget:
                WriteRenderTarget((RhiRenderTargetDescriptor2D)create.Descriptor);
                break;
            default:
                throw new NotSupportedException($"Unsupported WebGL RHI resource kind {kind}.");
        }
    }

    private void WritePipeline(RhiRenderPipelineDescriptor2D descriptor)
    {
        WriteHandle(descriptor.VertexShader);
        WriteHandle(descriptor.FragmentShader);
        WriteByte((byte)descriptor.Topology);
        WriteByte((byte)descriptor.CullMode);
        WriteByte((byte)descriptor.FrontFace);
        WriteByte((byte)descriptor.ColorWriteMask);
        WriteByte((byte)descriptor.ColorFormat);
        WriteByte(descriptor.DepthStencilFormat is { } depth ? (byte)depth : (byte)0);
        WriteByte(descriptor.Blend.Enabled ? (byte)1 : (byte)0);
        WriteByte((byte)descriptor.Blend.Color.SourceFactor);
        WriteByte((byte)descriptor.Blend.Color.DestinationFactor);
        WriteByte((byte)descriptor.Blend.Color.Operation);
        WriteByte((byte)descriptor.Blend.Alpha.SourceFactor);
        WriteByte((byte)descriptor.Blend.Alpha.DestinationFactor);
        WriteByte((byte)descriptor.Blend.Alpha.Operation);
        var depthStencil = descriptor.DepthStencil;
        WriteByte(depthStencil.DepthTestEnabled ? (byte)1 : (byte)0);
        WriteByte(depthStencil.DepthWriteEnabled ? (byte)1 : (byte)0);
        WriteByte((byte)depthStencil.DepthCompare);
        WriteByte(depthStencil.StencilEnabled ? (byte)1 : (byte)0);
        WriteStencilFace(depthStencil.Front);
        WriteStencilFace(depthStencil.Back);
        WriteUInt32(depthStencil.StencilReadMask);
        WriteUInt32(depthStencil.StencilWriteMask);
        WriteInt32(descriptor.VertexBuffers.Length);
        foreach (var layout in descriptor.VertexBuffers)
        {
            WriteInt32(layout.Slot);
            WriteInt32(layout.Stride);
            WriteByte((byte)layout.StepMode);
            WriteInt32(layout.Attributes.Length);
            foreach (var attribute in layout.Attributes)
            {
                WriteString(attribute.Name);
                WriteInt32(attribute.ShaderLocation);
                WriteByte((byte)attribute.Format);
                WriteInt32(attribute.Offset);
            }
        }
        WriteInt32(descriptor.Bindings.Length);
        foreach (var binding in descriptor.Bindings)
        {
            WriteInt32(binding.Binding);
            WriteByte((byte)binding.Kind);
            WriteByte((byte)binding.Visibility);
            WriteString(binding.Name);
        }
        WriteInt32(descriptor.TransformFeedbackVaryings.Length);
        foreach (var varying in descriptor.TransformFeedbackVaryings) WriteString(varying);
        WriteString(descriptor.Label);
    }

    private void WriteStencilFace(RhiStencilFaceState2D face)
    {
        WriteByte((byte)face.Compare);
        WriteByte((byte)face.FailOperation);
        WriteByte((byte)face.DepthFailOperation);
        WriteByte((byte)face.PassOperation);
    }

    private void WriteBindGroup(RhiBindGroupDescriptor2D descriptor)
    {
        WriteInt32(descriptor.Textures.Length);
        foreach (var texture in descriptor.Textures)
        {
            WriteInt32(texture.Binding);
            WriteHandle(texture.Texture);
            WriteHandle(texture.Sampler);
        }
        WriteInt32(descriptor.UniformBuffers.Length);
        foreach (var buffer in descriptor.UniformBuffers)
        {
            WriteInt32(buffer.Binding);
            WriteHandle(buffer.Buffer);
            WriteInt32(buffer.Offset);
            WriteInt32(buffer.Size);
        }
        WriteString(descriptor.Label);
    }

    private void WriteRenderTarget(RhiRenderTargetDescriptor2D descriptor)
    {
        WriteHandle(descriptor.ColorTexture);
        WriteHandle(descriptor.DepthStencilTexture);
        WriteInt32(descriptor.ColorLayer);
        WriteInt32(descriptor.DepthStencilLayer);
        WriteString(descriptor.Label);
    }

    private void WriteCommand(RhiCommand2D command)
    {
        WriteByte((byte)command.Kind);
        switch (command.Kind)
        {
            case RhiCommandKind2D.BeginRenderPass:
                var pass = command.RenderPass;
                WriteHandle(pass.RenderTarget);
                WriteByte((byte)pass.ColorLoadOperation);
                WriteByte((byte)pass.ColorStoreOperation);
                WriteFloat(pass.ClearColor.R);
                WriteFloat(pass.ClearColor.G);
                WriteFloat(pass.ClearColor.B);
                WriteFloat(pass.ClearColor.A);
                WriteByte((byte)pass.DepthStencilLoadOperation);
                WriteByte((byte)pass.DepthStencilStoreOperation);
                WriteFloat(pass.ClearDepth);
                WriteUInt32(pass.ClearStencil);
                // Pass labels are managed diagnostics metadata; the JS executor does not consume them.
                break;
            case RhiCommandKind2D.EndRenderPass:
            case RhiCommandKind2D.DisableScissor:
                break;
            case RhiCommandKind2D.SetPipeline:
            case RhiCommandKind2D.SetBindGroup:
            case RhiCommandKind2D.GenerateMipmaps:
                WriteHandle(command.Handle0);
                break;
            case RhiCommandKind2D.ResolveTexture:
                WriteHandle(command.Handle0);
                WriteHandle(command.Handle1);
                break;
            case RhiCommandKind2D.SetTransformFeedbackBuffer:
                WriteHandle(command.Slice.Buffer);
                WriteInt32(command.Slice.Offset);
                WriteInt32(command.Slice.Size);
                break;
            case RhiCommandKind2D.BeginTransformFeedback:
            case RhiCommandKind2D.EndTransformFeedback:
                break;
            case RhiCommandKind2D.SetViewport:
                var viewport = command.Viewport;
                WriteFloat(viewport.X);
                WriteFloat(viewport.Y);
                WriteFloat(viewport.Width);
                WriteFloat(viewport.Height);
                WriteFloat(viewport.MinimumDepth);
                WriteFloat(viewport.MaximumDepth);
                break;
            case RhiCommandKind2D.SetScissorRect:
                var scissor = command.Scissor;
                WriteInt32(scissor.X);
                WriteInt32(scissor.Y);
                WriteInt32(scissor.Width);
                WriteInt32(scissor.Height);
                break;
            case RhiCommandKind2D.SetBlendConstant:
                var color = command.Color;
                WriteFloat(color.R);
                WriteFloat(color.G);
                WriteFloat(color.B);
                WriteFloat(color.A);
                break;
            case RhiCommandKind2D.SetStencilReference:
                WriteUInt32(command.U0);
                break;
            case RhiCommandKind2D.SetVertexBuffer:
                WriteInt32(command.I0);
                WriteHandle(command.Slice.Buffer);
                WriteInt32(command.Slice.Offset);
                WriteInt32(command.Slice.Size);
                break;
            case RhiCommandKind2D.SetIndexBuffer:
                WriteHandle(command.Slice.Buffer);
                WriteByte((byte)command.IndexFormat);
                WriteInt32(command.Slice.Offset);
                WriteInt32(command.Slice.Size);
                break;
            case RhiCommandKind2D.Draw:
                WriteInt32(command.I0);
                WriteInt32(command.I1);
                WriteInt32(command.I2);
                WriteInt32(command.I3);
                break;
            case RhiCommandKind2D.DrawIndexed:
                WriteInt32(command.I0);
                WriteInt32(command.I1);
                WriteInt32(command.I2);
                WriteInt32(command.I3);
                WriteInt32(command.I4);
                break;
            case RhiCommandKind2D.CopyBuffer:
                WriteHandle(command.Handle0);
                WriteInt32(command.I0);
                WriteHandle(command.Handle1);
                WriteInt32(command.I1);
                WriteInt32(command.I2);
                break;
            default:
                throw new NotSupportedException($"Unsupported WebGL RHI command {command.Kind}.");
        }
    }

    private void WriteHandle(RhiResourceHandle2D handle)
    {
        WriteInt32(handle.Id);
        WriteInt32(handle.Generation);
        WriteByte((byte)handle.Kind);
    }

    private void WriteBytes(byte[] data) => WriteBytes(data.AsSpan());

    private void WriteBytes(ReadOnlySpan<byte> data)
    {
        WriteInt32(data.Length);
        WriteRaw(data);
    }


    private void WriteStridedBytes(byte[] source, int sourceOffset, int sourceRowPitch, int rowBytes, int rowCount)
    {
        if (sourceOffset < 0 || sourceRowPitch < rowBytes || rowBytes < 0 || rowCount < 0)
            throw new ArgumentOutOfRangeException(nameof(sourceOffset));
        var total = checked(rowBytes * rowCount);
        if (rowCount != 0 && checked(sourceOffset + (rowCount - 1) * sourceRowPitch + rowBytes) > source.Length)
            throw new ArgumentException("Strided source exceeds its immutable upload payload.", nameof(source));
        WriteInt32(total);
        Ensure(total);
        if (sourceRowPitch == rowBytes)
        {
            source.AsSpan(sourceOffset, total).CopyTo(_buffer.AsSpan(_position, total));
            _position += total;
            return;
        }
        for (var row = 0; row < rowCount; row++)
        {
            source.AsSpan(sourceOffset + row * sourceRowPitch, rowBytes)
                .CopyTo(_buffer.AsSpan(_position, rowBytes));
            _position += rowBytes;
        }
    }

    private void WriteString(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            WriteInt32(0);
            return;
        }
        var byteCount = Encoding.UTF8.GetByteCount(value);
        WriteInt32(byteCount);
        Ensure(byteCount);
        Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_position, byteCount));
        _position += byteCount;
    }

    private void WriteByte(byte value)
    {
        Ensure(1);
        _buffer[_position++] = value;
    }

    private void WriteUInt16(ushort value)
    {
        Ensure(2);
        BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_position, 2), value);
        _position += 2;
    }

    private void WriteInt32(int value)
    {
        Ensure(4);
        BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
        _position += 4;
    }

    private void WriteUInt32(uint value)
    {
        Ensure(4);
        BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_position, 4), value);
        _position += 4;
    }

    private void WriteInt64(long value)
    {
        Ensure(8);
        BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_position, 8), value);
        _position += 8;
    }

    private void WriteFloat(float value) => WriteInt32(BitConverter.SingleToInt32Bits(value));

    private void WriteRaw(ReadOnlySpan<byte> data)
    {
        Ensure(data.Length);
        data.CopyTo(_buffer.AsSpan(_position, data.Length));
        _position += data.Length;
    }

    private void Ensure(int additional)
    {
        var required = checked(_position + additional);
        if (required <= _buffer.Length) return;
        var capacity = _buffer.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _buffer, capacity);
    }
    private sealed class CachedCommandStream
    {
        public RhiCommand2D[] Commands = Array.Empty<RhiCommand2D>();
        public int Count;
        public int Fingerprint;
    }

}
