using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Scene;

namespace Avalonia2D.Render2D.Clipping;

/// <summary>
/// GPU stencil-mask writer for nested analytic and arbitrary tessellated vector clips. Mask pixels are
/// produced only by GPU draws; the CPU may prepare vector triangles but never rasterizes a bitmap mask.
/// </summary>
public sealed class ClipMaskRenderer2D : IDisposable
{
    private const int Frames = 3;
    private const int MasksPerFrame = 512;
    private const int PolygonVerticesPerFrame = 16_384;

    private readonly Scene2D _scene;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D _quad;
    private readonly RhiResourceHandle2D _instances;
    private readonly RhiResourceHandle2D _polygonVertices;
    private readonly Vector2[] _polygonScratch = new Vector2[PolygonVerticesPerFrame];
    private readonly RhiResourceHandle2D _shapeVs;
    private readonly RhiResourceHandle2D _shapeFs;
    private readonly RhiResourceHandle2D _polygonVs;
    private readonly RhiResourceHandle2D _polygonFs;
    private readonly RhiResourceHandle2D[] _uniforms = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[] _groups = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[,] _shapePipelines = new RhiResourceHandle2D[3, 2];
    private readonly RhiResourceHandle2D[,] _polygonPipelines = new RhiResourceHandle2D[3, 2];
    private long _frame = -1;
    private int _maskCursor;
    private int _polygonCursor;
    private int _preparedWidth;
    private int _preparedHeight;
    private bool _disposed;

