namespace Avalonia2D.Engine;

/// <summary>Persistent entity identity stored in EngineScene files. Runtime NodeHandle2D remains generational and process-local.</summary>
public readonly record struct StableEntityId2D(Guid Value)
{
    public bool IsValid => Value != Guid.Empty;
    public static StableEntityId2D New() => new(Guid.NewGuid());
    public static StableEntityId2D Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Stable entity id is required.", nameof(value));
        var text = value[0] is 'e' or 'E' ? value[1..] : value;
        if (!Guid.TryParseExact(text, "N", out var guid) || guid == Guid.Empty) throw new FormatException($"'{value}' is not an Avalonia2D stable entity id.");
        return new StableEntityId2D(guid);
    }
    public override string ToString() => IsValid ? $"e{Value:N}" : "invalid";
}
