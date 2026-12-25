using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using RepoLark.Core;
using SkiaSharp;

namespace RepoLark.Desktop;

internal enum ImageProblem { None, NoSize, TooLarge, Damaged, CutShort }

// An image as it is shown, never larger than asked for. Whoever takes it disposes it.
internal sealed class ImagePreview : IDisposable
{
    // Longer than a side has room for on most screens. Actual size is decoded only when the user asks for it.
    public const int FitSide = 1600;
    public const long ActualPixelLimit = 10_000_000;

    private static readonly SemaphoreSlim One = new(1, 1);
    private static int _live;
    private int _disposed;

    private ImagePreview(WriteableBitmap bitmap)
    {
        Bitmap = bitmap;
        Interlocked.Increment(ref _live);
    }

    // How many are held now, for the tests.
    internal static int Live => Volatile.Read(ref _live);

    public WriteableBitmap Bitmap { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Decrement(ref _live);
        Bitmap.Dispose();
    }

    // Decodes the images one at a time, also across tabs, so that at most one is in memory whole. With both sides given,
    // says whether they hold the same pixels: null when that is not known.
    public static async Task<(ImagePreview? Old, ImagePreview? New, ImageProblem OldProblem, ImageProblem NewProblem, bool? Same)> DecodeAsync(
        byte[]? old, byte[]? current, bool actual, CancellationToken token)
    {
        await One.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                var (first, second) = (Header(old), Header(current));
                // Only images of one size can be the same, and only the whole of them says so.
                var compare = first != null && second != null && (first.Width, first.Height) == (second.Width, second.Height);
                var before = Decode(old, first, actual, compare, token);
                Decoded after = default;
                try
                {
                    after = Decode(current, second, actual, compare, token);
                    token.ThrowIfCancellationRequested();
                }
                catch
                {
                    before.Image?.Dispose();
                    after.Image?.Dispose();
                    throw;
                }
                bool? same = before.Hash != null && after.Hash != null ? before.Hash.AsSpan().SequenceEqual(after.Hash) : null;
                return (before.Image, after.Image, before.Problem, after.Problem, same);
            }, token).ConfigureAwait(false);
        }
        finally
        {
            One.Release();
        }
    }

    private static ImageHeader? Header(byte[]? data) => data != null && ImageHeader.Read(data) is { Drawn: true } header ? header : null;

    private readonly record struct Decoded(ImagePreview? Image, ImageProblem Problem, byte[]? Hash);

    private static Decoded Decode(byte[]? data, ImageHeader? header, bool actual, bool hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (data == null || header == null) return default;
        // By the header alone. A few bytes can ask for gigabytes.
        if (!header.HasSize) return new(null, ImageProblem.NoSize, null);
        if (header.IsTooLarge) return new(null, ImageProblem.TooLarge, null);

        using var stream = new MemoryStream(data, writable: false);
        using var codec = SKCodec.Create(stream);
        if (codec == null) return new(null, ImageProblem.Damaged, null);
        // What is decoded has to be what the header promised.
        if (codec.Info.Width != header.Width || codec.Info.Height != header.Height) return new(null, ImageProblem.Damaged, null);

        var whole = codec.Info.Size;
        var scale = actual && header.Width * header.Height <= ActualPixelLimit ? 1f : Math.Min(1f, (float)FitSide / Math.Max(whole.Width, whole.Height));
        var shown = new PixelSize(Math.Max(1, (int)Math.Round(whole.Width * scale)), Math.Max(1, (int)Math.Round(whole.Height * scale)));
        // Some formats can leave out detail while they decode. Others give the whole image, which is made smaller below.
        var size = hash || scale == 1 ? whole : codec.GetScaledDimensions(scale);
        if (size.Width < shown.Width || size.Height < shown.Height) size = whole;
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888,
            codec.Info.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
        using var pixels = new SKBitmap();
        if (!pixels.TryAllocPixels(info)) return new(null, ImageProblem.TooLarge, null);
        // The first frame, when there are more.
        switch (codec.GetPixels(info, pixels.GetPixels()))
        {
            case SKCodecResult.Success: break;
            case SKCodecResult.IncompleteInput: return new(null, ImageProblem.CutShort, null);
            default: return new(null, ImageProblem.Damaged, null);
        }
        token.ThrowIfCancellationRequested();

        var bitmap = new WriteableBitmap(shown, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using var target = bitmap.Lock();
            using var source = pixels.PeekPixels();
            using var into = new SKPixmap(new(shown.Width, shown.Height, SKColorType.Bgra8888, SKAlphaType.Premul), target.Address, target.RowBytes);
            if (!source.ScalePixels(into, scale == 1 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
            {
                bitmap.Dispose();
                return new(null, ImageProblem.Damaged, null);
            }
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
        return new(new(bitmap), ImageProblem.None, hash && IsExact(codec) ? Hash(pixels, codec.EncodedOrigin) : null);
    }

    // Deeper colors, or a color profile, would be lost on the way to the pixels compared here.
    private static bool IsExact(SKCodec codec) =>
        codec.Info.ColorType is SKColorType.Bgra8888 or SKColorType.Rgba8888 or SKColorType.Rgb888x or SKColorType.Gray8 or SKColorType.Rgb565
        && (codec.Info.ColorSpace == null || codec.Info.ColorSpace.IsSrgb);

    private static byte[] Hash(SKBitmap pixels, SKEncodedOrigin origin)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData([(byte)origin]);
        var all = pixels.GetPixelSpan();
        for (var y = 0; y < pixels.Height; y++) hash.AppendData(all.Slice(y * pixels.RowBytes, pixels.Width * 4));
        return hash.GetHashAndReset();
    }
}
