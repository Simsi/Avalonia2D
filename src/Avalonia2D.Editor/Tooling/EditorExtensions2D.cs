using Avalonia2D.Engine;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Editor.Tooling;

/// <summary>
/// Editor-only extension point. Runtime engines never depend on editor assemblies; tooling can add validators,
/// hierarchy annotations and inspector models without changing scene/runtime serialization contracts.
/// </summary>
public interface IEditorExtension2D
{
    string Id { get; }
    IEnumerable<EditorSceneValidationIssue2D> ValidateScene(EditorSession2D session);
    object? CreateInspectorModel(EditorSession2D session, Entity2D entity) => null;
    string? GetHierarchyAnnotation(EditorSession2D session, Entity2D entity) => null;
}

public sealed class EditorExtensionRegistry2D
{
    private readonly SortedDictionary<string, IEditorExtension2D> _extensions = new(StringComparer.Ordinal);

    public int Count => _extensions.Count;
    public IEnumerable<IEditorExtension2D> Extensions => _extensions.Values;

    public void Register(IEditorExtension2D extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (string.IsNullOrWhiteSpace(extension.Id)) throw new ArgumentException("Editor extension id cannot be empty.", nameof(extension));
        if (!_extensions.TryAdd(extension.Id, extension)) throw new InvalidOperationException($"Editor extension '{extension.Id}' is already registered.");
    }

    public bool TryGet(string id, out IEditorExtension2D? extension)
    {
        if (string.IsNullOrWhiteSpace(id)) { extension = null; return false; }
        return _extensions.TryGetValue(id, out extension);
    }

    public object? CreateInspectorModel(EditorSession2D session, NodeHandle2D node, string extensionId)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!TryGet(extensionId, out var extension) || extension is null) return null;
        return extension.CreateInspectorModel(session, session.Engine.ResolveEntity(node));
    }
}
