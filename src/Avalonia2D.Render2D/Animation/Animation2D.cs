using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Animation;

public enum AnimationValueKind2D : byte { Float = 1, Vector2 = 2, Color = 3, Vector4 = 4 }
public enum AnimationInterpolation2D : byte { Step = 1, Linear = 2, SmoothStep = 3 }
public enum AnimationProperty2D : ushort
{
    Position = 1,
    Size = 2,
    Rotation = 3,
    Opacity = 4,
    Tint = 5,
    UvRect = 6,
    Pivot = 7,
    UserProperty0 = 1024
}

public readonly record struct AnimationValue2D(AnimationValueKind2D Kind, Vector4 Data)
{
    public static AnimationValue2D Float(float value) => new(AnimationValueKind2D.Float, new Vector4(value, 0, 0, 0));
    public static AnimationValue2D Vector2(Vector2 value) => new(AnimationValueKind2D.Vector2, new Vector4(value, 0, 0));
    public static AnimationValue2D Vector4(Vector4 value) => new(AnimationValueKind2D.Vector4, value);
    public static AnimationValue2D Color(ColorRgba2D value) => new(AnimationValueKind2D.Color, new Vector4(value.R, value.G, value.B, value.A));
    public float AsFloat() => Kind == AnimationValueKind2D.Float ? Data.X : throw new InvalidOperationException("Animation value is not a float.");
    public Vector2 AsVector2() => Kind == AnimationValueKind2D.Vector2 ? new Vector2(Data.X, Data.Y) : throw new InvalidOperationException("Animation value is not a Vector2.");
    public Vector4 AsVector4() => Kind == AnimationValueKind2D.Vector4 ? Data : throw new InvalidOperationException("Animation value is not a Vector4.");
    public ColorRgba2D AsColor() => Kind == AnimationValueKind2D.Color ? new ColorRgba2D(Data.X, Data.Y, Data.Z, Data.W) : throw new InvalidOperationException("Animation value is not a color.");

    public void Validate()
    {
        if (!Enum.IsDefined(Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        if (!float.IsFinite(Data.X) || !float.IsFinite(Data.Y) || !float.IsFinite(Data.Z) || !float.IsFinite(Data.W))
            throw new ArgumentOutOfRangeException(nameof(Data), "Animation values must be finite.");
    }

    internal static AnimationValue2D Lerp(in AnimationValue2D a, in AnimationValue2D b, float t)
    {
        if (a.Kind != b.Kind) throw new InvalidOperationException("Animation keyframe kinds must match.");
        return new AnimationValue2D(a.Kind, System.Numerics.Vector4.Lerp(a.Data, b.Data, t));
    }
}

public readonly record struct AnimationKeyframe2D(float Time, AnimationValue2D Value, AnimationInterpolation2D Interpolation = AnimationInterpolation2D.Linear);
public readonly record struct AnimationEvent2D(float Time, string Name);

public sealed class AnimationEventReachedEventArgs2D(string name, float time) : EventArgs
{
    public string Name { get; } = name;
    public float Time { get; } = time;
}

public sealed class AnimationTrack2D
{
    private readonly AnimationKeyframe2D[] _keys;

    public AnimationTrack2D(AnimationProperty2D property, IEnumerable<AnimationKeyframe2D> keyframes)
    {
        if ((ushort)property == 0) throw new ArgumentOutOfRangeException(nameof(property));
        Property = property;
        _keys = (keyframes ?? throw new ArgumentNullException(nameof(keyframes))).OrderBy(static key => key.Time).ToArray();
        if (_keys.Length == 0) throw new ArgumentException("Track requires keyframes.", nameof(keyframes));
        var kind = _keys[0].Value.Kind;
        for (var index = 0; index < _keys.Length; index++)
        {
            ref readonly var key = ref _keys[index];
            if (!float.IsFinite(key.Time) || key.Time < 0f) throw new ArgumentOutOfRangeException(nameof(keyframes));
            if (!Enum.IsDefined(key.Interpolation)) throw new ArgumentOutOfRangeException(nameof(keyframes));
            key.Value.Validate();
            if (key.Value.Kind != kind) throw new ArgumentException("Track keyframe kinds must match.", nameof(keyframes));
            if (index > 0 && key.Time <= _keys[index - 1].Time) throw new ArgumentException("Keyframe times must be unique.", nameof(keyframes));
        }
        ValueKind = kind;
    }

    public AnimationProperty2D Property { get; }
    public AnimationValueKind2D ValueKind { get; }
    public ReadOnlySpan<AnimationKeyframe2D> Keyframes => _keys;

    public AnimationValue2D Sample(float time)
    {
        if (!float.IsFinite(time)) throw new ArgumentOutOfRangeException(nameof(time));
        if (time <= _keys[0].Time) return _keys[0].Value;
        if (time >= _keys[^1].Time) return _keys[^1].Value;
        var low = 0;
        var high = _keys.Length - 1;
        while (high - low > 1)
        {
            var mid = (low + high) >> 1;
            if (_keys[mid].Time <= time) low = mid;
            else high = mid;
        }
        ref readonly var a = ref _keys[low];
        ref readonly var b = ref _keys[high];
        if (a.Interpolation == AnimationInterpolation2D.Step) return a.Value;
        var t = (time - a.Time) / (b.Time - a.Time);
        if (a.Interpolation == AnimationInterpolation2D.SmoothStep) t = t * t * (3f - 2f * t);
        return AnimationValue2D.Lerp(a.Value, b.Value, t);
    }
}

public sealed class AnimationClip2D
{
    private readonly AnimationTrack2D[] _tracks;
    private readonly AnimationEvent2D[] _events;

    public AnimationClip2D(string name, float duration, IEnumerable<AnimationTrack2D> tracks, bool loop = true, IEnumerable<AnimationEvent2D>? events = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Animation name is required.", nameof(name));
        if (!float.IsFinite(duration) || duration <= 0f) throw new ArgumentOutOfRangeException(nameof(duration));
        Name = name;
        Duration = duration;
        Loop = loop;
        _tracks = (tracks ?? throw new ArgumentNullException(nameof(tracks))).ToArray();
        if (_tracks.Length == 0) throw new ArgumentException("Animation clip requires tracks.", nameof(tracks));
        if (_tracks.Select(static track => track.Property).Distinct().Count() != _tracks.Length)
            throw new ArgumentException("A clip cannot contain duplicate property tracks.", nameof(tracks));
        foreach (var track in _tracks)
            if (track.Keyframes[^1].Time > duration) throw new ArgumentException("Keyframe exceeds clip duration.", nameof(tracks));
        _events = (events ?? Array.Empty<AnimationEvent2D>()).OrderBy(static item => item.Time).ToArray();
        foreach (var item in _events)
            if (!float.IsFinite(item.Time) || item.Time < 0f || item.Time > duration || string.IsNullOrWhiteSpace(item.Name))
                throw new ArgumentException("Animation event is invalid.", nameof(events));
    }

    public string Name { get; }
    public float Duration { get; }
    public bool Loop { get; }
    public ReadOnlySpan<AnimationTrack2D> Tracks => _tracks;
    public ReadOnlySpan<AnimationEvent2D> Events => _events;
}

public interface IAnimationTarget2D
{
    void Apply(AnimationProperty2D property, in AnimationValue2D value);
}

internal interface IAnimationFrameTarget2D
{
    void BeginAnimationFrame();
    void EndAnimationFrame();
    void CancelAnimationFrame();
}

public sealed class SpriteAnimationTarget2D : IAnimationTarget2D, IAnimationFrameTarget2D
{
    private readonly SpriteStore2D _store;
    private readonly SpriteHandle2D _sprite;
    private bool _batching;
    private byte _pendingMask;
    private Vector2 _pendingPosition;
    private Vector2 _pendingSize;
    private float _pendingRotation;
    private float _pendingOpacity;
    private ColorRgba2D _pendingTint;
    private SpriteUvRect2D _pendingUv;
    private Vector2 _pendingPivot;

    public SpriteAnimationTarget2D(SpriteStore2D store, SpriteHandle2D sprite)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (!sprite.IsValid) throw new ArgumentException("Sprite handle must be valid.", nameof(sprite));
        _sprite = sprite;
    }

    public void Apply(AnimationProperty2D property, in AnimationValue2D value)
    {
        value.Validate();
        if (!_batching)
        {
            ApplyImmediate(property, in value);
            return;
        }

        switch (property)
        {
            case AnimationProperty2D.Position: _pendingPosition = value.AsVector2(); _pendingMask |= 1 << 0; break;
            case AnimationProperty2D.Size: _pendingSize = value.AsVector2(); _pendingMask |= 1 << 1; break;
            case AnimationProperty2D.Rotation: _pendingRotation = value.AsFloat(); _pendingMask |= 1 << 2; break;
            case AnimationProperty2D.Opacity: _pendingOpacity = value.AsFloat(); _pendingMask |= 1 << 3; break;
            case AnimationProperty2D.Tint: _pendingTint = value.AsColor(); _pendingMask |= 1 << 4; break;
            case AnimationProperty2D.UvRect:
                var uv = value.AsVector4();
                _pendingUv = new SpriteUvRect2D(uv.X, uv.Y, uv.Z, uv.W);
                _pendingMask |= 1 << 5;
                break;
            case AnimationProperty2D.Pivot: _pendingPivot = value.AsVector2(); _pendingMask |= 1 << 6; break;
            default: throw new NotSupportedException($"Sprite animation property {(ushort)property} is unsupported by the built-in sprite target.");
        }
    }

    void IAnimationFrameTarget2D.BeginAnimationFrame()
    {
        if (_batching) throw new InvalidOperationException("Sprite animation frame is already active.");
        _batching = true;
        _pendingMask = 0;
    }

    void IAnimationFrameTarget2D.EndAnimationFrame()
    {
        if (!_batching) throw new InvalidOperationException("Sprite animation frame is not active.");
        _batching = false;
        if (_pendingMask == 0) return;

        using var mutations = _store.BeginMutationBatch();
        if ((_pendingMask & (1 << 0)) != 0) mutations.SetPosition(_sprite, _pendingPosition);
        if ((_pendingMask & (1 << 1)) != 0) mutations.SetSize(_sprite, _pendingSize);
        if ((_pendingMask & (1 << 2)) != 0) mutations.SetRotation(_sprite, _pendingRotation);
        if ((_pendingMask & (1 << 3)) != 0) mutations.SetOpacity(_sprite, _pendingOpacity);
        if ((_pendingMask & (1 << 4)) != 0) mutations.SetTint(_sprite, _pendingTint);
        if ((_pendingMask & (1 << 5)) != 0) mutations.SetUvRect(_sprite, _pendingUv);
        if ((_pendingMask & (1 << 6)) != 0) mutations.SetPivot(_sprite, _pendingPivot);
        _pendingMask = 0;
    }

    void IAnimationFrameTarget2D.CancelAnimationFrame()
    {
        _pendingMask = 0;
        _batching = false;
    }

    private void ApplyImmediate(AnimationProperty2D property, in AnimationValue2D value)
    {
        switch (property)
        {
            case AnimationProperty2D.Position: _store.SetPosition(_sprite, value.AsVector2()); break;
            case AnimationProperty2D.Size: _store.SetSize(_sprite, value.AsVector2()); break;
            case AnimationProperty2D.Rotation: _store.SetRotation(_sprite, value.AsFloat()); break;
            case AnimationProperty2D.Opacity: _store.SetOpacity(_sprite, value.AsFloat()); break;
            case AnimationProperty2D.Tint: _store.SetTint(_sprite, value.AsColor()); break;
            case AnimationProperty2D.Pivot: _store.SetPivot(_sprite, value.AsVector2()); break;
            case AnimationProperty2D.UvRect:
                var uv = value.AsVector4();
                _store.SetUvRect(_sprite, new SpriteUvRect2D(uv.X, uv.Y, uv.Z, uv.W));
                break;
            default: throw new NotSupportedException($"Sprite animation property {(ushort)property} is unsupported by the built-in sprite target.");
        }
    }
}

/// <summary>Creates UV tracks for uniform sprite sheets without allocating or replacing sprites per frame.</summary>
public static class SpriteSheetAnimation2D
{
    public static AnimationClip2D Create(string name, int columns, int rows, ReadOnlySpan<int> frames, float framesPerSecond, bool loop = true)
    {
        if (columns <= 0 || rows <= 0) throw new ArgumentOutOfRangeException(nameof(columns));
        if (frames.IsEmpty) throw new ArgumentException("At least one frame is required.", nameof(frames));
        if (!float.IsFinite(framesPerSecond) || framesPerSecond <= 0f) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        var frameDuration = 1f / framesPerSecond;
        var keys = new AnimationKeyframe2D[frames.Length];
        for (var index = 0; index < frames.Length; index++)
        {
            var frame = frames[index];
            if (frame < 0 || frame >= checked(columns * rows)) throw new ArgumentOutOfRangeException(nameof(frames));
            var x = frame % columns;
            var y = frame / columns;
            var u0 = x / (float)columns;
            var v0 = y / (float)rows;
            var u1 = (x + 1) / (float)columns;
            var v1 = (y + 1) / (float)rows;
            keys[index] = new AnimationKeyframe2D(index * frameDuration, AnimationValue2D.Vector4(new Vector4(u0, v0, u1, v1)), AnimationInterpolation2D.Step);
        }
        var duration = Math.Max(frameDuration, frames.Length * frameDuration);
        return new AnimationClip2D(name, duration, [new AnimationTrack2D(AnimationProperty2D.UvRect, keys)], loop);
    }
}

/// <summary>Allocation-free clip player after construction. It samples directly into a target on the simulation owner thread.</summary>
public sealed class AnimationPlayer2D
{
    private readonly IAnimationTarget2D _target;
    private AnimationClip2D? _clip;
    private float _time;
    private bool _playing;

    public AnimationPlayer2D(IAnimationTarget2D target) => _target = target ?? throw new ArgumentNullException(nameof(target));
    public event EventHandler<AnimationEventReachedEventArgs2D>? EventReached;
    public AnimationClip2D? Clip => _clip;
    public float Time => _time;
    public bool IsPlaying => _playing;
    public float Speed { get; set; } = 1f;

    public void Play(AnimationClip2D clip, float startTime = 0f)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (!float.IsFinite(startTime) || startTime < 0f || startTime > clip.Duration) throw new ArgumentOutOfRangeException(nameof(startTime));
        _clip = clip;
        _time = startTime == clip.Duration && clip.Loop ? 0f : startTime;
        _playing = true;
        Apply(clip, _time);
    }

    public void Stop() => _playing = false;

    public void Seek(float time)
    {
        var clip = _clip ?? throw new InvalidOperationException("No clip is selected.");
        if (!float.IsFinite(time) || time < 0f || time > clip.Duration) throw new ArgumentOutOfRangeException(nameof(time));
        _time = time == clip.Duration && clip.Loop ? 0f : time;
        Apply(clip, _time);
    }

    public void Update(float deltaSeconds)
    {
        if (!_playing || _clip is null) return;
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0f || deltaSeconds > 60f) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (!float.IsFinite(Speed) || Speed < 0f || Speed > 128f) throw new InvalidOperationException("Animation speed must be finite and in [0,128].");
        var clip = _clip;
        var scaled = deltaSeconds * Speed;
        if (scaled <= 0f) return;
        var previous = _time;

        if (!clip.Loop)
        {
            var next = Math.Min(previous + scaled, clip.Duration);
            DispatchEvents(clip, previous, next);
            _time = next;
            Apply(clip, next);
            if (next >= clip.Duration) _playing = false;
            return;
        }

        var total = (double)previous + scaled;
        var completedLoops = (long)Math.Floor(total / clip.Duration);
        var wrapped = (float)(total - completedLoops * (double)clip.Duration);
        if (completedLoops == 0)
        {
            DispatchEvents(clip, previous, wrapped);
        }
        else
        {
            DispatchEvents(clip, previous, clip.Duration);
            if (EventReached is not null)
            {
                const long MaximumEventLoopsPerUpdate = 4096;
                if (completedLoops > MaximumEventLoopsPerUpdate)
                    throw new InvalidOperationException($"Animation update crossed {completedLoops:N0} loops while event delivery is active; split the simulation step to keep event work bounded.");
                for (long loop = 1; loop < completedLoops; loop++) DispatchEvents(clip, 0f, clip.Duration);
            }
            DispatchEvents(clip, 0f, wrapped);
        }
        _time = wrapped;
        Apply(clip, wrapped);
    }

    private void Apply(AnimationClip2D clip, float time)
    {
        var frameTarget = _target as IAnimationFrameTarget2D;
        frameTarget?.BeginAnimationFrame();
        var completed = false;
        try
        {
            foreach (ref readonly var track in clip.Tracks) _target.Apply(track.Property, track.Sample(time));
            completed = true;
        }
        finally
        {
            if (frameTarget is not null)
            {
                if (completed) frameTarget.EndAnimationFrame();
                else frameTarget.CancelAnimationFrame();
            }
        }
    }

    private void DispatchEvents(AnimationClip2D clip, float from, float to)
    {
        var handler = EventReached;
        if (handler is null || to < from) return;
        foreach (ref readonly var item in clip.Events)
            if (item.Time > from && item.Time <= to) handler(this, new AnimationEventReachedEventArgs2D(item.Name, item.Time));
    }
}

