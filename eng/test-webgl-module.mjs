import assert from 'node:assert/strict';
import path from 'node:path';
import { pathToFileURL } from 'node:url';

const calls = [];
const listeners = new Map();
let objectId = 1;
const constants = {
  ARRAY_BUFFER: 0x8892, ELEMENT_ARRAY_BUFFER: 0x8893, UNIFORM_BUFFER: 0x8A11,
  TRANSFORM_FEEDBACK_BUFFER: 0x8C8E, INTERLEAVED_ATTRIBS: 0x8C8C, RASTERIZER_DISCARD: 0x8C89,
  COPY_READ_BUFFER: 0x8F36, COPY_WRITE_BUFFER: 0x8F37,
  STATIC_DRAW: 0x88E4, DYNAMIC_DRAW: 0x88E8,
  TEXTURE_2D: 0x0DE1, TEXTURE_2D_ARRAY: 0x8C1A, TEXTURE0: 0x84C0,
  TEXTURE_MIN_FILTER: 0x2801, TEXTURE_MAG_FILTER: 0x2800,
  TEXTURE_WRAP_S: 0x2802, TEXTURE_WRAP_T: 0x2803, TEXTURE_WRAP_R: 0x8072, TEXTURE_MAX_LEVEL: 0x813D,
  UNPACK_ALIGNMENT: 0x0CF5, RGBA8: 0x8058, SRGB8_ALPHA8: 0x8C43, R8: 0x8229,
  DEPTH24_STENCIL8: 0x88F0, RGBA: 0x1908, RED: 0x1903, DEPTH_STENCIL: 0x84F9,
  UNSIGNED_BYTE: 0x1401, UNSIGNED_SHORT: 0x1403, UNSIGNED_INT: 0x1405, UNSIGNED_INT_24_8: 0x84FA, FLOAT: 0x1406,
  VERTEX_SHADER: 0x8B31, FRAGMENT_SHADER: 0x8B30, COMPILE_STATUS: 0x8B81, LINK_STATUS: 0x8B82,
  FRAMEBUFFER: 0x8D40, READ_FRAMEBUFFER: 0x8CA8, DRAW_FRAMEBUFFER: 0x8CA9, RENDERBUFFER: 0x8D41, FRAMEBUFFER_COMPLETE: 0x8CD5, COLOR_ATTACHMENT0: 0x8CE0, DEPTH_STENCIL_ATTACHMENT: 0x821A,
  COLOR_BUFFER_BIT: 0x4000, DEPTH_BUFFER_BIT: 0x0100, STENCIL_BUFFER_BIT: 0x0400,
  BLEND: 0x0BE2, DEPTH_TEST: 0x0B71, STENCIL_TEST: 0x0B90, CULL_FACE: 0x0B44, SCISSOR_TEST: 0x0C11,
  FRONT: 0x0404, BACK: 0x0405, CW: 0x0900, CCW: 0x0901,
  POINTS: 0x0000, TRIANGLES: 0x0004, TRIANGLE_STRIP: 0x0005, LINES: 0x0001, LINE_STRIP: 0x0003,
  SYNC_GPU_COMMANDS_COMPLETE: 0x9117, ALREADY_SIGNALED: 0x911A, CONDITION_SATISFIED: 0x911C, WAIT_FAILED: 0x911D,
  MAX_TEXTURE_SIZE: 0x0D33, MAX_ARRAY_TEXTURE_LAYERS: 0x88FF, MAX_VERTEX_ATTRIBS: 0x8869,
  MAX_COMBINED_TEXTURE_IMAGE_UNITS: 0x8B4D, MAX_UNIFORM_BUFFER_BINDINGS: 0x8A2F,
  UNIFORM_BUFFER_OFFSET_ALIGNMENT: 0x8A34, MAX_COLOR_ATTACHMENTS: 0x8CDF, MAX_SAMPLES: 0x8D57, RENDERER: 0x1F01, VERSION: 0x1F02,
  INVALID_INDEX: 0xffffffff,
  NEAREST: 0x2600, LINEAR: 0x2601, NEAREST_MIPMAP_NEAREST: 0x2700, LINEAR_MIPMAP_NEAREST: 0x2701,
  NEAREST_MIPMAP_LINEAR: 0x2702, LINEAR_MIPMAP_LINEAR: 0x2703, CLAMP_TO_EDGE: 0x812F, REPEAT: 0x2901, MIRRORED_REPEAT: 0x8370,
  ZERO: 0, ONE: 1, SRC_COLOR: 0x0300, ONE_MINUS_SRC_COLOR: 0x0301, SRC_ALPHA: 0x0302, ONE_MINUS_SRC_ALPHA: 0x0303,
  DST_ALPHA: 0x0304, ONE_MINUS_DST_ALPHA: 0x0305, DST_COLOR: 0x0306, ONE_MINUS_DST_COLOR: 0x0307,
  SRC_ALPHA_SATURATE: 0x0308, CONSTANT_COLOR: 0x8001, ONE_MINUS_CONSTANT_COLOR: 0x8002,
  CONSTANT_ALPHA: 0x8003, ONE_MINUS_CONSTANT_ALPHA: 0x8004,
  FUNC_ADD: 0x8006, MIN: 0x8007, MAX: 0x8008, FUNC_SUBTRACT: 0x800A, FUNC_REVERSE_SUBTRACT: 0x800B,
  NEVER: 0x0200, LESS: 0x0201, EQUAL: 0x0202, LEQUAL: 0x0203, GREATER: 0x0204, NOTEQUAL: 0x0205, GEQUAL: 0x0206, ALWAYS: 0x0207,
  KEEP: 0x1E00, REPLACE: 0x1E01, INCR: 0x1E02, DECR: 0x1E03, INVERT: 0x150A, INCR_WRAP: 0x8507, DECR_WRAP: 0x8508
};

