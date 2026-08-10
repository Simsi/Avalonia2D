using System.Buffers.Binary;
using System.Text;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Assets;

public readonly record struct CompiledTextureSubresource2D(int Layer, int MipLevel, int Width, int Height, ReadOnlyMemory<byte> PremultipliedRgba8)
{
    public void Validate()
    {
        if (Layer < 0 || MipLevel < 0 || Width <= 0 || Height <= 0) throw new ArgumentOutOfRangeException(nameof(Layer));
        if (PremultipliedRgba8.Length != checked(Width * Height * 4)) throw new ArgumentException("Compiled texture subresource byte count is invalid.");
    }
}

public sealed class CompiledTextureAsset2D
{
    private readonly CompiledTextureSubresource2D[] _subresources;
    public CompiledTextureAsset2D(int width, int height, int arrayLayers, int mipLevels, bool srgb, int extrusionPixels, IEnumerable<CompiledTextureSubresource2D> subresources, AssetContentId2D contentId = default, string label = "compiled-texture")
    {
        if (width <= 0 || height <= 0 || arrayLayers <= 0 || mipLevels <= 0 || extrusionPixels < 0) throw new ArgumentOutOfRangeException(nameof(width));
        Width=width; Height=height; ArrayLayers=arrayLayers; MipLevels=mipLevels; Srgb=srgb; ExtrusionPixels=extrusionPixels; ContentId=contentId; Label=label ?? string.Empty;
        _subresources=(subresources ?? throw new ArgumentNullException(nameof(subresources))).ToArray();
        if (_subresources.Length != checked(arrayLayers*mipLevels)) throw new ArgumentException("Compiled texture must contain exactly one subresource per layer/mip pair.", nameof(subresources));
        var seen=new HashSet<(int,int)>();
        foreach(var r in _subresources){ r.Validate(); if(r.Layer>=arrayLayers||r.MipLevel>=mipLevels||!seen.Add((r.Layer,r.MipLevel))) throw new ArgumentException("Invalid or duplicate compiled texture subresource."); var ew=Math.Max(1,width>>r.MipLevel); var eh=Math.Max(1,height>>r.MipLevel); if(r.Width!=ew||r.Height!=eh) throw new ArgumentException("Compiled mip dimensions do not match the texture header."); }
        EstimatedBytes=_subresources.Sum(static r=>(long)r.PremultipliedRgba8.Length);
    }
    public int Width{get;} public int Height{get;} public int ArrayLayers{get;} public int MipLevels{get;} public bool Srgb{get;} public int ExtrusionPixels{get;} public AssetContentId2D ContentId{get;} public string Label{get;} public long EstimatedBytes{get;}
    public IReadOnlyList<CompiledTextureSubresource2D> Subresources=>_subresources;
    public SpriteTextureHandle2D Upload(SpriteTextureRegistry2D textures)
    {
        ArgumentNullException.ThrowIfNull(textures);
        var handle=textures.CreateEmptyRgba8Array(Width,Height,ArrayLayers,Srgb,MipLevels,false,Label);
        try { foreach(var r in _subresources) textures.UpdatePremultipliedRgba8ArrayMipRegion(handle,r.Layer,r.MipLevel,0,0,r.Width,r.Height,r.PremultipliedRgba8.Span); return handle; }
        catch { if(textures.IsAlive(handle)) textures.Destroy(handle); throw; }
    }
}

public readonly record struct CompiledAtlasRegion2D(string Key,int TexturePoolIndex,int TextureLayer,SpriteUvRect2D UvRect,int PixelX,int PixelY,int Width,int Height);
public readonly record struct CompiledAtlasRegionBinding2D(SpriteTextureHandle2D Texture,int TextureLayer,SpriteUvRect2D UvRect,int PixelWidth,int PixelHeight);

public sealed class CompiledTextureAtlasAsset2D
{
    private readonly CompiledTextureAsset2D[] _pools;
    private readonly Dictionary<string, CompiledAtlasRegion2D> _regions;

