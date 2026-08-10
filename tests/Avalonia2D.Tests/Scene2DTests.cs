using Avalonia2D.Scene;
using Avalonia2D.Scene.Input;

namespace Avalonia2D.Tests;

public sealed class Scene2DTests
{
    [Fact]
    public void StepFlushesCommandsBeforeSimulationAndPublishesAfterIt()
    {
        using var scene = new Scene2D();
        var handle = scene.World.EnqueueCreateNode("queued");
        var observedAlive = false;
        scene.FixedUpdating += (_, _) =>
        {
            observedAlive = scene.World.IsAlive(handle);
            scene.World.SetName(handle, "updated-during-step");
        };
        var result = scene.Step(1d / 60d, InputSnapshot2D.Empty);
        Assert.True(observedAlive);
        Assert.True(result.SnapshotPublished);
        using var snapshot = scene.AcquireSnapshot();
        Assert.True(snapshot.World.TryGet(handle, out var node));
        Assert.Equal("updated-during-step", node.Name);
    }
    [Fact]
    public void FailedWorldPublicationDoesNotPublishNewCameraOrInputState()
    {
        using var scene = new Scene2D();
        using var first = scene.AcquireSnapshot();
        scene.Camera.Zoom = 2f;
        Assert.True(scene.Step(1d / 60d, new InputSnapshot2D(1, 1, default, 0, 0, 0)).SnapshotPublished);
        using var second = scene.AcquireSnapshot();
        scene.Camera.Zoom = 3f;
        Assert.True(scene.Step(1d / 60d, new InputSnapshot2D(2, 2, default, 0, 0, 0)).SnapshotPublished);
        using var third = scene.AcquireSnapshot();

        scene.Camera.Zoom = 4f;
        var failed = scene.Step(1d / 60d, new InputSnapshot2D(3, 3, default, 0, 0, 0));
        Assert.False(failed.SnapshotPublished);
        using var latest = scene.AcquireSnapshot();
        Assert.Equal(3f, latest.Camera.Zoom);
        Assert.Equal(2L, latest.Input.Sequence);
        Assert.Equal(2L, latest.StepNumber);
    }

    [Fact]
    public void RecursiveStepIsRejected()
    {
        using var scene = new Scene2D();
        scene.FixedUpdating += (_, _) => Assert.Throws<InvalidOperationException>(() => scene.Step(1d / 60d));
        scene.Step(1d / 60d);
    }

    [Fact]
    public void SceneFixedUpdatePayloadIsAValueType()
    {
        Assert.True(typeof(SceneFixedUpdateEventArgs2D).IsValueType);
    }

}
