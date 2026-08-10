const hosts = new Map();
let nextHostId = 1;
const decoder = new TextDecoder('utf-8');
const PACKET_MAGIC = 0x32494852;
const PACKET_VERSION = 6;

const INVALIDATE_DEFAULT_COLOR = Object.freeze([0x1800]);
const INVALIDATE_DEFAULT_DEPTH_STENCIL = Object.freeze([0x1801, 0x1802]);
const INVALIDATE_DEFAULT_COLOR_DEPTH_STENCIL = Object.freeze([0x1800, 0x1801, 0x1802]);
const INVALIDATE_FBO_COLOR = Object.freeze([0x8CE0]);
const INVALIDATE_FBO_DEPTH_STENCIL = Object.freeze([0x8D00, 0x8D20]);
const INVALIDATE_FBO_COLOR_DEPTH_STENCIL = Object.freeze([0x8CE0, 0x8D00, 0x8D20]);

const ResourceKind = Object.freeze({ Buffer: 1, Texture: 2, Sampler: 3, Shader: 4, Pipeline: 5, BindGroup: 6, RenderTarget: 7 });
const ChangeKind = Object.freeze({ Create: 1, UpdateBuffer: 2, UpdateTexture: 3, Destroy: 4 });
const CommandKind = Object.freeze({
  BeginPass: 1, EndPass: 2, SetPipeline: 3, SetViewport: 4, SetScissor: 5, DisableScissor: 6,
  SetBlendConstant: 7, SetStencilReference: 8, SetVertexBuffer: 9, SetIndexBuffer: 10,
  SetBindGroup: 11, Draw: 12, DrawIndexed: 13, CopyBuffer: 14, GenerateMipmaps: 15,
  SetTransformFeedbackBuffer: 16, BeginTransformFeedback: 17, EndTransformFeedback: 18, ResolveTexture: 19
});

class PacketReader {
  constructor(bytes, logicalLength = undefined) {
    this.bytes = null;
    this.view = null;
    this.offset = 0;
    this.length = 0;
    this.capture = null;
    this.reset(bytes, logicalLength ?? bytes.byteLength);
  }
  reset(bytes, logicalLength) {
    const next = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
    if (!Number.isInteger(logicalLength) || logicalLength <= 0 || logicalLength > next.byteLength) throw new Error(`Invalid RHI packet length ${logicalLength}.`);
    if (!this.bytes || this.bytes.buffer !== next.buffer || this.bytes.byteOffset !== next.byteOffset || this.bytes.byteLength !== next.byteLength)
      this.view = new DataView(next.buffer, next.byteOffset, next.byteLength);
    this.bytes = next;
    this.offset = 0;
    this.length = logicalLength;
    this.capture = null;
    return this;
  }
  beginCapture() { this.capture = []; return this.capture; }
  endCapture() { const values = this.capture ?? []; this.capture = null; return values; }
  captured(value) { if (this.capture) this.capture.push(value); return value; }
  ensure(count) { if (this.offset + count > this.length) throw new Error(`RHI packet truncated at ${this.offset}; need ${count} bytes.`); }
  u8() { this.ensure(1); return this.captured(this.view.getUint8(this.offset++)); }
  u16() { this.ensure(2); const value = this.view.getUint16(this.offset, true); this.offset += 2; return this.captured(value); }
  i32() { this.ensure(4); const value = this.view.getInt32(this.offset, true); this.offset += 4; return this.captured(value); }
  u32() { this.ensure(4); const value = this.view.getUint32(this.offset, true); this.offset += 4; return this.captured(value); }
  i64() { this.ensure(8); const value = Number(this.view.getBigInt64(this.offset, true)); this.offset += 8; return this.captured(value); }
  f32() { this.ensure(4); const value = this.view.getFloat32(this.offset, true); this.offset += 4; return this.captured(value); }
  bytesValue() { const length = this.i32(); if (length < 0) throw new Error('Negative byte-array length.'); this.ensure(length); const value = this.bytes.subarray(this.offset, this.offset + length); this.offset += length; return value; }
  string() { const value = this.bytesValue(); return value.length === 0 ? '' : decoder.decode(value); }
  handleInto(target) {
    target.id = this.i32(); target.generation = this.i32(); target.kind = this.u8();
    target.valid = target.id > 0 && target.generation > 0 && target.kind > 0;
    return target;
  }
  handle() { return this.handleInto({ id: 0, generation: 0, kind: 0, valid: false }); }
}

class CachedValueReader {
  constructor(values = []) { this.values = values; this.offset = 0; this.length = values.length; }
  reset(values) { this.values = values; this.offset = 0; this.length = values.length; return this; }
  next() { if (this.offset >= this.length) throw new Error(`Retained command value stream truncated at ${this.offset}.`); return this.values[this.offset++]; }
  u8() { return this.next(); }
  u16() { return this.next(); }
  i32() { return this.next(); }
  u32() { return this.next(); }
  i64() { return this.next(); }
  f32() { return this.next(); }
  handleInto(target) { target.id = this.i32(); target.generation = this.i32(); target.kind = this.u8(); target.valid = target.id > 0 && target.generation > 0 && target.kind > 0; return target; }
  handle() { return this.handleInto({ id: 0, generation: 0, kind: 0, valid: false }); }
}

function createExecutionState() {
  return {
    passActive: false, width: 0, height: 0, pipeline: null, boundPipeline: null,
    indexBuffer: null, indexOffset: 0, indexFormat: 0, stencilReference: 0, boundBindGroupId: 0, boundBindGroupGeneration: 0,
    scissorEnabled: false, scissorX: -1, scissorY: -1, scissorWidth: -1, scissorHeight: -1,
    viewportX: NaN, viewportY: NaN, viewportWidth: NaN, viewportHeight: NaN, viewportMinDepth: NaN, viewportMaxDepth: NaN,
    passIsDefault: true, passHasDepthStencil: false, colorStore: 1, depthStore: 2, pipelineStateDirty: true,
    blendR: 0, blendG: 0, blendB: 0, blendA: 0,
    transformFeedbackActive: false, transformFeedbackBuffer: null,
    handle0: { id: 0, generation: 0, kind: 0, valid: false },
    handle1: { id: 0, generation: 0, kind: 0, valid: false }
  };
}

function invalidateExecutionBindings(host) {
  const state = host.rhiState;
  state.pipeline = null; state.boundPipeline = null; state.pipelineStateDirty = true;
  state.indexBuffer = null; state.boundBindGroupId = 0; state.boundBindGroupGeneration = 0;
}


// Host-level threading capabilities used by SimulationHost2D. This probe never claims that the
// .NET runtime itself was built with Wasm threads; the managed host supplies that independent bit.
export function getBrowserThreadCapabilityMask() {
  let mask = 0;
  if (globalThis.crossOriginIsolated === true) mask |= 1;
  if (typeof globalThis.SharedArrayBuffer === 'function') mask |= 2;
  return mask;
}

export function createHost() {
  const canvas = document.createElement('canvas');
  canvas.style.position = 'fixed';
  canvas.style.left = '0px';
  canvas.style.top = '0px';
  canvas.style.pointerEvents = 'none';
  canvas.style.zIndex = '999';
  canvas.style.display = 'none';
  const gl = canvas.getContext('webgl2', {
    alpha: true,
    antialias: false,
    premultipliedAlpha: true,
    preserveDrawingBuffer: false,
    powerPreference: 'high-performance',
    depth: true,
    stencil: true
  });
  if (!gl) throw new Error('Avalonia2D requires WebGL2. CPU, Canvas2D and WebGL1 fallbacks are disabled.');
  document.body.appendChild(canvas);
  const timerExtension = gl.getExtension?.('EXT_disjoint_timer_query_webgl2') ?? null;
  const debugExtension = gl.getExtension?.('WEBGL_debug_renderer_info') ?? null;
  const host = {
    canvas, gl, timerExtension, debugExtension,
    contextLost: false, contextResetPending: false, contextGeneration: 1,
    resources: new Map(), fences: [], completedFence: 0,
    gpuQueries: [], activeGpuQuery: null, lastGpuMilliseconds: -1,
    lastLeft: '', lastTop: '', lastWidth: '', lastHeight: '', lastDisplay: '',
    pixelWidth: 0, pixelHeight: 0,
    uniformBufferOffsetAlignment: gl.getParameter(gl.UNIFORM_BUFFER_OFFSET_ALIGNMENT) || 1,
    maximumVertexAttributes: gl.getParameter(gl.MAX_VERTEX_ATTRIBS) || 16,
    maximumVertexBuffers: 8,
    maximumSampledTexturesPerStage: gl.getParameter(gl.MAX_COMBINED_TEXTURE_IMAGE_UNITS) || 16,
    maximumUniformBufferBindings: gl.getParameter(gl.MAX_UNIFORM_BUFFER_BINDINGS) || 12,
    packetReader: null, cachedCommandReader: null, commandStreams: new Array(8).fill(null), rhiState: createExecutionState(),
    resolveReadFramebuffer: null, resolveDrawFramebuffer: null,
    changeHandle: { id: 0, generation: 0, kind: 0, valid: false }
  };
  host.contextLostHandler = event => {
    event.preventDefault();
    host.contextLost = true;
    host.activeGpuQuery = null;
    host.gpuQueries.length = 0;
    host.fences.length = 0;
    host.resources.clear();
    host.resolveReadFramebuffer = null;
    host.resolveDrawFramebuffer = null;
    host.rhiState = createExecutionState();
    host.packetReader = null;
    host.cachedCommandReader = null;
    host.commandStreams.fill(null);
  };
  host.contextRestoredHandler = () => {
    host.contextLost = false;
    host.contextResetPending = true;
    host.contextGeneration++;
    host.resources = new Map();
    host.fences = [];
    host.completedFence = 0;
    host.gpuQueries = [];
    host.activeGpuQuery = null;
    host.lastGpuMilliseconds = -1;
    host.resolveReadFramebuffer = null;
    host.resolveDrawFramebuffer = null;
    host.rhiState = createExecutionState();
    host.packetReader = null;
    host.cachedCommandReader = null;
    host.commandStreams.fill(null);
  };
  canvas.addEventListener('webglcontextlost', host.contextLostHandler, false);
  canvas.addEventListener('webglcontextrestored', host.contextRestoredHandler, false);
  const id = nextHostId++;
  hosts.set(id, host);
  return id;
}

