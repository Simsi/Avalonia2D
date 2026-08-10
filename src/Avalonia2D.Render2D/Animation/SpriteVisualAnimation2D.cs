using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Animation;

/// <summary>Properties that can be blended during a GPU visual-animation transition.</summary>
[Flags]
public enum AnimationPropertyMask2D : uint
{
    None = 0,
    Position = 1u << 0,
    Size = 1u << 1,
    Rotation = 1u << 2,
    Opacity = 1u << 3,
    Tint = 1u << 4,
    UvRect = 1u << 5,
    Pivot = 1u << 6,
    Transform = Position | Size | Rotation | Pivot,
    Color = Tint | Opacity,
    AllVisual = Position | Size | Rotation | Opacity | Tint | UvRect | Pivot
}

/// <summary>Store-local immutable clip handle used by the GPU visual-animation path.</summary>
public readonly record struct SpriteVisualAnimationClipHandle2D(uint RegistryId, ushort Id)
{
    public bool IsValid => RegistryId != 0 && Id != 0;
    public override string ToString() => IsValid ? $"VisualClip:{RegistryId}/{Id}" : "VisualClip:Invalid";
}

/// <summary>
/// Retained playback state copied into immutable sprite snapshots. Times are based on the registry's
/// monotonic visual clock, so rendering can evaluate animation at display frequency without per-sprite CPU updates.
/// </summary>
internal readonly record struct SpriteVisualAnimationState2D(
    int StateIndex,
    ushort PrimaryClipId,
    ushort SecondaryClipId,
    float PrimaryClockStart,
    float PrimaryLocalStart,
    float PrimarySpeed,
    float SecondaryClockStart,
    float SecondaryLocalStart,
    float SecondarySpeed,
    float TransitionClockStart,
    float TransitionDuration,
    AnimationPropertyMask2D TransitionMask,
    uint Flags)
{
    public const uint PrimaryPlayingFlag = 1u << 0;
    public const uint SecondaryPlayingFlag = 1u << 1;
    public bool IsActive => StateIndex > 0 && PrimaryClipId != 0;
    public bool PrimaryPlaying => (Flags & PrimaryPlayingFlag) != 0;
    public bool SecondaryPlaying => (Flags & SecondaryPlayingFlag) != 0;
}

/// <summary>
/// Sprite-store-owned visual-animation registry. Clip registration and playback mutations are cold-path operations;
/// steady-state playback is evaluated in the sprite vertex shader from a single monotonic clock sample per render frame.
/// </summary>
public sealed class SpriteVisualAnimationRegistry2D
{
    private static int s_nextRegistryId;
    private readonly SpriteStore2D _store;
    private readonly object _clipGate = new();
    private readonly List<AnimationClip2D> _clips = new();
    private readonly Dictionary<AnimationClip2D, ushort> _clipIds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<VisualAnimationPlayer2D> _eventPlayers = new(ReferenceEqualityComparer.Instance);
    private readonly List<VisualAnimationPlayer2D> _eventDispatchScratch = new();
    private SpriteVisualAnimationState2D[] _statesBySpriteSlot;
    private uint[] _stateGenerations;
    private int[] _freeStateSlots = new int[16];
    private int _freeStateCount;
    private int _nextStateSlot;
    private long _clipRevision;
    private readonly long _clockOrigin = Stopwatch.GetTimestamp();

