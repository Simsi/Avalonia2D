# Stage 10.3 + 10.4 architecture handoff — Texture/Atlas/Streaming 5.0 + Text 3.0

Date: 2026-08-09. Package identity remains `0.1.0-alpha.9.10`; this is an architectural milestone, not an API-freeze release.

## Non-negotiable baseline

- .NET 8 / SDK 8.0.100 and Avalonia 11.2.5 remain pinned.
- Windows/OpenGL and Browser/WebGL2 use the same RHI/render contracts.
- GPU-defined rendering features do not have Canvas2D/WebGL1/software/CPU-raster fallbacks. Missing required capabilities fail explicitly.
- CPU shaping, asset compilation, texture preprocessing and geometry preparation are allowed semantic/preparation work; final sprite/tile/glyph rasterization remains GPU-only.
- Breaking pre-1.0 changes are intentional when they remove an inferior hot path.

## Stage 10.3 — Texture/Atlas/Streaming 5.0

### One texture contract

`SpriteTextureRegistry2D` now creates sampled RGBA sprite textures as `RhiTextureDimension2D.Texture2DArray` in every case. A standalone texture is a one-layer array. There is no alternate `sampler2D` sprite/tile/text path.

The active array-layer limit is published by the initialized RHI backend through `RhiResourceRegistry2D.UpdateDeviceCapabilities`. Before backend initialization the registry uses the portable 256-layer floor. `CreateEmptyRgba8Array` validates against the active limit; it never silently substitutes a non-array texture.

The sprite instance ABI adds `TextureLayer` and is now 56 bytes. Tile instances reuse their former reserved word as `TextureLayer`, so their 52-byte ABI remains stable. Sprite and tile shaders use `sampler2DArray` and sample `vec3(uv, layer)`.

### Retained atlas array pools

`TextureAtlas2D` logical pages are no longer one GPU texture each. Pages acquire one layer from retained `ArrayPoolState` objects. `TextureAtlasOptions2D.ArrayLayersPerPool == 0` means use the active hardware limit, bounded by `MaximumPages`; an explicit value is clamped to the hardware limit. When the current pools have no layer, another array is created. This is bounded multi-array overflow, not a fallback renderer.

Removing the final region from a logical page releases only its layer reservation. The underlying GPU array stays retained until atlas disposal, which avoids texture destruction/recreation churn and keeps bind-group identity stable. `AtlasRegionInfo2D` and `AtlasPageInfo2D` expose `ArrayPoolIndex` and `TextureLayer`. `AtlasSpriteExtensions2D` and `AtlasTileExtensions2D` carry those bindings into instance descriptors.

A draw batch is therefore split by physical array texture, not by logical atlas page. Pages that share a pool can render under one texture binding while selecting their layer per instance.

### Upload staging

Atlas extrusion and straight-alpha premultiplication write directly into one `ArrayPool<byte>` staging buffer and immediately publish that span to the RHI upload arena. Glyph distance-field expansion to RGBA uses the same pooled staging model. Ordinary non-tight/straight-alpha sprite updates also use pooled staging; `CreateRgba8` writes directly into the retained bootstrap allocation instead of allocating a second full-size conversion array.

Do not reintroduce `new byte[fullTexture] -> premultiply copy -> atlas copy -> RHI copy` chains in streaming paths. The RHI registry owns the durable upload lifetime after `WriteTextureRegion` returns.

### Offline compiled texture/atlas containers

`CompiledTextureAsset2D` is the runtime representation for precompiled texture arrays with explicit layer/mip subresources, sRGB flag and extrusion metadata. `CompiledTextureAssetImporter2D` uses versioned `A2DTEX3` content and uploads every layer/mip directly into one GPU array without runtime mip generation.

`CompiledTextureAtlasAsset2D` stores one or more compiled texture-array pools plus named region→pool/layer/UV mappings. `CompiledTextureAtlasAssetImporter2D` uses `A2DATL3`, embedding `A2DTEX3` pools and deterministic region metadata. `CompiledTextureAtlasGpu2D` owns the uploaded pool textures and resolves a named region to `Texture + TextureLayer + UV`.

Compiled atlas region metadata is validated against the physical pool dimensions and array-layer range before GPU upload; invalid offline metadata fails explicitly rather than being clamped or sampled out of bounds.

These containers are the production/offline direction. Runtime source import/packing remains useful for editor/dev workflows, but shipped assets should increasingly arrive preprocessed.

## Stage 10.4 — Text 3.0

### Semantic revisions instead of descriptor-wide invalidation

`TextScene2D` now publishes four independent revisions per block:

- `ContentRevision`: text, font identity, font size/scale, wrap/layout/shaping semantics;
- `StyleRevision`: span colors plus outline/shadow effect data;
- `TransformRevision`: block position or bound node;
- `OrderingRevision`: layer/order/visibility.

`TextRenderer2D` retains a state object per text block. Content changes rebuild only that block. Transform changes translate retained local glyph transforms and patch GPU instances. Style changes patch retained colors/effect parameters. Ordering changes use the authoritative retained ordering synchronization but preserve compatible block layout state.

