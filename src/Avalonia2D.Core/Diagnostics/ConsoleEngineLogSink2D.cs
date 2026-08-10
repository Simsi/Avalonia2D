using System.Diagnostics;

namespace Avalonia2D.Core.Diagnostics;

public sealed class ConsoleEngineLogSink2D : IEngineLogSink2D
{
    public void Write(in EngineLogEntry2D entry)
    {
        var line = EngineLogJsonFormatter2D.Format(entry);
        Trace.WriteLine(line);
        Console.WriteLine(line);
    }
}
