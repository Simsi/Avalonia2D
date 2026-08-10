using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;

namespace Avalonia2D.Engine;

public interface IEngineSceneMigration2D
{
    int FromVersion { get; }
    int ToVersion { get; }
    JsonObject Migrate(JsonObject document);
}

public sealed class EngineSceneMigrationRegistry2D
{
    private readonly Dictionary<int, IEngineSceneMigration2D> _migrations = new();
    public void Register(IEngineSceneMigration2D migration)
    {
        ArgumentNullException.ThrowIfNull(migration);
        if (migration.ToVersion != migration.FromVersion + 1) throw new ArgumentException("Engine scene migrations must advance exactly one version.", nameof(migration));
        if (!_migrations.TryAdd(migration.FromVersion, migration))
            throw new InvalidOperationException($"An EngineScene migration from version {migration.FromVersion} is already registered.");
    }
    internal JsonObject Upgrade(JsonObject document, int currentVersion)
    {
        var version = document["version"]?.GetValue<int>() ?? throw new InvalidDataException("Engine scene has no version.");
        if (version > currentVersion) throw new InvalidDataException($"Engine scene version {version} is newer than supported version {currentVersion}.");
        while (version < currentVersion)
        {
            if (!_migrations.TryGetValue(version, out var migration)) throw new InvalidDataException($"No EngineScene migration is registered from version {version}.");
            document = migration.Migrate(document) ?? throw new InvalidDataException($"EngineScene migration {version}->{version + 1} returned null.");
            version = migration.ToVersion; document["version"] = version;
        }
        return document;
    }
}

/// <summary>Serializes the complete high-level engine scene without persisting device-local handles.</summary>
public sealed class EngineSceneSerializer2D
{
    public const int CurrentVersion = 3;
    private readonly Engine2D _engine;
    private readonly SortedDictionary<string, IEngineSceneExtensionCodec2D> _extensionCodecs = new(StringComparer.Ordinal);

    internal EngineSceneSerializer2D(Engine2D engine)
    {
        _engine = engine;
        Migrations = new EngineSceneMigrationRegistry2D();
        Migrations.Register(new EngineSceneV2ToV3Migration2D());
    }

    public EngineSceneMigrationRegistry2D Migrations { get; }

    internal void RegisterExtensionCodec(IEngineSceneExtensionCodec2D codec)
    {
        ArgumentNullException.ThrowIfNull(codec);
        if (string.IsNullOrWhiteSpace(codec.Key)) throw new InvalidOperationException("Engine scene extension key cannot be empty.");
        if (codec.CurrentVersion < 1) throw new InvalidOperationException($"Engine scene extension '{codec.Key}' has invalid version {codec.CurrentVersion}.");
        if (!_extensionCodecs.TryAdd(codec.Key, codec)) throw new InvalidOperationException($"Engine scene extension '{codec.Key}' is already registered.");
    }

