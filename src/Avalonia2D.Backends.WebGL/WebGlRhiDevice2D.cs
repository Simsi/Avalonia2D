using System.Diagnostics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Backends.WebGL;

internal sealed class WebGlRhiDevice2D : IDisposable
{
    private readonly int _hostId;
    private readonly WebGlRhiPacketWriter2D _writer = new();
    private readonly RhiRegistryDeltaBuffer2D _deltaBuffer = new(256);
    private long _registrySerial;
    private long _submittedFence;
    private long _completedFence;
    private bool _forceFullSnapshot = true;
    private bool _disposed;

    public WebGlRhiDevice2D(int hostId)
    {
        if (hostId <= 0) throw new ArgumentOutOfRangeException(nameof(hostId));
        _hostId = hostId;
        var featureMask = checked((ulong)WebGlInterop2D.GetRhiFeatureMask(hostId));
        Capabilities = new RhiDeviceCapabilities2D(
            BackendKind2D.WebGl2Browser,
            EmptyFallback(WebGlInterop2D.GetRhiAdapterName(hostId), "WebGL2 adapter"),
            EmptyFallback(WebGlInterop2D.GetRhiApiVersion(hostId), "WebGL 2.0"),
            (RhiFeature2D)featureMask,
            new RhiDeviceLimits2D(
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 1), 4096),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 2), 256),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 3), 16),
                8,
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 4), 16),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 5), 12),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 6), 256),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 7), 4),
                PositiveOr(WebGlInterop2D.GetRhiLimit(hostId, 8), 1)));
        var required = RhiFeature2D.Instancing | RhiFeature2D.TextureArrays | RhiFeature2D.SamplerObjects |
            RhiFeature2D.RenderTargets | RhiFeature2D.DepthStencil | RhiFeature2D.DynamicBufferUpdates |
            RhiFeature2D.TextureSubregionUpdates | RhiFeature2D.GpuFences | RhiFeature2D.MultipleRenderPasses | RhiFeature2D.TransformFeedback |
            RhiFeature2D.MultisampleRenderTargets | RhiFeature2D.FramebufferResolve;
        Capabilities.Require(required, "Avalonia2D WebGL2 raster-RHI");
        EngineLog2D.Information("RHI.WebGL", $"Initialized {Capabilities.AdapterName}; API={Capabilities.ApiVersion}.");
    }

    public RhiDeviceCapabilities2D Capabilities { get; }

    public WebGlSubmissionOutcome2D Submit(RhiResourceRegistry2D registry, RhiCommandBuffer2D commandBuffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(registry);

        var phaseStart = Stopwatch.GetTimestamp();
        var delta = registry.CaptureSubmissionDelta(
            _registrySerial,
            _forceFullSnapshot,
            _deltaBuffer,
            commandBuffer.ReferencedResources);
        var registryDeltaMilliseconds = ElapsedMilliseconds(phaseStart);

        var requireRetirementFence = delta.IsFullSnapshot || ContainsDestroy(delta);
        var fence = requireRetirementFence ? checked(++_submittedFence) : _submittedFence;

        phaseStart = Stopwatch.GetTimestamp();
        var packet = _writer.Write(
            delta,
            commandBuffer,
            fence,
            EngineDiagnostics2D.GpuTimingEnabled,
            requireRetirementFence,
            out var packetLength,
            out var uploadedBytes);
        var backendPrepareMilliseconds = ElapsedMilliseconds(phaseStart);
        var commandStreamReused = _writer.LastCommandStreamReused;

        phaseStart = Stopwatch.GetTimestamp();
        double result;
        try
        {
            result = WebGlInterop2D.SubmitRhiPacket(_hostId, packet, packetLength);
        }
        catch
        {
            // Packet definition is optimistic on the managed side. If JavaScript faults while parsing
            // or executing it, neither side may assume that a retained command slot or resource delta
            // was committed. Re-synchronize explicitly on the next submit; never fall back to another renderer.
            _writer.ResetCommandCache();
            _forceFullSnapshot = true;
            _deltaBuffer.Release();
            throw;
        }
        var backendExecuteMilliseconds = ElapsedMilliseconds(phaseStart);
        if (result <= 0d)
        {
            // A zero result can occur before JavaScript parses the packet (hidden/lost surface).
            // Do not assume the managed and JS retained-command caches stayed synchronized.
            _writer.ResetCommandCache();
            // JS has consumed/copied the packet even when presentation reports failure. Preserve the
            // actual CPU/transport work in telemetry so the next presented-frame interval cannot hide
            // backpressure costs. The registry serial is intentionally NOT acknowledged here.
            _deltaBuffer.Release();
            var rejectedStatistics = new RhiSubmissionStatistics2D(
                commandBuffer.CommandCount,
                commandBuffer.RenderPassCount,
                commandBuffer.DrawCallCount,
                delta.ChangeCount,
                uploadedBytes,
                new RhiSubmissionFence2D(fence),
                new RhiSubmissionFence2D(_completedFence),
                registryDeltaMilliseconds,
                backendPrepareMilliseconds,
                backendExecuteMilliseconds,
                -1d,
                packetLength,
                backendPrepareMilliseconds,
                backendExecuteMilliseconds,
                commandBuffer.PipelineBindCount,
                commandBuffer.BindGroupBindCount,
                commandStreamReused ? 1 : 0);
            return new WebGlSubmissionOutcome2D(false, rejectedStatistics);
        }

        _completedFence = Math.Max(_completedFence, checked((long)result - 1));
        registry.AcknowledgeSubmission(delta.EndSerial);
        _registrySerial = delta.EndSerial;
        _forceFullSnapshot = false;
        // Packet encoding copied all upload bytes into the interop buffer. Do not pin RHI staging
        // until the next frame; this is particularly important for 1M-sprite warm-up uploads.
        _deltaBuffer.Release();
        var gpuMilliseconds = EngineDiagnostics2D.GpuTimingEnabled
            ? WebGlInterop2D.GetLastGpuMilliseconds(_hostId)
            : -1d;

        var statistics = new RhiSubmissionStatistics2D(
            commandBuffer.CommandCount,
            commandBuffer.RenderPassCount,
            commandBuffer.DrawCallCount,
            delta.ChangeCount,
            uploadedBytes,
            new RhiSubmissionFence2D(fence),
            new RhiSubmissionFence2D(_completedFence),
            registryDeltaMilliseconds,
            backendPrepareMilliseconds,
            backendExecuteMilliseconds,
            gpuMilliseconds,
            packetLength,
            backendPrepareMilliseconds,
            backendExecuteMilliseconds,
            commandBuffer.PipelineBindCount,
            commandBuffer.BindGroupBindCount,
            commandStreamReused ? 1 : 0);
        return new WebGlSubmissionOutcome2D(true, statistics);
    }

    private static bool ContainsDestroy(in RhiRegistryDelta2D delta)
    {
        var changes = delta.Changes;
        for (var index = 0; index < changes.Count; index++)
            if (changes[index].Kind == RhiRegistryChangeKind2D.Destroy)
                return true;
        return false;
    }

    public void ResetAfterContextRestore()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _registrySerial = 0;
        _completedFence = _submittedFence;
        _forceFullSnapshot = true;
        _writer.ResetCommandCache();
        EngineLog2D.Warning("RHI.WebGL", "Context restoration invalidated all JS-owned GPU resources; the next frame will submit a full registry snapshot.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _deltaBuffer.Release();
        EngineLog2D.Information("RHI.WebGL", "Managed WebGL RHI device disposed.");
    }

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    private static int PositiveOr(int value, int fallback) => value > 0 ? value : fallback;
    private static string EmptyFallback(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}

internal readonly record struct WebGlSubmissionOutcome2D(bool Presented, RhiSubmissionStatistics2D Statistics);
