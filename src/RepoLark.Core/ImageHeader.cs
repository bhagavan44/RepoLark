using System.Buffers.Binary;
using System.Text;

namespace RepoLark.Core;

// What the first bytes of an image say, read without decoding it. The name of the file plays no part.
// Zero for a dimension means that the header has none that can be right.
public sealed record ImageHeader(string Format, long Width, long Height)
{
    // Whether RepoLark draws the format. Others are only named.
    public bool Drawn { get; init; } = true;

    public const long PixelLimit = 40_000_000;
    // No side can be longer, whatever the other one is.
    public const int SideLimit = 32_767;

    public bool HasSize => Width > 0 && Height > 0;
    public bool IsTooLarge => Width > SideLimit || Height > SideLimit || Width * Height > PixelLimit;

    // Null when it is not an image that RepoLark knows.
    public static ImageHeader? Read(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith(Png)) return OfPng(data);
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return OfJpeg(data);
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8))
            return data.Length < 10 ? new("GIF", 0, 0)
                : new("GIF", BinaryPrimitives.ReadUInt16LittleEndian(data[6..]), BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
        if (data.StartsWith("RIFF"u8) && data.Length >= 12 && data[8..].StartsWith("WEBP"u8)) return OfWebP(data);
        if (IsBitmap(data)) return OfBitmap(data[14..], "BMP");
        if (data.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0]) && OfIcon(data) is { } icon) return icon;
        return Other(data) is { } name ? new(name, 0, 0) { Drawn = false } : null;
    }

    private static ReadOnlySpan<byte> Png => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];

    private static ImageHeader OfPng(ReadOnlySpan<byte> data) => data.Length < 24 || !data[12..].StartsWith("IHDR"u8) ? new("PNG", 0, 0)
        : new("PNG", BinaryPrimitives.ReadUInt32BigEndian(data[16..]), BinaryPrimitives.ReadUInt32BigEndian(data[20..]));

    private static ImageHeader OfJpeg(ReadOnlySpan<byte> data)
    {
        for (var at = 2; at + 9 <= data.Length;)
        {
            if (data[at] != 0xFF) break;
            var marker = data[at + 1];
            if (marker == 0xFF) { at++; continue; } // Padding before a marker.
            // The start of a frame, and not one of the tables that share its range.
            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                return new("JPEG", BinaryPrimitives.ReadUInt16BigEndian(data[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]));
            if (marker is 0xD9 or 0xDA) break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 2)..]);
            if (length < 2) break;
            at += 2 + length;
        }
        return new("JPEG", 0, 0);
    }

    private static ImageHeader OfWebP(ReadOnlySpan<byte> data)
    {
        if (data.Length < 30) return new("WebP", 0, 0);
        if (data[12..].StartsWith("VP8X"u8))
            return new("WebP", 1 + (data[24] | data[25] << 8 | data[26] << 16), 1 + (data[27] | data[28] << 8 | data[29] << 16));
        if (data[12..].StartsWith("VP8L"u8) && data[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return new("WebP", 1 + (bits & 0x3FFF), 1 + (bits >> 14 & 0x3FFF));
        }
        return data[12..].StartsWith("VP8 "u8) && data[23..].StartsWith((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])
            ? new("WebP", BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFF)
            : new("WebP", 0, 0);
    }

    // Two letters are not much of a signature, so the length of the header that follows has to be one that exists.
    private static bool IsBitmap(ReadOnlySpan<byte> data) => data.Length >= 26 && data.StartsWith("BM"u8)
        && BinaryPrimitives.ReadUInt32LittleEndian(data[14..]) is 12 or 40 or 52 or 56 or 64 or 108 or 124;

    // A negative height means that the rows run from the top.
    private static ImageHeader OfBitmap(ReadOnlySpan<byte> info, string format) =>
        info.Length < 12 ? new(format, 0, 0)
        : BinaryPrimitives.ReadUInt32LittleEndian(info) == 12
            ? new(format, BinaryPrimitives.ReadUInt16LittleEndian(info[4..]), BinaryPrimitives.ReadUInt16LittleEndian(info[6..]))
            : new(format, BinaryPrimitives.ReadInt32LittleEndian(info[4..]), Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(info[8..])));

    // An icon holds several images. The largest counts, by what each says itself, as the list in front can be wrong.
    private static ImageHeader? OfIcon(ReadOnlySpan<byte> data)
    {
        if (data.Length < 6) return null;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (count is 0 or > 256 || data.Length < 6 + 16 * count) return null;
        var largest = new ImageHeader("ICO", 0, 0);
        for (var i = 0; i < count; i++)
        {
            var entry = data[(6 + 16 * i)..];
            var (length, start) = (BinaryPrimitives.ReadUInt32LittleEndian(entry[8..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[12..]));
            if (start >= data.Length || length > data.Length - start) return new("ICO", 0, 0);
            var image = data.Slice((int)start, (int)length);
            // In an icon, a bitmap's height counts its mask as well.
            var size = image.StartsWith(Png) ? OfPng(image) : OfBitmap(image, "ICO");
            if (!image.StartsWith(Png)) size = size with { Height = size.Height / 2 };
            if (size.IsTooLarge) return new("ICO", size.Width, size.Height);
            if (size.Width * size.Height > largest.Width * largest.Height) largest = new("ICO", size.Width, size.Height);
        }
        return largest;
    }

    private static string? Other(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[(byte)'I', (byte)'I', 42, 0]) || data.StartsWith((ReadOnlySpan<byte>)[(byte)'M', (byte)'M', 0, 42])) return "TIFF";
        if (data.StartsWith("8BPS"u8)) return "Photoshop";
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0x0A]) || data.StartsWith((ReadOnlySpan<byte>)[0, 0, 0, 12, (byte)'J', (byte)'X', (byte)'L', (byte)' '])) return "JPEG XL";
        if (data.Length >= 12 && data[4..].StartsWith("ftyp"u8))
            return data[8..].StartsWith("avif"u8) || data[8..].StartsWith("avis"u8) ? "AVIF"
                : data[8..].StartsWith("heic"u8) || data[8..].StartsWith("heix"u8) || data[8..].StartsWith("mif1"u8) ? "HEIC" : null;
        return IsSvg(data) ? "SVG" : null;
    }

    // The root element, after a declaration, comments and a document type at most.
    private static bool IsSvg(ReadOnlySpan<byte> data)
    {
        var text = Encoding.UTF8.GetString(data[..Math.Min(data.Length, 4096)]).AsSpan().TrimStart("\uFEFF \t\r\n");
        while (text.StartsWith("<?") || text.StartsWith("<!"))
        {
            var end = text.StartsWith("<!--") ? text.IndexOf("-->") + 2 : text.IndexOf('>');
            if (end < 2) return false;
            text = text[(end + 1)..].TrimStart();
        }
        return text.StartsWith("<svg") && text.Length > 4 && (char.IsWhiteSpace(text[4]) || text[4] is '>' or '/');
    }
}
