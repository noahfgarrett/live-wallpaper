using System.Drawing;
using LiveWallpaper.Core.Regions.Wand;
using LiveWallpaper.Rendering;
using Vortice.Mathematics;
using Size = System.Drawing.Size;

namespace LiveWallpaper.Windows.Tests;

public sealed class WandTintRendererTests
{
    private static readonly Size Target = new(100, 100);

    private static PixelMask LeftHalf()
    {
        var mask = new PixelMask(100, 100);
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 50; x++)
            {
                mask[x, y] = true;
            }
        }
        return mask;
    }

    private static byte[] Draw(PixelMask? grab, bool isRemove, RectangleF? bounds = null)
    {
        using var gpu = GpuDevice.Create(useWarp: true);
        using var tint = new WandTintRenderer(gpu);
        using var target = new OffscreenTarget(gpu, Target);
        gpu.Context.ClearRenderTargetView(target.View, new Color4(0, 0, 0, 1));
        tint.Update(grab, isRemove, 0);
        tint.Draw(target.View, Target, bounds ?? new RectangleF(0, 0, Target.Width, Target.Height));
        return target.ReadBack();
    }

    private static (byte B, byte G, byte R) Pixel(byte[] pixels, int x, int y)
    {
        var i = ((y * Target.Width) + x) * 4;
        return (pixels[i], pixels[i + 1], pixels[i + 2]);
    }

    [Fact]
    public void Shaders_Compile()
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(WandTintRenderer.ShaderResource, "VSMain", "vs_5_0").IsEmpty);
        Assert.False(ShaderCompiler.Compile(WandTintRenderer.ShaderResource, "PSMain", "ps_5_0").IsEmpty);
    }

    [Fact]
    public void Draw_TintsOnlyGrabbedPixels()
    {
        WindowsOnly.Require();

        var pixels = Draw(LeftHalf(), isRemove: false);

        var (b, _, r) = Pixel(pixels, 20, 50);
        Assert.True(b > r + 30); // BGRA: blue well above red
        Assert.Equal((0, 0, 0), Pixel(pixels, 80, 50));
    }

    [Fact]
    public void Draw_WithNoGrabLeavesTheTargetUntouched()
    {
        WindowsOnly.Require();

        var pixels = Draw(null, isRemove: false);

        Assert.All(Enumerable.Range(0, Target.Width * Target.Height), i => Assert.Equal((0, 0, 0), Pixel(pixels, i % Target.Width, i / Target.Width)));
    }

    [Fact]
    public void RemoveTint_IsRedDominant()
    {
        WindowsOnly.Require();

        var pixels = Draw(LeftHalf(), isRemove: true);

        var (b, _, r) = Pixel(pixels, 20, 50);
        Assert.True(r > b + 30);
    }

    [Fact]
    public void Draw_BrightensTheEdgeJustInsideTheGrab()
    {
        WindowsOnly.Require();

        var pixels = Draw(LeftHalf(), isRemove: false);

        var edge = Pixel(pixels, 49, 50);
        var interior = Pixel(pixels, 20, 50);
        Assert.True(edge.B + edge.G + edge.R > interior.B + interior.G + interior.R + 30);
    }

    [Fact]
    public void Draw_FollowsOffsetImageBounds()
    {
        WindowsOnly.Require();

        // The image is twice the target and shifted left, so the grabbed left half covers screen x -50..50.
        var pixels = Draw(LeftHalf(), isRemove: false, new RectangleF(-50, 0, 200, 100));

        Assert.True(Pixel(pixels, 20, 50).B > 30);
        Assert.Equal((0, 0, 0), Pixel(pixels, 80, 50));
    }
}
