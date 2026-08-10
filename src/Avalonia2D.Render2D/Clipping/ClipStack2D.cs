using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.Clipping;

/// <summary>Allocation-free logical clip stack for hardware scissor plus stencil nesting.</summary>
public sealed class ClipStack2D
{
    private readonly RhiScissorRect2D[] _scissors;
    private int _scissorDepth;
    public ClipStack2D(int maximumDepth=32){if(maximumDepth<1||maximumDepth>255)throw new ArgumentOutOfRangeException(nameof(maximumDepth));MaximumDepth=maximumDepth;_scissors=new RhiScissorRect2D[maximumDepth];}
    public int MaximumDepth{get;} public int StencilDepth{get;private set;} public int ScissorDepth=>_scissorDepth;
    public RhiScissorRect2D? CurrentScissor=>_scissorDepth==0?null:_scissors[_scissorDepth-1];
    public RhiScissorRect2D PushScissor(RhiScissorRect2D rect){rect.Validate();if(_scissorDepth>=MaximumDepth)throw new InvalidOperationException("Clip stack depth exceeded.");if(_scissorDepth>0)rect=Intersect(_scissors[_scissorDepth-1],rect);_scissors[_scissorDepth++]=rect;return rect;}
    public RhiScissorRect2D? PopScissor(){if(_scissorDepth==0)throw new InvalidOperationException("Scissor stack is empty.");_scissorDepth--;return CurrentScissor;}
    public int PushStencil(){if(StencilDepth>=MaximumDepth)throw new InvalidOperationException("Stencil clip depth exceeded.");return ++StencilDepth;}
    public int PopStencil(){if(StencilDepth==0)throw new InvalidOperationException("Stencil clip stack is empty.");return StencilDepth--;}
    public void Reset(){_scissorDepth=0;StencilDepth=0;}
    public void ApplyScissor(RhiRenderPassEncoder2D pass){if(CurrentScissor is{ }r)pass.SetScissorRect(r);else pass.DisableScissor();}
    public static RhiDepthStencilState2D CreateContentStencilState()=>new(false,false,RhiCompareFunction2D.Always,true,new RhiStencilFaceState2D(RhiCompareFunction2D.Equal,RhiStencilOperation2D.Keep,RhiStencilOperation2D.Keep,RhiStencilOperation2D.Keep),new RhiStencilFaceState2D(RhiCompareFunction2D.Equal,RhiStencilOperation2D.Keep,RhiStencilOperation2D.Keep,RhiStencilOperation2D.Keep),0xff,0);
    private static RhiScissorRect2D Intersect(in RhiScissorRect2D a,in RhiScissorRect2D b){var x=Math.Max(a.X,b.X);var y=Math.Max(a.Y,b.Y);var r=Math.Min(a.X+a.Width,b.X+b.Width);var bottom=Math.Min(a.Y+a.Height,b.Y+b.Height);return new RhiScissorRect2D(x,y,Math.Max(0,r-x),Math.Max(0,bottom-y));}
}
