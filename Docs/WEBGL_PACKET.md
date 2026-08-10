# WebGL packet — current ABI v6 (Stage 11.6)

Stage 11.6 advances the packet to **v6**. It preserves the v5 resource/change/resolve encoding and adds retained command-stream reuse to remove repeated managed serialization, WASM command-body transfer and JavaScript `DataView` decoding for recurring frame command topology.

The v6 header is:

1. magic `0x32494852`;
2. version `6`;
3. flags;
4. resource change count;
5. logical command count;
6. registry serial;
7. submission fence;
8. signed command-cache slot (`-1` when unused);
9. resource changes;
10. command body only when the stream is not reused.

Flags are: bit 0 = full resource snapshot, bit 1 = GPU timing, bit 2 = retirement fence, bit 3 = reuse retained command stream, bit 4 = define retained command stream. Define and reuse are mutually exclusive.

`WebGlRhiPacketWriter2D` maintains eight exact command-stream slots. A fingerprint narrows lookup, but reuse is accepted only after an exact comparison of all transport-relevant `RhiCommand2D` fields. On definition the normal binary command body is sent once. JavaScript captures the decoded primitive stream into a `Float64Array`; later reuse packets execute it through `CachedValueReader`. Resource changes are still transmitted and applied before command replay.

Context loss/restore clears JavaScript command slots and managed `ResetAfterContextRestore()` clears the writer cache. A zero/unconfirmed submission also clears the managed cache because JavaScript might not have parsed a stream definition. An interop exception clears the managed cache and forces the next packet to carry a full resource snapshot. This prevents cache/resource divergence; it never switches to an alternate renderer.

Packet v6 retains v5 command id **19 = `ResolveTexture`**, multisample capability reporting and hardware `blitFramebuffer` resolve semantics.

---

# WebGL packet — current ABI v5 (Stage 9.8)

Stage 9.8 advances the packet version to **5** to add command id **19 = `ResolveTexture`** and multisample capability reporting. Multisampled browser targets are WebGL2 renderbuffers; resolve uses persistent read/draw framebuffers plus `blitFramebuffer` into a single-sample texture. Unsupported sample counts fail explicitly and there is no shader/CPU resolve fallback. Capability bit 15 is `MultisampleRenderTargets`, bit 16 is `FramebufferResolve`, and limit id 8 reports `MAX_SAMPLES`.

Packet v5 retains Stage 9.2 header flags: bit 0 = full resource snapshot, bit 1 = GPU timing requested, bit 2 = retirement fence requested. Timer queries and `fenceSync`/`flush` execute only when requested. Managed resource payloads come from ref-counted RHI staging slices and successful JavaScript execution is followed by registry ACK.

---

# WebGL packet — ABI v4 history (Stage 9.2)

Stage 9.2 advanced the packet version to **4** with explicit timing/retirement flags and RHI staging/ACK semantics. ABI v5 retains those rules and only extends commands/capabilities for hardware MSAA resolve.

---

# WebGL2 RHI packet — ABI v3 history

The browser backend performs one binary RHI submission per rendered frame rather than one JavaScript interop call per draw/resource command.

Current packet ABI version is **3** (`PACKET_MAGIC = 0x32494852`). A packet contains the resource-registry delta/full snapshot, typed render commands and the submission fence.

Stage 6.4 removed the old `_interop` destination array and its unconditional full-packet `Buffer.BlockCopy`. `WebGlRhiPacketWriter2D` owns one geometrically growing high-water byte array and passes the logical `packetLength` separately. Ordinary packet-length fluctuations below that high-water mark therefore neither allocate nor perform a second managed full-packet copy. The array grows only when a submission exceeds its previous capacity. The .NET 8 JavaScript import still marshals `byte[]` through the runtime boundary; the runtime may copy that array.

ABI v3 added the later render/transform-feedback command surface while preserving the same one-packet-per-frame model. Pass labels remain managed diagnostics metadata and are not serialized because the JavaScript executor does not consume them.

## Stage 8.3 managed packet preparation

Stage 8.3 changes how the managed side prepares the resource portion of packet v3 without changing its wire layout:

- normal incremental resource changes are traversed through an allocation-free wrapped `RhiRegistryChangeSequence2D` borrowed from the bounded journal, while `WebGlRhiDevice2D` keeps reusable `RhiRegistryDeltaBuffer2D` scratch only for full reconstruction;
- resource changes are typed (`CreatePayload`, `BufferUpdate`, `TextureUpdate`) rather than generic boxed payloads;
- buffer updates read directly from the registry's reconstructible retained mirror;
- texture updates retain their natural source row pitch in managed state;
- `WriteStridedBytes` copies only the dirty rows from that retained mirror directly into the persistent packet buffer, producing the same tightly packed bytes expected by JavaScript;
- no intermediate per-texture-update tight `byte[]` is allocated.

The unavoidable packet-building copy for WebGL2 is therefore a single copy into the persistent transport packet. There is no Canvas2D/WebGL1/software fallback and there is no hidden CPU raster path.

JavaScript resource lookup is keyed by integer RHI id and validates generation/kind. Pipeline resources retain slot→layout and configured vertex-buffer state. Each WebGL host retains one `PacketReader`, one execution-state object and reusable command-handle scratch records; stable resource-free packets can keep the current program/VAO bound across submissions. Resource deltas/full snapshots explicitly invalidate those execution bindings because creation/upload can mutate GL state. Uniform-buffer offset alignment is queried once per host instead of per bind-group command. The executor caches viewport/scissor/blend state, executes `depthRange`, and honors load/store discard with `invalidateFramebuffer`.

Context restoration clears JavaScript-owned resources and causes the managed registry to resend a dependency-ordered full snapshot. Stage 8.3 full snapshots reference retained reconstructible arrays instead of cloning them; concurrent registry mutation during submission remains forbidden and is guarded by registry serial checks.