    public CompiledTextureAtlasAsset2D(
        IEnumerable<CompiledTextureAsset2D> pools,
        IEnumerable<CompiledAtlasRegion2D> regions,
        int paddingPixels = 0,
        int extrusionPixels = 0,
        string label = "compiled-atlas")
    {
        if (paddingPixels < 0) throw new ArgumentOutOfRangeException(nameof(paddingPixels));
        if (extrusionPixels < 0) throw new ArgumentOutOfRangeException(nameof(extrusionPixels));
        _pools = (pools ?? throw new ArgumentNullException(nameof(pools))).ToArray();
        if (_pools.Length == 0) throw new ArgumentException("Compiled atlas requires at least one texture-array pool.", nameof(pools));
        _regions = (regions ?? throw new ArgumentNullException(nameof(regions))).ToDictionary(static r => r.Key, StringComparer.Ordinal);
        PaddingPixels = paddingPixels;
        ExtrusionPixels = extrusionPixels;
        Label = label ?? string.Empty;
        EstimatedBytes = _pools.Sum(static p => p.EstimatedBytes);

        foreach (var region in _regions.Values)
        {
            if (string.IsNullOrWhiteSpace(region.Key)) throw new ArgumentException("Atlas region keys must be non-empty.", nameof(regions));
            if ((uint)region.TexturePoolIndex >= (uint)_pools.Length ||
                (uint)region.TextureLayer >= (uint)_pools[region.TexturePoolIndex].ArrayLayers)
                throw new ArgumentException("Atlas region references an invalid pool/layer.", nameof(regions));
            if (region.Width <= 0 || region.Height <= 0 || region.PixelX < 0 || region.PixelY < 0)
                throw new ArgumentException("Atlas region pixel bounds are invalid.", nameof(regions));
            var pool = _pools[region.TexturePoolIndex];
            if ((long)region.PixelX + region.Width > pool.Width || (long)region.PixelY + region.Height > pool.Height)
                throw new ArgumentException("Atlas region pixel bounds exceed the referenced texture-array pool.", nameof(regions));
            region.UvRect.Validate();
        }
    }

    public IReadOnlyList<CompiledTextureAsset2D> TexturePools => _pools;
    public IReadOnlyCollection<CompiledAtlasRegion2D> Regions => _regions.Values;
    public int PaddingPixels { get; }
    public int ExtrusionPixels { get; }
    public string Label { get; }
    public long EstimatedBytes { get; }
    public CompiledAtlasRegion2D GetRegion(string key) => _regions.TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);
}

public sealed class CompiledTextureAtlasGpu2D : IDisposable
{
    private readonly SpriteTextureRegistry2D _textures; private readonly CompiledTextureAtlasAsset2D _asset; private readonly SpriteTextureHandle2D[] _pools; private bool _disposed;
    public CompiledTextureAtlasGpu2D(SpriteTextureRegistry2D textures,CompiledTextureAtlasAsset2D asset){_textures=textures;_asset=asset;_pools=new SpriteTextureHandle2D[asset.TexturePools.Count];try{for(var i=0;i<_pools.Length;i++)_pools[i]=asset.TexturePools[i].Upload(textures);}catch{Dispose();throw;}}
    public CompiledAtlasRegionBinding2D GetRegion(string key){ObjectDisposedException.ThrowIf(_disposed,this);var r=_asset.GetRegion(key);return new(_pools[r.TexturePoolIndex],r.TextureLayer,r.UvRect,r.Width,r.Height);}
    public void Dispose(){if(_disposed)return;_disposed=true;foreach(var h in _pools)if(h.IsValid&&_textures.IsAlive(h))_textures.Destroy(h);}
}

