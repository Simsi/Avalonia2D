using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Animation;

internal static class SpriteVisualAnimationGpuAbi2D
{
    public const int ClipRows = 7;
    public const int StateTexels = 5;
    public const int MaximumPortableClips = 256;
    public const int MaximumPortableStateLayers = 32; // Keeps the portable RHI texture byte size within Int32 addressability; WebGL2 guarantees at least 256 layers.
    public const int PortableTextureWidth = 2045; // 409 states * 5 texels; <= WebGL2 minimum MAX_TEXTURE_SIZE (2048).
    public const int PortableTextureHeight = 2048;
    public const int TargetSamplesPerSecond = 120;
    public const int MaximumClipSamples = 2048;
}

internal sealed class SpriteVisualAnimationGpuResources2D : IDisposable
{
    private readonly SpriteVisualAnimationRegistry2D _animations;
    private readonly RhiResourceRegistry2D _resources;
    private Vector4[] _stateTexels = new Vector4[SpriteVisualAnimationGpuAbi2D.StateTexels * 64];
    private SpriteHandle2D[] _stateOwners = new SpriteHandle2D[64];
    private bool[] _dirty = new bool[64];
    private int[] _dirtyIndices = new int[64];
    private int _dirtyCount;
    private int _maximumStateIndex;
    private int _stateTextureHeight = 1;
    private int _stateTextureLayers = 1;
    private long _compiledClipRevision = -1;
    private readonly List<RhiResourceHandle2D> _supersededResources = new(4);
    private bool _disposed;

    public SpriteVisualAnimationGpuResources2D(SpriteVisualAnimationRegistry2D animations, RhiResourceRegistry2D resources)
    {
        _animations = animations ?? throw new ArgumentNullException(nameof(animations));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        ClipTexture = CreateDummyClipTexture();
        StateTexture = CreateStateTexture(1, 1);
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public RhiResourceHandle2D ClipTexture { get; private set; }
    public RhiResourceHandle2D StateTexture { get; private set; }
    public RectF2D ComputeConservativeLocalBounds(in SpriteSnapshot2D sprite)
        => _animations.ComputeConservativeLocalBounds(sprite);
    public long UploadedStateBytes { get; private set; }
    public int UploadedStateRanges { get; private set; }
    public int ActiveStateHighWater => _maximumStateIndex;

    public void UpdateState(in SpriteSnapshot2D sprite)
    {
        var animation = sprite.VisualAnimation;
        if (!animation.IsActive) return;
        var zero = animation.StateIndex - 1;
        EnsureStateCapacity(zero + 1);
        var offset = zero * SpriteVisualAnimationGpuAbi2D.StateTexels;
        var primaryPlayback = EncodePlayback(animation.PrimarySpeed, animation.PrimaryPlaying);
        var secondaryPlayback = EncodePlayback(animation.SecondarySpeed, animation.SecondaryPlaying);
        var secondaryPacked = animation.SecondaryClipId == 0
            ? -1f
            : (float)((uint)(animation.SecondaryClipId - 1) | ((uint)animation.TransitionMask << 8));
        _stateTexels[offset] = new Vector4(sprite.Position.X, sprite.Position.Y, sprite.Size.X, sprite.Size.Y);
        _stateTexels[offset + 1] = new Vector4(sprite.Rotation, sprite.Pivot.X, sprite.Pivot.Y, sprite.Tint.A);
        _stateTexels[offset + 2] = new Vector4(sprite.Opacity, animation.PrimaryClockStart, animation.PrimaryLocalStart, primaryPlayback);
        _stateTexels[offset + 3] = new Vector4(animation.PrimaryClipId - 1, secondaryPacked, secondaryPlayback, animation.SecondaryClockStart);
        _stateTexels[offset + 4] = new Vector4(animation.SecondaryLocalStart, animation.TransitionClockStart, animation.TransitionDuration, 0f);
        _stateOwners[zero] = sprite.Handle;
        if (zero + 1 > _maximumStateIndex) _maximumStateIndex = zero + 1;
        MarkDirty(zero);
    }

    public void ClearState(int oneBasedStateIndex, SpriteHandle2D expectedOwner)
    {
        if (oneBasedStateIndex <= 0) return;
        var zero = oneBasedStateIndex - 1;
        if ((uint)zero >= (uint)(_stateTexels.Length / SpriteVisualAnimationGpuAbi2D.StateTexels)) return;
        // State slots may be recycled by the simulation before the renderer consumes both publications.
        // Never let a delayed detach erase a newer sprite that already owns the same compact GPU slot.
        if (_stateOwners[zero].IsValid && _stateOwners[zero] != expectedOwner) return;
        _stateOwners[zero] = default;
        _stateTexels.AsSpan(zero * SpriteVisualAnimationGpuAbi2D.StateTexels, SpriteVisualAnimationGpuAbi2D.StateTexels).Clear();

        if (zero + 1 == _maximumStateIndex)
        {
            // Collapse trailing released slots so a large transient animation population does not
            // pin its historical GPU state texture height/layer count forever. Dead tail texels do
            // not require an upload: no published instance can reference them, and a recycled slot
            // is fully overwritten and dirtied before it becomes visible again.
            var nextHighWater = zero;
            while (nextHighWater > 0 && !_stateOwners[nextHighWater - 1].IsValid) nextHighWater--;
            _maximumStateIndex = nextHighWater;
            DropDirtyTail(nextHighWater);
            TrimCpuStateCapacityIfSparse();
            return;
        }

        MarkDirty(zero);
    }

    /// <summary>Ensures clip/state textures and flushes only changed playback-state records. Returns true when texture handles changed.</summary>
    public bool Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        UploadedStateBytes = 0;
        UploadedStateRanges = 0;
        var handlesChanged = EnsureClipTexture();
        handlesChanged |= EnsureStateTextureCapacity();
        FlushDirtyStates();
        return handlesChanged;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        ReleaseSupersededResources();
        if (_resources.IsAlive(ClipTexture)) _resources.Destroy(ClipTexture);
        if (_resources.IsAlive(StateTexture)) _resources.Destroy(StateTexture);
    }

