using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia2D.Avalonia.Scheduling;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Core.Timing;
using Avalonia2D.Editor.Tooling;
using Avalonia2D.Engine;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene.Composition;

namespace Avalonia2D.Tests;

public sealed class Stage109110ApiProductionTests
{
    [Fact]
    public void BuilderRegistersEngineScopedServicesSystemsAndSerializableComponents()
    {
        var counter = new CounterService();
        var system = new CounterSystem();
        var codec = new ComponentCodec2D<HealthComponent>(
            new ComponentTypeId2D("game.health"),
            1,
            static (writer, value) =>
            {
                writer.WriteStartObject();
                writer.WriteNumber("value", value.Value);
                writer.WriteEndObject();
            },
            static (element, version) => version == 1
                ? new HealthComponent(element.GetProperty("value").GetInt32())
                : throw new InvalidDataException($"Unsupported health version {version}."));

        using var engine = Engine2D.CreateBuilder()
            .AddService<CounterService>(_ => counter, disposeWithEngine: false)
            .AddSystem(() => system)
            .AddComponent<HealthComponent>(codec)
            .Build();

        Assert.Same(counter, engine.Services.GetRequired<CounterService>());
        Assert.Equal(1, engine.RegisteredSystemCount);
        var entity = engine.CreateEntity("custom-component");
        entity.Add(new HealthComponent(73));
        engine.Step(1d / 60d);

        Assert.Equal(1, system.Initialized);
        Assert.Equal(1, system.Updates);
        Assert.Equal(1, counter.Value);

        using var stream = new MemoryStream();
        engine.Save(stream, false);
        entity.Set(new HealthComponent(1));
        stream.Position = 0;
        var loaded = engine.Load(stream);
        var loadedEntity = engine.ResolveEntity(loaded.NodesByStableId[entity.StableId.ToString()]);
        Assert.Equal(73, loadedEntity.Get<HealthComponent>().Value);
    }

    [Fact]
    public async Task BuilderRegistersAssetProviderAndImporterWithoutGlobalState()
    {
        var provider = new MemoryAssetProvider2D();
        var key = new ResourceKey2D("stage109/data.bin");
        provider.Set(key, [10, 20, 30]);
        using var engine = Engine2D.CreateBuilder()
            .AddAssetProvider(_ => provider, disposeWithEngine: false)
            .AddAssetImporter(_ => new ByteCountImporter())
            .Build();

        var handle = await engine.Assets.LoadAsync<ByteCountAsset>(key);
        Assert.Equal(3, engine.Assets.Get(handle).Count);
        engine.Assets.Release(handle);
    }

    [Fact]
    public void SceneExtensionIsVersionedPreflightedAndRoundTrips()
    {
        var state = new SceneStateService { Score = 42 };
        using var engine = Engine2D.CreateBuilder()
            .AddService<SceneStateService>(_ => state, disposeWithEngine: false)
            .AddSceneExtension(static () => new ScoreSceneExtension())
            .Build();
        var entity = engine.CreateEntity("root");
        _ = entity.StableId;

        using var stream = new MemoryStream();
        engine.Save(stream, false);
        var json = JsonNode.Parse(stream.ToArray())!.AsObject();
        Assert.Equal(EngineSceneSerializer2D.CurrentVersion, json["version"]!.GetValue<int>());
        Assert.Equal(42, json["extensions"]!["game.score"]!["data"]!["score"]!.GetValue<int>());

        state.Score = 0;
        stream.Position = 0;
        engine.Load(stream);
        Assert.Equal(42, state.Score);
    }

    [Fact]
    public void PrefabPersistsOnlyExtensionsThatExplicitlyOptIn()
    {
        using var engine = Engine2D.CreateBuilder()
            .AddSceneExtension(static () => new ConstantSceneExtension("included", includeInPrefabs: true))
            .AddSceneExtension(static () => new ConstantSceneExtension("scene-only", includeInPrefabs: false))
            .Build();
        var prefab = engine.CapturePrefab(engine.CreateEntity("prefab-root"));
        Assert.Equal(EngineSceneSerializer2D.CurrentVersion, prefab.FormatVersion);
        Assert.True(prefab.TemplateRootId.IsValid);
        using var stream = new MemoryStream();
        prefab.Save(stream);
        var root = JsonNode.Parse(stream.ToArray())!.AsObject();
        var extensions = root["extensions"]!.AsObject();
        Assert.True(extensions.ContainsKey("included"));
        Assert.False(extensions.ContainsKey("scene-only"));
    }

    [Fact]
    public void EditorExtensionsParticipateInSceneValidationAndInspectorCreation()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.CreateEntity("editor-target");
        engine.Advanced.World.PublishSnapshot();
        var session = new EditorSession2D(engine);
        session.Extensions.Register(new TestEditorExtension());

