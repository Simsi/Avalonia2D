using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Sprites;

/// <summary>
/// Immutable GPU-side procedural motion profile. The profile is evaluated in the sprite vertex shader from render time;
/// attaching it to a sprite does not generate per-frame SpriteStore2D mutations or uploads.
/// Frequencies are angular frequencies in radians/second. Scale amplitudes are relative to the authored sprite size.
/// </summary>
public readonly record struct SpriteVisualMotionProfile2D(
    Vector2 TranslationAmplitude,
    Vector2 TranslationAngularFrequency,
    float RotationAmplitudeRadians = 0f,
    float RotationAngularFrequency = 0f,
    Vector2 ScaleAmplitude = default,
    float ScaleAngularFrequency = 0f)
{
    public void Validate()
    {
        if (!IsFinite(TranslationAmplitude) || !IsFinite(TranslationAngularFrequency) ||
            !float.IsFinite(RotationAmplitudeRadians) || !float.IsFinite(RotationAngularFrequency) ||
            !IsFinite(ScaleAmplitude) || !float.IsFinite(ScaleAngularFrequency))
            throw new ArgumentOutOfRangeException(nameof(SpriteVisualMotionProfile2D), "Visual-motion values must be finite.");
        if (MathF.Abs(TranslationAmplitude.X) > 1_000_000f || MathF.Abs(TranslationAmplitude.Y) > 1_000_000f)
            throw new ArgumentOutOfRangeException(nameof(TranslationAmplitude));
        if (MathF.Abs(TranslationAngularFrequency.X) > 100_000f || MathF.Abs(TranslationAngularFrequency.Y) > 100_000f ||
            MathF.Abs(RotationAngularFrequency) > 100_000f || MathF.Abs(ScaleAngularFrequency) > 100_000f)
            throw new ArgumentOutOfRangeException(nameof(TranslationAngularFrequency));
        if (MathF.Abs(RotationAmplitudeRadians) > 10_000f)
            throw new ArgumentOutOfRangeException(nameof(RotationAmplitudeRadians));
        if (MathF.Abs(ScaleAmplitude.X) > 64f || MathF.Abs(ScaleAmplitude.Y) > 64f)
            throw new ArgumentOutOfRangeException(nameof(ScaleAmplitude));
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

/// <summary>Renderer-local immutable GPU visual-motion profile handle. Default is invalid/disabled.</summary>
public readonly struct SpriteVisualMotionHandle2D : IEquatable<SpriteVisualMotionHandle2D>
{
    internal SpriteVisualMotionHandle2D(byte index) => Index = index;
    public byte Index { get; }
    public bool IsValid => Index is >= 1 and <= SpriteVisualMotionRegistry2D.MaximumProfiles;
    public bool Equals(SpriteVisualMotionHandle2D other) => Index == other.Index;
    public override bool Equals(object? obj) => obj is SpriteVisualMotionHandle2D other && Equals(other);
    public override int GetHashCode() => Index;
    public static bool operator ==(SpriteVisualMotionHandle2D left, SpriteVisualMotionHandle2D right) => left.Equals(right);
    public static bool operator !=(SpriteVisualMotionHandle2D left, SpriteVisualMotionHandle2D right) => !left.Equals(right);
    public override string ToString() => IsValid ? $"Motion:{Index}" : "Motion:Invalid";
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly struct SpriteVisualMotionGpuProfile2D(
    Vector4 translation,
    Vector4 rotationScale,
    Vector4 scaleFrequency)
{
    public const int SizeInBytes = 48;
    public readonly Vector4 Translation = translation;
    public readonly Vector4 RotationScale = rotationScale;
    public readonly Vector4 ScaleFrequency = scaleFrequency;
}

/// <summary>
/// Renderer-owned GPU procedural animation registry. Profiles are immutable after creation so culling bounds remain stable.
/// Sprite attachment is a one-time retained-state mutation; render-time motion is evaluated entirely on the GPU.
/// </summary>
public sealed class SpriteVisualMotionRegistry2D : IDisposable
{
    public const int MaximumProfiles = 8;
    private const float TwoPi = MathF.PI * 2f;
    private const int PhaseSteps = 4095;
    private readonly SpriteStore2D _sprites;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteVisualMotionProfile2D[] _profiles = new SpriteVisualMotionProfile2D[MaximumProfiles];
    private readonly bool[] _defined = new bool[MaximumProfiles];
    private int _count;
    private bool _disposed;

    internal SpriteVisualMotionRegistry2D(SpriteStore2D sprites, RhiResourceRegistry2D resources)
    {
        _sprites = sprites ?? throw new ArgumentNullException(nameof(sprites));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        Buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            MaximumProfiles * SpriteVisualMotionGpuProfile2D.SizeInBytes,
            RhiBufferUsage2D.Uniform | RhiBufferUsage2D.CopyDestination,
            "sprite-visual-motion-profiles",
            RhiResourceResidency2D.Retained));
    }

    internal RhiResourceHandle2D Buffer { get; }
    public int Count => _count;

    public SpriteVisualMotionHandle2D CreateProfile(in SpriteVisualMotionProfile2D profile)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        profile.Validate();
        if (_count >= MaximumProfiles)
            throw new InvalidOperationException($"SpriteRenderer2D supports at most {MaximumProfiles} immutable visual-motion profiles per renderer.");
        var slot = _count++;
        _profiles[slot] = profile;
        _defined[slot] = true;
        var gpu = new SpriteVisualMotionGpuProfile2D(
            new Vector4(
                profile.TranslationAmplitude.X,
                profile.TranslationAmplitude.Y,
                profile.TranslationAngularFrequency.X,
                profile.TranslationAngularFrequency.Y),
            new Vector4(profile.RotationAmplitudeRadians, profile.RotationAngularFrequency, profile.ScaleAmplitude.X, profile.ScaleAmplitude.Y),
            new Vector4(profile.ScaleAngularFrequency, 0f, 0f, 0f));
        var value = gpu;
        _resources.WriteBuffer(Buffer, slot * SpriteVisualMotionGpuProfile2D.SizeInBytes,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)));
        return new SpriteVisualMotionHandle2D(checked((byte)(slot + 1)));
    }

    public void Attach(SpriteHandle2D sprite, SpriteVisualMotionHandle2D profile, float phaseRadians = 0f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var slot = RequireProfile(profile);
        if (!float.IsFinite(phaseRadians)) throw new ArgumentOutOfRangeException(nameof(phaseRadians));
        var wrapped = phaseRadians % TwoPi;
        if (wrapped < 0f) wrapped += TwoPi;
        var phase = Math.Clamp((int)MathF.Round(wrapped / TwoPi * PhaseSteps), 0, PhaseSteps);
        var packed = (uint)(slot + 1) | ((uint)phase << 4);
        _sprites.SetVisualMotionPacked(sprite, packed);
    }

    public void Detach(SpriteHandle2D sprite)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sprites.SetVisualMotionPacked(sprite, 0u);
    }

    internal RectF2D ExpandBounds(in RectF2D bounds, uint packed)
    {
        if ((packed & 0x0fu) == 0u || bounds.IsEmpty) return bounds;
        var slot = checked((int)((packed & 0x0fu) - 1u));
        if ((uint)slot >= MaximumProfiles || !_defined[slot])
            throw new InvalidOperationException($"Sprite references undefined visual-motion profile {slot + 1}.");
        var profile = _profiles[slot];
        var cx = bounds.X + bounds.Width * 0.5f;
        var cy = bounds.Y + bounds.Height * 0.5f;
        var hx = bounds.Width * 0.5f;
        var hy = bounds.Height * 0.5f;
        var radius = MathF.Sqrt(hx * hx + hy * hy);
        var maxScale = 1f + MathF.Max(MathF.Abs(profile.ScaleAmplitude.X), MathF.Abs(profile.ScaleAmplitude.Y));
        var animatedRadius = radius * maxScale;
        var ex = animatedRadius + MathF.Abs(profile.TranslationAmplitude.X);
        var ey = animatedRadius + MathF.Abs(profile.TranslationAmplitude.Y);
        return new RectF2D(cx - ex, cy - ey, ex * 2f, ey * 2f);
    }

    internal void ValidatePacked(uint packed)
    {
        if ((packed & 0x0fu) == 0u) return;
        var slot = checked((int)((packed & 0x0fu) - 1u));
        if ((uint)slot >= MaximumProfiles || !_defined[slot])
            throw new InvalidOperationException($"Sprite references undefined visual-motion profile {slot + 1}.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_resources.IsAlive(Buffer)) _resources.Destroy(Buffer);
    }

    private int RequireProfile(SpriteVisualMotionHandle2D handle)
    {
        if (!handle.IsValid) throw new ArgumentException("Visual-motion profile handle is invalid.", nameof(handle));
        var slot = handle.Index - 1;
        if ((uint)slot >= MaximumProfiles || !_defined[slot])
            throw new InvalidOperationException($"Visual-motion profile {handle.Index} is not registered in this renderer.");
        return slot;
    }
}
