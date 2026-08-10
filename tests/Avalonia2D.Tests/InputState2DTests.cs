using System.Numerics;
using Avalonia2D.Scene.Input;

namespace Avalonia2D.Tests;

public sealed class InputState2DTests
{
    [Fact]
    public void TransientInputIsConsumedAtPublicationBoundary()
    {
        var state = new InputState2D();
        state.SetKey(InputKey2D.Space, true);
        state.SetPointer(1, new Vector2(10f, 20f), new Vector2(20f, 40f), PointerButtons2D.Left, 1f, true);
        var first = state.Publish(100);
        var second = state.Publish(200);
        Assert.True(first.IsDown(InputKey2D.Space));
        Assert.True(first.WasPressed(InputKey2D.Space));
        Assert.Equal(PointerButtons2D.Left, first.Pointer.Pressed);
        Assert.Equal(1f, first.Pointer.WheelDelta);
        Assert.True(second.IsDown(InputKey2D.Space));
        Assert.False(second.WasPressed(InputKey2D.Space));
        Assert.Equal(PointerButtons2D.None, second.Pointer.Pressed);
        Assert.Equal(0f, second.Pointer.WheelDelta);
    }
    [Fact]
    public void PointerDeltaAccumulatesAcrossEventsUntilPublication()
    {
        var state = new InputState2D();
        state.SetPointer(7, new Vector2(10f, 10f), new Vector2(10f, 10f), PointerButtons2D.None, 0f, true);
        state.Publish(1);
        state.SetPointer(7, new Vector2(13f, 14f), new Vector2(13f, 14f), PointerButtons2D.None, 0f, true);
        state.SetPointer(7, new Vector2(20f, 25f), new Vector2(20f, 25f), PointerButtons2D.None, 0f, true);
        var snapshot = state.Publish(2);
        Assert.Equal(new Vector2(10f, 15f), snapshot.Pointer.LogicalDelta);
    }

}