    private bool EnsureClipTexture()
    {
        var revision = _animations.ClipRevision;
        if (revision == _compiledClipRevision) return false;
        var clips = _animations.CaptureClips();
        if (clips.Length > SpriteVisualAnimationGpuAbi2D.MaximumPortableClips)
            throw new NotSupportedException($"A single portable GPU visual-animation bank supports at most {SpriteVisualAnimationGpuAbi2D.MaximumPortableClips} clips; split the content into separate sprite stores/renderers.");
        var replacement = clips.Length == 0 ? CreateDummyClipTexture() : CreateCompiledClipTexture(clips);
        var old = ClipTexture;
        ClipTexture = replacement;
        _compiledClipRevision = revision;
        QueueSupersededResource(old);
        return true;
    }

    private RhiResourceHandle2D CreateCompiledClipTexture(AnimationClip2D[] clips)
    {
        var width = 2;
        foreach (var clip in clips) width = Math.Max(width, GetClipSampleCount(clip));
        var pixels = new float[checked(width * SpriteVisualAnimationGpuAbi2D.ClipRows * clips.Length * 4)];
        for (var layer = 0; layer < clips.Length; layer++) CompileClip(clips[layer], layer, width, pixels);
        var descriptor = new RhiTextureDescriptor2D(
            width, SpriteVisualAnimationGpuAbi2D.ClipRows, RhiTextureFormat2D.Rgba32Float,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray, clips.Length, 1, 1,
            "sprite-visual-animation-clips", RhiResourceResidency2D.GpuMutable);
        return _resources.CreateTexture(descriptor, MemoryMarshal.AsBytes(pixels.AsSpan()));
    }

    private static int GetClipSampleCount(AnimationClip2D clip)
        => Math.Min(
            SpriteVisualAnimationGpuAbi2D.MaximumClipSamples,
            Math.Max(2, checked((int)MathF.Ceiling(clip.Duration * SpriteVisualAnimationGpuAbi2D.TargetSamplesPerSecond) + 1)));

