using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Sprites;

public enum SpriteSampling2D : byte
{
    Nearest = 1,
    Linear = 2
}

public enum SpriteAlphaMode2D : byte
{
    Premultiplied = 1,
    Straight = 2
}

public enum SpriteBatchMode2D : byte
{
    Strict = 1,
    Reorderable = 2
}

public enum SpriteBlendMode2D : byte
{
    PremultipliedAlpha = 1,
    Opaque = 2,
    Cutout = 3,
    Additive = 4,
    Multiply = 5,
    Screen = 6
}

/// <summary>
/// Compact built-in fragment-shader variant. The value is stored directly in the dense sprite store;
/// no per-sprite material object is allocated. Custom material infrastructure can build on the same key later.
/// </summary>
public enum SpriteShaderVariant2D : byte
{
    Textured = 1,
    Grayscale = 2
}

[Flags]
public enum SpriteFlags2D : uint
{
    None = 0,
    Visible = 1u << 0,
    FlipX = 1u << 1,
    FlipY = 1u << 2,
    PixelSnap = 1u << 3
}

[Flags]
public enum SpriteChangeKind2D : ushort
{
    None = 0,
    Created = 1 << 0,
    Destroyed = 1 << 1,
    Transform = 1 << 2,
    Color = 1 << 3,
    Uv = 1 << 4,
    Visibility = 1 << 5,
    Ordering = 1 << 6,
    Texture = 1 << 7,
    Node = 1 << 8,
    Material = 1 << 9,
    VisualMotion = 1 << 10,
    VisualAnimation = 1 << 11,
    AllRenderable = Transform | Color | Uv | Visibility | Ordering | Texture | Node | Material | VisualMotion | VisualAnimation
}

public readonly record struct SpriteHandle2D(uint StoreId, int Index, uint Generation)
{
    public static SpriteHandle2D Invalid => default;
    public bool IsValid => StoreId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"Sprite:{StoreId}/{Index}@{Generation}" : "Invalid";
}

public readonly record struct SpriteTextureHandle2D(uint RegistryId, int Index, uint Generation)
{
    public static SpriteTextureHandle2D Invalid => default;
    public bool IsValid => RegistryId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"Texture:{RegistryId}/{Index}@{Generation}" : "Invalid";
}

public readonly record struct SpriteUvRect2D(float U0, float V0, float U1, float V1)
{
    public static SpriteUvRect2D Full => new(0f, 0f, 1f, 1f);

    public void Validate()
    {
        if (!float.IsFinite(U0) || !float.IsFinite(V0) || !float.IsFinite(U1) || !float.IsFinite(V1))
            throw new ArgumentOutOfRangeException(nameof(SpriteUvRect2D), "UV coordinates must be finite.");
        if (U1 < U0 || V1 < V0)
            throw new ArgumentException("UV maximums must be greater than or equal to minimums.");
    }
}

