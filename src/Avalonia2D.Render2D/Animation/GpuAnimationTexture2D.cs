using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.Animation;

public enum GpuAnimationPrecision2D : byte
{
    /// <summary>Select RGBA32F when transform precision matters; keep RGBA8 for bounded color/opacity-only clips.</summary>
    Auto = 0,
    Normalized8 = 1,
    Float32 = 2
}

public readonly record struct GpuAnimationTrackDescriptor2D(
    AnimationProperty2D Property,
    AnimationValueKind2D ValueKind,
    int Row,
    Vector4 Minimum,
    Vector4 Range);

public readonly record struct GpuAnimationClipDescriptor2D(
    string Name,
    int Layer,
    float Duration,
    bool Loop,
    ImmutableArray<GpuAnimationTrackDescriptor2D> Tracks);

/// <summary>CPU shipping representation of texture-driven visual animation data with an explicit precision contract.</summary>
public sealed class GpuAnimationTextureAsset2D
{
    internal GpuAnimationTextureAsset2D(
        int width,
        int height,
        int layers,
        int samplesPerSecond,
        RhiTextureFormat2D format,
        GpuAnimationPrecision2D precision,
        byte[] pixels,
        ImmutableArray<GpuAnimationClipDescriptor2D> clips)
    {
        Width = width;
        Height = height;
        Layers = layers;
        SamplesPerSecond = samplesPerSecond;
        Format = format;
        Precision = precision;
        Pixels = pixels;
        Clips = clips;
    }

    public int Width { get; }
    public int Height { get; }
    public int Layers { get; }
    public int SamplesPerSecond { get; }
    public RhiTextureFormat2D Format { get; }
    public GpuAnimationPrecision2D Precision { get; }
    public ReadOnlyMemory<byte> Pixels { get; }
    public ImmutableArray<GpuAnimationClipDescriptor2D> Clips { get; }

    public GpuAnimationClipDescriptor2D GetClip(int layer)
    {
        if ((uint)layer >= (uint)Clips.Length) throw new ArgumentOutOfRangeException(nameof(layer));
        return Clips[layer];
    }
}

