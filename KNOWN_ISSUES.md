# Known issues — Stage 11.8.1 control/debug checkpoint

1. **Managed/runtime validation is still external.** The archive-generation environment has no executable .NET SDK/Roslyn, `glslangValidator`, or physical OpenGL/WebGL2 target. Static successor gates cannot prove C# compilation, xUnit, driver shader compilation, context recovery or measured performance.

2. **Real hardware evidence is not bundled.** Stage 11.1 observatory and Stage 10.10 production-evidence captures must still be collected on representative Windows/OpenGL and Browser/WebGL2 hardware. Static success is not a performance pass.

3. **Asset `GpuMutable` restoration depends on authoritative sources remaining available.** Context recovery deliberately does not retain a second complete RHI texture mirror. If an application removes/invalidates the backing asset source before a context loss, restoration must fail visibly; the engine will not synthesize a CPU-rendered fallback.

4. **Asset atlas page size is currently fixed at 2048×2048 per policy.** Physical array-layer count is now byte-bounded, but a very small `GpuBudgetBytes` can still be smaller than one 2048² page. Admission then fails with `TextureResidencyBudgetException2D`. A later asset-policy API may select smaller page classes rather than weakening the hard budget.

5. **Material parameter tables are cached per `Material2D`.** Equal parameter blocks across different material/pipeline objects are not globally deduplicated. The cache is intentionally local so resource lifetime and pipeline binding compatibility remain explicit.

6. **Material cache eviction is bounded LRU only for zero-lease tables.** A workload holding more than the internal table limit in active leases necessarily keeps those GPU resources alive; the engine does not invalidate live bindings to force a budget target.

7. **General GPU animation remains baked sampling.** `GpuAnimationPrecision2D.Float32` removes 8-bit value quantization, but temporal precision is still determined by `samplesPerSecond`. Gameplay-authoritative/custom data animation remains explicit CPU simulation; no automatic CPU fallback is used for visual animation.

8. **Canonical Stage 11.2 visual-animation state remains finite.** The portable `Rgba32Float Texture2DArray` state layout has a deliberate renderer capacity. Stage 11.8.1 now collapses released tail high-water, shrinks sparse CPU backing arrays with hysteresis, and reuses the lowest state holes first; the finite portable texture/layer capacity itself remains intentional.

9. **Vector tessellation remains CPU geometry preparation.** Stage 11.8 caches flattening and removes O(N²) subpath bookkeeping, but a path that changes every frame still requires CPU tessellation. Rasterization remains GPU-only. Highly dynamic procedural graphics should prefer analytic shape primitives where possible.

10. **Vector flatten cache stores one tolerance per path.** Alternating multiple tolerances on the same mutable path replaces the cached contours. A multi-key geometry cache should be justified by profiling before adding more retained memory.

11. **Lighting compacts submission slots but still performs GPU light-volume visibility.** It does not introduce CPU camera culling. Very large overlapping light sets remain fragment/overdraw bound; dense slot compaction only removes dead/disabled/hole instance work.

12. **RenderGraph cross-frame pooling remains exact-compatibility.** Stage 11.8 improves budget trimming and observability but does not alias incompatible resource shapes or implement a general heap/suballocator. Within-graph lifetime aliasing remains the first reuse layer.

13. **WebGL retained-command reuse is exact, not semantic.** ABI v6 removes command bytes only for transport-identical streams. High-churn topology still serializes normally. Portable WebGL2 also has no core `baseInstance`, so distinct instance slices still require pointer-offset changes.

14. **High-refresh acceptance is hardware/compositor dependent.** A 60 Hz compositor cannot prove 120/144/165/240 Hz presentation. The harness must flag missing pacing rather than invent evidence.

15. **Browser dedicated-thread mode depends on host COOP/COEP/cross-origin isolation.** The engine can validate capabilities but cannot configure deployment headers.

16. **Physics remains CPU deterministic gameplay simulation.** Moving physics to GPU merely to increase GPU utilization is not a design goal.

17. **No hidden rendering fallback is acceptable.** Mandatory GPU capability/resource recovery failures must be explicit. Canvas2D, WebGL1, Skia/software rasterization, CPU visual-animation and CPU particle simulation are not fallback paths.

18. **Visual-animation event/resource edge cases found in the control pass are fixed, but hardware shader timing is still external.** Late subscription no longer replays unobserved history, repeated GPU texture replacement no longer leaks superseded handles, and the vertex shader removes avoidable transform/trigonometry work. The actual OFF/ON GPU-time improvement must still be measured on target OpenGL/WebGL2 drivers; static inspection is not performance evidence.

Historical Stage 10.9 extensibility/API and Stage 10.10 production-hardening limitations continue where not superseded above.
