# Stage 10.10 animation performance hotfix 3

## Evidence that triggered the change

The first successful Windows/OpenGL profile showed stable scenes in low single-digit CPU milliseconds, while the demo animation path still wrote transforms for the selected dirty sprites every fixed simulation step. At high simulation rates this produced several thousand sprite journal mutations between render frames, could exhaust retained publication history, and caused `historyGap` rebuilds. The node-hierarchy demo also exposed a separate chunk-bound cost: sparse node changes could force a full bounds rescan of every sprite in every touched render chunk.

The same run exposed a correctness failure when a sprite pipeline changed while the next batch reused the same texture/bind group. RHI pipeline changes invalidate binding state, but the sprite renderer's local bind-group cache did not.

## GPU visual-motion path

`SpriteRenderer2D.VisualMotions` is a renderer-owned `SpriteVisualMotionRegistry2D`. It stores at most eight immutable profiles in one retained std140 uniform buffer. A sprite attachment stores only a packed profile index plus phase in the retained sprite instance. The vertex shader evaluates translation, rotation and scale from render time. No per-frame CPU animation sampling, SpriteStore mutation, publication record or instance upload is required after the attachment is warm.

The sprite instance ABI remains 56 bytes. The existing 32-bit texture-layer vertex word is packed instead of widened: the low 16 bits remain the texture-array layer, while the high 16 bits contain a 4-bit motion-profile index and a 12-bit phase. This preserves the Stage 10.3 vertex bandwidth and retained-memory footprint while adding GPU visual motion.

Motion profiles are immutable so CPU culling can use a fixed conservative motion envelope. There is no CPU-rendering fallback; unsupported or undefined profile state is an explicit error.

## Retained chunk-bound policy

Transform, node and visual-motion changes no longer mark an entire render chunk for exact bounds reconstruction. The planner unions the changed sprite's new bounds into the retained chunk bound and coalesces one hierarchy-leaf update per touched chunk. Structural repartitioning still computes exact bounds. This is deliberately conservative: a chunk can stay slightly larger than its current content until a structural rebuild, but it cannot incorrectly cull visible content.

## CPU-authoritative animation

Gameplay/event animation remains deterministic on the simulation thread. To reduce publication pressure, `AnimationPlayer2D` and `AnimationMixer2D` batch a complete built-in sprite target update. `SpriteAnimationTarget2D` accumulates sampled Position/Size/Rotation/Opacity/Tint/UV/Pivot values, then commits them through one `SpriteMutationWriter2D`. Multiple animated properties therefore create one sprite journal record per animation update.

## Runtime correctness fix

Both normal and layered/unified sprite record loops invalidate their local bind-group cache whenever the active pipeline changes. This matches `RhiCommandEncoder2D` state semantics and fixes the observed `The active pipeline requires a bind group before drawing` crash in the blend-mode showcase.

## External verification

On Windows and Browser/WebGL2:

1. Compare `GPU animate dirty sprites` off/on after warm-up. Steady-state sprite mutations caused by the toggle should remain zero.
2. Run the node-hierarchy scene and verify `viewPlanMs` no longer scales with all sprites in touched chunks.
3. Run multi-camera at high requested simulation cadence and verify animation does not cause repeated `historyGap=True` rebuilds.
4. Enter `GPU blend modes + sRGB target` and verify pipeline changes rebind resources correctly.
5. Capture the normal Stage 10.10 hardware evidence after these checks; source validation alone is not a performance proof.
