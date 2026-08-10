using System.Buffers.Binary;
using System.IO.Compression;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Assets;

/// <summary>Portable texture importer with explicit PNG, QOI and Avalonia2D RGBA8 decoders. Decode is CPU-side asset preprocessing; rendering remains GPU-only.</summary>
public sealed class TextureAssetImporter2D : AssetImporter2D<DecodedTextureAsset2D>
{
    private static readonly byte[] RawMagic = "A2DRGBA8"u8.ToArray();
    private static readonly byte[] PngMagic = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly byte[] QoiEndMarker = [0, 0, 0, 0, 0, 0, 0, 1];
    private static readonly uint[] PngCrcTable = BuildPngCrcTable();

    public override bool CanImport(in AssetSource2D source)
        => IsPng(source.Bytes.Span) || IsQoi(source.Bytes.Span) || IsRaw(source.Bytes.Span) || source.ContentType is "image/png" or "image/qoi" or "image/x-avalonia2d-rgba8";

    public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DecodedTextureAsset2D decoded;
        var span = source.Bytes.Span;
        if (IsPng(span)) decoded = DecodePng(span, context.ContentId, context.Key.Value);
        else if (IsQoi(span)) decoded = DecodeQoi(span, context.ContentId, context.Key.Value);
        else if (IsRaw(span)) decoded = DecodeRaw(span, context.ContentId, context.Key.Value);
        else throw new InvalidDataException($"Texture '{context.Key}' is not a supported PNG, QOI or Avalonia2D RGBA8 image.");
        return ValueTask.FromResult(AssetImportResult2D.From(decoded, decoded.Pixels.LongLength));
    }

    public static byte[] EncodeRawRgba8(int width, int height, ReadOnlySpan<byte> pixels, SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!Enum.IsDefined(alphaMode)) throw new ArgumentOutOfRangeException(nameof(alphaMode));
        var expected = checked(width * height * 4);
        if (pixels.Length != expected) throw new ArgumentException($"Expected exactly {expected} RGBA bytes.", nameof(pixels));
        var output = new byte[checked(20 + expected)];
        RawMagic.CopyTo(output, 0);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8, 4), width);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12, 4), height);
        output[16] = (byte)alphaMode;
        output[17] = 4;
        pixels.CopyTo(output.AsSpan(20));
        return output;
    }

    private static bool IsPng(ReadOnlySpan<byte> data) => data.Length >= 8 && data[..8].SequenceEqual(PngMagic);
    private static bool IsQoi(ReadOnlySpan<byte> data) => data.Length >= 14 && data[0] == (byte)'q' && data[1] == (byte)'o' && data[2] == (byte)'i' && data[3] == (byte)'f';
    private static bool IsRaw(ReadOnlySpan<byte> data) => data.Length >= 20 && data[..8].SequenceEqual(RawMagic);

    private static DecodedTextureAsset2D DecodeRaw(ReadOnlySpan<byte> data, AssetContentId2D contentId, string label)
    {
        var width = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(8, 4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(12, 4));
        var alphaMode = (SpriteAlphaMode2D)data[16];
        if (width <= 0 || height <= 0 || !Enum.IsDefined(alphaMode) || data[17] != 4)
            throw new InvalidDataException("Invalid Avalonia2D RGBA8 header.");
        var byteCount = checked(width * height * 4);
        if (data.Length != 20 + byteCount) throw new InvalidDataException("Avalonia2D RGBA8 payload size does not match its header.");
        return new DecodedTextureAsset2D(width, height, data.Slice(20, byteCount).ToArray(), alphaMode, contentId, label);
    }

    private static DecodedTextureAsset2D DecodePng(ReadOnlySpan<byte> data, AssetContentId2D contentId, string label)
    {
        if (!IsPng(data)) throw new InvalidDataException("Invalid PNG signature.");
        var cursor = 8;
        var width = 0; var height = 0; byte bitDepth = 0; byte colorType = 0; byte interlace = 0;
        byte[]? palette = null; byte[]? transparency = null;
        using var compressed = new MemoryStream();
        var sawHeader = false; var sawEnd = false;
        while (cursor + 12 <= data.Length)
        {
            var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor, 4))); cursor += 4;
            if (length < 0 || cursor + 4L + length + 4L > data.Length) throw new InvalidDataException("PNG chunk length exceeds the source buffer.");
            var type = data.Slice(cursor, 4); cursor += 4;
            var payload = data.Slice(cursor, length); cursor += length;
            var expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(cursor, 4)); cursor += 4;
            if (ComputePngCrc(type, payload) != expectedCrc) throw new InvalidDataException("PNG chunk CRC mismatch.");
            if (type.SequenceEqual("IHDR"u8))
            {
                if (sawHeader || length != 13) throw new InvalidDataException("PNG contains an invalid IHDR chunk.");
                width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload[..4]));
                height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(payload.Slice(4, 4)));
                bitDepth = payload[8]; colorType = payload[9];
                if (payload[10] != 0 || payload[11] != 0) throw new NotSupportedException("PNG compression/filter method is not supported.");
                interlace = payload[12]; sawHeader = true;
            }
            else if (type.SequenceEqual("PLTE"u8)) palette = payload.ToArray();
            else if (type.SequenceEqual("tRNS"u8)) transparency = payload.ToArray();
            else if (type.SequenceEqual("IDAT"u8))
            {
                if (!sawHeader) throw new InvalidDataException("PNG IDAT appeared before IHDR.");
                compressed.Write(payload);
            }
            else if (type.SequenceEqual("IEND"u8)) { sawEnd = true; break; }
        }
        if (!sawHeader || !sawEnd || width <= 0 || height <= 0 || width > 32768 || height > 32768) throw new InvalidDataException("PNG is missing required chunks or has invalid dimensions.");
        if (bitDepth != 8) throw new NotSupportedException($"PNG bit depth {bitDepth} is not supported; use 8-bit PNG/QOI/RGBA8 assets.");
        if (interlace != 0) throw new NotSupportedException("Adam7-interlaced PNG is not supported; export a non-interlaced PNG.");
        var channels = colorType switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => throw new NotSupportedException($"PNG color type {colorType} is not supported.") };
        if (colorType == 3 && (palette is null || palette.Length == 0 || palette.Length % 3 != 0)) throw new InvalidDataException("Indexed PNG requires a valid PLTE chunk.");
        var rowBytes = checked(width * channels);
        var inflated = new byte[checked(height * (rowBytes + 1))];
        compressed.Position = 0;
        using (var zlib = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true))
        {
            var offset = 0;
            while (offset < inflated.Length)
            {
                var read = zlib.Read(inflated, offset, inflated.Length - offset);
                if (read == 0) break;
                offset += read;
            }
            if (offset != inflated.Length || zlib.ReadByte() != -1) throw new InvalidDataException("PNG decompressed byte count does not match IHDR dimensions.");
        }
        var scanlines = new byte[checked(height * rowBytes)];
        for (var y = 0; y < height; y++)
        {
            var sourceOffset = y * (rowBytes + 1);
            var filter = inflated[sourceOffset];
            var row = scanlines.AsSpan(y * rowBytes, rowBytes);
            inflated.AsSpan(sourceOffset + 1, rowBytes).CopyTo(row);
            var previous = y == 0 ? ReadOnlySpan<byte>.Empty : scanlines.AsSpan((y - 1) * rowBytes, rowBytes);
            UnfilterPngRow(row, previous, channels, filter);
        }
        var rgba = new byte[checked(width * height * 4)];
        for (var pixel = 0; pixel < checked(width * height); pixel++)
        {
            var si = pixel * channels; var di = pixel * 4;
            switch (colorType)
            {
                case 0:
                {
                    var gray = scanlines[si];
                    rgba[di] = rgba[di + 1] = rgba[di + 2] = gray;
                    rgba[di + 3] = transparency is { Length: >= 2 } && BinaryPrimitives.ReadUInt16BigEndian(transparency) == gray ? (byte)0 : (byte)255;
                    break;
                }
                case 2:
                {
                    var red = scanlines[si]; var green = scanlines[si + 1]; var blue = scanlines[si + 2];
                    rgba[di] = red; rgba[di + 1] = green; rgba[di + 2] = blue;
                    var transparent = transparency is { Length: >= 6 }
                        && BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(0, 2)) == red
                        && BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(2, 2)) == green
                        && BinaryPrimitives.ReadUInt16BigEndian(transparency.AsSpan(4, 2)) == blue;
                    rgba[di + 3] = transparent ? (byte)0 : (byte)255;
                    break;
                }
                case 3:
                {
                    var paletteIndex = scanlines[si]; var pi = paletteIndex * 3;
                    if (palette is null || pi + 2 >= palette.Length) throw new InvalidDataException("PNG palette index is out of range.");
                    rgba[di] = palette[pi]; rgba[di + 1] = palette[pi + 1]; rgba[di + 2] = palette[pi + 2];
                    rgba[di + 3] = transparency is not null && paletteIndex < transparency.Length ? transparency[paletteIndex] : (byte)255;
                    break;
                }
                case 4:
                    rgba[di] = rgba[di + 1] = rgba[di + 2] = scanlines[si]; rgba[di + 3] = scanlines[si + 1]; break;
                case 6:
                    rgba[di] = scanlines[si]; rgba[di + 1] = scanlines[si + 1]; rgba[di + 2] = scanlines[si + 2]; rgba[di + 3] = scanlines[si + 3]; break;
            }
        }
        return new DecodedTextureAsset2D(width, height, rgba, SpriteAlphaMode2D.Straight, contentId, label);
    }

    private static uint ComputePngCrc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> payload)
    {
        var crc = uint.MaxValue;
        for (var i = 0; i < type.Length; i++) crc = PngCrcTable[(byte)(crc ^ type[i])] ^ (crc >> 8);
        for (var i = 0; i < payload.Length; i++) crc = PngCrcTable[(byte)(crc ^ payload[i])] ^ (crc >> 8);
        return crc ^ uint.MaxValue;
    }

    private static uint[] BuildPngCrcTable()
    {
        var table = new uint[256];
        for (var n = 0; n < table.Length; n++)
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    private static void UnfilterPngRow(Span<byte> row, ReadOnlySpan<byte> previous, int bytesPerPixel, byte filter)
    {
        for (var i = 0; i < row.Length; i++)
        {
            var left = i >= bytesPerPixel ? row[i - bytesPerPixel] : 0;
            var up = previous.IsEmpty ? 0 : previous[i];
            var upperLeft = previous.IsEmpty || i < bytesPerPixel ? 0 : previous[i - bytesPerPixel];
            row[i] = filter switch
            {
                0 => row[i],
                1 => unchecked((byte)(row[i] + left)),
                2 => unchecked((byte)(row[i] + up)),
                3 => unchecked((byte)(row[i] + ((left + up) >> 1))),
                4 => unchecked((byte)(row[i] + Paeth(left, up, upperLeft))),
                _ => throw new InvalidDataException($"PNG filter type {filter} is invalid.")
            };
        }
    }

    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c; var pa = Math.Abs(p - a); var pb = Math.Abs(p - b); var pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    private static DecodedTextureAsset2D DecodeQoi(ReadOnlySpan<byte> data, AssetContentId2D contentId, string label)
    {
        var width = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4, 4)));
        var height = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4)));
        var channels = data[12];
        var colorSpace = data[13];
        if (width <= 0 || height <= 0 || width > 32768 || height > 32768 || channels is not (3 or 4) || colorSpace > 1)
            throw new InvalidDataException("Invalid QOI dimensions/channels.");
        if (!data[^8..].SequenceEqual(QoiEndMarker)) throw new InvalidDataException("QOI end marker is missing or invalid.");
        var pixelCount = checked(width * height);
        var output = new byte[checked(pixelCount * 4)];
        Span<uint> index = stackalloc uint[64];
        byte r = 0, g = 0, b = 0, a = 255;
        var run = 0;
        var cursor = 14;
        for (var px = 0; px < pixelCount; px++)
        {
            if (run > 0) run--;
            else
            {
                if (cursor >= data.Length - 8) throw new InvalidDataException("Truncated QOI stream.");
                var op = data[cursor++];
                if (op == 0xfe)
                {
                    if (cursor + 3 > data.Length) throw new InvalidDataException("Truncated QOI RGB opcode.");
                    r = data[cursor++]; g = data[cursor++]; b = data[cursor++];
                }
                else if (op == 0xff)
                {
                    if (cursor + 4 > data.Length) throw new InvalidDataException("Truncated QOI RGBA opcode.");
                    r = data[cursor++]; g = data[cursor++]; b = data[cursor++]; a = data[cursor++];
                }
                else switch (op & 0xc0)
                {
                    case 0x00:
                        Unpack(index[op & 0x3f], out r, out g, out b, out a);
                        break;
                    case 0x40:
                        r = unchecked((byte)(r + ((op >> 4 & 0x03) - 2)));
                        g = unchecked((byte)(g + ((op >> 2 & 0x03) - 2)));
                        b = unchecked((byte)(b + ((op & 0x03) - 2)));
                        break;
                    case 0x80:
                        if (cursor >= data.Length) throw new InvalidDataException("Truncated QOI LUMA opcode.");
                        var dg = (op & 0x3f) - 32;
                        var d = data[cursor++];
                        r = unchecked((byte)(r + dg + ((d >> 4) - 8)));
                        g = unchecked((byte)(g + dg));
                        b = unchecked((byte)(b + dg + ((d & 0x0f) - 8)));
                        break;
                    case 0xc0:
                        run = op & 0x3f;
                        break;
                }
                index[Hash(r, g, b, a)] = Pack(r, g, b, a);
            }
            var o = px * 4;
            output[o] = r; output[o + 1] = g; output[o + 2] = b; output[o + 3] = a;
        }
        return new DecodedTextureAsset2D(width, height, output, SpriteAlphaMode2D.Straight, contentId, label);
    }

    private static int Hash(byte r, byte g, byte b, byte a) => (r * 3 + g * 5 + b * 7 + a * 11) & 63;
    private static uint Pack(byte r, byte g, byte b, byte a) => r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24);
    private static void Unpack(uint value, out byte r, out byte g, out byte b, out byte a)
    {
        r = (byte)value; g = (byte)(value >> 8); b = (byte)(value >> 16); a = (byte)(value >> 24);
    }
}
