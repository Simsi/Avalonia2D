using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Serialization;

public interface ISceneMigration2D
{
    int FromVersion { get; }
    int ToVersion { get; }
    JsonObject Migrate(JsonObject document);
}

public sealed class SceneMigrationRegistry2D
{
    private readonly Dictionary<int, ISceneMigration2D> _migrations = new();
    public void Register(ISceneMigration2D migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        if (migration.ToVersion != migration.FromVersion + 1) throw new ArgumentException("Scene migrations must advance exactly one version.", nameof(migration));
        if (!_migrations.TryAdd(migration.FromVersion, migration))
            throw new InvalidOperationException($"A scene migration from version {migration.FromVersion} is already registered.");
    }
    internal JsonObject Upgrade(JsonObject document, int currentVersion)
    {
        var version = document["version"]?.GetValue<int>() ?? throw new InvalidDataException("Scene document has no version.");
        if (version > currentVersion) throw new InvalidDataException($"Scene version {version} is newer than supported version {currentVersion}.");
        while (version < currentVersion)
        {
            if (!_migrations.TryGetValue(version, out var migration)) throw new InvalidDataException($"No scene migration is registered from version {version}.");
            document = migration.Migrate(document) ?? throw new InvalidDataException($"Migration {version}->{version + 1} returned null.");
            version = migration.ToVersion;
            document["version"] = version;
        }
        return document;
    }
}

public sealed class SceneAssetReferenceTable2D
{
    private readonly SortedDictionary<string, StableAssetReference2D> _entries = new(StringComparer.Ordinal);
    public IReadOnlyDictionary<string, StableAssetReference2D> Entries => _entries;
    public void Set(string alias, StableAssetReference2D reference)
    {
        if (string.IsNullOrWhiteSpace(alias)) throw new ArgumentException("Asset alias cannot be empty.", nameof(alias));
        reference.Validate();
        _entries[alias] = reference;
    }
    public bool TryGet(string alias, out StableAssetReference2D reference) => _entries.TryGetValue(alias, out reference);
    public bool Remove(string alias) => _entries.Remove(alias);
    internal void Clear() => _entries.Clear();
}

public enum SceneLoadMode2D : byte { ReplaceChildren = 1, Append = 2 }

public readonly record struct SceneLoadResult2D(IReadOnlyDictionary<string, NodeHandle2D> NodesByStableId, int LoadedNodeCount, int LoadedComponentCount);

public sealed class SceneSerializer2D
{
    public const int CurrentVersion = 1;
    private readonly SceneMigrationRegistry2D _migrations;
    public SceneSerializer2D(SceneMigrationRegistry2D? migrations = null) => _migrations = migrations ?? new SceneMigrationRegistry2D();

