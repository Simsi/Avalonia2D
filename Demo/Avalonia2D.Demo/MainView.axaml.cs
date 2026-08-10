using System.Numerics;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia2D.Avalonia.Controls;
using Avalonia2D.Avalonia.Scheduling;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Core.Hosting;
using Avalonia2D.Demo.Scenes;
using Avalonia2D.Engine;
using Avalonia2D.Engine.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Picking;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene;

namespace Avalonia2D.Demo;

public partial class MainView : UserControl, IDisposable
{
    private readonly IDemoScene2D[] _scenes = [new RetainedDirtyRangesDemo2D(), new NodeAttachedIncrementalDemo2D(), new ExplicitReorderableDemo2D(), new MultipleCamerasTargetsDemo2D(), new BlendModesSrgbDemo2D(), new AssetStreamingHotReloadDemo2D(), new MassiveTilemapPickingDemo2D(), new GpuTextVectorClippingDemo2D(), new AnimationGpuParticlesDemo2D(), new LightingPostFxDemo2D(), new PhysicsComponentsSerializationDemo2D(), new UnifiedEngineLayersDemo2D()];
    private readonly Scene2D _engineScene;
    private readonly Stage6RetainedDemo2D _spriteDemo;
    private readonly Stage66SystemsDemo2D _systemsDemo;
    private readonly Stage68SystemsDemo2D _stage68Demo;
    private readonly Stage70SystemsDemo2D _stage70Demo;
    private readonly Stage101102UnifiedEngineDemo2D _stage10Demo;
    private readonly SpritePointerRouter2D _pointerRouter = new();
    private readonly FrameProfiler2D _frameProfiler = new(600);
    private readonly PerformanceObservatory2D _performanceObservatory = new(2400);
    private readonly RuntimeHealthMonitor2D _runtimeHealth = new();
    private FrameProfileSummary2D _lastProfileSummary;
    private RhiResourceRegistrySnapshot2D _lastRegistrySnapshot;
    private volatile IDemoScene2D _scene;
    private long _lastStepNumber;
    private bool _simulationOwnershipClaimed;
    private bool _disposed;
    private string _lastInteraction = "none";
    private static readonly int[] WorkloadCounts = [10_000, 100_000, 1_000_000];
    private static readonly int[] DirtyCounts = [0, 100, 1_000, 10_000, 50_000, 100_000];
    private static readonly int[] SimulationRates = [60, 120, 240];
    private static readonly int[] RenderRates = [30, 60, 120, 144, 165, 240];
    private static readonly ProductionWorkload2D[] AcceptanceWorkloads = Enum.GetValues<ProductionWorkload2D>();
    private static readonly ProductionAcceptanceScenario2D[] AcceptanceScenarios = Enum.GetValues<ProductionAcceptanceScenario2D>();
    private static readonly int[] AcceptanceRates = ProductionRefreshRates2D.Required.ToArray();
    private const string EngineVersion = "0.1.0-alpha.11.8.1";
    // Stage 10.10 production-evidence contracts remain active historical regression gates under the Stage 11 successor.
    private ProductionAcceptanceSession2D? _acceptanceSession;
    private ProductionRunEvidence2D? _lastAcceptanceEvidence;
    private bool _acceptanceLifecycleActionTriggered;

    public MainView()
    {
        InitializeComponent();
        _engineScene = new Scene2D(initialNodeCapacity: 64);
        _spriteDemo = new Stage6RetainedDemo2D(_engineScene, GpuSurface.Surface.Resources);
        _systemsDemo = new Stage66SystemsDemo2D(_engineScene, _spriteDemo, GpuSurface.Surface.Resources);
        _stage68Demo = new Stage68SystemsDemo2D(_engineScene, GpuSurface.Surface.Resources, _spriteDemo.Renderer.Textures);
        _stage70Demo = new Stage70SystemsDemo2D(_engineScene, GpuSurface.Surface.Resources);
        _stage10Demo = new Stage101102UnifiedEngineDemo2D(GpuSurface.Surface.Resources);
        _lastRegistrySnapshot = GpuSurface.Surface.Resources.CaptureStatistics();
        GpuSurface.Surface.FrameSource = _spriteDemo.Renderer;
        _scene = _scenes[0];
        _spriteDemo.Mode = _scene.Mode;
        ScenePicker.ItemsSource = _scenes.Select(static scene => scene.Name).ToArray();
        ScenePicker.SelectedIndex = 0;
        WorkloadPicker.ItemsSource = WorkloadCounts.Select(static count => $"{count:N0} sprites").ToArray();
        WorkloadPicker.SelectedIndex = 1;
        DirtyPicker.ItemsSource = DirtyCounts.Select(static count => $"{count:N0} GPU-animated sprites").ToArray();
        DirtyPicker.SelectedIndex = 2;
        SimulationRatePicker.ItemsSource = SimulationRates.Select(static hz => $"Simulation {hz} Hz").ToArray();
        SimulationRatePicker.SelectedIndex = 1;
        RenderRatePicker.ItemsSource = RenderRates.Select(static hz => $"Rendering {hz} FPS").ToArray();
        RenderRatePicker.SelectedIndex = 1;
        AcceptanceWorkloadPicker.ItemsSource = AcceptanceWorkloads.Select(static workload => workload.ToString()).ToArray();
        AcceptanceWorkloadPicker.SelectedIndex = Array.IndexOf(AcceptanceWorkloads, ProductionWorkload2D.Sprites100K);
        AcceptanceRatePicker.ItemsSource = AcceptanceRates.Select(static hz => $"{hz} Hz").ToArray();
        AcceptanceRatePicker.SelectedIndex = 0;
        AcceptanceScenarioPicker.ItemsSource = AcceptanceScenarios.Select(static scenario => scenario.ToString()).ToArray();
        AcceptanceScenarioPicker.SelectedIndex = 0;
        AcceptanceStatusText.Text = "No Stage 11 hardware evidence captured yet.";
        AnimationToggle.IsChecked = true;
        SceneDescriptionText.Text = _scene.Description;
        GpuSurface.FrameRendered += OnFrameRendered;
        Loaded += OnLoaded;
        _pointerRouter.Interaction += OnSpriteInteraction;
        GpuSurface.Simulation.FixedUpdatesPerSecond = 120d;
        GpuSurface.Simulation.MaximumCatchUpSteps = 4;
        GpuSurface.Simulation.FixedUpdate += OnFixedUpdate;
        GpuSurface.Simulation.ExecutionEnding += OnSimulationExecutionEnding;
        _engineScene.World.ReleaseOwnership();
        _spriteDemo.Sprites.ReleaseOwnership();
        _stage70Demo.Components.ReleaseOwnership();
        _stage70Demo.Physics.ReleaseOwnership();
        EngineLog2D.Information("Demo", "Released World2D/SpriteStore2D/ComponentWorld2D/PhysicsWorld2D ownership for the simulation worker.");
    }

