namespace Avalonia2D.Graphics;

public readonly record struct PresenterSnapshot2D(
    BackendKind2D Backend,
    bool IsAttached,
    bool IsInitialized,
    bool IsDisposed,
    bool IsRendering,
    long RenderRequestCount,
    long RenderedFrameCount,
    long FaultCount,
    string State,
    string? LastFaultType,
    string? LastFaultMessage);