    public void Save(Scene2D scene, ComponentWorld2D components, Stream destination, SceneAssetReferenceTable2D? assets = null, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(components); ArgumentNullException.ThrowIfNull(destination);
        if (!ReferenceEquals(components.World, scene.World)) throw new ArgumentException("ComponentWorld2D must be bound to the serialized Scene2D.", nameof(components));
        // Save is an authoring/owner-thread operation: serialize the current live scene, never a stale publication.
        if (!scene.World.PublishSnapshot())
            throw new InvalidOperationException("Cannot serialize the current scene while all immutable World2D snapshot buffers are leased.");
        using var lease = scene.AcquireSnapshot();
        var nodes = lease.World.Span;
        var stableIds = new Dictionary<NodeHandle2D, string>(nodes.Length);
        stableIds[scene.World.Root] = "root";
        var ordered = nodes.ToArray();
        Array.Sort(ordered, static (a, b) => a.Depth != b.Depth ? a.Depth.CompareTo(b.Depth) : a.Handle.Index.CompareTo(b.Handle.Index));
        var sequence = 0;
        foreach (var node in ordered) if (node.Handle != scene.World.Root) stableIds[node.Handle] = $"n{++sequence:D8}";

        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = indented });
        writer.WriteStartObject();
        writer.WriteNumber("version", CurrentVersion);
        writer.WriteString("format", "Avalonia2D.Scene");
        writer.WriteStartArray("assets");
        if (assets is not null) foreach (var pair in assets.Entries)
        {
            writer.WriteStartObject(); writer.WriteString("alias", pair.Key); writer.WriteString("type", pair.Value.AssetType); writer.WriteString("key", pair.Value.Key.Value);
            if (pair.Value.ContentId is { } id) writer.WriteString("contentId", id.ToString());
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteStartArray("nodes");
        foreach (var node in ordered)
        {
            if (node.Handle == scene.World.Root) continue;
            writer.WriteStartObject();
            writer.WriteString("id", stableIds[node.Handle]);
            writer.WriteString("parent", node.Parent.IsValid && stableIds.TryGetValue(node.Parent, out var parent) ? parent : "root");
            if (node.Name is not null) writer.WriteString("name", node.Name);
            writer.WriteBoolean("enabled", node.Enabled);
            WriteTransform(writer, node.LocalTransform);
            writer.WriteStartArray("components");
            foreach (var component in components.Serialize(node.Handle))
            {
                writer.WriteStartObject(); writer.WriteString("type", component.TypeId.Value); writer.WriteNumber("version", component.Version); writer.WritePropertyName("data"); component.Data.WriteTo(writer); writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public SceneLoadResult2D Load(Scene2D scene, ComponentWorld2D components, Stream source, SceneAssetReferenceTable2D? assets = null, SceneLoadMode2D mode = SceneLoadMode2D.ReplaceChildren)
    {
        ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(components); ArgumentNullException.ThrowIfNull(source);
        if (!ReferenceEquals(components.World, scene.World)) throw new ArgumentException("ComponentWorld2D must be bound to the target Scene2D.", nameof(components));
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var rootNode = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException("Scene document root must be an object.");
        rootNode = _migrations.Upgrade(rootNode, CurrentVersion);
        if (!string.Equals(rootNode["format"]?.GetValue<string>(), "Avalonia2D.Scene", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported scene format.");

        // Preflight the complete document before ReplaceChildren can destroy the live scene.
        ValidateDocument(rootNode, components, assets, mode);

        if (mode == SceneLoadMode2D.ReplaceChildren)
        {
            foreach (var child in scene.World.GetChildren(scene.World.Root)) scene.World.DestroyNode(child);
            components.SynchronizeLifetime();
            assets?.Clear();
        }

        if (assets is not null && rootNode["assets"] is JsonArray assetArray)
        {
            for (var index = 0; index < assetArray.Count; index++)
            {
                var item = assetArray[index] as JsonObject ?? throw new InvalidDataException($"Asset entry {index} must be an object.");
                var (alias, reference) = ReadAssetReference(item);
                assets.Set(alias, reference);
            }
        }

        var map = new Dictionary<string, NodeHandle2D>(StringComparer.Ordinal) { ["root"] = scene.World.Root };
        var componentCount = 0;
        var nodeArray = (JsonArray)rootNode["nodes"]!;
        for (var nodeIndex = 0; nodeIndex < nodeArray.Count; nodeIndex++)
        {
            var item = (JsonObject)nodeArray[nodeIndex]!;
            var id = RequireString(item, "id");
            var parentId = item["parent"]?.GetValue<string>() ?? "root";
            var parent = map[parentId]; // parent ordering was guaranteed by preflight.
            var transform = ReadTransform(item);
            var node = scene.World.CreateNode(item["name"]?.GetValue<string>(), parent, transform).Handle;
            if (item["enabled"]?.GetValue<bool>() == false) scene.World.SetEnabled(node, false);
            map.Add(id, node);
            if (item["components"] is JsonArray componentArray)
            {
                for (var componentIndex = 0; componentIndex < componentArray.Count; componentIndex++)
                {
                    var componentNode = (JsonObject)componentArray[componentIndex]!;
                    var serialized = ReadSerializedComponent(componentNode);
                    components.Deserialize(node, serialized);
                    componentCount++;
                }
            }
        }
        scene.World.PublishSnapshot();
        return new SceneLoadResult2D(map, map.Count - 1, componentCount);
    }

    private static void ValidateDocument(JsonObject rootNode, ComponentWorld2D components, SceneAssetReferenceTable2D? existingAssets, SceneLoadMode2D mode)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal) { "root" };
        if (rootNode["assets"] is { } assetsNode)
        {
            if (assetsNode is not JsonArray assets) throw new InvalidDataException("Scene assets must be an array.");
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < assets.Count; i++)
            {
                var item = assets[i] as JsonObject ?? throw new InvalidDataException($"Asset entry {i} must be an object.");
                var (alias, reference) = ReadAssetReference(item);
                if (!aliases.Add(alias)) throw new InvalidDataException($"Duplicate asset alias '{alias}'.");
                if (mode == SceneLoadMode2D.Append && existingAssets?.TryGet(alias, out var existingReference) == true && existingReference != reference)
                    throw new InvalidDataException($"Append asset alias '{alias}' conflicts with the existing stable asset reference.");
            }
        }

        if (rootNode["nodes"] is not JsonArray nodes) throw new InvalidDataException("Scene document has no nodes array.");
        for (var i = 0; i < nodes.Count; i++)
        {
            var item = nodes[i] as JsonObject ?? throw new InvalidDataException($"Scene node entry {i} must be an object.");
            var id = RequireString(item, "id");
            if (string.Equals(id, "root", StringComparison.Ordinal) || !ids.Add(id)) throw new InvalidDataException($"Duplicate or reserved scene node id '{id}'.");
            var parent = item["parent"]?.GetValue<string>() ?? "root";
            if (!ids.Contains(parent)) throw new InvalidDataException($"Parent '{parent}' must appear before child '{id}'.");
            ReadTransform(item).Validate();
            if (item["enabled"] is { } enabled) _ = enabled.GetValue<bool>();
            if (item["components"] is not { } componentsNode) continue;
            if (componentsNode is not JsonArray componentArray) throw new InvalidDataException($"Components for node '{id}' must be an array.");
            var componentTypes = new HashSet<ComponentTypeId2D>();
            for (var componentIndex = 0; componentIndex < componentArray.Count; componentIndex++)
            {
                var componentNode = componentArray[componentIndex] as JsonObject ?? throw new InvalidDataException($"Component entry {componentIndex} for node '{id}' must be an object.");
                var serialized = ReadSerializedComponent(componentNode);
                if (!componentTypes.Add(serialized.TypeId)) throw new InvalidDataException($"Node '{id}' contains duplicate component type '{serialized.TypeId}'.");
                components.ValidateSerialized(serialized);
            }
        }
    }

    private static SerializedComponent2D ReadSerializedComponent(JsonObject componentNode)
    {
        var type = new ComponentTypeId2D(RequireString(componentNode, "type"));
        var version = componentNode["version"]?.GetValue<int>() ?? throw new InvalidDataException($"Component '{type}' has no version.");
        if (version < 1) throw new InvalidDataException($"Component '{type}' has invalid version {version}.");
        if (!componentNode.TryGetPropertyValue("data", out var dataNode)) throw new InvalidDataException($"Component '{type}' has no data payload.");
        return new SerializedComponent2D(type, version, ParseElement(dataNode?.ToJsonString() ?? "null"));
    }

    private static (string Alias, StableAssetReference2D Reference) ReadAssetReference(JsonObject item)
    {
        var alias = RequireString(item, "alias");
        var type = RequireString(item, "type");
        var key = new ResourceKey2D(RequireString(item, "key"));
        AssetContentId2D? contentId = null;
        if (item.TryGetPropertyValue("contentId", out var contentNode) && contentNode is not null)
        {
            var hex = contentNode.GetValue<string>();
            if (hex.Length != 32
                || !ulong.TryParse(hex[..16], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var high)
                || !ulong.TryParse(hex[16..], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var low))
                throw new InvalidDataException($"Asset '{alias}' has an invalid 128-bit contentId.");
            contentId = new AssetContentId2D(high, low);
        }
        return (alias, new StableAssetReference2D(type, key, contentId));
    }

    private static void WriteTransform(Utf8JsonWriter writer, Transform2D transform)
    {
        writer.WriteStartObject("transform"); WriteVector(writer, "position", transform.Position); writer.WriteNumber("rotation", transform.Rotation); WriteVector(writer, "scale", transform.Scale); WriteVector(writer, "pivot", transform.Pivot); writer.WriteEndObject();
    }
    private static Transform2D ReadTransform(JsonObject node)
    {
        var transform = node["transform"] as JsonObject ?? throw new InvalidDataException("Node transform is missing.");
        return new Transform2D(
            ReadRequiredVector(transform, "position"),
            RequireFiniteFloat(transform, "rotation"),
            ReadRequiredVector(transform, "scale"),
            ReadRequiredVector(transform, "pivot"));
    }
    private static void WriteVector(Utf8JsonWriter writer, string name, Vector2 value) { writer.WriteStartArray(name); writer.WriteNumberValue(value.X); writer.WriteNumberValue(value.Y); writer.WriteEndArray(); }
    private static Vector2 ReadRequiredVector(JsonObject node, string name)
    {
        if (node[name] is not JsonArray value || value.Count != 2)
            throw new InvalidDataException($"Scene vector '{name}' must contain exactly two numbers.");
        var x = value[0]?.GetValue<float>() ?? throw new InvalidDataException($"Scene vector '{name}' X is missing.");
        var y = value[1]?.GetValue<float>() ?? throw new InvalidDataException($"Scene vector '{name}' Y is missing.");
        if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidDataException($"Scene vector '{name}' must be finite.");
        return new Vector2(x, y);
    }
    private static float RequireFiniteFloat(JsonObject node, string name)
    {
        var value = node[name]?.GetValue<float>() ?? throw new InvalidDataException($"Required number '{name}' is missing.");
        if (!float.IsFinite(value)) throw new InvalidDataException($"Required number '{name}' must be finite.");
        return value;
    }
    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
    private static string RequireString(JsonObject node, string name)
    {
        var value = node[name]?.GetValue<string>() ?? throw new InvalidDataException($"Required string '{name}' is missing.");
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidDataException($"Required string '{name}' cannot be empty.");
        return value;
    }
}

public sealed class Prefab2D
{
    private readonly NodeRecord[] _nodes;
    private Prefab2D(NodeRecord[] nodes) => _nodes = nodes;
    public int NodeCount => _nodes.Length;

    public static Prefab2D Capture(Scene2D scene, ComponentWorld2D components, NodeHandle2D root)
    {
        ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(components);
        if (!ReferenceEquals(scene.World, components.World)) throw new ArgumentException("ComponentWorld2D must be bound to the captured Scene2D.", nameof(components));
        if (!scene.World.IsAlive(root)) throw new ArgumentException("Prefab root must be alive.", nameof(root));
        // Capture is an authoring/owner-thread operation and must observe the latest mutations.
        if (!scene.World.PublishSnapshot())
            throw new InvalidOperationException("Cannot capture a current prefab while all immutable World2D snapshot buffers are leased.");
        using var lease = scene.AcquireSnapshot();
        var all = lease.World.Span;
        var included = new HashSet<NodeHandle2D> { root };
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (ref readonly var node in all)
                if (!included.Contains(node.Handle) && included.Contains(node.Parent)) { included.Add(node.Handle); changed = true; }
        }
        var selected = all.ToArray().Where(node => included.Contains(node.Handle)).OrderBy(node => node.Depth).ThenBy(node => node.Handle.Index).ToArray();
        var localIndex = new Dictionary<NodeHandle2D, int>(selected.Length);
        for (var i = 0; i < selected.Length; i++) localIndex[selected[i].Handle] = i;
        var records = new NodeRecord[selected.Length];
        for (var i = 0; i < selected.Length; i++)
        {
            var node = selected[i];
            records[i] = new NodeRecord(node.Name, node.LocalTransform, node.Enabled, node.Handle == root ? -1 : localIndex[node.Parent], components.Serialize(node.Handle));
        }
        return new Prefab2D(records);
    }

    public void Save(Stream destination, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = indented });
        writer.WriteStartObject(); writer.WriteString("format", "Avalonia2D.Prefab"); writer.WriteNumber("version", 1); writer.WriteStartArray("nodes");
        foreach (ref readonly var record in _nodes.AsSpan())
        {
            writer.WriteStartObject(); if (record.Name is not null) writer.WriteString("name", record.Name); writer.WriteBoolean("enabled", record.Enabled); writer.WriteNumber("parent", record.ParentIndex);
            writer.WriteStartObject("transform"); WriteVector(writer, "position", record.Transform.Position); writer.WriteNumber("rotation", record.Transform.Rotation); WriteVector(writer, "scale", record.Transform.Scale); WriteVector(writer, "pivot", record.Transform.Pivot); writer.WriteEndObject();
            writer.WriteStartArray("components");
            foreach (var component in record.Components) { writer.WriteStartObject(); writer.WriteString("type", component.TypeId.Value); writer.WriteNumber("version", component.Version); writer.WritePropertyName("data"); component.Data.WriteTo(writer); writer.WriteEndObject(); }
            writer.WriteEndArray(); writer.WriteEndObject();
        }
        writer.WriteEndArray(); writer.WriteEndObject();
    }

    public static Prefab2D Load(Stream source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var root = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException("Prefab document root must be an object.");
        if (!string.Equals(root["format"]?.GetValue<string>(), "Avalonia2D.Prefab", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported prefab format.");
        if (root["version"]?.GetValue<int>() != 1) throw new InvalidDataException("Unsupported prefab version.");
        if (root["nodes"] is not JsonArray array || array.Count == 0) throw new InvalidDataException("Prefab has no nodes.");
        var records = new NodeRecord[array.Count];
        for (var i = 0; i < array.Count; i++)
        {
            var node = array[i] as JsonObject ?? throw new InvalidDataException("Prefab node must be an object.");
            var t = node["transform"] as JsonObject ?? throw new InvalidDataException("Prefab node transform is missing.");
            var transform = new Transform2D(ReadRequiredVector(t, "position"), RequireFloat(t, "rotation"), ReadRequiredVector(t, "scale"), ReadRequiredVector(t, "pivot"));
            transform.Validate();
            var parent = node["parent"]?.GetValue<int>() ?? -1;
            if (i == 0 && parent != -1) throw new InvalidDataException("Prefab root must have parent index -1.");
            if (i > 0 && (parent < 0 || parent >= i)) throw new InvalidDataException("Prefab parents must precede their children.");
            var components = new List<SerializedComponent2D>();
            if (node["components"] is { } componentsNode)
            {
                if (componentsNode is not JsonArray componentArray) throw new InvalidDataException($"Prefab components for node {i} must be an array.");
                var componentTypes = new HashSet<ComponentTypeId2D>();
                for (var componentIndex = 0; componentIndex < componentArray.Count; componentIndex++)
                {
                    var componentNode = componentArray[componentIndex] as JsonObject ?? throw new InvalidDataException($"Prefab component entry {componentIndex} for node {i} must be an object.");
                    var type = new ComponentTypeId2D(componentNode["type"]?.GetValue<string>() ?? throw new InvalidDataException("Prefab component type is missing."));
                    var version = componentNode["version"]?.GetValue<int>() ?? throw new InvalidDataException($"Prefab component '{type}' has no version.");
                    if (version < 1) throw new InvalidDataException($"Prefab component '{type}' has invalid version {version}.");
                    if (!componentTypes.Add(type)) throw new InvalidDataException($"Prefab node {i} contains duplicate component type '{type}'.");
                    if (!componentNode.TryGetPropertyValue("data", out var dataNode)) throw new InvalidDataException($"Prefab component '{type}' has no data payload.");
                    using var document = JsonDocument.Parse(dataNode?.ToJsonString() ?? "null");
                    components.Add(new SerializedComponent2D(type, version, document.RootElement.Clone()));
                }
            }
            records[i] = new NodeRecord(node["name"]?.GetValue<string>(), transform, node["enabled"]?.GetValue<bool>() != false, parent, components.ToArray());
        }
        return new Prefab2D(records);
    }

    public NodeHandle2D Instantiate(Scene2D scene, ComponentWorld2D components, NodeHandle2D parent = default, Transform2D? rootOverride = null)
    {
        ArgumentNullException.ThrowIfNull(scene); ArgumentNullException.ThrowIfNull(components);
        if (!ReferenceEquals(scene.World, components.World)) throw new ArgumentException("ComponentWorld2D must be bound to the target Scene2D.", nameof(components));
        if (_nodes.Length == 0) throw new InvalidOperationException("Prefab is empty.");
        if (parent.IsValid && !scene.World.IsAlive(parent)) throw new ArgumentException("Prefab parent must be alive in the target scene.", nameof(parent));
        if (rootOverride is { } overrideTransform) overrideTransform.Validate();

        // Decode/validate every component before creating the first node so malformed prefab data cannot leave a partial subtree.
        for (var i = 0; i < _nodes.Length; i++)
        {
            _nodes[i].Transform.Validate();
            foreach (var component in _nodes[i].Components) components.ValidateSerialized(component);
        }

        var handles = new NodeHandle2D[_nodes.Length];
        for (var i = 0; i < _nodes.Length; i++)
        {
            ref readonly var record = ref _nodes[i];
            var resolvedParent = record.ParentIndex < 0 ? parent : handles[record.ParentIndex];
            var transform = i == 0 && rootOverride.HasValue ? rootOverride.Value : record.Transform;
            var node = scene.World.CreateNode(record.Name, resolvedParent, transform).Handle;
            if (!record.Enabled) scene.World.SetEnabled(node, false);
            foreach (var component in record.Components) components.Deserialize(node, component);
            handles[i] = node;
        }
        // Make an instantiated prefab visible to retained render/query snapshots immediately.
        scene.World.PublishSnapshot();
        return handles[0];
    }

    private static void WriteVector(Utf8JsonWriter writer, string name, Vector2 value) { writer.WriteStartArray(name); writer.WriteNumberValue(value.X); writer.WriteNumberValue(value.Y); writer.WriteEndArray(); }
    private static Vector2 ReadRequiredVector(JsonObject node, string name)
    {
        if (node[name] is not JsonArray value || value.Count != 2) throw new InvalidDataException($"Prefab vector '{name}' must contain exactly two numbers.");
        var x = value[0]?.GetValue<float>() ?? throw new InvalidDataException($"Prefab vector '{name}' X is missing.");
        var y = value[1]?.GetValue<float>() ?? throw new InvalidDataException($"Prefab vector '{name}' Y is missing.");
        if (!float.IsFinite(x) || !float.IsFinite(y)) throw new InvalidDataException($"Prefab vector '{name}' must be finite.");
        return new Vector2(x, y);
    }
    private static float RequireFloat(JsonObject node, string name)
    {
        var value = node[name]?.GetValue<float>() ?? throw new InvalidDataException($"Prefab number '{name}' is missing.");
        if (!float.IsFinite(value)) throw new InvalidDataException($"Prefab number '{name}' must be finite.");
        return value;
    }
    private static Vector2 ReadVector(JsonObject node, string name, Vector2 fallback = default)
    {
        if (node[name] is not JsonArray value || value.Count < 2) return fallback;
        return new Vector2(value[0]?.GetValue<float>() ?? fallback.X, value[1]?.GetValue<float>() ?? fallback.Y);
    }

    private readonly record struct NodeRecord(string? Name, Transform2D Transform, bool Enabled, int ParentIndex, SerializedComponent2D[] Components);
}