public enum AnimationCondition2D : byte { Greater = 1, GreaterOrEqual = 2, Less = 3, LessOrEqual = 4, Equal = 5, NotEqual = 6 }
public readonly record struct AnimationTransition2D(string From, string To, string Parameter, AnimationCondition2D Condition, float Threshold, float ExitTimeNormalized = 0f);

/// <summary>Compact deterministic state machine. Parameters are mutated by simulation code; transitions allocate nothing per update.</summary>
public sealed class AnimationStateMachine2D
{
    private readonly Dictionary<string, AnimationClip2D> _states = new(StringComparer.Ordinal);
    private readonly List<AnimationTransition2D> _transitions = new();
    private readonly Dictionary<string, float> _parameters = new(StringComparer.Ordinal);
    private readonly AnimationPlayer2D _player;

    public AnimationStateMachine2D(IAnimationTarget2D target) => _player = new AnimationPlayer2D(target);
    public string? CurrentState { get; private set; }
    public AnimationPlayer2D Player => _player;

    public void AddState(string name, AnimationClip2D clip, bool initial = false)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("State name is required.", nameof(name));
        ArgumentNullException.ThrowIfNull(clip);
        _states.Add(name, clip);
        if (initial || CurrentState is null)
        {
            CurrentState = name;
            _player.Play(clip);
        }
    }

    public void AddTransition(AnimationTransition2D transition)
    {
        if (string.IsNullOrWhiteSpace(transition.From) || string.IsNullOrWhiteSpace(transition.To) || string.IsNullOrWhiteSpace(transition.Parameter))
            throw new ArgumentException("Transition names are required.", nameof(transition));
        if (!Enum.IsDefined(transition.Condition) || !float.IsFinite(transition.Threshold) || !float.IsFinite(transition.ExitTimeNormalized) || transition.ExitTimeNormalized < 0f || transition.ExitTimeNormalized > 1f)
            throw new ArgumentOutOfRangeException(nameof(transition));
        _transitions.Add(transition);
    }

    public void SetParameter(string name, float value)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Parameter name is required.", nameof(name));
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        _parameters[name] = value;
    }

    public void Update(float deltaSeconds)
    {
        if (CurrentState is null) return;
        for (var index = 0; index < _transitions.Count; index++)
        {
            var transition = _transitions[index];
            if (!string.Equals(transition.From, CurrentState, StringComparison.Ordinal) ||
                !_parameters.TryGetValue(transition.Parameter, out var parameter) ||
                !Evaluate(parameter, transition.Condition, transition.Threshold)) continue;
            var clip = _player.Clip!;
            if (clip.Duration > 0f && _player.Time / clip.Duration < transition.ExitTimeNormalized) continue;
            if (!_states.TryGetValue(transition.To, out var next)) throw new InvalidOperationException($"Animation state '{transition.To}' is missing.");
            CurrentState = transition.To;
            _player.Play(next);
            break;
        }
        _player.Update(deltaSeconds);
    }

    private static bool Evaluate(float a, AnimationCondition2D operation, float b) => operation switch
    {
        AnimationCondition2D.Greater => a > b,
        AnimationCondition2D.GreaterOrEqual => a >= b,
        AnimationCondition2D.Less => a < b,
        AnimationCondition2D.LessOrEqual => a <= b,
        AnimationCondition2D.Equal => MathF.Abs(a - b) <= 1e-6f,
        AnimationCondition2D.NotEqual => MathF.Abs(a - b) > 1e-6f,
        _ => false
    };
}

