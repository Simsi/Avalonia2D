namespace Avalonia2D.Core.Diagnostics;

public readonly record struct EngineLogEntry2D(
    DateTimeOffset TimestampUtc,
    EngineLogLevel2D Level,
    string Category,
    string Message,
    string? ExceptionType = null,
    string? ExceptionMessage = null,
    string? ExceptionStackTrace = null,
    int ManagedThreadId = 0)
{
    public static EngineLogEntry2D Create(
        EngineLogLevel2D level,
        string category,
        string message,
        Exception? exception = null)
        => new(
            DateTimeOffset.UtcNow,
            level,
            category,
            message,
            exception?.GetType().FullName,
            exception?.Message,
            exception?.StackTrace,
            Environment.CurrentManagedThreadId);
}
