using LiveWallpaper.Core.Regions.Wand;

namespace LiveWallpaper.Core.Tests.Regions.Wand;

public sealed class WandImageTests
{
    [Fact]
    public void WorkSize_CapsLongSideAt2048()
    {
        Assert.Equal((2048, 1365), WandImage.WorkSize(6000, 4000));
        Assert.Equal((800, 600), WandImage.WorkSize(800, 600));
    }

    [Fact]
    public void WorkSize_CapsATallImageByItsHeight()
    {
        Assert.Equal((1365, 2048), WandImage.WorkSize(4000, 6000));
    }

    [Fact]
    public void WorkSize_NeverDropsBelowOnePixel()
    {
        Assert.Equal((2048, 1), WandImage.WorkSize(100000, 10));
    }

    [Fact]
    public void FromBgra_DropsRowPadding()
    {
        // 2x2 image, 8 bytes of pixels per row plus 4 bytes of padding.
        byte[] source =
        [
            1, 2, 3, 4, 5, 6, 7, 8, 99, 99, 99, 99,
            9, 10, 11, 12, 13, 14, 15, 16, 99, 99, 99, 99,
        ];

        var image = WandImage.FromBgra(source, 2, 2, 12);

        Assert.Equal(16, image.Bgra.Length);
        Assert.Equal(new byte[] { 13, 14, 15, 16 }, image.Bgra[12..16]);
        Assert.DoesNotContain((byte)99, image.Bgra);
    }
}