/// <summary>How a mixer layer contributes to properties already produced by lower layers.</summary>
public enum AnimationBlendMode2D : byte { Override = 1, Additive = 2 }

public readonly record struct AnimationMixerEvent2D(int Layer, string Clip, string Name, float Time);
public delegate void AnimationMixerEventHandler2D(object? sender, in AnimationMixerEvent2D animationEvent);

/// <summary>
/// Allocation-stable layered animation mixer. Cross-fades sample both clips before touching the target, so a property is
/// committed at most once per update. Additive tracks are interpreted as deltas from their clip's first sample.
/// </summary>
public sealed class AnimationMixer2D
{
    private sealed class Layer
    {
        public AnimationClip2D? Current;
        public AnimationClip2D? Previous;
        public float Time;
        public float PreviousTime;
        public float Weight = 1f;
        public float FadeDuration;
        public float FadeElapsed;
        public float Speed = 1f;
        public AnimationBlendMode2D BlendMode = AnimationBlendMode2D.Override;
        public HashSet<AnimationProperty2D>? Mask;
    }

    private struct Accumulator
    {
        public AnimationValueKind2D Kind;
        public Vector4 Value;
        public float OverrideWeight;
        public Vector4 Additive;
        public bool Initialized;
    }

    private readonly IAnimationTarget2D _target;
    private readonly List<Layer> _layers = new();
    private readonly Dictionary<AnimationProperty2D, Accumulator> _accumulators = new();
    private readonly List<AnimationProperty2D> _touched = new(32);

