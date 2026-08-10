using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia2D.Engine;
using Avalonia2D.Editor.Tooling;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage99AssetsSerializationApiTests
{
    [Fact]
    public void AssetDependencyInvalidationPropagatesTransitively()
    {
        using var assets = new AssetManager2D();
        var source = new ResourceKey2D("textures/source.png");
        var atlas = new ResourceKey2D("atlases/world.atlas");
        var prefab = new ResourceKey2D("prefabs/world.prefab");
        assets.SetDependencies(atlas, new[] { source });
        assets.SetDependencies(prefab, new[] { atlas });
        var changed = new List<ResourceKey2D>();
        assets.AssetInvalidated += (_, e) => changed.Add(e.Key);

        assets.Invalidate(source);

        Assert.Equal(new[] { source, atlas, prefab }, changed);
        Assert.Equal(new[] { source }, assets.CaptureDependencies(atlas));
        Assert.Equal(new[] { atlas }, assets.CaptureDependencies(prefab));
    }

    [Fact]
    public async Task DependencyInvalidationForcesReimportWithoutInvalidatingExistingHandles()
    {
        using var assets = new AssetManager2D();
        var provider = new MemoryAssetProvider2D();
        var importer = new DependencyAwareTestImporter2D();
        var dependency = new ResourceKey2D("source/material.json");
        var derived = new ResourceKey2D("derived/material.bin");
        provider.Set(derived, new byte[] { 1, 2, 3, 4 });
        assets.AddProvider(provider);
        assets.RegisterImporter(importer);

        var firstHandle = await assets.LoadAsync<DependencyAwareTestAsset2D>(derived);
        var first = assets.Get(firstHandle);
        assets.SetDependencies(derived, new[] { dependency });
        assets.Invalidate(dependency);

        var secondHandle = await assets.LoadAsync<DependencyAwareTestAsset2D>(derived);
        var second = assets.Get(secondHandle);
        Assert.NotSame(first, second);
        Assert.Equal(2, importer.ImportCount);
        Assert.Same(first, assets.Get(firstHandle)); // acquired handles remain valid until explicitly released

        assets.Release(firstHandle); // retires the stale, now-unaddressable cache entry
        assets.Release(secondHandle);
        var thirdHandle = await assets.LoadAsync<DependencyAwareTestAsset2D>(derived);
        Assert.Same(second, assets.Get(thirdHandle)); // retiring the old slot must not erase the new content index
        Assert.Equal(2, importer.ImportCount);
        assets.Release(thirdHandle);
    }

    [Fact]
    public async Task ContentDedupeDoesNotMergeAssetsWithDifferentDependencySets()
    {
        using var assets = new AssetManager2D();
        var provider = new MemoryAssetProvider2D();
        var importer = new KeyDependentTestImporter2D();
        var firstKey = new ResourceKey2D("derived/first.bin");
        var secondKey = new ResourceKey2D("derived/second.bin");
        var identicalBytes = new byte[] { 9, 8, 7, 6 };
        provider.Set(firstKey, identicalBytes);
        provider.Set(secondKey, identicalBytes);
        assets.AddProvider(provider);
        assets.RegisterImporter(importer);

        var firstHandle = await assets.LoadAsync<DependencyAwareTestAsset2D>(firstKey);
        var secondHandle = await assets.LoadAsync<DependencyAwareTestAsset2D>(secondKey);
        Assert.NotSame(assets.Get(firstHandle), assets.Get(secondHandle));
        Assert.Equal(2, importer.ImportCount);
        var firstDependencies = assets.CaptureDependencies(firstKey);
        var secondDependencies = assets.CaptureDependencies(secondKey);
        Assert.Single(firstDependencies);
        Assert.Single(secondDependencies);
        Assert.NotEqual(firstDependencies[0], secondDependencies[0]);
        assets.Release(firstHandle);
        assets.Release(secondHandle);
    }

    [Fact]
    public void StableIdentityAllocationIsLazyAndSubtreeDestroyRetiresIds()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var root = engine.CreateEntity("runtime-only");
        var child = root.CreateChild("child");
        var field = typeof(Engine2D).GetField("_stableEntityIds", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Stable identity table field is missing.");
        var identities = (System.Collections.IDictionary)(field.GetValue(engine) ?? throw new InvalidOperationException("Stable identity table is null."));
        Assert.Equal(0, identities.Count);

        _ = root.StableId;
        _ = child.StableId;
        Assert.Equal(2, identities.Count);

        engine.DestroyEntity(root);
        Assert.Equal(0, identities.Count);
    }

    [Fact]
    public void EngineSceneRoundTripsBuiltInsAndStableEntityIdentity()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.CreateEntity("hero", transform: new Transform2D(new Vector2(12, 34)));
        entity.AddSprite(SpriteDescriptor2D.Default with { Size = new Vector2(24, 32), Layer = 4, OrderInLayer = 9 });
        entity.AddShape(new ShapeDescriptor2D { Kind = ShapeKind2D.RoundedRectangle, Size = new Vector2(18, 12), CornerRadius = 3, Fill = new ColorRgba2D(.2f,.4f,.8f,1), Layer = 2 });
        entity.AddCamera(makePrimary: true).Value.Zoom = 1.75f;
        var clip = new AnimationClip2D("idle", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.5f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ]);
        var animation = entity.AddAnimation(clip, play: false);
        animation.Speed = .75f;
        var stableId = entity.StableId;

        using var stream = new MemoryStream();
        engine.Save(stream);
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("Avalonia2D.EngineScene", json);
        Assert.Contains(stableId.ToString(), json);
        Assert.Contains("\"builtIns\"", json);
        stream.Position = 0;
        var result = engine.Load(stream);

        var loaded = engine.ResolveEntity(result.NodesByStableId[stableId.ToString()]);
        Assert.Equal(stableId, loaded.StableId);
        Assert.True(loaded.HasSprite && loaded.HasShape && loaded.HasCamera && loaded.HasAnimation);
        Assert.Equal(4, loaded.Sprite.Descriptor.Layer);
        Assert.Equal(ShapeKind2D.RoundedRectangle, loaded.Shape.Descriptor.Kind);
        Assert.True(loaded.Camera.IsPrimary);
        Assert.Equal(.75f, loaded.Animation.Speed);
        Assert.False(loaded.Animation.IsPlaying);
    }

    [Fact]
    public void MissingRuntimeAssetBindingFailsBeforeReplaceChildren()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, [128]);
        var font = new FontAsset2D("Stage99", .8f, -.2f, .1f, [glyph]);
        var reference = new StableAssetReference2D("font", new ResourceKey2D("fonts/stage99.a2dfont"));
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindFont("ui-font", reference, font);
        source.CreateEntity("text").AddText(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("A", font, ColorRgba2D.White)],
            FontSize = 20f
        });
        using var data = new MemoryStream(); source.Save(data);

        using var target = Engine2D.CreateBuilder().Build();
        var sentinel = target.CreateEntity("sentinel");
        data.Position = 0;
        Assert.Throws<InvalidDataException>(() => target.Load(data));
        Assert.True(sentinel.IsAlive);
        Assert.Equal("sentinel", sentinel.Name);

        target.AssetBindings.BindFont("ui-font", reference, font);
        data.Position = 0;
        var loaded = target.Load(data);
        Assert.Equal(1, loaded.LoadedNodeCount);
        var text = target.ResolveEntity(loaded.NodesByStableId.Single(static pair => pair.Key != "root").Value);
        Assert.True(text.HasText);
        Assert.Same(font, text.Text.Descriptor.Spans[0].Font);
    }

    [Fact]
    public void HighLevelLoadPreservesRuntimeBindingsForSubsequentAuthoringAndSave()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var font = new FontAsset2D("BindingRetention", .8f, -.2f, .1f, new[] { glyph });
        var reference = new StableAssetReference2D("font", new ResourceKey2D("fonts/binding-retention.a2dfont"));
        using var engine = Engine2D.CreateBuilder().Build();
        engine.AssetBindings.BindFont("ui-font", reference, font);
        engine.CreateEntity("first").AddText(new TextBlockDescriptor2D
        {
            Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) },
            FontSize = 16f
        });
        using var scene = new MemoryStream();
        engine.Save(scene, false);
        scene.Position = 0;
        engine.Load(scene);

        engine.CreateEntity("second").AddText(new TextBlockDescriptor2D
        {
            Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) },
            FontSize = 18f
        });
        using var secondSave = new MemoryStream();
        engine.Save(secondSave, false);
        var json = System.Text.Encoding.UTF8.GetString(secondSave.ToArray());
        Assert.Contains("ui-font", json);
    }

    [Fact]
    public void TilemapRoundTripPreservesLayerMetadataChunksAndLargeOrigin()
    {
        var tileSet = new TileSet2D();
        tileSet.Set(new TileDefinition2D { TileId = 1, Texture = new SpriteTextureHandle2D(7, 1, 1) });
        var asset = new StableAssetReference2D("tileset", new ResourceKey2D("tiles/world.tileset"));
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindTileSet("world-tiles", asset, tileSet);
        var map = new Tilemap2D(tileSet, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(24, 12), Projection = TilemapProjectionKind2D.DiamondIsometric });
        map.SetRenderLayer(-5);
        map.RebaseRenderOrigin(new TileCoordinate2D(9_000_000_000, -4_000_000_000));
        var layer = map.AddLayer("ground", 3, TileChunkMode2D.StaticRetained);
        map.SetTile(layer, 9_000_000_003, -3_999_999_998, new TileCell2D(1, TileTransformFlags2D.FlipX));
        map.PublishChanges();
        source.CreateEntity("world").AddTilemap(map);
        using var stream = new MemoryStream(); source.Save(stream);

        using var target = Engine2D.CreateBuilder().Build();
        target.AssetBindings.BindTileSet("world-tiles", asset, tileSet);
        stream.Position = 0;
        var result = target.Load(stream);
        var entity = target.ResolveEntity(result.NodesByStableId.Single(static pair => pair.Key != "root").Value);
        var restored = entity.Tilemap.Value;
        var restoredLayer = Assert.Single(restored.CaptureLayers());
        Assert.Equal("ground", restoredLayer.Name);
        Assert.Equal(3, restoredLayer.Order);
        Assert.Equal(new TileCoordinate2D(9_000_000_000, -4_000_000_000), restored.RenderOrigin);
        Assert.Equal(new TileCell2D(1, TileTransformFlags2D.FlipX), restored.GetTile(restoredLayer.Id, 9_000_000_003, -3_999_999_998));
    }

    [Fact]
    public void TilemapRoundTripPreservesStaggeredProjectionParameters()
    {
        var tileSet = new TileSet2D();
        var asset = new StableAssetReference2D("tileset", new ResourceKey2D("tiles/hex-world.tileset"));
        var parameters = new TilemapProjectionParameters2D(TilemapStaggerAxis2D.X, TilemapStaggerIndex2D.Even, 10f);
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindTileSet("hex-world-tiles", asset, tileSet);
        var map = new Tilemap2D(tileSet, new TilemapOptions2D
        {
            ChunkSize = 16,
            TileSize = new Vector2(32f, 28f),
            Projection = TilemapProjectionKind2D.Hexagonal,
            ProjectionParameters = parameters
        });
        source.CreateEntity("hex-world").AddTilemap(map);
        using var stream = new MemoryStream();
        source.Save(stream);

        using var target = Engine2D.CreateBuilder().Build();
        target.AssetBindings.BindTileSet("hex-world-tiles", asset, tileSet);
        stream.Position = 0;
        var result = target.Load(stream);
        var entity = target.ResolveEntity(result.NodesByStableId.Single(static pair => pair.Key != "root").Value);
        Assert.Equal(TilemapProjectionKind2D.Hexagonal, entity.Tilemap.Value.Options.Projection);
        Assert.Equal(parameters, entity.Tilemap.Value.Options.ProjectionParameters);
    }

    [Fact]
    public void PrefabInstancesReceiveFreshStableIdsAndVariantOverridesUseTemplateIds()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var root = engine.CreateEntity("enemy");
        root.AddShape(new ShapeDescriptor2D { Size = new Vector2(10, 10) });
        var child = root.CreateChild("weapon", new Transform2D(new Vector2(2, 0)));
        var rootTemplateId = root.StableId.ToString();
        var childTemplateId = child.StableId.ToString();
        var prefab = engine.CapturePrefab(root);
        var variant = new EnginePrefabVariant2D(prefab,
        [
            new EnginePrefabOverride2D(childTemplateId, Transform: new Transform2D(new Vector2(8, 1)), Name: "variant-weapon")
        ]);

        var first = variant.Instantiate(engine);
        var second = prefab.Instantiate(engine);
        var firstRoot = engine.ResolveEntity(first[rootTemplateId]);
        var secondRoot = engine.ResolveEntity(second[rootTemplateId]);
        Assert.NotEqual(root.StableId, firstRoot.StableId);
        Assert.NotEqual(firstRoot.StableId, secondRoot.StableId);
        var firstChild = engine.ResolveEntity(first[childTemplateId]);
        Assert.Equal("variant-weapon", firstChild.Name);
        Assert.Equal(new Vector2(8, 1), firstChild.Transform.Position);
    }

    [Fact]
    public void EditorSessionUsesHighLevelEngineAndReportsBuiltInComponents()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.CreateEntity("editable");
        entity.AddShape(new ShapeDescriptor2D { Size = new Vector2(4, 5) });
        var editor = new EditorSession2D(engine);
        var names = editor.CaptureComponentNames(entity.Node);
        Assert.Contains("Shape", names);
        using var stream = new MemoryStream(); editor.Save(stream);
        Assert.True(stream.Length > 0);
    }
    [Fact]
    public void AppendSceneGeneratesFreshRuntimeStableIds()
    {
        using var source = Engine2D.CreateBuilder().Build();
        var original = source.CreateEntity("template");
        var serializedId = original.StableId;
        using var data = new MemoryStream();
        source.Save(data, false);

        using var target = Engine2D.CreateBuilder().Build();
        data.Position = 0;
        var first = target.Load(data, Avalonia2D.Serialization.SceneLoadMode2D.Append);
        data.Position = 0;
        var second = target.Load(data, Avalonia2D.Serialization.SceneLoadMode2D.Append);

        var firstEntity = target.ResolveEntity(first.NodesByStableId[serializedId.ToString()]);
        var secondEntity = target.ResolveEntity(second.NodesByStableId[serializedId.ToString()]);
        Assert.NotEqual(serializedId, firstEntity.StableId);
        Assert.NotEqual(serializedId, secondEntity.StableId);
        Assert.NotEqual(firstEntity.StableId, secondEntity.StableId);
    }

    [Fact]
    public void SerializedContentIdMustMatchRuntimeAssetBinding()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var font = new FontAsset2D("ContentIdentity", .8f, -.2f, .1f, new[] { glyph });
        var sourceRef = new StableAssetReference2D("font", new ResourceKey2D("fonts/content.a2dfont"), new AssetContentId2D(1, 2));
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindFont("font", sourceRef, font);
        source.CreateEntity("text").AddText(new TextBlockDescriptor2D { Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) }, FontSize = 12f });
        using var data = new MemoryStream(); source.Save(data, false);

        using var target = Engine2D.CreateBuilder().Build();
        target.AssetBindings.BindFont("font", new StableAssetReference2D(sourceRef.AssetType, sourceRef.Key, new AssetContentId2D(9, 9)), font);
        data.Position = 0;
        Assert.Throws<InvalidDataException>(() => target.Load(data));
    }

    [Fact]
    public void PrefabWithBoundAssetCanInstantiateIntoSameEngine()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var font = new FontAsset2D("PrefabBoundFont", .8f, -.2f, .1f, new[] { glyph });
        var reference = new StableAssetReference2D("font", new ResourceKey2D("fonts/prefab-bound.a2dfont"), new AssetContentId2D(3, 4));
        using var engine = Engine2D.CreateBuilder().Build();
        engine.AssetBindings.BindFont("prefab-font", reference, font);
        var root = engine.CreateEntity("prefab-text");
        root.AddText(new TextBlockDescriptor2D
        {
            Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) },
            FontSize = 16f
        });

        var prefab = engine.CapturePrefab(root);
        var instance = prefab.Instantiate(engine);
        var clone = engine.ResolveEntity(instance[root.StableId.ToString()]);
        Assert.True(clone.HasText);
        Assert.Same(font, clone.Text.Descriptor.Spans[0].Font);
    }

    [Fact]
    public void PrefabInstantiationIgnoresUnrelatedSourceAssetAliasConflicts()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var font = new FontAsset2D("PortablePrefabFont", .8f, -.2f, .1f, new[] { glyph });
        var required = new StableAssetReference2D("font", new ResourceKey2D("fonts/portable.a2dfont"), new AssetContentId2D(5, 6));
        var unrelatedSource = new StableAssetReference2D("texture", new ResourceKey2D("textures/source-only.png"), new AssetContentId2D(7, 8));
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindFont("required-font", required, font);
        source.AssetBindings.BindTexture("unrelated", unrelatedSource, new SpriteTextureHandle2D(40, 1, 1));
        var root = source.CreateEntity("portable");
        root.AddText(new TextBlockDescriptor2D { Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) }, FontSize = 14f });
        var prefab = source.CapturePrefab(root);

        using var target = Engine2D.CreateBuilder().Build();
        target.AssetBindings.BindFont("required-font", required, font);
        target.AssetBindings.BindTexture("unrelated", new StableAssetReference2D(unrelatedSource.AssetType, new ResourceKey2D("textures/target-only.png"), new AssetContentId2D(9, 10)), new SpriteTextureHandle2D(41, 1, 1));
        var instance = prefab.Instantiate(target);
        var clone = target.ResolveEntity(instance[root.StableId.ToString()]);
        Assert.True(clone.HasText);
        Assert.Same(font, clone.Text.Descriptor.Spans[0].Font);
    }

    [Fact]
    public void PrefabCaptureDoesNotRequireUnrelatedBuiltInAssetBindings()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var unrelatedFont = new FontAsset2D("UnboundOutsidePrefab", .8f, -.2f, .1f, new[] { glyph });
        using var engine = Engine2D.CreateBuilder().Build();
        var prefabRoot = engine.CreateEntity("prefab-root");
        prefabRoot.AddShape(new ShapeDescriptor2D { Size = new Vector2(3, 4) });
        engine.CreateEntity("unrelated-text").AddText(new TextBlockDescriptor2D
        {
            Spans = new[] { new TextSpan2D("A", unrelatedFont, ColorRgba2D.White) },
            FontSize = 12f
        });

        var prefab = engine.CapturePrefab(prefabRoot);
        Assert.True(prefab.SerializedByteCount > 0);
        var instance = prefab.Instantiate(engine);
        Assert.Equal(2, instance.Count); // synthetic scene root + prefab root
        Assert.True(instance.ContainsKey(prefabRoot.StableId.ToString()));
    }


    [Fact]
    public async Task HotReloadDuringInFlightImportRetriesInsteadOfPublishingStaleAsset()
    {
        using var assets = new AssetManager2D();
        var provider = new MemoryAssetProvider2D();
        var importer = new HotReloadRaceImporter2D();
        var key = new ResourceKey2D("hot-reload/race.bin");
        provider.Set(key, new byte[] { 1 });
        assets.AddProvider(provider);
        assets.RegisterImporter(importer);

        var load = assets.LoadAsync<DependencyAwareTestAsset2D>(key).AsTask();
        await importer.FirstImportStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        provider.Set(key, new byte[] { 2 });
        importer.ReleaseFirstImport.TrySetResult(true);

        var handle = await load.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, assets.Get(handle).Generation);
        Assert.Equal(2, importer.ImportCount);
        assets.Release(handle);
    }

    [Fact]
    public void EditorCannotDesynchronizeRuntimeAssetBindingFromPersistedIdentity()
    {
        var glyph = new FontGlyph2D('A', 1f, Vector2.Zero, Vector2.One, 1, 1, new byte[] { 128 });
        var font = new FontAsset2D("EditorBinding", .8f, -.2f, .1f, new[] { glyph });
        var original = new StableAssetReference2D("font", new ResourceKey2D("fonts/original.a2dfont"), new AssetContentId2D(1, 1));
        var updated = new StableAssetReference2D("font", new ResourceKey2D("fonts/updated.a2dfont"), new AssetContentId2D(2, 2));
        using var engine = Engine2D.CreateBuilder().Build();
        engine.AssetBindings.BindFont("ui-font", original, font);
        engine.CreateEntity("text").AddText(new TextBlockDescriptor2D
        {
            Spans = new[] { new TextSpan2D("A", font, ColorRgba2D.White) },
            FontSize = 16f
        });
        var editor = new EditorSession2D(engine);

        Assert.Throws<InvalidOperationException>(() => editor.Assets.Set("ui-font", updated));
        editor.Assets.Set("ui-font", original); // identical identity is a harmless no-op

        Assert.True(engine.AssetBindings.TryGetReference("ui-font", out var runtimeReference));
        Assert.Equal(original, runtimeReference);
        var entry = Assert.Single(editor.Assets.Capture());
        Assert.True(entry.RuntimeBound);
        Assert.Equal(original, entry.Reference);
        using var data = new MemoryStream();
        editor.Save(data);
        var json = System.Text.Encoding.UTF8.GetString(data.ToArray());
        Assert.Contains("fonts/original.a2dfont", json);
        Assert.DoesNotContain("fonts/updated.a2dfont", json);
    }


    [Fact]
    public void ConflictingUnusedRuntimeBindingFailsBeforeReplaceInsteadOfBeingSilentlyOverwritten()
    {
        using var source = Engine2D.CreateBuilder().Build();
        source.AssetBindings.BindTexture(
            "reserved",
            new StableAssetReference2D("texture", new ResourceKey2D("textures/source.png"), new AssetContentId2D(1, 2)),
            new SpriteTextureHandle2D(10, 1, 1));
        source.CreateEntity("serialized");
        using var data = new MemoryStream();
        source.Save(data, false);

        using var target = Engine2D.CreateBuilder().Build();
        var targetReference = new StableAssetReference2D("texture", new ResourceKey2D("textures/target.png"), new AssetContentId2D(3, 4));
        target.AssetBindings.BindTexture("reserved", targetReference, new SpriteTextureHandle2D(11, 1, 1));
        var sentinel = target.CreateEntity("sentinel");
        data.Position = 0;

        Assert.Throws<InvalidDataException>(() => target.Load(data));
        Assert.True(sentinel.IsAlive);
        Assert.True(target.AssetBindings.TryGetReference("reserved", out var retained));
        Assert.Equal(targetReference, retained);
    }

    [Fact]
    public void MalformedEngineStableIdFailsBeforeReplaceDestroysLiveScene()
    {
        using var source = Engine2D.CreateBuilder().Build();
        source.CreateEntity("serialized");
        using var valid = new MemoryStream();
        source.Save(valid, false);
        var root = JsonNode.Parse(valid.ToArray()) as JsonObject ?? throw new InvalidOperationException();
        var nodes = root["nodes"] as JsonArray ?? throw new InvalidOperationException();
        var first = nodes[0] as JsonObject ?? throw new InvalidOperationException();
        first["id"] = "not-a-stable-entity-id";
        using var malformed = new MemoryStream();
        using (var writer = new Utf8JsonWriter(malformed)) root.WriteTo(writer);
        malformed.Position = 0;

        using var target = Engine2D.CreateBuilder().Build();
        var sentinel = target.CreateEntity("sentinel");
        Assert.Throws<InvalidDataException>(() => target.Load(malformed));
        Assert.True(sentinel.IsAlive);
        Assert.Equal("sentinel", sentinel.Name);
    }

    [Fact]
    public void DefaultStableAssetReferenceCannotEnterSceneAssetTable()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        Assert.Throws<ArgumentException>(() => engine.Advanced.AssetReferences.Set("invalid", default));
    }

    [Fact]
    public void MalformedPrefabStableIdIsRejectedBeforeVariantCanBeCreated()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var template = engine.CreateEntity("template");
        var prefab = engine.CapturePrefab(template);
        using var bytes = new MemoryStream();
        prefab.Save(bytes);
        var root = JsonNode.Parse(bytes.ToArray()) as JsonObject ?? throw new InvalidOperationException();
        var nodes = root["nodes"] as JsonArray ?? throw new InvalidOperationException();
        var first = nodes[0] as JsonObject ?? throw new InvalidOperationException();
        first["id"] = "malformed";
        using var malformedBytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(malformedBytes)) root.WriteTo(writer);
        malformedBytes.Position = 0;
        var malformed = EnginePrefab2D.Load(malformedBytes);

        Assert.Throws<InvalidDataException>(() => new EnginePrefabVariant2D(malformed, Array.Empty<EnginePrefabOverride2D>()));
    }

    [Fact]
    public void StalePrefabParentFailsBeforeAnyPrefabNodesAreInserted()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var template = engine.CreateEntity("template");
        template.CreateChild("child");
        var prefab = engine.CapturePrefab(template);
        var parent = engine.CreateEntity("parent");
        engine.DestroyEntity(parent);
        var before = engine.Advanced.World.ActiveNodeCount;

        Assert.Throws<InvalidOperationException>(() => prefab.Instantiate(engine, parent));
        Assert.Equal(before, engine.Advanced.World.ActiveNodeCount);
    }

    [Fact]
    public void DuplicateEngineSceneMigrationSourceVersionIsRejected()
    {
        var migrations = new EngineSceneMigrationRegistry2D();
        migrations.Register(new TestEngineMigration2D(1));
        Assert.Throws<InvalidOperationException>(() => migrations.Register(new TestEngineMigration2D(1)));
    }

    private sealed class DependencyAwareTestAsset2D
    {
        public DependencyAwareTestAsset2D(int generation) => Generation = generation;
        public int Generation { get; }
    }

    private sealed class KeyDependentTestImporter2D : AssetImporter2D<DependencyAwareTestAsset2D>
    {
        public int ImportCount { get; private set; }
        public override bool CanImport(in AssetSource2D source) => true;
        public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
        {
            var generation = ++ImportCount;
            var dependency = new ResourceKey2D($"dependencies/{context.Key.Value}.dep");
            return ValueTask.FromResult(AssetImportResult2D.From(new DependencyAwareTestAsset2D(generation), 16, new[] { dependency }));
        }
    }


    private sealed class HotReloadRaceImporter2D : AssetImporter2D<DependencyAwareTestAsset2D>
    {
        private int _importCount;
        public int ImportCount => Volatile.Read(ref _importCount);
        public TaskCompletionSource<bool> FirstImportStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseFirstImport { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanImport(in AssetSource2D source) => true;
        public override async ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
        {
            var attempt = Interlocked.Increment(ref _importCount);
            var generation = source.Bytes.Span[0];
            if (attempt == 1)
            {
                FirstImportStarted.TrySetResult(true);
                await ReleaseFirstImport.Task.WaitAsync(cancellationToken);
            }
            return AssetImportResult2D.From(new DependencyAwareTestAsset2D(generation), 16);
        }
    }

    private sealed class TestEngineMigration2D(int fromVersion) : IEngineSceneMigration2D
    {
        public int FromVersion { get; } = fromVersion;
        public int ToVersion => FromVersion + 1;
        public JsonObject Migrate(JsonObject document) => document;
    }

    private sealed class DependencyAwareTestImporter2D : AssetImporter2D<DependencyAwareTestAsset2D>
    {
        public int ImportCount { get; private set; }
        public override bool CanImport(in AssetSource2D source) => true;
        public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
        {
            var generation = ++ImportCount;
            return ValueTask.FromResult(AssetImportResult2D.From(new DependencyAwareTestAsset2D(generation), 16));
        }
    }

}