    private void OnSimulationExecutionEnding(object? sender, EventArgs e)
    {
        if (!_simulationOwnershipClaimed) return;
        // The execution-ending callback runs on the current simulation owner. Drain cross-thread
        // authoring queues before releasing World2D, which intentionally rejects a handoff with
        // pending commands. This keeps detach/reattach from stranding ownership on the old worker.
        var worldFlush = _engineScene.World.FlushCommands();
        var spriteFlush = _spriteDemo.Sprites.FlushCommands();
        if (worldFlush.Rejected != 0 || spriteFlush.Rejected != 0)
            EngineLog2D.Warning("Demo", $"Simulation shutdown command flush rejected world={worldFlush.Rejected}, sprites={spriteFlush.Rejected} commands.");
        _engineScene.World.ReleaseOwnership();
        _spriteDemo.Sprites.ReleaseOwnership();
        _stage70Demo.Components.ReleaseOwnership();
        _stage70Demo.Physics.ReleaseOwnership();
        _stage10Demo.ReleaseSimulationOwnership();
        _simulationOwnershipClaimed = false;
        EngineLog2D.Information("Demo", $"Simulation ownership released on thread {Environment.CurrentManagedThreadId} for safe restart/reattach.");
    }

    private void OnFixedUpdate(object? sender, Avalonia2D.Core.Hosting.FixedUpdateEventArgs2D e)
    {
        if (!_simulationOwnershipClaimed)
        {
            _engineScene.World.ClaimOwnership();
            _spriteDemo.Sprites.ClaimOwnership();
            _stage70Demo.Components.ClaimOwnership();
            _stage70Demo.Physics.ClaimOwnership();
            _simulationOwnershipClaimed = true;
            EngineLog2D.Information("Demo", $"Simulation ownership claimed on thread {Environment.CurrentManagedThreadId}.");
        }
        var input = GpuSurface.InputSnapshot;
        var viewport = GpuSurface.LogicalViewportSize;
        var systemScene = IsSystemScene(_scene.Mode);
        var stage68Scene = IsStage68Scene(_scene.Mode);
        var stage70Scene = IsStage70Scene(_scene.Mode);
        var stage10Scene = IsStage10UnifiedScene(_scene.Mode);
        if (stage10Scene)
        {
            _stage10Demo.Update(e.DeltaSeconds, input);
            Volatile.Write(ref _lastStepNumber, _stage10Demo.StepNumber);
            return;
        }
        _spriteDemo.UpdateInteractiveCamera(input, e.DeltaSeconds, viewport, systemScene || stage68Scene || stage70Scene || stage10Scene ? _engineScene.Camera : null);
        var view = (systemScene || stage68Scene || stage70Scene || stage10Scene ? _engineScene.Camera : _spriteDemo.InteractiveCamera).CreateView(viewport);
        if (systemScene)
        {
            for (var i = 0; i < input.Pointers.Count; i++)
            {
                var pointer = input.Pointers[i];
                if ((pointer.Pressed & Avalonia2D.Scene.Input.PointerButtons2D.Left) == 0) continue;
                var world = view.LogicalToWorldPoint(pointer.LogicalPosition);
                Volatile.Write(ref _lastInteraction, _systemsDemo.TryPick(world, out var hit)
                    ? $"tile L{hit.LayerId} ({hit.Tile.X},{hit.Tile.Y}) id {hit.Cell.TileId}"
                    : "tile miss");
            }
        }
        else if (!stage68Scene && !stage70Scene) _pointerRouter.Update(input, _spriteDemo.Renderer, view);
        if (stage68Scene) _stage68Demo.Update(e.DeltaSeconds, _scene.Mode);
        if (stage70Scene) _stage70Demo.Update(e.DeltaSeconds);
        Volatile.Write(ref _lastStepNumber, _engineScene.Step(e.DeltaSeconds, input).StepNumber);
    }