    public AnimationMixer2D(IAnimationTarget2D target) => _target = target ?? throw new ArgumentNullException(nameof(target));
    public event AnimationMixerEventHandler2D? EventReached;
    public int LayerCount => _layers.Count;
    public float GetNormalizedTime(int layerIndex)
    {
        var layer = GetLayer(layerIndex); var clip = layer.Current;
        return clip is null || clip.Duration <= 0f ? 0f : Math.Clamp(layer.Time / clip.Duration, 0f, 1f);
    }

    public int AddLayer(float weight = 1f, AnimationBlendMode2D blendMode = AnimationBlendMode2D.Override, IEnumerable<AnimationProperty2D>? mask = null)
    {
        ValidateWeight(weight); if (!Enum.IsDefined(blendMode)) throw new ArgumentOutOfRangeException(nameof(blendMode));
        var layer = new Layer { Weight = weight, BlendMode = blendMode };
        if (mask is not null) layer.Mask = new HashSet<AnimationProperty2D>(mask);
        _layers.Add(layer); return _layers.Count - 1;
    }

    public void SetLayerWeight(int layer, float weight) { ValidateWeight(weight); GetLayer(layer).Weight = weight; }
    public void SetLayerSpeed(int layer, float speed) { if (!float.IsFinite(speed) || speed < 0f || speed > 128f) throw new ArgumentOutOfRangeException(nameof(speed)); GetLayer(layer).Speed = speed; }
    public void SetLayerMask(int layer, IEnumerable<AnimationProperty2D>? mask) => GetLayer(layer).Mask = mask is null ? null : new HashSet<AnimationProperty2D>(mask);