    public void Save(Stream destination, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        _engine.EnsureSimulationOwner();
        var root = BuildDocument();
        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = indented });
        root.WriteTo(writer);
    }

    private JsonObject BuildDocument(HashSet<NodeHandle2D>? builtInFilter = null)
    {
        using var low = new MemoryStream();
        _engine.Advanced.Serializer.Save(_engine.Advanced.Scene, _engine.Advanced.Components, low, _engine.Advanced.AssetReferences, false);
        low.Position = 0;
        var root = JsonNode.Parse(low) as JsonObject ?? throw new InvalidDataException("Invalid low-level scene document.");
        root["format"] = "Avalonia2D.EngineScene"; root["version"] = CurrentVersion;
        var legacyIds = LegacyStableIds();
        if (root["nodes"] is not JsonArray nodes) throw new InvalidDataException("Scene nodes are missing.");
        var byId = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var item in nodes) if (item is JsonObject o && o["id"]?.GetValue<string>() is { } id) byId[id] = o;
        foreach (var pair in legacyIds)
        {
            if (pair.Key == _engine.Advanced.World.Root) continue;
            // Prefab capture must not allocate persistent Guid identities for unrelated runtime-only entities.
            if (builtInFilter is not null && !builtInFilter.Contains(pair.Key)) continue;
            if (!byId.TryGetValue(pair.Value, out var node)) throw new InvalidDataException("High-level/low-level node identities diverged.");
            node["id"] = StableId(pair.Key);
            var parent = _engine.Advanced.World.GetParent(pair.Key);
            node["parent"] = parent == _engine.Advanced.World.Root || (builtInFilter is not null && !builtInFilter.Contains(parent)) ? "root" : StableId(parent);
            var builtIns = WriteBuiltIns(pair.Key);
            if (builtIns.Count > 0) node["builtIns"] = builtIns;
        }
        WriteExtensions(root, includePrefabExtensions: builtInFilter is not null);
        return root;
    }

    public SceneLoadResult2D Load(Stream source, SceneLoadMode2D mode = SceneLoadMode2D.ReplaceChildren)
    {
        ArgumentNullException.ThrowIfNull(source); _engine.EnsureSimulationOwner();
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        var root = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException("Scene root must be an object.");
        var format = root["format"]?.GetValue<string>();
        if (string.Equals(format, "Avalonia2D.Scene", StringComparison.Ordinal)) { using var legacy = ToStream(root); return _engine.LoadLegacyScene(legacy, mode); }
        if (!string.Equals(format, "Avalonia2D.EngineScene", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported scene format.");
        root = Migrations.Upgrade(root, CurrentVersion);
        var assets = ReadAssets(root);
        _engine.AssetBindings.ValidateSerializedReferences(assets);
        ValidateStableNodeIds(root);
        var prepared = Prepare(root, assets); // preflight external assets and every built-in before destructive load
        var preparedExtensions = PrepareExtensions(root, prefab: false);
        var baseRoot = (JsonObject)root.DeepClone(); baseRoot["format"] = "Avalonia2D.Scene"; baseRoot["version"] = SceneSerializer2D.CurrentVersion; baseRoot.Remove("extensions");
        if (baseRoot["nodes"] is JsonArray baseNodes) foreach (var item in baseNodes) if (item is JsonObject o) o.Remove("builtIns");
        using var low = ToStream(baseRoot); var result = _engine.LoadLegacyScene(low, mode);
        _engine.AssetBindings.RestoreReferences();
        _engine.AdoptStableEntityIds(result.NodesByStableId, preserveSerializedIds: mode == SceneLoadMode2D.ReplaceChildren);
        foreach (var item in prepared)
        {
            if (!result.NodesByStableId.TryGetValue(item.StableId, out var node)) throw new InvalidDataException($"Stable node '{item.StableId}' was not loaded.");
            Apply(item, _engine.ResolveEntity(node));
        }
        ApplyExtensions(preparedExtensions);
        _engine.PublishBuiltInStateAfterLoad();
        return result with { LoadedComponentCount = result.LoadedComponentCount + prepared.Sum(static x => x.Count) };
    }

    internal byte[] CapturePrefab(NodeHandle2D rootNode)
    {
        _engine.EnsureSimulationOwner();
        if (!rootNode.IsValid || !_engine.Advanced.World.IsAlive(rootNode) || rootNode == _engine.Advanced.World.Root) throw new ArgumentException("Prefab root must be a live non-root entity.", nameof(rootNode));
        if (!_engine.Advanced.World.PublishSnapshot()) throw new InvalidOperationException("Cannot capture prefab while all immutable World2D snapshot buffers are leased.");
        var included = new HashSet<NodeHandle2D> { rootNode };
        using (var lease = _engine.Advanced.Scene.AcquireSnapshot())
        {
            var changed = true;
            while (changed)
            {
                changed = false;
                foreach (ref readonly var node in lease.World.Span)
                    if (!included.Contains(node.Handle) && included.Contains(node.Parent)) changed |= included.Add(node.Handle);
            }
        }
        var root = BuildDocument(included);
        var rootId = StableId(rootNode);
        if (root["nodes"] is not JsonArray nodes) throw new InvalidDataException();
        var keep = included.Select(StableId).ToHashSet(StringComparer.Ordinal);
        var selected = new JsonArray();
        foreach (var item in nodes) if (item is JsonObject o && o["id"]?.GetValue<string>() is { } id && keep.Contains(id)) { var clone=(JsonObject)o.DeepClone(); if(id==rootId) clone["parent"]="root"; selected.Add(clone); }
        root["format"]="Avalonia2D.EnginePrefab"; root["prefabRoot"]=rootId; root["nodes"]=selected;
        using var output=new MemoryStream(); using(var writer=new Utf8JsonWriter(output)) root.WriteTo(writer); return output.ToArray();
    }

    internal IReadOnlyDictionary<string, NodeHandle2D> InstantiatePrefab(ReadOnlySpan<byte> bytes, Entity2D parent)
    {
        _engine.EnsureSimulationOwner();
        var parentNode = parent.IsValid ? _engine.RequireSameEngine(parent) : default;
        var root=JsonNode.Parse(bytes.ToArray()) as JsonObject ?? throw new InvalidDataException("Prefab is invalid.");
        if(!string.Equals(root["format"]?.GetValue<string>(),"Avalonia2D.EnginePrefab",StringComparison.Ordinal)) throw new InvalidDataException("Unsupported prefab format.");
        var rootId=Str(root,"prefabRoot"); root["format"]="Avalonia2D.EngineScene";
        root = Migrations.Upgrade(root, CurrentVersion);
        ValidateStableNodeIds(root, rootId);
        var assets=ReadAssets(root); var prepared=Prepare(root,assets); var preparedExtensions=PrepareExtensions(root,prefab:true);
        var baseRoot=(JsonObject)root.DeepClone(); baseRoot["format"]="Avalonia2D.Scene"; baseRoot["version"]=SceneSerializer2D.CurrentVersion; baseRoot.Remove("prefabRoot"); baseRoot.Remove("extensions");
        // EngineAssetBindings2D owns runtime asset identity. Do not merge the prefab's authoring-time
        // asset table into the destination SceneAssetReferenceTable2D: Prepare() has already validated
        // every built-in resource actually consumed by this prefab, and unrelated source aliases must
        // not conflict with the target scene merely because they were present in capture metadata.
        baseRoot["assets"] = new JsonArray();
        if(baseRoot["nodes"] is JsonArray nodes) foreach(var item in nodes) if(item is JsonObject o){o.Remove("builtIns");if(o["id"]?.GetValue<string>()==rootId)o["parent"]="root";}
        using var low=ToStream(baseRoot); var result=_engine.LoadLegacyScene(low,SceneLoadMode2D.Append);
        _engine.AssetBindings.RestoreReferences();
        _engine.AdoptStableEntityIds(result.NodesByStableId, preserveSerializedIds: false);
        if(!result.NodesByStableId.TryGetValue(rootId,out var rootNode)) throw new InvalidDataException("Prefab root was not instantiated.");
        if(parentNode.IsValid) _engine.Advanced.World.SetParent(rootNode,parentNode);
        foreach (var item in prepared)
        {
            if (!result.NodesByStableId.TryGetValue(item.StableId, out var node))
                throw new InvalidDataException($"Prefab node '{item.StableId}' was not instantiated.");
            Apply(item, _engine.ResolveEntity(node));
        }
        ApplyExtensions(preparedExtensions);
        _engine.PublishBuiltInStateAfterLoad(); return result.NodesByStableId;
    }

    private Dictionary<NodeHandle2D,string> LegacyStableIds()
    {
        if(!_engine.Advanced.World.PublishSnapshot()) throw new InvalidOperationException("World snapshot buffers are leased.");
        using var lease=_engine.Advanced.Scene.AcquireSnapshot(); var ordered=lease.World.Span.ToArray();
        Array.Sort(ordered,static(a,b)=>a.Depth!=b.Depth?a.Depth.CompareTo(b.Depth):a.Handle.Index.CompareTo(b.Handle.Index));
        var result=new Dictionary<NodeHandle2D,string>(ordered.Length){[_engine.Advanced.World.Root]="root"}; var n=0;
        foreach(var node in ordered) if(node.Handle!=_engine.Advanced.World.Root) result[node.Handle]=$"n{++n:D8}"; return result;
    }

    private string StableId(NodeHandle2D node) => _engine.GetStableEntityId(node).ToString();

    private JsonObject WriteBuiltIns(NodeHandle2D node)
    {
        var r=new JsonObject(); var b=_engine.BuiltIns;
        if(b.HasSprite(node))r["sprite"]=WriteSprite(_engine.Advanced.Sprites.GetDescriptor(b.GetSprite(node)));
        if(b.HasText(node))r["text"]=WriteText(_engine.Advanced.Text.Get(b.GetText(node)));
        if(b.HasShape(node))r["shape"]=WriteShape(_engine.Advanced.Shapes.Get(b.GetShape(node)));
        if(b.HasVector(node))r["vector"]=WriteVector(_engine.Advanced.Vectors.Get(b.GetVector(node)));
        if(b.HasTilemap(node))r["tilemap"]=WriteTilemap(b.GetTilemap(node));
        if(b.HasCamera(node))r["camera"]=WriteCamera(b.GetCamera(node));
        if(b.HasAnimation(node))r["animation"]=WriteAnimation(b.GetAnimation(node)); return r;
    }

    private JsonObject WriteSprite(SpriteDescriptor2D d)=>new(){["position"]=J(d.Position),["size"]=J(d.Size),["rotation"]=d.Rotation,["pivot"]=J(d.Pivot),["uv"]=new JsonArray(d.UvRect.U0,d.UvRect.V0,d.UvRect.U1,d.UvRect.V1),["tint"]=J(d.Tint),["opacity"]=d.Opacity,["layer"]=d.Layer,["order"]=d.OrderInLayer,["texture"]=d.Texture.IsValid?_engine.AssetBindings.RequireAlias(d.Texture):null,["textureLayer"]=d.TextureLayer,["sampling"]=(int)d.Sampling,["flags"]=(uint)d.Flags,["blend"]=(int)d.BlendMode,["shader"]=(int)d.ShaderVariant,["alphaCutoff"]=d.AlphaCutoff,["batchGroup"]=d.BatchGroup,["batchMode"]=(int)d.BatchMode};
    private JsonObject WriteText(TextBlockDescriptor2D d){var spans=new JsonArray();foreach(var s in d.Spans)spans.Add(new JsonObject{["text"]=s.Text,["font"]=_engine.AssetBindings.RequireAlias(s.Font),["color"]=J(s.Color),["sizeScale"]=s.SizeScale});return new JsonObject{["spans"]=spans,["position"]=J(d.Position),["fontSize"]=d.FontSize,["maximumWidth"]=float.IsPositiveInfinity(d.MaximumWidth)?null:d.MaximumWidth,["lineHeightScale"]=d.LineHeightScale,["alignment"]=(int)d.Alignment,["wrap"]=(int)d.WrapMode,["direction"]=(int)d.Direction,["nfc"]=d.ShapingOptions.NormalizeNfc,["kern"]=d.ShapingOptions.EnableKerning,["liga"]=d.ShapingOptions.EnableLigatures,["context"]=d.ShapingOptions.EnableContextualForms,["language"]=d.Language,["requiredShaping"]=(uint)d.RequiredShapingCapabilities,["outlineColor"]=J(d.Effect.OutlineColor),["outlineWidth"]=d.Effect.OutlineWidthPixels,["shadowColor"]=J(d.Effect.ShadowColor),["shadowOffset"]=J(d.Effect.ShadowOffsetPixels),["shadowSoftness"]=d.Effect.ShadowSoftnessPixels,["layer"]=d.Layer,["order"]=d.OrderInLayer,["visible"]=d.Visible};}
    private static JsonObject WriteShape(ShapeDescriptor2D d)=>new(){["kind"]=(int)d.Kind,["position"]=J(d.Position),["size"]=J(d.Size),["rotation"]=d.Rotation,["pivot"]=J(d.Pivot),["cornerRadius"]=d.CornerRadius,["strokeWidth"]=d.StrokeWidth,["edgeSoftness"]=d.EdgeSoftnessPixels,["fill"]=J(d.Fill),["stroke"]=J(d.Stroke),["layer"]=d.Layer,["order"]=d.OrderInLayer,["visible"]=d.Visible};
    private static JsonObject WriteVector(VectorMeshDescriptor2D d){var tri=new JsonArray();foreach(var trianglePoint in d.Mesh.Triangles){tri.Add(trianglePoint.X);tri.Add(trianglePoint.Y);}JsonArray? cov=null;if(d.Mesh.Coverage is{} c){cov=new JsonArray();foreach(var x in c)cov.Add(x);}JsonObject? paint=null;if(d.Paint is{} vectorPaint)paint=new JsonObject{["kind"]=(int)vectorPaint.Kind,["color0"]=J(vectorPaint.Color0),["color1"]=J(vectorPaint.Color1),["point0"]=J(vectorPaint.Point0),["point1"]=J(vectorPaint.Point1),["radius"]=vectorPaint.Radius};return new JsonObject{["triangles"]=tri,["coverage"]=cov,["transform"]=J(d.Transform),["color"]=J(d.Color),["paint"]=paint,["layer"]=d.Layer,["order"]=d.OrderInLayer,["visible"]=d.Visible};}
    private JsonObject WriteTilemap(Tilemap2D m){var layers=new JsonArray();foreach(var l in m.CaptureLayers())layers.Add(new JsonObject{["id"]=l.Id,["name"]=l.Name,["order"]=l.Order,["mode"]=(int)l.Mode,["visible"]=l.Visible});var chunks=new JsonArray();foreach(var c in m.CaptureChunks().OrderBy(static x=>x.LayerId).ThenBy(static x=>x.Coordinate.Y).ThenBy(static x=>x.Coordinate.X)){var d=m.CaptureChunk(c.LayerId,c.Coordinate);var cells=new JsonArray();foreach(var x in d.Cells){cells.Add(x.TileId);cells.Add((int)x.Transform);}chunks.Add(new JsonObject{["layerId"]=c.LayerId,["x"]=c.Coordinate.X,["y"]=c.Coordinate.Y,["cells"]=cells});}var projection=m.Options.ProjectionParameters;return new JsonObject{["tileSet"]=_engine.AssetBindings.RequireAlias(m.TileSet),["chunkSize"]=m.Options.ChunkSize,["tileSize"]=J(m.Options.TileSize),["projection"]=(int)m.Options.Projection,["staggerAxis"]=(int)projection.StaggerAxis,["staggerIndex"]=(int)projection.StaggerIndex,["hexSideLength"]=projection.HexSideLength,["origin"]=new JsonArray(m.RenderOrigin.X,m.RenderOrigin.Y),["renderLayer"]=m.RenderLayer,["layers"]=layers,["chunks"]=chunks};}
    private JsonObject WriteCamera(Camera2D c){var s=c.CaptureSnapshot();return new JsonObject{["position"]=J(s.Position),["rotation"]=s.Rotation,["zoom"]=s.Zoom,["virtualResolution"]=J(s.VirtualResolution),["scaling"]=(int)s.ScalingMode,["origin"]=(int)s.Origin,["pixelSnap"]=s.PixelSnapping,["primary"]=ReferenceEquals(c,_engine.Advanced.Scene.Camera)};}
    private static JsonObject WriteAnimation(VisualAnimationPlayer2D p){var clip=p.Clip??throw new InvalidOperationException("Animation has no clip.");var tracks=new JsonArray();foreach(ref readonly var t in clip.Tracks){var keys=new JsonArray();foreach(ref readonly var k in t.Keyframes)keys.Add(new JsonObject{["time"]=k.Time,["kind"]=(int)k.Value.Kind,["data"]=J(k.Value.Data),["interpolation"]=(int)k.Interpolation});tracks.Add(new JsonObject{["property"]=(int)t.Property,["keys"]=keys});}var ev=new JsonArray();foreach(ref readonly var e in clip.Events)ev.Add(new JsonObject{["time"]=e.Time,["name"]=e.Name});return new JsonObject{["name"]=clip.Name,["duration"]=clip.Duration,["loop"]=clip.Loop,["tracks"]=tracks,["events"]=ev,["time"]=p.Time,["speed"]=p.Speed,["playing"]=p.IsPlaying};}

    private static void ValidateStableNodeIds(JsonObject root, string? requiredPrefabRoot = null)
    {
        if (root["nodes"] is not JsonArray nodes) throw new InvalidDataException("Nodes are missing.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var requiredFound = requiredPrefabRoot is null;
        foreach (var item in nodes)
        {
            var node = item as JsonObject ?? throw new InvalidDataException("Node must be an object.");
            var id = Str(node, "id");
            try { _ = StableEntityId2D.Parse(id); }
            catch (Exception exception) when (exception is ArgumentException or FormatException)
            {
                throw new InvalidDataException($"Engine scene node id '{id}' is not a valid stable entity id.", exception);
            }
            if (!ids.Add(id)) throw new InvalidDataException($"Duplicate engine stable node id '{id}'.");
            if (string.Equals(id, requiredPrefabRoot, StringComparison.Ordinal)) requiredFound = true;
        }
        if (!requiredFound) throw new InvalidDataException($"Prefab root '{requiredPrefabRoot}' does not reference a serialized prefab node.");
    }

    private List<Prepared> Prepare(JsonObject root,Dictionary<string,StableAssetReference2D> assets)
    {
        if(root["nodes"] is not JsonArray nodes)throw new InvalidDataException("Nodes are missing.");var list=new List<Prepared>();
        foreach(var item in nodes){var node=item as JsonObject??throw new InvalidDataException("Node must be an object.");if(node["builtIns"] is not JsonObject b)continue;var p=new Prepared(Str(node,"id"));if(b["sprite"] is JsonObject x)p.Sprite=ReadSprite(x,assets);if(b["text"] is JsonObject t)p.Text=ReadText(t,assets);if(b["shape"] is JsonObject s)p.Shape=ReadShape(s);if(b["vector"] is JsonObject v)p.Vector=ReadVector(v);if(b["tilemap"] is JsonObject m)p.Tilemap=ReadTilemap(m,assets);if(b["camera"] is JsonObject c){p.Camera=ReadCamera(c);p.Primary=B(c,"primary");}if(b["animation"] is JsonObject a)p.Animation=ReadAnimation(a);if(p.Animation is not null&&p.Sprite is null)throw new InvalidDataException($"Animation on {p.StableId} requires a sprite.");list.Add(p);}return list;
    }
    private SpriteDescriptor2D ReadSprite(JsonObject o,Dictionary<string,StableAssetReference2D>a){var alias=o["texture"]?.GetValue<string>();var tex=string.IsNullOrEmpty(alias)?SpriteTextureHandle2D.Invalid:_engine.AssetBindings.RequireTexture(alias,Asset(a,alias));var uv=A(o,"uv",4);var d=new SpriteDescriptor2D(V(o,"position"),V(o,"size"),F(o,"rotation"),V(o,"pivot"),new SpriteUvRect2D(uv[0],uv[1],uv[2],uv[3]),C(o,"tint"),F(o,"opacity"),I(o,"layer"),I(o,"order"),tex,o["textureLayer"]?.GetValue<int>()??0,(SpriteSampling2D)I(o,"sampling"),(SpriteFlags2D)U(o,"flags"),default,(SpriteBlendMode2D)I(o,"blend"),(SpriteShaderVariant2D)I(o,"shader"),F(o,"alphaCutoff"),I(o,"batchGroup"),(SpriteBatchMode2D)I(o,"batchMode"));d.Validate();return d;}
    private TextBlockDescriptor2D ReadText(JsonObject o,Dictionary<string,StableAssetReference2D>a){if(o["spans"] is not JsonArray arr||arr.Count==0)throw new InvalidDataException("Text spans missing.");var spans=new TextSpan2D[arr.Count];for(var i=0;i<arr.Count;i++){var s=arr[i] as JsonObject??throw new InvalidDataException();var alias=Str(s,"font");spans[i]=new TextSpan2D(Str(s,"text"),_engine.AssetBindings.RequireFont(alias,Asset(a,alias)),C(s,"color"),F(s,"sizeScale"));}var d=new TextBlockDescriptor2D{Spans=spans,Position=V(o,"position"),FontSize=F(o,"fontSize"),MaximumWidth=o["maximumWidth"] is null?float.PositiveInfinity:F(o,"maximumWidth"),LineHeightScale=F(o,"lineHeightScale"),Alignment=(TextAlignment2D)I(o,"alignment"),WrapMode=(TextWrapMode2D)I(o,"wrap"),Direction=(TextDirection2D)I(o,"direction"),ShapingOptions=new TextShapingOptions2D{NormalizeNfc=B(o,"nfc"),EnableKerning=B(o,"kern"),EnableLigatures=B(o,"liga"),EnableContextualForms=B(o,"context")},Language=o["language"]?.GetValue<string>()??string.Empty,RequiredShapingCapabilities=(TextShapingCapability2D)(o["requiredShaping"]?.GetValue<uint>()??0u),Effect=new TextEffect2D(o["outlineColor"] is null?ColorRgba2D.Transparent:C(o,"outlineColor"),o["outlineWidth"]?.GetValue<float>()??0f,o["shadowColor"] is null?ColorRgba2D.Transparent:C(o,"shadowColor"),o["shadowOffset"] is null?Vector2.Zero:V(o,"shadowOffset"),o["shadowSoftness"]?.GetValue<float>()??0f),Layer=I(o,"layer"),OrderInLayer=I(o,"order"),Visible=B(o,"visible")};d.Validate();return d;}
    private static ShapeDescriptor2D ReadShape(JsonObject o){var d=new ShapeDescriptor2D{Kind=(ShapeKind2D)I(o,"kind"),Position=V(o,"position"),Size=V(o,"size"),Rotation=F(o,"rotation"),Pivot=V(o,"pivot"),CornerRadius=F(o,"cornerRadius"),StrokeWidth=F(o,"strokeWidth"),EdgeSoftnessPixels=F(o,"edgeSoftness"),Fill=C(o,"fill"),Stroke=C(o,"stroke"),Layer=I(o,"layer"),OrderInLayer=I(o,"order"),Visible=B(o,"visible")};d.Validate();return d;}
    private static VectorMeshDescriptor2D ReadVector(JsonObject o){var raw=A(o,"triangles",-1);if((raw.Length&1)!=0)throw new InvalidDataException();var pts=new Vector2[raw.Length/2];for(var i=0;i<pts.Length;i++)pts[i]=new Vector2(raw[i*2],raw[i*2+1]);float[]?cov=o["coverage"] is JsonArray?A(o,"coverage",pts.Length):null;VectorPaint2D?paint=null;if(o["paint"] is JsonObject p)paint=new VectorPaint2D((VectorPaintKind2D)I(p,"kind"),C(p,"color0"),C(p,"color1"),V(p,"point0"),V(p,"point1"),F(p,"radius"));var d=new VectorMeshDescriptor2D{Mesh=new VectorPathMesh2D(pts,cov),Transform=Mat(o,"transform"),Color=C(o,"color"),Paint=paint,Layer=I(o,"layer"),OrderInLayer=I(o,"order"),Visible=B(o,"visible")};d.Validate();return d;}
    private Tilemap2D ReadTilemap(JsonObject o,Dictionary<string,StableAssetReference2D>a){var alias=Str(o,"tileSet");var projection=(TilemapProjectionKind2D)I(o,"projection");var parameters=ReadTilemapProjectionParameters(o,projection);var map=new Tilemap2D(_engine.AssetBindings.RequireTileSet(alias,Asset(a,alias)),new TilemapOptions2D{ChunkSize=I(o,"chunkSize"),TileSize=V(o,"tileSize"),Projection=projection,ProjectionParameters=parameters});map.SetRenderLayer(I(o,"renderLayer"));if(o["origin"] is not JsonArray origin||origin.Count!=2)throw new InvalidDataException();map.RebaseRenderOrigin(new TileCoordinate2D(origin[0]!.GetValue<long>(),origin[1]!.GetValue<long>()));var remap=new Dictionary<int,int>();if(o["layers"] is not JsonArray layers)throw new InvalidDataException();foreach(var item in layers){var l=item as JsonObject??throw new InvalidDataException();var id=map.AddLayer(Str(l,"name"),I(l,"order"),(TileChunkMode2D)I(l,"mode"));map.SetLayerVisibility(id,B(l,"visible"));remap.Add(I(l,"id"),id);}if(o["chunks"] is JsonArray chunks)foreach(var item in chunks){var c=item as JsonObject??throw new InvalidDataException();if(!remap.TryGetValue(I(c,"layerId"),out var layer))throw new InvalidDataException();if(c["cells"] is not JsonArray cells||(cells.Count&1)!=0)throw new InvalidDataException();var data=new TileCell2D[cells.Count/2];for(var i=0;i<data.Length;i++)data[i]=new TileCell2D(cells[i*2]!.GetValue<int>(),(TileTransformFlags2D)cells[i*2+1]!.GetValue<int>());map.SetChunk(layer,new TileChunkCoordinate2D(c["x"]!.GetValue<long>(),c["y"]!.GetValue<long>()),data);}map.PublishChanges();return map;}
    private static Camera2D ReadCamera(JsonObject o)=>new(){Position=V(o,"position"),Rotation=F(o,"rotation"),Zoom=F(o,"zoom"),VirtualResolution=V(o,"virtualResolution"),ScalingMode=(CameraScalingMode2D)I(o,"scaling"),Origin=(CameraOrigin2D)I(o,"origin"),PixelSnapping=B(o,"pixelSnap")};
    private static PreparedAnimation ReadAnimation(JsonObject o){if(o["tracks"] is not JsonArray ta||ta.Count==0)throw new InvalidDataException();var tracks=new AnimationTrack2D[ta.Count];for(var i=0;i<tracks.Length;i++){var t=ta[i] as JsonObject??throw new InvalidDataException();if(t["keys"] is not JsonArray ka||ka.Count==0)throw new InvalidDataException();var keys=new AnimationKeyframe2D[ka.Count];for(var k=0;k<keys.Length;k++){var q=ka[k] as JsonObject??throw new InvalidDataException();var d=A(q,"data",4);keys[k]=new AnimationKeyframe2D(F(q,"time"),new AnimationValue2D((AnimationValueKind2D)I(q,"kind"),new Vector4(d[0],d[1],d[2],d[3])),(AnimationInterpolation2D)I(q,"interpolation"));}tracks[i]=new AnimationTrack2D((AnimationProperty2D)I(t,"property"),keys);}var events=new List<AnimationEvent2D>();if(o["events"] is JsonArray ea)foreach(var item in ea){var e=item as JsonObject??throw new InvalidDataException();events.Add(new AnimationEvent2D(F(e,"time"),Str(e,"name")));}var clip=new AnimationClip2D(Str(o,"name"),F(o,"duration"),tracks,B(o,"loop"),events);var speed=F(o,"speed");var time=F(o,"time");if(speed<0||speed>128||time<0||time>clip.Duration)throw new InvalidDataException("Animation state is invalid.");return new PreparedAnimation(clip,time,speed,B(o,"playing"));}
    private void Apply(Prepared p,Entity2D e){if(p.Sprite is{}s)e.AddSprite(s);if(p.Text is{}t)e.AddText(t);if(p.Shape is{}sh)e.AddShape(sh);if(p.Vector is{}v)e.AddVector(v);if(p.Tilemap is{}m)e.AddTilemap(m);if(p.Camera is{}c)e.AddCamera(c,p.Primary);if(p.Animation is{}a){var x=e.AddAnimation(a.Clip,false);x.Speed=a.Speed;x.Play(a.Clip,a.Time);if(!a.Playing)x.Stop();}}

    private void WriteExtensions(JsonObject root, bool includePrefabExtensions)
    {
        if (_extensionCodecs.Count == 0) { root["extensions"] = new JsonObject(); return; }
        var extensions = new JsonObject();
        foreach (var pair in _extensionCodecs)
        {
            var codec = pair.Value;
            if (includePrefabExtensions && !codec.IncludeInPrefabs) continue;
            var data = codec.Write(_engine);
            extensions[pair.Key] = new JsonObject
            {
                ["version"] = codec.CurrentVersion,
                ["data"] = data?.DeepClone()
            };
        }
        root["extensions"] = extensions;
    }

    private PreparedExtension[] PrepareExtensions(JsonObject root, bool prefab)
    {
        if (root["extensions"] is not JsonObject serialized || serialized.Count == 0) return Array.Empty<PreparedExtension>();
        var prepared = new List<PreparedExtension>(serialized.Count);
        foreach (var pair in serialized)
        {
            if (!_extensionCodecs.TryGetValue(pair.Key, out var codec))
                throw new InvalidDataException($"No EngineScene extension codec is registered for '{pair.Key}'.");
            if (prefab && !codec.IncludeInPrefabs)
                throw new InvalidDataException($"Scene extension '{pair.Key}' is not permitted in prefabs.");
            var entry = pair.Value as JsonObject ?? throw new InvalidDataException($"Scene extension '{pair.Key}' must be an object.");
            var version = entry["version"]?.GetValue<int>() ?? throw new InvalidDataException($"Scene extension '{pair.Key}' has no version.");
            if (version < 1 || version > codec.CurrentVersion)
                throw new InvalidDataException($"Scene extension '{pair.Key}' version {version} is unsupported; current version is {codec.CurrentVersion}.");
            object? state;
            try { state = codec.Read(entry["data"]?.DeepClone(), version); }
            catch (Exception exception) when (exception is not InvalidDataException)
            { throw new InvalidDataException($"Scene extension '{pair.Key}' failed preflight validation.", exception); }
            prepared.Add(new PreparedExtension(codec, state));
        }
        return prepared.ToArray();
    }

    private void ApplyExtensions(ReadOnlySpan<PreparedExtension> prepared)
    {
        for (var index = 0; index < prepared.Length; index++)
            prepared[index].Codec.Apply(_engine, prepared[index].State);
    }

    private readonly record struct PreparedExtension(IEngineSceneExtensionCodec2D Codec, object? State);

    private sealed class EngineSceneV2ToV3Migration2D : IEngineSceneMigration2D
    {
        public int FromVersion => 2;
        public int ToVersion => 3;
        public JsonObject Migrate(JsonObject document)
        {
            ArgumentNullException.ThrowIfNull(document);
            if (!document.ContainsKey("extensions")) document["extensions"] = new JsonObject();
            return document;
        }
    }

    private static Dictionary<string,StableAssetReference2D> ReadAssets(JsonObject root){var d=new Dictionary<string,StableAssetReference2D>(StringComparer.Ordinal);if(root["assets"] is not JsonArray a)return d;foreach(var item in a){var o=item as JsonObject??throw new InvalidDataException("Asset entry must be an object.");var id=o["contentId"]?.GetValue<string>();AssetContentId2D? cid=id is null?null:ParseId(id);var alias=Str(o,"alias");if(!d.TryAdd(alias,new StableAssetReference2D(Str(o,"type"),new ResourceKey2D(Str(o,"key")),cid)))throw new InvalidDataException($"Duplicate stable asset alias '{alias}'.");}return d;}
    private static StableAssetReference2D Asset(Dictionary<string,StableAssetReference2D>d,string alias)=>d.TryGetValue(alias,out var x)?x:throw new InvalidDataException($"Undeclared stable asset alias '{alias}'.");
    private static AssetContentId2D ParseId(string s){if(s.Length!=32||!ulong.TryParse(s[..16],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var high)||!ulong.TryParse(s[16..],NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var low))throw new InvalidDataException("Asset content id must contain exactly 32 hex digits.");return new AssetContentId2D(high,low);}
    private static MemoryStream ToStream(JsonObject o){var s=new MemoryStream();using(var w=new Utf8JsonWriter(s))o.WriteTo(w);s.Position=0;return s;}

    private static TilemapProjectionParameters2D ReadTilemapProjectionParameters(JsonObject o, TilemapProjectionKind2D projection)
    {
        if (projection is TilemapProjectionKind2D.Orthogonal or TilemapProjectionKind2D.IsometricDiamond)
            return TilemapProjectionParameters2D.Default;
        var axis = o["staggerAxis"] is JsonNode axisNode ? (TilemapStaggerAxis2D)axisNode.GetValue<int>() : TilemapProjectionParameters2D.Default.StaggerAxis;
        var index = o["staggerIndex"] is JsonNode indexNode ? (TilemapStaggerIndex2D)indexNode.GetValue<int>() : TilemapProjectionParameters2D.Default.StaggerIndex;
        if (projection == TilemapProjectionKind2D.Hexagonal && o["hexSideLength"] is null)
            throw new InvalidDataException("Hexagonal tilemap data is missing required 'hexSideLength' projection metadata.");
        var side = o["hexSideLength"] is JsonNode sideNode ? sideNode.GetValue<float>() : 0f;
        return new TilemapProjectionParameters2D(axis, index, side);
    }

    private static string Str(JsonObject o,string n)=>o[n]?.GetValue<string>() is{Length:>0}x?x:throw new InvalidDataException($"'{n}' is required.");private static int I(JsonObject o,string n)=>o[n]?.GetValue<int>()??throw new InvalidDataException($"'{n}' is required.");private static uint U(JsonObject o,string n)=>o[n]?.GetValue<uint>()??throw new InvalidDataException($"'{n}' is required.");private static float F(JsonObject o,string n){var value=o[n]?.GetValue<float>()??throw new InvalidDataException($"'{n}' is required.");if(!float.IsFinite(value))throw new InvalidDataException($"'{n}' must be finite.");return value;}private static bool B(JsonObject o,string n)=>o[n]?.GetValue<bool>()??throw new InvalidDataException($"'{n}' is required.");
    private static float[] A(JsonObject o,string n,int len){if(o[n] is not JsonArray a||(len>=0&&a.Count!=len))throw new InvalidDataException($"'{n}' is invalid.");var r=new float[a.Count];for(var i=0;i<r.Length;i++){r[i]=a[i]!.GetValue<float>();if(!float.IsFinite(r[i]))throw new InvalidDataException($"'{n}' must contain finite values.");}return r;}private static Vector2 V(JsonObject o,string n){var a=A(o,n,2);return new Vector2(a[0],a[1]);}private static ColorRgba2D C(JsonObject o,string n){var a=A(o,n,4);return new ColorRgba2D(a[0],a[1],a[2],a[3]);}private static Matrix3x2 Mat(JsonObject o,string n){var a=A(o,n,6);return new Matrix3x2(a[0],a[1],a[2],a[3],a[4],a[5]);}
    private static JsonArray J(Vector2 v)=>new(v.X,v.Y);private static JsonArray J(Vector4 v)=>new(v.X,v.Y,v.Z,v.W);private static JsonArray J(ColorRgba2D c)=>new(c.R,c.G,c.B,c.A);private static JsonArray J(Matrix3x2 m)=>new(m.M11,m.M12,m.M21,m.M22,m.M31,m.M32);
    private sealed class Prepared(string id){public string StableId{get;}=id;public SpriteDescriptor2D?Sprite;public TextBlockDescriptor2D?Text;public ShapeDescriptor2D?Shape;public VectorMeshDescriptor2D?Vector;public Tilemap2D?Tilemap;public Camera2D?Camera;public bool Primary;public PreparedAnimation?Animation;public int Count=>(Sprite is null?0:1)+(Text is null?0:1)+(Shape is null?0:1)+(Vector is null?0:1)+(Tilemap is null?0:1)+(Camera is null?0:1)+(Animation is null?0:1);}private sealed record PreparedAnimation(AnimationClip2D Clip,float Time,float Speed,bool Playing);
}

/// <summary>Portable immutable prefab including Engine2D built-ins and stable asset aliases.</summary>
public sealed class EnginePrefab2D
{
    private readonly byte[] _bytes; internal EnginePrefab2D(byte[] bytes)=>_bytes=bytes;
    public int SerializedByteCount=>_bytes.Length;
    public int FormatVersion => ReadMetadata().Version;
    public StableEntityId2D TemplateRootId => StableEntityId2D.Parse(ReadMetadata().RootId);
    public IReadOnlyDictionary<string,NodeHandle2D> Instantiate(Engine2D engine,Entity2D parent=default){ArgumentNullException.ThrowIfNull(engine);return engine.SceneSerializer.InstantiatePrefab(_bytes,parent);}
    public void Save(Stream destination){ArgumentNullException.ThrowIfNull(destination);destination.Write(_bytes);}
    public static EnginePrefab2D Load(Stream source){ArgumentNullException.ThrowIfNull(source);using var ms=new MemoryStream();source.CopyTo(ms);return new EnginePrefab2D(ms.ToArray());}

    private (int Version, string RootId) ReadMetadata()
    {
        var root = JsonNode.Parse(_bytes) as JsonObject ?? throw new InvalidDataException("Prefab is invalid.");
        if (!string.Equals(root["format"]?.GetValue<string>(), "Avalonia2D.EnginePrefab", StringComparison.Ordinal)) throw new InvalidDataException("Unsupported prefab format.");
        var version = root["version"]?.GetValue<int>() ?? throw new InvalidDataException("Prefab version is missing.");
        var rootId = root["prefabRoot"]?.GetValue<string>() ?? throw new InvalidDataException("Prefab root id is missing.");
        return (version, rootId);
    }

    internal HashSet<string> CaptureTemplateNodeIds()
    {
        var root = JsonNode.Parse(_bytes) as JsonObject ?? throw new InvalidDataException("Prefab is invalid.");
        if (!string.Equals(root["format"]?.GetValue<string>(), "Avalonia2D.EnginePrefab", StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported prefab format.");
        if (root["nodes"] is not JsonArray nodes) throw new InvalidDataException("Prefab nodes are missing.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in nodes)
        {
            var node = item as JsonObject ?? throw new InvalidDataException("Prefab node must be an object.");
            var id = node["id"]?.GetValue<string>() ?? throw new InvalidDataException("Prefab node id is missing.");
            try { _ = StableEntityId2D.Parse(id); }
            catch (Exception ex) when (ex is ArgumentException or FormatException) { throw new InvalidDataException($"Prefab node id '{id}' is invalid.", ex); }
            if (!ids.Add(id)) throw new InvalidDataException($"Duplicate prefab node id '{id}'.");
        }
        var prefabRoot = root["prefabRoot"]?.GetValue<string>() ?? throw new InvalidDataException("Prefab root id is missing.");
        if (!ids.Contains(prefabRoot)) throw new InvalidDataException($"Prefab root '{prefabRoot}' is not present in the prefab node set.");
        return ids;
    }
}

/// <summary>Authoring-time prefab override addressed by the template's stable node id.</summary>
public readonly record struct EnginePrefabOverride2D(string StableNodeId, Transform2D? Transform = null, string? Name = null, bool? Enabled = null)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(StableNodeId)) throw new ArgumentException("Prefab override stable node id is required.", nameof(StableNodeId));
        if (Transform is { } transform) transform.Validate();
    }
}

/// <summary>Reusable prefab variant. Overrides are applied to newly generated runtime entity identities after instantiation.</summary>
public sealed class EnginePrefabVariant2D
{
    private readonly EnginePrefab2D _prefab;
    private readonly EnginePrefabOverride2D[] _overrides;
    public EnginePrefabVariant2D(EnginePrefab2D prefab, IEnumerable<EnginePrefabOverride2D> overrides)
    {
        _prefab = prefab ?? throw new ArgumentNullException(nameof(prefab));
        _overrides = (overrides ?? throw new ArgumentNullException(nameof(overrides))).ToArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var templateIds = _prefab.CaptureTemplateNodeIds();
        foreach (var item in _overrides)
        {
            item.Validate();
            if (!ids.Add(item.StableNodeId)) throw new ArgumentException($"Duplicate prefab override '{item.StableNodeId}'.", nameof(overrides));
            if (!templateIds.Contains(item.StableNodeId)) throw new ArgumentException($"Prefab override references missing template node '{item.StableNodeId}'.", nameof(overrides));
        }
    }
    public IReadOnlyList<EnginePrefabOverride2D> Overrides => _overrides;
    public IReadOnlyDictionary<string, NodeHandle2D> Instantiate(Engine2D engine, Entity2D parent = default)
    {
        ArgumentNullException.ThrowIfNull(engine);
        var map = _prefab.Instantiate(engine, parent);
        foreach (var item in _overrides)
        {
            if (!map.TryGetValue(item.StableNodeId, out var node)) throw new InvalidDataException($"Prefab variant override references missing template node '{item.StableNodeId}'.");
            var entity = engine.ResolveEntity(node);
            if (item.Transform is { } transform) entity.Transform = transform;
            if (item.Name is not null) entity.Name = item.Name;
            if (item.Enabled is { } enabled) entity.Enabled = enabled;
        }
        if (!engine.Advanced.World.PublishSnapshot())
            throw new InvalidOperationException("Cannot publish prefab variant overrides while all immutable World2D snapshot buffers are leased.");
        return map;
    }
}
