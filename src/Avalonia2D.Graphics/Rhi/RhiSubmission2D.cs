namespace Avalonia2D.Graphics.Rhi;

public readonly record struct RhiSubmissionFence2D(long Value)
{
    public bool IsValid => Value > 0;
}

/// <summary>
/// Submission statistics. CPU phases are deliberately split so a backend stall is not hidden
/// behind one aggregate "CPU" number. WebGL2's BackendExecuteMilliseconds includes the single
/// JS interop call that applies resource packets and executes commands because the browser owns
/// both operations behind that boundary.
/// </summary>
public readonly record struct RhiSubmissionStatistics2D(
    int CommandCount,
    int RenderPassCount,
    int DrawCallCount,
    int ResourceChangeCount,
    long UploadedBytes,
    RhiSubmissionFence2D SubmittedFence,
    RhiSubmissionFence2D CompletedFence,
    double RegistryDeltaMilliseconds,
    double BackendPrepareMilliseconds,
    double BackendExecuteMilliseconds,
    double GpuMilliseconds,
    long TransportBytes = 0,
    double TransportBuildMilliseconds = 0d,
    double TransportExecuteMilliseconds = 0d,
    int PipelineBindCount = 0,
    int BindGroupBindCount = 0,
    int TransportCommandStreamReuseCount = 0)
{
    public static RhiSubmissionStatistics2D Empty => new(0, 0, 0, 0, 0, default, default, 0d, 0d, 0d, -1d, 0, 0d, 0d, 0, 0, 0);
}

internal readonly record struct RhiBackendSubmissionResult2D(
    RhiSubmissionStatistics2D Statistics,
    long RegistrySerial);