    public void Play(int layerIndex, AnimationClip2D clip, float fadeSeconds = 0f, bool restart = true)
    {
        ArgumentNullException.ThrowIfNull(clip); if (!float.IsFinite(fadeSeconds) || fadeSeconds < 0f || fadeSeconds > 60f) throw new ArgumentOutOfRangeException(nameof(fadeSeconds));
        var layer = GetLayer(layerIndex);
        if (ReferenceEquals(layer.Current, clip) && !restart) return;
        layer.Previous = fadeSeconds > 0f ? layer.Current : null;
        layer.PreviousTime = layer.Time;
        layer.Current = clip;
        layer.Time = 0f;
        layer.FadeDuration = fadeSeconds;
        layer.FadeElapsed = 0f;
    }

    public void Stop(int layerIndex, float fadeSeconds = 0f)
    {
        if (!float.IsFinite(fadeSeconds) || fadeSeconds < 0f || fadeSeconds > 60f) throw new ArgumentOutOfRangeException(nameof(fadeSeconds));
        var layer = GetLayer(layerIndex);
        if (fadeSeconds <= 0f) { layer.Current = null; layer.Previous = null; layer.Time = layer.PreviousTime = 0f; return; }
        layer.Previous = layer.Current; layer.PreviousTime = layer.Time; layer.Current = null; layer.Time = 0f; layer.FadeDuration = fadeSeconds; layer.FadeElapsed = 0f;
    }

