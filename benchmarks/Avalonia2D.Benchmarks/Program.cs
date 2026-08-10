using System.Diagnostics;
using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene.World;
using Avalonia2D.Scene;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Physics.Dynamics;

RunCommandRecording();
RunDynamicPatches();
RunRhiStreamingRegistry();
RunWorldHierarchyPublication();
RunWorldCommandQueue();
RunSpritePlanning();
RunIncrementalSpritePublication();
RunSpriteMutationWriter();
RunRetainedSpritePatches();
RunRetainedSpriteRateMismatch();
RunMassiveCameraChunkCulling();
RunTextureAtlasPacking();
RunPhysicsBroadPhaseAndSolver();

static void RunCommandRecording()
{
    const int iterations = 100_000;
    using var resources = new RhiResourceRegistry2D();
    var vertex = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
    var vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
        RhiShaderStage2D.Vertex,
        "#version 300 es\nlayout(location=0) in vec2 p; void main(){gl_Position=vec4(p,0.0,1.0);}"));
    var fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
        RhiShaderStage2D.Fragment,
        "#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(1.0);}"));
    var pipeline = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
        vertexShader, fragmentShader,
        [new RhiVertexBufferLayout2D(0, 8, RhiVertexStepMode2D.Vertex,
            [new RhiVertexAttribute2D("p", 0, RhiVertexFormat2D.Float2, 0)])]));

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    long commands = 0;
    for (var index = 0; index < iterations; index++)
    {
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black)))
        {
            pass.SetViewport(new RhiViewport2D(0, 0, 1920, 1080));
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, vertex, 0, 64);
            pass.Draw(4, 1);
        }
        commands += encoder.Finish().CommandCount;
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"rhi-record-{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, {commands} commands");
}

static void RunDynamicPatches()
{
    const int iterations = 100_000;
    using var resources = new RhiResourceRegistry2D();
    using var ring = new RhiDynamicBuffer2D(resources, 4096, RhiBufferUsage2D.Vertex, framesInFlight: 3);
    Span<byte> patch = stackalloc byte[64];
    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var frame = 0; frame < iterations; frame++)
    {
        ring.BeginFrame(frame);
        patch[0] = (byte)frame;
        _ = ring.Write(patch, 16);
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"dynamic-patch-{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, serial={resources.Serial}");
}

static void RunRhiStreamingRegistry()
{
    const int iterations = 50_000;
    const int writesPerIteration = 32;
    const int patchBytes = 64;
    using var resources = new RhiResourceRegistry2D();
    var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
        1024 * 1024,
        RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
        "stage83-streaming-benchmark"));
    var deltaScratch = new RhiRegistryDeltaBuffer2D(64);
    Span<byte> patch = stackalloc byte[patchBytes];
    patch.Fill(0x5A);

    // Establish a consumer baseline and warm the mutation/delta hot path before measuring.
    var serial = resources.Serial;
    for (var warmup = 0; warmup < 8; warmup++)
    {
        for (var write = 0; write < writesPerIteration; write++)
            resources.WriteBuffer(buffer, write * patchBytes, patch);
        var delta = resources.CaptureDelta(serial, forceFullSnapshot: false, deltaScratch);
        serial = delta.EndSerial;
        if (delta.ChangeCount != 1)
            throw new InvalidOperationException($"Expected adjacent streaming writes to coalesce to one RHI update, got {delta.ChangeCount}.");
    }

    var notificationBaseline = resources.CaptureStatistics().ChangeNotificationCount;
    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    long changes = 0;
    for (var iteration = 0; iteration < iterations; iteration++)
    {
        using (var batch = resources.BeginUpdateBatch())
        {
            patch[0] = (byte)iteration;
            for (var write = 0; write < writesPerIteration; write++)
                resources.WriteBuffer(buffer, write * patchBytes, patch);
        }

        var delta = resources.CaptureDelta(serial, forceFullSnapshot: false, deltaScratch);
        serial = delta.EndSerial;
        changes += delta.ChangeCount;
        if (delta.ChangeCount != 1)
            throw new InvalidOperationException($"Expected one coalesced RHI change, got {delta.ChangeCount}.");
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    var stats = resources.CaptureStatistics();
    Console.WriteLine(
        $"rhi-stream-registry-{writesPerIteration}x{patchBytes}x{iterations}: " +
        $"{stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, changes={changes}, " +
        $"coalesced={stats.CoalescedMutationCount}, notifications={stats.ChangeNotificationCount - notificationBaseline}, journal={stats.JournalEntries}");
}