const glMethods = {
  getExtension: () => null,
  getParameter: parameter => {
    if (parameter === constants.RENDERER) return 'Mock Raster GPU';
    if (parameter === constants.VERSION) return 'WebGL 2.0 Mock';
    if (parameter === constants.MAX_TEXTURE_SIZE) return 8192;
    if (parameter === constants.MAX_ARRAY_TEXTURE_LAYERS) return 256;
    if (parameter === constants.MAX_VERTEX_ATTRIBS) return 16;
    if (parameter === constants.MAX_COMBINED_TEXTURE_IMAGE_UNITS) return 16;
    if (parameter === constants.MAX_UNIFORM_BUFFER_BINDINGS) return 12;
    if (parameter === constants.UNIFORM_BUFFER_OFFSET_ALIGNMENT) return 256;
    if (parameter === constants.MAX_COLOR_ATTACHMENTS) return 4;
    if (parameter === constants.MAX_SAMPLES) return 4;
    return 0;
  },
  createBuffer: () => ({ type: 'buffer', id: objectId++ }),
  createTexture: () => ({ type: 'texture', id: objectId++ }),
  createSampler: () => ({ type: 'sampler', id: objectId++ }),
  createShader: () => ({ type: 'shader', id: objectId++ }),
  createProgram: () => ({ type: 'program', id: objectId++ }),
  createVertexArray: () => ({ type: 'vao', id: objectId++ }),
  createFramebuffer: () => ({ type: 'framebuffer', id: objectId++ }),
  createRenderbuffer: () => ({ type: 'renderbuffer', id: objectId++ }),
  blitFramebuffer: (...args) => calls.push(['blitFramebuffer', ...args]),
  fenceSync: () => ({ type: 'sync', id: objectId++ }),
  clientWaitSync: () => constants.ALREADY_SIGNALED,
  getShaderParameter: () => true,
  getProgramParameter: () => true,
  getShaderInfoLog: () => '',
  getProgramInfoLog: () => '',
  getUniformLocation: () => ({ type: 'uniform', id: objectId++ }),
  getUniformBlockIndex: () => 0,
  checkFramebufferStatus: () => constants.FRAMEBUFFER_COMPLETE,
  drawArraysInstanced: (...args) => calls.push(['drawArraysInstanced', ...args]),
  clearColor: (...args) => calls.push(['clearColor', ...args]),
  clear: (...args) => calls.push(['clear', ...args]),
  viewport: (...args) => calls.push(['viewport', ...args]),
  scissor: (...args) => calls.push(['scissor', ...args])
};
const gl = new Proxy({ ...constants, ...glMethods }, {
  get(target, property) {
    if (property in target) return target[property];
    if (typeof property === 'string') {
      const fn = (...args) => calls.push([property, ...args]);
      target[property] = fn;
      return fn;
    }
  }
});