    private void OnFrameRendered(object? sender, FrameRenderedEventArgs2D e)
    {
        _systemsDemo.OnFrameRendered();
        var rhi = e.Statistics.Rhi;
        var recording = GpuSurface.Surface.LastRecordingStatistics;
        var simulation = GpuSurface.Simulation.CaptureSnapshot();
        var spriteScene = !IsSystemScene(_scene.Mode) && !IsStage68Scene(_scene.Mode) && !IsStage70Scene(_scene.Mode) && !IsStage10UnifiedScene(_scene.Mode);
        var spriteTiming = spriteScene ? _spriteDemo.Renderer.LastStatistics : SpriteRendererStatistics2D.Empty;
        if (spriteScene && _spriteDemo.SupportsGpuAnimationAblation)
        {
            // Cold attach/detach, context reconstruction and planner rebuild frames are retained in the timeline as
            // Baseline, but excluded from the steady OFF/ON ratio so one control click cannot poison the ablation.
            var animationSteady = spriteTiming.VisualAnimationStateUploadedBytes == 0 &&
                                  !spriteTiming.SpriteFullRebuild && !spriteTiming.SpriteHistoryGap;
            var scenario = !animationSteady
                ? PerformanceScenario2D.Baseline
                : _spriteDemo.GpuKeyframeAnimationActive ? PerformanceScenario2D.AnimationOn : PerformanceScenario2D.AnimationOff;
            var simulationPerformance = new EngineStepPerformance2D(simulation.LastStepMilliseconds, 0d, 0d, 0d, 0d, 0d, 0d);
            _performanceObservatory.Record(simulationPerformance, Volatile.Read(ref _lastStepNumber), e.Statistics, spriteTiming, default(UnifiedRenderStatistics2D), scenario);
        }
        else if (IsStage10UnifiedScene(_scene.Mode) && _stage10Demo.LastStepResult.StepNumber > 0)
        {
            _performanceObservatory.Record(_stage10Demo.LastStepResult, e.Statistics, _stage10Demo.Renderer);
        }
        var cpuBreakdown = new FrameCpuBreakdown2D(
            e.Statistics.RecordMilliseconds,
            e.Statistics.SubmitMilliseconds,
            spriteTiming.SnapshotApplyMilliseconds,
            spriteTiming.ViewPlanningMilliseconds,
            spriteTiming.SpatialQueryMilliseconds,
            spriteTiming.OrderingMilliseconds,
            spriteTiming.UploadPlanningMilliseconds,
            rhi.RegistryDeltaMilliseconds,
            rhi.BackendPrepareMilliseconds,
            rhi.BackendExecuteMilliseconds,
            simulation.LastStepMilliseconds);
        _frameProfiler.Add(new FrameProfileSample2D(
            e.Statistics.FrameNumber,
            e.Statistics.BackendMilliseconds,
            rhi.GpuMilliseconds,
            recording.ManagedAllocatedBytes,
            rhi.DrawCallCount,
            rhi.CommandCount,
            DateTimeOffset.UtcNow.UtcDateTime.Ticks,
            cpuBreakdown));
        _runtimeHealth.ObserveFrame(e.Statistics.FrameNumber, e.Statistics.ContextGeneration, e.Statistics.PixelWidth, e.Statistics.PixelHeight);
        UpdateAcceptanceCapture();
        var asset = _systemsDemo.TextureAssets.GetStatistics();
        var worldPublication = _engineScene.World.LastPublicationStatistics;
        var camera = IsSystemScene(_scene.Mode) || IsStage68Scene(_scene.Mode) || IsStage70Scene(_scene.Mode) ? _engineScene.Camera : _spriteDemo.InteractiveCamera;
        if (e.Statistics.FrameNumber == 1 || (e.Statistics.FrameNumber % 120) == 0)
        {
            var registry = GpuSurface.Surface.Resources.CaptureStatistics();
            _lastRegistrySnapshot = registry;
            EngineLog2D.Information(
                "Performance.Frame",
                $"frame={e.Statistics.FrameNumber} scene=[{_scene.Name}] backend={e.Statistics.Backend} frameCpuMs={e.Statistics.BackendMilliseconds:0.000} recordMs={e.Statistics.RecordMilliseconds:0.000} submitMs={e.Statistics.SubmitMilliseconds:0.000} gpuMs={rhi.GpuMilliseconds:0.000} simMs={simulation.LastStepMilliseconds:0.000} rhiDeltaMs={rhi.RegistryDeltaMilliseconds:0.000} rhiPrepareMs={rhi.BackendPrepareMilliseconds:0.000} rhiExecuteMs={rhi.BackendExecuteMilliseconds:0.000} transportKiB={rhi.TransportBytes / 1024d:0.0} transportBuildMs={rhi.TransportBuildMilliseconds:0.000} transportExecuteMs={rhi.TransportExecuteMilliseconds:0.000} commandStreamReuse={rhi.TransportCommandStreamReuseCount} rhiChanges={rhi.ResourceChangeCount} uploadKiB={rhi.UploadedBytes / 1024d:0.0} rhiJournal={registry.JournalEntries} rhiRawMutations={registry.RawMutationCount} rhiCoalescedMutations={registry.CoalescedMutationCount} rhiNotifications={registry.ChangeNotificationCount} rhiLogicalGpuMiB={registry.LogicalGpuBytes / 1024d / 1024d:0.00} rhiRetainedCpuMiB={registry.RetainedCpuBytes / 1024d / 1024d:0.00} rhiBootstrapKiB={registry.BootstrapCpuBytes / 1024d:0.0} rhiPendingUploadKiB={registry.PendingUploadBytes / 1024d:0.0} rhiStagingAllocatedMiB={registry.StagingAllocatedBytes / 1024d / 1024d:0.00} rhiResidency={registry.RetainedResources}/{registry.StreamingResources}/{registry.GpuOnlyResources}/{registry.GpuMutableResources} rhiAck={registry.AcknowledgedSerial}/{registry.Serial} spriteDirtyTrackingKiB={_spriteDemo.Renderer.DirtyTrackingCpuBytes / 1024d:0.00} recordAllocKiB={recording.ManagedAllocatedBytes / 1024d:0.00} spriteSkipped={spriteTiming.SkippedSpritePublications} spriteRawChanges={spriteTiming.SpriteChangeRecords} spriteChangedSlots={spriteTiming.SpriteChangedSlots} spriteFullRebuild={spriteTiming.SpriteFullRebuild} spriteHistoryGap={spriteTiming.SpriteHistoryGap} snapshotApplyMs={spriteTiming.SnapshotApplyMilliseconds:0.000} chunkCullMs={spriteTiming.SpatialQueryMilliseconds:0.000} orderingMs={spriteTiming.OrderingMilliseconds:0.000} viewPlanMs={spriteTiming.ViewPlanningMilliseconds:0.000} uploadPlanMs={spriteTiming.UploadPlanningMilliseconds:0.000} spriteRetained={spriteTiming.RetainedLogicalSprites} spriteChunks={spriteTiming.RenderChunkCount} spriteChunkHits={spriteTiming.SubmittedRenderChunks} spriteChunkTests={spriteTiming.ChunkTests} gpuCandidates={spriteTiming.SubmittedSprites} layerSpans={spriteTiming.PreparedLayerSpanCount} singletonBatches={spriteTiming.SingletonBatchCount} largestBatch={spriteTiming.LargestBatchSize} batchFragmentation={spriteTiming.BatchFragmentationRatio:0.000000} boundsRefitLeaves={spriteTiming.ChunkBoundsRefitLeaves} boundsRefitNodes={spriteTiming.ChunkBoundsRefitNodes}.");
        }
        if (spriteScene && e.Statistics.FrameNumber > 0 && (e.Statistics.FrameNumber % 120) == 0)
        {
            var comparison = _performanceObservatory.CompareAnimation();
            if (comparison.IsComplete)
                EngineLog2D.Information("Performance.AnimationAblation", $"offSamples={comparison.Off.SampleCount} onSamples={comparison.On.SampleCount} cpuRatio={comparison.CpuRatio:0.000} gpuRatio={comparison.GpuRatio:0.000} planningRatio={comparison.RendererPlanningRatio:0.000} uploadRatio={comparison.UploadedBytesRatio:0.000} drawRatio={comparison.DrawCallsRatio:0.000} batchRatio={comparison.BatchRatio:0.000} visualStateBytes={spriteTiming.VisualAnimationStateUploadedBytes} visualStateRanges={spriteTiming.VisualAnimationStateUploadRanges} visualStateHighWater={spriteTiming.VisualAnimationStateHighWater}");
        }

        if (spriteScene && e.Statistics.FrameNumber > 2 && (spriteTiming.SpriteHistoryGap || spriteTiming.SpriteFullRebuild))
        {
            EngineLog2D.Warning(
                "Performance.Sprite",
                $"Unexpected non-bootstrap sprite rebuild: frame={e.Statistics.FrameNumber} publication={spriteTiming.SpritePublicationVersion} skipped={spriteTiming.SkippedSpritePublications} historyGap={spriteTiming.SpriteHistoryGap} rawChanges={spriteTiming.SpriteChangeRecords} changedSlots={spriteTiming.SpriteChangedSlots}.");
        }
        if (IsStage10UnifiedScene(_scene.Mode))
        {
            var unified = _stage10Demo.Statistics;
            var textStats = _stage10Demo.Renderer.Text.Statistics;
            var tileStats = _stage10Demo.TilemapStatistics;
            var particles10 = _stage10Demo.ParticleStatistics;
            var physics10 = _stage10Demo.PhysicsStatistics;
            if (e.Statistics.FrameNumber == 1 || (e.Statistics.FrameNumber % 120) == 0)
            {
                EngineLog2D.Information(
                    "Performance.Stage10Unified",
                    $"frame={e.Statistics.FrameNumber} views={_stage10Demo.Renderer.RenderViewCount} layers={unified.LayerCount} passes={unified.RenderPassCount} packets={unified.RenderPacketCount} draws={unified.DrawCalls} customDraws={unified.CustomFeatureDrawCalls} batches={unified.BatchCount} uploads={unified.UploadedBytes} retainedGpu={unified.RetainedGpuBytes} dirtyCpu={unified.DirtyTrackingCpuBytes} textLayouts={textStats.RebuiltLayouts} layoutCache={textStats.LayoutCacheHits}/{textStats.LayoutCacheMisses} shapingCache={textStats.ShapingCacheHits}/{textStats.ShapingCacheMisses} glyphAtlasPools={textStats.AtlasArrayPools} tileChunks={tileStats.VisibleChunks} tileDraws={tileStats.DrawCalls} tileUploadBytes={tileStats.UploadedBytes} physicsPairs={physics10.BroadPhasePairs} contacts={physics10.Contacts}/{physics10.ContactPoints} islands={physics10.IslandCount} pairRev={physics10.PairTopologyRevision} particleSubsteps={particles10.SimulationSubsteps} particlePasses={particles10.PhysicalPasses}.");
            }
            if (unified.RenderPassCount != _stage10Demo.Renderer.RenderViewCount)
            {
                EngineLog2D.Error(
                    "Rendering.UnifiedPass",
                    $"Unified pass invariant violated: views={_stage10Demo.Renderer.RenderViewCount}, passes={unified.RenderPassCount}.");
            }
            BackendText.Text =
                $"Backend: {e.Statistics.Backend}\n" +
                $"Unified layers/passes/packets: {unified.LayerCount:N0}/{unified.RenderPassCount:N0}/{unified.RenderPacketCount:N0}\n" +
                $"Sprite/Tile/Shape/Vector/Text/Custom packets: {unified.SpriteLayers:N0}/{unified.TilemapLayers:N0}/{unified.ShapeLayers:N0}/{unified.VectorLayers:N0}/{unified.TextLayers:N0}/{unified.CustomFeaturePackets:N0}\n" +
                $"Draws/batches: {unified.DrawCalls:N0}/{unified.BatchCount:N0}\n" +
                $"Pipeline/texture transitions: {unified.PipelineTransitions:N0}/{unified.TextureTransitions:N0}\n" +
                $"Retained GPU: {unified.RetainedGpuBytes / 1024d / 1024d:0.00} MiB\n" +
                $"Dirty tracking CPU: {unified.DirtyTrackingCpuBytes / 1024d:0.0} KiB\n" +
                $"Frame uploads: {unified.UploadedBytes / 1024d:0.0} KiB\n" +
                $"Text layouts rebuilt this frame: {textStats.RebuiltLayouts:N0}\n" +
                $"Text layout cache H/M: {textStats.LayoutCacheHits:N0}/{textStats.LayoutCacheMisses:N0}\n" +
                $"Shaping cache H/M: {textStats.ShapingCacheHits:N0}/{textStats.ShapingCacheMisses:N0} • glyph arrays {textStats.AtlasArrayPools:N0}\n" +
                $"Physics pairs/contacts/points: {physics10.BroadPhasePairs:N0}/{physics10.Contacts:N0}/{physics10.ContactPoints:N0} • islands {physics10.IslandCount:N0} • sleeping {physics10.SleepingDynamicBodies:N0}\n" +
                $"GPU particles: {particles10.ParticleCapacity:N0} • substeps {particles10.SimulationSubsteps:N0} • physical passes {particles10.PhysicalPasses:N0} • GPU cull {particles10.GpuVisibilityCulling}\n" +
                $"GPU: {rhi.GpuMilliseconds:0.000} ms / frame CPU {e.Statistics.BackendMilliseconds:0.000} ms";
            StatusText.Text = $"Stage 11.6 • lock-free RHI record + retained WebGL stream • {unified.DrawCalls:N0} draws • {physics10.ContactPoints:N0} contact points • {particles10.ParticleCapacity:N0} GPU particles";
            return;
        }
        if (IsStage70Scene(_scene.Mode))
        {
            var physics = _stage70Demo.PhysicsStatistics;
            var componentSync = _stage70Demo.ComponentSynchronization;
            var resources = _lastRegistrySnapshot;
            if ((e.Statistics.FrameNumber % 60) == 0 || _lastProfileSummary.SampleCount == 0) _lastProfileSummary = _frameProfiler.Summarize();
            var profile = _lastProfileSummary;
            var profileGpuP95 = profile.GpuSampleCount == 0 ? "n/a" : $"{profile.GpuP95Milliseconds:0.000} ms";
            var health = _runtimeHealth.Snapshot();
            BackendText.Text =
                $"Backend: {e.Statistics.Backend}\n" +
                $"Physics bodies/awake: {physics.ActiveBodies:N0}/{physics.AwakeDynamicBodies:N0}\n" +
                $"Broad pairs/contacts: {physics.BroadPhasePairs:N0}/{physics.Contacts:N0}\n" +
                $"Physics CPU: {physics.StepMilliseconds:0.000} ms\n" +
                $"World transform patches: {physics.PublishedNodeTransforms:N0}\n" +
                $"Component sync: {componentSync.ChangeRecords:N0} changes / {(componentSync.FullScan ? "FULL" : "delta")} / gap {componentSync.HistoryGap}\n" +
                $"Serializable components: {_stage70Demo.ComponentCount:N0}\n" +
                $"Scene JSON snapshot: {_stage70Demo.SerializedBytes / 1024d:0.0} KiB\n" +
                $"RHI resources: {resources.TotalResources:N0} ({resources.RetainedCpuBytes / 1024d / 1024d:0.00} MiB retained CPU)\n" +
                $"Frame p95 CPU/GPU: {profile.CpuP95Milliseconds:0.000} ms/{profileGpuP95}\n" +
                $"Record alloc avg: {profile.ManagedAllocatedBytesAverage / 1024d:0.00} KiB\n" +
                $"Context resets/resizes: {health.ContextResetCount}/{health.ResizeCount}\n" +
                $"GPU: {rhi.GpuMilliseconds:0.000} ms";
            StatusText.Text = $"step {Volatile.Read(ref _lastStepNumber):N0} • physics {physics.StepMilliseconds:0.000} ms • contacts {physics.Contacts:N0} • backend {e.Statistics.BackendMilliseconds:0.000} ms";
            return;
        }
        if (IsStage68Scene(_scene.Mode))
        {
            var text = _stage68Demo.TextStatistics;
            var shape = _stage68Demo.ShapeStatistics;
            var particles = _stage68Demo.ParticleStatistics;
            BackendText.Text =
                $"Backend: {e.Statistics.Backend}\n" +
                $"Context generation: {e.Statistics.ContextGeneration}\n" +
                $"Fence: {rhi.CompletedFence.Value}/{rhi.SubmittedFence.Value}\n" +
                $"SDF glyphs / batches: {text.GlyphCount:N0}/{text.BatchCount:N0}\n" +
                $"Analytic shapes: {shape.ShapeCount:N0} in {shape.DrawCalls:N0} draw\n" +
                $"GPU particles: {particles.ParticleCapacity:N0} ({particles.ParticleStateBytes / 1024d / 1024d:0.00} MiB ping-pong)\n" +
                $"2D lights: {_stage68Demo.LightCount:N0}\n" +
                $"Camera: {camera.Position.X:0.0}, {camera.Position.Y:0.0} zoom {camera.Zoom:0.000}×\n" +
                $"RHI record alloc: {GpuSurface.Surface.LastRecordingStatistics.ManagedAllocatedBytes / 1024d:0.00} KiB";
            StatusText.Text = $"step {Volatile.Read(ref _lastStepNumber):N0} • {_scene.Name} • frame CPU {e.Statistics.BackendMilliseconds:0.000} ms • GPU {rhi.GpuMilliseconds:0.000} ms";
            return;
        }
        if (IsSystemScene(_scene.Mode))
        {
            var tile = _systemsDemo.TileRenderer.LastStatistics;
            BackendText.Text =
                $"Backend: {e.Statistics.Backend}\n" +
                $"Context generation: {e.Statistics.ContextGeneration}\n" +
                $"Fence: {rhi.CompletedFence.Value}/{rhi.SubmittedFence.Value}\n" +
                $"Tile chunks visible/rebuilt: {tile.VisibleChunks:N0}/{tile.RebuiltChunks:N0}\n" +
                $"Visible tiles/draws: {tile.VisibleTiles:N0}/{tile.DrawCalls:N0}\n" +
                $"Chunk GPU retained: {tile.RetainedGpuBytes / 1024d / 1024d:0.00} MiB\n" +
                $"Assets resident/pending: {asset.ResidentCount:N0}/{asset.PendingUploadCount:N0}\n" +
                $"Asset GPU estimate: {asset.EstimatedGpuBytes / 1024d / 1024d:0.00} MiB\n" +
                $"Asset state: {_systemsDemo.LastAssetState}\n" +
                $"Camera: {camera.Position.X:0.0}, {camera.Position.Y:0.0} zoom {camera.Zoom:0.000}×\n" +
                $"Input/pick: {Volatile.Read(ref _lastInteraction)}\n" +
                $"RHI record alloc: {GpuSurface.Surface.LastRecordingStatistics.ManagedAllocatedBytes / 1024d:0.00} KiB";
            StatusText.Text =
                $"step {Volatile.Read(ref _lastStepNumber):N0} • visible chunks {tile.VisibleChunks:N0} • rebuilt {tile.RebuiltChunks:N0} • " +
                $"tiles {tile.VisibleTiles:N0} • draws {tile.DrawCalls:N0} • upload {tile.UploadedBytes / 1024d:0.0} KiB • " +
                $"asset uploads/dedupe/hotreload {asset.UploadCount:N0}/{asset.GpuDeduplicationHits:N0}/{asset.HotReloads:N0} • frame CPU {e.Statistics.BackendMilliseconds:0.000} ms";
            return;
        }

        var sprite = _spriteDemo.Renderer.LastStatistics;
        var atlas = _spriteDemo.AtlasStatistics;
        BackendText.Text =
            $"Backend: {e.Statistics.Backend}\n" +
            $"Frame CPU total: {e.Statistics.BackendMilliseconds:0.000} ms (record {e.Statistics.RecordMilliseconds:0.000} / submit {e.Statistics.SubmitMilliseconds:0.000})\n" +
            $"GPU: {rhi.GpuMilliseconds:0.000} ms\n" +
            $"RHI Δ/prep/exec: {rhi.RegistryDeltaMilliseconds:0.000}/{rhi.BackendPrepareMilliseconds:0.000}/{rhi.BackendExecuteMilliseconds:0.000} ms\n" +
            $"RHI changes/upload: {rhi.ResourceChangeCount:N0} / {rhi.UploadedBytes / 1024d:0.0} KiB\n" +
            $"WebGL transport/reuse: {rhi.TransportBytes / 1024d:0.0} KiB / {rhi.TransportCommandStreamReuseCount:N0}  ({rhi.TransportBuildMilliseconds:0.000}/{rhi.TransportExecuteMilliseconds:0.000} ms)\n" +
            $"RHI logical GPU / retained CPU: {_lastRegistrySnapshot.LogicalGpuBytes / 1024d / 1024d:0.00} / {_lastRegistrySnapshot.RetainedCpuBytes / 1024d / 1024d:0.00} MiB\n" +
            $"RHI staging pending/allocated: {_lastRegistrySnapshot.PendingUploadBytes / 1024d:0.0} KiB / {_lastRegistrySnapshot.StagingAllocatedBytes / 1024d / 1024d:0.00} MiB\n" +
            $"RHI residency R/S/G/GM: {_lastRegistrySnapshot.RetainedResources}/{_lastRegistrySnapshot.StreamingResources}/{_lastRegistrySnapshot.GpuOnlyResources}/{_lastRegistrySnapshot.GpuMutableResources}  ACK {_lastRegistrySnapshot.AcknowledgedSerial}/{_lastRegistrySnapshot.Serial}\n" +
            $"Simulation: {GpuSurface.Simulation.ResolvedMode} {simulation.LastStepMilliseconds:0.000} ms / step {simulation.StepNumber:N0}\n" +
            $"Sprite publication: {sprite.SpritePublicationVersion:N0} / skipped {sprite.SkippedSpritePublications:N0}\n" +
            $"Publication journal: {sprite.SpriteChangeRecords:N0} records → {sprite.SpriteChangedSlots:N0} slots\n" +
            $"History gap/full rebuild: {sprite.SpriteHistoryGap}/{sprite.SpriteFullRebuild}\n" +
            $"Snapshot apply: {sprite.SnapshotApplyMilliseconds:0.000} ms\n" +
            $"View/chunk-cull/order: {sprite.ViewPlanningMilliseconds:0.000}/{sprite.SpatialQueryMilliseconds:0.000}/{sprite.OrderingMilliseconds:0.000} ms\n" +
            $"Render chunks hit/total/tests: {sprite.SubmittedRenderChunks:N0}/{sprite.RenderChunkCount:N0}/{sprite.ChunkTests:N0}\n" +
            $"Bounds refit leaves/nodes: {sprite.ChunkBoundsRefitLeaves:N0}/{sprite.ChunkBoundsRefitNodes:N0}\n" +
            $"Layer spans / singleton batches / largest: {sprite.PreparedLayerSpanCount:N0}/{sprite.SingletonBatchCount:N0}/{sprite.LargestBatchSize:N0}\n" +
            $"Batch density/fragmentation: {sprite.AverageSpritesPerBatch:0.0} / {sprite.BatchFragmentationRatio:0.000000}\n" +
            $"Retained logical/GPU candidates: {sprite.RetainedLogicalSprites:N0}/{sprite.SubmittedSprites:N0}\n" +
            $"Upload planning: {sprite.UploadPlanningMilliseconds:0.000} ms\n" +
            $"World lookup: {sprite.WorldLookupSlots:N0} slots / {(sprite.WorldLookupFullScan ? "FULL" : "delta")}\n" +
            $"Retained GPU instances: {sprite.RetainedInstanceBytes / 1024d / 1024d:0.00} MiB\n" +
            $"RHI record alloc: {recording.ManagedAllocatedBytes / 1024d:0.00} KiB\n" +
            $"Camera: {camera.Position.X:0.0}, {camera.Position.Y:0.0}  zoom {camera.Zoom:0.000}×\n" +
            $"Input/pick: {Volatile.Read(ref _lastInteraction)}";
        StatusText.Text =
            $"step {Volatile.Read(ref _lastStepNumber):N0} • {sprite.SubmittedSprites:N0} GPU candidates / {sprite.RetainedLogicalSprites:N0} retained • " +
            $"chunks {sprite.SubmittedRenderChunks:N0}/{sprite.RenderChunkCount:N0} • refit {sprite.ChunkBoundsRefitLeaves:N0}/{sprite.ChunkBoundsRefitNodes:N0} • " +
            $"{sprite.PreparedLayerSpanCount:N0} spans • {sprite.BatchCount:N0} batches / {sprite.DrawCallCount:N0} draws • " +
            $"skipped pubs {sprite.SkippedSpritePublications:N0} • journal {sprite.SpriteChangeRecords:N0}→{sprite.SpriteChangedSlots:N0} • rebuild {sprite.SpriteFullRebuild} • " +
            $"uploads {sprite.UploadRangeCount:N0} / {sprite.UploadedInstanceBytes / 1024d:0.0} KiB • " +
            $"apply {sprite.SnapshotApplyMilliseconds:0.000} + view {sprite.ViewPlanningMilliseconds:0.000} + upload-plan {sprite.UploadPlanningMilliseconds:0.000} ms • frame CPU {e.Statistics.BackendMilliseconds:0.000} ms";
    }