/// <summary>
/// Compiles deterministic CPU clips into a sampled Texture2DArray for massively parallel visual animation.
/// Auto precision keeps compact RGBA8 for color/opacity-only data and promotes transforms/general values to
/// RGBA32F so large coordinate ranges and sub-pixel motion are not quantized to 8 bits. This remains a visual-only
/// path; gameplay-authoritative AnimationPlayer2D remains CPU deterministic.
/// </summary>
public static class GpuAnimationTextureCompiler2D
{
    public static GpuAnimationTextureAsset2D Compile(
        IEnumerable<AnimationClip2D> clips,
        int samplesPerSecond = 60,
        GpuAnimationPrecision2D precision = GpuAnimationPrecision2D.Auto)
    {
        if (clips is null) throw new ArgumentNullException(nameof(clips));
        if (samplesPerSecond is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(samplesPerSecond));
        if (!Enum.IsDefined(precision)) throw new ArgumentOutOfRangeException(nameof(precision));
        var source = clips.ToArray();
        if (source.Length == 0) throw new ArgumentException("At least one animation clip is required.", nameof(clips));
        if (source.Length > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(clips));
        if (source.Select(static clip => clip.Name).Distinct(StringComparer.Ordinal).Count() != source.Length)
            throw new ArgumentException("GPU animation clip names must be unique.", nameof(clips));

        var resolvedPrecision = ResolvePrecision(source, precision);
        var format = resolvedPrecision == GpuAnimationPrecision2D.Float32 ? RhiTextureFormat2D.Rgba32Float : RhiTextureFormat2D.Rgba8Unorm;
        var bytesPerPixel = resolvedPrecision == GpuAnimationPrecision2D.Float32 ? 16 : 4;
        var width = 1;
        var height = 1;
        for (var layer = 0; layer < source.Length; layer++)
        {
            width = Math.Max(width, checked((int)MathF.Ceiling(source[layer].Duration * samplesPerSecond) + 1));
            height = Math.Max(height, source[layer].Tracks.Length);
        }
        if (width > 16_384 || height > 16_384) throw new NotSupportedException("Compiled GPU animation texture exceeds the portable 16384x16384 authoring limit.");

        var pixels = new byte[checked(width * height * source.Length * bytesPerPixel)];
        var descriptors = ImmutableArray.CreateBuilder<GpuAnimationClipDescriptor2D>(source.Length);
        var values = new Vector4[width];
        for (var layer = 0; layer < source.Length; layer++)
        {
            var clip = source[layer];
            var trackDescriptors = ImmutableArray.CreateBuilder<GpuAnimationTrackDescriptor2D>(clip.Tracks.Length);
            for (var row = 0; row < clip.Tracks.Length; row++)
            {
                var track = clip.Tracks[row];
                var minimum = new Vector4(float.PositiveInfinity);
                var maximum = new Vector4(float.NegativeInfinity);
                // Every layer spans the full physical row width because the portable shader samples with textureSize().
                // The longest clip determines that width; shorter clips therefore receive proportionally denser samples.
                // Sampling by global sample/s here would make a short clip reach its endpoint early when another layer is longer.
                var sampleDenominator = Math.Max(1, width - 1);
                for (var sample = 0; sample < width; sample++)
                {
                    var time = clip.Duration * (sample / (float)sampleDenominator);
                    var value = track.Sample(time).Data;
                    values[sample] = value;
                    minimum = Vector4.Min(minimum, value);
                    maximum = Vector4.Max(maximum, value);
                }
                var range = maximum - minimum;
                if (MathF.Abs(range.X) <= 1e-8f) range.X = 1f;
                if (MathF.Abs(range.Y) <= 1e-8f) range.Y = 1f;
                if (MathF.Abs(range.Z) <= 1e-8f) range.Z = 1f;
                if (MathF.Abs(range.W) <= 1e-8f) range.W = 1f;
                for (var sample = 0; sample < width; sample++)
                {
                    var normalized = Vector4.Clamp((values[sample] - minimum) / range, Vector4.Zero, Vector4.One);
                    var pixelIndex = checked(((layer * height + row) * width) + sample);
                    if (resolvedPrecision == GpuAnimationPrecision2D.Float32)
                    {
                        var value = normalized;
                        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)).CopyTo(pixels.AsSpan(checked(pixelIndex * 16), 16));
                    }
                    else
                    {
                        var offset = checked(pixelIndex * 4);
                        pixels[offset] = Encode(normalized.X);
                        pixels[offset + 1] = Encode(normalized.Y);
                        pixels[offset + 2] = Encode(normalized.Z);
                        pixels[offset + 3] = Encode(normalized.W);
                    }
                }
                trackDescriptors.Add(new GpuAnimationTrackDescriptor2D(track.Property, track.ValueKind, row, minimum, range));
            }
            descriptors.Add(new GpuAnimationClipDescriptor2D(clip.Name, layer, clip.Duration, clip.Loop, trackDescriptors.MoveToImmutable()));
        }
        return new GpuAnimationTextureAsset2D(width, height, source.Length, samplesPerSecond, format, resolvedPrecision, pixels, descriptors.MoveToImmutable());
    }

    private static GpuAnimationPrecision2D ResolvePrecision(AnimationClip2D[] clips, GpuAnimationPrecision2D requested)
    {
        if (requested != GpuAnimationPrecision2D.Auto) return requested;
        foreach (var clip in clips)
        foreach (var track in clip.Tracks)
        {
            if (track.Property is not (AnimationProperty2D.Opacity or AnimationProperty2D.Tint))
                return GpuAnimationPrecision2D.Float32;
        }
        return GpuAnimationPrecision2D.Normalized8;
    }

    private static byte Encode(float value) => (byte)Math.Clamp((int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f), 0, 255);
}

/// <summary>Retained GPU Texture2DArray realization of a compiled visual-animation asset.</summary>
public sealed class GpuAnimationTexture2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private bool _disposed;

    public GpuAnimationTexture2D(RhiResourceRegistry2D resources, GpuAnimationTextureAsset2D asset, string? label = null)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        Asset = asset ?? throw new ArgumentNullException(nameof(asset));
        Texture = resources.CreateTexture(new RhiTextureDescriptor2D(
            asset.Width,
            asset.Height,
            asset.Format,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray,
            asset.Layers,
            1,
            1,
            label ?? "gpu-animation-texture",
            RhiResourceResidency2D.GpuMutable), asset.Pixels.Span);
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public GpuAnimationTextureAsset2D Asset { get; }
    public RhiResourceHandle2D Texture { get; }

    /// <summary>Portable GLSL ES 3.00 helper; normalized samples reconstruct identically for RGBA8 and RGBA32F assets.</summary>
    public const string GlslPlaybackFunction = @"
