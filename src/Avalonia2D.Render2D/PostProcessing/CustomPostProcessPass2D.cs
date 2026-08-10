using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.PostProcessing;

/// <summary>
/// Parameters supplied to a custom GPU post-process shader. The engine deliberately exposes a small,
/// stable uniform block so custom passes do not need backend-specific OpenGL/WebGL2 code.
/// </summary>
public readonly record struct CustomPostProcessParameters2D(Vector4 P0, Vector4 P1, Vector4 P2, Vector4 P3)
{
    public static CustomPostProcessParameters2D Empty => default;
}

/// <summary>
/// Reusable fullscreen custom GPU pass. <c>processBody</c> becomes the body of
/// <c>Avalonia2DProcess</c> and must return premultiplied RGBA. The shader receives source/secondary
/// samples, UV and four caller-defined vec4 parameters. There is intentionally no CPU raster fallback.
/// </summary>
public sealed class CustomPostProcessPass2D : IDisposable
{
    private const int FramesInFlight = 3;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D _quad;
    private readonly RhiResourceHandle2D _sampler;
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D _fragmentShader;
    private readonly RhiResourceHandle2D[] _uniforms = new RhiResourceHandle2D[FramesInFlight];
    private readonly RhiResourceHandle2D[] _pipelines = new RhiResourceHandle2D[3];
    private readonly Dictionary<BindKey, RhiResourceHandle2D> _groups = new();
    private RenderGraph2D? _graph;
    private bool _disposed;

    public CustomPostProcessPass2D(RhiResourceRegistry2D resources, string processBody, string label = "custom-postfx")
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (string.IsNullOrWhiteSpace(processBody)) throw new ArgumentException("Custom post-process body is required.", nameof(processBody));
        if (string.IsNullOrWhiteSpace(label)) throw new ArgumentException("A label is required.", nameof(label));