    public void Update(float deltaSeconds)
    {
        if (!float.IsFinite(deltaSeconds) || deltaSeconds < 0f || deltaSeconds > 60f) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        _accumulators.Clear(); _touched.Clear();
        for (var layerIndex = 0; layerIndex < _layers.Count; layerIndex++)
        {
            var layer = _layers[layerIndex];
            var scaled = deltaSeconds * layer.Speed;
            var currentPreviousTime = layer.Time;
            var previousPreviousTime = layer.PreviousTime;
            if (layer.Current is not null) layer.Time = AdvanceTime(layer.Current, layer.Time, scaled, layerIndex);
            if (layer.Previous is not null) layer.PreviousTime = AdvanceTime(layer.Previous, layer.PreviousTime, scaled, layerIndex);
            var fade = layer.FadeDuration <= 0f ? 1f : Math.Clamp((layer.FadeElapsed + deltaSeconds) / layer.FadeDuration, 0f, 1f);
            layer.FadeElapsed += deltaSeconds;
            if (layer.Previous is not null) SampleClip(layer, layer.Previous, layer.PreviousTime, layer.Weight * (1f - fade));
            if (layer.Current is not null) SampleClip(layer, layer.Current, layer.Time, layer.Weight * fade);
            if (layer.FadeDuration > 0f && layer.FadeElapsed >= layer.FadeDuration) { layer.Previous = null; layer.PreviousTime = 0f; layer.FadeDuration = 0f; layer.FadeElapsed = 0f; }
            _ = currentPreviousTime; _ = previousPreviousTime;
        }
        var frameTarget = _target as IAnimationFrameTarget2D;
        frameTarget?.BeginAnimationFrame();
        var completed = false;
        try
        {
            for (var i = 0; i < _touched.Count; i++)
            {
                var property = _touched[i]; var accumulator = _accumulators[property];
                if (!accumulator.Initialized) continue;
                var data = accumulator.Value + accumulator.Additive;
                _target.Apply(property, new AnimationValue2D(accumulator.Kind, data));
            }
            completed = true;
        }
        finally
        {
            if (frameTarget is not null)
            {
                if (completed) frameTarget.EndAnimationFrame();
                else frameTarget.CancelAnimationFrame();
            }
        }
    }

    private float AdvanceTime(AnimationClip2D clip, float time, float delta, int layer)
    {
        if (delta <= 0f) return time;
        if (!clip.Loop)
        {
            var next = Math.Min(clip.Duration, time + delta); DispatchEvents(layer, clip, time, next); return next;
        }
        var total = (double)time + delta; var loops = (long)Math.Floor(total / clip.Duration); var nextTime = (float)(total - loops * clip.Duration);
        if (loops == 0) DispatchEvents(layer, clip, time, nextTime);
        else
        {
            DispatchEvents(layer, clip, time, clip.Duration);
            if (EventReached is not null)
            {
                if (loops > 4096) throw new InvalidOperationException("Animation event delivery crossed more than 4096 loops in one update.");
                for (long i = 1; i < loops; i++) DispatchEvents(layer, clip, 0f, clip.Duration);
            }
            DispatchEvents(layer, clip, 0f, nextTime);
        }
        return nextTime;
    }