vec4 a2dSampleAnimation(
    sampler2DArray animationTexture, float globalTime, float startTime, float speed,
    float duration, float loopFlag, int layer, int row, vec4 minimumValue, vec4 rangeValue)
{
    float elapsed=max(0.0,(globalTime-startTime)*speed);
    float t=loopFlag>0.5 ? mod(elapsed,max(duration,0.000001)) : min(elapsed,duration);
    ivec3 size=textureSize(animationTexture,0);
    float samplePosition=duration<=0.0 ? 0.0 : t/duration*float(max(size.x-1,0));
    int x0=int(floor(samplePosition)); int x1=min(x0+1,size.x-1); float f=fract(samplePosition);
    vec4 a=texelFetch(animationTexture,ivec3(x0,row,layer),0);
    vec4 b=texelFetch(animationTexture,ivec3(x1,row,layer),0);
    return minimumValue+mix(a,b,f)*rangeValue;
}";

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        if (_disposed || !_resources.IsAlive(Texture)) return;
        var bytesPerPixel = Asset.Format == RhiTextureFormat2D.Rgba32Float ? 16 : 4;
        var rowPitch = checked(Asset.Width * bytesPerPixel);
        var layerBytes = checked(rowPitch * Asset.Height);
        for (var layer = 0; layer < Asset.Layers; layer++)
            _resources.WriteTextureRegion(Texture, layer, 0, 0, 0, Asset.Width, Asset.Height,
                Asset.Pixels.Span.Slice(checked(layer * layerBytes), layerBytes), rowPitch);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        if (_resources.IsAlive(Texture)) _resources.Destroy(Texture);
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly record struct GpuAnimationInstanceState2D(float StartTime, float Speed, int ClipLayer, uint Loop)
{
    public const int SizeInBytes = 16;

    public static GpuAnimationInstanceState2D Create(float startTime, float speed, int clipLayer, bool loop)
    {
        if (!float.IsFinite(startTime)) throw new ArgumentOutOfRangeException(nameof(startTime));
        if (!float.IsFinite(speed) || speed < 0f || speed > 1024f) throw new ArgumentOutOfRangeException(nameof(speed));
        if (clipLayer < 0 || clipLayer > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(clipLayer));
        return new GpuAnimationInstanceState2D(startTime, speed, clipLayer, loop ? 1u : 0u);
    }
}

/// <summary>
/// Retained per-instance playback state. GPU global time advances animation; CPU writes occur only on Play/Speed/clip changes.
/// </summary>
public sealed class GpuAnimationStateBuffer2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly GpuAnimationInstanceState2D[] _states;
    private bool _disposed;
    private long _patchedStates;

    public GpuAnimationStateBuffer2D(RhiResourceRegistry2D resources, int capacity, string? label = null)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (capacity < 1 || capacity > 4_000_000) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        _states = new GpuAnimationInstanceState2D[capacity];
        Buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            checked(capacity * GpuAnimationInstanceState2D.SizeInBytes),
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
            label ?? "gpu-animation-instance-state",
            RhiResourceResidency2D.GpuMutable));
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public int Capacity { get; }
    public RhiResourceHandle2D Buffer { get; }
    public long PatchedStates => Interlocked.Read(ref _patchedStates);

    public bool SetState(int index, in GpuAnimationInstanceState2D state)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)Capacity) throw new ArgumentOutOfRangeException(nameof(index));
        if (_states[index] == state) return false;
        _states[index] = state;
        var value = state;
        _resources.WriteBuffer(Buffer, checked(index * GpuAnimationInstanceState2D.SizeInBytes), MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)));
        Interlocked.Increment(ref _patchedStates);
        return true;
    }

    public GpuAnimationInstanceState2D GetState(int index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)index >= (uint)Capacity) throw new ArgumentOutOfRangeException(nameof(index));
        return _states[index];
    }

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        if (_disposed || !_resources.IsAlive(Buffer)) return;
        _resources.WriteBuffer(Buffer, 0, MemoryMarshal.AsBytes(_states.AsSpan()));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        if (_resources.IsAlive(Buffer)) _resources.Destroy(Buffer);
    }
}
