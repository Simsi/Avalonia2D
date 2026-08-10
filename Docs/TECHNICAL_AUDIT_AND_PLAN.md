# Canonical development plan — Stage 11.x active roadmap

Owner constraints: keep **.NET 8 / SDK 8.0.100 + Avalonia 11.2.5** unchanged unless explicitly requested; Windows/OpenGL and Browser/WebGL2 are mandatory; no software/CPU raster fallback may substitute for a GPU-defined feature; breaking pre-1.0 changes are allowed when they improve the engine.

The Stage 10.x architecture remains the historical baseline (including Stage 10.9 and Stage 10.10), but the post-10.10 audit corrected two conclusions: general visual animation was not yet connected end-to-end to the canonical renderer/API, and the existing production harness did not provide causal OFF/ON telemetry for the reported animation FPS regression. Stage 11.x is therefore the active optimization roadmap.

1. **Stage 11.1 — Performance Observatory + canonical 2D Showcase — COMPLETE.** Added phase-level `EngineStepPerformance2D`, bounded `PerformanceObservatory2D`, OFF/ON animation comparison, JSON/JSONL diagnostics, animation-state upload counters and a 10k/100k/1M × 0/100/1k/10k/50k/100k × 60/120/240 simulation × 30/60/120/144/165/240 render stress matrix in the existing Desktop+Browser showcase catalog.
2. **Stage 11.2 — Animation 4.0 GPU-first visual animation — COMPLETE IN SOURCE.** `Entity2D.AddAnimation` now uses `VisualAnimationPlayer2D`; visual Position/Size/Rotation/Pivot/UV/Tint/Opacity keyframes are compiled to RGBA32F GPU data textures and sampled in the sprite vertex shader. Playback state changes are retained K-sized uploads; elapsed time alone creates no SpriteStore mutation/publication/state upload. Two-layer property-masked GPU crossfade and conservative retained culling envelopes are implemented. Legacy CPU animation remains explicit simulation/custom-data functionality only, never fallback.
3. **Stage 11.3 — Sprite/Unified Renderer 4.0 — COMPLETE IN SOURCE.** Prepared views build direct contiguous layer→batch spans once; the unified queue carries the prepared sprite-layer ordinal for O(1) dispatch. Visible batches compile pipeline/bind/instance-slice draw signatures before recording, consecutive sprite packets preserve state only when safe, and fragmentation telemetry is exported. A static/animated shader split remains deliberately deferred until hardware captures prove it wins.
4. **Stage 11.4 — Visibility/Culling 4.0 — COMPLETE IN SOURCE.** Grow-only bounds were replaced by flat per-chunk aggregate trees. Sparse motion refits one leaf plus O(log C) ancestors, so chunk roots shrink as well as expand; the outer hierarchy is updated once per dirty chunk. GPU-biased whole-chunk submission remains, and instance-only changes whose root/batches do not change reuse cached camera visibility.
5. **Stage 11.5 — RHI 4.0 — COMPLETE IN SOURCE.** Immutable command-recording descriptors/compiled pipeline metadata are lock-free; draw range validation uses cached binding capacities, frame-resource reference deduplication is O(1), and Sprite/Shape/Text/Vector sparse dynamic uploads use one bulk registry transaction per destination buffer.
6. **Stage 11.6 — OpenGL/WebGL2 Executor 4.0 — COMPLETE IN SOURCE.** VAO invariant attribute state is compiled once, slot/binding lookup is indexed, and WebGL packet ABI v6 retains exact recurring command streams so cache-hit submissions transmit no command body and replay predecoded JS values.
7. **Stage 11.7 — GPU Resource/Material/Texture Architecture 6.0 — COMPLETE IN SOURCE.** Texture-array pools are physically byte-bounded and empty pools are released; asset atlases are `GpuMutable` with hard physical residency admission/restoration from authoritative assets; structurally identical material parameter blocks share aligned packed uniform tables/bind groups; general GPU animation has explicit precision policy and owner-restored data textures.
8. **Stage 11.8 — Performance convergence for Text/Vector/Shape/Tilemap/Lighting/Particles — COMPLETE IN SOURCE.** Vector flattening is revision/tolerance retained and long-path authoring no longer rescans commands; lighting submits a dense retained active-light set rather than slot high-water; RenderGraph pooling exports reuse/miss/eviction telemetry and trims only the required free budget. Existing Text/Shape/Tilemap/Particles GPU-only paths remain canonical where no new source-level bottleneck was proven.
9. **Stage 11.9 — Public API 2.0 + Assets/Serialization/Editor redesign.** Freeze the external surface only after hot-path architecture stabilizes; separate visual and simulation animation semantics and compile authoring strings to runtime IDs.
10. **Stage 11.10 — Production hardening and pre-1.0 RC.** Full Windows/OpenGL + Browser/WebGL2 hardware evidence, high-refresh matrix, million-object stress, massive animation, context recovery, soak/memory/input latency, final docs and release tooling.

Current checkpoint is **0.1.0-alpha.11.8.1** after a control/debug pass over Stages 11.1–11.8. Stages 11.1 through 11.8 are implemented in source and the 11.8.1 corrective gate closes the source-level gaps found during the control pass; promotion claims remain blocked on external managed compilation/xUnit and real GPU execution because the packaging environment has neither .NET SDK nor a physical GPU. Current handoff: `HANDOFF.md`; implementation details: `Docs/PERFORMANCE_OBSERVATORY_GPU_ANIMATION_11_1_11_2.md`, `Docs/SPRITE_UNIFIED_VISIBILITY_11_3_11_4.md`, and `Docs/RHI_EXECUTOR_11_5_11_6.md`, and `Docs/GPU_RESOURCES_SUBSYSTEM_CONVERGENCE_11_7_11_8.md`.

