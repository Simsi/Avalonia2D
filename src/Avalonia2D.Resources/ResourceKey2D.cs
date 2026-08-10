namespace Avalonia2D.Resources;

public readonly record struct ResourceKey2D
{
    public ResourceKey2D(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Resource key cannot be null or whitespace.", nameof(value));
        Value = value;
    }

    public string Value { get; }
    public override string ToString() => Value;
}