export function destroyHost(hostId) {
  const host = hosts.get(hostId);
  if (!host) return;
  if (!host.contextLost) destroyAllResources(host);
  for (const fence of host.fences) host.gl.deleteSync(fence.sync);
  for (const query of host.gpuQueries) host.gl.deleteQuery(query);
  if (host.activeGpuQuery) host.gl.deleteQuery(host.activeGpuQuery);
  if (host.resolveReadFramebuffer) host.gl.deleteFramebuffer(host.resolveReadFramebuffer);
  if (host.resolveDrawFramebuffer) host.gl.deleteFramebuffer(host.resolveDrawFramebuffer);
  host.canvas.removeEventListener('webglcontextlost', host.contextLostHandler, false);
  host.canvas.removeEventListener('webglcontextrestored', host.contextRestoredHandler, false);
  host.canvas.remove();
  hosts.delete(hostId);
}


export function requestContextLossAndRestore(hostId) {
  const host = hosts.get(hostId);
  if (!host || host.contextLost) return false;
  const extension = host.gl.getExtension?.('WEBGL_lose_context') ?? null;
  if (!extension) return false;
  extension.loseContext();
  globalThis.setTimeout(() => { try { extension.restoreContext(); } catch { } }, 100);
  return true;
}

export function updateHost(hostId, x, y, width, height, visible) {
  const host = hosts.get(hostId);
  if (!host) return 0;
  const canvas = host.canvas;
  const show = !!visible && width > 0 && height > 0;
  const display = show ? 'block' : 'none';
  if (host.lastDisplay !== display) { canvas.style.display = display; host.lastDisplay = display; }
  if (!show) { host.pixelWidth = 0; host.pixelHeight = 0; return 0; }
  const left = `${x}px`, top = `${y}px`, cssWidth = `${width}px`, cssHeight = `${height}px`;
  if (host.lastLeft !== left) { canvas.style.left = left; host.lastLeft = left; }
  if (host.lastTop !== top) { canvas.style.top = top; host.lastTop = top; }
  if (host.lastWidth !== cssWidth) { canvas.style.width = cssWidth; host.lastWidth = cssWidth; }
  if (host.lastHeight !== cssHeight) { canvas.style.height = cssHeight; host.lastHeight = cssHeight; }
  const dpr = Math.max(1, Math.min(window.devicePixelRatio || 1, 2));
  const pixelWidth = Math.max(1, Math.min(65535, Math.round(width * dpr)));
  const pixelHeight = Math.max(1, Math.min(65535, Math.round(height * dpr)));
  if (canvas.width !== pixelWidth || canvas.height !== pixelHeight) { canvas.width = pixelWidth; canvas.height = pixelHeight; }
  host.pixelWidth = pixelWidth;
  host.pixelHeight = pixelHeight;
  return pixelWidth * 65536 + pixelHeight;
}

export function submitRhiPacket(hostId, packet, packetLength) {
  const host = hosts.get(hostId);
  if (!host || host.contextLost || host.pixelWidth <= 0 || host.pixelHeight <= 0) return 0;
  const gl = host.gl;
  pollGpuQueries(host);
  pollFences(host);
  if (!Number.isInteger(packetLength) || packetLength <= 0 || packetLength > packet.byteLength) throw new Error(`Invalid RHI packet length ${packetLength}.`);
  const reader = host.packetReader ? host.packetReader.reset(packet, packetLength) : (host.packetReader = new PacketReader(packet, packetLength));
  const magic = reader.u32();
  const version = reader.u16();
  const flags = reader.u16();
  const resourceCount = reader.i32();
  const commandCount = reader.i32();
  const registrySerial = reader.i64();
  const submissionFence = reader.i64();
  const commandCacheSlot = reader.i32();
  if (magic !== PACKET_MAGIC) throw new Error(`Invalid Avalonia2D RHI packet magic 0x${magic.toString(16)}.`);
  if (version !== PACKET_VERSION) throw new Error(`Unsupported Avalonia2D RHI packet version ${version}.`);
  if (resourceCount < 0 || commandCount < 0) throw new Error('Negative RHI packet section count.');
  if ((flags & 1) !== 0) destroyAllResources(host);
  if (resourceCount !== 0 || (flags & 1) !== 0) invalidateExecutionBindings(host);
  const enableGpuTiming = (flags & 2) !== 0;
  const requireRetirementFence = (flags & 4) !== 0;
  if (enableGpuTiming) beginGpuTimer(host);
  try {
    for (let index = 0; index < resourceCount; index++) applyResourceChange(host, reader);
    const reuseCommandStream = (flags & 8) !== 0;
    const defineCommandStream = (flags & 16) !== 0;
    if (reuseCommandStream && defineCommandStream) throw new Error('RHI packet cannot both define and reuse a retained command stream.');
    if ((reuseCommandStream || defineCommandStream) && (commandCacheSlot < 0 || commandCacheSlot >= host.commandStreams.length))
      throw new Error(`Invalid retained command-stream slot ${commandCacheSlot}.`);
    if (reuseCommandStream) {
      const cached = host.commandStreams[commandCacheSlot];
      if (!cached || cached.commandCount !== commandCount) throw new Error(`Retained command-stream slot ${commandCacheSlot} is unavailable or stale.`);
      const cachedReader = host.cachedCommandReader
        ? host.cachedCommandReader.reset(cached.values)
        : (host.cachedCommandReader = new CachedValueReader(cached.values));
      executeCommands(host, cachedReader, commandCount);
      if (cachedReader.offset !== cachedReader.length) throw new Error(`Retained command stream ${commandCacheSlot} has trailing values.`);
    } else {
      if (defineCommandStream) reader.beginCapture();
      executeCommands(host, reader, commandCount);
      if (defineCommandStream)
        host.commandStreams[commandCacheSlot] = { commandCount, values: Float64Array.from(reader.endCapture()) };
    }
    if (reader.offset !== reader.length) throw new Error(`RHI packet has ${reader.length - reader.offset} trailing bytes.`);
  } catch (error) {
    if (host.rhiState.transformFeedbackActive) {
      try { gl.endTransformFeedback(); } catch { }
      try { gl.disable(gl.RASTERIZER_DISCARD); } catch { }
      host.rhiState.transformFeedbackActive = false;
    }
    if (enableGpuTiming) cancelGpuTimer(host);
    throw new Error(`Avalonia2D WebGL2 RHI execution failed at packet offset ${reader.offset}, registry serial ${registrySerial}: ${error?.message ?? error}`);
  }
  if (enableGpuTiming) endGpuTimer(host);
  if (requireRetirementFence) {
    const sync = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
    if (!sync) throw new Error('WebGL2 failed to create a GPU retirement fence.');
    host.fences.push({ value: submissionFence, sync });
    gl.flush();
  }
  pollFences(host);
  return host.completedFence + 1;
}

export function consumeContextResetFlag(hostId) {
  const host = hosts.get(hostId);
  if (!host || !host.contextResetPending) return false;
  host.contextResetPending = false;
  return true;
}