---

## Historical audit/plan context

# Технический аудит Avalonia3D и скорректированный план разработки 2DEngine

Дата аудита: 2026-08-07

## Активный roadmap после повторного Stage 7.0 CPU-аудита

Этот раздел имеет приоритет над историческим roadmap ниже. Первоначальные десять этапов были фактически завершены к Stage 7.0, однако реальный Windows-профиль 100k sprites выявил архитектурный CPU cliff: renderer требовал соседнюю sprite publication `N+1`, поэтому более быстрый simulation producer вызывал полный rebuild 100k sprite cache при любом пропуске публикации.

Жёсткие продуктовые ограничения остаются прежними:

- Avalonia строго **11.2.5**;
- Windows/OpenGL и Browser/WebGL2 — обязательные production targets;
- не допускаются Canvas2D, WebGL1, software raster или CPU rendering fallback;
- breaking changes разрешены, если они улучшают архитектуру;
- performance contract должен проверять реальный producer/consumer rate mismatch, а не только `publish -> render` 1:1.

### 1. Stage 8.1 — CPU Hot-Path Recovery, async publication correctness и Showcase — **выполнено**

- Добавлен bounded render-visible journal для sprite publications по модели World2D.
- Renderer может прочитать объединённые изменения через любое число пропущенных simulation publications.
- Изменения coalesce-ятся по `slot + change mask`; один sprite обновляется один раз из финального immutable snapshot.
- Full rebuild допускается только на bootstrap/version rewind/реальный history gap.
- Убрана безусловная render invalidation на каждый `FixedUpdated`; добавлены actual world/camera publication signals.
- Camera/input/step publication отвязана от world mutation publication.
- Добавлен CPU phase profiler: snapshot/spatial/order/upload planning, frame record/submit, RHI delta/prepare/execute, simulation step.
- Canonical Desktop+Browser demo получил rate controls 60/120/240 Hz simulation и 30/60/120 FPS rendering, Stage 8.1 HUD и structured performance logs.
- Добавлены skipped-publication regression tests 1/2/5/12/120 и benchmark matrix 120/60, 120/30, 240/60, 240/30.

Подробности: `Docs/CPU_HOT_PATH_RECOVERY_8_1.md`.

### 2. Stage 8.2 — Zero-allocation Sprite Pipeline 3.0 — **выполнено**

- Удалён `InstanceVersions` mirror и O(N visible) scan из retained incremental upload planning.
- Planner теперь выдаёт точные `PatchIndices` для изменённых GPU instances и отдельный `StructureVersion` для реальных layout rebuilds.
- Frame-in-flight mirrors накапливают только пропущенные K patches; structural reorder инвалидирует все mirrors даже при неизменном instance count.
- `SpriteSpatialIndex2D` переведён с `Dictionary<long, Cell>` на flat open-addressed cell tables + intrusive struct membership slab; `Clear()` сохраняет capacity.
- Малые transform updates, остающиеся в том же cell range/tier, больше не unlink/relink spatial membership.
- Добавлен stack-only `SpriteMutationWriter2D`: hot-loop setters пишут в SoA напрямую, а journal mask coalesce-ится до одной записи на уникальный sprite.
- `SetTransforms` использует тот же coalesced mutation path; 100k stress demo больше не держит 100k transform-update scratch array.
- Добавлены allocation/patch/mirror/spatial regression tests и mutation-writer benchmark.

Подробности: `Docs/ZERO_ALLOCATION_SPRITE_PIPELINE_8_2.md`.

### 3. Stage 8.3 — RHI Streaming/Registry 3.0 и render scheduling — **выполнено**

- Удалён generic `object Payload`: create/buffer/texture/destroy changes представлены typed inline fields, поэтому buffer/texture update structs больше не boxing-ятся в journal hot path.
- `Queue` + LINQ/`ImmutableArray` delta materialization заменены bounded ring journal на 8192 записей; incremental capture использует binary search по serial и возвращает borrowed logical ring view без копирования K change-record structs. `RhiRegistryDeltaBuffer2D` остаётся только reusable scratch для редкого full reconstruction.
- Buffer/texture update records ссылаются на reconstructible retained mirrors; временный tight texture `byte[]` и full-snapshot data clones удалены.
- Consecutive compatible buffer writes coalesce-ятся в один retained range; compatible texture writes coalesce-ятся вертикально без нарушения global serial order.
- OpenGL переиспользует upload bindings в пределах delta и применяет retained texture row stride через `GL_UNPACK_ROW_LENGTH`.
- WebGL2 пакует strided texture rows напрямую в persistent high-water packet buffer; wire ABI остаётся v3.
- `RenderSurface2D.RecordFrame` использует frame resource transaction: buffer/texture writes текущего frame не создают recursive render invalidation. Для внешних bulk updates добавлен `BeginUpdateBatch()`.
- Notification decision выполняется внутри уже захваченного registry lock, без второго monitor enter/exit на каждый hot write.
- Добавлены RHI coalescing/notification counters, Stage 8.3 regression tests, benchmark и structured demo logging.

Подробности: `Docs/RHI_STREAMING_REGISTRY_8_3.md`.

### 4. Stage 8.4 — GPU-biased visibility, ordering и massive sprite rendering — **выполнено**

