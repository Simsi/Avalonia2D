namespace Avalonia2D.Core.Diagnostics;

public static class EngineLog2D
{
    private static readonly object Gate = new();
    private static IEngineLogSink2D[] _sinks = [new ConsoleEngineLogSink2D()];

    public static void SetSinks(params IEngineLogSink2D[] sinks)
    {
        ArgumentNullException.ThrowIfNull(sinks);
        if (sinks.Any(static sink => sink is null))
            throw new ArgumentException("Log sink collections cannot contain null entries.", nameof(sinks));
        lock (Gate)
        {
            _sinks = sinks.Length == 0 ? [] : [.. sinks];
        }
    }

    public static void AddSink(IEngineLogSink2D sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (Gate)
        {
            var next = new IEngineLogSink2D[_sinks.Length + 1];
            Array.Copy(_sinks, next, _sinks.Length);
            next[^1] = sink;
            _sinks = next;
        }
    }

    public static void Trace(string category, string message) => Write(EngineLogLevel2D.Trace, category, message);
    public static void Debug(string category, string message) => Write(EngineLogLevel2D.Debug, category, message);
    public static void Information(string category, string message) => Write(EngineLogLevel2D.Information, category, message);
    public static void Warning(string category, string message, Exception? exception = null) => Write(EngineLogLevel2D.Warning, category, message, exception);
    public static void Error(string category, string message, Exception? exception = null) => Write(EngineLogLevel2D.Error, category, message, exception);
    public static void Critical(string category, string message, Exception? exception = null) => Write(EngineLogLevel2D.Critical, category, message, exception);

    public static void Write(EngineLogLevel2D level, string category, string message, Exception? exception = null)
    {
        if (string.IsNullOrWhiteSpace(category)) throw new ArgumentException("Category cannot be null or whitespace.", nameof(category));
        ArgumentNullException.ThrowIfNull(message);
        var entry = EngineLogEntry2D.Create(level, category, message, exception);
        var sinks = Volatile.Read(ref _sinks);
        foreach (var sink in sinks)
        {
            try { sink.Write(in entry); }
            catch { /* Logging must not recursively destabilize the engine. */ }
        }
    }
}
