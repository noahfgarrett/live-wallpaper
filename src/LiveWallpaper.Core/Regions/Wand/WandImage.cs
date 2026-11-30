namespace LiveWallpaper.Core.Regions.Wand;

/// <summary>The photo the magic wand reads: BGRA pixels at a capped size, rows packed with no padding.</summary>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Bgra">Pixels in B, G, R, A order; stride is <c>Width * 4</c>.</param>
public sealed record WandImage(int Width, int Height, byte[] Bgra)
{
    /// <summary>The longest side the wand works at.</summary>
    public const int MaxLongSide = 2048;

    private const int BytesPerPixel = 4;

    /// <summary>The size to decode a source of the given size to: long side at most <see cref="MaxLongSide"/>, aspect kept, never upscaled, at least 1 pixel each way.</summary>
    public static (int Width, int Height) WorkSize(int sourceWidth, int sourceHeight)
    {
        var longSide = Math.Max(sourceWidth, sourceHeight);
        if (longSide <= MaxLongSide)
        {
            return (Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
        }

        var scale = (double)MaxLongSide / longSide;
        return (
            Math.Max(1, (int)Math.Round(sourceWidth * scale)),
            Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }

    /// <summary>Copies BGRA pixels whose rows may be padded (<paramref name="stride"/> bytes apart) into a tightly packed image.</summary>
    public static WandImage FromBgra(ReadOnlySpan<byte> bgra, int width, int height, int stride)
    {
        var rowBytes = width * BytesPerPixel;
        ArgumentOutOfRangeException.ThrowIfLessThan(stride, rowBytes);
        var packed = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
        {
            bgra.Slice(y * stride, rowBytes).CopyTo(packed.AsSpan(y * rowBytes, rowBytes));
        }
        return new WandImage(width, height, packed);
    }
}