    private void DispatchEvents(int layer, AnimationClip2D clip, float from, float to)
    {
        var handler = EventReached; if (handler is null || to < from) return;
        foreach (ref readonly var item in clip.Events) if (item.Time > from && item.Time <= to) { var value = new AnimationMixerEvent2D(layer, clip.Name, item.Name, item.Time); handler(this, in value); }
    }

    private void SampleClip(Layer layer, AnimationClip2D clip, float time, float weight)
    {
        if (weight <= 0f) return;
        foreach (ref readonly var track in clip.Tracks)
        {
            if (layer.Mask is not null && !layer.Mask.Contains(track.Property)) continue;
            var sampled = track.Sample(time); var data = sampled.Data;
            if (!_accumulators.TryGetValue(track.Property, out var accumulator))
            {
                accumulator = new Accumulator { Kind = sampled.Kind };
                _touched.Add(track.Property);
            }
            else if (accumulator.Kind != sampled.Kind) throw new InvalidOperationException($"Animation layers disagree on value kind for {track.Property}.");
            if (layer.BlendMode == AnimationBlendMode2D.Additive)
            {
                var reference = track.Sample(0f); accumulator.Additive += (data - reference.Data) * weight;
            }
            else if (!accumulator.Initialized)
            {
                accumulator.Value = data; accumulator.OverrideWeight = weight; accumulator.Initialized = true;
            }
            else
            {
                var total = accumulator.OverrideWeight + weight; var t = total <= 1e-8f ? 0f : weight / total;
                accumulator.Value = Vector4.Lerp(accumulator.Value, data, t); accumulator.OverrideWeight = total;
            }
            _accumulators[track.Property] = accumulator;
        }
    }

    private Layer GetLayer(int index) => (uint)index < (uint)_layers.Count ? _layers[index] : throw new ArgumentOutOfRangeException(nameof(index));
    private static void ValidateWeight(float weight) { if (!float.IsFinite(weight) || weight < 0f || weight > 1f) throw new ArgumentOutOfRangeException(nameof(weight)); }
}

public enum AnimationParameterKind2D : byte { Float = 1, Integer = 2, Boolean = 3, Trigger = 4 }
public enum AnimationControllerCondition2D : byte { Greater = 1, GreaterOrEqual = 2, Less = 3, LessOrEqual = 4, Equal = 5, NotEqual = 6, True = 7, False = 8, Triggered = 9 }

public readonly record struct AnimationControllerTransition2D(
    string From, string To, string Parameter, AnimationControllerCondition2D Condition, float Threshold = 0f,
    float ExitTimeNormalized = 0f, float CrossFadeSeconds = 0.12f, int Layer = 0);

/// <summary>Layered parameterized animation controller with cross-fades, typed parameters and one-shot triggers.</summary>
public sealed class AnimationController2D
{
    private readonly record struct Parameter(AnimationParameterKind2D Kind, float Value, bool Triggered);
    private readonly AnimationMixer2D _mixer;
    private readonly Dictionary<(int Layer, string Name), AnimationClip2D> _states = new();
    private readonly Dictionary<int, string> _current = new();
    private readonly Dictionary<string, Parameter> _parameters = new(StringComparer.Ordinal);
    private readonly List<AnimationControllerTransition2D> _transitions = new();
    private readonly List<string> _triggerReset = new(8);

    public AnimationController2D(IAnimationTarget2D target) => _mixer = new AnimationMixer2D(target);
    public AnimationMixer2D Mixer => _mixer;

    public int AddLayer(float weight = 1f, AnimationBlendMode2D blendMode = AnimationBlendMode2D.Override, IEnumerable<AnimationProperty2D>? mask = null)
        => _mixer.AddLayer(weight, blendMode, mask);

    public void AddState(int layer, string name, AnimationClip2D clip, bool initial = false)
    {
        if ((uint)layer >= (uint)_mixer.LayerCount) throw new ArgumentOutOfRangeException(nameof(layer));
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("State name is required.", nameof(name));
        ArgumentNullException.ThrowIfNull(clip);
        _states.Add((layer, name), clip);
        if (initial || !_current.ContainsKey(layer)) { _current[layer] = name; _mixer.Play(layer, clip, 0f); }
    }

    public void AddTransition(AnimationControllerTransition2D transition)
    {
        if ((uint)transition.Layer >= (uint)_mixer.LayerCount) throw new ArgumentOutOfRangeException(nameof(transition));
        if (string.IsNullOrWhiteSpace(transition.From) || string.IsNullOrWhiteSpace(transition.To) || string.IsNullOrWhiteSpace(transition.Parameter)) throw new ArgumentException("Transition names are required.", nameof(transition));
        if (!Enum.IsDefined(transition.Condition) || !float.IsFinite(transition.Threshold) || !float.IsFinite(transition.ExitTimeNormalized) || transition.ExitTimeNormalized < 0f || transition.ExitTimeNormalized > 1f || !float.IsFinite(transition.CrossFadeSeconds) || transition.CrossFadeSeconds < 0f || transition.CrossFadeSeconds > 60f) throw new ArgumentOutOfRangeException(nameof(transition));
        _transitions.Add(transition);
    }

