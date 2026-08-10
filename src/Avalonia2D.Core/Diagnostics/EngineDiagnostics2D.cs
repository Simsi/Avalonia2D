namespace Avalonia2D.Core.Diagnostics;

/// <summary>
/// Runtime diagnostics cost profile. Production keeps hot-path diagnostic work bounded; Development
/// keeps managed allocation counters; Profiling additionally enables backend GPU timer queries.
/// </summary>
public enum EngineDiagnosticsMode2D : byte
{
    Production = 0,
    Development = 1,
    Profiling = 2
}

public static class EngineDiagnostics2D
{
#if DEBUG
    private static int _mode = (int)EngineDiagnosticsMode2D.Development;
#else
    private static int _mode = (int)EngineDiagnosticsMode2D.Production;
#endif

    public static EngineDiagnosticsMode2D Mode
    {
        get => (EngineDiagnosticsMode2D)Volatile.Read(ref _mode);
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref _mode, (int)value);
        }
    }

    public static bool TrackManagedFrameAllocations => Mode != EngineDiagnosticsMode2D.Production;
    public static bool DetailedTelemetryEnabled => Mode != EngineDiagnosticsMode2D.Production;
    public static bool GpuTimingEnabled => Mode == EngineDiagnosticsMode2D.Profiling;
}
