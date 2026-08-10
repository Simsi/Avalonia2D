using Avalonia2D.Core.Diagnostics;

namespace Avalonia2D.Tests;

public sealed class RecentEngineLogSink2DTests
{
    [Fact]
    public void Snapshot_PreservesNewestEntriesInOrder()
    {
        var sink = new RecentEngineLogSink2D(2);
        sink.Write(EngineLogEntry2D.Create(EngineLogLevel2D.Information, "T", "1"));
        sink.Write(EngineLogEntry2D.Create(EngineLogLevel2D.Information, "T", "2"));
        sink.Write(EngineLogEntry2D.Create(EngineLogLevel2D.Information, "T", "3"));
        Assert.Equal(["2", "3"], sink.Snapshot().Select(static entry => entry.Message));
    }
}