- Введён camera-independent `MasterOrderState`: strict draw order и GPU instance layout теперь retained между кадрами и камерами.
- Camera pan/zoom больше не выполняет per-sprite spatial query и visible-set radix sort; view planner проходит persistent ordered chunk hierarchy.
- Global order разделён на contiguous render chunks с coarse bounds и retained batch ranges. CPU отбрасывает крупные ranges, а GPU естественно clip-ит отдельные off-screen sprites внутри surviving chunks.
- Transform/color/UV/material updates патчат K master outputs; layer/order/create/destroy/renderability topology отделены в explicit structural rebuild path.
- Transform/node updates перестраивают только bounds затронутых chunks и ancestors hierarchy; compatible texture/material changes перестраивают только batch metadata затронутых chunks.
- Все cameras используют один camera-independent retained frame-in-flight instance mirror; camera-only frames после warm-up не делают sprite instance uploads.
- Добавлены chunk/GPU-candidate runtime diagnostics, allocation/correctness tests и camera-motion benchmark 100k/250k/1M logical sprites.

Подробности: `Docs/GPU_BIASED_VISIBILITY_8_4.md`.

### 5. Stage 8.5 — Public API 2.0 и unified scene/component model — **выполнено**

- Старый `EngineWorld2D` удалён без compatibility wrapper; default runtime теперь строится через `Engine2D.CreateBuilder()`.
- Добавлены `EngineScene2D` и lightweight generational `Entity2D` façade для hierarchy/transform/lifetime authoring без engine-side object-per-entity storage.
- В единый entity API включены Sprite/Text/Shape/Tilemap/Camera/Physics/Animation и generic struct components.
- Built-in render bindings хранятся sparse по Node slot; animation/tilemap iteration использует dense arrays. Lifetime cleanup читает `World2D` change journal и сканирует bindings только при реальном history gap.
- Sprite и Physics напрямую node-bound; Stage 8.5 не добавляет O(N) transform-copy synchronization для Text/Shape/Tilemap/Camera.
- Threading contract стал явным: direct authoring — simulation-owner-only; cross-thread UI/network work идёт через bounded `EngineCommandQueue2D`; hot-loop mutation — через `EngineWriters2D`/`SpriteMutationWriter2D`.
- Добавлен `EngineAdvanced2D` как deliberate escape hatch к World/ComponentWorld/SpriteStore/Physics/Assets/Serializer вместо утечки low-level plumbing в обычный API.
- Добавлен `EngineRenderer2D`, который композит существующие GPU Sprite/Tilemap/Shape/Text renderers без CPU raster fallback.
- Добавлен `GpuSurfaceControl2D.BindEngine` для корректной передачи simulation ownership между construction/UI thread и Desktop dedicated worker / Browser cooperative host.
- `Scene2D` получил replaceable primary camera; Text/Shape renderers больше не invalidated на каждый `FixedUpdated`, а реагируют на actual camera publication.
- Добавлены Stage 8.5 public-API/lifetime/threading/writer/animation/camera regression tests, canonical API sample и successor-aware validation cascade.

Подробности: `Docs/PUBLIC_API_2_0_8_5.md`.

### Stage 8.5.1 — отладочный проход по этапам 8.1–8.5 — **выполнено**

После реализации первых пяти пунктов проведена повторная сверка не только по validators, но и по реальным producer/consumer, render-publication, RHI lifetime, generational lifetime и ownership paths.

Исправлены обнаруженные дефекты:

- все scene-bound renderers переведены с mutable `Scene2D.Camera` на опубликованный `CapturePublishedCamera()`;
- VectorMesh больше не invalidated на каждый fixed step, GPU particles получают `CameraPublished`;
- Tilemap renderer привязан к Scene2D publication и не пересоздаётся при замене primary camera;
- delayed `NodeDestroyed` старого поколения больше не может удалить built-ins нового поколения в переиспользованном slot;
- fresh view больше не может подавить patch общего Stage 8.4 retained master GPU mirror;
- borrowed Stage 8.3 RHI delta/mirror теперь защищён submission lease до конца backend consumption, а dependent-resource validation+creation атомарны;
- Stage 8.3 frame-transaction suppression ограничен owner thread: concurrent resource mutation больше не теряет render invalidation; RHI range guards переписаны без `offset + size` signed-overflow holes;
- Engine2D release/claim ownership unit сделаны транзакционными;
- Avalonia `BindEngine` устраняет окно гонки между ownership transfer, callbacks и `FrameSource`, а ошибки rollback больше не маскируют исходную ошибку binding;
- custom sprite views, указывающие на primary camera сцены, используют тот же published camera snapshot; после замены primary camera старая камера корректно становится independently invalidated custom-view camera без hot-path allocations.
- `EngineRenderer2D` получил strong tilemap-topology replacement и aggregate cleanup; disposal binding теперь пытается вернуть simulation ownership даже при ошибке GPU renderer cleanup.

Добавлен successor gate `eng/validate-stage85-debug.mjs` и regressions для каждого критического исправления. Полный отчёт: `Docs/DEBUG_AUDIT_8_5_1.md`.

### 6. Stage 8.6 — Production graphics stack

Полноценная shaping/fallback/Bidi architecture для Text2D, vector paths/strokes/gradients, masks/clipping, render layers/canvases, multi-camera/compositing и portable MSAA/resolve capability model там, где OpenGL/WebGL2 могут честно поддержать одинаковую семантику. Пересмотреть lighting/material/post-FX upload paths.

### 7. Stage 8.7 — Physics2D 2.0

Capsule/polygon/segment/edge/chain, joints, sensors/filtering, CCD/TOI, improved sleeping/solver, shape casts и production spatial queries. Physics — CPU simulation by design; это не render fallback.

### 8. Stage 8.8 — Massive worlds, animation и GPU effects

Полноценный tilemap streaming/paging, infinite/isometric variants при необходимости, animated tiles/collision chunks, animation graphs/state machines, расширенные transform-feedback GPU particles и GPU-oriented effect parameter storage.