    private void OnSceneSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ScenePicker.SelectedIndex < 0 || ScenePicker.SelectedIndex >= _scenes.Length) return;
        _scene = _scenes[ScenePicker.SelectedIndex];
        var systemScene = IsSystemScene(_scene.Mode);
        var stage68Scene = IsStage68Scene(_scene.Mode);
        var stage70Scene = IsStage70Scene(_scene.Mode);
        var stage10Scene = IsStage10UnifiedScene(_scene.Mode);
        GpuSurface.Surface.FrameSource = stage10Scene ? _stage10Demo.FrameSource : stage70Scene ? _stage70Demo.FrameSource : stage68Scene ? _stage68Demo.ResolveFrameSource(_scene.Mode) : systemScene ? _systemsDemo.TileRenderer : _spriteDemo.Renderer;
        if (!systemScene && !stage68Scene && !stage70Scene && !stage10Scene) _spriteDemo.Mode = _scene.Mode;
        else if (systemScene) _systemsDemo.ResetTileCamera();
        else if (stage68Scene) _stage68Demo.ResetCamera();
        else if (stage70Scene) _stage70Demo.Reset();
        else _stage10Demo.RequestReset();
        WorkloadPicker.IsEnabled = !systemScene && !stage68Scene && !stage70Scene && !stage10Scene;
        DirtyPicker.IsEnabled = !systemScene && !stage68Scene && !stage70Scene && !stage10Scene;
        AnimationToggle.IsEnabled = !systemScene && !stage68Scene && !stage70Scene && !stage10Scene;
        HotReloadButton.IsEnabled = _scene.Mode == Stage6DemoMode2D.AssetStreamingAndHotReload;
        SceneDescriptionText.Text = _scene.Description;
        EngineLog2D.Information("Demo", $"Selected Stage 11.6 showcase scene '{_scene.Name}'.");
        GpuSurface.RequestFrame();
    }

    private void OnWorkloadChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = WorkloadPicker.SelectedIndex;
        if ((uint)index >= (uint)WorkloadCounts.Length) return;
        _spriteDemo.ActiveSpriteCount = WorkloadCounts[index];
        GpuSurface.RequestFrame();
    }

    private void OnDirtyCountChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = DirtyPicker.SelectedIndex;
        if ((uint)index >= (uint)DirtyCounts.Length) return;
        _spriteDemo.DirtySpriteLimit = DirtyCounts[index];
    }

    private void OnSimulationRateChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = SimulationRatePicker.SelectedIndex;
        if ((uint)index >= (uint)SimulationRates.Length) return;
        GpuSurface.Simulation.FixedUpdatesPerSecond = SimulationRates[index];
        EngineLog2D.Information("Demo.Performance", $"Simulation cadence changed to {SimulationRates[index]} Hz.");
    }

    private void OnRenderRateChanged(object? sender, SelectionChangedEventArgs e)
    {
        var index = RenderRatePicker.SelectedIndex;
        if ((uint)index >= (uint)RenderRates.Length) return;
        GpuSurface.TargetFramesPerSecond = RenderRates[index];
        EngineLog2D.Information("Demo.Performance", $"Render cadence changed to {RenderRates[index]} FPS.");
    }

    private void OnAnimationChanged(object? sender, RoutedEventArgs e)
        => _spriteDemo.AnimationEnabled = AnimationToggle.IsChecked == true;

    private void OnResetCamera(object? sender, RoutedEventArgs e)
    {
        if (IsStage10UnifiedScene(_scene.Mode)) _stage10Demo.RequestReset(); else if (IsStage70Scene(_scene.Mode)) _stage70Demo.Reset(); else if (IsStage68Scene(_scene.Mode)) _stage68Demo.ResetCamera(); else if (IsSystemScene(_scene.Mode)) _systemsDemo.ResetTileCamera(); else _spriteDemo.ResetCamera();
        GpuSurface.RequestFrame();
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        try
        {
            await _systemsDemo.InitializeAsync();
            GpuSurface.RequestFrame();
        }
        catch (Exception exception)
        {
            EngineLog2D.Critical("Demo.Assets", "Demo systems initialization failed.", exception);
            StatusText.Text = $"Initialization failed: {exception.GetType().Name}: {exception.Message}";
        }
    }

    private void OnSpriteInteraction(object? sender, SpritePointerInteraction2D interaction)
        => Volatile.Write(ref _lastInteraction, $"sprite {interaction.Kind} {interaction.Sprite} pointer {interaction.PointerId}");

    private void OnHotReload(object? sender, RoutedEventArgs e)
    {
        _systemsDemo.TriggerHotReload();
        GpuSurface.RequestFrame();
    }

    private void OnStartAcceptanceCapture(object? sender, RoutedEventArgs e)
    {
        try
        {
            _acceptanceSession?.Dispose();
            _acceptanceSession = null;
            _lastAcceptanceEvidence = null;
            _acceptanceLifecycleActionTriggered = false;

            var workloadIndex = AcceptanceWorkloadPicker.SelectedIndex;
            var rateIndex = AcceptanceRatePicker.SelectedIndex;
            var scenarioIndex = AcceptanceScenarioPicker.SelectedIndex;
            if ((uint)workloadIndex >= (uint)AcceptanceWorkloads.Length ||
                (uint)rateIndex >= (uint)AcceptanceRates.Length ||
                (uint)scenarioIndex >= (uint)AcceptanceScenarios.Length)
                throw new InvalidOperationException("Select a workload, refresh rate and scenario first.");

            var workload = AcceptanceWorkloads[workloadIndex];
            var rate = AcceptanceRates[rateIndex];
            var scenario = AcceptanceScenarios[scenarioIndex];
            if (scenario == ProductionAcceptanceScenario2D.HotReload)
            {
                workload = ProductionWorkload2D.MassiveTilemap;
                AcceptanceWorkloadPicker.SelectedIndex = Array.IndexOf(AcceptanceWorkloads, workload);
            }
            ConfigureAcceptanceWorkload(workload);
            if (scenario == ProductionAcceptanceScenario2D.HotReload) ScenePicker.SelectedIndex = 5;
            SetRenderRate(rate);
            GpuSurface.FramePacingMode = RenderFramePacingMode2D.PresentationFeedback;
            GpuSurface.ContinuousRendering = true;
            ContinuousToggle.IsChecked = true;
            var captureFrames = scenario == ProductionAcceptanceScenario2D.LongSoak ? 36_000 : 600;
            var warmupFrames = scenario == ProductionAcceptanceScenario2D.LongSoak ? 300 : 120;
            _acceptanceSession = new ProductionAcceptanceSession2D(GpuSurface, workload, rate, scenario, warmupFrames, captureFrames);
            AcceptanceStatusText.Text = AcceptanceInstruction(scenario, workload, rate, captureFrames);
            EngineLog2D.Information("Production.Acceptance", $"Started {scenario} capture: workload={workload}, target={rate}Hz, warmup={warmupFrames}, capture={captureFrames}.");
        }
        catch (Exception exception)
        {
            AcceptanceStatusText.Text = $"Capture could not start: {exception.Message}";
            EngineLog2D.Error("Production.Acceptance", "Failed to start hardware evidence capture.", exception);
        }
    }

    private void ConfigureAcceptanceWorkload(ProductionWorkload2D workload)
    {
        var sceneIndex = workload switch
        {
            ProductionWorkload2D.Sprites10K or ProductionWorkload2D.Sprites100K or ProductionWorkload2D.Sprites1M => 0,
            ProductionWorkload2D.MassiveTilemap => 6,
            ProductionWorkload2D.Text => 7,
            ProductionWorkload2D.Physics => 10,
            ProductionWorkload2D.Lighting => 9,
            ProductionWorkload2D.Particles => 8,
            _ => throw new ArgumentOutOfRangeException(nameof(workload))
        };
        ScenePicker.SelectedIndex = sceneIndex;
        if (workload is ProductionWorkload2D.Sprites10K or ProductionWorkload2D.Sprites100K or ProductionWorkload2D.Sprites1M)
        {
            var spriteIndex = workload switch
            {
                ProductionWorkload2D.Sprites10K => 0,
                ProductionWorkload2D.Sprites100K => 1,
                ProductionWorkload2D.Sprites1M => 2,
                _ => 1
            };
            WorkloadPicker.SelectedIndex = spriteIndex;
            _spriteDemo.ActiveSpriteCount = WorkloadCounts[spriteIndex];
        }
        if (workload == ProductionWorkload2D.MassiveTilemap) GpuSurface.RequestFrame();
    }

    private void SetRenderRate(int rate)
    {
        var pickerIndex = Array.IndexOf(RenderRates, rate);
        if (pickerIndex >= 0) RenderRatePicker.SelectedIndex = pickerIndex;
        GpuSurface.TargetFramesPerSecond = rate;
    }

    private void UpdateAcceptanceCapture()
    {
        var session = _acceptanceSession;
        if (session is null) return;
        if (!session.IsComplete)
        {
            if (!_acceptanceLifecycleActionTriggered && session.CapturedFrames >= 30)
                _ = TriggerAcceptanceLifecycleActionAsync(session);
            AcceptanceStatusText.Text = $"Capturing {session.Scenario}: {session.CapturedFrames:N0} measured frames, {session.RemainingFrames:N0} warmup/capture frames remaining, lifecycle events {session.LifecycleEventCount:N0}. {AcceptanceLiveHint(session.Scenario)}";
            return;
        }
        try
        {
            _lastAcceptanceEvidence = session.BuildEvidence(EngineVersion, completedWithoutRuntimeFault: true);
            AcceptanceStatusText.Text = $"Capture complete: {session.Workload} @ {session.TargetFramesPerSecond} Hz / {session.Scenario} — {(_lastAcceptanceEvidence.Passed ? "PASS" : "FAIL")}. lifecycle={_lastAcceptanceEvidence.LifecycleEventCount}, contextChanges={_lastAcceptanceEvidence.Pipeline.ContextGenerationChanges}. Copy the JSON for the release matrix.";
            EngineLog2D.Information("Production.Acceptance", $"Completed {session.Scenario}: workload={session.Workload}, target={session.TargetFramesPerSecond}Hz, passed={_lastAcceptanceEvidence.Passed}, lifecycle={_lastAcceptanceEvidence.LifecycleEventCount}, contextChanges={_lastAcceptanceEvidence.Pipeline.ContextGenerationChanges}.");
        }
        catch (Exception exception)
        {
            AcceptanceStatusText.Text = $"Evidence finalization failed: {exception.Message}";
            EngineLog2D.Error("Production.Acceptance", "Evidence finalization failed.", exception);
        }
        finally
        {
            session.Dispose();
            if (ReferenceEquals(_acceptanceSession, session)) _acceptanceSession = null;
        }
    }

    private async Task TriggerAcceptanceLifecycleActionAsync(ProductionAcceptanceSession2D session)
    {
        if (!ReferenceEquals(_acceptanceSession, session) || _acceptanceLifecycleActionTriggered) return;
        _acceptanceLifecycleActionTriggered = true;
        try
        {
            switch (session.Scenario)
            {
                case ProductionAcceptanceScenario2D.ContextLossRestore:
                    if (!GpuSurface.RequestContextRecoveryTest())
                        AcceptanceStatusText.Text = "The active GPU presenter rejected the context recovery test; this run will fail the recovery evidence gate.";
                    break;
                case ProductionAcceptanceScenario2D.HotReload:
                    if (_scene.Mode != Stage6DemoMode2D.AssetStreamingAndHotReload) ScenePicker.SelectedIndex = 5;
                    _systemsDemo.TriggerHotReload();
                    session.MarkLifecycleEvent();
                    GpuSurface.RequestFrame();
                    break;
                case ProductionAcceptanceScenario2D.VisibilitySuspendResume:
                    GpuSurface.IsVisible = false;
                    session.MarkLifecycleEvent();
                    await Task.Delay(250);
                    if (!ReferenceEquals(_acceptanceSession, session)) return;
                    GpuSurface.IsVisible = true;
                    session.MarkLifecycleEvent();
                    GpuSurface.RequestFrame();
                    break;
            }
        }
        catch (Exception exception)
        {
            EngineLog2D.Error("Production.Acceptance", $"Lifecycle action failed for {session.Scenario}.", exception);
            AcceptanceStatusText.Text = $"Lifecycle action failed: {exception.Message}";
        }
    }

    private void OnContextRecoveryTest(object? sender, RoutedEventArgs e)
    {
        try
        {
            var requested = GpuSurface.RequestContextRecoveryTest();
            AcceptanceStatusText.Text = requested
                ? "GPU context recovery requested. The evidence run still requires an observed presenter/context generation change."
                : "Active presenter cannot execute a controlled GPU context recovery test.";
        }
        catch (Exception exception)
        {
            AcceptanceStatusText.Text = $"Context recovery request failed: {exception.Message}";
            EngineLog2D.Error("Production.Acceptance", "Manual context recovery request failed.", exception);
        }
    }

    private async void OnCopyAcceptanceEvidence(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_lastAcceptanceEvidence is null) throw new InvalidOperationException("Complete a hardware evidence capture first.");
            var json = JsonSerializer.Serialize(_lastAcceptanceEvidence, new JsonSerializerOptions
            {
                WriteIndented = true,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            });
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.Clipboard is null) throw new InvalidOperationException("Clipboard is not available.");
            await topLevel.Clipboard.SetTextAsync(json);
            AcceptanceStatusText.Text = $"Copied {_lastAcceptanceEvidence.Workload} @ {_lastAcceptanceEvidence.TargetFramesPerSecond} Hz / {_lastAcceptanceEvidence.Scenario} evidence ({(_lastAcceptanceEvidence.Passed ? "PASS" : "FAIL")}).";
        }
        catch (Exception exception)
        {
            AcceptanceStatusText.Text = $"Evidence copy failed: {exception.Message}";
        }
    }

    private static string AcceptanceInstruction(ProductionAcceptanceScenario2D scenario, ProductionWorkload2D workload, int rate, int captureFrames)
        => $"Warmup/capture started: {workload} @ {rate} Hz, {captureFrames:N0} measured frames. {AcceptanceLiveHint(scenario)}";

    private static string AcceptanceLiveHint(ProductionAcceptanceScenario2D scenario) => scenario switch
    {
        ProductionAcceptanceScenario2D.Resize => "Resize the window/control at least once during the measured interval.",
        ProductionAcceptanceScenario2D.ContextLossRestore => "A controlled GPU context loss/restore will be requested after capture begins.",
        ProductionAcceptanceScenario2D.HotReload => "A real procedural asset hot reload will be triggered after capture begins.",
        ProductionAcceptanceScenario2D.VisibilitySuspendResume => "The GPU surface will be hidden and restored after capture begins.",
        ProductionAcceptanceScenario2D.LongSoak => "Keep the application active for the full 36,000-frame measured soak.",
        ProductionAcceptanceScenario2D.InputStress => "Generate at least 100 real pointer/key press/release/move/wheel events during capture.",
        _ => "Do not interact with the workload during the steady-state measurement."
    };

    private static bool IsSystemScene(Stage6DemoMode2D mode) => mode is Stage6DemoMode2D.AssetStreamingAndHotReload or Stage6DemoMode2D.MassiveTilemapAndPicking;
    private static bool IsStage68Scene(Stage6DemoMode2D mode) => mode is Stage6DemoMode2D.GpuTextVectorClipping or Stage6DemoMode2D.AnimationGpuParticles or Stage6DemoMode2D.LightingAndPostFx;
    private static bool IsStage70Scene(Stage6DemoMode2D mode) => mode == Stage6DemoMode2D.PhysicsComponentsSerialization;
    private static bool IsStage10UnifiedScene(Stage6DemoMode2D mode) => mode == Stage6DemoMode2D.UnifiedEngineLayers;

    private void OnContinuousChanged(object? sender, RoutedEventArgs e)
        => GpuSurface.ContinuousRendering = ContinuousToggle.IsChecked == true;

    private void OnRequestFrame(object? sender, RoutedEventArgs e) => GpuSurface.RequestFrame();

    public void Dispose()
    {
        if (_disposed) return;

        // Stop the simulation first so ExecutionEnding can flush authoring queues and release
        // single-writer ownership while all scene systems are still alive.
        GpuSurface.Simulation.Stop();
        if (GpuSurface.Simulation.CaptureSnapshot().WorkerAlive)
        {
            EngineLog2D.Critical("Demo.Lifecycle", "Demo disposal was deferred because the simulation worker did not complete bounded shutdown. GPU/scene resources are intentionally retained rather than racing a live simulation callback.");
            return;
        }

        _disposed = true;
        _acceptanceSession?.Dispose();
        _acceptanceSession = null;
        Loaded -= OnLoaded;
        GpuSurface.FrameRendered -= OnFrameRendered;
        GpuSurface.Simulation.FixedUpdate -= OnFixedUpdate;
        GpuSurface.Simulation.ExecutionEnding -= OnSimulationExecutionEnding;
        _pointerRouter.Interaction -= OnSpriteInteraction;
        GpuSurface.Surface.FrameSource = null;

        // Consumers of the shared RHI registry must die before the surface/registry itself.
        _stage10Demo.Dispose();
        _stage70Demo.Dispose();
        _stage68Demo.Dispose();
        _systemsDemo.Dispose();
        _spriteDemo.Dispose();
        _engineScene.Dispose();
        GpuSurface.Dispose();
        EngineLog2D.Information("Demo.Lifecycle", "Stage 11.6 showcase resources disposed cleanly; historical Stage 10.1–10.10 regression scenes were included.");
    }

    private async void OnCopyDiagnosticBundle(object? sender, RoutedEventArgs e)
    {
        try
        {
            var resources = GpuSurface.Surface.Resources.CaptureStatistics();
            var health = _runtimeHealth.Snapshot();
            var profile = _frameProfiler.Summarize();
            var bundle = new EngineDiagnosticBundle2D()
                .AddSection("diagnostics.mode", EngineDiagnostics2D.Mode.ToString())
                .AddSection("scene", $"name={_scene.Name}; step={Volatile.Read(ref _lastStepNumber)}; workload={_spriteDemo.ActiveSpriteCount}; gpuAnimated={_spriteDemo.DirtySpriteLimit}")
                .AddSection("rhi.memory", $"logicalGpuBytes={resources.LogicalGpuBytes}; retainedCpuBytes={resources.RetainedCpuBytes}; bootstrapCpuBytes={resources.BootstrapCpuBytes}; pendingUploadBytes={resources.PendingUploadBytes}; stagingAllocatedBytes={resources.StagingAllocatedBytes}")
                .AddSection("rhi.residency", $"retained={resources.RetainedResources}; streaming={resources.StreamingResources}; gpuOnly={resources.GpuOnlyResources}; gpuMutable={resources.GpuMutableResources}; serial={resources.Serial}; acknowledged={resources.AcknowledgedSerial}; journal={resources.JournalEntries}; contextGeneration={resources.ContextGeneration}")
                .AddSection("health", health.ToString())
                .AddSection("profile", profile.ToString())
                .AddSection("stage11.animationComparison", JsonSerializer.Serialize(_performanceObservatory.CompareAnimation(), new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }))
                .AddSection("stage11.performanceObservatory", _performanceObservatory.ExportDiagnosticJson(indented: false))
                .AddSection("stage10.unified", _stage10Demo.Statistics.ToString())
                .AddSection("stage10.sprite", _stage10Demo.Renderer.Sprites.LastStatistics.ToString())
                .AddSection("stage10.tilemap", _stage10Demo.TilemapStatistics.ToString())
                .AddSection("stage10.text", _stage10Demo.Renderer.Text.Statistics.ToString())
                .AddSection("stage10.shape", _stage10Demo.Renderer.Shapes.Statistics.ToString())
                .AddSection("stage10.vector", _stage10Demo.Renderer.Vectors.Statistics.ToString())
                .AddSection("stage10.physics", _stage10Demo.PhysicsStatistics.ToString())
                .AddSection("stage10.particles", _stage10Demo.ParticleStatistics.ToString())
                .AddSection("stage10.simulationCapabilities", $"browserConfigured={SimulationThreadCapabilities2D.BrowserWorkerConfigured}; browser={SimulationThreadCapabilities2D.Browser}")
                .AddSection("stage10.framePacing", JsonSerializer.Serialize(GpuSurface.FramePacingStatistics))
                .AddSection("stage10.deviceCapabilities", JsonSerializer.Serialize(GpuSurface.DeviceCapabilities));
            if (_lastAcceptanceEvidence is not null)
            {
                bundle.AddSection("stage10.productionEvidence", JsonSerializer.Serialize(_lastAcceptanceEvidence, new JsonSerializerOptions
                {
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
                }));
            }
            bundle.AddLogs(App.RecentLogs.Snapshot());

            using var stream = new MemoryStream();
            bundle.Write(stream, EngineVersion);
            var json = Encoding.UTF8.GetString(stream.ToArray());
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.Clipboard is null) throw new InvalidOperationException("Clipboard is not available.");
            await topLevel.Clipboard.SetTextAsync(json);
            LogActionText.Text = $"Copied diagnostic bundle ({resources.TotalResources:N0} RHI resources).";
        }
        catch (Exception exception)
        {
            LogActionText.Text = $"Diagnostic bundle copy failed: {exception.Message}";
        }
    }

    private async void OnCopyLogs(object? sender, RoutedEventArgs e)
    {
        try
        {
            var entries = App.RecentLogs.Snapshot();
            var builder = new StringBuilder(entries.Length * 160);
            foreach (var entry in entries) builder.AppendLine(EngineLogJsonFormatter2D.Format(entry));
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel?.Clipboard is null) throw new InvalidOperationException("Clipboard is not available.");
            await topLevel.Clipboard.SetTextAsync(builder.ToString());
            LogActionText.Text = $"Copied {entries.Length} structured log entries.";
        }
        catch (Exception exception)
        {
            LogActionText.Text = $"Log copy failed: {exception.Message}";
        }
    }
}