export function getLastGpuMilliseconds(hostId) {
  const host = hosts.get(hostId);
  if (!host) return -1;
  pollGpuQueries(host);
  return host.lastGpuMilliseconds;
}

export function getRhiFeatureMask(hostId) {
  const host = requireHost(hostId);
  let mask = 0;
  mask |= 1 << 0; // instancing
  mask |= 1 << 1; // texture arrays
  mask |= 1 << 2; // sampler objects
  mask |= 1 << 3; // render targets
  mask |= 1 << 4; // depth/stencil
  mask |= 1 << 5; // dynamic buffers
  mask |= 1 << 6; // texture subregions
  mask |= 1 << 7; // GPU fences
  if (host.timerExtension) mask |= 1 << 8;
  mask |= 1 << 9; // sRGB
  mask |= 1 << 10; // multiple passes
  mask |= 1 << 11; // framebuffer invalidation
  mask |= 1 << 12; // depth range
  mask |= 1 << 13; // render graph compatible RHI
  mask |= 1 << 14; // transform feedback (WebGL2 core)
  mask |= 1 << 15; // multisampled GPU render-target attachments (WebGL2 core)
  mask |= 1 << 16; // framebuffer color resolve/blit (WebGL2 core)
  return mask;
}

export function getRhiLimit(hostId, limitId) {
  const { gl } = requireHost(hostId);
  switch (limitId) {
    case 1: return gl.getParameter(gl.MAX_TEXTURE_SIZE) || 0;
    case 2: return gl.getParameter(gl.MAX_ARRAY_TEXTURE_LAYERS) || 0;
    case 3: return gl.getParameter(gl.MAX_VERTEX_ATTRIBS) || 0;
    case 4: return gl.getParameter(gl.MAX_COMBINED_TEXTURE_IMAGE_UNITS) || 0;
    case 5: return gl.getParameter(gl.MAX_UNIFORM_BUFFER_BINDINGS) || 0;
    case 6: return gl.getParameter(gl.UNIFORM_BUFFER_OFFSET_ALIGNMENT) || 0;
    case 7: return gl.getParameter(gl.MAX_COLOR_ATTACHMENTS) || 0;
    case 8: return gl.getParameter(gl.MAX_SAMPLES) || 1;
    default: return 0;
  }
}

export function getRhiAdapterName(hostId) {
  const host = requireHost(hostId);
  const { gl, debugExtension } = host;
  if (debugExtension) return String(gl.getParameter(debugExtension.UNMASKED_RENDERER_WEBGL) || 'WebGL2 adapter');
  return String(gl.getParameter(gl.RENDERER) || 'WebGL2 adapter');
}

export function getRhiApiVersion(hostId) {
  const { gl } = requireHost(hostId);
  return String(gl.getParameter(gl.VERSION) || 'WebGL 2.0');
}

function applyResourceChange(host, reader) {
  const changeKind = reader.u8();
  const resourceKind = reader.u8();
  reader.u16();
  const handle = host.changeHandle;
  handle.id = reader.i32();
  handle.generation = reader.i32();
  handle.kind = resourceKind;
  handle.valid = handle.id > 0 && handle.generation > 0 && resourceKind > 0;
  switch (changeKind) {
    case ChangeKind.Create: createResource(host, handle, reader); break;
    case ChangeKind.UpdateBuffer: updateBuffer(host, handle, reader); break;
    case ChangeKind.UpdateTexture: updateTexture(host, handle, reader); break;
    case ChangeKind.Destroy: destroyResource(host, handle); break;
    default: throw new Error(`Unknown RHI resource change ${changeKind}.`);
  }
}

function createResource(host, handle, reader) {
  const existing = host.resources.get(handle.id);
  if (existing) throw new Error(`Resource ${formatHandle(handle)} collides with live ${existing.kind}:${handle.id}:${existing.generation}.`);
  let resource;
  switch (handle.kind) {
    case ResourceKind.Buffer: resource = createBuffer(host, reader); break;
    case ResourceKind.Texture: resource = createTexture(host, reader); break;
    case ResourceKind.Sampler: resource = createSampler(host, reader); break;
    case ResourceKind.Shader: resource = createShader(host, reader); break;
    case ResourceKind.Pipeline: resource = createPipeline(host, reader); break;
    case ResourceKind.BindGroup: resource = createBindGroup(reader); break;
    case ResourceKind.RenderTarget: resource = createRenderTarget(host, reader); break;
    default: throw new Error(`Unsupported resource kind ${handle.kind}.`);
  }
  resource.kind = handle.kind;
  resource.generation = handle.generation;
  host.resources.set(handle.id, resource);
}

function createBuffer(host, reader) {
  const { gl } = host;
  const size = reader.i32();
  const usage = reader.u32();
  const label = reader.string();
  const data = reader.bytesValue();
  if (size <= 0 || data.length > size) throw new Error(`Invalid buffer '${label}' size.`);
  const buffer = gl.createBuffer();
  if (!buffer) throw new Error(`Unable to create buffer '${label}'.`);
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
  gl.bufferData(gl.ARRAY_BUFFER, size, (usage & (1 << 5)) !== 0 ? gl.DYNAMIC_DRAW : gl.STATIC_DRAW);
  if (data.length) gl.bufferSubData(gl.ARRAY_BUFFER, 0, data);
  gl.bindBuffer(gl.ARRAY_BUFFER, null);
  return { object: buffer, size, usage, label };
}

function createTexture(host, reader) {
  const { gl } = host;
  const dimension = reader.u8();
  const formatId = reader.u8();
  const layers = reader.u16();
  const mips = reader.u16();
  const samples = reader.u16();
  const usage = reader.u32();
  const width = reader.i32();
  const height = reader.i32();
  const label = reader.string();
  const data = reader.bytesValue();
  if (width <= 0 || height <= 0 || layers <= 0 || mips <= 0 || samples <= 0) throw new Error(`Invalid texture '${label}' descriptor.`);
  const info = textureFormat(gl, formatId);
  if (samples > 1) {
    const maximumSamples = gl.getParameter(gl.MAX_SAMPLES) || 1;
    if (samples > maximumSamples) throw new Error(`WebGL2 supports at most ${maximumSamples} samples; '${label}' requests ${samples}. No software fallback is permitted.`);
    if (dimension !== 1 || layers !== 1 || mips !== 1 || data.length !== 0) throw new Error(`Multisampled attachment '${label}' must be a GPU-only single-layer Texture2D with no CPU data.`);
    const renderbuffer = gl.createRenderbuffer();
    if (!renderbuffer) throw new Error(`Unable to create multisampled renderbuffer '${label}'.`);
    gl.bindRenderbuffer(gl.RENDERBUFFER, renderbuffer);
    try { gl.renderbufferStorageMultisample(gl.RENDERBUFFER, samples, info.internalFormat, width, height); }
    finally { gl.bindRenderbuffer(gl.RENDERBUFFER, null); }
    return { object: renderbuffer, isRenderbuffer: true, dimension, formatId, layers, mips, samples, usage, width, height, target: gl.RENDERBUFFER, info, label };
  }
  const texture = gl.createTexture();
  if (!texture) throw new Error(`Unable to create texture '${label}'.`);
  const target = dimension === 2 ? gl.TEXTURE_2D_ARRAY : gl.TEXTURE_2D;
  gl.bindTexture(target, texture);
  gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
  const defaultNearest = formatId === 5;
  gl.texParameteri(target, gl.TEXTURE_MIN_FILTER, defaultNearest ? gl.NEAREST : (mips > 1 ? gl.LINEAR_MIPMAP_LINEAR : gl.LINEAR));
  gl.texParameteri(target, gl.TEXTURE_MAG_FILTER, defaultNearest ? gl.NEAREST : gl.LINEAR);
  gl.texParameteri(target, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(target, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  if (target === gl.TEXTURE_2D_ARRAY) gl.texParameteri(target, gl.TEXTURE_WRAP_R, gl.CLAMP_TO_EDGE);
  gl.texParameteri(target, gl.TEXTURE_MAX_LEVEL, mips - 1);
  let offset = 0;
  for (let mip = 0; mip < mips; mip++) {
    const mipWidth = Math.max(1, width >> mip);
    const mipHeight = Math.max(1, height >> mip);
    const layerBytes = mipWidth * mipHeight * info.bytesPerPixel;
    const byteCount = layerBytes * layers;
    const rawPixels = data.length === 0 || formatId === 4 ? null : data.subarray(offset, offset + byteCount);
    const pixels = rawPixels === null ? null : texturePixelView(gl, info, rawPixels);
    if (target === gl.TEXTURE_2D) gl.texImage2D(target, mip, info.internalFormat, mipWidth, mipHeight, 0, info.format, info.type, pixels);
    else gl.texImage3D(target, mip, info.internalFormat, mipWidth, mipHeight, layers, 0, info.format, info.type, pixels);
    offset += byteCount;
  }
  if (data.length !== 0 && offset !== data.length) throw new Error(`Texture '${label}' data length mismatch.`);
  gl.bindTexture(target, null);
  return { object: texture, isRenderbuffer: false, dimension, formatId, layers, mips, samples, usage, width, height, target, info, label };
}

function createSampler(host, reader) {
  const { gl } = host;
  const min = reader.u8();
  const mag = reader.u8();
  const mip = reader.u8();
  const addressU = reader.u8();
  const addressV = reader.u8();
  const addressW = reader.u8();
  const anisotropy = reader.f32();
  const label = reader.string();
  if (anisotropy > 1.0001) throw new Error(`Sampler '${label}' requests unsupported anisotropy ${anisotropy}.`);
  const sampler = gl.createSampler();
  if (!sampler) throw new Error(`Unable to create sampler '${label}'.`);
  gl.samplerParameteri(sampler, gl.TEXTURE_MIN_FILTER, minFilter(gl, min, mip));
  gl.samplerParameteri(sampler, gl.TEXTURE_MAG_FILTER, mag === 1 ? gl.NEAREST : gl.LINEAR);
  gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_S, addressMode(gl, addressU));
  gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_T, addressMode(gl, addressV));
  gl.samplerParameteri(sampler, gl.TEXTURE_WRAP_R, addressMode(gl, addressW));
  return { object: sampler, label };
}