### 9. Stage 8.9 — Asset pipeline, serialization и editor/toolchain 2.0

Production importers для textures/fonts/atlases/Tiled/animations/prefabs, browser-safe async streaming, GPU residency budgets, hot reload, versioned migrations и расширенный editor/profiler toolchain. Demo становится feature-validation catalog.

### 10. Stage 8.10 — Production hardening и pre-1.0 API freeze

Windows/OpenGL + Browser/WebGL2 matrix, context-loss/resize/DPI, soak/leak, p50/p95/p99 performance gates, 10k/100k/1M scale, simulation/render mismatch, diagnostic bundles, API audit, удаление legacy/dead code и документация. Только здесь фиксируется pre-1.0 public surface.

Stage 8.1 закрыл катастрофическую положительную обратную связь `skipped publication -> O(100k) rebuild -> slow frame -> ещё больше skipped publications`. Stage 8.2 затем убрал O(visible) retained version scan и managed-cell spatial index из обычного transform-only incremental path. Stage 8.3 убрал boxing/immutable delta materialization/temporary streaming payloads и recursive resource-write invalidation из RHI. Stage 8.4 убрал camera-dependent per-sprite visibility/order rebuild: camera views теперь выбирают retained ordered chunks через coarse hierarchy, а surviving geometry clip-ится на GPU. Stage 8.5 затем заменил transitional convenience facade на coherent `Engine2D`/entity/component/lifecycle API, сохранив прямой доступ к K-sized hot writers и GPU renderer composition. После Stage 8.5.1 отладочного прохода следующий этап — Stage 8.6 Production graphics stack.

## 1. Объём проверки и ограничения

Проверены оба переданных архива и приложенный архитектурный разбор.

- В отдельном архиве `3DEngine` — 427 файлов.
- Во встроенной папке `Avalonia3D/Avalonia3D/3DEngine` — 400 файлов.
- Все 400 общих файлов совпадают побайтно.
- Дополнительные 27 файлов отдельного архива — документация, handoff, performance/RHI/diagnostics материалы.
- Исходники движка: 365 C#-файлов, около 65 507 строк C#.
- Core: около 40 852 строк; Avalonia integration: 10 487; OpenGL: 5 892; WebGL C#: 5 755; WebGL JavaScript: 3 372 строки.

Выполнены доступные статические проверки:

- `validate-csharp-source.mjs` — успешно;
- `validate-package-architecture.mjs` — успешно;
- `validate-baseline.mjs` — успешно;
- синтаксис `mini3d.webgl.js` — успешно;
- проверка идентичности встроенного WebGL runtime — успешно.

В окружении отсутствует .NET SDK и реальный OpenGL/WebGL GPU-контекст. Поэтому полноценная сборка, запуск demo, GPU capture и измерение frametime не выполнялись. Реальные baseline-файлы в `Baselines/baseline-manifest.json` также пока имеют статус `pending-real-device-capture` для Windows, Linux, macOS и browser.

## 2. Итоговый технический вердикт

Текущий Avalonia3D является сильной инфраструктурной базой, но не готовой основой для высокопроизводительного 2D render path.

Правильное направление — не добавлять `Is2D`, ортографическую ветку или плоские `Object3D`, а создать самостоятельный движок в папке `2DEngine` с отдельными `Scene2D`, `World2D`, `Renderer2D`, `Camera2D`, плотными 2D-хранилищами и специализированными backend-ами. Из 3D-кода следует переносить архитектурные решения и проверенные инфраструктурные компоненты, но не 3D-модель сцены, 3D planner, PBR shader, `Object3D` и Jitter2 path.

Самый серьёзный блокер — текущий RHI. Он содержит хороший backend-neutral command/resource contract, но OpenGL и WebGL2 пока не исполняют generic RHI-команды. Они принимают RHI submission, после чего вызывают крупные backend-specific стадии. В `OpenGlSceneRenderer.Rhi.cs:96-114` и `WebGlScenePresenter.Rhi.cs:65-83` generic pipeline, bind group, vertex/index buffer, draw, copy и barrier операции завершаются `Unsupported`. Фактический рендер выполняется через `ExecuteBackendStage`. Следовательно, 2D нельзя строить поверх текущего RHI как будто это уже полноценный кроссплатформенный raster executor.

## 3. Что в текущем движке сделано хорошо и должно быть сохранено

### 3.1. Ownership, mutation и публикация состояния

Сильнейшая часть движка — модель владения миром:

- mutation scopes и fail-fast доступ;
- deterministic command queues;
- fixed timestep;
- отдельный simulation worker на desktop;
- cooperative browser mode;
- immutable frame publication;
- triple-buffered snapshots;
- change journals и versioning;
- bounded shutdown.

Эту модель следует перенести в `World2D`, но заменить `Matrix4x4`, 3D bounds и объектные registry snapshots на компактные 2D records и SoA-хранилища.

### 3.2. Retained GPU resources и dirty patches

OpenGL и WebGL уже используют retained instance buffers, частичные `bufferSubData`-обновления и versioned dirty state.

Полезные паттерны:

- `InstanceStore3D` и versioned dirty lists;
- `OpenGlSceneRenderer.InstanceBatchData` с отслеживанием slot/version;
- WebGL JS-owned retained batches;
- крупные бинарные C#→JavaScript uploads вместо JSON на каждый кадр;
- объединение dirty instance ranges;
- отказ от CPU/non-instanced fallback при ошибке GPU path.

Эти идеи непосредственно подходят для `SpriteStore2D`, `GlyphStore2D`, `TileChunkStore2D` и `ParticleStore2D`.