const canvas = {
  style: {}, width: 0, height: 0, removed: false,
  getContext: kind => kind === 'webgl2' ? gl : null,
  addEventListener: (name, callback) => listeners.set(name, callback),
  removeEventListener: name => listeners.delete(name),
  remove: () => { canvas.removed = true; }
};
globalThis.window = { devicePixelRatio: 1.5 };
globalThis.document = {
  createElement: tag => { assert.equal(tag, 'canvas'); return canvas; },
  body: { appendChild: element => assert.equal(element, canvas) }
};

class Writer {
  constructor() { this.bytes = []; }
  u8(v) { this.bytes.push(v & 255); }
  u16(v) { this.bytes.push(v & 255, (v >>> 8) & 255); }
  i32(v) { this.u32(v >>> 0); }
  u32(v) { this.bytes.push(v & 255, (v >>> 8) & 255, (v >>> 16) & 255, (v >>> 24) & 255); }
  i64(v) { const n = BigInt(v); for (let i = 0n; i < 8n; i++) this.u8(Number((n >> (i * 8n)) & 255n)); }
  f32(v) { const b = new Uint8Array(4); new DataView(b.buffer).setFloat32(0, v, true); this.raw(b); }
  raw(values) { for (const value of values) this.u8(value); }
  bytesValue(values) { this.i32(values.length); this.raw(values); }
  string(value) { this.bytesValue(new TextEncoder().encode(value)); }
  handle(id, kind, generation = 1) { this.i32(id); this.i32(id === 0 ? 0 : generation); this.u8(id === 0 ? 0 : kind); }
  resourceHeader(kind, id) { this.u8(1); this.u8(kind); this.u16(0); this.i32(id); this.i32(1); }
  finish() { return Uint8Array.from(this.bytes); }
}

function createRasterPacket(fence = 1) {
  const w = new Writer();
  w.u32(0x32494852); w.u16(6); w.u16(5); w.i32(4); w.i32(6); w.i64(4); w.i64(fence); w.i32(-1);
  w.resourceHeader(1, 1);
  const vertices = new Uint8Array(new Float32Array([-0.7, -0.6, 0.7, -0.6, 0, 0.7]).buffer);
  w.i32(vertices.length); w.u32(1); w.string('triangle-buffer'); w.bytesValue(vertices);
  w.resourceHeader(4, 2); w.u8(1); w.string('triangle-vs'); w.string('#version 300 es\nlayout(location=0) in vec2 aPosition; void main(){gl_Position=vec4(aPosition,0.0,1.0);}');
  w.resourceHeader(4, 3); w.u8(2); w.string('triangle-fs'); w.string('#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(0.2,0.8,1.0,1.0);}');
  w.resourceHeader(5, 4);
  w.handle(2, 4); w.handle(3, 4); w.u8(1); w.u8(0); w.u8(1); w.u8(15); w.u8(1); w.u8(0);
  w.u8(0); w.u8(2); w.u8(1); w.u8(1); w.u8(2); w.u8(1); w.u8(1);
  w.u8(0); w.u8(0); w.u8(8); w.u8(0);
  for (let i = 0; i < 2; i++) { w.u8(8); w.u8(1); w.u8(1); w.u8(1); }
  w.u32(0xffffffff); w.u32(0xffffffff);
  w.i32(1); w.i32(0); w.i32(8); w.u8(1); w.i32(1); w.string('aPosition'); w.i32(0); w.u8(2); w.i32(0);
  w.i32(0); w.i32(0); w.string('triangle-pipeline');
  w.u8(1); w.handle(0, 0); w.u8(2); w.u8(1); w.f32(0.01); w.f32(0.02); w.f32(0.04); w.f32(1); w.u8(3); w.u8(2); w.f32(1); w.u32(0);
  w.u8(3); w.handle(4, 5);
  w.u8(4); w.f32(0); w.f32(0); w.f32(480); w.f32(270); w.f32(0); w.f32(1);
  w.u8(9); w.i32(0); w.handle(1, 1); w.i32(0); w.i32(vertices.length);
  w.u8(12); w.i32(3); w.i32(2); w.i32(0); w.i32(0);
  w.u8(2);
  return w.finish();
}

