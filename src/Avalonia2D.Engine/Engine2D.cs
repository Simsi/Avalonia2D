using System.Diagnostics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.Input;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Engine.Threading;

namespace Avalonia2D.Engine;

public readonly record struct EngineStepPerformance2D(
    double TotalMilliseconds,
    double CommandAndLifetimeMilliseconds,
    double UserUpdateMilliseconds,
    double VisualAnimationEventMilliseconds,
    double PhysicsMilliseconds,
    double SceneMilliseconds,
    double PublicationMilliseconds);

public readonly record struct EngineStepResult2D(
    long StepNumber,
    EngineCommandDrainResult2D PostedCommands,
    SceneStepResult2D Scene,
    PhysicsStepStatistics2D Physics,
    PhysicsComponentSynchronizationStatistics2D PhysicsComponents,
    int RemovedStaleBuiltInComponents,
    bool SpritesPublished,
    bool TextPublished,
    bool ShapesPublished,
    bool VectorsPublished,
    int TilemapChunksPublished,
    EngineStepPerformance2D Performance = default);

public readonly record struct EngineFixedUpdateEventArgs2D(
    double DeltaSeconds,
    long StepNumber,
    InputSnapshot2D Input);

public delegate void EngineFixedUpdateEventHandler2D(object? sender, EngineFixedUpdateEventArgs2D e);

/// <summary>
/// High-level 2D runtime. The object owns scene/component/storage lifetime, while GPU resources are
/// attached explicitly through CreateRenderer or the Avalonia surface binding.
/// </summary>
public sealed class Engine2D : IDisposable
{
    private readonly Engine2DOptions _options;
    private readonly EngineComponentRegistry2D _builtIns;
    private readonly EngineExtensionHost2D _extensions;
    private readonly Dictionary<NodeHandle2D, StableEntityId2D> _stableEntityIds = new();
    private readonly WorldChange2D[] _stableIdentityChanges = new WorldChange2D[256];
    private long _stableIdentityChangeVersion;
    private Camera2D _fallbackCamera;
    private bool _disposed;
    private int _stepping;

    internal Engine2D(Engine2DOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = SnapshotOptions(options);

        var scene = new Scene2D(_options.InitialEntityCapacity);
        var components = new ComponentWorld2D(scene.World, _options.ComponentChangeJournalCapacity);
        var sprites = new SpriteStore2D(_options.InitialEntityCapacity);
        var text = new TextScene2D();
        var shapes = new ShapeScene2D();
        var vectors = new VectorScene2D();
        var assets = new AssetManager2D();
        var physics = new PhysicsWorld2D(scene.World, _options.Physics, _options.InitialEntityCapacity);
        var physicsComponents = new PhysicsComponentSystem2D(components, physics);
        var serializer = new SceneSerializer2D();
        var assetReferences = new SceneAssetReferenceTable2D();

        Advanced = new EngineAdvanced2D(scene, components, sprites, text, shapes, vectors, assets, physics, physicsComponents, serializer, assetReferences);
        _stableIdentityChangeVersion = scene.World.ChangeVersion;
        _fallbackCamera = scene.Camera;
        Scene = new EngineScene2D(this);
        Commands = new EngineCommandQueue2D(this);
        Writers = new EngineWriters2D(this);
        _builtIns = new EngineComponentRegistry2D(this, _options.InitialEntityCapacity, _options.ComponentChangeJournalCapacity);
        AssetBindings = new EngineAssetBindings2D(assetReferences);
        SceneSerializer = new EngineSceneSerializer2D(this);
        Services = new EngineServices2D();
        try
        {
            _extensions = new EngineExtensionHost2D(this, _options, Services);
        }
        catch
        {
            // Construction-time extension factories are user code. If one fails, release every already-created
            // engine-owned subsystem before propagating the original error; a failed Build() must not leak
            // asset watchers, physics state or scene resources. Extension-owned objects are cleaned by the host.
            try { physicsComponents.Dispose(); } catch { }
            try { physics.Dispose(); } catch { }
            try { sprites.Dispose(); } catch { }
            try { components.Dispose(); } catch { }
            try { assets.Dispose(); } catch { }
            try { scene.Dispose(); } catch { }
            throw;
        }

        EngineLog2D.Information("Engine.Lifecycle", $"Engine2D created; capacity={_options.InitialEntityCapacity:N0}; ownerThread={Environment.CurrentManagedThreadId}.");
    }