### 3.3. Ресурсы и lifecycle

Полезны:

- engine-scoped resource ownership;
- content-addressed identity;
- deferred GPU destruction;
- bounded resource budgets;
- async asset streaming;
- cancellation и shutdown completion;
- context-loss contracts;
- desktop/browser backend selection.

Для 2D потребуется добавить mutable GPU texture resources, atlas pages и точечные texture subregion uploads. Текущая модель `TextureResource3D` ориентирована на неизменяемый encoded asset и недостаточна для glyph/dynamic atlas.

### 3.4. Diagnostics и fail-fast

Система логирования является хорошей основой:

- rotating desktop logs;
- browser diagnostic export;
- fatal runtime state;
- automatic diagnostic snapshots;
- frame capture;
- CPU/GPU/RHI/resource counters;
- no-silent-fallback policy.

В 2DEngine это следует сохранить и расширить метриками draw calls, batches, atlas switches, scissor/stencil switches, uploaded bytes, C#→JS calls, visible/culled sprites, overdraw proxy, texture residency и GPU timer availability.

### 3.5. Build, package и validation discipline

У движка есть modular packages, deterministic build flags, locked restore, source validation, package architecture validation, CI matrix и benchmark catalog. Этот подход нужно перенести сразу, а не после реализации функций.

## 4. Критические архитектурные проблемы для 2D

### 4.1. RHI не завершён как исполняемый raster abstraction

`RhiRenderPipelineDescriptor3D` содержит topology, front face, cull mode, color/depth formats и vertex layouts, но не содержит:

- blend descriptor;
- color write mask;
- depth compare/write state;
- stencil state;
- primitive restart;
- per-target blend state.

`RhiRenderPassEncoder3D` содержит bind/draw, но не содержит:

- `SetViewport`;
- `SetScissorRect`;
- stencil reference;
- blend constant.

`RhiTextureDescriptor3D` содержит width, height, format, usage, mip levels и samples, но не содержит array layers/depth. При этом capability enum уже содержит `TextureArrays`, то есть контракт и реальные resource descriptors расходятся.

`CopyBufferToTexture` принимает только source offset, destination и byte count. Для atlas/glyph uploads нужны destination X/Y/layer/mip, width/height, source row pitch и format-aware validation.

Вывод: этап расширения RHI обязателен до полноценного SpriteRenderer2D.

### 4.2. OpenGL/WebGL2 backend-ы монолитны и используют обход RHI

Крупнейшие файлы:

- `OpenGlSceneRenderer.cs` — около 250 KiB;
- `WebGlInterop.cs` — около 208 KiB;
- `Scene3DControl.cs` — около 145 KiB;
- `WebGlScenePresenter.cs` — около 78 KiB.

Это повышает риск регрессий, затрудняет state ownership и делает reuse для 2D опасным. Новый 2D backend следует разделить на device/resources/pipelines/uploads/frame executor/state cache/diagnostics, а не добавлять ещё одну ветку в существующие монолиты.

### 4.3. `Scene3DControl` и presenter contracts жёстко связаны с 3D

`IScenePresenter.Scene` имеет тип `Scene3D` (`Avalonia/Hosting/IScenePresenter.cs:7-14`). `Scene3DControl` напрямую знает `Object3D`, navigation, 3D picking, control planes и 3D simulation.

Нужен нейтральный слой:

- `GpuSurfaceControlBase`;
- `IRenderSurfacePresenter`;
- `RenderSurfaceScheduler`;
- `SimulationHost`;
- `RenderSurfaceDiagnostics`;
- backend context lifecycle.

Поверх него создаётся отдельный `Scene2DControl`. Не следует делать generic-класс Avalonia control с чрезмерным количеством type parameters; достаточно нейтрального внутреннего lifecycle и двух специализированных controls.

### 4.4. `Object3D` непригоден как массовая 2D-сущность

`Object3D` содержит string GUID, `INotifyPropertyChanged`, семь pointer events, `Transform3D`, `Material3D`, collider, rigidbody, mesh cache, bounds, hierarchy, selection/hover, data context и version counters (`Core/Scene/Object3D.cs:18-85`).

Это оправдано для editor-oriented 3D object, но недопустимо для tile, glyph, sprite или particle.

Целевая модель:

- `Node2D` — удобный объектный façade для обычной иерархии;
- `SpriteHandle`/`Sprite2D` — лёгкий handle с generation counter;
- `SpriteStore2D` — плотные массивы/SoA;
- отдельные stores для tiles, glyphs и particles.

`INotifyPropertyChanged`, event lists и DataContext не должны находиться в каждом render instance. Для editor/binding можно сделать optional adapter layer.

### 4.5. Текущий instance layout слишком тяжёлый

OpenGL ordinary instance хранит 20 float: `Matrix4x4` + RGBA (`OpenGlSceneRenderer.cs:4569-4575`), то есть 80 байт на instance без дополнительных коллекций и ID.

2D sprite instance должен быть порядка 40–56 байт и содержать только:

- position;
- size/scale;
- rotation;
- pivot;
- UV rect;
- packed color;
- texture page/layer;
- flags;
- optional clip/order metadata.

Полная 4×4 matrix не должна храниться на каждый sprite.

### 4.6. Прозрачный 3D draw order несовместим с 2D-композицией

Текущий planner:

- определяет transparent item по material;
- вычисляет distance squared до camera;
- создаёт отдельный `DrawId` на object;
- сортирует через `SceneRenderDrawOrder3D`;
- после threshold может объединять объекты в depth bins.