    internal SpriteVisualAnimationRegistry2D(SpriteStore2D store, int initialSpriteCapacity)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (initialSpriteCapacity < 1) throw new ArgumentOutOfRangeException(nameof(initialSpriteCapacity));
        RegistryId = unchecked((uint)Interlocked.Increment(ref s_nextRegistryId));
        if (RegistryId == 0) RegistryId = unchecked((uint)Interlocked.Increment(ref s_nextRegistryId));
        _statesBySpriteSlot = new SpriteVisualAnimationState2D[initialSpriteCapacity];
        _stateGenerations = new uint[initialSpriteCapacity];
    }

    public uint RegistryId { get; }
    public int ClipCount { get { lock (_clipGate) return _clips.Count; } }
    public long ClipRevision => Interlocked.Read(ref _clipRevision);
    public int AllocatedStateSlots => Volatile.Read(ref _nextStateSlot) - Volatile.Read(ref _freeStateCount);
    public double CurrentTimeSeconds => (Stopwatch.GetTimestamp() - _clockOrigin) / (double)Stopwatch.Frequency;

    public SpriteVisualAnimationClipHandle2D Register(AnimationClip2D clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        lock (_clipGate)
        {
            if (_clipIds.TryGetValue(clip, out var existing)) return new SpriteVisualAnimationClipHandle2D(RegistryId, existing);
            if (_clips.Count >= SpriteVisualAnimationGpuAbi2D.MaximumPortableClips)
                throw new NotSupportedException($"A portable GPU visual-animation bank supports at most {SpriteVisualAnimationGpuAbi2D.MaximumPortableClips} clips per sprite store/renderer; partition independent animation banks instead of falling back to CPU sampling.");
            ValidateVisualClip(clip);
            var id = checked((ushort)(_clips.Count + 1));
            _clips.Add(clip);
            _clipIds.Add(clip, id);
            Interlocked.Increment(ref _clipRevision);
            return new SpriteVisualAnimationClipHandle2D(RegistryId, id);
        }
    }

    public VisualAnimationPlayer2D CreatePlayer(SpriteHandle2D sprite, AnimationClip2D clip, bool play = true)
    {
        Attach(sprite, clip, play);
        return new VisualAnimationPlayer2D(this, sprite);
    }

    /// <summary>
    /// Attaches a GPU clip without allocating a player object. Intended for very large homogeneous visual populations
    /// where playback is authored in bulk and no per-entity control/event object is required.
    /// </summary>
    public void Attach(SpriteHandle2D sprite, AnimationClip2D clip, bool play = true, float startTime = 0f, float speed = 1f)
    {
        _store.ValidateVisualAnimationOwner(sprite);
        ArgumentNullException.ThrowIfNull(clip);
        ValidatePlaybackArguments(clip, startTime, speed);
        var handle = Register(clip);
        AttachRegistered(sprite, clip, handle.Id, play, startTime, speed, (float)CurrentTimeSeconds);
    }

    /// <summary>
    /// Bulk GPU attachment for homogeneous populations. The clip is validated/registered and the monotonic clock is
    /// sampled once for the entire span; no per-sprite player object or per-sprite clip-registry lock is created.
    /// </summary>
    public int AttachBatch(
        ReadOnlySpan<SpriteHandle2D> sprites,
        AnimationClip2D clip,
        bool play = true,
        float startTime = 0f,
        float speed = 1f,
        float phaseStepSeconds = 0f)
    {
        _store.EnsureVisualAnimationOwnerThread();
        ArgumentNullException.ThrowIfNull(clip);
        ValidatePlaybackArguments(clip, startTime, speed);
        if (!float.IsFinite(phaseStepSeconds)) throw new ArgumentOutOfRangeException(nameof(phaseStepSeconds));
        if (sprites.IsEmpty) return 0;
        for (var index = 0; index < sprites.Length; index++)
        {
            _store.ValidateVisualAnimationOwner(sprites[index]);
            var phase = startTime + (double)phaseStepSeconds * index;
            if (!double.IsFinite(phase) || (!clip.Loop && (phase < 0d || phase > clip.Duration)))
                throw new ArgumentOutOfRangeException(nameof(phaseStepSeconds), "Batch phase offsets must be finite and stay inside a non-looping clip duration.");
        }

        var handle = Register(clip);
        var now = (float)CurrentTimeSeconds;
        for (var index = 0; index < sprites.Length; index++)
        {
            var phase = startTime + (double)phaseStepSeconds * index;
            var localStart = clip.Loop
                ? (float)((phase % clip.Duration + clip.Duration) % clip.Duration)
                : (float)phase;
            AttachRegistered(sprites[index], clip, handle.Id, play, localStart, speed, now);
        }
        return sprites.Length;
    }

    private void AttachRegistered(SpriteHandle2D sprite, AnimationClip2D clip, ushort clipId, bool play, float startTime, float speed, float now)
    {
        var stateIndex = EnsureStateSlot(sprite);
        var localStart = startTime == clip.Duration && clip.Loop ? 0f : startTime;
        var state = new SpriteVisualAnimationState2D(
            stateIndex, clipId, 0, now, localStart, speed, 0f, 0f, 1f, 0f, 0f,
            AnimationPropertyMask2D.AllVisual, play ? SpriteVisualAnimationState2D.PrimaryPlayingFlag : 0u);
        SetState(sprite, state);
    }

    private static void ValidatePlaybackArguments(AnimationClip2D clip, float startTime, float speed)
    {
        if (!float.IsFinite(startTime) || startTime < 0f || startTime > clip.Duration) throw new ArgumentOutOfRangeException(nameof(startTime));
        if (!float.IsFinite(speed) || speed < 0f || speed > 128f) throw new ArgumentOutOfRangeException(nameof(speed));
    }

    /// <summary>Detaches retained GPU visual-animation state. No CPU animation fallback is created.</summary>
    public bool Detach(SpriteHandle2D sprite)
    {
        _store.ValidateVisualAnimationOwner(sprite);
        if (!GetStateForSnapshot(sprite).IsActive) return false;
        Detach(sprite, notifyStore: true);
        return true;
    }

    /// <summary>Bulk detach counterpart to <see cref="AttachBatch"/>. Returns the number of active GPU states removed.</summary>
    public int DetachBatch(ReadOnlySpan<SpriteHandle2D> sprites)
    {
        _store.EnsureVisualAnimationOwnerThread();
        for (var index = 0; index < sprites.Length; index++) _store.ValidateVisualAnimationOwner(sprites[index]);
        var removed = 0;
        for (var index = 0; index < sprites.Length; index++)
        {
            var sprite = sprites[index];
            if (!GetStateForSnapshot(sprite).IsActive) continue;
            Detach(sprite, notifyStore: true);
            removed++;
        }
        return removed;
    }

    internal AnimationClip2D[] CaptureClips()
    {
        lock (_clipGate) return _clips.ToArray();
    }

    internal AnimationClip2D GetClip(ushort clipId)
    {
        if (clipId == 0) throw new ArgumentOutOfRangeException(nameof(clipId));
        lock (_clipGate)
        {
            var index = clipId - 1;
            if ((uint)index >= (uint)_clips.Count) throw new InvalidOperationException($"Visual-animation clip id {clipId} is stale.");
            return _clips[index];
        }
    }

    internal SpriteVisualAnimationState2D GetStateForSnapshot(SpriteHandle2D sprite)
    {
        var slot = sprite.Index;
        if ((uint)slot >= (uint)_statesBySpriteSlot.Length || _stateGenerations[slot] != sprite.Generation) return default;
        return _statesBySpriteSlot[slot];
    }

    internal SpriteVisualAnimationState2D RequireState(SpriteHandle2D sprite)
    {
        _store.ValidateVisualAnimationOwner(sprite);
        var state = GetStateForSnapshot(sprite);
        if (!state.IsActive) throw new InvalidOperationException($"Sprite {sprite} has no visual animation.");
        return state;
    }

    /// <summary>
    /// Computes a conservative local-space visibility envelope from clip keyframe extrema. This is a cold-path retained
    /// calculation: steady-state GPU playback never samples animation values on the CPU and therefore never dirties culling.
    /// Rotation is handled by a radius envelope so interpolated angles remain covered without per-frame refits.
    /// </summary>
    internal RectF2D ComputeConservativeLocalBounds(in SpriteSnapshot2D sprite)
    {
        var state = sprite.VisualAnimation;
        if (!state.IsActive) return ComputeBaseBounds(sprite.Position, sprite.Size, sprite.Pivot);

        var bounds = ComputeClipBounds(GetClip(state.PrimaryClipId), sprite);
        if (state.SecondaryClipId != 0) bounds = Union(bounds, ComputeClipBounds(GetClip(state.SecondaryClipId), sprite));
        return Union(bounds, ComputeBaseBounds(sprite.Position, sprite.Size, sprite.Pivot));
    }

    private static RectF2D ComputeClipBounds(AnimationClip2D clip, in SpriteSnapshot2D sprite)
    {
        var minPos = sprite.Position;
        var maxPos = sprite.Position;
        var maxSize = sprite.Size;
        var minPivot = sprite.Pivot;
        var maxPivot = sprite.Pivot;

        foreach (ref readonly var track in clip.Tracks)
        {
            switch (track.Property)
            {
                case AnimationProperty2D.Position:
                    minPos = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                    maxPos = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                    foreach (ref readonly var key in track.Keyframes)
                    {
                        var value = key.Value.AsVector2();
                        minPos = Vector2.Min(minPos, value);
                        maxPos = Vector2.Max(maxPos, value);
                    }
                    break;
                case AnimationProperty2D.Size:
                    maxSize = Vector2.Zero;
                    foreach (ref readonly var key in track.Keyframes) maxSize = Vector2.Max(maxSize, key.Value.AsVector2());
                    break;
                case AnimationProperty2D.Pivot:
                    minPivot = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
                    maxPivot = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
                    foreach (ref readonly var key in track.Keyframes)
                    {
                        var value = key.Value.AsVector2();
                        minPivot = Vector2.Min(minPivot, value);
                        maxPivot = Vector2.Max(maxPivot, value);
                    }
                    break;
            }
        }

        var pivotAbsX = MathF.Max(MathF.Max(MathF.Abs(minPivot.X), MathF.Abs(maxPivot.X)), MathF.Max(MathF.Abs(1f - minPivot.X), MathF.Abs(1f - maxPivot.X)));
        var pivotAbsY = MathF.Max(MathF.Max(MathF.Abs(minPivot.Y), MathF.Abs(maxPivot.Y)), MathF.Max(MathF.Abs(1f - minPivot.Y), MathF.Abs(1f - maxPivot.Y)));
        var radiusX = pivotAbsX * maxSize.X;
        var radiusY = pivotAbsY * maxSize.Y;
        var radius = MathF.Sqrt(radiusX * radiusX + radiusY * radiusY);
        return new RectF2D(minPos.X - radius, minPos.Y - radius, (maxPos.X - minPos.X) + radius * 2f, (maxPos.Y - minPos.Y) + radius * 2f);
    }

    private static RectF2D ComputeBaseBounds(Vector2 position, Vector2 size, Vector2 pivot)
    {
        var left = position.X - pivot.X * size.X;
        var top = position.Y - pivot.Y * size.Y;
        return new RectF2D(left, top, size.X, size.Y);
    }

    private static RectF2D Union(in RectF2D a, in RectF2D b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        var left = MathF.Min(a.Left, b.Left);
        var top = MathF.Min(a.Top, b.Top);
        var right = MathF.Max(a.Right, b.Right);
        var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new RectF2D(left, top, right - left, bottom - top);
    }

    internal void SetState(SpriteHandle2D sprite, in SpriteVisualAnimationState2D state)
    {
        _store.ValidateVisualAnimationOwner(sprite);
        EnsureSpriteCapacity(sprite.Index + 1);
        _statesBySpriteSlot[sprite.Index] = state;
        _stateGenerations[sprite.Index] = sprite.Generation;
        _store.NotifyVisualAnimationChanged(sprite);
    }

    internal void Detach(SpriteHandle2D sprite, bool notifyStore)
    {
        if ((uint)sprite.Index >= (uint)_statesBySpriteSlot.Length || _stateGenerations[sprite.Index] != sprite.Generation) return;
        var state = _statesBySpriteSlot[sprite.Index];
        _statesBySpriteSlot[sprite.Index] = default;
        _stateGenerations[sprite.Index] = 0;
        if (state.StateIndex > 0) ReleaseStateSlot(state.StateIndex);
        if (notifyStore) _store.NotifyVisualAnimationChanged(sprite);
    }

    internal void EnsureSpriteCapacity(int required)
    {
        if (required <= _statesBySpriteSlot.Length) return;
        var capacity = Math.Max(16, _statesBySpriteSlot.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _statesBySpriteSlot, capacity);
        Array.Resize(ref _stateGenerations, capacity);
    }

    internal void SetEventTracking(VisualAnimationPlayer2D player, bool enabled)
    {
        _store.EnsureVisualAnimationOwnerThread();
        if (enabled) _eventPlayers.Add(player); else _eventPlayers.Remove(player);
    }

    /// <summary>
    /// Dispatches CPU animation events only for players that actually have event subscribers. The normal visual-animation
    /// population is never scanned and no visual property is sampled on the CPU.
    /// </summary>
    public int DispatchEvents()
    {
        _store.EnsureVisualAnimationOwnerThread();
        if (_eventPlayers.Count == 0) return 0;
        var delivered = 0;
        _eventDispatchScratch.Clear();
        foreach (var player in _eventPlayers) _eventDispatchScratch.Add(player);
        for (var index = 0; index < _eventDispatchScratch.Count; index++)
        {
            var player = _eventDispatchScratch[index];
            if (!_eventPlayers.Contains(player)) continue; // callback in an earlier player may have unsubscribed it.
            if (!player.IsAlive)
            {
                _eventPlayers.Remove(player);
                continue;
            }
            delivered += player.DispatchPendingEvents();
        }
        _eventDispatchScratch.Clear();
        return delivered;
    }

    internal void Dispose()
    {
        _eventPlayers.Clear();
        _eventDispatchScratch.Clear();
        Array.Clear(_statesBySpriteSlot);
        Array.Clear(_stateGenerations);
    }

    private int EnsureStateSlot(SpriteHandle2D sprite)
    {
        var existing = GetStateForSnapshot(sprite);
        if (existing.StateIndex > 0) return existing.StateIndex;
        int zeroBased;
        if (_freeStateCount > 0)
        {
            // Released state slots are a min-heap rather than a LIFO stack. Reusing the lowest hole first keeps
            // the GPU state-texture high-water compact after large detach/re-attach waves. This is a cold-path
            // O(log N) mutation and removes persistent GPU residency inflation without adding steady-frame work.
            zeroBased = _freeStateSlots[0];
            var last = _freeStateSlots[--_freeStateCount];
            if (_freeStateCount > 0)
            {
                var parent = 0;
                while (true)
                {
                    var left = parent * 2 + 1;
                    if (left >= _freeStateCount) break;
                    var right = left + 1;
                    var child = right < _freeStateCount && _freeStateSlots[right] < _freeStateSlots[left] ? right : left;
                    if (_freeStateSlots[child] >= last) break;
                    _freeStateSlots[parent] = _freeStateSlots[child];
                    parent = child;
                }
                _freeStateSlots[parent] = last;
            }
        }
        else zeroBased = _nextStateSlot++;
        return checked(zeroBased + 1);
    }

    private void ReleaseStateSlot(int oneBased)
    {
        var zeroBased = oneBased - 1;
        if (zeroBased < 0) return;
        if (_freeStateCount == _freeStateSlots.Length) Array.Resize(ref _freeStateSlots, checked(_freeStateSlots.Length * 2));
        var child = _freeStateCount++;
        while (child > 0)
        {
            var parent = (child - 1) / 2;
            if (_freeStateSlots[parent] <= zeroBased) break;
            _freeStateSlots[child] = _freeStateSlots[parent];
            child = parent;
        }
        _freeStateSlots[child] = zeroBased;
    }

    private static void ValidateVisualClip(AnimationClip2D clip)
    {
        foreach (ref readonly var track in clip.Tracks)
        {
            var propertyId = (ushort)track.Property;
            if (propertyId < (ushort)AnimationProperty2D.Position || propertyId > (ushort)AnimationProperty2D.Pivot)
                throw new NotSupportedException($"Animation property {track.Property} is simulation/custom data and cannot be registered as a visual GPU clip.");
            var expectedKind = track.Property switch
            {
                AnimationProperty2D.Position or AnimationProperty2D.Size or AnimationProperty2D.Pivot => AnimationValueKind2D.Vector2,
                AnimationProperty2D.Rotation or AnimationProperty2D.Opacity => AnimationValueKind2D.Float,
                AnimationProperty2D.Tint => AnimationValueKind2D.Color,
                AnimationProperty2D.UvRect => AnimationValueKind2D.Vector4,
                _ => throw new NotSupportedException($"Animation property {track.Property} is not a GPU visual-animation property.")
            };
            if (track.ValueKind != expectedKind)
                throw new ArgumentException($"GPU visual-animation property {track.Property} requires {expectedKind} values, but the track contains {track.ValueKind} values.", nameof(clip));

            foreach (ref readonly var key in track.Keyframes)
            {
                switch (track.Property)
                {
                    case AnimationProperty2D.Size:
                        var size = key.Value.AsVector2();
                        if (size.X <= 0f || size.Y <= 0f) throw new ArgumentException("GPU visual-animation size keyframes must stay positive.", nameof(clip));
                        break;
                    case AnimationProperty2D.Opacity:
                        var opacity = key.Value.AsFloat();
                        if (opacity < 0f || opacity > 1f) throw new ArgumentException("GPU visual-animation opacity keyframes must be in [0,1].", nameof(clip));
                        break;
                    case AnimationProperty2D.Pivot:
                        var pivot = key.Value.AsVector2();
                        if (pivot.X < -16f || pivot.X > 16f || pivot.Y < -16f || pivot.Y > 16f)
                            throw new ArgumentException("GPU visual-animation pivot keyframes must be in [-16,16].", nameof(clip));
                        break;
                    case AnimationProperty2D.UvRect:
                        var uv = key.Value.AsVector4();
                        new SpriteUvRect2D(uv.X, uv.Y, uv.Z, uv.W).Validate();
                        break;
                }
            }
        }
    }

    private sealed class ReferenceEqualityComparer : IEqualityComparer<AnimationClip2D>, IEqualityComparer<VisualAnimationPlayer2D>
    {
        public static readonly ReferenceEqualityComparer Instance = new();
        public bool Equals(AnimationClip2D? x, AnimationClip2D? y) => ReferenceEquals(x, y);
        public int GetHashCode(AnimationClip2D obj) => RuntimeHelpers.GetHashCode(obj);
        public bool Equals(VisualAnimationPlayer2D? x, VisualAnimationPlayer2D? y) => ReferenceEquals(x, y);
        public int GetHashCode(VisualAnimationPlayer2D obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>
/// GPU-first visual animation player. Play/Stop/Seek/Speed/CrossFade mutate a compact retained playback record;
/// Update is intentionally absent because steady-state visual animation requires no per-entity CPU work.
/// </summary>
public sealed class VisualAnimationPlayer2D
{
    private readonly SpriteVisualAnimationRegistry2D _registry;
    private readonly SpriteHandle2D _sprite;
    private EventHandler<AnimationEventReachedEventArgs2D>? _eventReached;
    private ushort _eventClipId;
    private double _eventCursor;
    private int _eventMutationVersion;

    internal VisualAnimationPlayer2D(SpriteVisualAnimationRegistry2D registry, SpriteHandle2D sprite)
    {
        _registry = registry;
        _sprite = sprite;
        var state = registry.RequireState(sprite);
        var now = registry.CurrentTimeSeconds;
        _eventClipId = EffectiveClipId(state, (float)now);
        var secondary = state.SecondaryClipId != 0 && _eventClipId == state.SecondaryClipId;
        _eventCursor = ResolvePlaybackCursor(state, registry.GetClip(_eventClipId), now, secondary);
    }

    public event EventHandler<AnimationEventReachedEventArgs2D>? EventReached
    {
        add
        {
            _registry.RequireState(_sprite);
            var wasEmpty = _eventReached is null;
            _eventReached += value;
            if (wasEmpty && _eventReached is not null)
            {
                // No CPU event service runs while a visual player has no subscribers. Rebase at the instant
                // the first handler becomes active so subscription never retroactively replays events that
                // occurred while nobody was listening (and cannot create an arbitrary catch-up spike).
                RebaseEventCursorToCurrent();
                _registry.SetEventTracking(this, true);
            }
        }
        remove
        {
            _registry.RequireState(_sprite);
            _eventReached -= value;
            if (_eventReached is null) _registry.SetEventTracking(this, false);
        }
    }

    public bool IsAlive => _sprite.IsValid && _registry.GetStateForSnapshot(_sprite).IsActive;
    public AnimationClip2D Clip
    {
        get
        {
            var state = _registry.RequireState(_sprite);
            return _registry.GetClip(EffectiveClipId(state, (float)_registry.CurrentTimeSeconds));
        }
    }
    public float Time
    {
        get
        {
            var now = (float)_registry.CurrentTimeSeconds;
            var state = _registry.RequireState(_sprite);
            var clipId = EffectiveClipId(state, now);
            return ResolveLocalTime(state, _registry.GetClip(clipId), now, state.SecondaryClipId != 0 && clipId == state.SecondaryClipId);
        }
    }
    public bool IsPlaying
    {
        get
        {
            var now = (float)_registry.CurrentTimeSeconds;
            var state = _registry.RequireState(_sprite);
            var secondary = state.SecondaryClipId != 0 && TransitionWeight(state, now) >= 1f;
            var clip = _registry.GetClip(secondary ? state.SecondaryClipId : state.PrimaryClipId);
            var playing = secondary ? state.SecondaryPlaying : state.PrimaryPlaying;
            if (!playing) return false;
            return clip.Loop || ResolveLocalTime(state, clip, now, secondary) < clip.Duration;
        }
    }

    public float Speed
    {
        get
        {
            var now = (float)_registry.CurrentTimeSeconds;
            var state = _registry.RequireState(_sprite);
            return state.SecondaryClipId != 0 && TransitionWeight(state, now) >= 1f ? state.SecondarySpeed : state.PrimarySpeed;
        }
        set
        {
            if (!float.IsFinite(value) || value < 0f || value > 128f) throw new ArgumentOutOfRangeException(nameof(value));
            var now = (float)_registry.CurrentTimeSeconds;
            var state = NormalizeCompletedTransition(_registry.RequireState(_sprite), now);
            var clip = _registry.GetClip(state.PrimaryClipId);
            var local = ResolveLocalTime(state, clip, now, secondary: false);
            state = state with { PrimaryClockStart = now, PrimaryLocalStart = local, PrimarySpeed = value };
            _registry.SetState(_sprite, state);
            ResetEventCursor(state.PrimaryClipId, local);
        }
    }

    public void Play(AnimationClip2D clip, float startTime = 0f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (!float.IsFinite(startTime) || startTime < 0f || startTime > clip.Duration) throw new ArgumentOutOfRangeException(nameof(startTime));
        var handle = _registry.Register(clip);
        var current = _registry.RequireState(_sprite);
        var now = (float)_registry.CurrentTimeSeconds;
        var flags = SpriteVisualAnimationState2D.PrimaryPlayingFlag;
        var state = current with
        {
            PrimaryClipId = handle.Id,
            SecondaryClipId = 0,
            PrimaryClockStart = now,
            PrimaryLocalStart = startTime == clip.Duration && clip.Loop ? 0f : startTime,
            PrimarySpeed = current.PrimarySpeed <= 0f ? 1f : current.PrimarySpeed,
            SecondaryClockStart = 0f,
            SecondaryLocalStart = 0f,
            SecondarySpeed = 1f,
            TransitionClockStart = 0f,
            TransitionDuration = 0f,
            TransitionMask = AnimationPropertyMask2D.AllVisual,
            Flags = flags
        };
        _registry.SetState(_sprite, state);
        ResetEventCursor(handle.Id, state.PrimaryLocalStart);
    }

    public void CrossFade(AnimationClip2D clip, float duration, float startTime = 0f, AnimationPropertyMask2D mask = AnimationPropertyMask2D.AllVisual)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (!float.IsFinite(duration) || duration <= 0f || duration > 60f) throw new ArgumentOutOfRangeException(nameof(duration));
        if (!float.IsFinite(startTime) || startTime < 0f || startTime > clip.Duration) throw new ArgumentOutOfRangeException(nameof(startTime));
        if ((mask & ~AnimationPropertyMask2D.AllVisual) != 0 || mask == AnimationPropertyMask2D.None) throw new ArgumentOutOfRangeException(nameof(mask));
        var handle = _registry.Register(clip);
        var now = (float)_registry.CurrentTimeSeconds;
        var state = NormalizeCompletedTransition(_registry.RequireState(_sprite), now);
        state = state with
        {
            SecondaryClipId = handle.Id,
            SecondaryClockStart = now,
            SecondaryLocalStart = startTime == clip.Duration && clip.Loop ? 0f : startTime,
            SecondarySpeed = state.PrimarySpeed,
            TransitionClockStart = now,
            TransitionDuration = duration,
            TransitionMask = mask,
            Flags = state.Flags | SpriteVisualAnimationState2D.SecondaryPlayingFlag
        };
        _registry.SetState(_sprite, state);
    }

    public void Stop()
    {
        var now = (float)_registry.CurrentTimeSeconds;
        var state = NormalizeCompletedTransition(_registry.RequireState(_sprite), now);
        var clip = _registry.GetClip(state.PrimaryClipId);
        var local = ResolveLocalTime(state, clip, now, secondary: false);
        state = state with
        {
            PrimaryClockStart = now,
            PrimaryLocalStart = local,
            SecondaryClipId = 0,
            TransitionDuration = 0f,
            Flags = state.Flags & ~(SpriteVisualAnimationState2D.PrimaryPlayingFlag | SpriteVisualAnimationState2D.SecondaryPlayingFlag)
        };
        _registry.SetState(_sprite, state);
        ResetEventCursor(state.PrimaryClipId, local);
    }

    public void Seek(float time)
    {
        var now = (float)_registry.CurrentTimeSeconds;
        var state = NormalizeCompletedTransition(_registry.RequireState(_sprite), now);
        var clip = _registry.GetClip(state.PrimaryClipId);
        if (!float.IsFinite(time) || time < 0f || time > clip.Duration) throw new ArgumentOutOfRangeException(nameof(time));
        var local = time == clip.Duration && clip.Loop ? 0f : time;
        state = state with { PrimaryClockStart = now, PrimaryLocalStart = local, SecondaryClipId = 0, TransitionDuration = 0f };
        _registry.SetState(_sprite, state);
        ResetEventCursor(state.PrimaryClipId, local);
    }

    public void Destroy()
    {
        if (!IsAlive) return;
        unchecked { _eventMutationVersion++; }
        if (_eventReached is not null) _registry.SetEventTracking(this, false);
        _registry.Detach(_sprite, notifyStore: true);
        _eventReached = null;
    }

    internal int DispatchPendingEvents()
    {
        var handler = _eventReached;
        if (handler is null || !IsAlive) return 0;
        var now = _registry.CurrentTimeSeconds;
        var state = _registry.RequireState(_sprite);
        var clipId = EffectiveClipId(state, (float)now);
        var clip = _registry.GetClip(clipId);
        var secondary = state.SecondaryClipId != 0 && clipId == state.SecondaryClipId;
        var current = ResolvePlaybackCursor(state, clip, now, secondary);
        if (_eventClipId != clipId)
        {
            _eventClipId = clipId;
            // Events on the incoming clip become authoritative only after the crossfade completes. Start from
            // that clip's authored phase rather than zero so a non-zero startTime never replays earlier events.
            _eventCursor = secondary ? state.SecondaryLocalStart : state.PrimaryLocalStart;
        }
        if (current < _eventCursor)
        {
            // Seek/speed/stop mutations normally reset the cursor explicitly. This guard keeps event delivery
            // monotonic if a retained state is replaced internally before a player observes the mutation.
            _eventCursor = current;
            return 0;
        }

        var mutationVersion = _eventMutationVersion;
        var delivered = clip.Loop
            ? DispatchLoopRange(handler, clip, _eventCursor, current, mutationVersion)
            : DispatchRange(handler, clip, (float)_eventCursor, (float)current, mutationVersion);
        // A callback may intentionally Stop/Seek/Play/change Speed. Those operations rebase the event cursor;
        // never overwrite that newer state with the stale pre-callback clock interval.
        if (_eventMutationVersion == mutationVersion) _eventCursor = current;
        return delivered;
    }

    private int DispatchRange(EventHandler<AnimationEventReachedEventArgs2D> handler, AnimationClip2D clip, float from, float to, int mutationVersion)
    {
        if (to < from) return 0;
        var delivered = 0;
        foreach (ref readonly var item in clip.Events)
        {
            if (item.Time <= from || item.Time > to) continue;
            handler(this, new AnimationEventReachedEventArgs2D(item.Name, item.Time));
            delivered++;
            if (_eventMutationVersion != mutationVersion || !IsAlive) break;
        }
        return delivered;
    }

    private int DispatchLoopRange(EventHandler<AnimationEventReachedEventArgs2D> handler, AnimationClip2D clip, double from, double to, int mutationVersion)
    {
        if (to < from || clip.Duration <= 0f) return 0;
        var delivered = 0;
        var duration = (double)clip.Duration;
        const long MaximumEventLoopsPerDispatch = 4096;
        var crossedLoops = (long)Math.Max(0d, Math.Floor(to / duration) - Math.Floor(from / duration));
        if (crossedLoops > MaximumEventLoopsPerDispatch)
            throw new InvalidOperationException($"Visual animation event service crossed {crossedLoops:N0} loops between dispatches; service events more frequently to keep callback work bounded.");
        var firstCycle = (long)Math.Floor(from / duration);
        var lastCycle = (long)Math.Floor(to / duration);
        // AnimationClip2D stores events sorted by local time. Iterate cycles first so callbacks remain globally
        // chronological across multiple wraps (A0,B0,A1,B1), rather than grouping every occurrence by event.
        for (var cycle = firstCycle; cycle <= lastCycle; cycle++)
        {
            var cycleStart = cycle * duration;
            foreach (ref readonly var item in clip.Events)
            {
                // Match the long-standing AnimationPlayer2D boundary contract: a time-zero event is not emitted
                // merely because a loop wraps; an event at Duration represents the loop boundary instead.
                if (item.Time <= 0f) continue;
                var occurrence = cycleStart + item.Time;
                if (occurrence <= from || occurrence > to) continue;
                handler(this, new AnimationEventReachedEventArgs2D(item.Name, item.Time));
                delivered++;
                if (_eventMutationVersion != mutationVersion || !IsAlive) return delivered;
            }
        }
        return delivered;
    }

    private void RebaseEventCursorToCurrent()
    {
        var now = _registry.CurrentTimeSeconds;
        var state = _registry.RequireState(_sprite);
        var clipId = EffectiveClipId(state, (float)now);
        var secondary = state.SecondaryClipId != 0 && clipId == state.SecondaryClipId;
        ResetEventCursor(clipId, ResolvePlaybackCursor(state, _registry.GetClip(clipId), now, secondary));
    }

    private void ResetEventCursor(ushort clipId, double time)
    {
        _eventClipId = clipId;
        _eventCursor = time;
        unchecked { _eventMutationVersion++; }
    }

    private SpriteVisualAnimationState2D NormalizeCompletedTransition(in SpriteVisualAnimationState2D state, float now)
    {
        if (state.SecondaryClipId == 0 || TransitionWeight(state, now) < 1f) return state;
        return state with
        {
            PrimaryClipId = state.SecondaryClipId,
            SecondaryClipId = 0,
            PrimaryClockStart = state.SecondaryClockStart,
            PrimaryLocalStart = state.SecondaryLocalStart,
            PrimarySpeed = state.SecondarySpeed,
            SecondaryClockStart = 0f,
            SecondaryLocalStart = 0f,
            SecondarySpeed = 1f,
            TransitionClockStart = 0f,
            TransitionDuration = 0f,
            TransitionMask = AnimationPropertyMask2D.AllVisual,
            Flags = (state.SecondaryPlaying ? SpriteVisualAnimationState2D.PrimaryPlayingFlag : 0u)
        };
    }

    private static ushort EffectiveClipId(in SpriteVisualAnimationState2D state, float now)
        => state.SecondaryClipId != 0 && TransitionWeight(state, now) >= 1f ? state.SecondaryClipId : state.PrimaryClipId;

    private static float TransitionWeight(in SpriteVisualAnimationState2D state, float now)
        => state.SecondaryClipId == 0 || state.TransitionDuration <= 0f ? 0f : Math.Clamp((now - state.TransitionClockStart) / state.TransitionDuration, 0f, 1f);

    private static double ResolvePlaybackCursor(in SpriteVisualAnimationState2D state, AnimationClip2D clip, double now, bool secondary)
    {
        var playing = secondary ? state.SecondaryPlaying : state.PrimaryPlaying;
        var clockStart = secondary ? state.SecondaryClockStart : state.PrimaryClockStart;
        var localStart = secondary ? state.SecondaryLocalStart : state.PrimaryLocalStart;
        var speed = secondary ? state.SecondarySpeed : state.PrimarySpeed;
        var value = (double)localStart + (playing ? Math.Max(0d, now - clockStart) * speed : 0d);
        return clip.Loop ? Math.Max(0d, value) : Math.Min(Math.Max(0d, value), clip.Duration);
    }

    private static float ResolveLocalTime(in SpriteVisualAnimationState2D state, AnimationClip2D clip, float now, bool secondary)
    {
        var playing = secondary ? state.SecondaryPlaying : state.PrimaryPlaying;
        var clockStart = secondary ? state.SecondaryClockStart : state.PrimaryClockStart;
        var localStart = secondary ? state.SecondaryLocalStart : state.PrimaryLocalStart;
        var speed = secondary ? state.SecondarySpeed : state.PrimarySpeed;
        var value = localStart + (playing ? Math.Max(0f, now - clockStart) * speed : 0f);
        if (clip.Loop) return clip.Duration <= 0f ? 0f : value % clip.Duration;
        return Math.Min(value, clip.Duration);
    }
}