        Assert.Contains(session.ValidateScene(), static issue => issue.Code == "stage109-extension");
        Assert.Equal("inspector", session.Extensions.CreateInspectorModel(session, entity.Node, "stage109"));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(165)]
    [InlineData(240)]
    public void ProductionBudgetProfilesExistForEveryAcceptanceRefreshRate(int refreshRate)
    {
        var baseline = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites100K);
        var scaled = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites100K, refreshRate);
        Assert.True(scaled.FrameBudget.CpuP95Milliseconds <= baseline.FrameBudget.CpuP95Milliseconds + double.Epsilon);
        Assert.True(scaled.MaximumLatenessMilliseconds <= baseline.MaximumLatenessMilliseconds + double.Epsilon);
    }

    [Fact]
    public void ProductionAcceptanceMatrixRejectsMissingEvidenceAndPassesOnlyCompleteDesktopAndBrowserTargets()
    {
        var incomplete = new ProductionAcceptanceMatrixReport2D([PassingEvidence("Windows", "OpenGL", "GPU", ProductionWorkload2D.Sprites10K, 60)]);
        Assert.False(incomplete.Passed);
        Assert.NotEmpty(incomplete.MissingRequirements);

        var runs = new List<ProductionRunEvidence2D>();
        AddCompleteTarget(runs, "Windows 11", "OpenGL", "desktop-gpu");
        AddCompleteTarget(runs, "Browser", "WebGl2", "browser-gpu");
        var complete = new ProductionAcceptanceMatrixReport2D(runs);
        Assert.Empty(complete.MissingRequirements);
        Assert.True(complete.Passed);
    }

    [Fact]
    public void ContextLossEvidenceRequiresObservedContextGenerationChange()
    {
        var baseline = PassingEvidence("Browser", "WebGl2", "gpu", ProductionWorkload2D.Sprites10K, 60,
            ProductionAcceptanceScenario2D.ContextLossRestore);
        var missingGeneration = baseline with
        {
            RequiredRecoveryObserved = true,
            Pipeline = baseline.Pipeline with { ContextGenerationChanges = 0 }
        };
        Assert.False(missingGeneration.Passed);
        var observed = missingGeneration with { Pipeline = missingGeneration.Pipeline with { ContextGenerationChanges = 1 } };
        Assert.True(observed.Passed);
    }

    [Fact]
    public void PresentationFeedbackReportsObservedJitterWithoutResettingDeadlineCadence()
    {
        var clock = new ManualClock { Frequency = 1_000_000, Timestamp = 1_000 };
        var scheduler = new RenderSurfaceScheduler2D(clock) { TargetFramesPerSecond = 100d, Mode = RenderFramePacingMode2D.PresentationFeedback };
        Assert.True(scheduler.ShouldRequestFrame());
        scheduler.NotifyPresented();
        clock.Timestamp += 10_000;
        Assert.True(scheduler.ShouldRequestFrame());
        scheduler.NotifyPresented();
        var statistics = scheduler.CaptureStatistics();
        Assert.Equal(2, statistics.ObservedPresentations);
        Assert.Equal(0d, statistics.AveragePresentationJitterMilliseconds);
        Assert.Equal(RenderFramePacingMode2D.PresentationFeedback, statistics.Mode);
    }

