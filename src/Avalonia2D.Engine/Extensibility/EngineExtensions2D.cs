using System.Text.Json.Nodes;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.Input;

namespace Avalonia2D.Engine;

/// <summary>Deterministic fixed-update insertion points for application/gameplay systems.</summary>
public enum EngineSystemUpdateStage2D : byte
{
    BeforeBuiltIns = 0,
    AfterPhysics = 1,
    AfterScene = 2,
    AfterPublish = 3
}

public readonly record struct EngineSystemInitializationContext2D(Engine2D Engine, EngineServices2D Services);

public readonly record struct EngineSystemUpdateContext2D(
    Engine2D Engine,
    EngineServices2D Services,
    EngineSystemUpdateStage2D Stage,
    double DeltaSeconds,
    long StepNumber,
    InputSnapshot2D Input);

/// <summary>
/// First-class deterministic simulation extension. Systems are created once per engine, sorted by stage/order,
/// and always updated on the simulation owner thread. They must not mutate render-thread state directly.
/// </summary>
public interface IEngineSystem2D : IDisposable
{
    EngineSystemUpdateStage2D Stage { get; }
    int Order { get; }
    void Initialize(in EngineSystemInitializationContext2D context);
    void Update(in EngineSystemUpdateContext2D context);
}

/// <summary>Convenience base class with no-op initialization/disposal.</summary>
public abstract class EngineSystem2D : IEngineSystem2D
{
    public virtual EngineSystemUpdateStage2D Stage => EngineSystemUpdateStage2D.BeforeBuiltIns;
    public virtual int Order => 0;
    public virtual void Initialize(in EngineSystemInitializationContext2D context) { }
    public abstract void Update(in EngineSystemUpdateContext2D context);
    public virtual void Dispose() { }
}

/// <summary>
/// Engine-lifetime service resolver. Registration is construction-time only; reads are allocation-free dictionary lookups.
/// Service objects are not a global locator and are scoped to one Engine2D instance.
/// </summary>
public sealed class EngineServices2D
{
    private readonly Dictionary<Type, object> _services = new();
    private bool _sealed;

    internal void Add(Type type, object value)
    {
        if (_sealed) throw new InvalidOperationException("Engine services are sealed after Engine2D construction.");
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(value);
        if (!type.IsInstanceOfType(value)) throw new InvalidOperationException($"Service factory returned '{value.GetType().FullName}' for '{type.FullName}'.");
        if (!_services.TryAdd(type, value)) throw new InvalidOperationException($"Service '{type.FullName}' is already registered.");
    }

    internal void Seal() => _sealed = true;

    public T GetRequired<T>() where T : class
        => _services.TryGetValue(typeof(T), out var value)
            ? (T)value
            : throw new InvalidOperationException($"Engine service '{typeof(T).FullName}' is not registered.");

    public bool TryGet<T>(out T? service) where T : class
    {
        if (_services.TryGetValue(typeof(T), out var value))
        {
            service = (T)value;
            return true;
        }
        service = null;
        return false;
    }

    public bool Contains<T>() where T : class => _services.ContainsKey(typeof(T));
}

/// <summary>
/// Versioned scene-level extension data for systems that cannot be represented as entity components.
/// Read performs parsing/validation before destructive scene replacement; Apply runs only after the base scene loaded.
/// </summary>
public interface IEngineSceneExtensionCodec2D
{
    string Key { get; }
    int CurrentVersion { get; }
    bool IncludeInPrefabs { get; }
    JsonNode? Write(Engine2D engine);
    object? Read(JsonNode? data, int storedVersion);
    void Apply(Engine2D engine, object? preparedState);
}

internal sealed record EngineServiceRegistration2D(Type ServiceType, Func<Engine2D, object> Factory, bool DisposeWithEngine);
internal sealed record EngineSystemRegistration2D(Func<IEngineSystem2D> Factory);
internal sealed record EngineAssetProviderRegistration2D(Func<Engine2D, IAssetProvider2D> Factory, bool Prepend, bool DisposeWithEngine);
internal sealed record EngineAssetImporterRegistration2D(Func<Engine2D, IAssetImporter2D> Factory);
internal sealed record EngineSceneMigrationRegistration2D(Func<IEngineSceneMigration2D> Factory);
internal sealed record EngineSceneExtensionRegistration2D(Func<IEngineSceneExtensionCodec2D> Factory);
internal sealed record EngineComponentRegistration2D(Action<ComponentWorld2D> Register);

internal sealed class EngineExtensionHost2D : IDisposable
{
    private readonly Engine2D _engine;
    private readonly EngineServices2D _services;
    private readonly List<IEngineSystem2D> _systems = new();
    private readonly List<IDisposable> _ownedDisposables = new();
    private readonly HashSet<object> _ownedDisposableSet = new(ReferenceEqualityComparer.Instance);
    private bool _disposed;