        Span<QuadVertex> quad = stackalloc QuadVertex[4]
        {
            new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f)
        };
        _quad = _resources.CreateBuffer(
            new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<QuadVertex>(), RhiBufferUsage2D.Vertex, $"{label}-quad"),
            MemoryMarshal.AsBytes(quad));
        _sampler = _resources.CreateSampler(RhiSamplerDescriptor2D.LinearClamp with { Label = $"{label}-linear" });
        for (var index = 0; index < FramesInFlight; index++)
        {
            _uniforms[index] = _resources.CreateBuffer(new RhiBufferDescriptor2D(
                Marshal.SizeOf<Uniforms>(),
                RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
                $"{label}-uniform-{index}"));
        }

        _vertexShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VertexShader, $"{label}-vs"));
        _fragmentShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, BuildFragmentShader(processBody), $"{label}-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _pipelines[(int)format] = _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                _vertexShader,
                _fragmentShader,
                [new RhiVertexBufferLayout2D(0, Marshal.SizeOf<QuadVertex>(), RhiVertexStepMode2D.Vertex,
                    [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)])],
                [
                    new RhiBindingLayoutEntry2D(0, "uSource", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
                    new RhiBindingLayoutEntry2D(1, "uSecondary", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
                    new RhiBindingLayoutEntry2D(2, "CustomPostProcessFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Fragment)
                ],
                topology: RhiPrimitiveTopology2D.TriangleStrip,
                blend: RhiBlendState2D.Disabled,
                colorFormat: format,
                label: $"{label}-{format}"));
        }
    }

    public void AttachToGraph(RenderGraph2D graph)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(graph);
        if (ReferenceEquals(_graph, graph)) return;
        if (_graph is not null) _graph.ResourcesReleasing -= OnGraphResourcesReleasing;
        ClearGroups();
        _graph = graph;
        _graph.ResourcesReleasing += OnGraphResourcesReleasing;
    }

    public void Record(
        RhiRenderPassEncoder2D pass,
        in RhiFrameContext2D frame,
        RhiResourceHandle2D source,
        RhiResourceHandle2D secondary,
        RhiTextureFormat2D outputFormat,
        in CustomPostProcessParameters2D parameters)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateTexture(source);
        if (!secondary.IsValid) secondary = source;
        ValidateTexture(secondary);
        if (outputFormat is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException("Custom post-process output must use a portable RGBA8 format.");

        var slot = (int)(frame.FrameNumber % FramesInFlight);
        var uniforms = new Uniforms(parameters.P0, parameters.P1, parameters.P2, parameters.P3);
        _resources.WriteBuffer(_uniforms[slot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniforms, 1)));
        pass.SetPipeline(_pipelines[(int)outputFormat]);
        pass.SetVertexBuffer(0, _quad, 0, 4 * Marshal.SizeOf<QuadVertex>());
        pass.SetBindGroup(GetGroup(source, secondary, slot));
        pass.Draw(4, 1);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_graph is not null) _graph.ResourcesReleasing -= OnGraphResourcesReleasing;
        ClearGroups();
        foreach (var pipeline in _pipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_fragmentShader)) _resources.Destroy(_fragmentShader);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
        foreach (var uniform in _uniforms) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        if (_resources.IsAlive(_sampler)) _resources.Destroy(_sampler);
        if (_resources.IsAlive(_quad)) _resources.Destroy(_quad);
    }

    private RhiResourceHandle2D GetGroup(RhiResourceHandle2D source, RhiResourceHandle2D secondary, int slot)
    {
        var key = new BindKey(source, secondary, slot);
        if (_groups.TryGetValue(key, out var handle) && _resources.IsAlive(handle)) return handle;
        handle = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, source, _sampler), new RhiTextureBinding2D(1, secondary, _sampler)],
            [new RhiUniformBufferBinding2D(2, _uniforms[slot], 0, Marshal.SizeOf<Uniforms>())],
            "custom-postfx-bind"));
        _groups[key] = handle;
        return handle;
    }

    private void ValidateTexture(RhiResourceHandle2D texture)
    {
        if (!texture.IsValid || texture.Kind != RhiResourceKind2D.Texture || !_resources.IsAlive(texture))
            throw new InvalidOperationException($"Custom post-process texture is stale: {texture}.");
        var descriptor = _resources.GetDescriptor<RhiTextureDescriptor2D>(texture);
        if ((descriptor.Usage & RhiTextureUsage2D.Sampled) == 0)
            throw new InvalidOperationException("Custom post-process texture is not sampleable.");
    }

    private void ClearGroups()
    {
        foreach (var handle in _groups.Values) if (_resources.IsAlive(handle)) _resources.Destroy(handle);
        _groups.Clear();
    }

    private void OnGraphResourcesReleasing(object? sender, EventArgs args) => ClearGroups();

    private static string BuildFragmentShader(string body) => $$"""
        #version 300 es
        precision highp float;
        uniform sampler2D uSource;
        uniform sampler2D uSecondary;
        layout(std140) uniform CustomPostProcessFrame { vec4 uP0; vec4 uP1; vec4 uP2; vec4 uP3; };
        in vec2 vUv;
        out vec4 outColor;
        vec4 Avalonia2DProcess(vec2 uv, vec4 source, vec4 secondary, vec4 p0, vec4 p1, vec4 p2, vec4 p3)
        {
        {{body}}
        }
        void main()
        {
            vec4 source = texture(uSource, vUv);
            vec4 secondary = texture(uSecondary, vUv);
            outColor = Avalonia2DProcess(vUv, source, secondary, uP0, uP1, uP2, uP3);
        }
        """;

    private readonly record struct BindKey(RhiResourceHandle2D Source, RhiResourceHandle2D Secondary, int Slot);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct QuadVertex(float x, float y)
    {
        public readonly float X = x;
        public readonly float Y = y;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Uniforms(Vector4 p0, Vector4 p1, Vector4 p2, Vector4 p3)
    {
        public Vector4 P0 = p0;
        public Vector4 P1 = p1;
        public Vector4 P2 = p2;
        public Vector4 P3 = p3;
    }

    private const string VertexShader = @"#version 300 es
precision highp float;
layout(location=0) in vec2 aCorner;
out vec2 vUv;
void main(){vUv=aCorner;gl_Position=vec4(aCorner*2.0-1.0,0.0,1.0);}";
}
