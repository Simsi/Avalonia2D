using System.Numerics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Graphics;
using Avalonia2D.Engine;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;

namespace Avalonia2D.Editor.Tooling;

public readonly record struct EditorHierarchyItem2D(NodeHandle2D Node, NodeHandle2D Parent, string Name, int Depth, bool Enabled);
public readonly record struct EditorSceneValidationIssue2D(string Code, string Message, NodeHandle2D Node, bool IsError);

public interface IEditorCommand2D
{
    string Name { get; }
    void Execute();
    void Undo();
}

public sealed class EditorCommandStack2D
{
    private readonly List<IEditorCommand2D> _undo = new(128);
    private readonly List<IEditorCommand2D> _redo = new(128);
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public void Execute(IEditorCommand2D command)
    {
        ArgumentNullException.ThrowIfNull(command); command.Execute(); _undo.Add(command); _redo.Clear();
    }
    public bool Undo()
    {
        if (_undo.Count == 0) return false;
        var index = _undo.Count - 1; var command = _undo[index]; _undo.RemoveAt(index); command.Undo(); _redo.Add(command); return true;
    }
    public bool Redo()
    {
        if (_redo.Count == 0) return false;
        var index = _redo.Count - 1; var command = _redo[index]; _redo.RemoveAt(index); command.Execute(); _undo.Add(command); return true;
    }
    public void Clear() { _undo.Clear(); _redo.Clear(); }
}

public sealed class EditorSession2D
{
    private sealed class TransformCommand(EditorSession2D owner, NodeHandle2D node, Transform2D before, Transform2D after) : IEditorCommand2D
    {
        public string Name => "Transform";
        public void Execute() => owner.ApplyTransform(node, after);
        public void Undo() => owner.ApplyTransform(node, before);
    }
    private sealed class NameCommand(EditorSession2D owner, NodeHandle2D node, string? before, string? after) : IEditorCommand2D
    {
        public string Name => "Rename";
        public void Execute() => owner.ApplyName(node, after);
        public void Undo() => owner.ApplyName(node, before);
    }
    private sealed class EnabledCommand(EditorSession2D owner, NodeHandle2D node, bool before, bool after) : IEditorCommand2D
    {
        public string Name => "Enabled";
        public void Execute() => owner.ApplyEnabled(node, after);
        public void Undo() => owner.ApplyEnabled(node, before);
    }
    private sealed class ParentCommand(EditorSession2D owner, NodeHandle2D node, NodeHandle2D before, NodeHandle2D after) : IEditorCommand2D
    {
        public string Name => "Reparent";
        public void Execute() => owner.ApplyParent(node, after);
        public void Undo() => owner.ApplyParent(node, before);
    }

    private NodeHandle2D _selection;

    public EditorSession2D(Engine2D engine)
    {
        Engine = engine ?? throw new ArgumentNullException(nameof(engine));
        Scene = engine.Advanced.Scene;
        Components = engine.Advanced.Components;
        AssetReferences = engine.Advanced.AssetReferences;
        Assets = new EditorAssetBrowser2D(AssetReferences, engine.AssetBindings);
    }

    public event EventHandler? SelectionChanged;
    public Engine2D Engine { get; }
    public Scene2D Scene { get; }
    public ComponentWorld2D Components { get; }
    public SceneAssetReferenceTable2D AssetReferences { get; }
    public EditorAssetBrowser2D Assets { get; }
    public EditorCommandStack2D Commands { get; } = new();
    public EditorExtensionRegistry2D Extensions { get; } = new();
    public FrameProfiler2D Profiler { get; } = new(1200);
    public NodeHandle2D Selection => _selection;

