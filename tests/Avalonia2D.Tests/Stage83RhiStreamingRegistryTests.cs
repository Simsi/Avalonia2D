using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class Stage83RhiStreamingRegistryTests
{
    [Fact]
    public void ExplicitRetainedBufferWritesCoalesceIntoOneCurrentRange()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            1024,
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
            residency: RhiResourceResidency2D.Retained));
        var baseline = resources.Serial;
        resources.WriteBuffer(buffer, 0, Enumerable.Repeat((byte)0x11, 32).ToArray());
        resources.WriteBuffer(buffer, 32, Enumerable.Repeat((byte)0x22, 32).ToArray());
        resources.WriteBuffer(buffer, 80, Enumerable.Repeat((byte)0x33, 16).ToArray());

        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureDelta(baseline, false, scratch);
        Assert.Equal(1, delta.ChangeCount);
        var update = delta.Changes[0].BufferUpdate;
        Assert.Equal(0, update.Offset);
        Assert.Equal(96, update.Length);
        Assert.Equal((byte)0x11, update.Data[0]);
        Assert.Equal((byte)0x22, update.Data[32]);
        Assert.Equal((byte)0, update.Data[64]);
        Assert.Equal((byte)0x33, update.Data[80]);
        Assert.True(resources.CaptureStatistics().CoalescedMutationCount >= 2);
        scratch.Release();
    }

    [Fact]
    public void AutomaticDynamicBufferIsStreamingAndHasNoFullManagedMirror()
    {
        using var resources = new RhiResourceRegistry2D();
        var initial = Enumerable.Repeat((byte)7, 4096).ToArray();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            4096, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination), initial);

        var beforeAck = resources.CaptureStatistics();
        Assert.Equal(0, beforeAck.RetainedCpuBytes);
        Assert.Equal(1, beforeAck.StreamingResources);
        Assert.Equal(4096, beforeAck.BootstrapCpuBytes);

        var scratch = new RhiRegistryDeltaBuffer2D();
        var submitted = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        resources.AcknowledgeSubmission(submitted.EndSerial);
        var afterAck = resources.CaptureStatistics();
        Assert.Equal(0, afterAck.RetainedCpuBytes);
        Assert.Equal(0, afterAck.BootstrapCpuBytes);
        Assert.Equal(0, afterAck.PendingUploadBytes);
        scratch.Release();
    }

    [Fact]
    public void SubmissionCaptureOwnsPayloadWithoutHoldingRegistryLock()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            256, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination));
        resources.WriteBuffer(buffer, 0, Enumerable.Repeat((byte)1, 32).ToArray());
        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        var serialAtCapture = delta.EndSerial;

        var mutation = Task.Run(() => resources.WriteBuffer(buffer, 64, Enumerable.Repeat((byte)2, 16).ToArray()));
        Assert.True(mutation.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(resources.Serial > serialAtCapture);
        Assert.Contains(delta.Changes.ToArray(), static change => change.Kind == RhiRegistryChangeKind2D.Create);
        scratch.Release();
    }

    [Fact]
    public void AcknowledgementReleasesJournalButCapturedPayloadRemainsReadableUntilScratchReset()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            256, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination));
        resources.WriteBuffer(buffer, 8, new byte[] { 1, 2, 3, 4 });
        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        var payload = delta.Changes.ToArray().Last(static c => c.Kind == RhiRegistryChangeKind2D.UpdateBuffer).BufferUpdate;

        resources.AcknowledgeSubmission(delta.EndSerial);
        Assert.Equal(0, resources.CaptureStatistics().JournalEntries);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, payload.Data.ToArray());
        scratch.Release();
    }

    [Fact]
    public void GpuMutableBufferNeverPretendsToHaveAuthoritativeCpuMirror()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            1024,
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.TransformFeedback | RhiBufferUsage2D.CopyDestination),
            new byte[1024]);
        var snapshot = resources.CaptureStatistics();
        Assert.Equal(1, snapshot.GpuMutableResources);
        Assert.Equal(0, snapshot.RetainedCpuBytes);

        var scratch = new RhiRegistryDeltaBuffer2D();
        var first = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        resources.AcknowledgeSubmission(first.EndSerial);
        Assert.Equal(0, resources.CaptureStatistics().BootstrapCpuBytes);
        scratch.Release();
    }

    [Fact]
    public void ForcedContextRebuildAcceptsRepublishedStreamingStateAfterBootstrapWasAcknowledged()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            128, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination),
            Enumerable.Repeat((byte)3, 128).ToArray());
        var scratch = new RhiRegistryDeltaBuffer2D();

        var first = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        resources.AcknowledgeSubmission(first.EndSerial);
        scratch.Release();
        Assert.Equal(0, resources.CaptureStatistics().BootstrapCpuBytes);

        // A context owner republishes authoritative streaming state before the new backend requests
        // its forced full snapshot. No stale full CPU mirror is required.
        resources.WriteBuffer(buffer, 0, Enumerable.Repeat((byte)9, 128).ToArray());
        var restored = resources.CaptureSubmissionDelta(0, true, scratch, new[] { buffer });
        Assert.True(restored.IsFullSnapshot);
        Assert.Contains(restored.Changes.ToArray(), static change =>
            change.Kind == RhiRegistryChangeKind2D.UpdateBuffer && change.BufferUpdate.Length == 128);
        resources.AcknowledgeSubmission(restored.EndSerial);
        scratch.Release();
    }

    [Fact]
    public void ContextGenerationChangeIsExplicitlyPublishedToResourceOwners()
    {
        using var resources = new RhiResourceRegistry2D();
        var calls = 0;
        RhiGpuStateInvalidatedEventArgs2D? observed = null;
        resources.GpuStateInvalidated += (_, args) => { calls++; observed = args; };

        resources.NotifyContextGeneration(1);
        resources.NotifyContextGeneration(1);
        Assert.Equal(0, calls); // first generation establishes baseline, not a loss.
        resources.NotifyContextGeneration(2);

        Assert.Equal(1, calls);
        Assert.NotNull(observed);
        Assert.Equal(1, observed!.PreviousGeneration);
        Assert.Equal(2, observed.ContextGeneration);
    }

    [Fact]
    public void BoundedJournalRefusesToDropUnacknowledgedStreamingWrites()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            64, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination));
        Span<byte> patch = stackalloc byte[4];
        var threw = false;
        for (var index = 0; index < RhiResourceRegistry2D.MaximumJournalEntries + 8; index++)
        {
            patch[0] = (byte)index;
            try { resources.WriteBuffer(buffer, (index & 15) * 4, patch); }
            catch (InvalidOperationException)
            {
                threw = true;
                break;
            }
        }
        Assert.True(threw);
        Assert.Equal(RhiResourceRegistry2D.MaximumJournalEntries, resources.CaptureStatistics().JournalEntries);
    }

    [Fact]
    public void RetainedHistoryGapCanReconstructFullSnapshot()
    {
        using var resources = new RhiResourceRegistry2D();
        var a = resources.CreateBuffer(new RhiBufferDescriptor2D(
            64, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic,
            residency: RhiResourceResidency2D.Retained));
        var b = resources.CreateBuffer(new RhiBufferDescriptor2D(
            64, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic,
            residency: RhiResourceResidency2D.Retained));
        var baseline = resources.Serial;
        Span<byte> patch = stackalloc byte[4];
        for (var index = 0; index < RhiResourceRegistry2D.MaximumJournalEntries + 32; index++)
            resources.WriteBuffer((index & 1) == 0 ? a : b, (index & 15) * 4, patch);

        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureDelta(baseline, false, scratch);
        Assert.True(delta.IsFullSnapshot);
        Assert.Equal(2, delta.ChangeCount);
        Assert.All(delta.Changes.ToArray(), static change => Assert.Equal(RhiRegistryChangeKind2D.Create, change.Kind));
        scratch.Release();
    }

    [Fact]
    public void RenderFrameResourceWritesDoNotRecursivelyInvalidateSurface()
    {
        using var surface = new RenderSurface2D();
        var buffer = surface.Resources.CreateBuffer(new RhiBufferDescriptor2D(
            256, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic));
        var source = new ResourceWritingFrameSource(surface.Resources, buffer);
        surface.FrameSource = source;
        var notifications = 0;
        surface.Changed += (_, _) => notifications++;
        var version = surface.Version;

        _ = surface.RecordFrame(320, 180, frameNumber: 1, contextGeneration: 1);

        Assert.Equal(0, notifications);
        Assert.Equal(version, surface.Version);
        surface.Resources.WriteBuffer(buffer, 0, new byte[4]);
        Assert.Equal(1, notifications);
        Assert.True(surface.Version > version);
    }

    [Fact]
    public void FrameTransactionSuppressionDoesNotHideForeignThreadMutation()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            256, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic));
        var notifications = 0;
        resources.Changed += (_, _) => Interlocked.Increment(ref notifications);

        using (resources.BeginFrameTransaction())
        {
            resources.WriteBuffer(buffer, 0, new byte[4]);
            Assert.Equal(0, Volatile.Read(ref notifications));
            Task.Run(() => resources.WriteBuffer(buffer, 8, new byte[4])).GetAwaiter().GetResult();
            Assert.Equal(1, Volatile.Read(ref notifications));
        }

        Assert.Equal(1, Volatile.Read(ref notifications));
    }

    private sealed class ResourceWritingFrameSource : IRhiFrameSource2D
    {
        private readonly RhiResourceRegistry2D _resources;
        private readonly RhiResourceHandle2D _buffer;
        private readonly byte[] _patch = new byte[32];

        public ResourceWritingFrameSource(RhiResourceRegistry2D resources, RhiResourceHandle2D buffer)
        {
            _resources = resources;
            _buffer = buffer;
        }

        public event EventHandler? Invalidated;

        public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
        {
            _patch[0] = (byte)context.FrameNumber;
            for (var index = 0; index < 4; index++) _resources.WriteBuffer(_buffer, index * _patch.Length, _patch);
            using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(context.ClearColor, "stage92-test"));
        }

        public void RaiseInvalidated() => Invalidated?.Invoke(this, EventArgs.Empty);
    }
}