    public ClipMaskRenderer2D(Scene2D scene, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        var quad = new UnitQuad[] { new(0, 0), new(1, 0), new(0, 1), new(1, 1) };
        _quad = resources.CreateBuffer(new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<UnitQuad>(), RhiBufferUsage2D.Vertex, "clip-quad"), MemoryMarshal.AsBytes(quad.AsSpan()));
        _instances = resources.CreateBuffer(new RhiBufferDescriptor2D(Frames * MasksPerFrame * MaskInstance.Size, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, "clip-mask-ring"));
        _polygonVertices = resources.CreateBuffer(new RhiBufferDescriptor2D(Frames * PolygonVerticesPerFrame * Marshal.SizeOf<Vector2>(), RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, "clip-polygon-ring"));
        for (var index = 0; index < Frames; index++)
            _uniforms[index] = resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<ClipUniform>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"clip-frame-{index}"));
        _shapeVs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, ShapeVertexShader, "clip-mask-vs"));
        _shapeFs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, ShapeFragmentShader, "clip-mask-fs"));
        _polygonVs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, PolygonVertexShader, "clip-polygon-vs"));
        _polygonFs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, PolygonFragmentShader, "clip-polygon-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _shapePipelines[(int)format, 0] = CreateShapePipeline(format, push: true);
            _shapePipelines[(int)format, 1] = CreateShapePipeline(format, push: false);
            _polygonPipelines[(int)format, 0] = CreatePolygonPipeline(format, push: true);
            _polygonPipelines[(int)format, 1] = CreatePolygonPipeline(format, push: false);
        }
    }

    public void RecordPush(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, int previousDepth, ShapeDescriptor2D mask, RhiTextureFormat2D colorFormat, int targetWidth = 0, int targetHeight = 0)
    {
        if (previousDepth < 0 || previousDepth >= 255) throw new ArgumentOutOfRangeException(nameof(previousDepth));
        RecordShape(pass, context, (uint)previousDepth, mask, colorFormat, push: true, targetWidth, targetHeight);
    }

    public void RecordPop(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, int currentDepth, ShapeDescriptor2D mask, RhiTextureFormat2D colorFormat, int targetWidth = 0, int targetHeight = 0)
    {
        if (currentDepth <= 0 || currentDepth > 255) throw new ArgumentOutOfRangeException(nameof(currentDepth));
        RecordShape(pass, context, (uint)currentDepth, mask, colorFormat, push: false, targetWidth, targetHeight);
    }

    public void RecordPushPolygon(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, int previousDepth, in VectorPathMesh2D mesh, Matrix3x2 transform, RhiTextureFormat2D colorFormat, int targetWidth = 0, int targetHeight = 0)
    {
        if (previousDepth < 0 || previousDepth >= 255) throw new ArgumentOutOfRangeException(nameof(previousDepth));
        RecordPolygon(pass, context, (uint)previousDepth, mesh, transform, colorFormat, push: true, targetWidth, targetHeight);
    }

    public void RecordPopPolygon(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, int currentDepth, in VectorPathMesh2D mesh, Matrix3x2 transform, RhiTextureFormat2D colorFormat, int targetWidth = 0, int targetHeight = 0)
    {
        if (currentDepth <= 0 || currentDepth > 255) throw new ArgumentOutOfRangeException(nameof(currentDepth));
        RecordPolygon(pass, context, (uint)currentDepth, mesh, transform, colorFormat, push: false, targetWidth, targetHeight);
    }

    /// <summary>
    /// Prepares mask coordinates for a specific camera-stack view. Use one ClipMaskRenderer2D instance per
    /// independently-recorded view in a frame so ring-buffer writes cannot alias earlier mask commands.
    /// </summary>
    public void PrepareView(in RhiFrameContext2D context, in Avalonia2D.Scene.Cameras.CameraSnapshot2D camera, int targetWidth = 0, int targetHeight = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frame == context.FrameNumber) throw new InvalidOperationException("ClipMaskRenderer2D is already prepared for this frame. Use one mask renderer per camera-stack view.");
        var width = targetWidth > 0 ? targetWidth : context.PixelWidth;
        var height = targetHeight > 0 ? targetHeight : context.PixelHeight;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        PrepareFrameState(context.FrameNumber, width, height, in camera);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var group in _groups) if (group.IsValid && _resources.IsAlive(group)) _resources.Destroy(group);
        foreach (var pipeline in _shapePipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var pipeline in _polygonPipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_polygonFs)) _resources.Destroy(_polygonFs);
        if (_resources.IsAlive(_polygonVs)) _resources.Destroy(_polygonVs);
        if (_resources.IsAlive(_shapeFs)) _resources.Destroy(_shapeFs);
        if (_resources.IsAlive(_shapeVs)) _resources.Destroy(_shapeVs);
        foreach (var uniform in _uniforms) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        if (_resources.IsAlive(_polygonVertices)) _resources.Destroy(_polygonVertices);
        if (_resources.IsAlive(_instances)) _resources.Destroy(_instances);
        if (_resources.IsAlive(_quad)) _resources.Destroy(_quad);
    }

    private void RecordShape(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, uint reference, ShapeDescriptor2D descriptor, RhiTextureFormat2D format, bool push, int targetWidth, int targetHeight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        descriptor.Validate();
        ValidateFormat(format);
        var slot = PrepareFrame(context, targetWidth, targetHeight);
        if (++_maskCursor > MasksPerFrame) throw new InvalidOperationException($"More than {MasksPerFrame} analytic stencil-mask writes were recorded in one frame.");
        var world = Matrix3x2.CreateTranslation(-descriptor.Pivot) * Matrix3x2.CreateScale(descriptor.Size) * Matrix3x2.CreateRotation(descriptor.Rotation) * Matrix3x2.CreateTranslation(descriptor.Position);
        var instance = new MaskInstance(world, descriptor.Size, (float)descriptor.Kind, descriptor.CornerRadius);
        var index = slot * MasksPerFrame + (_maskCursor - 1);
        _resources.WriteBuffer(_instances, index * MaskInstance.Size, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref instance, 1)));
        pass.SetPipeline(_shapePipelines[(int)format, push ? 0 : 1]);
        pass.SetVertexBuffer(0, _quad, 0, Marshal.SizeOf<UnitQuad>() * 4);
        pass.SetVertexBuffer(1, _instances, index * MaskInstance.Size, MaskInstance.Size);
        pass.SetBindGroup(GetGroup(slot));
        pass.SetStencilReference(reference);
        pass.Draw(4, 1);
    }

    private void RecordPolygon(RhiRenderPassEncoder2D pass, in RhiFrameContext2D context, uint reference, in VectorPathMesh2D mesh, Matrix3x2 transform, RhiTextureFormat2D format, bool push, int targetWidth, int targetHeight)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateFormat(format);
        if (mesh.Triangles is null || mesh.Triangles.Length == 0 || mesh.Triangles.Length % 3 != 0) throw new ArgumentException("Clip polygon requires a non-empty triangle-list mesh.", nameof(mesh));
        if (!IsFinite(transform)) throw new ArgumentOutOfRangeException(nameof(transform));
        if (mesh.Triangles.Length > PolygonVerticesPerFrame) throw new InvalidOperationException($"One clip polygon exceeds the {PolygonVerticesPerFrame:N0}-vertex per-frame mask budget.");
        var slot = PrepareFrame(context, targetWidth, targetHeight);
        if (_polygonCursor + mesh.Triangles.Length > PolygonVerticesPerFrame) throw new InvalidOperationException($"Polygon clip writes exceed the {PolygonVerticesPerFrame:N0}-vertex per-frame mask budget.");
        for (var index = 0; index < mesh.Triangles.Length; index++) _polygonScratch[index] = Vector2.Transform(mesh.Triangles[index], transform);
        var byteOffset = checked((slot * PolygonVerticesPerFrame + _polygonCursor) * Marshal.SizeOf<Vector2>());
        _resources.WriteBuffer(_polygonVertices, byteOffset, MemoryMarshal.AsBytes(_polygonScratch.AsSpan(0, mesh.Triangles.Length)));
        pass.SetPipeline(_polygonPipelines[(int)format, push ? 0 : 1]);
        pass.SetVertexBuffer(0, _polygonVertices, byteOffset, checked(mesh.Triangles.Length * Marshal.SizeOf<Vector2>()));
        pass.SetBindGroup(GetGroup(slot));
        pass.SetStencilReference(reference);
        pass.Draw(mesh.Triangles.Length, 1);
        _polygonCursor += mesh.Triangles.Length;
    }

    private int PrepareFrame(in RhiFrameContext2D context, int targetWidth, int targetHeight)
    {
        var width = targetWidth > 0 ? targetWidth : context.PixelWidth;
        var height = targetHeight > 0 ? targetHeight : context.PixelHeight;
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        var slot = (int)(context.FrameNumber % Frames);
        if (_frame == context.FrameNumber)
        {
            if (_preparedWidth != width || _preparedHeight != height)
                throw new InvalidOperationException("One ClipMaskRenderer2D instance cannot target different pixel sizes in the same frame. Use one instance per independently-sized render target.");
            return slot;
        }
        var camera = _scene.CapturePublishedCamera();
        PrepareFrameState(context.FrameNumber, width, height, in camera);
        return slot;
    }

    private void PrepareFrameState(long frameNumber, int width, int height, in Avalonia2D.Scene.Cameras.CameraSnapshot2D camera)
    {
        _frame = frameNumber; _maskCursor = 0; _polygonCursor = 0; _preparedWidth = width; _preparedHeight = height;
        var slot = (int)(frameNumber % Frames);
        var view = camera.CreateView(new Vector2(width, height), 1f);
        var pixelToClip = Matrix3x2.CreateScale(2f / width, -2f / height) * Matrix3x2.CreateTranslation(-1f, 1f);
        var matrix = view.WorldToPixels * pixelToClip;
        var uniform = new ClipUniform(new Vector4(matrix.M11, matrix.M21, matrix.M31, 0f), new Vector4(matrix.M12, matrix.M22, matrix.M32, 0f));
        _resources.WriteBuffer(_uniforms[slot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));
    }

    private RhiResourceHandle2D CreateShapePipeline(RhiTextureFormat2D format, bool push)
    {
        var stencil = CreateStencilState(push);
        return _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            _shapeVs, _shapeFs,
            [
                new RhiVertexBufferLayout2D(0, Marshal.SizeOf<UnitQuad>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]),
                new RhiVertexBufferLayout2D(1, MaskInstance.Size, RhiVertexStepMode2D.Instance,
                [
                    new RhiVertexAttribute2D("iX", 1, RhiVertexFormat2D.Float3, 0),
                    new RhiVertexAttribute2D("iY", 2, RhiVertexFormat2D.Float3, 12),
                    new RhiVertexAttribute2D("iSize", 3, RhiVertexFormat2D.Float2, 24),
                    new RhiVertexAttribute2D("iParams", 4, RhiVertexFormat2D.Float2, 32)
                ])
            ],
            [new RhiBindingLayoutEntry2D(0, "ClipFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)],
            topology: RhiPrimitiveTopology2D.TriangleStrip,
            blend: RhiBlendState2D.Disabled,
            depthStencil: stencil,
            colorWriteMask: RhiColorWriteMask2D.None,
            colorFormat: format,
            depthStencilFormat: RhiTextureFormat2D.Depth24Stencil8,
            label: push ? $"clip-push-{format}" : $"clip-pop-{format}"));
    }

    private RhiResourceHandle2D CreatePolygonPipeline(RhiTextureFormat2D format, bool push)
    {
        var stencil = CreateStencilState(push);
        return _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            _polygonVs, _polygonFs,
            [new RhiVertexBufferLayout2D(0, Marshal.SizeOf<Vector2>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aPosition", 0, RhiVertexFormat2D.Float2, 0)])],
            [new RhiBindingLayoutEntry2D(0, "ClipFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)],
            topology: RhiPrimitiveTopology2D.TriangleList,
            blend: RhiBlendState2D.Disabled,
            depthStencil: stencil,
            colorWriteMask: RhiColorWriteMask2D.None,
            colorFormat: format,
            depthStencilFormat: RhiTextureFormat2D.Depth24Stencil8,
            label: push ? $"clip-polygon-push-{format}" : $"clip-polygon-pop-{format}"));
    }

    private static RhiDepthStencilState2D CreateStencilState(bool push)
    {
        var operation = push ? RhiStencilOperation2D.IncrementClamp : RhiStencilOperation2D.DecrementClamp;
        var face = new RhiStencilFaceState2D(RhiCompareFunction2D.Equal, RhiStencilOperation2D.Keep, RhiStencilOperation2D.Keep, operation);
        return new RhiDepthStencilState2D(false, false, RhiCompareFunction2D.Always, true, face, face, 0xff, 0xff);
    }

    private RhiResourceHandle2D GetGroup(int slot)
    {
        if (_groups[slot].IsValid && _resources.IsAlive(_groups[slot])) return _groups[slot];
        return _groups[slot] = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(uniformBuffers: [new RhiUniformBufferBinding2D(0, _uniforms[slot], 0, Marshal.SizeOf<ClipUniform>())]));
    }

    private static void ValidateFormat(RhiTextureFormat2D format)
    {
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException("Clip masks require an RGBA8 color target plus Depth24Stencil8.");
    }

    private static bool IsFinite(Matrix3x2 matrix)
        => float.IsFinite(matrix.M11) && float.IsFinite(matrix.M12) && float.IsFinite(matrix.M21) && float.IsFinite(matrix.M22) && float.IsFinite(matrix.M31) && float.IsFinite(matrix.M32);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct UnitQuad(float x, float y) { public readonly float X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ClipUniform(Vector4 x, Vector4 y) { public Vector4 X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct MaskInstance
    {
        public const int Size = 40;
        public MaskInstance(Matrix3x2 matrix, Vector2 size, float kind, float radius)
        {
            X0 = matrix.M11; X1 = matrix.M21; X2 = matrix.M31;
            Y0 = matrix.M12; Y1 = matrix.M22; Y2 = matrix.M32;
            SX = size.X; SY = size.Y; Kind = kind; Radius = radius;
        }
        public readonly float X0, X1, X2, Y0, Y1, Y2, SX, SY, Kind, Radius;
    }

    private const string ShapeVertexShader = """
        #version 300 es
        precision highp float;
        layout(location=0) in vec2 aCorner;
        layout(location=1) in vec3 iX;
        layout(location=2) in vec3 iY;
        layout(location=3) in vec2 iSize;
        layout(location=4) in vec2 iParams;
        layout(std140) uniform ClipFrame { vec4 uX; vec4 uY; };
        out vec2 vLocal; out vec2 vSize; out vec2 vParams;
        void main(){vec3 c=vec3(aCorner,1);vec2 w=vec2(dot(c,iX),dot(c,iY));vec3 p=vec3(w,1);gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0,1);vLocal=(aCorner-.5)*iSize;vSize=iSize;vParams=iParams;}
        """;
    private const string ShapeFragmentShader = """
        #version 300 es
        precision highp float;
        in vec2 vLocal; in vec2 vSize; in vec2 vParams; out vec4 outColor;
        float box(vec2 p,vec2 b,float r){vec2 q=abs(p)-b+vec2(r);return min(max(q.x,q.y),0.0)+length(max(q,0.0))-r;}
        void main(){float k=vParams.x;float d;if(k<1.5)d=box(vLocal,vSize*.5,0.0);else if(k<2.5)d=box(vLocal,vSize*.5,min(vParams.y,.5*min(vSize.x,vSize.y)));else if(k<3.5)d=(length(vLocal/max(vSize*.5,vec2(.0001)))-1.0)*.5*min(vSize.x,vSize.y);else{vec2 b=vSize*.5;float r=.5*min(vSize.x,vSize.y);d=length(vec2(abs(vLocal.x)-max(b.x-r,0.0),vLocal.y))-r;}if(d>0.0)discard;outColor=vec4(0.0);}
        """;
    private const string PolygonVertexShader = """
        #version 300 es
        precision highp float;
        layout(location=0) in vec2 aPosition;
        layout(std140) uniform ClipFrame { vec4 uX; vec4 uY; };
        void main(){vec3 p=vec3(aPosition,1);gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0,1);}
        """;
    private const string PolygonFragmentShader = """
        #version 300 es
        precision highp float;
        out vec4 outColor;
        void main(){outColor=vec4(0.0);}
        """;
}
