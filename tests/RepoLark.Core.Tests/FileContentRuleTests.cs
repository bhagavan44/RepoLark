using System.Buffers.Binary;
using System.Text;
using RepoLark.Core;

namespace RepoLark.Core.Tests;

public class FileContentRuleTests
{
    private const string Oid = "4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393";
    private const string Pointer = $"version https://git-lfs.github.com/spec/v1\noid sha256:{Oid}\nsize 12345\n";

    [Fact]
    public void ReadsAPointer()
    {
        Assert.Equal(new LfsPointer(Oid, 12345), LfsPointer.Parse(Encoding.UTF8.GetBytes(Pointer)));
        Assert.Equal("4d7a2146", LfsPointer.Parse(Encoding.UTF8.GetBytes(Pointer))!.ShortOid);
        Assert.Equal(0, LfsPointer.Parse(Encoding.UTF8.GetBytes(Pointer.Replace("12345", "0")))!.Size);
    }

    [Theory]
    [InlineData("")]
    [InlineData("version https://git-lfs.github.com/spec/v1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v2\noid sha256:" + Oid + "\nsize 1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\nsize 1\noid sha256:" + Oid + "\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid md5:" + Oid + "\nsize 1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:4D7A214614AB2935C943F9E0FF69D22EADBB8F32B1258DAAA5E2CA24D17E2393\nsize 1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:../../../../../../../../../../../../../../../../../../../../../etc/passwd\nsize 1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize -1\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize 01\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize 99999999999999999999\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize 1")]
    [InlineData("version https://git-lfs.github.com/spec/v1\r\noid sha256:" + Oid + "\r\nsize 1\r\n")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize 1\nmore\n")]
    [InlineData(" version https://git-lfs.github.com/spec/v1\noid sha256:" + Oid + "\nsize 1\n")]
    public void AlmostAPointerIsNone(string text) => Assert.Null(LfsPointer.Parse(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void LongFileIsNoPointer() => Assert.Null(LfsPointer.Parse(Encoding.UTF8.GetBytes(Pointer + new string('\n', 2000))));

    private static byte[] Png(uint width, uint height)
    {
        byte[] data = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, .. "IHDR"u8, .. new byte[13]];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), height);
        return data;
    }

    private static byte[] Bmp(int width, int height)
    {
        var data = new byte[54];
        "BM"u8.CopyTo(data);
        data[14] = 40;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), height);
        return data;
    }

    private static byte[] Icon(byte[] image)
    {
        byte[] data = [0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 0, 0, 0, 0, 22, 0, 0, 0, .. image];
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), image.Length);
        return data;
    }

    private static ImageHeader? Read(params byte[] data) => ImageHeader.Read(data);

    [Fact]
    public void ReadsTheSizeOfEveryFormatFromItsHeader()
    {
        Assert.Equal(new("PNG", 640, 480), Read(Png(640, 480)));
        Assert.Equal(new("GIF", 300, 2), Read([.. "GIF89a"u8, 0x2C, 1, 2, 0]));
        Assert.Equal(new("BMP", 7, 9), Read(Bmp(7, -9)));
        Assert.Equal(new("ICO", 48, 48), Read(Icon(Png(48, 48))));
        // A comment and a table come before the frame.
        Assert.Equal(new("JPEG", 258, 5),
            Read(0xFF, 0xD8, 0xFF, 0xFE, 0, 4, 1, 1, 0xFF, 0xC4, 0, 3, 9, 0xFF, 0xFF, 0xC2, 0, 17, 8, 0, 5, 1, 2, 3, 0, 0, 0));
        Assert.Equal(new("WebP", 101, 51), Read([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 100, 0, 0, 50, 0, 0]));
        Assert.Equal(new("WebP", 16, 8), Read([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8 "u8, 10, 0, 0, 0, 0, 0, 0, 0x9D, 1, 0x2A, 16, 0, 8, 0]));
        Assert.Equal(new("WebP", 4, 3), Read([.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8L"u8, 10, 0, 0, 0, 0x2F, 3, 0x80, 0, 0, 0, 0, 0, 0, 0]));
    }

    [Fact]
    public void SizesThatCannotBeRightOrAreTooLargeAreSeenBeforeDecoding()
    {
        Assert.True(Read(Png(40_000, 40_000))!.IsTooLarge);
        Assert.True(Read(Png(uint.MaxValue, uint.MaxValue))!.IsTooLarge);
        Assert.True(Read(Png(100_000, 1))!.IsTooLarge);
        Assert.False(Read(Png(8000, 5000))!.IsTooLarge);
        Assert.False(Read(Png(0, 5))!.HasSize);
        Assert.False(Read(Bmp(-5, 5))!.HasSize);
        Assert.True(Read(Bmp(int.MaxValue, int.MinValue))!.IsTooLarge);
        // The list of an icon says 16 × 16, and the image in it something else.
        Assert.True(Read(Icon(Png(50_000, 50_000)))!.IsTooLarge);
        foreach (var whole in new[] { Png(9, 9), [.. "GIF89a"u8, 1, 0, 1, 0], [0xFF, 0xD8, 0xFF, 0xC0, 0, 17, 8, 0, 5, 1, 2], Icon(Png(9, 9)),
                     [.. "RIFF"u8, 0, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 100, 0, 0, 50, 0, 0] })
            for (var length = 0; length < whole.Length; length++) Assert.False(Read(whole[..length]) is { HasSize: true, Format: "ICO" or "JPEG" or "WebP" });
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'/>", "SVG")]
    [InlineData("\uFEFF<?xml version='1.0'?>\n<!-- a > b -->\n<!DOCTYPE svg>\n<svg>", "SVG")]
    [InlineData("<svgfont>", null)]
    [InlineData("<html><svg>", null)]
    [InlineData("<!--", null)]
    [InlineData("BMW is a car, and this is text about it.", null)]
    [InlineData("8BPS", "Photoshop")]
    [InlineData("II*\0", "TIFF")]
    public void OthersAreNamedAndNeverDrawn(string text, string? format)
    {
        var header = ImageHeader.Read(Encoding.UTF8.GetBytes(text));
        Assert.Equal(format, header?.Format);
        Assert.NotEqual(true, header?.Drawn);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("diff --git a/a b/a\nBinary files a/a and b/a differ\n", true)]
    [InlineData("diff --git a/a b/b\nsimilarity index 100%\n", true)]
    [InlineData("diff --git a/a b/a\n@@ -1 +1 @@\n-a\n+b\n", false)]
    [InlineData("diff --cc a\n@@@ -1,1 -1,1 +1,2 @@@\n", false)]
    [InlineData("diff --git a/a b/a\n@@ -0,0 +1,3 @@\n+version https://git-lfs.github.com/spec/v1\n", true)]
    public void OnlyDiffsThatHideSomethingAreLookedInto(string? patch, bool hidden) => Assert.Equal(hidden, FileContents.HiddenBy(patch));
}