function createSteadyRasterPacket(fence) {
  const w = new Writer();
  w.u32(0x32494852); w.u16(6); w.u16(20); w.i32(0); w.i32(6); w.i64(4); w.i64(fence); w.i32(0);
  w.u8(1); w.handle(0, 0); w.u8(2); w.u8(1); w.f32(0.01); w.f32(0.02); w.f32(0.04); w.f32(1); w.u8(3); w.u8(2); w.f32(1); w.u32(0);
  w.u8(3); w.handle(4, 5);
  w.u8(4); w.f32(0); w.f32(0); w.f32(480); w.f32(270); w.f32(0); w.f32(1);
  w.u8(9); w.i32(0); w.handle(1, 1); w.i32(0); w.i32(24);
  w.u8(12); w.i32(3); w.i32(2); w.i32(0); w.i32(0);
  w.u8(2);
  return w.finish();
}

function createSteadyRasterReusePacket(fence) {
  const w = new Writer();
  w.u32(0x32494852); w.u16(6); w.u16(12); w.i32(0); w.i32(6); w.i64(4); w.i64(fence); w.i32(0);
  return w.finish();
}

function createTransformFeedbackPacket(fence) {
  const w = new Writer();
  w.u32(0x32494852); w.u16(6); w.u16(4); w.i32(5); w.i32(8); w.i64(9); w.i64(fence); w.i32(-1);

  const source = new Uint8Array(new Float32Array([0.1, 0.2, 0.3, 0.4]).buffer);
  w.resourceHeader(1, 5); w.i32(source.length); w.u32((1 << 0) | (1 << 5)); w.string('tf-source'); w.bytesValue(source);
  w.resourceHeader(1, 6); w.i32(source.length); w.u32((1 << 0) | (1 << 5) | (1 << 6)); w.string('tf-destination'); w.bytesValue(new Uint8Array());
  w.resourceHeader(4, 7); w.u8(1); w.string('tf-vs'); w.string('#version 300 es\nlayout(location=0) in float aValue; out float tfValue; void main(){tfValue=aValue+1.0;gl_Position=vec4(0.0);}');
  w.resourceHeader(4, 8); w.u8(2); w.string('tf-fs'); w.string('#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(0.0);}');
  w.resourceHeader(5, 9);
  w.handle(7, 4); w.handle(8, 4); w.u8(5); w.u8(0); w.u8(1); w.u8(15); w.u8(1); w.u8(0);
  w.u8(0); w.u8(2); w.u8(1); w.u8(1); w.u8(2); w.u8(1); w.u8(1);
  w.u8(0); w.u8(0); w.u8(8); w.u8(0);
  for (let i = 0; i < 2; i++) { w.u8(8); w.u8(1); w.u8(1); w.u8(1); }
  w.u32(0xffffffff); w.u32(0xffffffff);
  w.i32(1); w.i32(0); w.i32(4); w.u8(1); w.i32(1); w.string('aValue'); w.i32(0); w.u8(1); w.i32(0);
  w.i32(0);
  w.i32(1); w.string('tfValue');
  w.string('transform-feedback-pipeline');

  w.u8(1); w.handle(0, 0); w.u8(2); w.u8(1); w.f32(0); w.f32(0); w.f32(0); w.f32(0); w.u8(3); w.u8(2); w.f32(1); w.u32(0);
  w.u8(3); w.handle(9, 5);
  w.u8(9); w.i32(0); w.handle(5, 1); w.i32(0); w.i32(source.length);
  w.u8(16); w.handle(6, 1); w.i32(0); w.i32(source.length);
  w.u8(17);
  w.u8(12); w.i32(4); w.i32(1); w.i32(0); w.i32(0);
  w.u8(18);
  w.u8(2);
  return w.finish();
}


function createResolvePacket(fence) {
  const w = new Writer();
  w.u32(0x32494852); w.u16(6); w.u16(0); w.i32(2); w.i32(1); w.i64(11); w.i64(fence); w.i32(-1);
  w.resourceHeader(2, 10); w.u8(1); w.u8(1); w.u16(1); w.u16(1); w.u16(4); w.u32(1 << 1); w.i32(64); w.i32(64); w.string('msaa-source'); w.bytesValue(new Uint8Array());
  w.resourceHeader(2, 11); w.u8(1); w.u8(1); w.u16(1); w.u16(1); w.u16(1); w.u32((1 << 0) | (1 << 1)); w.i32(64); w.i32(64); w.string('resolved-destination'); w.bytesValue(new Uint8Array());
  w.u8(19); w.handle(10, 2); w.handle(11, 2);
  return w.finish();
}

