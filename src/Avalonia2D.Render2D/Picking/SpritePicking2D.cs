using System.Numerics;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Picking;

public readonly record struct SpritePickHit2D(
    SpriteHandle2D Sprite,
    Vector2 WorldPoint,
    Vector2 LocalUv,
    Vector2 TextureUv,
    int DrawIndex,
    int Layer,
    int OrderInLayer);

public interface ISpriteAlphaHitTest2D
{
    bool HitTest(SpriteHandle2D sprite, Vector2 localUv);
}

public sealed class SpriteAlphaMask2D
{
    private readonly ulong[] _bits;
    public SpriteAlphaMask2D(int width, int height, ReadOnlySpan<byte> alpha, byte threshold = 1)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (alpha.Length != checked(width * height)) throw new ArgumentException("Alpha mask byte count must equal width*height.", nameof(alpha));
        Width = width;
        Height = height;
        _bits = new ulong[(alpha.Length + 63) >> 6];
        for (var i = 0; i < alpha.Length; i++) if (alpha[i] >= threshold) _bits[i >> 6] |= 1UL << (i & 63);
    }
    public int Width { get; }
    public int Height { get; }
    public bool Hit(Vector2 uv)
    {
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y) || uv.X < 0f || uv.X > 1f || uv.Y < 0f || uv.Y > 1f) return false;
        var x = Math.Min(Width - 1, (int)(uv.X * Width));
        var y = Math.Min(Height - 1, (int)(uv.Y * Height));
        var index = checked(y * Width + x);
        return (_bits[index >> 6] & (1UL << (index & 63))) != 0;
    }
}

public sealed class SpriteAlphaMaskRegistry2D : ISpriteAlphaHitTest2D
{
    private readonly object _gate = new();
    private readonly Dictionary<SpriteHandle2D, SpriteAlphaMask2D> _masks = new();

    public void Set(SpriteHandle2D sprite, SpriteAlphaMask2D mask)
    {
        if (!sprite.IsValid) throw new ArgumentException("Sprite handle is invalid.", nameof(sprite));
        ArgumentNullException.ThrowIfNull(mask);
        lock (_gate) _masks[sprite] = mask;
    }

    public bool Remove(SpriteHandle2D sprite) { lock (_gate) return _masks.Remove(sprite); }
    public bool HitTest(SpriteHandle2D sprite, Vector2 localUv)
    {
        lock (_gate) return !_masks.TryGetValue(sprite, out var mask) || mask.Hit(localUv);
    }
}

public enum PointerInteractionKind2D : byte
{
    HoverEnter = 1,
    HoverLeave = 2,
    Press = 3,
    Release = 4,
    Drag = 5
}

public readonly record struct SpritePointerInteraction2D(
    PointerInteractionKind2D Kind,
    int PointerId,
    SpriteHandle2D Sprite,
    Vector2 WorldPoint,
    Vector2 WorldDelta,
    bool Captured);

public delegate void SpritePointerInteractionEventHandler2D(object? sender, SpritePointerInteraction2D interaction);

/// <summary>Retained pointer hover/capture/drag router. Capture keeps the pressed sprite targeted while a pointer leaves its bounds.</summary>
public sealed class SpritePointerRouter2D
{
    private readonly Dictionary<int, PointerState> _states = new();

    public event SpritePointerInteractionEventHandler2D? Interaction;

    public void Update(Avalonia2D.Scene.Input.InputSnapshot2D input, SpriteRenderer2D renderer, Avalonia2D.Scene.Cameras.CameraView2D cameraView, ISpriteAlphaHitTest2D? alphaHitTest = null)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        for (var i = 0; i < input.Pointers.Count; i++)
        {
            var pointer = input.Pointers[i];
            var world = cameraView.LogicalToWorldPoint(pointer.LogicalPosition);
            var worldPrevious = cameraView.LogicalToWorldPoint(pointer.LogicalPosition - pointer.LogicalDelta);
            var delta = world - worldPrevious;
            _states.TryGetValue(pointer.PointerId, out var state);
            var hovered = renderer.TryPickWorldPoint(world, out var hit, 0, alphaHitTest) ? hit.Sprite : SpriteHandle2D.Invalid;
            if (state.Hovered != hovered)
            {
                if (state.Hovered.IsValid) Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.HoverLeave, pointer.PointerId, state.Hovered, world, delta, state.Captured.IsValid));
                if (hovered.IsValid) Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.HoverEnter, pointer.PointerId, hovered, world, delta, state.Captured.IsValid));
                state.Hovered = hovered;
            }
            if ((pointer.Pressed & Avalonia2D.Scene.Input.PointerButtons2D.Left) != 0 && hovered.IsValid)
            {
                state.Captured = hovered;
                Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.Press, pointer.PointerId, hovered, world, delta, true));
            }
            if (state.Captured.IsValid && pointer.LogicalDelta != Vector2.Zero)
                Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.Drag, pointer.PointerId, state.Captured, world, delta, true));
            if ((pointer.Released & Avalonia2D.Scene.Input.PointerButtons2D.Left) != 0 && state.Captured.IsValid)
            {
                Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.Release, pointer.PointerId, state.Captured, world, delta, true));
                state.Captured = SpriteHandle2D.Invalid;
            }

            // Touch/pen pointer identifiers are commonly unique per contact. Retaining
            // states after release would make this dictionary grow for the lifetime of
            // the application. Emit the terminal hover edge and retire the state once
            // the release snapshot has been consumed.
            if (pointer.DeviceKind != Avalonia2D.Scene.Input.PointerDeviceKind2D.Mouse
                && pointer.Buttons == Avalonia2D.Scene.Input.PointerButtons2D.None
                && pointer.Released != Avalonia2D.Scene.Input.PointerButtons2D.None)
            {
                if (state.Hovered.IsValid)
                    Interaction?.Invoke(this, new SpritePointerInteraction2D(PointerInteractionKind2D.HoverLeave, pointer.PointerId, state.Hovered, world, delta, false));
                _states.Remove(pointer.PointerId);
                continue;
            }
            _states[pointer.PointerId] = state;
        }
    }

    public bool TryGetCapture(int pointerId, out SpriteHandle2D sprite)
    {
        if (_states.TryGetValue(pointerId, out var state) && state.Captured.IsValid) { sprite = state.Captured; return true; }
        sprite = default;
        return false;
    }

    public void ReleaseCapture(int pointerId)
    {
        if (!_states.TryGetValue(pointerId, out var state)) return;
        state.Captured = SpriteHandle2D.Invalid;
        _states[pointerId] = state;
    }

    private struct PointerState { public SpriteHandle2D Hovered; public SpriteHandle2D Captured; }
}