static void RunWorldHierarchyPublication()
{
    const int nodeCount = 10_000;
    const int iterations = 1_000;
    using var world = new World2D(nodeCount + 1);
    var nodes = new NodeHandle2D[nodeCount];
    var parent = world.Root;
    for (var index = 0; index < nodeCount; index++)
    {
        var node = world.CreateNode(null, parent, new Transform2D(new Vector2(1f, 0.25f)));
        nodes[index] = node.Handle;
        if ((index & 7) == 7) parent = world.Root;
        else parent = node.Handle;
    }
    world.PublishSnapshot();

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var frame = 0; frame < iterations; frame++)
    {
        var target = nodes[frame % nodes.Length];
        var transform = world.GetTransform(target);
        world.SetTransform(target, transform with { Rotation = frame * 0.001f });
        world.PublishSnapshot();
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"world-publish-{nodeCount}x{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes");
}

static void RunWorldCommandQueue()
{
    const int nodeCount = 10_000;
    const int iterations = 100;
    using var world = new World2D(nodeCount + 1);
    var nodes = new NodeHandle2D[nodeCount];
    for (var index = 0; index < nodeCount; index++) nodes[index] = world.CreateNode().Handle;

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var frame = 0; frame < iterations; frame++)
    {
        for (var index = 0; index < nodes.Length; index++)
            world.EnqueueSetTransform(nodes[index], new Transform2D(new Vector2(index, frame)));
        var result = world.FlushCommands();
        if (result.Rejected != 0) throw new InvalidOperationException("Command benchmark encountered rejected mutations.");
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"world-command-{nodeCount}x{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes");
}


static void RunSpritePlanning()
{
    const int spriteCount = 100_000;
    const int iterations = 100;
    using var resources = new RhiResourceRegistry2D();
    using var scene = new Scene2D();
    using var store = new SpriteStore2D(spriteCount);
    using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D { InitialSpriteCapacity = spriteCount });
    for (var index = 0; index < spriteCount; index++)
    {
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(index % 1000, index / 1000),
            Size = new Vector2(1f),
            Layer = index % 8,
            OrderInLayer = index,
            Sampling = SpriteSampling2D.Linear
        });
    }
    store.PublishSnapshot();
    scene.Step(1d / 60d);
    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    long draws = 0;
    for (var frame = 0; frame < iterations; frame++)
    {
        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(1920, 1080, frame, 1, frame, ColorRgba2D.Black));
        draws += encoder.Finish().DrawCallCount;
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"sprite-plan-{spriteCount}x{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, draws={draws}");
}


static void RunIncrementalSpritePublication()
{
    const int spriteCount = 100_000;
    const int dirtyCount = 1_000;
    const int iterations = 100;
    using var store = new SpriteStore2D(spriteCount);
    var handles = new SpriteHandle2D[spriteCount];
    for (var index = 0; index < spriteCount; index++)
        handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(index % 1000, index / 1000), OrderInLayer = index });
    store.PublishSnapshot();

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var frame = 0; frame < iterations; frame++)
    {
        var start = (frame * dirtyCount) % (spriteCount - dirtyCount);
        for (var i = 0; i < dirtyCount; i++)
            store.SetPosition(handles[start + i], new Vector2((start + i) % 1000 + frame * 0.01f, (start + i) / 1000));
        if (!store.PublishSnapshot()) throw new InvalidOperationException("Sprite snapshot publication was unexpectedly blocked.");
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"sprite-publish-{dirtyCount}-of-{spriteCount}x{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes");
}


static void RunSpriteMutationWriter()
{
    const int spriteCount = 100_000;
    const int dirtyCount = 1_000;
    const int iterations = 200;
    using var store = new SpriteStore2D(spriteCount);
    var handles = new SpriteHandle2D[spriteCount];
    for (var index = 0; index < spriteCount; index++)
        handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(index, 0f) });

    // Warm mutation scratch to the measured dirty-set size.
    using (var warmup = store.BeginMutationBatch())
        for (var index = 0; index < dirtyCount; index++) warmup.SetPosition(handles[index], new Vector2(index, 1f));

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var frame = 0; frame < iterations; frame++)
    {
        using var mutations = store.BeginMutationBatch();
        for (var local = 0; local < dirtyCount; local++)
        {
            var index = 49_500 + local;
            mutations.SetPosition(handles[index], new Vector2(index, frame * 0.01f));
            mutations.SetTint(handles[index], new ColorRgba2D(0.7f, 0.8f, 1f, 1f));
        }
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"sprite-mutation-writer-{dirtyCount}-of-{spriteCount}x{iterations}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, change-version={store.ChangeVersion}");
}


