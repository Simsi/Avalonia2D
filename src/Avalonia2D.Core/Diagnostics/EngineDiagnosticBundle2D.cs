using System.Runtime.InteropServices;
using System.Text.Json;

namespace Avalonia2D.Core.Diagnostics;

public sealed class EngineDiagnosticBundle2D
{
    private readonly SortedDictionary<string, string> _sections = new(StringComparer.Ordinal);
    private readonly List<EngineLogEntry2D> _logs = new();
    private string? _exceptionType;
    private string? _exceptionMessage;
    private string? _exceptionStackTrace;

    public EngineDiagnosticBundle2D AddSection(string name, string content)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Section name cannot be empty.", nameof(name));
        _sections[name] = content ?? string.Empty;
        return this;
    }

    public EngineDiagnosticBundle2D AddLogs(IEnumerable<EngineLogEntry2D> logs)
    {
        ArgumentNullException.ThrowIfNull(logs);
        _logs.AddRange(logs);
        return this;
    }

    public EngineDiagnosticBundle2D AddException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        _exceptionType = exception.GetType().FullName;
        _exceptionMessage = exception.Message;
        _exceptionStackTrace = exception.StackTrace;
        return this;
    }

    public void Write(Stream destination, string engineVersion)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("format", "Avalonia2D.Diagnostics");
        writer.WriteNumber("version", 1);
        writer.WriteString("engineVersion", engineVersion);
        writer.WriteString("utc", DateTimeOffset.UtcNow);
        writer.WriteString("os", RuntimeInformation.OSDescription);
        writer.WriteString("architecture", RuntimeInformation.ProcessArchitecture.ToString());
        writer.WriteString("framework", RuntimeInformation.FrameworkDescription);
        if (_exceptionType is not null)
        {
            writer.WriteStartObject("exception");
            writer.WriteString("type", _exceptionType);
            writer.WriteString("message", _exceptionMessage);
            if (_exceptionStackTrace is not null) writer.WriteString("stackTrace", _exceptionStackTrace);
            writer.WriteEndObject();
        }
        writer.WriteStartObject("sections");
        foreach (var pair in _sections) writer.WriteString(pair.Key, pair.Value);
        writer.WriteEndObject();
        writer.WriteStartArray("logs");
        foreach (var log in _logs)
        {
            writer.WriteStartObject();
            writer.WriteString("utc", log.TimestampUtc);
            writer.WriteString("level", log.Level.ToString());
            writer.WriteString("category", log.Category);
            writer.WriteString("message", log.Message);
            writer.WriteNumber("thread", log.ManagedThreadId);
            if (log.ExceptionType is not null) writer.WriteString("exceptionType", log.ExceptionType);
            if (log.ExceptionMessage is not null) writer.WriteString("exceptionMessage", log.ExceptionMessage);
            if (log.ExceptionStackTrace is not null) writer.WriteString("exceptionStackTrace", log.ExceptionStackTrace);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