См. `SceneRenderPlanBuilder3D.cs:135-195`, `TransparentOrdinaryRenderItem3D.cs:25-48`, а OpenGL draw path использует `transparent.DrawId` как batch identity (`OpenGlSceneRenderer.cs:1575-1587`). Для обычной transparent 2D-сцены это приблизительно приводит к draw-call fragmentation и неверной семантике порядка.

2D должен использовать стабильный композиционный ключ:

`RenderTarget → Camera → Pass → Layer → OrderInLayer → Clip → BlendMode → MaterialVariant → TexturePage`.

Нужны два явных режима:

- strict order — batching только соседних совместимых элементов;
- reorderable group — пересортировка только там, где пользователь явно разрешил и blending semantics не нарушаются.

### 4.7. Текущая alpha-модель недостаточна

OpenGL использует фиксированный straight-alpha blend `SRC_ALPHA / ONE_MINUS_SRC_ALPHA` (`OpenGlSceneRenderer.cs:893-905`). WebGL retained path использует тот же режим.

Для основного sprite pipeline следует принять premultiplied alpha:

`ONE / ONE_MINUS_SRC_ALPHA`.

Также нужны отдельные pipeline states для:

- opaque;
- cutout;
- premultiplied alpha;
- additive;
- multiply;
- screen;
- custom advanced blend descriptor, когда backend поддерживает требуемые factors.

Blend state должен входить в immutable pipeline key.

### 4.8. Материалы и текстуры разрывают batching

`MaterialBinding3D` исключает base color из batch key, что хорошо, но включает texture resource identities (`MaterialBinding3D.cs:133-157`). Per-instance UV rect/page отсутствуют.

Для 2D primary path обязателен atlas/array binding:

- sprite хранит `AtlasId/Page/UvRect`;
- один pipeline и одна atlas page обслуживают множество изображений;
- page switch является контролируемой batch boundary;
- texture arrays могут быть отдельным mandatory profile, но portable baseline должен работать через atlas pages на OpenGL и WebGL2 одинаково.

Это не fallback: atlas pages являются базовым кроссплатформенным design path.

### 4.9. Текущая geometry path избыточна

`MeshFactory.CreateBillboardQuad` создаёт правильный quad, но с position/normal/UV arrays и отдельным `Mesh3D` на вызов (`MeshFactory.cs:10-31`). `CreateRectangle` создаёт extruded box с 24 vertices/36 indices (`MeshFactory.cs:34-75`).

2D renderer должен иметь один engine-owned immutable unit quad:

- 4 vertices;
- 6 indices;
- все размеры, pivot, rotation, color и UV — в instance buffer;
- никаких отдельных mesh resources на размер sprite.

### 4.10. Нет полноценной 2D camera/DPI/pixel model

`Camera3D.GetProjectionMatrix` всегда строит perspective projection (`Camera3D.cs:103-109`). Для 2D необходимы:

- logical pixels/world units;
- physical pixels/device scale;
- DPI-aware viewport;
- virtual resolution;
- fit/fill/stretch/integer scaling;
- pixel snapping;
- origin convention;
- screen/world conversion;
- split viewports и multiple cameras;
- render targets.

### 4.11. Picking и physics полностью 3D

Текущий picking строит ray и использует 3D spatial grid/collider/BVH. Для 2D нужен point/area query и выбор верхнего объекта по обратному фактическому draw order.

Jitter2 path не следует ограничивать по Z. Нужен отдельный `IPhysicsWorld2D` и 2D shapes/broad phase/narrow phase/joints. Physics остаётся CPU subsystem по своей природе; запрет fallback относится к функциям, заявленным как GPU-render/compute path. Нельзя выдавать 3D constrained physics за 2D implementation.

### 4.12. Реальные performance baselines отсутствуют

Benchmark catalog полезен, но `baseline-manifest.json` не содержит real-device captures. Документация прямо отмечает, что legacy OpenGL/WebGL2 presenters не реализуют modern GPU-driven contracts полностью.

Следовательно, утверждения о production-grade performance пока не подтверждены. 2DEngine должен иметь reproducible demo workloads и real-device acceptance начиная с первого рабочего sprite renderer.

## 5. Аудит API и удобства для конечного пользователя

Текущий Core экспортирует около 313 public types. Для самостоятельного 2D-движка такой объём поверхности на раннем этапе чрезмерен.

Рекомендуемый публичный слой:

- `Engine2D` / `Engine2DBuilder`;
- `Scene2D`;
- `Scene2DControl`;
- `Camera2D`;
- `Node2D`;
- `Sprite2D` и `SpriteLayer2D`;
- `Texture2D`, `SpriteRegion2D`, `TextureAtlas2D`;
- `Tilemap2D`;
- `Text2D`;
- `Shape2D`;
- `ParticleSystem2D`;
- `AnimationPlayer2D`;
- physics/input/render-target abstractions.

Требования к API:

- простое создание одиночных объектов;
- bulk APIs для тысяч объектов;
- typed handles вместо string GUID в hot path;
- generation counters для stale-handle detection;
- mutation scopes и command buffers для batch updates;
- zero boxing/LINQ/delegate allocations в frame path;
- explicit ownership/disposal;
- immutable resource descriptors;
- XAML integration только для scene/control-level objects, не для каждого sprite instance;
- no hidden sync load, no hidden CPU render fallback.

## 6. Рекомендуемая структура папки `2DEngine`

```text
2DEngine/
  Avalonia2D.Core/
  Avalonia2D.Graphics/
  Avalonia2D.Resources/
  Avalonia2D.Avalonia/
  Avalonia2D.Backends.OpenGL/
  Avalonia2D.Backends.WebGL/
  Avalonia2D.Physics/
  Avalonia2D.Editor/
  Avalonia2D.Tests/
  Avalonia2D.Benchmarks/
  Demo/
    Avalonia2D.Demo/
    Avalonia2D.Demo.Desktop/
    Avalonia2D.Demo.Browser/
  Docs/
  CHANGELOG.md
  HANDOFF.md
  VALIDATION.md
  KNOWN_ISSUES.md
  Avalonia2D.sln
```