static void RunRetainedSpritePatches()
{
    const int spriteCount = 100_000;
    const int dirtyCount = 1_000;
    using var resources = new RhiResourceRegistry2D();
    using var scene = new Scene2D();
    using var store = new SpriteStore2D(spriteCount);
    using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D
    {
        InitialSpriteCapacity = spriteCount,
        DirtyRangeMergeGapInstances = 2,
        MaximumDirtyUploadRanges = 256
    });
    var handles = new SpriteHandle2D[spriteCount];
    for (var index = 0; index < spriteCount; index++)
    {
        handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(-500f + index % 1000, -50f + index / 1000),
            Size = Vector2.One,
            OrderInLayer = index
        });
    }
    store.PublishSnapshot();
    scene.Step(1d / 60d);
    for (var frame = 0; frame < 3; frame++)
    {
        var warmup = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(warmup, new RhiFrameContext2D(1280, 720, frame, 1, frame, ColorRgba2D.Black));
        _ = warmup.Finish();
    }

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    const int start = 49_500;
    for (var index = 0; index < dirtyCount; index++)
    {
        var handle = handles[start + index];
        var descriptor = store.GetDescriptor(handle);
        store.SetPosition(handle, descriptor.Position + new Vector2(0.25f, 0f));
    }
    store.PublishSnapshot();
    var encoder = new RhiCommandEncoder2D(resources);
    renderer.RecordFrame(encoder, new RhiFrameContext2D(1280, 720, 3, 1, 3, ColorRgba2D.Black));
    _ = encoder.Finish();
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    var stats = renderer.LastStatistics;
    Console.WriteLine($"sprite-retained-{dirtyCount}-of-{spriteCount}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, uploaded={stats.UploadedInstanceBytes}, ranges={stats.UploadRangeCount}, visible={stats.VisibleSprites}, culled={stats.CulledSprites}, patched={stats.PatchedInstances}, candidates={stats.SpatialCandidates}, apply={stats.SnapshotApplyMilliseconds:0.000}ms, plan={stats.ViewPlanningMilliseconds:0.000}ms, upload-plan={stats.UploadPlanningMilliseconds:0.000}ms");
}


static void RunRetainedSpriteRateMismatch()
{
    const int spriteCount = 100_000;
    const int dirtyCount = 1_000;
    const int renderFramesPerCase = 20;
    using var resources = new RhiResourceRegistry2D();
    using var scene = new Scene2D();
    using var store = new SpriteStore2D(spriteCount);
    using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D
    {
        InitialSpriteCapacity = spriteCount,
        DirtyRangeMergeGapInstances = 2,
        MaximumDirtyUploadRanges = 512
    });

    var handles = new SpriteHandle2D[spriteCount];
    var basePositions = new Vector2[spriteCount];
    for (var index = 0; index < spriteCount; index++)
    {
        var position = new Vector2(-2_000f + (index % 500) * 8f, -800f + (index / 500) * 8f);
        basePositions[index] = position;
        handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = position,
            Size = new Vector2(6f),
            OrderInLayer = index
        });
    }
    store.PublishSnapshot();

    // Prime planner, all frame-in-flight retained segments, and journal baseline.
    for (var frame = 0; frame < 4; frame++)
    {
        var warmup = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(warmup, new RhiFrameContext2D(1280, 720, frame, 1, frame, ColorRgba2D.Black));
        _ = warmup.Finish();
    }

    foreach (var rate in new[]
    {
        (ProducerHz: 120, RenderHz: 60, PublicationsPerRender: 2),
        (ProducerHz: 120, RenderHz: 30, PublicationsPerRender: 4),
        (ProducerHz: 240, RenderHz: 60, PublicationsPerRender: 4),
        (ProducerHz: 240, RenderHz: 30, PublicationsPerRender: 8)
    })
    {
        var publicationsPerRender = rate.PublicationsPerRender;
        var before = GC.GetAllocatedBytesForCurrentThread();
        var stopwatch = Stopwatch.StartNew();
        long uploadedBytes = 0;
        long rawChangeRecords = 0;
        long coalescedSlots = 0;
        var fullRebuilds = 0;
        var frameNumber = 10_000L + publicationsPerRender * 1_000L;

        for (var renderFrame = 0; renderFrame < renderFramesPerCase; renderFrame++)
        {
            for (var publication = 0; publication < publicationsPerRender; publication++)
            {
                const int start = 49_500;
                var phase = renderFrame * publicationsPerRender + publication + 1;
                using (var mutations = store.BeginMutationBatch())
                {
                    for (var local = 0; local < dirtyCount; local++)
                    {
                        var index = start + local;
                        var position = basePositions[index] + new Vector2(MathF.Sin((phase + local) * 0.01f) * 0.75f, 0f);
                        mutations.SetTransform(handles[index], position, new Vector2(6f), 0f, new Vector2(0.5f));
                    }
                }
                if (!store.PublishSnapshot()) throw new InvalidOperationException("Sprite snapshot publication was unexpectedly blocked.");
            }

            var encoder = new RhiCommandEncoder2D(resources);
            renderer.RecordFrame(encoder, new RhiFrameContext2D(1280, 720, frameNumber++, 1, frameNumber, ColorRgba2D.Black));
            _ = encoder.Finish();
            var stats = renderer.LastStatistics;
            uploadedBytes += stats.UploadedInstanceBytes;
            rawChangeRecords += stats.SpriteChangeRecords;
            coalescedSlots += stats.SpriteChangedSlots;
            if (stats.SpriteFullRebuild) fullRebuilds++;
        }

        stopwatch.Stop();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Console.WriteLine(
            $"sprite-rate-mismatch-{rate.ProducerHz}Hz-producer-{rate.RenderHz}Hz-render ({publicationsPerRender} pub/render): " +
            $"{stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, full-rebuilds={fullRebuilds}, " +
            $"raw-changes={rawChangeRecords / renderFramesPerCase:N0}/frame, coalesced={coalescedSlots / renderFramesPerCase:N0}/frame, " +
            $"uploaded={uploadedBytes / renderFramesPerCase / 1024d:0.0} KiB/frame");
    }
}


