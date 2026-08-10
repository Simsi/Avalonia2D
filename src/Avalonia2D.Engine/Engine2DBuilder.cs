using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.Composition;

namespace Avalonia2D.Engine;

/// <summary>
/// Fluent construction API. Runtime mutation is intentionally not configured here: simulation state
/// has one owner thread and is mutated through Engine2D/Entity2D after Build().
/// </summary>
public sealed class Engine2DBuilder
{
    private int _initialEntityCapacity = 1024;
    private int _componentJournalCapacity = 4096;
    private int _maximumPostedCommandsPerStep = 4096;
    private int _maximumQueuedCommands = 65_536;
    private PhysicsWorldOptions2D _physics = new();
    private SpriteRendererOptions2D _spriteRenderer = new();
    private readonly List<Func<RenderFeature2D>> _renderFeatureFactories = new();
    private readonly List<EngineServiceRegistration2D> _serviceRegistrations = new();
    private readonly List<EngineSystemRegistration2D> _systemRegistrations = new();
    private readonly List<EngineAssetProviderRegistration2D> _assetProviderRegistrations = new();
    private readonly List<EngineAssetImporterRegistration2D> _assetImporterRegistrations = new();
    private readonly List<EngineSceneMigrationRegistration2D> _sceneMigrationRegistrations = new();
    private readonly List<EngineSceneExtensionRegistration2D> _sceneExtensionRegistrations = new();
    private readonly List<EngineComponentRegistration2D> _componentRegistrations = new();
    private readonly HashSet<Type> _serviceTypes = new();
    private readonly HashSet<Type> _componentTypes = new();

    public Engine2DBuilder WithInitialCapacity(int capacity)
    {
        _initialEntityCapacity = capacity;
        return this;
    }

    public Engine2DBuilder WithComponentChangeJournalCapacity(int capacity)
    {
        _componentJournalCapacity = capacity;
        return this;
    }

    public Engine2DBuilder WithMaximumPostedCommandsPerStep(int maximum)
    {
        _maximumPostedCommandsPerStep = maximum;
        return this;
    }

    public Engine2DBuilder WithMaximumQueuedCommands(int maximum)
    {
        _maximumQueuedCommands = maximum;
        return this;
    }

    public Engine2DBuilder WithPhysics(PhysicsWorldOptions2D options)
    {
        _physics = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    public Engine2DBuilder WithSpriteRenderer(SpriteRendererOptions2D options)
    {
        _spriteRenderer = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    /// <summary>Registers an advanced GPU draw producer. The factory is invoked once per EngineRenderer2D.</summary>
    public Engine2DBuilder AddRenderFeature(Func<RenderFeature2D> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _renderFeatureFactories.Add(factory);
        return this;
    }

    /// <summary>Registers an engine-lifetime application service. Services are constructed before systems/importers.</summary>
    public Engine2DBuilder AddService<TService>(Func<Engine2D, TService> factory, bool disposeWithEngine = true) where TService : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (!_serviceTypes.Add(typeof(TService))) throw new InvalidOperationException($"Service '{typeof(TService).FullName}' is already registered.");
        _serviceRegistrations.Add(new EngineServiceRegistration2D(typeof(TService), engine => factory(engine), disposeWithEngine));
        return this;
    }

    /// <summary>Registers a deterministic simulation system. A fresh instance is created for each Engine2D.</summary>
    public Engine2DBuilder AddSystem(Func<IEngineSystem2D> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _systemRegistrations.Add(new EngineSystemRegistration2D(factory));
        return this;
    }

    public Engine2DBuilder AddSystem<TSystem>() where TSystem : IEngineSystem2D, new()
        => AddSystem(static () => new TSystem());

    /// <summary>Registers a provider directly into the engine-owned AssetManager2D during construction.</summary>
    public Engine2DBuilder AddAssetProvider(Func<Engine2D, IAssetProvider2D> factory, bool prepend = false, bool disposeWithEngine = true)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _assetProviderRegistrations.Add(new EngineAssetProviderRegistration2D(factory, prepend, disposeWithEngine));
        return this;
    }

    /// <summary>Registers an asset importer directly into the engine-owned AssetManager2D during construction.</summary>
    public Engine2DBuilder AddAssetImporter(Func<Engine2D, IAssetImporter2D> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _assetImporterRegistrations.Add(new EngineAssetImporterRegistration2D(factory));
        return this;
    }

    /// <summary>Registers a serializable ECS component with generic type inference from its codec.</summary>
    public Engine2DBuilder AddComponent<T>(ComponentCodec2D<T> codec) where T : struct
    {
        ArgumentNullException.ThrowIfNull(codec);
        return AddComponent<T>((IComponentCodec2D)codec);
    }

    /// <summary>Registers an ECS component store and optional versioned serialization codec.</summary>
    public Engine2DBuilder AddComponent<T>(IComponentCodec2D? codec = null) where T : struct
    {
        if (!_componentTypes.Add(typeof(T))) throw new InvalidOperationException($"Component '{typeof(T).FullName}' is already registered through the builder.");
        if (codec is not null && codec.ComponentType != typeof(T)) throw new ArgumentException("Codec component type does not match the registered component.", nameof(codec));
        _componentRegistrations.Add(new EngineComponentRegistration2D(world => world.Register<T>(codec)));
        return this;
    }

    /// <summary>Registers a one-version-at-a-time EngineScene migration.</summary>
    public Engine2DBuilder AddSceneMigration(Func<IEngineSceneMigration2D> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _sceneMigrationRegistrations.Add(new EngineSceneMigrationRegistration2D(factory));
        return this;
    }

    /// <summary>Registers versioned scene-level extension state with destructive-load preflight.</summary>
    public Engine2DBuilder AddSceneExtension(Func<IEngineSceneExtensionCodec2D> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _sceneExtensionRegistrations.Add(new EngineSceneExtensionRegistration2D(factory));
        return this;
    }

    public Engine2D Build()
        => new(new Engine2DOptions
        {
            InitialEntityCapacity = _initialEntityCapacity,
            ComponentChangeJournalCapacity = _componentJournalCapacity,
            MaximumPostedCommandsPerStep = _maximumPostedCommandsPerStep,
            MaximumQueuedCommands = _maximumQueuedCommands,
            Physics = _physics,
            SpriteRenderer = _spriteRenderer,
            RenderFeatureFactories = _renderFeatureFactories.ToArray(),
            ServiceRegistrations = _serviceRegistrations.ToArray(),
            SystemRegistrations = _systemRegistrations.ToArray(),
            AssetProviderRegistrations = _assetProviderRegistrations.ToArray(),
            AssetImporterRegistrations = _assetImporterRegistrations.ToArray(),
            SceneMigrationRegistrations = _sceneMigrationRegistrations.ToArray(),
            SceneExtensionRegistrations = _sceneExtensionRegistrations.ToArray(),
            ComponentRegistrations = _componentRegistrations.ToArray()
        });
}