    public void Select(NodeHandle2D node)
    {
        if (node.IsValid && !Scene.World.IsAlive(node)) throw new ArgumentException("Selection node is not alive.", nameof(node));
        if (_selection == node) return; _selection = node; SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public EditorHierarchyItem2D[] CaptureHierarchy()
    {
        using var lease = Scene.AcquireSnapshot();
        var span = lease.World.Span;
        var result = new EditorHierarchyItem2D[span.Length];
        for (var i = 0; i < span.Length; i++) result[i] = new EditorHierarchyItem2D(span[i].Handle, span[i].Parent, span[i].Name ?? "Node", span[i].Depth, span[i].Enabled);
        Array.Sort(result, static (a, b) => a.Depth != b.Depth ? a.Depth.CompareTo(b.Depth) : a.Node.Index.CompareTo(b.Node.Index));
        return result;
    }

    public void SetTransform(NodeHandle2D node, Transform2D transform)
    {
        transform.Validate(); var before = Scene.World.GetTransform(node); if (before == transform) return;
        Commands.Execute(new TransformCommand(this, node, before, transform));
    }
    public void SetName(NodeHandle2D node, string? name)
    {
        var before = Scene.World.GetName(node); if (before == name) return; Commands.Execute(new NameCommand(this, node, before, name));
    }
    public void SetEnabled(NodeHandle2D node, bool enabled)
    {
        var before = Scene.World.GetEnabled(node); if (before == enabled) return; Commands.Execute(new EnabledCommand(this, node, before, enabled));
    }

    public void SetParent(NodeHandle2D node, NodeHandle2D parent)
    {
        var before = Scene.World.GetParent(node);
        var resolved = parent.IsValid ? parent : Scene.World.Root;
        if (before == resolved) return;
        Commands.Execute(new ParentCommand(this, node, before, resolved));
    }

    public Avalonia2D.Engine.Entity2D CreateEntity(string? name = null, NodeHandle2D parent = default, Transform2D? transform = null)
    {
        var parentEntity = parent.IsValid && parent != Scene.World.Root ? Engine.ResolveEntity(parent) : default;
        var entity = Engine.CreateEntity(name, parentEntity, transform);
        Scene.World.PublishSnapshot();
        return entity;
    }

    private void ApplyTransform(NodeHandle2D node, Transform2D transform)
    {
        Scene.World.SetTransform(node, transform);
        Scene.World.PublishSnapshot();
    }

    private void ApplyName(NodeHandle2D node, string? name)
    {
        Scene.World.SetName(node, name);
        Scene.World.PublishSnapshot();
    }

    private void ApplyEnabled(NodeHandle2D node, bool enabled)
    {
        Scene.World.SetEnabled(node, enabled);
        Scene.World.PublishSnapshot();
    }

    private void ApplyParent(NodeHandle2D node, NodeHandle2D parent)
    {
        Scene.World.SetParent(node, parent);
        Scene.World.PublishSnapshot();
    }

    public EnginePrefab2D CapturePrefab(NodeHandle2D root) => Engine.CapturePrefab(Engine.ResolveEntity(root));
    public void Save(Stream destination) => Engine.Save(destination, true);
    public SceneLoadResult2D Load(Stream source) { Commands.Clear(); Select(default); return Engine.Load(source); }

    public string[] CaptureComponentNames(NodeHandle2D node)
    {
        var names = new List<string>(Components.GetComponentTypes(node).Count + 7);
        if (Engine.ResolveEntity(node) is var entity)
        {
            if (entity.HasSprite) names.Add("Sprite");
            if (entity.HasText) names.Add("Text");
            if (entity.HasShape) names.Add("Shape");
            if (entity.HasVector) names.Add("Vector");
            if (entity.HasTilemap) names.Add("Tilemap");
            if (entity.HasCamera) names.Add("Camera");
            if (entity.HasAnimation) names.Add("Animation");
        }
        foreach (var type in Components.GetComponentTypes(node)) names.Add(type.Value);
        return names.ToArray();
    }

    public EditorSceneValidationIssue2D[] ValidateScene()
    {
        using var lease = Scene.AcquireSnapshot();
        var span = lease.World.Span;
        var issues = new List<EditorSceneValidationIssue2D>();
        var handles = new HashSet<NodeHandle2D>();
        foreach (ref readonly var node in span)
        {
            if (!handles.Add(node.Handle)) issues.Add(new EditorSceneValidationIssue2D("duplicate-node", $"Duplicate node handle {node.Handle}.", node.Handle, true));
            if (node.Handle != Scene.World.Root && !node.Parent.IsValid) issues.Add(new EditorSceneValidationIssue2D("orphan", $"Node {node.Handle} has no parent.", node.Handle, true));
            if (!float.IsFinite(node.WorldMatrix.M11) || !float.IsFinite(node.WorldMatrix.M22) || !float.IsFinite(node.WorldMatrix.M31) || !float.IsFinite(node.WorldMatrix.M32))
                issues.Add(new EditorSceneValidationIssue2D("non-finite-transform", $"Node {node.Handle} has a non-finite world matrix.", node.Handle, true));
        }
        foreach (var extension in Extensions.Extensions)
        {
            var extensionIssues = extension.ValidateScene(this) ?? throw new InvalidOperationException($"Editor extension '{extension.Id}' returned null validation results.");
            issues.AddRange(extensionIssues);
        }
        return issues.ToArray();
    }

    public void RecordFrame(in RenderFrameStatistics2D frame, long managedAllocatedBytes, int drawCalls, int commands)
        => Profiler.Add(new FrameProfileSample2D(
            frame.FrameNumber,
            frame.BackendMilliseconds,
            frame.Rhi.GpuMilliseconds,
            managedAllocatedBytes,
            drawCalls,
            commands,
            DateTimeOffset.UtcNow.UtcDateTime.Ticks,
            new FrameCpuBreakdown2D(
                frame.RecordMilliseconds,
                frame.SubmitMilliseconds,
                0d,
                0d,
                0d,
                0d,
                0d,
                frame.Rhi.RegistryDeltaMilliseconds,
                frame.Rhi.BackendPrepareMilliseconds,
                frame.Rhi.BackendExecuteMilliseconds,
                0d)));

    public void WriteDiagnosticBundle(Stream destination, RenderSurface2D surface, RecentEngineLogSink2D logs, string engineVersion, Exception? exception = null)
    {
        var summary = Profiler.Summarize();
        var resources = surface.Resources.CaptureStatistics();
        var bundle = new EngineDiagnosticBundle2D()
            .AddLogs(logs.Snapshot())
            .AddSection("frame-profile", System.Text.Json.JsonSerializer.Serialize(summary))
            .AddSection("rhi-resources", System.Text.Json.JsonSerializer.Serialize(resources))
            .AddSection("scene", $"nodes={Scene.World.ActiveNodeCount}; changeVersion={Scene.World.ChangeVersion}; components={Components.RegisteredTypeCount}");
        if (exception is not null) bundle.AddException(exception);
        bundle.Write(destination, engineVersion);
    }
}

public sealed class EditorDebugDraw2D
{
    private readonly ShapeScene2D _scene = new();
    private readonly List<ShapeHandle2D> _handles = new(128);
    public ShapeScene2D Scene => _scene;
    public void Clear()
    {
        foreach (var handle in _handles) _scene.Destroy(handle); _handles.Clear(); _scene.PublishChanges();
    }
    public void AddAabb(Vector2 min, Vector2 max, Avalonia2D.Graphics.ColorRgba2D color, int layer = int.MaxValue - 100)
    {
        var size = max - min; if (size.X <= 0f || size.Y <= 0f) return;
        _handles.Add(_scene.Create(new ShapeDescriptor2D { Kind = ShapeKind2D.Rectangle, Position = (min + max) * 0.5f, Size = size, Pivot = new Vector2(0.5f), Fill = Avalonia2D.Graphics.ColorRgba2D.Transparent, Stroke = color, StrokeWidth = 1f, Layer = layer }));
    }
    public void Publish() => _scene.PublishChanges();
}