    public EngineExtensionHost2D(Engine2D engine, Engine2DOptions options, EngineServices2D services)
    {
        _engine = engine;
        _services = services;
        try
        {
            // Services are available to every later factory and system initialization.
            foreach (var registration in options.ServiceRegistrations)
            {
                var value = registration.Factory(engine) ?? throw new InvalidOperationException($"Service factory for '{registration.ServiceType.FullName}' returned null.");
                services.Add(registration.ServiceType, value);
                if (registration.DisposeWithEngine && value is IDisposable disposable) Own(disposable);
            }
            services.Seal();

            foreach (var registration in options.ComponentRegistrations) registration.Register(engine.Advanced.Components);

            foreach (var registration in options.AssetProviderRegistrations)
            {
                var provider = registration.Factory(engine) ?? throw new InvalidOperationException("Asset provider factory returned null.");
                engine.Assets.AddProvider(provider, registration.Prepend);
                if (registration.DisposeWithEngine && provider is IDisposable disposable) Own(disposable);
            }
            foreach (var registration in options.AssetImporterRegistrations)
            {
                var importer = registration.Factory(engine) ?? throw new InvalidOperationException("Asset importer factory returned null.");
                engine.Assets.RegisterImporter(importer);
            }
            foreach (var registration in options.SceneMigrationRegistrations)
                engine.SceneSerializer.Migrations.Register(registration.Factory() ?? throw new InvalidOperationException("Engine scene migration factory returned null."));
            foreach (var registration in options.SceneExtensionRegistrations)
                engine.SceneSerializer.RegisterExtensionCodec(registration.Factory() ?? throw new InvalidOperationException("Engine scene extension factory returned null."));

            var systemTypes = new HashSet<Type>();
            foreach (var registration in options.SystemRegistrations)
            {
                var system = registration.Factory() ?? throw new InvalidOperationException("Engine system factory returned null.");
                if (!Enum.IsDefined(system.Stage)) throw new InvalidOperationException($"System '{system.GetType().FullName}' returned invalid stage '{system.Stage}'.");
                if (!systemTypes.Add(system.GetType())) throw new InvalidOperationException($"System type '{system.GetType().FullName}' is registered more than once. Use one composite system when ordering within the same type matters.");
                _systems.Add(system);
            }
            _systems.Sort(static (a, b) =>
            {
                var stage = a.Stage.CompareTo(b.Stage);
                if (stage != 0) return stage;
                var order = a.Order.CompareTo(b.Order);
                if (order != 0) return order;
                return string.CompareOrdinal(a.GetType().FullName, b.GetType().FullName);
            });

            var context = new EngineSystemInitializationContext2D(engine, services);
            for (var index = 0; index < _systems.Count; index++) _systems[index].Initialize(context);
        }
        catch
        {
            DisposeConstructionFailure();
            throw;
        }
    }

    public int SystemCount => _systems.Count;

    public void Update(EngineSystemUpdateStage2D stage, double deltaSeconds, long stepNumber, InputSnapshot2D input)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var context = new EngineSystemUpdateContext2D(_engine, _services, stage, deltaSeconds, stepNumber, input);
        for (var index = 0; index < _systems.Count; index++)
        {
            var system = _systems[index];
            if (system.Stage < stage) continue;
            if (system.Stage > stage) break;
            system.Update(context);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? failures = null;
        for (var index = _systems.Count - 1; index >= 0; index--)
        {
            try { _systems[index].Dispose(); }
            catch (Exception exception) { (failures ??= new()).Add(exception); }
        }
        _systems.Clear();
        for (var index = _ownedDisposables.Count - 1; index >= 0; index--)
        {
            try { _ownedDisposables[index].Dispose(); }
            catch (Exception exception) { (failures ??= new()).Add(exception); }
        }
        _ownedDisposables.Clear();
        _ownedDisposableSet.Clear();
        if (failures is { Count: > 0 }) throw new AggregateException("One or more engine extensions failed to dispose.", failures);
    }

    private void Own(IDisposable value)
    {
        if (_ownedDisposableSet.Add(value)) _ownedDisposables.Add(value);
    }

    private void DisposeConstructionFailure()
    {
        for (var index = _systems.Count - 1; index >= 0; index--)
            try { _systems[index].Dispose(); } catch { }
        _systems.Clear();
        for (var index = _ownedDisposables.Count - 1; index >= 0; index--)
            try { _ownedDisposables[index].Dispose(); } catch { }
        _ownedDisposables.Clear();
        _ownedDisposableSet.Clear();
    }
}