public sealed class CompiledTextureAssetImporter2D : AssetImporter2D<CompiledTextureAsset2D>
{
    private static ReadOnlySpan<byte> Magic=>"A2DTEX3\0"u8; public const string ContentType="application/x-avalonia2d-texture3";
    public override bool CanImport(in AssetSource2D source)=>string.Equals(source.ContentType,ContentType,StringComparison.OrdinalIgnoreCase)||(source.Bytes.Length>=8&&source.Bytes.Span[..8].SequenceEqual(Magic));
    public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source,AssetImportContext2D context,CancellationToken cancellationToken=default){cancellationToken.ThrowIfCancellationRequested();var asset=Decode(source.Bytes.Span,context.ContentId,context.Key.Value);return ValueTask.FromResult(AssetImportResult2D.From(asset,asset.EstimatedBytes));}
    public static byte[] Encode(CompiledTextureAsset2D asset){ArgumentNullException.ThrowIfNull(asset);var count=asset.Subresources.Count;var dir=checked(40+count*20);var total=checked(dir+(int)asset.EstimatedBytes);var b=new byte[total];Magic.CopyTo(b);W(b,8,1);W(b,12,asset.Width);W(b,16,asset.Height);W(b,20,asset.ArrayLayers);W(b,24,asset.MipLevels);W(b,28,asset.Srgb?1:0);W(b,32,asset.ExtrusionPixels);W(b,36,count);var d=40;var payload=dir;foreach(var r in asset.Subresources){W(b,d,r.Layer);W(b,d+4,r.MipLevel);W(b,d+8,r.Width);W(b,d+12,r.Height);W(b,d+16,r.PremultipliedRgba8.Length);r.PremultipliedRgba8.Span.CopyTo(b.AsSpan(payload));payload+=r.PremultipliedRgba8.Length;d+=20;}return b;}
    public static CompiledTextureAsset2D Decode(ReadOnlySpan<byte> b,AssetContentId2D id=default,string label="compiled-texture"){if(b.Length<40||!b[..8].SequenceEqual(Magic)||R(b,8)!=1)throw new InvalidDataException("Invalid A2DTEX3 header.");var w=R(b,12);var h=R(b,16);var layers=R(b,20);var mips=R(b,24);var srgb=R(b,28)!=0;var ex=R(b,32);var count=R(b,36);if(count!=checked(layers*mips)||count<1)throw new InvalidDataException("Invalid A2DTEX3 subresource count.");var cursor=checked(40+count*20);if(cursor>b.Length)throw new InvalidDataException("Truncated A2DTEX3 directory.");var list=new CompiledTextureSubresource2D[count];for(var i=0;i<count;i++){var d=40+i*20;var layer=R(b,d);var mip=R(b,d+4);var rw=R(b,d+8);var rh=R(b,d+12);var bytes=R(b,d+16);if(bytes<0||cursor+bytes>b.Length)throw new InvalidDataException("Truncated A2DTEX3 payload.");list[i]=new(layer,mip,rw,rh,b.Slice(cursor,bytes).ToArray());cursor+=bytes;}if(cursor!=b.Length)throw new InvalidDataException("A2DTEX3 contains trailing bytes.");return new(w,h,layers,mips,srgb,ex,list,id,label);}
    private static void W(byte[] b,int o,int v)=>BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o,4),v); private static int R(ReadOnlySpan<byte>b,int o)=>BinaryPrimitives.ReadInt32LittleEndian(b.Slice(o,4));
}


/// <summary>Versioned offline atlas container. Texture-array pools are embedded as A2DTEX3 payloads; no runtime packing is required.</summary>
public sealed class CompiledTextureAtlasAssetImporter2D : AssetImporter2D<CompiledTextureAtlasAsset2D>
{
    private static ReadOnlySpan<byte> Magic => "A2DATL3\0"u8;
    public const string ContentType = "application/x-avalonia2d-atlas3";

    public override bool CanImport(in AssetSource2D source)
        => string.Equals(source.ContentType, ContentType, StringComparison.OrdinalIgnoreCase) ||
           (source.Bytes.Length >= 8 && source.Bytes.Span[..8].SequenceEqual(Magic));

