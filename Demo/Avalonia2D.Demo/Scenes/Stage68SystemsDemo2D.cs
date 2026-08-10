using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Clipping;
using Avalonia2D.Render2D.Lighting;
using Avalonia2D.Render2D.Particles;
using Avalonia2D.Render2D.PostProcessing;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Scene;

namespace Avalonia2D.Demo.Scenes;

public sealed class Stage68SystemsDemo2D : IDisposable
{
    private readonly Scene2D _scene;
    private readonly TextScene2D _textScene = new();
    private readonly TextScene2D _particleTextScene = new();
    private readonly ShapeScene2D _shapeScene = new();
    private readonly VectorScene2D _vectorScene = new();
    private readonly TextRenderer2D _textRenderer;
    private readonly TextRenderer2D _particleTextRenderer;
    private readonly ShapeRenderer2D _shapeRenderer;
    private readonly VectorMeshRenderer2D _vectorRenderer;
    private readonly ClipShowcaseSource2D _clipSource;
    private readonly CompositeFrameSource2D _textVectorComposite;
    private readonly CompositeFrameSource2D _particleComposite;
    private readonly LightingShowcaseSource2D _lightingSource;
    private readonly AnimationPlayer2D _emitterAnimation;
    private bool _disposed;

    public Stage68SystemsDemo2D(Scene2D scene, RhiResourceRegistry2D resources, SpriteTextureRegistry2D textures)
    {
        _scene = scene;
        var font = Stage68DemoFontFactory2D.Create();
        _textRenderer = new TextRenderer2D(scene, _textScene, resources, textures) { LoadOperation = RhiLoadOperation2D.Load };
        _particleTextRenderer = new TextRenderer2D(scene, _particleTextScene, resources, textures) { LoadOperation = RhiLoadOperation2D.Load };
        _shapeRenderer = new ShapeRenderer2D(scene, _shapeScene, resources) { LoadOperation = RhiLoadOperation2D.Load };
        _vectorRenderer = new VectorMeshRenderer2D(scene, _vectorScene, resources) { LoadOperation = RhiLoadOperation2D.Load };
        _clipSource = new ClipShowcaseSource2D(scene, resources);
        Particles = new GpuParticleSystem2D(scene, resources, 80_000)
        {
            LoadOperation = RhiLoadOperation2D.Clear,
            Emitter = new GpuParticleEmitter2D
            {
                Position = new Vector2(-300f, 60f),
                Acceleration = new Vector2(0f, 85f),
                MinimumLifetime = .9f,
                MaximumLifetime = 2.6f,
                MinimumSpeed = 45f,
                MaximumSpeed = 210f,
                MinimumSize = 2f,
                MaximumSize = 11f,
                SpawnDirectionRadians = -MathF.PI * .5f,
                SpawnSpreadRadians = MathF.PI * 1.45f,
                StartColor = new ColorRgba2D(.18f, .72f, 1f, 1f),
                EndColor = new ColorRgba2D(1f, .12f, .35f, 0f)
            }
        };
        _lightingSource = new LightingShowcaseSource2D(scene, resources);

        BuildTextVectorScene(font);
        BuildParticleText(font);
        _textVectorComposite = new CompositeFrameSource2D(_clipSource, _shapeRenderer, _vectorRenderer, _textRenderer);
        _particleComposite = new CompositeFrameSource2D(Particles, _particleTextRenderer);

        var clip = new AnimationClip2D("particle-emitter-sweep", 5f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(new Vector2(-360f, 80f)), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(2.5f, AnimationValue2D.Vector2(new Vector2(360f, -40f)), AnimationInterpolation2D.SmoothStep),
                new AnimationKeyframe2D(5f, AnimationValue2D.Vector2(new Vector2(-360f, 80f)), AnimationInterpolation2D.SmoothStep)
            ])
        ], loop: true);
        _emitterAnimation = new AnimationPlayer2D(new EmitterAnimationTarget2D(Particles));
        _emitterAnimation.Play(clip);
    }

    public GpuParticleSystem2D Particles { get; }
    public IRhiFrameSource2D TextVectorFrameSource => _textVectorComposite;
    public IRhiFrameSource2D ParticleFrameSource => _particleComposite;
    public IRhiFrameSource2D LightingFrameSource => _lightingSource;
    public TextRendererStatistics2D TextStatistics => _textRenderer.Statistics;
    public ShapeRendererStatistics2D ShapeStatistics => _shapeRenderer.Statistics;
    public GpuParticleStatistics2D ParticleStatistics => Particles.Statistics;
    public int LightCount => _lightingSource.LightCount;

    public void Update(double deltaSeconds, Stage6DemoMode2D mode)
    {
        if (mode == Stage6DemoMode2D.AnimationGpuParticles)
        {
            _emitterAnimation.Update((float)deltaSeconds);
            Particles.AdvanceSimulation(deltaSeconds);
        }
    }

    public void ResetCamera() => _scene.Camera.ResetView(Vector2.Zero, 1f, 0f);

    public IRhiFrameSource2D ResolveFrameSource(Stage6DemoMode2D mode) => mode switch
    {
        Stage6DemoMode2D.GpuTextVectorClipping => TextVectorFrameSource,
        Stage6DemoMode2D.AnimationGpuParticles => ParticleFrameSource,
        Stage6DemoMode2D.LightingAndPostFx => LightingFrameSource,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _textVectorComposite.Dispose();
        _particleComposite.Dispose();
        _lightingSource.Dispose();
        _clipSource.Dispose();
        _vectorRenderer.Dispose();
        _shapeRenderer.Dispose();
        _textRenderer.Dispose();
        _particleTextRenderer.Dispose();
        Particles.Dispose();
    }

    private void BuildTextVectorScene(FontAsset2D font)
    {
        _textScene.Create(new TextBlockDescriptor2D
        {
            Spans =
            [
                new TextSpan2D("GPU TEXT SDF/MSDF", font, new ColorRgba2D(.25f, .92f, 1f, 1f), 1.2f),
                new TextSpan2D("  VECTOR CLIP MASK", font, new ColorRgba2D(1f, .38f, .7f, 1f), .9f)
            ],
            Position = new Vector2(-545f, -300f), FontSize = 42f, MaximumWidth = 1090f, WrapMode = TextWrapMode2D.Word
        });
        _textScene.Create(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("SHAPING - GPU GRADIENTS - STENCIL CLIP", font, new ColorRgba2D(.78f, .86f, .96f, 1f), .7f)],
            Position = new Vector2(-500f, 280f), FontSize = 28f, MaximumWidth = 1000f
        });
        _textScene.PublishChanges();

        _shapeScene.Create(new ShapeDescriptor2D { Kind = ShapeKind2D.RoundedRectangle, Position = new Vector2(-365f, 20f), Size = new Vector2(220f, 150f), CornerRadius = 28f, StrokeWidth = 7f, Fill = new ColorRgba2D(.08f, .46f, .75f, .72f), Stroke = new ColorRgba2D(.2f, .95f, 1f, 1f) });
        _shapeScene.Create(new ShapeDescriptor2D { Kind = ShapeKind2D.Ellipse, Position = new Vector2(-75f, 30f), Size = new Vector2(180f, 180f), StrokeWidth = 6f, Fill = new ColorRgba2D(.9f, .15f, .48f, .68f), Stroke = new ColorRgba2D(1f, .66f, .86f, 1f) });
        _shapeScene.Create(new ShapeDescriptor2D { Kind = ShapeKind2D.Capsule, Position = new Vector2(245f, 30f), Size = new Vector2(280f, 90f), StrokeWidth = 5f, Fill = new ColorRgba2D(.18f, .82f, .43f, .66f), Stroke = new ColorRgba2D(.62f, 1f, .72f, 1f) });
        _shapeScene.PublishChanges();

        var star = new VectorPath2D().MoveTo(new Vector2(0,-95)).LineTo(new Vector2(23,-30)).LineTo(new Vector2(91,-29)).LineTo(new Vector2(36,12)).LineTo(new Vector2(57,79)).LineTo(new Vector2(0,40)).LineTo(new Vector2(-57,79)).LineTo(new Vector2(-36,12)).LineTo(new Vector2(-91,-29)).LineTo(new Vector2(-23,-30)).Close();
        _vectorScene.Create(new VectorMeshDescriptor2D
        {
            Mesh = VectorPathTessellator2D.Fill(star, VectorFillRule2D.NonZero, .2f, antialiasFringe: 1.2f),
            Transform = Matrix3x2.CreateRotation(.18f) * Matrix3x2.CreateTranslation(500f, 45f),
            Paint = VectorPaint2D.Radial(Vector2.Zero, 105f, new ColorRgba2D(1f, .96f, .25f, .98f), new ColorRgba2D(1f, .1f, .5f, .82f))
        });
        var ribbon = new VectorPath2D().MoveTo(new Vector2(-135f, 155f)).CubicTo(new Vector2(-45f, 95f), new Vector2(45f, 215f), new Vector2(135f, 150f), .2f);
        _vectorScene.Create(new VectorMeshDescriptor2D
        {
            Mesh = VectorPathTessellator2D.Stroke(ribbon, new VectorStrokeStyle2D { Width = 10f, Join = VectorLineJoin2D.Round, Cap = VectorLineCap2D.Round, Dashes = [24f, 12f], DashOffset = 5f, CurveTolerance = .2f, AntialiasFringe = 1.25f }),
            Transform = Matrix3x2.CreateTranslation(365f, 45f),
            Paint = VectorPaint2D.Linear(new Vector2(-140f, 150f), new Vector2(140f, 150f), new ColorRgba2D(.25f, .92f, 1f, 1f), new ColorRgba2D(1f, .28f, .75f, 1f))
        });
        _vectorScene.PublishChanges();
    }

    private void BuildParticleText(FontAsset2D font)
    {
        _particleTextScene.Create(new TextBlockDescriptor2D { Spans = [new TextSpan2D("GPU PARTICLES - TRANSFORM FEEDBACK", font, new ColorRgba2D(.7f, .9f, 1f, 1f), .8f)], Position = new Vector2(-530f, -300f), FontSize = 34f });
        _particleTextScene.Create(new TextBlockDescriptor2D { Spans = [new TextSpan2D("80000 STATE PARTICLES - NO CPU SIM FALLBACK", font, new ColorRgba2D(1f, .58f, .74f, 1f), .62f)], Position = new Vector2(-505f, 285f), FontSize = 27f });
        _particleTextScene.PublishChanges();
    }

    private sealed class EmitterAnimationTarget2D(GpuParticleSystem2D particles) : IAnimationTarget2D
    {
        public void Apply(AnimationProperty2D property, in AnimationValue2D value)
        {
            if (property != AnimationProperty2D.Position) throw new NotSupportedException();
            particles.SetEmitterPosition(value.AsVector2());
        }
    }

    private sealed class ClipShowcaseSource2D : IRhiFrameSource2D, IDisposable
    {
        private readonly Scene2D _scene; private readonly RhiResourceRegistry2D _r; private readonly ClipMaskRenderer2D _masks; private readonly PostProcessPass2D _copy;
        private readonly RhiResourceHandle2D _quad,_vs,_fs,_contentPipeline; private readonly VectorPathMesh2D _polygonMask; private RenderGraph2D _graph; private bool _disposed;
        public ClipShowcaseSource2D(Scene2D scene,RhiResourceRegistry2D resources)
        {
            _scene=scene;_r=resources;_masks=new ClipMaskRenderer2D(scene,resources);_copy=new PostProcessPass2D(resources);var q=new Q[]{new(0,0),new(1,0),new(0,1),new(1,1)};_quad=_r.CreateBuffer(new RhiBufferDescriptor2D(q.Length*Marshal.SizeOf<Q>(),RhiBufferUsage2D.Vertex,"clip-demo-quad"),MemoryMarshal.AsBytes(q.AsSpan()));_vs=_r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex,@"#version 300 es
precision highp float;layout(location=0)in vec2 aCorner;out vec2 vUv;void main(){vUv=aCorner;gl_Position=vec4(aCorner*2.0-1.0,0,1);}","clip-demo-vs"));_fs=_r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment,@"#version 300 es
precision highp float;in vec2 vUv;out vec4 outColor;void main(){vec3 c=mix(vec3(.04,.18,.36),vec3(.9,.08,.44),vUv.x);c+=.18*sin(vec3(5.0,7.0,9.0)*vUv.y);outColor=vec4(c,1.0);}","clip-demo-fs"));var contentStencil=ClipStack2D.CreateContentStencilState();_contentPipeline=_r.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(_vs,_fs,[new RhiVertexBufferLayout2D(0,Marshal.SizeOf<Q>(),RhiVertexStepMode2D.Vertex,[new RhiVertexAttribute2D("aCorner",0,RhiVertexFormat2D.Float2,0)])],topology:RhiPrimitiveTopology2D.TriangleStrip,blend:RhiBlendState2D.Disabled,depthStencil:contentStencil,colorFormat:RhiTextureFormat2D.Rgba8Unorm,depthStencilFormat:RhiTextureFormat2D.Depth24Stencil8,label:"clip-demo-content"));_polygonMask=VectorPathTessellator2D.Fill(new VectorPath2D().MoveTo(new Vector2(0,-145)).LineTo(new Vector2(42,-48)).LineTo(new Vector2(145,-42)).LineTo(new Vector2(62,24)).LineTo(new Vector2(92,128)).LineTo(new Vector2(0,68)).LineTo(new Vector2(-92,128)).LineTo(new Vector2(-62,24)).LineTo(new Vector2(-145,-42)).LineTo(new Vector2(-42,-48)).Close());
            var b=new RenderGraphBuilder2D();var msaaColor=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,usage:RhiTextureUsage2D.RenderTarget,label:"clip-msaa-color",sampleCount:4));var color=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"clip-color"));var depth=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Depth24Stencil8,usage:RhiTextureUsage2D.RenderTarget,label:"clip-depth",sampleCount:4));
            b.AddPass("nested-stencil-clip",p=>{p.SetColorTarget(msaaColor,RhiLoadOperation2D.Clear,RhiStoreOperation2D.Store,new ColorRgba2D(.015f,.02f,.035f,1));p.SetDepthStencilTarget(depth,RhiLoadOperation2D.Clear,RhiStoreOperation2D.Store,1f,0);},ctx=>{using var pass=ctx.BeginRenderPass();pass.SetViewport(new RhiViewport2D(0,0,ctx.Frame.PixelWidth,ctx.Frame.PixelHeight));var outer=new ShapeDescriptor2D{Kind=ShapeKind2D.RoundedRectangle,Position=Vector2.Zero,Size=new Vector2(930,470),CornerRadius=72};_masks.RecordPush(pass,ctx.Frame,0,outer,RhiTextureFormat2D.Rgba8Unorm);pass.SetPipeline(_contentPipeline);pass.SetVertexBuffer(0,_quad,0,Marshal.SizeOf<Q>()*4);pass.SetStencilReference(1);pass.Draw(4,1);var polygonTransform=Matrix3x2.CreateRotation(.12f)*Matrix3x2.CreateTranslation(-110f,10f);_masks.RecordPushPolygon(pass,ctx.Frame,1,_polygonMask,polygonTransform,RhiTextureFormat2D.Rgba8Unorm);pass.SetPipeline(_contentPipeline);pass.SetVertexBuffer(0,_quad,0,Marshal.SizeOf<Q>()*4);pass.SetStencilReference(2);pass.Draw(4,1);var inner=new ShapeDescriptor2D{Kind=ShapeKind2D.Ellipse,Position=new Vector2(100,15),Size=new Vector2(420,300)};_masks.RecordPush(pass,ctx.Frame,2,inner,RhiTextureFormat2D.Rgba8Unorm);pass.SetPipeline(_contentPipeline);pass.SetVertexBuffer(0,_quad,0,Marshal.SizeOf<Q>()*4);pass.SetStencilReference(3);pass.Draw(4,1);_masks.RecordPop(pass,ctx.Frame,3,inner,RhiTextureFormat2D.Rgba8Unorm);_masks.RecordPopPolygon(pass,ctx.Frame,2,_polygonMask,polygonTransform,RhiTextureFormat2D.Rgba8Unorm);_masks.RecordPop(pass,ctx.Frame,1,outer,RhiTextureFormat2D.Rgba8Unorm);});
            b.AddResolvePass("clip-msaa-resolve",msaaColor,color);
            b.AddPass("clip-present",p=>{p.Read(color);p.SetPresentationTarget(RhiLoadOperation2D.Clear,RhiStoreOperation2D.Store);},ctx=>{using var pass=ctx.BeginRenderPass();pass.SetViewport(new RhiViewport2D(0,0,ctx.Frame.PixelWidth,ctx.Frame.PixelHeight));_copy.Record(pass,ctx.Frame,ctx.GetTexture(color),default,ctx.Frame.PixelWidth,ctx.Frame.PixelHeight,RhiTextureFormat2D.Rgba8Unorm,PostProcessEffect2D.CopyColorGrade,new PostProcessSettings2D());});_graph=b.Compile(resources);_copy.AttachToGraph(_graph);_graph.Invalidated+=OnInvalidated;
        }
        public event EventHandler? Invalidated;public void RecordFrame(RhiCommandEncoder2D encoder,in RhiFrameContext2D context)=>_graph.RecordFrame(encoder,context);public void Dispose(){if(_disposed)return;_disposed=true;_graph.Invalidated-=OnInvalidated;_graph.Dispose();_copy.Dispose();_masks.Dispose();if(_r.IsAlive(_contentPipeline))_r.Destroy(_contentPipeline);if(_r.IsAlive(_fs))_r.Destroy(_fs);if(_r.IsAlive(_vs))_r.Destroy(_vs);if(_r.IsAlive(_quad))_r.Destroy(_quad);Invalidated=null;}private void OnInvalidated(object? s,EventArgs e)=>Invalidated?.Invoke(this,EventArgs.Empty);[StructLayout(LayoutKind.Sequential,Pack=4)]private readonly struct Q(float x,float y){public readonly float X=x,Y=y;}
    }

    private sealed class LightingShowcaseSource2D : IRhiFrameSource2D, IDisposable
    {
        private readonly Scene2D _scene;private readonly RhiResourceRegistry2D _r;private readonly LightStore2D _lights=new();private readonly LightingCompositor2D _lighting;private readonly PostProcessPass2D _post;private readonly CustomPostProcessPass2D _custom;private readonly GBufferPattern2D _gbuffer;private readonly RenderGraph2D _graph;private bool _disposed;
        public LightingShowcaseSource2D(Scene2D scene,RhiResourceRegistry2D resources)
        {
            _scene=scene;_r=resources;_lights.AmbientColor=new ColorRgba2D(.12f,.15f,.23f,1);_lights.AmbientIntensity=.42f;_lights.Create(new PointLight2D{Position=new Vector2(-250,-80),Radius=520,Color=new ColorRgba2D(.1f,.55f,1f,1),Intensity=2.8f});_lights.Create(new PointLight2D{Position=new Vector2(280,90),Radius=470,Color=new ColorRgba2D(1f,.18f,.52f,1),Intensity=2.5f});_lights.Create(new PointLight2D{Position=new Vector2(30,-210),Radius=350,Color=new ColorRgba2D(1f,.72f,.18f,1),Intensity=1.8f});_lights.PublishChanges();_lighting=new LightingCompositor2D(resources,_lights);_post=new PostProcessPass2D(resources);_custom=new CustomPostProcessPass2D(resources,"""float d=distance(uv,vec2(.5));float vignette=1.0-smoothstep(.32,.76,d)*p0.x;return vec4(source.rgb*vignette,source.a);""","lighting-vignette");_gbuffer=new GBufferPattern2D(resources);
            var b=new RenderGraphBuilder2D();var albedo=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"light-albedo"));var normal=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"light-normal"));var occ=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.R8Unorm,label:"light-occlusion"));var emissive=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"light-emissive"));var shadow=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.R8Unorm,label:"light-shadow-mask"));var lit=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"light-result"));var graded=b.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(format:RhiTextureFormat2D.Rgba8Unorm,label:"light-graded"));
            b.AddPass("gbuffer-albedo",p=>p.SetColorTarget(albedo),ctx=>_gbuffer.Record(ctx,GBufferKind.Albedo,albedo));b.AddPass("gbuffer-normal",p=>p.SetColorTarget(normal),ctx=>_gbuffer.Record(ctx,GBufferKind.Normal,normal));b.AddPass("gbuffer-occlusion",p=>p.SetColorTarget(occ),ctx=>_gbuffer.Record(ctx,GBufferKind.Occlusion,occ));b.AddPass("gbuffer-emissive",p=>p.SetColorTarget(emissive),ctx=>_gbuffer.Record(ctx,GBufferKind.Emissive,emissive));b.AddPass("gbuffer-shadow-mask",p=>p.SetColorTarget(shadow),ctx=>_gbuffer.Record(ctx,GBufferKind.ShadowMask,shadow));
            b.AddPass("lighting-composite",p=>{p.Read(albedo);p.Read(normal);p.Read(occ);p.Read(emissive);p.Read(shadow);p.SetColorTarget(lit);},ctx=>{var size=ctx.GetTextureSize(lit);var camera=_scene.CapturePublishedCamera().CreateView(new Vector2(size.Width,size.Height),1f);using var pass=ctx.BeginRenderPass();pass.SetViewport(new RhiViewport2D(0,0,size.Width,size.Height));var inputs=new LightingSurfaceInputs2D(ctx.GetTexture(albedo),ctx.GetTexture(normal),ctx.GetTexture(occ),ctx.GetTexture(emissive),ctx.GetTexture(shadow));_lighting.Record(pass,ctx.Frame,camera,size.Width,size.Height,inputs,RhiTextureFormat2D.Rgba8Unorm);});
            b.AddBloomColorGrade(lit,_post,new PostProcessSettings2D{Exposure=1.08f,Saturation=1.18f,Contrast=1.08f,BloomThreshold=.64f,BloomIntensity=.85f,BlurRadiusPixels=2.2f},outputToPresentation:false,output:graded);b.AddPass("custom-vignette",p=>{p.Read(graded);p.SetPresentationTarget();},ctx=>{using var pass=ctx.BeginRenderPass();pass.SetViewport(new RhiViewport2D(0,0,ctx.Frame.PixelWidth,ctx.Frame.PixelHeight));var parameters=new CustomPostProcessParameters2D(new Vector4(.72f,0,0,0),default,default,default);_custom.Record(pass,ctx.Frame,ctx.GetTexture(graded),default,RhiTextureFormat2D.Rgba8Unorm,parameters);});_graph=b.Compile(resources);_lighting.AttachToGraph(_graph);_post.AttachToGraph(_graph);_custom.AttachToGraph(_graph);_graph.Invalidated+=OnInvalidated;
        }
        public int LightCount=>_lights.Snapshot().Length;public event EventHandler? Invalidated;public void RecordFrame(RhiCommandEncoder2D encoder,in RhiFrameContext2D context)=>_graph.RecordFrame(encoder,context);public void Dispose(){if(_disposed)return;_disposed=true;_graph.Invalidated-=OnInvalidated;_graph.Dispose();_custom.Dispose();_post.Dispose();_lighting.Dispose();_gbuffer.Dispose();Invalidated=null;}private void OnInvalidated(object? s,EventArgs e)=>Invalidated?.Invoke(this,EventArgs.Empty);
    }

    private enum GBufferKind{Albedo,Normal,Occlusion,Emissive,ShadowMask}
    private sealed class GBufferPattern2D : IDisposable
    {
        private readonly RhiResourceRegistry2D _r;private readonly RhiResourceHandle2D _quad,_vs;private readonly RhiResourceHandle2D[] _fs=new RhiResourceHandle2D[5],_p=new RhiResourceHandle2D[5];private bool _disposed;
        public GBufferPattern2D(RhiResourceRegistry2D r){_r=r;var q=new Q[]{new(0,0),new(1,0),new(0,1),new(1,1)};_quad=r.CreateBuffer(new RhiBufferDescriptor2D(q.Length*Marshal.SizeOf<Q>(),RhiBufferUsage2D.Vertex,"gbuffer-quad"),MemoryMarshal.AsBytes(q.AsSpan()));_vs=r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex,@"#version 300 es
precision highp float;layout(location=0)in vec2 a;out vec2 uv;void main(){uv=a;gl_Position=vec4(a*2.0-1.0,0,1);}","gbuffer-vs"));var sources=new[]{@"#version 300 es
precision highp float;in vec2 uv;out vec4 o;void main(){vec2 p=uv*2.0-1.0;float grid=.5+.5*sin(uv.x*45.0)*sin(uv.y*32.0);vec3 base=mix(vec3(.045,.08,.14),vec3(.18,.42,.62),grid*.35);float a=1.0;float c1=smoothstep(.42,.38,length(p-vec2(-.33,.08)));float c2=smoothstep(.31,.27,length(p-vec2(.35,-.18)));base+=vec3(.24,.08,.16)*c1+vec3(.05,.22,.16)*c2;o=vec4(base,a);}",@"#version 300 es
precision highp float;in vec2 uv;out vec4 o;void main(){vec2 p=uv*2.0-1.0;float h=.18*sin(p.x*7.0)*cos(p.y*6.0);vec3 n=normalize(vec3(-1.25*cos(p.x*7.0)*cos(p.y*6.0),1.08*sin(p.x*7.0)*sin(p.y*6.0),1.0));o=vec4(n*.5+.5,1.0);}",@"#version 300 es
precision highp float;in vec2 uv;out vec4 o;void main(){vec2 p=uv*2.0-1.0;float wall=step(.12,abs(p.x+.08));float hole=smoothstep(.28,.34,length(p-vec2(.28,.05)));float v=max(.22,wall*.9);v=max(v,hole);o=vec4(v,0,0,1);}",@"#version 300 es
precision highp float;in vec2 uv;out vec4 o;void main(){vec2 p=uv*2.0-1.0;float ring=1.0-smoothstep(.018,.055,abs(length(p-vec2(.18,-.08))-.28));float bars=max(0.0,sin((uv.x+uv.y)*42.0))*.12;o=vec4(vec3(1.0,.18,.055)*ring*1.8+vec3(.04,.16,.5)*bars,1.0);}",@"#version 300 es
precision highp float;in vec2 uv;out vec4 o;void main(){vec2 p=uv*2.0-1.0;float blocker=smoothstep(.11,.16,abs(p.x+.06));float penumbra=smoothstep(.22,.52,length(p-vec2(.18,.02)));float visibility=clamp(.18+.82*max(blocker,penumbra),0.0,1.0);o=vec4(visibility,0,0,1);}"};for(var i=0;i<5;i++){_fs[i]=r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment,sources[i],$"gbuffer-fs-{i}"));var format=(i==2||i==4)?RhiTextureFormat2D.R8Unorm:RhiTextureFormat2D.Rgba8Unorm;_p[i]=r.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(_vs,_fs[i],[new RhiVertexBufferLayout2D(0,Marshal.SizeOf<Q>(),RhiVertexStepMode2D.Vertex,[new RhiVertexAttribute2D("a",0,RhiVertexFormat2D.Float2,0)])],topology:RhiPrimitiveTopology2D.TriangleStrip,colorFormat:format,label:$"gbuffer-{i}"));}}
        public void Record(RenderGraphPassContext2D ctx,GBufferKind kind,RenderGraphTexture2D target){var size=ctx.GetTextureSize(target);using var pass=ctx.BeginRenderPass();pass.SetViewport(new RhiViewport2D(0,0,size.Width,size.Height));pass.SetPipeline(_p[(int)kind]);pass.SetVertexBuffer(0,_quad,0,Marshal.SizeOf<Q>()*4);pass.Draw(4,1);}public void Dispose(){if(_disposed)return;_disposed=true;foreach(var p in _p)if(_r.IsAlive(p))_r.Destroy(p);foreach(var f in _fs)if(_r.IsAlive(f))_r.Destroy(f);if(_r.IsAlive(_vs))_r.Destroy(_vs);if(_r.IsAlive(_quad))_r.Destroy(_quad);}[StructLayout(LayoutKind.Sequential,Pack=4)]private readonly struct Q(float x,float y){public readonly float X=x,Y=y;}
    }
}