const modulePath = path.resolve(import.meta.dirname, '../src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js');
const webgl = await import(`${pathToFileURL(modulePath).href}?contract-test=2`);
const host = webgl.createHost();
assert.equal(host, 1);
const packedSize = webgl.updateHost(host, 10, 20, 320, 180, true);
assert.equal(packedSize, 480 * 65536 + 270);
assert.equal(canvas.style.left, '10px');
assert.equal(canvas.style.top, '20px');
assert.equal(canvas.width, 480);
assert.equal(canvas.height, 270);
assert.equal(webgl.getRhiAdapterName(host), 'Mock Raster GPU');
assert.equal(webgl.getRhiLimit(host, 1), 8192);
assert.ok((webgl.getRhiFeatureMask(host) & (1 << 10)) !== 0);
assert.ok((webgl.getRhiFeatureMask(host) & (1 << 14)) !== 0, 'WebGL2 must expose portable transform feedback');
assert.ok((webgl.getRhiFeatureMask(host) & (1 << 15)) !== 0, 'WebGL2 must expose multisampled render targets');
assert.ok((webgl.getRhiFeatureMask(host) & (1 << 16)) !== 0, 'WebGL2 must expose framebuffer resolve');
assert.equal(webgl.getRhiLimit(host, 8), 4, 'WebGL2 sample-count limit must come from MAX_SAMPLES');

{ const packet = createRasterPacket(1); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 2); }
assert.ok(calls.some(call => call[0] === 'drawArraysInstanced' && call[3] === 3 && call[4] === 2));
assert.ok(calls.some(call => call[0] === 'clearColor'));
const useProgramCallsAfterBootstrap = calls.filter(call => call[0] === 'useProgram').length;
{ const packet = createSteadyRasterPacket(2); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 3); }
assert.equal(calls.filter(call => call[0] === 'useProgram').length, useProgramCallsAfterBootstrap, 'steady packet should retain the bound program/VAO cache');
const drawCallsBeforeRetainedReuse = calls.filter(call => call[0] === 'drawArraysInstanced').length;
{ const packet = createSteadyRasterReusePacket(3); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 4); }
assert.equal(calls.filter(call => call[0] === 'drawArraysInstanced').length, drawCallsBeforeRetainedReuse + 1, 'retained command stream must execute without retransmitting command bytes');
{ const packet = createTransformFeedbackPacket(4); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 5); }
assert.ok(calls.some(call => call[0] === 'transformFeedbackVaryings' && call[2]?.[0] === 'tfValue'), 'pipeline must declare transform-feedback varying before link');
assert.ok(calls.some(call => call[0] === 'bindBufferRange' && call[1] === constants.TRANSFORM_FEEDBACK_BUFFER), 'transform-feedback destination must be range-bound on the GPU');
assert.ok(calls.some(call => call[0] === 'beginTransformFeedback' && call[1] === constants.POINTS), 'transform-feedback simulation draw must begin as point primitives');
assert.ok(calls.some(call => call[0] === 'endTransformFeedback'), 'transform-feedback simulation draw must terminate explicitly');
assert.ok(calls.some(call => call[0] === 'enable' && call[1] === constants.RASTERIZER_DISCARD), 'GPU simulation must enable rasterizer discard');
assert.ok(calls.some(call => call[0] === 'disable' && call[1] === constants.RASTERIZER_DISCARD), 'GPU simulation must restore rasterizer discard state');
{ const packet = createResolvePacket(5); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 5); }
assert.ok(calls.some(call => call[0] === 'renderbufferStorageMultisample' && call[2] === 4), 'MSAA texture resources must allocate a GPU multisampled renderbuffer');
assert.ok(calls.some(call => call[0] === 'blitFramebuffer'), 'ResolveTexture must execute a hardware framebuffer blit');

listeners.get('webglcontextlost')?.({ preventDefault() {} });
{ const packet = createRasterPacket(6); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 0); }
listeners.get('webglcontextrestored')?.();
assert.equal(webgl.consumeContextResetFlag(host), true);
assert.equal(webgl.consumeContextResetFlag(host), false);
{ const packet = createRasterPacket(6); assert.equal(webgl.submitRhiPacket(host, packet, packet.byteLength), 7); }

webgl.destroyHost(host);
assert.equal(canvas.removed, true);
console.log('WebGL2 raster-RHI module contract test passed.');
