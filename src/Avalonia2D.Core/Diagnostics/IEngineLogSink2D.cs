namespace Avalonia2D.Core.Diagnostics;

public interface IEngineLogSink2D
{
    void Write(in EngineLogEntry2D entry);
}