public readonly record struct SpriteDescriptor2D(
    Vector2 Position,
    Vector2 Size,
    float Rotation,
    Vector2 Pivot,
    SpriteUvRect2D UvRect,
    ColorRgba2D Tint,
    float Opacity,
    int Layer,
    int OrderInLayer,
    SpriteTextureHandle2D Texture,
    int TextureLayer,
    SpriteSampling2D Sampling,
    SpriteFlags2D Flags,
    NodeHandle2D Node,
    SpriteBlendMode2D BlendMode,
    SpriteShaderVariant2D ShaderVariant,
    float AlphaCutoff,
    int BatchGroup,
    SpriteBatchMode2D BatchMode)
{
    internal uint VisualMotionPacked { get; init; }

    public static SpriteDescriptor2D Default => new(
        Vector2.Zero,
        Vector2.One,
        0f,
        new Vector2(0.5f),
        SpriteUvRect2D.Full,
        ColorRgba2D.White,
        1f,
        0,
        0,
        SpriteTextureHandle2D.Invalid,
        0,
        SpriteSampling2D.Linear,
        SpriteFlags2D.Visible,
        NodeHandle2D.Invalid,
        SpriteBlendMode2D.PremultipliedAlpha,
        SpriteShaderVariant2D.Textured,
        0.5f,
        0,
        SpriteBatchMode2D.Strict);

    public void Validate()
    {
        ValidateTransform(Position, Size, Rotation, Pivot);
        UvRect.Validate();
        ValidateTint(Tint);
        if (!float.IsFinite(Opacity) || Opacity < 0f || Opacity > 1f)
            throw new ArgumentOutOfRangeException(nameof(Opacity));
        if (TextureLayer < 0 || TextureLayer > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(TextureLayer));
        if (!Enum.IsDefined(Sampling)) throw new ArgumentOutOfRangeException(nameof(Sampling));
        if (!Enum.IsDefined(BlendMode)) throw new ArgumentOutOfRangeException(nameof(BlendMode));
        if (!Enum.IsDefined(ShaderVariant)) throw new ArgumentOutOfRangeException(nameof(ShaderVariant));
        if (!float.IsFinite(AlphaCutoff) || AlphaCutoff < 0f || AlphaCutoff > 1f) throw new ArgumentOutOfRangeException(nameof(AlphaCutoff));
        if (!Enum.IsDefined(BatchMode)) throw new ArgumentOutOfRangeException(nameof(BatchMode));
        if (BatchGroup < 0) throw new ArgumentOutOfRangeException(nameof(BatchGroup));
        if (BatchMode == SpriteBatchMode2D.Reorderable && BatchGroup == 0)
            throw new ArgumentException("Reorderable sprites require a non-zero BatchGroup so reordering is always explicit.", nameof(BatchGroup));
        ValidateFlags(Flags);
    }

    internal static void ValidateTransform(Vector2 position, Vector2 size, float rotation, Vector2 pivot)
    {
        if (!IsFinite(position) || !IsFinite(size) || !IsFinite(pivot) || !float.IsFinite(rotation))
            throw new ArgumentOutOfRangeException(nameof(position), "Sprite transform values must be finite.");
        if (size.X <= 0f || size.Y <= 0f)
            throw new ArgumentOutOfRangeException(nameof(size), "Sprite size must be positive.");
        if (pivot.X < -16f || pivot.X > 16f || pivot.Y < -16f || pivot.Y > 16f)
            throw new ArgumentOutOfRangeException(nameof(pivot), "Sprite pivot is outside the supported normalized range [-16, 16].");
    }

    internal static void ValidateTint(ColorRgba2D tint)
    {
        if (!float.IsFinite(tint.R) || !float.IsFinite(tint.G) || !float.IsFinite(tint.B) || !float.IsFinite(tint.A))
            throw new ArgumentOutOfRangeException(nameof(tint), "Sprite tint components must be finite.");
    }

    internal static void ValidateFlags(SpriteFlags2D flags)
    {
        const SpriteFlags2D supportedFlags = SpriteFlags2D.Visible | SpriteFlags2D.FlipX | SpriteFlags2D.FlipY | SpriteFlags2D.PixelSnap;
        if ((flags & ~supportedFlags) != 0) throw new ArgumentOutOfRangeException(nameof(flags));
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}


public readonly record struct SpriteTransformUpdate2D(
    SpriteHandle2D Handle,
    Vector2 Position,
    Vector2 Size,
    float Rotation,
    Vector2 Pivot);

public readonly record struct SpriteCommandFlushResult2D(int Applied, int Rejected, int Remaining);

public readonly record struct SpriteSnapshot2D(
    SpriteHandle2D Handle,
    Vector2 Position,
    Vector2 Size,
    float Rotation,
    Vector2 Pivot,
    SpriteUvRect2D UvRect,
    ColorRgba2D Tint,
    float Opacity,
    int Layer,
    int OrderInLayer,
    SpriteTextureHandle2D Texture,
    int TextureLayer,
    SpriteSampling2D Sampling,
    SpriteFlags2D Flags,
    NodeHandle2D Node,
    SpriteBlendMode2D BlendMode,
    SpriteShaderVariant2D ShaderVariant,
    float AlphaCutoff,
    int BatchGroup,
    SpriteBatchMode2D BatchMode,
    ulong StableSequence,
    long Version)
{
    internal uint VisualMotionPacked { get; init; }
    internal SpriteVisualAnimationState2D VisualAnimation { get; init; }
}

public readonly record struct SpriteChangeRecord2D(long Version, SpriteHandle2D Handle, SpriteChangeKind2D Kind);

public readonly record struct SpriteChangeReadResult2D(int Count, long LatestVersion, bool HasGap);

internal readonly record struct SpriteSnapshotChange2D(
    long PublicationVersion,
    int Slot,
    SpriteChangeKind2D Kind);

internal readonly record struct SpriteSnapshotChangeReadResult2D(
    int Count,
    bool HasGap,
    bool Truncated,
    long LatestPublicationVersion);

public readonly record struct SpriteStoreStatistics2D(
    int ActiveCount,
    int Capacity,
    long ChangeVersion,
    long PublicationVersion,
    bool LastPublicationSucceeded);

public readonly record struct SpriteRendererStatistics2D(
    int SubmittedSprites,
    int VisibleSprites,
    int CulledSprites,
    int ReorderedSprites,
    int BatchCount,
    int DrawCallCount,
    int TextureTransitions,
    int FilterTransitions,
    int BlendTransitions,
    int ShaderTransitions,
    int PipelineTransitions,
    int InstanceStride,
    int UploadedInstanceBytes,
    int UploadRangeCount,
    long RetainedInstanceBytes,
    int RenderViewCount,
    long SpritePublicationVersion,
    long WorldPublicationVersion,
    int WorldLookupSlots,
    bool WorldLookupFullScan,
    int PatchedInstances,
    int SpatialCandidates,
    int SpatialFineCells,
    int SpatialCoarseCells,
    int SpatialLargeObjects,
    int SpriteChangeRecords,
    int SpriteChangedSlots,
    int SkippedSpritePublications,
    bool SpriteHistoryGap,
    bool SpriteFullRebuild,
    double SnapshotApplyMilliseconds,
    double ViewPlanningMilliseconds,
    double SpatialQueryMilliseconds,
    double OrderingMilliseconds,
    double UploadPlanningMilliseconds,
    int RetainedLogicalSprites,
    int RenderChunkCount,
    int SubmittedRenderChunks,
    int ChunkTests,
    long VisualAnimationStateUploadedBytes = 0,
    int VisualAnimationStateUploadRanges = 0,
    int VisualAnimationStateHighWater = 0,
    int PreparedLayerSpanCount = 0,
    int SingletonBatchCount = 0,
    int LargestBatchSize = 0,
    int ChunkBoundsRefitLeaves = 0,
    int ChunkBoundsRefitNodes = 0)
{
    public double AverageSpritesPerBatch => BatchCount == 0 ? 0d : (double)SubmittedSprites / BatchCount;
    public double BatchFragmentationRatio => SubmittedSprites == 0 ? 0d : (double)BatchCount / SubmittedSprites;
    public static SpriteRendererStatistics2D Empty => new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 60, 0, 0, 0, 0, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 0, 0, false, false, 0d, 0d, 0d, 0d, 0d, 0, 0, 0, 0);
}