#if !BROWSER
    [Fact]
    public void AsyncFileLogSinkDrainsWithoutSynchronousAutoFlushContract()
    {
        var path = Path.Combine(Path.GetTempPath(), $"avalonia2d-stage109-{Guid.NewGuid():N}.jsonl");
        try
        {
            using (var sink = new FileEngineLogSink2D(path, 64))
            {
                for (var index = 0; index < 32; index++)
                    sink.Write(EngineLogEntry2D.Create(EngineLogLevel2D.Information, "test", $"entry-{index}"));
                Assert.Null(sink.WorkerFailure);
            }
            Assert.Equal(32, File.ReadLines(path).Count());
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
#endif

    private static void AddCompleteTarget(List<ProductionRunEvidence2D> runs, string platform, string backend, string device)
    {
        foreach (var workload in Enum.GetValues<ProductionWorkload2D>())
            foreach (var refreshRate in ProductionRefreshRates2D.Required)
                runs.Add(PassingEvidence(platform, backend, device, workload, refreshRate));
        foreach (var scenario in Enum.GetValues<ProductionAcceptanceScenario2D>())
        {
            if (scenario == ProductionAcceptanceScenario2D.SteadyState) continue;
            runs.Add(PassingEvidence(platform, backend, device, ProductionWorkload2D.Sprites10K, 60, scenario));
        }
    }

    private static ProductionRunEvidence2D PassingEvidence(
        string platform,
        string backend,
        string device,
        ProductionWorkload2D workload,
        int refreshRate,
        ProductionAcceptanceScenario2D scenario = ProductionAcceptanceScenario2D.SteadyState)
    {
        var profile = ProductionPerformanceProfiles2D.Get(workload, refreshRate);
        var gpuRequired = double.IsFinite(profile.FrameBudget.GpuP95Milliseconds);
        var capturedFrames = scenario == ProductionAcceptanceScenario2D.LongSoak ? 36_000 : 600;
        var frames = new FrameProfileSummary2D(
            capturedFrames, 0.1, 0.1, 0.1, 0.1,
            gpuRequired ? 0.1 : double.NaN,
            gpuRequired ? 0.1 : double.NaN,
            gpuRequired ? 0.1 : double.NaN,
            gpuRequired ? 0.1 : double.NaN,
            0, 1, 8, gpuRequired ? capturedFrames : 0);
        var isWebGl = platform.Contains("Browser", StringComparison.OrdinalIgnoreCase) && backend.Contains("WebGl", StringComparison.OrdinalIgnoreCase);
        return new ProductionRunEvidence2D
        {
            EngineVersion = "0.1.0-alpha.10.10",
            Platform = platform,
            Backend = backend,
            Device = device,
            Workload = workload,
            Scenario = scenario,
            TargetFramesPerSecond = refreshRate,
            Observation = new ProductionPerformanceObservation2D(frames, 1, 1, new ProductionFramePacingObservation2D(capturedFrames, 0, 0)),
            Pipeline = new ProductionPipelineTelemetry2D(
                0, isWebGl ? 4096 : 0, isWebGl ? 0.02 : 0, isWebGl ? 0.03 : 0,
                1, 0, 0, 0, 0, isWebGl ? 512 : 0, scenario == ProductionAcceptanceScenario2D.ContextLossRestore ? 1 : 0),
            CapturedFrames = capturedFrames,
            WarmupFrames = 120,
            CompletedWithoutRuntimeFault = true,
            RequiredRecoveryObserved = scenario == ProductionAcceptanceScenario2D.ContextLossRestore,
            LifecycleEventCount = scenario switch
            {
                ProductionAcceptanceScenario2D.Resize => 1,
                ProductionAcceptanceScenario2D.ContextLossRestore => 1,
                ProductionAcceptanceScenario2D.HotReload => 1,
                ProductionAcceptanceScenario2D.VisibilitySuspendResume => 2,
                ProductionAcceptanceScenario2D.InputStress => 100,
                _ => 0
            }
        };
    }

    private readonly record struct HealthComponent(int Value);

    private sealed class CounterService { public int Value; }
    private sealed class CounterSystem : EngineSystem2D
    {
        public int Initialized;
        public int Updates;
        private CounterService? _counter;
        public override EngineSystemUpdateStage2D Stage => EngineSystemUpdateStage2D.BeforeBuiltIns;
        public override void Initialize(in EngineSystemInitializationContext2D context)
        {
            Initialized++;
            _counter = context.Services.GetRequired<CounterService>();
        }
        public override void Update(in EngineSystemUpdateContext2D context)
        {
            Updates++;
            _counter!.Value++;
        }
    }

    private sealed record ByteCountAsset(int Count);
    private sealed class ByteCountImporter : AssetImporter2D<ByteCountAsset>
    {
        public override bool CanImport(in AssetSource2D source) => true;
        public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(AssetImportResult2D.From(new ByteCountAsset(source.Bytes.Length), sizeof(int)));
    }

    private sealed class SceneStateService { public int Score; }
    private sealed class ScoreSceneExtension : IEngineSceneExtensionCodec2D
    {
        public string Key => "game.score";
        public int CurrentVersion => 1;
        public bool IncludeInPrefabs => false;
        public JsonNode Write(Engine2D engine) => new JsonObject { ["score"] = engine.Services.GetRequired<SceneStateService>().Score };
        public object Read(JsonNode? data, int storedVersion)
        {
            if (storedVersion != 1 || data is not JsonObject value || value["score"] is null) throw new InvalidDataException("Invalid score extension.");
            return value["score"]!.GetValue<int>();
        }
        public void Apply(Engine2D engine, object? preparedState) => engine.Services.GetRequired<SceneStateService>().Score = (int)preparedState!;
    }

    private sealed class ConstantSceneExtension(string key, bool includeInPrefabs) : IEngineSceneExtensionCodec2D
    {
        public string Key => key;
        public int CurrentVersion => 1;
        public bool IncludeInPrefabs => includeInPrefabs;
        public JsonNode Write(Engine2D engine) => JsonValue.Create(1)!;
        public object? Read(JsonNode? data, int storedVersion) => data?.GetValue<int>();
        public void Apply(Engine2D engine, object? preparedState) { }
    }

    private sealed class TestEditorExtension : IEditorExtension2D
    {
        public string Id => "stage109";
        public IEnumerable<EditorSceneValidationIssue2D> ValidateScene(EditorSession2D session)
        {
            yield return new EditorSceneValidationIssue2D("stage109-extension", "extension ran", default, false);
        }
        public object? CreateInspectorModel(EditorSession2D session, Entity2D entity) => "inspector";
    }

    private sealed class ManualClock : IEngineClock2D
    {
        public long Timestamp { get; set; }
        public long Frequency { get; set; }
    }
}