Не следует копировать весь `3DEngine` внутрь и постепенно переименовывать. В `2DEngine` должен попадать только реально используемый нейтрализованный код и новый 2D-код. Namespace и assembly names лучше сразу сделать `Avalonia2D.*`; временные `ThreeDEngine` compatibility wrappers не нужны.

## 7. Скорректированный последовательный план из 10 этапов

### Этап 1. Самостоятельный 2DEngine, общая GPU-платформа и demo-host

Цель: получить автономную папку `2DEngine`, которая собирается отдельно и уже содержит Desktop/Browser demo по аналогии с текущим проектом.

Работы:

- создать solution и модульную структуру `Avalonia2D.*`;
- извлечь нейтральные lifecycle/scheduler/simulation/logging/resource ownership компоненты без ссылок на `Scene3D`;
- создать `GpuSurfaceControlBase`, backend factory и минимальный `Scene2DControl`;
- создать OpenGL и WebGL2 surface initialization/context-loss path;
- отрисовать clear color через новый 2D frame lifecycle;
- создать demo navigation shell с пустыми будущими demo scenes;
- встроить rotating logs, browser export, fatal overlay, diagnostic snapshot;
- добавить `CHANGELOG.md`, `HANDOFF.md`, `VALIDATION.md` и stage acceptance script;
- добавить CI/source validation и build scripts.

Acceptance:

- Desktop и Browser demo запускаются;
- resize/DPI/attach/detach/context restore не падают;
- ни один public 2D type не зависит от `Scene3D/Object3D/Camera3D`;
- архив содержит только папку `2DEngine`.

### Этап 2. Полноценный raster-RHI и реальные OpenGL/WebGL2 executors

Цель: одинаковый command stream реально исполняется обоими backend-ами без `ExecuteBackendStage` обхода.

Работы:

- blend/color-write/depth/stencil descriptors;
- viewport/scissor/stencil reference/blend constant commands;
- texture layers, mip/layer views;
- texture subregion uploads с row pitch;
- dynamic buffers, bounded upload ring, double/triple buffering;
- render targets и framebuffer lifecycle;
- sampler/pipeline/bind-group caches;
- actual OpenGL executor;
- actual WebGL2 executor;
- capability profiles с fail-fast validation.

Acceptance:

- один backend-neutral test pass рисует quad на Desktop и Browser;
- generic bind/draw/write/copy commands не используют backend-stage escape;
- unsupported mandatory feature останавливает initialization, а не включает fallback.

### Этап 3. `World2D`, `Scene2D`, `Camera2D` и компактный пользовательский API

Цель: создать корректную data-oriented 2D-модель.

Работы:

- `Transform2D`, `Node2D`, hierarchy/versioning;
- typed/generation handles;
- `SpriteStore2D` skeleton и bulk mutation API;
- deterministic command queue и frame publication;
- `Camera2D`: zoom, rotation, virtual resolution, DPI, fit/fill/integer scale, pixel snapping;
- screen/world conversion;
- input snapshot contract;
- user-facing builders и minimal XAML API.

Acceptance:

- transform/camera tests;
- zero allocation after warmup for empty update/publication;
- stale handles fail deterministically;
- demo показывает camera resize/scaling/pixel-perfect modes.

### Этап 4. Специализированный GPU SpriteRenderer2D

Цель: получить первый настоящий высокопроизводительный sprite engine.

Работы:

- один static unit quad;
- compact `SpriteGpuInstance`;
- separate sprite vertex/fragment shaders;
- premultiplied-alpha primary pipeline;
- opaque/cutout/additive/multiply/screen states;
- strict layer/order planner;
- adjacent-state batching;
- OpenGL/WebGL2 instanced rendering;
- nearest/linear sampling, tint, opacity, flip, pivot, rotation;
- draw/state/upload diagnostics.

Acceptance:

- 10k sprites одной page — один compatible draw;
- stable strict order;
- no `Object3D`, `Matrix4x4` или per-sprite mesh;
- no managed allocations in stable frame planning.

### Этап 5. TextureAtlas2D, dynamic atlas и asset pipeline

Цель: разные изображения не разрушают batching.

Работы:

- static/dynamic atlas pages;
- deterministic packing;
- padding, edge extrusion, UV inset;
- premultiplied conversion policy;
- sRGB/linear policy;
- nearest/linear and mip/no-mip page classes;
- texture subregion upload;
- atlas region lifetime/generation handles;
- content-addressed source assets;
- browser-safe async loading;
- atlas diagnostics/viewer demo.

Acceptance:

- тысячи разных regions на малом количестве pages;
- partial atlas upload без full texture recreation;
- no synchronous UI-thread decode/load;
- invalid/missing region fails explicitly.

### Этап 6. Retained planning, dirty uploads, culling, clipping foundation и multi-camera

Цель: стабильный CPU frametime при больших сценах.

Работы:

- retained GPU ranges;
- dirty transform/color/UV/frame/visibility lists;
- merged upload ranges и ring-buffer policy;
- browser binary packet с минимальным C#→JS call count;
- 2D uniform grid/chunk culling;
- viewport/scissor clipping;
- nested clip state planner;
- multiple cameras, viewports и render targets;
- context-loss resource recreation;
- high-scale benchmarks.

Acceptance:

- изменение 1k из 100k sprites обновляет только dirty ranges;
- camera-only frame не перепаковывает sprite data;
- C#→JS calls зависят от batches/ranges, а не от sprite count;
- clipping не нарушает strict order.

### Этап 7. Tilemap, spatial queries, pointer/input и picking

Цель: большие интерактивные 2D-миры.

Работы:

- chunked `Tilemap2D` 32×32/64×64;
- static baked и dynamic instanced chunk modes;
- dirty chunk rebuild;
- infinite maps/layers/animated tiles/flips;
- tile collision metadata;
- `ISpatialIndex2D`, point/area/ray queries;
- pointer capture, hover, drag, touch;
- reverse-render-order picking;
- optional alpha-mask hit testing;
- Tiled-compatible importer contract.

Acceptance:

- million-tile logical map обрабатывает только visible chunks;
- single dirty chunk не rebuild-ит карту;
- picking соответствует фактическому draw order.

### Этап 8. Text2D, Shape2D, masks и compositing

Цель: полноценный in-world UI и графические эффекты без `RenderTargetBitmap` на каждый элемент.

Работы:

- text shaping abstraction;
- glyph layout cache;
- bitmap/SDF/MSDF glyph atlas;
- font fallback, Unicode, kerning, wrapping, rich spans;
- analytic/common shapes и cached tessellation для сложных paths;
- stencil/mask texture clipping;
- rounded/sprite masks;
- offscreen canvases;
- postprocess/composite passes;
- Avalonia overlay interoperability.

Acceptance:

- сотни text objects batching через glyph pages;
- dynamic glyph upload subregions;
- nested rounded/arbitrary masks работают одинаково на OpenGL/WebGL2.

### Этап 9. Animation, GPU particles, 2D lighting и Physics2D

Цель: feature-complete game/runtime layer.

Работы:

- sprite/frame/transform/color/event animation tracks;
- state machines и blending;
- GPU particle simulation path, подходящий для OpenGL/WebGL2 (например transform feedback/ping-pong buffers), без CPU render fallback;
- deterministic emitter command stream;
- 2D lights, normal maps, shadow/mask policy и compositing;
- `IPhysicsWorld2D`, rigidbodies, circle/box/capsule/polygon/edge/chain, joints, layers, CCD, triggers;
- transform interpolation и physics debug rendering.

Acceptance:

- particles не создают managed object на particle;
- GPU particle capability mandatory для заявленного GPU mode;
- physics полностью использует `Vector2` и независим от Jitter2/3D axis locking.

### Этап 10. Serialization, editor, importers, demo suite и production hardening

Цель: законченный продукт, пригодный для создания приложений.

Работы:

- versioned scene/atlas/tilemap/animation/physics serialization;
- migrations и atomic restore;
- editor hierarchy/inspector/gizmos/atlas/tilemap/animation/physics tools;
- complete Desktop/Browser demo catalog;
- asset import/hot-reload policy;
- API review и удаление лишних public contracts;
- real-device benchmark captures;
- CPU p50/p95/p99, GPU time, allocations, draw/state/upload/interop counters;
- context-loss, soak, memory budget и shutdown tests;
- release checklist и stable handoff.

Acceptance:

- все demo scenes работают на Windows и Browser;
- реальные baseline artifacts приложены;
- runtime не содержит скрытых CPU/legacy render fallbacks;
- public API и serialized format имеют versioned compatibility policy.

## 8. Обязательный формат каждого будущего шага

Каждый этап должен завершаться одним архивом с корневой папкой `2DEngine`.

Внутри обязательно обновляются:

- `CHANGELOG.md` — что изменено, breaking changes, удалённый код;
- `HANDOFF.md` — текущая архитектура, принятые решения, незавершённые задачи, следующий этап;
- `VALIDATION.md` — выполненные команды, результаты tests/build, известные ограничения окружения;
- `KNOWN_ISSUES.md` — только реальные нерешённые дефекты, без fallback-обходов;
- runtime diagnostic schema/version.

Каждая запись changelog должна содержать:

- Added;
- Changed;
- Removed;
- Fixed;
- Performance;
- Validation;
- Breaking changes;
- Next-stage prerequisites.

## 9. Решения, которые считаются зафиксированными

1. 2D не реализуется как режим `Scene3D`.
2. Final product находится только в папке `2DEngine`.
3. Namespace/assemblies — самостоятельные `Avalonia2D.*`.
4. Массовые сущности — data-oriented stores, не объект на каждый element.
5. Primary alpha pipeline — premultiplied alpha.
6. Primary portable texture strategy — atlas pages; texture arrays являются отдельной capability, не скрытым fallback.
7. OpenGL и WebGL2 должны исполнять один реальный raster contract.
8. Нет CPU rendering fallback для GPU-функций.
9. Tests, benchmarks, diagnostics и demo развиваются на каждом этапе, не только в конце.
10. Breaking changes и удаление неудачного кода разрешены и предпочтительны сохранению плохой совместимости.

## 10. Финальная оценка

Задумка реализуема, и исходный 3D-движок даёт значительное преимущество за счёт уже существующих lifecycle, ownership, retained buffer, WebGL interop, diagnostics и resource-management решений.

Однако объём повторного использования нужно контролировать жёстко. Если переносить 3D scene/object/material/planner path, получится тяжёлый 2.5D renderer. Если же использовать 3D-код как reference и извлечь только нейтральную платформу, можно построить действительно быстрый кроссплатформенный 2D-движок с удобным API и предсказуемой производительностью.

Начинать следует с этапа 1. Он должен сразу создать автономный `2DEngine`, demo Desktop/Browser, общий lifecycle, diagnostics и проверяемую build structure. Только после этого имеет смысл расширять RHI и переходить к sprite rendering.