static void RunMassiveCameraChunkCulling()
{
    foreach (var spriteCount in new[] { 100_000, 250_000, 1_000_000 })
    {
        RunMassiveCameraChunkCullingCase(spriteCount);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}

static void RunMassiveCameraChunkCullingCase(int spriteCount)
{
    const int measuredFrames = 240;
    var columns = (int)Math.Ceiling(Math.Sqrt(spriteCount));
    using var store = new SpriteStore2D(spriteCount);
    for (var index = 0; index < spriteCount; index++)
    {
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2((index % columns) * 8f, (index / columns) * 8f),
            Size = new Vector2(6f),
            OrderInLayer = index
        });
    }
    if (!store.PublishSnapshot()) throw new InvalidOperationException("Massive camera benchmark failed to publish initial sprite snapshot.");

    var planner = new SpriteRenderPlanner2D(
        renderChunkTargetSize: 1024,
        renderChunkMaximumExtent: 8192f);
    var camera = new Avalonia2D.Scene.Cameras.Camera2D
    {
        VirtualResolution = new Vector2(1920f, 1080f),
        PixelSnapping = false
    };

    using (var snapshot = store.AcquireSnapshot())
    {
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        _ = planner.BuildView(0, camera.CreateView(new Vector2(1920f, 1080f)));
    }

    for (var warmup = 0; warmup < 32; warmup++)
    {
        camera.Position = new Vector2(warmup * 17f, warmup * 9f);
        _ = planner.BuildView(0, camera.CreateView(new Vector2(1920f, 1080f)));
    }

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    long chunkTests = 0;
    long chunkHits = 0;
    long submitted = 0;
    double orderingMs = 0d;
    for (var frame = 0; frame < measuredFrames; frame++)
    {
        var x = (frame * 31f) % Math.Max(1f, columns * 8f);
        var y = (frame * 13f) % Math.Max(1f, (spriteCount / Math.Max(1, columns)) * 8f);
        camera.Position = new Vector2(x, y);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(1920f, 1080f)));
        chunkTests += plan.ChunkTests;
        chunkHits += plan.SubmittedRenderChunkCount;
        submitted += plan.InstanceCount;
        orderingMs += plan.OrderingMilliseconds;
        if (plan.StructureChanged || plan.PatchCount != 0)
            throw new InvalidOperationException("Camera-only benchmark unexpectedly changed retained sprite structure/data.");
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine(
        $"sprite-camera-chunks-{spriteCount}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms/{measuredFrames} frames, " +
        $"{allocated} bytes, chunks={chunkTests / measuredFrames:N0} tested/frame, {chunkHits / measuredFrames:N0} submitted/frame, " +
        $"gpu-candidates={submitted / measuredFrames:N0}/frame, ordering={orderingMs / measuredFrames:0.000000}ms/frame");
}