    private static void CompileClip(AnimationClip2D clip, int layer, int width, float[] pixels)
    {
        AnimationTrack2D? position = null, size = null, rotation = null, opacity = null, tint = null, uv = null, pivot = null;
        uint mask = 0, stepMask = 0;
        foreach (var track in clip.Tracks)
        {
            var bit = 1u << ((int)track.Property - 1);
            mask |= bit;
            var keys = track.Keyframes;
            var allStep = true;
            for (var keyIndex = 0; keyIndex < keys.Length - 1; keyIndex++)
                allStep &= keys[keyIndex].Interpolation == AnimationInterpolation2D.Step;
            if (allStep) stepMask |= bit;
            switch (track.Property)
            {
                case AnimationProperty2D.Position: position = track; break;
                case AnimationProperty2D.Size: size = track; break;
                case AnimationProperty2D.Rotation: rotation = track; break;
                case AnimationProperty2D.Opacity: opacity = track; break;
                case AnimationProperty2D.Tint: tint = track; break;
                case AnimationProperty2D.UvRect: uv = track; break;
                case AnimationProperty2D.Pivot: pivot = track; break;
            }
        }
        var sampleCount = Math.Min(width, GetClipSampleCount(clip));
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var time = sampleCount <= 1 ? 0f : clip.Duration * (sample / (float)(sampleCount - 1));
            var p = position?.Sample(time).AsVector2() ?? Vector2.Zero;
            var sz = size?.Sample(time).AsVector2() ?? Vector2.One;
            var r = rotation?.Sample(time).AsFloat() ?? 0f;
            var pv = pivot?.Sample(time).AsVector2() ?? Vector2.Zero;
            var u = uv?.Sample(time).AsVector4() ?? Vector4.Zero;
            var c = tint?.Sample(time).Data ?? Vector4.One;
            var o = opacity?.Sample(time).AsFloat() ?? 1f;
            Write(pixels, width, layer, 0, sample, new Vector4(p, 0f, 0f));
            Write(pixels, width, layer, 1, sample, new Vector4(sz, 0f, 0f));
            Write(pixels, width, layer, 2, sample, new Vector4(r, pv.X, pv.Y, 0f));
            Write(pixels, width, layer, 3, sample, u);
            Write(pixels, width, layer, 4, sample, c);
            Write(pixels, width, layer, 5, sample, new Vector4(o, 0f, 0f, 0f));
        }
        var packedMask = mask | (stepMask << 8);
        Write(pixels, width, layer, 6, 0, new Vector4(clip.Duration, clip.Loop ? 1f : 0f, packedMask, sampleCount));
    }

    private static void Write(float[] pixels, int width, int layer, int row, int x, in Vector4 value)
    {
        var offset = checked((((layer * SpriteVisualAnimationGpuAbi2D.ClipRows + row) * width) + x) * 4);
        pixels[offset] = value.X; pixels[offset + 1] = value.Y; pixels[offset + 2] = value.Z; pixels[offset + 3] = value.W;
    }

    private RhiResourceHandle2D CreateDummyClipTexture()
    {
        var data = new float[2 * SpriteVisualAnimationGpuAbi2D.ClipRows * 4];
        return _resources.CreateTexture(new RhiTextureDescriptor2D(
            2, SpriteVisualAnimationGpuAbi2D.ClipRows, RhiTextureFormat2D.Rgba32Float,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray, 1, 1, 1,
            "sprite-visual-animation-clips-empty", RhiResourceResidency2D.GpuMutable), MemoryMarshal.AsBytes(data.AsSpan()));
    }

    private bool EnsureStateTextureCapacity()
    {
        var required = Math.Max(1, _maximumStateIndex);
        const int statesPerRow = SpriteVisualAnimationGpuAbi2D.PortableTextureWidth / SpriteVisualAnimationGpuAbi2D.StateTexels;
        var rows = Math.Max(1, (required + statesPerRow - 1) / statesPerRow);
        var height = rows >= SpriteVisualAnimationGpuAbi2D.PortableTextureHeight
            ? SpriteVisualAnimationGpuAbi2D.PortableTextureHeight
            : RoundUpPowerOfTwo(rows);
        var layers = Math.Max(1, (rows + height - 1) / height);
        if (layers > SpriteVisualAnimationGpuAbi2D.MaximumPortableStateLayers)
            throw new NotSupportedException($"Portable GPU visual-animation state supports at most {statesPerRow * SpriteVisualAnimationGpuAbi2D.PortableTextureHeight * SpriteVisualAnimationGpuAbi2D.MaximumPortableStateLayers:N0} simultaneous animated sprites in one sprite renderer; split the content across renderers/stores instead of falling back to CPU animation.");
        if (height == _stateTextureHeight && layers == _stateTextureLayers) return false;
        var replacement = CreateStateTexture(height, layers);
        var old = StateTexture;
        StateTexture = replacement;
        _stateTextureHeight = height;
        _stateTextureLayers = layers;
        QueueSupersededResource(old);
        MarkAllStatesDirty();
        return true;
    }

    private static int RoundUpPowerOfTwo(int value)
    {
        var result = 1;
        while (result < value) result = checked(result << 1);
        return result;
    }

    private RhiResourceHandle2D CreateStateTexture(int height, int layers)
        => _resources.CreateTexture(new RhiTextureDescriptor2D(
            SpriteVisualAnimationGpuAbi2D.PortableTextureWidth, height, RhiTextureFormat2D.Rgba32Float,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray, layers, 1, 1,
            "sprite-visual-animation-state", RhiResourceResidency2D.GpuMutable));

    private static float EncodePlayback(float speed, bool playing)
    {
        // +/- (speed + 1) stores speed and the playing bit in one exactly representable float; +1 avoids ambiguous -0 at speed 0.
        var encoded = speed + 1f;
        return playing ? encoded : -encoded;
    }

    private void FlushDirtyStates()
    {
        if (_dirtyCount == 0) return;
        Array.Sort(_dirtyIndices, 0, _dirtyCount);
        const int statesPerRow = SpriteVisualAnimationGpuAbi2D.PortableTextureWidth / SpriteVisualAnimationGpuAbi2D.StateTexels;
        var cursor = 0;
        while (cursor < _dirtyCount)
        {
            var start = _dirtyIndices[cursor];
            var row = start / statesPerRow;
            var end = start + 1;
            cursor++;
            while (cursor < _dirtyCount && _dirtyIndices[cursor] == end && _dirtyIndices[cursor] / statesPerRow == row)
            {
                end++;
                cursor++;
            }
            var layer = row / _stateTextureHeight;
            var y = row % _stateTextureHeight;
            var x = (start % statesPerRow) * SpriteVisualAnimationGpuAbi2D.StateTexels;
            var count = end - start;
            var texelCount = count * SpriteVisualAnimationGpuAbi2D.StateTexels;
            var bytes = MemoryMarshal.AsBytes(_stateTexels.AsSpan(start * SpriteVisualAnimationGpuAbi2D.StateTexels, texelCount));
            _resources.WriteTextureRegion(StateTexture, layer, 0, x, y, texelCount, 1, bytes);
            UploadedStateBytes += bytes.Length;
            UploadedStateRanges++;
        }
        for (var index = 0; index < _dirtyCount; index++) _dirty[_dirtyIndices[index]] = false;
        _dirtyCount = 0;
    }

    private void EnsureStateCapacity(int required)
    {
        if (_dirty.Length >= required) return;
        var capacity = Math.Max(64, _dirty.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _dirty, capacity);
        Array.Resize(ref _stateOwners, capacity);
        Array.Resize(ref _stateTexels, checked(capacity * SpriteVisualAnimationGpuAbi2D.StateTexels));
        if (_dirtyIndices.Length < capacity) Array.Resize(ref _dirtyIndices, capacity);
    }

    private void MarkDirty(int zeroBased)
    {
        EnsureStateCapacity(zeroBased + 1);
        if (_dirty[zeroBased]) return;
        _dirty[zeroBased] = true;
        if (_dirtyCount == _dirtyIndices.Length) Array.Resize(ref _dirtyIndices, checked(_dirtyIndices.Length * 2));
        _dirtyIndices[_dirtyCount++] = zeroBased;
    }

    private void MarkAllStatesDirty()
    {
        // Holes below the retained high-water are unowned and never sampled by a live sprite.
        // Re-uploading them after context loss or texture recreation only burns bandwidth; a recycled
        // slot is fully overwritten and marked dirty by UpdateState before it can become visible again.
        for (var index = 0; index < _maximumStateIndex; index++)
            if (_stateOwners[index].IsValid) MarkDirty(index);
    }

    private void DropDirtyTail(int exclusiveHighWater)
    {
        var write = 0;
        for (var read = 0; read < _dirtyCount; read++)
        {
            var index = _dirtyIndices[read];
            if (index >= exclusiveHighWater)
            {
                _dirty[index] = false;
                continue;
            }
            _dirtyIndices[write++] = index;
        }
        _dirtyCount = write;
    }

    private void TrimCpuStateCapacityIfSparse()
    {
        var capacity = _stateOwners.Length;
        if (capacity <= 64 || _maximumStateIndex * 4 > capacity) return;
        var target = 64;
        var required = Math.Max(64, checked(_maximumStateIndex * 2));
        while (target < required) target = checked(target * 2);
        if (target >= capacity) return;

        Array.Resize(ref _dirty, target);
        Array.Resize(ref _stateOwners, target);
        Array.Resize(ref _stateTexels, checked(target * SpriteVisualAnimationGpuAbi2D.StateTexels));
        Array.Resize(ref _dirtyIndices, target);
    }

    private void QueueSupersededResource(RhiResourceHandle2D handle)
    {
        if (handle.IsValid) _supersededResources.Add(handle);
    }

    public void ReleaseSupersededResources()
    {
        // Multiple clip recompiles or state-texture resizes can occur before the renderer has rebuilt
        // bind groups and reaches its release point. Retain every displaced handle so no older GPU
        // allocation is orphaned when a later replacement supersedes the same resource again.
        for (var index = 0; index < _supersededResources.Count; index++)
        {
            var handle = _supersededResources[index];
            if (_resources.IsAlive(handle)) _resources.Destroy(handle);
        }
        _supersededResources.Clear();
    }

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        if (_disposed) return;
        // Clip data is recoverable from immutable AnimationClip2D assets, so do not retain a potentially large
        // CPU pixel mirror. Recompile once on the next recorded frame; state records are likewise republished K-sized.
        _compiledClipRevision = -1;
        MarkAllStatesDirty();
    }
}
