namespace Avalonia2D.Core.Hosting;

public readonly record struct FixedUpdateEventArgs2D(double DeltaSeconds, long StepNumber);

public delegate void FixedUpdateEventHandler2D(object? sender, FixedUpdateEventArgs2D e);
