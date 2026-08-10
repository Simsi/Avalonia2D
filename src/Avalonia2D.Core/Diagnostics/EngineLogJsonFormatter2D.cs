using System.Text.Json;

namespace Avalonia2D.Core.Diagnostics;

public static class EngineLogJsonFormatter2D
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static string Format(in EngineLogEntry2D entry)
        => JsonSerializer.Serialize(entry, Options);
}
