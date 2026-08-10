namespace Avalonia2D.Demo.Scenes;

public sealed class RetainedDirtyRangesDemo2D : IDemoScene2D
{
    public string Name => "CPU stress: 100k sprites + async publications";
    public string Description => "Stage 8.5 keeps the Stage 8.4 massive-sprite regression scene: 100,000 globally ordered retained sprites with 1,000 batched transform mutations per simulation step. Pan/zoom while simulation runs at 120/240 Hz against 30/60 Hz rendering: camera motion traverses persistent coarse render chunks without rebuilding visible order, surviving chunk ranges stay in one retained GPU mirror, and off-screen members are clipped by the GPU.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.RetainedDirtyRanges;
}


public sealed class NodeAttachedIncrementalDemo2D : IDemoScene2D
{
    public string Name => "Node hierarchy: incremental world patches";
    public string Description => "100,000 sprites are attached across 1,024 World2D nodes. Only a handful of nodes move per fixed step; reverse node→sprite dependencies patch the affected GPU instances and spatial bounds without a global sprite-cache rebuild.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.NodeAttachedIncremental;
}

public sealed class ExplicitReorderableDemo2D : IDemoScene2D
{
    public string Name => "Explicit reorderable batching";
    public string Description => "Sprites intentionally alternate atlas pages in logical order, then opt into one explicit reorderable batch group. The planner may sort only inside that authorized group, reducing texture transitions without weakening strict alpha ordering elsewhere.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.ExplicitReorderable;
}

public sealed class MultipleCamerasTargetsDemo2D : IDemoScene2D
{
    public string Name => "Multiple cameras, scissor and render target";
    public string Description => "Two independent cameras render to the presentation surface in separate passes while a third camera renders into a 512×512 offscreen RHI target using a hardware scissor rectangle. No CPU/Canvas fallback exists.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.MultipleCamerasAndTargets;
}

public sealed class BlendModesSrgbDemo2D : IDemoScene2D
{
    public string Name => "GPU blend modes + sRGB target";
    public string Description => "The same retained sprite workload cycles opaque, cutout, premultiplied-alpha, additive, multiply and screen pipelines. The offscreen path uses an sRGB render target, exercising format-specific pipelines without a CPU compositor fallback.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.BlendModesAndSrgb;
}


public sealed class AssetStreamingHotReloadDemo2D : IDemoScene2D
{
    public string Name => "Assets: async residency + hot reload";
    public string Description => "A procedural RGBA8 asset is decoded asynchronously, queued for bounded GPU upload, then atomically replaces a tile definition only after atlas residency is ready. The same path is used by memory/file/http providers; no bitmap/CPU rendering fallback exists.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.AssetStreamingAndHotReload;
}

public sealed class MassiveTilemapPickingDemo2D : IDemoScene2D
{
    public string Name => "Stage 9.6: isometric massive world + picking";
    public string Description => "A diamond-isometric Int64-coordinate tilemap renders only camera-visible retained chunk GPU buffers. Click/touch uses projection-correct picking; streaming, area/ray queries and large-world rebasing share the same split-origin coordinate model without absolute float coordinates.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.MassiveTilemapAndPicking;
}


public sealed class GpuTextVectorClippingDemo2D : IDemoScene2D
{
    public string Name => "Stage 9.5: shaped text + GPU vector paint + stencil";
    public string Description => "Glyph-ID shaping feeds SDF/MSDF atlas text; adaptive curves, dashed strokes, radial/linear GPU gradients and coverage-fringe vector meshes render with nested hardware stencil clips. CPU work is shaping/tessellation only; rasterization remains GPU-only.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.GpuTextVectorClipping;
}

public sealed class AnimationGpuParticlesDemo2D : IDemoScene2D
{
    public string Name => "Animation + 80k GPU particles";
    public string Description => "A zero-allocation animation track moves the emitter while 80,000 particle states are simulated by portable OpenGL/WebGL2 transform feedback and rendered by instancing. There is deliberately no CPU particle-simulation fallback.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.AnimationGpuParticles;
}

public sealed class LightingPostFxDemo2D : IDemoScene2D
{
    public string Name => "2D lighting + bloom/color grading";
    public string Description => "RenderGraph builds albedo/normal/occlusion surfaces, composites three GPU point lights, then runs half-resolution bloom, separable blur and color grading before presentation. Resize safely releases dependent bind groups before graph attachments.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.LightingAndPostFx;
}


public sealed class PhysicsComponentsSerializationDemo2D : IDemoScene2D
{
    public string Name => "Physics2D + components + serialization";
    public string Description => "96 dynamic rigid boxes collide through the native 2D impulse solver. Physics writes only changed World2D transforms; authoring data lives in dense typed components and the running scene is serialized with stable asset references through the versioned scene format.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.PhysicsComponentsSerialization;
}


public sealed class UnifiedEngineLayersDemo2D : IDemoScene2D
{
    public string Name => "Stage 10.1-10.4: array atlases + retained Text 3.0";
    public string Description => "Stage 10.1-10.6 showcase. One unified graphics pass combines built-ins with a Material2D RenderFeature, Texture2DArray sprites/tiles/text, GPU tile animation and sparse billion-coordinate tile sentinels. Text style/transform still patch without re-shaping.";
    public Stage6DemoMode2D Mode => Stage6DemoMode2D.UnifiedEngineLayers;
}