static void RunTextureAtlasPacking()
{
    const int regionCount = 10_000;
    using var resources = new RhiResourceRegistry2D();
    using var textures = new SpriteTextureRegistry2D(resources);
    var builder = new TextureAtlasBuilder2D();
    var pixels = new byte[8 * 8 * 4];
    for (var offset = 0; offset < pixels.Length; offset += 4)
    {
        pixels[offset] = 180;
        pixels[offset + 1] = 220;
        pixels[offset + 2] = 255;
        pixels[offset + 3] = 255;
    }
    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    for (var index = 0; index < regionCount; index++)
        builder.Add($"region-{index:D5}", 8, 8, pixels, SpriteAlphaMode2D.Premultiplied);
    var result = builder.Build(textures, new TextureAtlasOptions2D
    {
        PageWidth = 2048,
        PageHeight = 2048,
        MaximumPages = 2,
        PaddingPixels = 1,
        ExtrusionPixels = 1,
        Srgb = false,
        PackingPolicy = TextureAtlasPackingPolicy2D.BestAreaFitDescending
    });
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    var stats = result.Atlas.GetStatistics();
    Console.WriteLine($"atlas-pack-{regionCount}: {stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, pages={stats.PageCount}, uploads={stats.UploadOperations}");
    result.Atlas.Dispose();
}


static void RunPhysicsBroadPhaseAndSolver()
{
    const int columns = 80;
    const int rows = 50;
    const int dynamicCount = 256;
    const int measuredSteps = 240;
    using var world = new World2D(columns * rows + dynamicCount + 16);
    using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
    {
        Gravity = new Vector2(0f, 120f),
        VelocityIterations = 8,
        PositionIterations = 4,
        BroadPhaseFatMargin = 2f,
        WarmStarting = true
    }, initialCapacity: columns * rows + dynamicCount + 16);

    // Dense retained static field: broad-phase queries should walk the dynamic tree, never linearly scan every fixture.
    for (var y = 0; y < rows; y++)
    {
        for (var x = 0; x < columns; x++)
        {
            var node = world.CreateNode(transform: new Transform2D(new Vector2(x * 12f, 260f + y * 12f))).Handle;
            physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(node, new Vector2(10f)));
        }
    }
    for (var i = 0; i < dynamicCount; i++)
    {
        var node = world.CreateNode(transform: new Transform2D(new Vector2(120f + (i % 32) * 10f, -160f + (i / 32) * 10f))).Handle;
        physics.CreateBody(PhysicsBodyDescriptor2D.DynamicCircle(node, 3.5f, 1f) with
        {
            AllowSleep = false,
            Continuous = (i & 15) == 0
        });
    }

    // Warm tree, contact cache and query scratch before allocation measurement.
    Span<PhysicsBodyHandle2D> hits = stackalloc PhysicsBodyHandle2D[128];
    for (var i = 0; i < 16; i++)
    {
        physics.Step(1f / 120f);
        _ = physics.OverlapAabb(new Vector2(100f, 200f), new Vector2(500f, 500f), hits);
    }

    var before = GC.GetAllocatedBytesForCurrentThread();
    var stopwatch = Stopwatch.StartNew();
    long pairs = 0;
    long contacts = 0;
    long warm = 0;
    long queryHits = 0;
    for (var step = 0; step < measuredSteps; step++)
    {
        var stats = physics.Step(1f / 120f);
        pairs += stats.BroadPhasePairs;
        contacts += stats.Contacts;
        warm += stats.WarmStartedContacts;
        var x = 80f + (step % 120) * 4f;
        queryHits += physics.OverlapAabb(new Vector2(x, 240f), new Vector2(x + 96f, 420f), hits);
    }
    stopwatch.Stop();
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine(
        $"physics-tree-{physics.Count}-bodies-{physics.FixtureCount}-fixtures-{measuredSteps}-steps: " +
        $"{stopwatch.Elapsed.TotalMilliseconds:0.000} ms, {allocated} bytes, " +
        $"pairs={pairs / measuredSteps:N0}/step, contacts={contacts / measuredSteps:N0}/step, " +
        $"warm={warm / measuredSteps:N0}/step, query-hits={queryHits / measuredSteps:N0}/step");
}