function createShader(host, reader) {
  const { gl } = host;
  const stage = reader.u8();
  const label = reader.string();
  const source = reader.string();
  const shader = gl.createShader(stage === 1 ? gl.VERTEX_SHADER : gl.FRAGMENT_SHADER);
  if (!shader) throw new Error(`Unable to create shader '${label}'.`);
  gl.shaderSource(shader, source);
  gl.compileShader(shader);
  if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
    const error = gl.getShaderInfoLog(shader) || 'unknown shader compiler error';
    gl.deleteShader(shader);
    throw new Error(`${stage === 1 ? 'Vertex' : 'Fragment'} shader '${label}' compilation failed: ${error}`);
  }
  return { object: shader, stage, label };
}

function createPipeline(host, reader) {
  const { gl } = host;
  const vertexHandle = reader.handle();
  const fragmentHandle = reader.handle();
  const topology = reader.u8();
  const cullMode = reader.u8();
  const frontFace = reader.u8();
  const colorWriteMask = reader.u8();
  const colorFormat = reader.u8();
  const depthFormat = reader.u8();
  const blend = {
    enabled: reader.u8() !== 0,
    color: { source: reader.u8(), destination: reader.u8(), operation: reader.u8() },
    alpha: { source: reader.u8(), destination: reader.u8(), operation: reader.u8() }
  };
  const depthStencil = {
    depthTest: reader.u8() !== 0,
    depthWrite: reader.u8() !== 0,
    depthCompare: reader.u8(),
    stencilEnabled: reader.u8() !== 0,
    front: readStencilFace(reader), back: readStencilFace(reader),
    readMask: reader.u32(), writeMask: reader.u32()
  };
  const layoutCount = reader.i32();
  const vertexBuffers = [];
  for (let index = 0; index < layoutCount; index++) {
    const slot = reader.i32();
    if (slot < 0 || slot >= host.maximumVertexBuffers) throw new Error(`Vertex-buffer slot ${slot} exceeds device limit ${host.maximumVertexBuffers}.`);
    const stride = reader.i32();
    const stepMode = reader.u8();
    const attributeCount = reader.i32();
    const attributes = [];
    for (let attributeIndex = 0; attributeIndex < attributeCount; attributeIndex++) {
      const name = reader.string();
      const location = reader.i32();
      if (location < 0 || location >= host.maximumVertexAttributes) throw new Error(`Vertex attribute location ${location} exceeds device limit ${host.maximumVertexAttributes}.`);
      const format = reader.u8();
      const offset = reader.i32();
      attributes.push({ name, location, format, offset, compiledFormat: vertexFormat(gl, format) });
    }
    vertexBuffers.push({ slot, stride, stepMode, attributes });
  }
  const bindingCount = reader.i32();
  const bindingLayoutList = [];
  let maximumBinding = -1;
  for (let index = 0; index < bindingCount; index++) {
    const binding = reader.i32();
    const kind = reader.u8();
    const limit = kind === 1 ? host.maximumSampledTexturesPerStage : host.maximumUniformBufferBindings;
    if (binding < 0 || binding >= limit) throw new Error(`Pipeline binding ${binding} (${kind}) exceeds device limit ${limit}.`);
    maximumBinding = Math.max(maximumBinding, binding);
    bindingLayoutList.push({ binding, kind, visibility: reader.u8(), name: reader.string() });
  }
  const bindingLayouts = new Array(maximumBinding + 1).fill(null);
  for (const layout of bindingLayoutList) bindingLayouts[layout.binding] = layout;
  const transformFeedbackCount = reader.i32();
  const transformFeedbackVaryings = [];
  for (let index = 0; index < transformFeedbackCount; index++) transformFeedbackVaryings.push(reader.string());
  const label = reader.string();
  const vertex = requireResource(host, vertexHandle, ResourceKind.Shader);
  const fragment = requireResource(host, fragmentHandle, ResourceKind.Shader);
  const program = gl.createProgram();
  if (!program) throw new Error(`Unable to create pipeline '${label}'.`);
  gl.attachShader(program, vertex.object);
  gl.attachShader(program, fragment.object);
  for (const layout of vertexBuffers) for (const attribute of layout.attributes) gl.bindAttribLocation(program, attribute.location, attribute.name);
  if (transformFeedbackVaryings.length > 0) gl.transformFeedbackVaryings(program, transformFeedbackVaryings, gl.INTERLEAVED_ATTRIBS);
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
    const error = gl.getProgramInfoLog(program) || 'unknown linker error';
    gl.deleteProgram(program);
    throw new Error(`Pipeline '${label}' link failed: ${error}`);
  }
  const vao = gl.createVertexArray();
  if (!vao) { gl.deleteProgram(program); throw new Error(`Unable to create vertex array for '${label}'.`); }
  gl.bindVertexArray(vao);
  for (const layout of vertexBuffers) {
    for (const attribute of layout.attributes) {
      gl.enableVertexAttribArray(attribute.location);
      gl.vertexAttribDivisor(attribute.location, layout.stepMode === 2 ? 1 : 0);
    }
  }
  gl.bindVertexArray(null);
  gl.useProgram(program);
  for (const layout of bindingLayoutList) {
    if (layout.kind === 1) {
      const location = gl.getUniformLocation(program, layout.name);
      if (location === null) throw new Error(`Sampled-texture binding '${layout.name}' is absent from pipeline '${label}'.`);
      gl.uniform1i(location, layout.binding);
      layout.location = location;
    } else {
      const blockIndex = gl.getUniformBlockIndex(program, layout.name);
      if (blockIndex === gl.INVALID_INDEX) throw new Error(`Uniform block '${layout.name}' is absent from pipeline '${label}'.`);
      gl.uniformBlockBinding(program, blockIndex, layout.binding);
      layout.blockIndex = blockIndex;
    }
  }
  gl.useProgram(null);
  const maximumVertexSlot = vertexBuffers.length === 0 ? -1 : Math.max(...vertexBuffers.map(layout => layout.slot));
  const vertexBufferLayouts = new Array(maximumVertexSlot + 1).fill(null);
  const configuredVertexBuffers = new Array(maximumVertexSlot + 1).fill(null);
  for (const layout of vertexBuffers) {
    vertexBufferLayouts[layout.slot] = layout;
    configuredVertexBuffers[layout.slot] = { id: 0, generation: 0, kind: 0, offset: -1, size: -1 };
  }
  return { object: program, vao, topology, cullMode, frontFace, colorWriteMask, colorFormat, depthFormat, blend, depthStencil,
    vertexBuffers, vertexBufferLayouts, configuredVertexBuffers,
    configuredIndexBuffer: { id: 0, generation: 0, kind: 0 }, bindingLayouts, transformFeedbackVaryings, label };
}

function createBindGroup(reader) {
  const textureCount = reader.i32();
  const textures = [];
  for (let index = 0; index < textureCount; index++) textures.push({ binding: reader.i32(), texture: reader.handle(), sampler: reader.handle() });
  const bufferCount = reader.i32();
  const buffers = [];
  for (let index = 0; index < bufferCount; index++) buffers.push({ binding: reader.i32(), buffer: reader.handle(), offset: reader.i32(), size: reader.i32() });
  return { textures, buffers, label: reader.string() };
}