### Retained shaping and local-layout caches

`TextShapingCache2D` is bounded and keyed only by shaping semantics, fallback-font identities, shaper identity and shaper revision. Colors, effects, position and ordering are deliberately excluded.

`TextLayoutCache2D` is also bounded and stores glyph placements in block-local coordinates. Position therefore cannot invalidate layout. The layout key adds wrapping width, line-height, alignment and wrap mode to the shaping key.

`TextRendererStatistics2D` exposes layout/shaping hit/miss counters and rebuilt-layout count. After warm-up, changing only position/color/outline/shadow must not increase layout/shaping misses.

### Texture-array glyph rendering and effects

`GlyphAtlas2D` uses the Stage 10.3 atlas pool, so glyph pages sharing one array are one texture-binding domain. The text GPU instance ABI is 72 bytes and carries texture layer, fill color, outline color, shadow color and effect parameters. The fragment shader is a `sampler2DArray` SDF/MSDF path with GPU fill/outline/shadow compositing. There is no CPU glyph raster fallback.

`TextEffect2D` provides outline width/color and shadow color/offset/softness. Rich spans retain independent colors without invalidating shaping when only color changes.

### Production shaping capability contract

`ITextShaperCapabilities2D` declares what a shaping backend actually guarantees. `ExternalTextShaper2D` is the integration point for a HarfBuzz/ICU-grade or other production backend and has an explicit revision so external font/shaping state can invalidate retained caches safely.

`TextShapingContract2D.GetRequiredCapabilities` combines explicit descriptor requirements with automatic safety detection. Indic/complex-script blocks automatically require `IndicComplexShaping`; mixed strong LTR+RTL blocks automatically require full `UnicodeBidi`. If the active backend does not advertise the required capability, shaping throws `NotSupportedException` instead of silently producing approximate text.

`OpenTypeTextShaper2D` remains a portable subset: grapheme-aware fallback, simple directional runs, Arabic contextual forms, compiled ligatures/pair positioning and combining marks. It deliberately does not advertise full Unicode BiDi, Indic shaping, language-system processing or variable-font layout.

### Fonts and CFF/CFF2

`FontCompilerRouter2D` inspects sfnt outlines. The built-in `PortableTrueTypeFontCompiler2D` accepts only TrueType `glyf/loca`. CFF/CFF2 never route into it and never invoke a software raster fallback. A registered production `IFontCompiler2D` may compile those outlines; otherwise the engine fails with guidance to use the offline pipeline.

`A2DFONT3` is the current compiled font container. It preserves glyph distance fields, kerning, joining/ligature/pair-positioning metadata and the complete Unicode→glyph mapping needed by offline/production compilers. `OpenTypeFontAssetImporter2D.ProductionCompiler` is the explicit runtime plugin hook when source sfnt import is desired.

## Canonical demo and diagnostics

`Stage101102UnifiedEngineDemo2D` remains the canonical shared Desktop+Browser scene, now covering Stages 10.1–10.4. It creates two full logical atlas pages inside one retained texture-array pool and uses them from both sprites and tile definitions. Dynamic text has multiple colored spans plus GPU outline/shadow.

Every simulation update changes text position/effect only; text content changes at a much lower cadence. This makes the HUD/cache counters a direct regression signal: high-frequency transform/style mutations should hit retained layout/shaping caches rather than rebuild them.

Desktop JSONL remains `logs/avalonia2d-stage10.jsonl`. Preserve `stage10.unified`, sprite/tilemap/text subsystem statistics, array-pool counts, layout/shaping cache counters, RHI residency and full exception data in diagnostic bundles.

## Validation and environment limitation

Highest static gate:

```bash
node eng/validate-stage103104.mjs
```

It chains Stage 2→10.2 and checks the texture-array ABI, backend capability publication, retained atlas pools, pooled staging, A2DTEX3/A2DATL3, Text 3.0 semantic revisions/caches, production shaping capability enforcement, A2DFONT3/CFF routing, demo coverage and no forbidden renderer fallback tokens.

The archive-generation environment has Node but no executable .NET SDK/Roslyn and no physical GPU. Therefore the following remain mandatory on a real development/CI machine:

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

Then run Desktop/OpenGL and Browser/WebGL2 and verify array textures, context recreation, dynamic atlas updates, text effects/cache counters and unified pass counts.

## Next-stage prerequisites

Stage 10.5 should build on these contracts rather than bypass them:

- materials/custom draw producers should bind array-backed texture resources and carry layer indices where appropriate;
- retained parameter blocks should avoid per-frame managed material dictionaries;
- RenderGraph transient buffers/heaps must preserve the existing opt-in pass-fusion semantics;
- custom GPU features must fail on missing required capabilities, not switch to CPU rasterization;
- Text/atlas resource ownership should remain centralized so custom materials can reuse stable texture arrays and bind groups.
