namespace Avalonia2D.Render2D.Text;

/// <summary>Bounded retained shaping cache. Keys contain only shaping semantics; colors, effects, transform and ordering never invalidate shaping.</summary>
public sealed class TextShapingCache2D
{
    private readonly int _capacity;
    private readonly Dictionary<int,List<Entry>> _entries = new();
    private readonly Queue<(int Hash,Entry Entry)> _fifo = new();
    private int _count;
    public TextShapingCache2D(int capacity=2048){if(capacity<16)throw new ArgumentOutOfRangeException(nameof(capacity));_capacity=capacity;}
    public long Hits{get;private set;} public long Misses{get;private set;}
    public TextShapingResult2D GetOrCreate(TextBlockDescriptor2D descriptor,IReadOnlyList<FontAsset2D>? fallbackFonts,ITextShaper2D shaper)
    {
        var hash=TextCacheKey2D.ShapeHash(descriptor,fallbackFonts,shaper);
        if(_entries.TryGetValue(hash,out var bucket)) foreach(var e in bucket) if(e.Matches(descriptor,fallbackFonts,shaper)){Hits++;return e.Result;}
        Misses++; TextShapingContract2D.RequireForDescriptor(shaper, descriptor); var result=shaper.Shape(descriptor,fallbackFonts,descriptor.ShapingOptions);
        var created=new Entry(descriptor,fallbackFonts,shaper,TextShapingContract2D.GetRevision(shaper),result); if(!_entries.TryGetValue(hash,out bucket))_entries.Add(hash,bucket=new List<Entry>(1));bucket.Add(created);_fifo.Enqueue((hash,created));_count++;Trim();return result;
    }
    public void Clear(){_entries.Clear();_fifo.Clear();_count=0;}
    private void Trim(){while(_count>_capacity&&_fifo.TryDequeue(out var old)){if(_entries.TryGetValue(old.Hash,out var list)&&list.Remove(old.Entry)){_count--;if(list.Count==0)_entries.Remove(old.Hash);}}}
    private sealed class Entry
    {
        private readonly TextBlockDescriptor2D _descriptor; private readonly FontAsset2D[] _fallbacks; private readonly ITextShaper2D _shaper; private readonly long _revision;
        public Entry(TextBlockDescriptor2D descriptor,IReadOnlyList<FontAsset2D>? fallbacks,ITextShaper2D shaper,long revision,TextShapingResult2D result){_descriptor=descriptor;_fallbacks=fallbacks?.ToArray()??Array.Empty<FontAsset2D>();_shaper=shaper;_revision=revision;Result=result;}
        public TextShapingResult2D Result{get;}
        public bool Matches(TextBlockDescriptor2D d,IReadOnlyList<FontAsset2D>? fallbacks,ITextShaper2D shaper)=>ReferenceEquals(_shaper,shaper)&&_revision==TextShapingContract2D.GetRevision(shaper)&&TextCacheKey2D.ShapeEquals(_descriptor,d)&&TextCacheKey2D.FallbackEquals(_fallbacks,fallbacks);
    }
}