function createRenderTarget(host, reader) {
  const { gl } = host;
  const colorHandle = reader.handle();
  const depthHandle = reader.handle();
  const colorLayer = reader.i32();
  const depthLayer = reader.i32();
  const label = reader.string();
  const color = requireResource(host, colorHandle, ResourceKind.Texture);
  const depth = depthHandle.valid ? requireResource(host, depthHandle, ResourceKind.Texture) : null;
  if (depth && depth.samples !== color.samples) throw new Error(`Framebuffer '${label}' color/depth sample counts differ.`);
  const framebuffer = gl.createFramebuffer();
  if (!framebuffer) throw new Error(`Unable to create framebuffer '${label}'.`);
  gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
  attachTexture(gl, color, colorLayer, gl.COLOR_ATTACHMENT0);
  if (depth) attachTexture(gl, depth, depthLayer, gl.DEPTH_STENCIL_ATTACHMENT);
  const status = gl.checkFramebufferStatus(gl.FRAMEBUFFER);
  gl.bindFramebuffer(gl.FRAMEBUFFER, null);
  if (status !== gl.FRAMEBUFFER_COMPLETE) { gl.deleteFramebuffer(framebuffer); throw new Error(`Framebuffer '${label}' is incomplete (0x${status.toString(16)}).`); }
  return { object: framebuffer, width: color.width, height: color.height, colorHandle, depthHandle, label };
}

function updateBuffer(host, handle, reader) {
  const { gl } = host;
  const offset = reader.i32();
  const data = reader.bytesValue();
  const resource = requireResource(host, handle, ResourceKind.Buffer);
  if (offset < 0 || offset + data.length > resource.size) throw new Error(`Buffer update exceeds ${formatHandle(handle)}.`);
  gl.bindBuffer(gl.ARRAY_BUFFER, resource.object);
  gl.bufferSubData(gl.ARRAY_BUFFER, offset, data);
  gl.bindBuffer(gl.ARRAY_BUFFER, null);
}

function updateTexture(host, handle, reader) {
  const { gl } = host;
  const layer = reader.i32();
  const mip = reader.i32();
  const x = reader.i32();
  const y = reader.i32();
  const width = reader.i32();
  const height = reader.i32();
  const rowPitch = reader.i32();
  const data = reader.bytesValue();
  const texture = requireResource(host, handle, ResourceKind.Texture);
  if (texture.isRenderbuffer) throw new Error(`Multisampled attachment ${formatHandle(handle)} cannot receive CPU texture updates.`);
  const expectedPitch = width * texture.info.bytesPerPixel;
  if (rowPitch !== expectedPitch || data.length !== expectedPitch * height) throw new Error('Texture updates must be tightly packed.');
  gl.bindTexture(texture.target, texture.object);
  gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
  const pixels = texturePixelView(gl, texture.info, data);
  if (texture.target === gl.TEXTURE_2D) gl.texSubImage2D(texture.target, mip, x, y, width, height, texture.info.format, texture.info.type, pixels);
  else gl.texSubImage3D(texture.target, mip, x, y, layer, width, height, 1, texture.info.format, texture.info.type, pixels);
  gl.bindTexture(texture.target, null);
}

function destroyResource(host, handle) {
  const resource = host.resources.get(handle.id);
  if (!resource || resource.generation !== handle.generation || resource.kind !== handle.kind) return;
  deleteGlResource(host.gl, resource);
  host.resources.delete(handle.id);
}

function executeCommands(host, reader, commandCount) {
  const { gl } = host;
  const state = host.rhiState;
  if (state.passActive) throw new Error('Persistent RHI execution state entered a packet with an active pass.');
  state.width = host.pixelWidth; state.height = host.pixelHeight; state.pipeline = null; state.indexBuffer = null;
  for (let index = 0; index < commandCount; index++) {
    const kind = reader.u8();
    switch (kind) {
      case CommandKind.BeginPass: beginPass(host, state, reader); break;
      case CommandKind.EndPass: endPass(host, state); break;
      case CommandKind.SetPipeline: setPipeline(host, state, reader.handleInto(state.handle0)); break;
      case CommandKind.SetViewport: setViewport(gl, state, reader); break;
      case CommandKind.SetScissor: setScissor(gl, state, reader); break;
      case CommandKind.DisableScissor:
        requirePass(state);
        if (state.scissorEnabled) { gl.disable(gl.SCISSOR_TEST); state.scissorEnabled = false; }
        break;
      case CommandKind.SetBlendConstant: {
        requirePass(state);
        const r = reader.f32(), g = reader.f32(), b = reader.f32(), a = reader.f32();
        setBlendConstant(gl, state, r, g, b, a);
        break;
      }
      case CommandKind.SetStencilReference: state.stencilReference = reader.u32(); if (state.pipeline?.depthStencil.stencilEnabled) applyStencil(gl, state.pipeline.depthStencil, state.stencilReference); break;
      case CommandKind.SetVertexBuffer: setVertexBuffer(host, state, reader); break;
      case CommandKind.SetIndexBuffer: setIndexBuffer(host, state, reader); break;
      case CommandKind.SetBindGroup: setBindGroup(host, state, reader.handleInto(state.handle0)); break;
      case CommandKind.Draw: draw(gl, state, reader); break;
      case CommandKind.DrawIndexed: drawIndexed(gl, state, reader); break;
      case CommandKind.CopyBuffer: copyBuffer(host, state, reader); break;
      case CommandKind.GenerateMipmaps: generateMipmaps(host, state, reader.handleInto(state.handle0)); break;
      case CommandKind.ResolveTexture: resolveTexture(host, state, reader); break;
      case CommandKind.SetTransformFeedbackBuffer: setTransformFeedbackBuffer(host, state, reader); break;
      case CommandKind.BeginTransformFeedback: beginTransformFeedback(gl, state); break;
      case CommandKind.EndTransformFeedback: endTransformFeedback(gl, state); break;
      default: throw new Error(`Unsupported RHI command ${kind}.`);
    }
  }
  if (state.transformFeedbackActive) throw new Error('Command packet ended with active transform feedback.');
  if (state.passActive) throw new Error('Command packet ended with an active render pass.');
}

function beginPass(host, state, reader) {
  const { gl } = host;
  if (state.passActive) throw new Error('Nested render passes are invalid.');
  const targetHandle = reader.handleInto(state.handle0);
  const colorLoad = reader.u8();
  const colorStore = reader.u8();
  const clearR = reader.f32(), clearG = reader.f32(), clearB = reader.f32(), clearA = reader.f32();
  const depthLoad = reader.u8();
  const depthStore = reader.u8();
  const clearDepth = reader.f32();
  const clearStencil = reader.u32();
  state.passIsDefault = !targetHandle.valid;
  state.passHasDepthStencil = false;
  if (targetHandle.valid) {
    const target = requireResource(host, targetHandle, ResourceKind.RenderTarget);
    gl.bindFramebuffer(gl.FRAMEBUFFER, target.object);
    state.width = target.width;
    state.height = target.height;
    state.passHasDepthStencil = !!target.depthHandle?.valid;
  } else {
    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    state.width = host.pixelWidth;
    state.height = host.pixelHeight;
  }
  state.passActive = true;
  state.pipeline = null;
  state.indexBuffer = null;
  // Framebuffer changes do not alter texture/sampler/UBO bindings. Keep the backend cache when the
  // same pipeline survives across passes; setPipeline invalidates it on an actual pipeline change.
  state.scissorEnabled = false;
  state.scissorX = state.scissorY = state.scissorWidth = state.scissorHeight = -1;
  state.viewportX = state.viewportY = state.viewportWidth = state.viewportHeight = NaN;
  state.viewportMinDepth = state.viewportMaxDepth = NaN;
  state.colorStore = colorStore;
  state.depthStore = depthStore;
  state.pipelineStateDirty = true;
  state.stencilReference = 0;
  state.transformFeedbackBuffer = null;
  state.transformFeedbackActive = false;
  setBlendConstant(gl, state, 0, 0, 0, 0);
  gl.disable(gl.SCISSOR_TEST);
  gl.colorMask(true, true, true, true);
  gl.depthMask(true);
  gl.stencilMaskSeparate(gl.FRONT, 0xffffffff);
  gl.stencilMaskSeparate(gl.BACK, 0xffffffff);
  gl.viewport(0, 0, state.width, state.height);
  gl.depthRange(0, 1);
  invalidatePassAttachments(gl, state, colorLoad === 3, state.passHasDepthStencil && depthLoad === 3);
  let clearMask = 0;
  if (colorLoad === 2) { gl.clearColor(clearR, clearG, clearB, clearA); clearMask |= gl.COLOR_BUFFER_BIT; }
  if (depthLoad === 2) { gl.clearDepth(clearDepth); gl.clearStencil(clearStencil); clearMask |= gl.DEPTH_BUFFER_BIT | gl.STENCIL_BUFFER_BIT; }
  if (clearMask) gl.clear(clearMask);
}