    public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var asset = Decode(source.Bytes.Span, context.Key.Value);
        return ValueTask.FromResult(AssetImportResult2D.From(asset, asset.EstimatedBytes));
    }

    public static byte[] Encode(CompiledTextureAtlasAsset2D asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(Magic);
        writer.Write(1);
        writer.Write(asset.PaddingPixels);
        writer.Write(asset.ExtrusionPixels);
        writer.Write(asset.TexturePools.Count);
        writer.Write(asset.Regions.Count);
        WriteString(writer, asset.Label);

        foreach (var pool in asset.TexturePools)
        {
            var encoded = CompiledTextureAssetImporter2D.Encode(pool);
            writer.Write(encoded.Length);
            writer.Write(encoded);
        }

        foreach (var region in asset.Regions.OrderBy(static r => r.Key, StringComparer.Ordinal))
        {
            WriteString(writer, region.Key);
            writer.Write(region.TexturePoolIndex);
            writer.Write(region.TextureLayer);
            writer.Write(region.UvRect.U0);
            writer.Write(region.UvRect.V0);
            writer.Write(region.UvRect.U1);
            writer.Write(region.UvRect.V1);
            writer.Write(region.PixelX);
            writer.Write(region.PixelY);
            writer.Write(region.Width);
            writer.Write(region.Height);
        }
        writer.Flush();
        return stream.ToArray();
    }

    public static CompiledTextureAtlasAsset2D Decode(ReadOnlySpan<byte> bytes, string? labelOverride = null)
    {
        if (bytes.Length < 28 || !bytes[..8].SequenceEqual(Magic)) throw new InvalidDataException("Invalid A2DATL3 header.");
        using var stream = new MemoryStream(bytes.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);
        var magic = reader.ReadBytes(8);
        if (!magic.AsSpan().SequenceEqual(Magic) || reader.ReadInt32() != 1) throw new InvalidDataException("Unsupported A2DATL3 version.");
        var padding = reader.ReadInt32();
        var extrusion = reader.ReadInt32();
        var poolCount = reader.ReadInt32();
        var regionCount = reader.ReadInt32();
        if (padding < 0 || extrusion < 0 || poolCount < 1 || poolCount > 4096 || regionCount < 0 || regionCount > 4_000_000)
            throw new InvalidDataException("Invalid A2DATL3 counts.");
        var storedLabel = ReadString(reader, 16 * 1024);
        var pools = new CompiledTextureAsset2D[poolCount];
        for (var index = 0; index < poolCount; index++)
        {
            var length = reader.ReadInt32();
            if (length < 40 || length > stream.Length - stream.Position) throw new InvalidDataException("Truncated A2DATL3 texture pool.");
            pools[index] = CompiledTextureAssetImporter2D.Decode(reader.ReadBytes(length), default, $"{storedLabel}-pool-{index}");
        }

        var regions = new CompiledAtlasRegion2D[regionCount];
        for (var index = 0; index < regionCount; index++)
        {
            var key = ReadString(reader, 64 * 1024);
            var pool = reader.ReadInt32();
            var layer = reader.ReadInt32();
            var uv = new SpriteUvRect2D(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            regions[index] = new CompiledAtlasRegion2D(key, pool, layer, uv, reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("A2DATL3 contains trailing bytes.");
        return new CompiledTextureAtlasAsset2D(pools, regions, padding, extrusion, labelOverride ?? storedLabel);
    }

    private static void WriteString(BinaryWriter writer, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        writer.Write(byteCount);
        if (byteCount == 0) return;
        var rented = System.Buffers.ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(value, rented);
            writer.Write(rented, 0, written);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(rented); }
    }

    private static string ReadString(BinaryReader reader, int maximumBytes)
    {
        var byteCount = reader.ReadInt32();
        if (byteCount < 0 || byteCount > maximumBytes || byteCount > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new InvalidDataException("Invalid A2DATL3 string length.");
        return byteCount == 0 ? string.Empty : Encoding.UTF8.GetString(reader.ReadBytes(byteCount));
    }
}
