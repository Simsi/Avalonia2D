namespace Avalonia2D.Resources;

public readonly record struct ResourceOwnerId2D(long Value)
{
    public bool IsValid => Value > 0;
}