function endPass(host, state) {
  requirePass(state);
  if (state.transformFeedbackActive) throw new Error('Transform feedback must end before EndPass.');
  const { gl } = host;
  invalidatePassAttachments(gl, state, state.colorStore === 2, state.passHasDepthStencil && state.depthStore === 2);
  state.passActive = false;
  state.pipeline = null;
  state.indexBuffer = null;
}

function invalidatePassAttachments(gl, state, color, depthStencil) {
  if (!color && !depthStencil) return;
  const attachments = state.passIsDefault
    ? (color && depthStencil ? INVALIDATE_DEFAULT_COLOR_DEPTH_STENCIL : color ? INVALIDATE_DEFAULT_COLOR : INVALIDATE_DEFAULT_DEPTH_STENCIL)
    : (color && depthStencil ? INVALIDATE_FBO_COLOR_DEPTH_STENCIL : color ? INVALIDATE_FBO_COLOR : INVALIDATE_FBO_DEPTH_STENCIL);
  gl.invalidateFramebuffer(gl.FRAMEBUFFER, attachments);
}

function setPipeline(host, state, handle) {
  requirePass(state);
  const pipeline = requireResource(host, handle, ResourceKind.Pipeline);
  state.pipeline = pipeline;
  if (state.boundPipeline !== pipeline) {
    state.boundBindGroupId = 0; state.boundBindGroupGeneration = 0;
    host.gl.bindVertexArray(pipeline.vao);
    host.gl.useProgram(pipeline.object);
    state.boundPipeline = pipeline;
    state.pipelineStateDirty = true;
  }
  if (state.pipelineStateDirty) {
    applyPipelineState(host.gl, pipeline, state.stencilReference);
    state.pipelineStateDirty = false;
  }
}

function setBlendConstant(gl, state, r, g, b, a) {
  if (state.blendR === r && state.blendG === g && state.blendB === b && state.blendA === a) return;
  gl.blendColor(r, g, b, a);
  state.blendR = r; state.blendG = g; state.blendB = b; state.blendA = a;
}

function setViewport(gl, state, reader) {
  requirePass(state);
  const x = reader.f32(), y = reader.f32(), width = reader.f32(), height = reader.f32();
  const minDepth = reader.f32(), maxDepth = reader.f32();
  if (state.viewportX === x && state.viewportY === y && state.viewportWidth === width && state.viewportHeight === height &&
      state.viewportMinDepth === minDepth && state.viewportMaxDepth === maxDepth) return;
  gl.viewport(Math.round(x), Math.round(state.height - y - height), Math.round(width), Math.round(height));
  gl.depthRange(minDepth, maxDepth);
  state.viewportX = x; state.viewportY = y; state.viewportWidth = width; state.viewportHeight = height;
  state.viewportMinDepth = minDepth; state.viewportMaxDepth = maxDepth;
}

function setScissor(gl, state, reader) {
  requirePass(state);
  const x = reader.i32(), y = reader.i32(), width = reader.i32(), height = reader.i32();
  if (!state.scissorEnabled) { gl.enable(gl.SCISSOR_TEST); state.scissorEnabled = true; }
  if (state.scissorX === x && state.scissorY === y && state.scissorWidth === width && state.scissorHeight === height) return;
  gl.scissor(x, state.height - y - height, width, height);
  state.scissorX = x; state.scissorY = y; state.scissorWidth = width; state.scissorHeight = height;
}

function setVertexBuffer(host, state, reader) {
  requirePipeline(state);
  const slot = reader.i32();
  const handle = reader.handleInto(state.handle0);
  const offset = reader.i32();
  const size = reader.i32();
  const buffer = requireResource(host, handle, ResourceKind.Buffer);
  if (offset < 0 || size <= 0 || offset + size > buffer.size) throw new Error('Vertex buffer slice exceeds allocation.');
  const layouts = state.pipeline.vertexBufferLayouts;
  const layout = slot >= 0 && slot < layouts.length ? layouts[slot] : null;
  if (!layout) throw new Error(`Pipeline has no vertex-buffer slot ${slot}.`);
  const configured = state.pipeline.configuredVertexBuffers[slot];
  if (configured && configured.id === handle.id && configured.generation === handle.generation && configured.kind === handle.kind && configured.offset === offset && configured.size === size) return;
  const { gl } = host;
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer.object);
  for (const attribute of layout.attributes) {
    const format = attribute.compiledFormat;
    if (format.integer) gl.vertexAttribIPointer(attribute.location, format.components, format.type, layout.stride, offset + attribute.offset);
    else gl.vertexAttribPointer(attribute.location, format.components, format.type, format.normalized, layout.stride, offset + attribute.offset);
  }
  if (configured) { configured.id = handle.id; configured.generation = handle.generation; configured.kind = handle.kind; configured.offset = offset; configured.size = size; }
}

function setIndexBuffer(host, state, reader) {
  requirePipeline(state);
  const handle = reader.handleInto(state.handle0);
  const format = reader.u8();
  const offset = reader.i32();
  const size = reader.i32();
  const buffer = requireResource(host, handle, ResourceKind.Buffer);
  if (offset < 0 || size <= 0 || offset + size > buffer.size) throw new Error('Index buffer slice exceeds allocation.');
  const configured = state.pipeline.configuredIndexBuffer;
  if (configured.id !== handle.id || configured.generation !== handle.generation || configured.kind !== handle.kind) {
    host.gl.bindBuffer(host.gl.ELEMENT_ARRAY_BUFFER, buffer.object);
    configured.id = handle.id; configured.generation = handle.generation; configured.kind = handle.kind;
  }
  state.indexBuffer = buffer;
  state.indexOffset = offset;
  state.indexFormat = format;
}

function setBindGroup(host, state, handle) {
  requirePipeline(state);
  if (state.boundBindGroupId === handle.id && state.boundBindGroupGeneration === handle.generation) return;
  const group = requireResource(host, handle, ResourceKind.BindGroup);
  const { gl } = host;
  for (const entry of group.textures) {
    const layout = entry.binding >= 0 && entry.binding < state.pipeline.bindingLayouts.length ? state.pipeline.bindingLayouts[entry.binding] : null;
    if (!layout || layout.kind !== 1) throw new Error(`Pipeline has no sampled-texture binding ${entry.binding}.`);
    const texture = requireResource(host, entry.texture, ResourceKind.Texture);
    if (texture.isRenderbuffer || texture.samples !== 1) throw new Error(`Multisampled attachment ${formatHandle(entry.texture)} must be resolved before sampling.`);
    const sampler = requireResource(host, entry.sampler, ResourceKind.Sampler);
    gl.activeTexture(gl.TEXTURE0 + entry.binding);
    gl.bindTexture(texture.target, texture.object);
    gl.bindSampler(entry.binding, sampler.object);
  }
  const alignment = host.uniformBufferOffsetAlignment;
  for (const entry of group.buffers) {
    const layout = entry.binding >= 0 && entry.binding < state.pipeline.bindingLayouts.length ? state.pipeline.bindingLayouts[entry.binding] : null;
    if (!layout || layout.kind !== 2) throw new Error(`Pipeline has no uniform-buffer binding ${entry.binding}.`);
    if (entry.offset % alignment !== 0) throw new Error(`Uniform-buffer offset ${entry.offset} is not aligned to ${alignment}.`);
    const buffer = requireResource(host, entry.buffer, ResourceKind.Buffer);
    gl.bindBufferRange(gl.UNIFORM_BUFFER, entry.binding, buffer.object, entry.offset, entry.size);
  }
  gl.activeTexture(gl.TEXTURE0);
  state.boundBindGroupId = handle.id; state.boundBindGroupGeneration = handle.generation;
}

function setTransformFeedbackBuffer(host, state, reader) {
  requirePipeline(state);
  if (state.transformFeedbackActive) throw new Error('Transform-feedback buffer cannot change while capture is active.');
  const handle = reader.handleInto(state.handle0);
  const offset = reader.i32();
  const size = reader.i32();
  const buffer = requireResource(host, handle, ResourceKind.Buffer);
  if (offset < 0 || size <= 0 || offset + size > buffer.size || (offset & 3) !== 0 || (size & 3) !== 0) throw new Error('Invalid transform-feedback buffer range.');
  host.gl.bindBufferRange(host.gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer.object, offset, size);
  state.transformFeedbackBuffer = buffer;
}