    public void DefineFloat(string name, float value = 0f) => SetDefined(name, AnimationParameterKind2D.Float, value, false);
    public void DefineInteger(string name, int value = 0) => SetDefined(name, AnimationParameterKind2D.Integer, value, false);
    public void DefineBoolean(string name, bool value = false) => SetDefined(name, AnimationParameterKind2D.Boolean, value ? 1f : 0f, false);
    public void DefineTrigger(string name) => SetDefined(name, AnimationParameterKind2D.Trigger, 0f, false);
    public void SetFloat(string name, float value) => SetExisting(name, AnimationParameterKind2D.Float, value, false);
    public void SetInteger(string name, int value) => SetExisting(name, AnimationParameterKind2D.Integer, value, false);
    public void SetBoolean(string name, bool value) => SetExisting(name, AnimationParameterKind2D.Boolean, value ? 1f : 0f, false);
    public void SetTrigger(string name) => SetExisting(name, AnimationParameterKind2D.Trigger, 0f, true);

    public void Update(float deltaSeconds)
    {
        for (var i = 0; i < _transitions.Count; i++)
        {
            var transition = _transitions[i];
            if (!_current.TryGetValue(transition.Layer, out var current) || !string.Equals(current, transition.From, StringComparison.Ordinal)) continue;
            if (!_parameters.TryGetValue(transition.Parameter, out var parameter) || !Evaluate(parameter, transition)) continue;
            if (_mixer.GetNormalizedTime(transition.Layer) < transition.ExitTimeNormalized) continue;
            if (!_states.TryGetValue((transition.Layer, transition.To), out var next)) throw new InvalidOperationException($"Animation state '{transition.To}' on layer {transition.Layer} is missing.");
            _current[transition.Layer] = transition.To; _mixer.Play(transition.Layer, next, transition.CrossFadeSeconds);
            if (parameter.Kind == AnimationParameterKind2D.Trigger) _parameters[transition.Parameter] = parameter with { Triggered = false };
            break;
        }
        _mixer.Update(deltaSeconds);
        if (_parameters.Count != 0)
        {
            // Triggers are one simulation-tick pulses even when no transition consumed them.
            _triggerReset.Clear();
            foreach (var pair in _parameters) if (pair.Value.Kind == AnimationParameterKind2D.Trigger && pair.Value.Triggered) _triggerReset.Add(pair.Key);
            for (var i = 0; i < _triggerReset.Count; i++)
            {
                var key = _triggerReset[i]; var parameter = _parameters[key]; _parameters[key] = parameter with { Triggered = false };
            }
        }
    }

    private static bool Evaluate(Parameter p, AnimationControllerTransition2D t) => t.Condition switch
    {
        AnimationControllerCondition2D.Greater => p.Value > t.Threshold,
        AnimationControllerCondition2D.GreaterOrEqual => p.Value >= t.Threshold,
        AnimationControllerCondition2D.Less => p.Value < t.Threshold,
        AnimationControllerCondition2D.LessOrEqual => p.Value <= t.Threshold,
        AnimationControllerCondition2D.Equal => MathF.Abs(p.Value - t.Threshold) <= 1e-6f,
        AnimationControllerCondition2D.NotEqual => MathF.Abs(p.Value - t.Threshold) > 1e-6f,
        AnimationControllerCondition2D.True => p.Kind == AnimationParameterKind2D.Boolean && p.Value != 0f,
        AnimationControllerCondition2D.False => p.Kind == AnimationParameterKind2D.Boolean && p.Value == 0f,
        AnimationControllerCondition2D.Triggered => p.Kind == AnimationParameterKind2D.Trigger && p.Triggered,
        _ => false
    };

    private void SetDefined(string name, AnimationParameterKind2D kind, float value, bool triggered)
    {
        if (string.IsNullOrWhiteSpace(name) || !float.IsFinite(value)) throw new ArgumentException("Animation parameter is invalid.", nameof(name));
        if (!_parameters.TryAdd(name, new Parameter(kind, value, triggered))) throw new InvalidOperationException($"Animation parameter '{name}' already exists.");
    }
    private void SetExisting(string name, AnimationParameterKind2D kind, float value, bool triggered)
    {
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        if (!_parameters.TryGetValue(name, out var parameter) || parameter.Kind != kind) throw new InvalidOperationException($"Animation parameter '{name}' is missing or has a different type.");
        _parameters[name] = new Parameter(kind, value, triggered);
    }
}