    public static Engine2DBuilder CreateBuilder() => new();

    public event EngineFixedUpdateEventHandler2D? Updating;
    public event EngineFixedUpdateEventHandler2D? Updated;
    internal event EventHandler? TilemapTopologyChanged;

    public EngineScene2D Scene { get; }
    public EngineCommandQueue2D Commands { get; }
    public EngineWriters2D Writers { get; }
    public EngineAdvanced2D Advanced { get; }
    public AssetManager2D Assets => Advanced.Assets;
    public EngineAssetBindings2D AssetBindings { get; }
    public EngineSceneSerializer2D SceneSerializer { get; }
    public EngineServices2D Services { get; }
    public int RegisteredSystemCount => _extensions.SystemCount;
    public Engine2DOptions Options => _options;
    public int SimulationOwnerThreadId => Advanced.World.OwnerThreadId;
    public bool IsSimulationOwned => SimulationOwnerThreadId != 0;

    public Entity2D CreateEntity(string? name = null, Entity2D parent = default, Transform2D? transform = null)
    {
        EnsureSimulationOwner();
        var parentNode = parent.IsValid ? RequireSameEngine(parent) : default;
        var node = Advanced.World.CreateNode(name, parentNode, transform).Handle;
        // Stable persistence identity is lazy: transient runtime-only entities do not pay for a Guid or dictionary entry.
        return new Entity2D(this, node);
    }

    public Entity2D ResolveEntity(NodeHandle2D node)
    {
        ThrowIfDisposed();
        if (!node.IsValid || !Advanced.World.IsAlive(node)) throw new InvalidOperationException($"Node {node} is stale or belongs to another world.");
        return new Entity2D(this, node);
    }

    public bool IsEntityAlive(NodeHandle2D node) => !_disposed && node.IsValid && Advanced.World.IsAlive(node);

    public void DestroyEntity(Entity2D entity)
    {
        EnsureSimulationOwner();
        var node = RequireSameEngine(entity);
        if (node == Advanced.World.Root) throw new InvalidOperationException("The root entity cannot be destroyed.");
        Advanced.World.DestroyNode(node);
        SynchronizeStableEntityIds();
        _builtIns.SynchronizeLifetime();
        Advanced.Components.SynchronizeLifetime();
        Advanced.PhysicsComponents.Synchronize();
    }