function beginTransformFeedback(gl, state) {
  requirePipeline(state);
  if (state.transformFeedbackActive) throw new Error('Transform feedback is already active.');
  if (!state.transformFeedbackBuffer) throw new Error('Transform-feedback destination is not bound.');
  if (!state.pipeline.transformFeedbackVaryings || state.pipeline.transformFeedbackVaryings.length === 0) throw new Error('Pipeline declares no transform-feedback varyings.');
  gl.enable(gl.RASTERIZER_DISCARD);
  try {
    gl.beginTransformFeedback(transformFeedbackPrimitive(gl, state.pipeline.topology));
    state.transformFeedbackActive = true;
  } catch (error) {
    gl.disable(gl.RASTERIZER_DISCARD);
    throw error;
  }
}

function endTransformFeedback(gl, state) {
  if (!state.transformFeedbackActive) throw new Error('Transform feedback is not active.');
  gl.endTransformFeedback();
  gl.disable(gl.RASTERIZER_DISCARD);
  state.transformFeedbackActive = false;
}

function draw(gl, state, reader) {
  requirePipeline(state);
  const vertexCount = reader.i32(), instanceCount = reader.i32(), firstVertex = reader.i32(), firstInstance = reader.i32();
  if (firstInstance !== 0) throw new Error('WebGL2 portable draw requires firstInstance=0.');
  gl.drawArraysInstanced(topology(gl, state.pipeline.topology), firstVertex, vertexCount, instanceCount);
}

function drawIndexed(gl, state, reader) {
  requirePipeline(state);
  const indexCount = reader.i32(), instanceCount = reader.i32(), firstIndex = reader.i32(), baseVertex = reader.i32(), firstInstance = reader.i32();
  if (!state.indexBuffer) throw new Error('DrawIndexed requires an index buffer.');
  if (baseVertex !== 0 || firstInstance !== 0) throw new Error('WebGL2 portable indexed draw requires baseVertex=0 and firstInstance=0.');
  const type = state.indexFormat === 1 ? gl.UNSIGNED_SHORT : gl.UNSIGNED_INT;
  const indexSize = state.indexFormat === 1 ? 2 : 4;
  gl.drawElementsInstanced(topology(gl, state.pipeline.topology), indexCount, type, state.indexOffset + firstIndex * indexSize, instanceCount);
}

function copyBuffer(host, state, reader) {
  if (state.passActive) throw new Error('Buffer copy cannot execute inside a render pass.');
  const sourceHandle = reader.handleInto(state.handle0);
  const sourceOffset = reader.i32();
  // source is resolved before handle1 is filled so both scratch objects can be reused without allocation.
  const source = requireResource(host, sourceHandle, ResourceKind.Buffer);
  const destinationHandle = reader.handleInto(state.handle1);
  const destinationOffset = reader.i32();
  const size = reader.i32();
  const destination = requireResource(host, destinationHandle, ResourceKind.Buffer);
  const { gl } = host;
  gl.bindBuffer(gl.COPY_READ_BUFFER, source.object);
  gl.bindBuffer(gl.COPY_WRITE_BUFFER, destination.object);
  gl.copyBufferSubData(gl.COPY_READ_BUFFER, gl.COPY_WRITE_BUFFER, sourceOffset, destinationOffset, size);
  gl.bindBuffer(gl.COPY_READ_BUFFER, null);
  gl.bindBuffer(gl.COPY_WRITE_BUFFER, null);
}

function resolveTexture(host, state, reader) {
  if (state.passActive) throw new Error('Cannot resolve a texture while a render pass is active.');
  const source = requireResource(host, reader.handleInto(state.handle0), ResourceKind.Texture);
  const destination = requireResource(host, reader.handleInto(state.handle1), ResourceKind.Texture);
  if (!source.isRenderbuffer || source.samples <= 1 || destination.isRenderbuffer || destination.samples !== 1)
    throw new Error('Resolve requires a multisampled renderbuffer source and a single-sample texture destination.');
  if (source.width !== destination.width || source.height !== destination.height || source.formatId !== destination.formatId)
    throw new Error('Resolve source and destination descriptors do not match.');
  const { gl } = host;
  if (!host.resolveReadFramebuffer) host.resolveReadFramebuffer = gl.createFramebuffer();
  if (!host.resolveDrawFramebuffer) host.resolveDrawFramebuffer = gl.createFramebuffer();
  if (!host.resolveReadFramebuffer || !host.resolveDrawFramebuffer) throw new Error('WebGL2 failed to allocate persistent resolve framebuffers.');
  try {
    gl.bindFramebuffer(gl.READ_FRAMEBUFFER, host.resolveReadFramebuffer);
    gl.framebufferRenderbuffer(gl.READ_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, source.object);
    if (gl.checkFramebufferStatus(gl.READ_FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) throw new Error('Resolve source framebuffer is incomplete.');
    gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, host.resolveDrawFramebuffer);
    gl.framebufferTexture2D(gl.DRAW_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, destination.object, 0);
    if (gl.checkFramebufferStatus(gl.DRAW_FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) throw new Error('Resolve destination framebuffer is incomplete.');
    gl.blitFramebuffer(0, 0, source.width, source.height, 0, 0, destination.width, destination.height, gl.COLOR_BUFFER_BIT, gl.NEAREST);
  } finally {
    gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
    gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
    invalidateExecutionBindings(host);
  }
}

function generateMipmaps(host, state, handle) {
  if (state.passActive) throw new Error('Mipmap generation cannot execute inside a render pass.');
  const texture = requireResource(host, handle, ResourceKind.Texture);
  if (texture.isRenderbuffer || texture.samples !== 1) throw new Error('Multisampled attachments cannot generate mipmaps; resolve first.');
  host.gl.bindTexture(texture.target, texture.object);
  host.gl.generateMipmap(texture.target);
  host.gl.bindTexture(texture.target, null);
}

function applyPipelineState(gl, pipeline, stencilReference) {
  if (pipeline.blend.enabled) {
    gl.enable(gl.BLEND);
    gl.blendFuncSeparate(blendFactor(gl, pipeline.blend.color.source), blendFactor(gl, pipeline.blend.color.destination), blendFactor(gl, pipeline.blend.alpha.source), blendFactor(gl, pipeline.blend.alpha.destination));
    gl.blendEquationSeparate(blendOperation(gl, pipeline.blend.color.operation), blendOperation(gl, pipeline.blend.alpha.operation));
  } else gl.disable(gl.BLEND);
  if (pipeline.depthStencil.depthTest) { gl.enable(gl.DEPTH_TEST); gl.depthFunc(compare(gl, pipeline.depthStencil.depthCompare)); }
  else gl.disable(gl.DEPTH_TEST);
  gl.depthMask(pipeline.depthStencil.depthWrite);
  if (pipeline.depthStencil.stencilEnabled) { gl.enable(gl.STENCIL_TEST); applyStencil(gl, pipeline.depthStencil, stencilReference); }
  else gl.disable(gl.STENCIL_TEST);
  if (pipeline.cullMode === 0) gl.disable(gl.CULL_FACE);
  else { gl.enable(gl.CULL_FACE); gl.cullFace(pipeline.cullMode === 1 ? gl.FRONT : gl.BACK); }
  gl.frontFace(pipeline.frontFace === 2 ? gl.CW : gl.CCW);
  const mask = pipeline.colorWriteMask;
  gl.colorMask((mask & 1) !== 0, (mask & 2) !== 0, (mask & 4) !== 0, (mask & 8) !== 0);
}

function applyStencil(gl, state, reference) {
  applyStencilFace(gl, gl.FRONT, state.front, reference, state.readMask, state.writeMask);
  applyStencilFace(gl, gl.BACK, state.back, reference, state.readMask, state.writeMask);
}

function applyStencilFace(gl, face, state, reference, readMask, writeMask) {
  gl.stencilFuncSeparate(face, compare(gl, state.compare), reference, readMask);
  gl.stencilOpSeparate(face, stencilOperation(gl, state.fail), stencilOperation(gl, state.depthFail), stencilOperation(gl, state.pass));
  gl.stencilMaskSeparate(face, writeMask);
}

function readStencilFace(reader) { return { compare: reader.u8(), fail: reader.u8(), depthFail: reader.u8(), pass: reader.u8() }; }

function attachTexture(gl, texture, layer, attachment) {
  if (texture.isRenderbuffer) { gl.framebufferRenderbuffer(gl.FRAMEBUFFER, attachment, gl.RENDERBUFFER, texture.object); return; }
  if (texture.target === gl.TEXTURE_2D) gl.framebufferTexture2D(gl.FRAMEBUFFER, attachment, gl.TEXTURE_2D, texture.object, 0);
  else gl.framebufferTextureLayer(gl.FRAMEBUFFER, attachment, texture.object, 0, layer);
}

function requireResource(host, handle, expectedKind) {
  if (!handle.valid || handle.kind !== expectedKind) throw new Error(`Expected resource kind ${expectedKind}, received ${formatHandle(handle)}.`);
  const resource = host.resources.get(handle.id);
  if (!resource || resource.kind !== expectedKind || resource.generation !== handle.generation)
    throw new Error(`GPU resource ${formatHandle(handle)} is missing or stale.`);
  return resource;
}

function formatHandle(handle) { return `${handle.kind}:${handle.id}:${handle.generation}`; }

function requireHost(hostId) {
  const host = hosts.get(hostId);
  if (!host) throw new Error(`Unknown Avalonia2D WebGL host ${hostId}.`);
  return host;
}

function requirePass(state) { if (!state.passActive) throw new Error('No render pass is active.'); }
function requirePipeline(state) { requirePass(state); if (!state.pipeline) throw new Error('No render pipeline is bound.'); }

function destroyAllResources(host) {
  const resources = [...host.resources.values()].sort((a, b) => b.kind - a.kind);
  for (const resource of resources) deleteGlResource(host.gl, resource);
  host.resources.clear();
}

function deleteGlResource(gl, resource) {
  switch (resource.kind) {
    case ResourceKind.Buffer: gl.deleteBuffer(resource.object); break;
    case ResourceKind.Texture: resource.isRenderbuffer ? gl.deleteRenderbuffer(resource.object) : gl.deleteTexture(resource.object); break;
    case ResourceKind.Sampler: gl.deleteSampler(resource.object); break;
    case ResourceKind.Shader: gl.deleteShader(resource.object); break;
    case ResourceKind.Pipeline: gl.deleteVertexArray(resource.vao); gl.deleteProgram(resource.object); break;
    case ResourceKind.RenderTarget: gl.deleteFramebuffer(resource.object); break;
    case ResourceKind.BindGroup: break;
  }
}

function pollFences(host) {
  const { gl } = host;
  while (host.fences.length) {
    const fence = host.fences[0];
    const status = gl.clientWaitSync(fence.sync, 0, 0);
    if (status === gl.WAIT_FAILED) throw new Error('WebGL2 GPU fence wait failed.');
    if (status !== gl.ALREADY_SIGNALED && status !== gl.CONDITION_SATISFIED) break;
    host.fences.shift();
    gl.deleteSync(fence.sync);
    host.completedFence = fence.value;
  }
}

function beginGpuTimer(host) {
  const { gl, timerExtension } = host;
  if (!timerExtension || host.activeGpuQuery) return;
  const query = gl.createQuery();
  if (!query) return;
  gl.beginQuery(timerExtension.TIME_ELAPSED_EXT, query);
  host.activeGpuQuery = query;
}

function endGpuTimer(host) {
  const { gl, timerExtension } = host;
  if (!timerExtension || !host.activeGpuQuery) return;
  gl.endQuery(timerExtension.TIME_ELAPSED_EXT);
  host.gpuQueries.push(host.activeGpuQuery);
  host.activeGpuQuery = null;
}

function cancelGpuTimer(host) {
  const { gl, timerExtension } = host;
  if (!timerExtension || !host.activeGpuQuery) return;
  try { gl.endQuery(timerExtension.TIME_ELAPSED_EXT); } catch { }
  gl.deleteQuery(host.activeGpuQuery);
  host.activeGpuQuery = null;
}

function pollGpuQueries(host) {
  const { gl, timerExtension } = host;
  if (!timerExtension) return;
  while (host.gpuQueries.length) {
    const query = host.gpuQueries[0];
    const available = gl.getQueryParameter(query, gl.QUERY_RESULT_AVAILABLE);
    const disjoint = gl.getParameter(timerExtension.GPU_DISJOINT_EXT);
    if (!available) break;
    host.gpuQueries.shift();
    if (!disjoint) host.lastGpuMilliseconds = Number(gl.getQueryParameter(query, gl.QUERY_RESULT)) / 1_000_000;
    gl.deleteQuery(query);
  }
}

function texturePixelView(gl, info, bytes) {
  if (info.type !== gl.FLOAT) return bytes;
  if ((bytes.byteLength & 3) !== 0) throw new Error('RGBA32F texture payload must be 4-byte aligned in length.');
  if ((bytes.byteOffset & 3) === 0) return new Float32Array(bytes.buffer, bytes.byteOffset, bytes.byteLength >>> 2);
  // Packet fields are byte-packed and are not guaranteed to start at a Float32Array-aligned offset.
  // Copy only on float texture creation/update; steady-state visual animation performs no texture upload.
  const aligned = new Float32Array(bytes.byteLength >>> 2);
  new Uint8Array(aligned.buffer).set(bytes);
  return aligned;
}

function textureFormat(gl, format) {
  switch (format) {
    case 1: return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bytesPerPixel: 4 };
    case 2: return { internalFormat: gl.SRGB8_ALPHA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bytesPerPixel: 4 };
    case 3: return { internalFormat: gl.R8, format: gl.RED, type: gl.UNSIGNED_BYTE, bytesPerPixel: 1 };
    case 4: return { internalFormat: gl.DEPTH24_STENCIL8, format: gl.DEPTH_STENCIL, type: gl.UNSIGNED_INT_24_8, bytesPerPixel: 4 };
    case 5: return { internalFormat: gl.RGBA32F, format: gl.RGBA, type: gl.FLOAT, bytesPerPixel: 16 };
    default: throw new Error(`Unsupported texture format ${format}.`);
  }
}