/// <summary>Bounded local-layout cache. Position/style/order are deliberately excluded; cached placements are local to the block.</summary>
public sealed class TextLayoutCache2D
{
    private readonly int _capacity; private readonly TextShapingCache2D _shaping; private readonly Dictionary<int,List<Entry>> _entries=new(); private readonly Queue<(int Hash,Entry Entry)> _fifo=new(); private int _count;
    public TextLayoutCache2D(TextShapingCache2D shaping,int capacity=1024){_shaping=shaping??throw new ArgumentNullException(nameof(shaping));if(capacity<16)throw new ArgumentOutOfRangeException(nameof(capacity));_capacity=capacity;}
    public long Hits{get;private set;} public long Misses{get;private set;}
    public TextLayoutResult2D GetOrCreate(TextBlockDescriptor2D descriptor,IReadOnlyList<FontAsset2D>? fallbackFonts,ITextShaper2D shaper)
    {
        var hash=TextCacheKey2D.LayoutHash(descriptor,fallbackFonts,shaper);if(_entries.TryGetValue(hash,out var bucket))foreach(var e in bucket)if(e.Matches(descriptor,fallbackFonts,shaper)){Hits++;return e.Result;}
        Misses++;var shaped=_shaping.GetOrCreate(descriptor,fallbackFonts,shaper);var result=TextLayoutEngine2D.LayoutShapedLocal(descriptor,shaped);var created=new Entry(descriptor,fallbackFonts,shaper,TextShapingContract2D.GetRevision(shaper),result);if(!_entries.TryGetValue(hash,out bucket))_entries.Add(hash,bucket=new List<Entry>(1));bucket.Add(created);_fifo.Enqueue((hash,created));_count++;Trim();return result;
    }
    public void Clear(){_entries.Clear();_fifo.Clear();_count=0;}
    private void Trim(){while(_count>_capacity&&_fifo.TryDequeue(out var old)){if(_entries.TryGetValue(old.Hash,out var list)&&list.Remove(old.Entry)){_count--;if(list.Count==0)_entries.Remove(old.Hash);}}}
    private sealed class Entry
    { private readonly TextBlockDescriptor2D _d; private readonly FontAsset2D[] _f; private readonly ITextShaper2D _s; private readonly long _r; public Entry(TextBlockDescriptor2D d,IReadOnlyList<FontAsset2D>?f,ITextShaper2D s,long r,TextLayoutResult2D result){_d=d;_f=f?.ToArray()??Array.Empty<FontAsset2D>();_s=s;_r=r;Result=result;} public TextLayoutResult2D Result{get;} public bool Matches(TextBlockDescriptor2D d,IReadOnlyList<FontAsset2D>?f,ITextShaper2D s)=>ReferenceEquals(_s,s)&&_r==TextShapingContract2D.GetRevision(s)&&TextCacheKey2D.LayoutEquals(_d,d)&&TextCacheKey2D.FallbackEquals(_f,f); }
}

internal static class TextCacheKey2D
{
    public static int ShapeHash(TextBlockDescriptor2D d,IReadOnlyList<FontAsset2D>? f,ITextShaper2D s){var h=new HashCode();h.Add(d.FontSize);h.Add(d.Direction);h.Add(d.ShapingOptions);h.Add(d.RequiredShapingCapabilities);h.Add(d.Language,StringComparer.Ordinal);foreach(var x in d.Spans){h.Add(x.Text,StringComparer.Ordinal);h.Add(x.Font.FontId);h.Add(x.SizeScale);}AddFallback(ref h,f);h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(s));h.Add(TextShapingContract2D.GetRevision(s));return h.ToHashCode();}
    public static int LayoutHash(TextBlockDescriptor2D d,IReadOnlyList<FontAsset2D>? f,ITextShaper2D s){var h=new HashCode();h.Add(ShapeHash(d,f,s));h.Add(d.MaximumWidth);h.Add(d.LineHeightScale);h.Add(d.Alignment);h.Add(d.WrapMode);return h.ToHashCode();}
    public static bool ShapeEquals(TextBlockDescriptor2D a,TextBlockDescriptor2D b){if(a.FontSize!=b.FontSize||a.Direction!=b.Direction||a.ShapingOptions!=b.ShapingOptions||a.RequiredShapingCapabilities!=b.RequiredShapingCapabilities||!string.Equals(a.Language,b.Language,StringComparison.Ordinal)||a.Spans.Count!=b.Spans.Count)return false;for(var i=0;i<a.Spans.Count;i++){var x=a.Spans[i];var y=b.Spans[i];if(!string.Equals(x.Text,y.Text,StringComparison.Ordinal)||!ReferenceEquals(x.Font,y.Font)||x.SizeScale!=y.SizeScale)return false;}return true;}
    public static bool LayoutEquals(TextBlockDescriptor2D a,TextBlockDescriptor2D b)=>ShapeEquals(a,b)&&a.MaximumWidth==b.MaximumWidth&&a.LineHeightScale==b.LineHeightScale&&a.Alignment==b.Alignment&&a.WrapMode==b.WrapMode;
    public static bool FallbackEquals(IReadOnlyList<FontAsset2D> a,IReadOnlyList<FontAsset2D>?b){var n=b?.Count??0;if(a.Count!=n)return false;for(var i=0;i<n;i++)if(!ReferenceEquals(a[i],b![i]))return false;return true;}
    private static void AddFallback(ref HashCode h,IReadOnlyList<FontAsset2D>?f){if(f is null){h.Add(0);return;}h.Add(f.Count);foreach(var x in f)h.Add(x.FontId);}
}