    public EngineStepResult2D Step(double deltaSeconds, InputSnapshot2D input = default)
    {
        ThrowIfDisposed();
        EnsureSimulationOwner();
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0d || deltaSeconds > 1d)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "Delta must be finite and in the range (0, 1].");
        if (Interlocked.Exchange(ref _stepping, 1) != 0)
            throw new InvalidOperationException("Engine2D.Step cannot run recursively or concurrently.");

        try
        {
            var totalStart = Stopwatch.GetTimestamp();
            var phaseStart = totalStart;
            var posted = Commands.Drain(_options.MaximumPostedCommandsPerStep);
            SynchronizeStableEntityIds();
            var staleBefore = _builtIns.SynchronizeLifetime();
            Advanced.Components.SynchronizeLifetime();
            var commandAndLifetimeMilliseconds = ElapsedMilliseconds(phaseStart);

            var nextStep = Advanced.Scene.StepNumber + 1;
            var args = new EngineFixedUpdateEventArgs2D(deltaSeconds, nextStep, input);
            phaseStart = Stopwatch.GetTimestamp();
            Updating?.Invoke(this, args);
            _extensions.Update(EngineSystemUpdateStage2D.BeforeBuiltIns, deltaSeconds, nextStep, input);
            var userUpdateMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            _builtIns.UpdateAnimations((float)deltaSeconds);
            var visualAnimationEventMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            var componentSync = Advanced.PhysicsComponents.Synchronize();
            var physics = Advanced.Physics.Step((float)deltaSeconds);
            _extensions.Update(EngineSystemUpdateStage2D.AfterPhysics, deltaSeconds, nextStep, input);
            var physicsMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            Advanced.Sprites.FlushCommands();
            var scene = Advanced.Scene.Step(deltaSeconds, input);
            _extensions.Update(EngineSystemUpdateStage2D.AfterScene, deltaSeconds, scene.StepNumber, input);
            SynchronizeStableEntityIds();
            var sceneMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            var staleAfter = _builtIns.SynchronizeLifetime();
            Advanced.Components.SynchronizeLifetime();
            var componentSyncAfterScene = Advanced.PhysicsComponents.Synchronize();
            componentSync = MergePhysicsComponentStatistics(componentSync, componentSyncAfterScene);

            var spritesPublished = Advanced.Sprites.PublishSnapshot();
            var textPublished = Advanced.Text.PublishChanges();
            var shapesPublished = Advanced.Shapes.PublishChanges();
            var vectorsPublished = Advanced.Vectors.PublishChanges();
            var tilemapChunks = _builtIns.PublishTilemaps();
            _extensions.Update(EngineSystemUpdateStage2D.AfterPublish, deltaSeconds, scene.StepNumber, input);
            var publicationMilliseconds = ElapsedMilliseconds(phaseStart);

            Updated?.Invoke(this, new EngineFixedUpdateEventArgs2D(deltaSeconds, scene.StepNumber, input));
            var performance = new EngineStepPerformance2D(
                ElapsedMilliseconds(totalStart), commandAndLifetimeMilliseconds, userUpdateMilliseconds,
                visualAnimationEventMilliseconds, physicsMilliseconds, sceneMilliseconds, publicationMilliseconds);
            return new EngineStepResult2D(
                scene.StepNumber,
                posted,
                scene,
                physics,
                componentSync,
                staleBefore + staleAfter,
                spritesPublished,
                textPublished,
                shapesPublished,
                vectorsPublished,
                tilemapChunks,
                performance);
        }
        finally
        {
            Volatile.Write(ref _stepping, 0);
        }
    }

    /// <summary>
    /// Releases all mutable simulation stores after initial authoring. A dedicated/cooperative host
    /// claims them on its execution thread before calling Step.
    /// </summary>
    public void ReleaseSimulationOwnership()
    {
        ThrowIfDisposed();
        EnsureSimulationOwner();
        Advanced.Sprites.FlushCommands();
        Advanced.World.FlushCommands();
        SynchronizeStableEntityIds();
        _builtIns.SynchronizeLifetime();
        Advanced.Components.SynchronizeLifetime();
        Advanced.PhysicsComponents.Synchronize();

        // Ownership is one Engine2D-level invariant, not four independent public transitions.
        // Release stores transactionally so an active sprite writer, queued world mutation, or
        // future store-specific precondition cannot leave a partially released runtime behind.
        var spritesReleased = false;
        var worldReleased = false;
        var componentsReleased = false;
        var physicsReleased = false;
        try
        {
            // SpriteStore2D and World2D currently carry the strongest release preconditions, so
            // fail on them before releasing the simpler stores.
            Advanced.Sprites.ReleaseOwnership();
            spritesReleased = true;
            Advanced.World.ReleaseOwnership();
            worldReleased = true;
            Advanced.Components.ReleaseOwnership();
            componentsReleased = true;
            Advanced.Physics.ReleaseOwnership();
            physicsReleased = true;
        }
        catch (Exception releaseError)
        {
            var rollbackErrors = new List<Exception>();
            try { if (physicsReleased) Advanced.Physics.ClaimOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }
            try { if (componentsReleased) Advanced.Components.ClaimOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }
            try { if (worldReleased) Advanced.World.ClaimOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }
            try { if (spritesReleased) Advanced.Sprites.ClaimOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }

            if (rollbackErrors.Count != 0)
            {
                rollbackErrors.Insert(0, releaseError);
                EngineLog2D.Critical("Engine.Threading", "Simulation ownership release failed and rollback could not fully restore the ownership unit.");
                throw new AggregateException("Engine2D simulation ownership release failed and rollback was incomplete.", rollbackErrors);
            }

            EngineLog2D.Warning("Engine.Threading", "Simulation ownership release failed; all already-released stores were reclaimed by the caller thread.");
            throw;
        }

        EngineLog2D.Information("Engine.Threading", $"Simulation ownership released by thread {Environment.CurrentManagedThreadId}.");
    }

    /// <summary>Claims all mutable simulation stores on the current thread as one ownership unit.</summary>
    public void ClaimSimulationOwnership()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var worldOwner = Advanced.World.OwnerThreadId;
        var componentOwner = Advanced.Components.OwnerThreadId;
        var spriteOwner = Advanced.Sprites.OwnerThreadId;
        var physicsOwner = Advanced.Physics.OwnerThreadId;

        static bool ClaimableBy(int owner, int currentThreadId) => owner == 0 || owner == currentThreadId;
        if (!ClaimableBy(worldOwner, current) ||
            !ClaimableBy(componentOwner, current) ||
            !ClaimableBy(spriteOwner, current) ||
            !ClaimableBy(physicsOwner, current))
        {
            throw new InvalidOperationException(
                $"Engine2D simulation ownership cannot be claimed by thread {current}: " +
                $"World={worldOwner}, Components={componentOwner}, Sprites={spriteOwner}, Physics={physicsOwner}.");
        }

        if (worldOwner == current &&
            componentOwner == current &&
            spriteOwner == current &&
            physicsOwner == current)
            return;

        // Claim World2D last. It is the only store whose release can reject a non-empty external
        // command queue, so a competing claim on World cannot force a rollback through that
        // precondition. Stores that were already owned by this thread are preserved as-is.
        var componentsClaimed = false;
        var spritesClaimed = false;
        var physicsClaimed = false;
        try
        {
            if (componentOwner == 0)
            {
                Advanced.Components.ClaimOwnership();
                componentsClaimed = true;
            }
            if (spriteOwner == 0)
            {
                Advanced.Sprites.ClaimOwnership();
                spritesClaimed = true;
            }
            if (physicsOwner == 0)
            {
                Advanced.Physics.ClaimOwnership();
                physicsClaimed = true;
            }
            if (worldOwner == 0)
                Advanced.World.ClaimOwnership();
        }
        catch (Exception claimError)
        {
            var rollbackErrors = new List<Exception>();
            try { if (physicsClaimed) Advanced.Physics.ReleaseOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }
            try { if (spritesClaimed) Advanced.Sprites.ReleaseOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }
            try { if (componentsClaimed) Advanced.Components.ReleaseOwnership(); } catch (Exception e) { rollbackErrors.Add(e); }

            if (rollbackErrors.Count != 0)
            {
                rollbackErrors.Insert(0, claimError);
                EngineLog2D.Critical("Engine.Threading", "Simulation ownership claim failed and rollback could not fully restore the ownership unit.");
                throw new AggregateException("Engine2D simulation ownership claim failed and rollback was incomplete.", rollbackErrors);
            }

            EngineLog2D.Warning("Engine.Threading", "Simulation ownership claim failed; stores newly claimed by this attempt were released again.");
            throw;
        }

        EnsureSimulationOwner();
        EngineLog2D.Information("Engine.Threading", $"Simulation ownership claimed by thread {current}.");
    }

    public EngineRenderer2D CreateRenderer(RhiResourceRegistry2D resources)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(resources);
        return new EngineRenderer2D(this, resources, _options.SpriteRenderer, _options.RenderFeatureFactories);
    }

    public void Save(Stream destination, bool indented = true) => SceneSerializer.Save(destination, indented);

    public SceneLoadResult2D Load(Stream source, SceneLoadMode2D mode = SceneLoadMode2D.ReplaceChildren)
        => SceneSerializer.Load(source, mode);

    public EnginePrefab2D CapturePrefab(Entity2D root)
    {
        EnsureSimulationOwner();
        return new EnginePrefab2D(SceneSerializer.CapturePrefab(RequireSameEngine(root)));
    }

    internal SceneLoadResult2D LoadLegacyScene(Stream source, SceneLoadMode2D mode)
    {
        var result = Advanced.Serializer.Load(Advanced.Scene, Advanced.Components, source, Advanced.AssetReferences, mode);
        SynchronizeStableEntityIds();
        _builtIns.SynchronizeLifetime();
        Advanced.Components.SynchronizeLifetime();
        Advanced.PhysicsComponents.Synchronize();
        return result;
    }

    internal void PublishBuiltInStateAfterLoad()
    {
        Advanced.Sprites.PublishSnapshot();
        Advanced.Text.PublishChanges();
        Advanced.Shapes.PublishChanges();
        Advanced.Vectors.PublishChanges();
        _builtIns.PublishTilemaps();
        Advanced.World.PublishSnapshot();
        Advanced.PhysicsComponents.Synchronize();
    }

    internal SpriteComponent2D AddSprite(Entity2D entity, SpriteDescriptor2D descriptor)
    {
        EnsureSimulationOwner();
        var node = RequireSameEngine(entity);
        return new SpriteComponent2D(this, node, _builtIns.AddSprite(node, descriptor));
    }
    internal bool HasSprite(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasSprite(entity.Node);
    internal SpriteComponent2D GetSprite(Entity2D entity) { var node = RequireSameEngine(entity); return new SpriteComponent2D(this, node, _builtIns.GetSprite(node)); }
    internal bool RemoveSprite(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveSprite(RequireSameEngine(entity)); }

    internal TextComponent2D AddText(Entity2D entity, TextBlockDescriptor2D descriptor)
    {
        EnsureSimulationOwner(); var node = RequireSameEngine(entity); return new TextComponent2D(this, node, _builtIns.AddText(node, descriptor));
    }
    internal bool HasText(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasText(entity.Node);
    internal TextComponent2D GetText(Entity2D entity) { var node = RequireSameEngine(entity); return new TextComponent2D(this, node, _builtIns.GetText(node)); }
    internal bool RemoveText(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveText(RequireSameEngine(entity)); }

    internal ShapeComponent2D AddShape(Entity2D entity, ShapeDescriptor2D descriptor)
    {
        EnsureSimulationOwner(); var node = RequireSameEngine(entity); return new ShapeComponent2D(this, node, _builtIns.AddShape(node, descriptor));
    }
    internal bool HasShape(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasShape(entity.Node);
    internal ShapeComponent2D GetShape(Entity2D entity) { var node = RequireSameEngine(entity); return new ShapeComponent2D(this, node, _builtIns.GetShape(node)); }
    internal bool RemoveShape(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveShape(RequireSameEngine(entity)); }

    internal VectorComponent2D AddVector(Entity2D entity, VectorMeshDescriptor2D descriptor)
    {
        EnsureSimulationOwner();
        var node = RequireSameEngine(entity);
        return new VectorComponent2D(this, node, _builtIns.AddVector(node, descriptor));
    }

    internal bool HasVector(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasVector(entity.Node);
    internal VectorComponent2D GetVector(Entity2D entity)
    {
        var node = RequireSameEngine(entity);
        return new VectorComponent2D(this, node, _builtIns.GetVector(node));
    }
    internal bool RemoveVector(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveVector(RequireSameEngine(entity)); }

    internal TilemapComponent2D AddTilemap(Entity2D entity, Tilemap2D tilemap)
    {
        EnsureSimulationOwner(); var node = RequireSameEngine(entity); return new TilemapComponent2D(this, node, _builtIns.AddTilemap(node, tilemap));
    }
    internal bool HasTilemap(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasTilemap(entity.Node);
    internal TilemapComponent2D GetTilemap(Entity2D entity) { var node = RequireSameEngine(entity); return new TilemapComponent2D(this, node, _builtIns.GetTilemap(node)); }
    internal bool RemoveTilemap(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveTilemap(RequireSameEngine(entity)); }

    internal CameraComponent2D AddCamera(Entity2D entity, Camera2D? camera, bool makePrimary)
    {
        EnsureSimulationOwner();
        var node = RequireSameEngine(entity);
        var value = _builtIns.AddCamera(node, camera);
        var component = new CameraComponent2D(this, node, value);
        if (makePrimary) SetPrimaryCamera(component);
        return component;
    }
    internal bool TryGetCameraNode(Camera2D camera, out NodeHandle2D node) => _builtIns.TryGetCameraNode(camera, out node);
    internal bool HasCamera(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasCamera(entity.Node);
    internal CameraComponent2D GetCamera(Entity2D entity) { var node = RequireSameEngine(entity); return new CameraComponent2D(this, node, _builtIns.GetCamera(node)); }
    internal bool RemoveCamera(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveCamera(RequireSameEngine(entity)); }

    internal PhysicsComponent2D AddPhysics(Entity2D entity, PhysicsBodyComponent2D body)
    {
        EnsureSimulationOwner();
        var node = RequireSameEngine(entity);
        if (Advanced.Components.Has<PhysicsBodyComponent2D>(node)) throw new InvalidOperationException($"Entity {node} already has a Physics component.");
        Advanced.Components.Add(node, body);
        Advanced.PhysicsComponents.Synchronize();
        return new PhysicsComponent2D(this, node);
    }
    internal bool HasPhysics(Entity2D entity) => IsOwnedAlive(entity) && Advanced.Components.Has<PhysicsBodyComponent2D>(entity.Node);
    internal PhysicsComponent2D GetPhysics(Entity2D entity) { var node = RequireSameEngine(entity); if (!Advanced.Components.Has<PhysicsBodyComponent2D>(node)) throw new InvalidOperationException($"Entity {node} does not have a Physics component."); return new PhysicsComponent2D(this, node); }
    internal bool RemovePhysics(Entity2D entity)
    {
        EnsureSimulationOwner();
        var removed = Advanced.Components.Remove<PhysicsBodyComponent2D>(RequireSameEngine(entity));
        if (removed) Advanced.PhysicsComponents.Synchronize();
        return removed;
    }

    internal AnimationComponent2D AddAnimation(Entity2D entity, AnimationClip2D clip, bool play)
    {
        EnsureSimulationOwner(); var node = RequireSameEngine(entity); return new AnimationComponent2D(this, node, _builtIns.AddAnimation(node, clip, play));
    }
    internal bool HasAnimation(Entity2D entity) => IsOwnedAlive(entity) && _builtIns.HasAnimation(entity.Node);
    internal AnimationComponent2D GetAnimation(Entity2D entity) { var node = RequireSameEngine(entity); return new AnimationComponent2D(this, node, _builtIns.GetAnimation(node)); }
    internal bool RemoveAnimation(Entity2D entity) { EnsureSimulationOwner(); return _builtIns.RemoveAnimation(RequireSameEngine(entity)); }

    internal void AddCustomComponent<T>(Entity2D entity, T value) where T : struct { EnsureSimulationOwner(); Advanced.Components.Add(RequireSameEngine(entity), value); }
    internal void SetCustomComponent<T>(Entity2D entity, T value) where T : struct { EnsureSimulationOwner(); Advanced.Components.Set(RequireSameEngine(entity), value); }
    internal bool HasCustomComponent<T>(Entity2D entity) where T : struct => IsOwnedAlive(entity) && Advanced.Components.Has<T>(entity.Node);
    internal T GetCustomComponent<T>(Entity2D entity) where T : struct { EnsureSimulationOwner(); return Advanced.Components.Get<T>(RequireSameEngine(entity)); }
    internal bool RemoveCustomComponent<T>(Entity2D entity) where T : struct { EnsureSimulationOwner(); return Advanced.Components.Remove<T>(RequireSameEngine(entity)); }

    internal void SetPrimaryCamera(CameraComponent2D camera)
    {
        EnsureSimulationOwner();
        if (!ReferenceEquals(camera.Owner, this) || !camera.IsAlive) throw new InvalidOperationException("Camera component is stale or belongs to another engine.");
        Advanced.Scene.SetPrimaryCamera(camera.Value);
        EngineLog2D.Information("Engine.Camera", $"Primary camera changed to entity {camera.EntityNode}.");
    }

    internal void ResetPrimaryCamera()
    {
        _fallbackCamera = new Camera2D();
        Advanced.Scene.SetPrimaryCamera(_fallbackCamera);
    }

    internal EngineComponentRegistry2D BuiltIns => _builtIns;
    internal EngineTilemapBinding2D[] CaptureTilemapBindings() => _builtIns.CaptureTilemapBindings();
    internal int CopyTilemapBindings(ref EngineTilemapBinding2D[] destination) => _builtIns.CopyTilemapBindings(ref destination);
    internal long ComponentTopologyVersion => _builtIns.TopologyVersion;
    internal long TilemapTopologyVersion => _builtIns.TilemapTopologyVersion;
    internal int TilemapCount => _builtIns.TilemapCount;

    private int SynchronizeStableEntityIds()
    {
        var removed = 0;
        while (true)
        {
            var read = Advanced.World.ReadChanges(_stableIdentityChangeVersion, _stableIdentityChanges);
            if (read.HasGap)
            {
                // History gaps are rare. Reconcile only the identity table, never the whole component/render state.
                foreach (var stale in _stableEntityIds.Keys.Where(node => !Advanced.World.IsAlive(node)).ToArray())
                    if (_stableEntityIds.Remove(stale)) removed++;
                _stableIdentityChangeVersion = read.LatestVersion;
                return removed;
            }
            if (read.Count == 0)
            {
                _stableIdentityChangeVersion = read.LatestVersion;
                return removed;
            }
            for (var index = 0; index < read.Count; index++)
            {
                ref readonly var change = ref _stableIdentityChanges[index];
                if (change.Kind == WorldChangeKind2D.NodeDestroyed && _stableEntityIds.Remove(change.Node)) removed++;
            }
            _stableIdentityChangeVersion = _stableIdentityChanges[read.Count - 1].Version;
            if (_stableIdentityChangeVersion >= read.LatestVersion) return removed;
        }
    }

    internal StableEntityId2D GetStableEntityId(NodeHandle2D node)
    {
        EnsureSimulationOwner();
        if (!node.IsValid || !Advanced.World.IsAlive(node) || node == Advanced.World.Root) throw new InvalidOperationException($"Node {node} cannot have an application stable id.");
        if (_stableEntityIds.TryGetValue(node, out var id)) return id;
        id = StableEntityId2D.New();
        _stableEntityIds[node] = id;
        return id;
    }

    internal void AdoptStableEntityIds(IReadOnlyDictionary<string, NodeHandle2D> nodes, bool preserveSerializedIds)
    {
        foreach (var pair in nodes)
        {
            if (pair.Value == Advanced.World.Root || !pair.Value.IsValid) continue;
            _stableEntityIds[pair.Value] = preserveSerializedIds ? StableEntityId2D.Parse(pair.Key) : StableEntityId2D.New();
        }
        if (_stableEntityIds.Count > Advanced.World.ActiveNodeCount * 2 + 64)
        {
            foreach (var stale in _stableEntityIds.Keys.Where(node => !Advanced.World.IsAlive(node)).ToArray()) _stableEntityIds.Remove(stale);
        }
    }

    internal NodeHandle2D RequireSameEngine(Entity2D entity)
    {
        if (!ReferenceEquals(entity.Owner, this)) throw new ArgumentException("Entity belongs to another Engine2D instance.", nameof(entity));
        if (!entity.Node.IsValid || !Advanced.World.IsAlive(entity.Node)) throw new InvalidOperationException($"Entity {entity.Node} is stale.");
        return entity.Node;
    }

    internal void EnsureSimulationOwner()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var owner = Advanced.World.OwnerThreadId;
        if (owner != current)
            throw new InvalidOperationException(owner == 0
                ? $"Engine2D simulation stores are released. Thread {current} must call ClaimSimulationOwnership() before direct mutation."
                : $"Engine2D simulation is owned by thread {owner}; thread {current} must use Engine2D.Commands.Post for cross-thread authoring.");
        if (Advanced.Components.OwnerThreadId != current || Advanced.Sprites.OwnerThreadId != current || Advanced.Physics.OwnerThreadId != current)
            throw new InvalidOperationException("Engine2D simulation ownership unit is inconsistent across stores.");
    }

    internal void NotifyTilemapTopologyChanged() => TilemapTopologyChanged?.Invoke(this, EventArgs.Empty);

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;

        // PhysicsComponentSystem2D removes its bound bodies during disposal, so destruction must
        // happen on the same single-writer owner as normal simulation mutation. If a host has
        // released the ownership unit already, reclaim it locally. Disposing while another live
        // simulation thread owns the engine is a lifecycle error rather than a race we should hide.
        var currentThread = Environment.CurrentManagedThreadId;
        var ownerThread = Advanced.World.OwnerThreadId;
        if (ownerThread == 0)
        {
            ClaimSimulationOwnership();
        }
        else if (ownerThread != currentThread)
        {
            throw new InvalidOperationException(
                $"Engine2D is still owned by simulation thread {ownerThread}. Stop/dispose the simulation binding before disposing the engine from thread {currentThread}.");
        }

        EnsureSimulationOwner();
        _disposed = true;
        Updating = null;
        Updated = null;
        TilemapTopologyChanged = null;
        List<Exception>? disposalFailures = null;
        try { _extensions.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.PhysicsComponents.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.Physics.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.Sprites.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.Components.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.Assets.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        try { Advanced.Scene.Dispose(); } catch (Exception exception) { (disposalFailures ??= new()).Add(exception); }
        EngineLog2D.Information("Engine.Lifecycle", "Engine2D disposed on its simulation owner thread.");
        if (disposalFailures is { Count: > 0 }) throw new AggregateException("Engine2D disposal completed with extension/subsystem failures.", disposalFailures);
    }


    private static Engine2DOptions SnapshotOptions(Engine2DOptions source)
        => new()
        {
            InitialEntityCapacity = source.InitialEntityCapacity,
            ComponentChangeJournalCapacity = source.ComponentChangeJournalCapacity,
            MaximumPostedCommandsPerStep = source.MaximumPostedCommandsPerStep,
            MaximumQueuedCommands = source.MaximumQueuedCommands,
            SpriteRenderer = source.SpriteRenderer,
            RenderFeatureFactories = source.RenderFeatureFactories.ToArray(),
            ServiceRegistrations = source.ServiceRegistrations.ToArray(),
            SystemRegistrations = source.SystemRegistrations.ToArray(),
            AssetProviderRegistrations = source.AssetProviderRegistrations.ToArray(),
            AssetImporterRegistrations = source.AssetImporterRegistrations.ToArray(),
            SceneMigrationRegistrations = source.SceneMigrationRegistrations.ToArray(),
            SceneExtensionRegistrations = source.SceneExtensionRegistrations.ToArray(),
            ComponentRegistrations = source.ComponentRegistrations.ToArray(),
            Physics = new PhysicsWorldOptions2D
            {
                Gravity = source.Physics.Gravity,
                VelocityIterations = source.Physics.VelocityIterations,
                PositionIterations = source.Physics.PositionIterations,
                SleepLinearThreshold = source.Physics.SleepLinearThreshold,
                SleepAngularThreshold = source.Physics.SleepAngularThreshold,
                SleepSeconds = source.Physics.SleepSeconds,
                MaxTranslationPerStep = source.Physics.MaxTranslationPerStep,
                BroadPhaseFatMargin = source.Physics.BroadPhaseFatMargin,
                LinearSlop = source.Physics.LinearSlop,
                PositionCorrectionFactor = source.Physics.PositionCorrectionFactor,
                WarmStarting = source.Physics.WarmStarting,
                CcdIterations = source.Physics.CcdIterations,
                CcdSweepSamples = source.Physics.CcdSweepSamples,
                MaximumToiEventsPerStep = source.Physics.MaximumToiEventsPerStep
            }
        };

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    private static PhysicsComponentSynchronizationStatistics2D MergePhysicsComponentStatistics(
        in PhysicsComponentSynchronizationStatistics2D first,
        in PhysicsComponentSynchronizationStatistics2D second)
        => new(
            Math.Max(first.ComponentVersion, second.ComponentVersion),
            first.ChangeRecords + second.ChangeRecords,
            first.BodiesCreated + second.BodiesCreated,
            first.BodiesRecreated + second.BodiesRecreated,
            first.BodiesRemoved + second.BodiesRemoved,
            first.FullScan || second.FullScan,
            first.HistoryGap || second.HistoryGap);

    private bool IsOwnedAlive(Entity2D entity)
        => ReferenceEquals(entity.Owner, this) && entity.Node.IsValid && Advanced.World.IsAlive(entity.Node);

}