function vertexFormat(gl, format) {
  switch (format) {
    case 1: return { components: 1, type: gl.FLOAT, normalized: false, integer: false };
    case 2: return { components: 2, type: gl.FLOAT, normalized: false, integer: false };
    case 3: return { components: 3, type: gl.FLOAT, normalized: false, integer: false };
    case 4: return { components: 4, type: gl.FLOAT, normalized: false, integer: false };
    case 5: return { components: 4, type: gl.UNSIGNED_BYTE, normalized: true, integer: false };
    case 6: return { components: 1, type: gl.UNSIGNED_INT, normalized: false, integer: true };
    case 7: return { components: 2, type: gl.UNSIGNED_INT, normalized: false, integer: true };
    case 8: return { components: 4, type: gl.UNSIGNED_INT, normalized: false, integer: true };
    default: throw new Error(`Unsupported vertex format ${format}.`);
  }
}

function transformFeedbackPrimitive(gl, value) {
  if (value === 5) return gl.POINTS;
  if (value === 3 || value === 4) return gl.LINES;
  if (value === 1 || value === 2) return gl.TRIANGLES;
  throw new Error(`Unsupported transform-feedback topology ${value}.`);
}
function topology(gl, value) {
  return value === 1 ? gl.TRIANGLES : value === 2 ? gl.TRIANGLE_STRIP : value === 3 ? gl.LINES : value === 4 ? gl.LINE_STRIP : value === 5 ? gl.POINTS : (() => { throw new Error(`Unsupported topology ${value}.`); })();
}
function compare(gl, value) { return [0, gl.NEVER, gl.LESS, gl.LEQUAL, gl.EQUAL, gl.GEQUAL, gl.GREATER, gl.NOTEQUAL, gl.ALWAYS][value]; }
function stencilOperation(gl, value) { return [0, gl.KEEP, gl.ZERO, gl.REPLACE, gl.INCR, gl.DECR, gl.INVERT, gl.INCR_WRAP, gl.DECR_WRAP][value]; }
function blendOperation(gl, value) { return [0, gl.FUNC_ADD, gl.FUNC_SUBTRACT, gl.FUNC_REVERSE_SUBTRACT, gl.MIN, gl.MAX][value]; }
function blendFactor(gl, value) {
  return [0, gl.ZERO, gl.ONE, gl.SRC_COLOR, gl.ONE_MINUS_SRC_COLOR, gl.DST_COLOR, gl.ONE_MINUS_DST_COLOR,
    gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA, gl.DST_ALPHA, gl.ONE_MINUS_DST_ALPHA, gl.CONSTANT_COLOR,
    gl.ONE_MINUS_CONSTANT_COLOR, gl.CONSTANT_ALPHA, gl.ONE_MINUS_CONSTANT_ALPHA, gl.SRC_ALPHA_SATURATE][value];
}
function addressMode(gl, value) { return value === 1 ? gl.CLAMP_TO_EDGE : value === 2 ? gl.REPEAT : gl.MIRRORED_REPEAT; }
function minFilter(gl, min, mip) {
  if (min === 1 && mip === 1) return gl.NEAREST_MIPMAP_NEAREST;
  if (min === 2 && mip === 1) return gl.LINEAR_MIPMAP_NEAREST;
  if (min === 1 && mip === 2) return gl.NEAREST_MIPMAP_LINEAR;
  return gl.LINEAR_MIPMAP_LINEAR;
}
