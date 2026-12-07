using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Windows.Tests;

public sealed class GpuFrameTimerTests
{
    private static readonly Size Target = new(256, 256);

    [Fact]
    public void TimedDrawing_IsReportedWithinAFewFrames()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var target = new OffscreenTarget(gpu, Target);
        using var timer = new GpuFrameTimer(gpu);

        double? measured = null;
        var watch = Stopwatch.StartNew();
        while (measured is null && watch.Elapsed < TimeSpan.FromSeconds(5))
        {
            timer.Begin();
            gpu.Context.ClearRenderTargetView(target.View, new Vortice.Mathematics.Color4(0.2f, 0.4f, 0.6f, 1f));
            timer.End();
            gpu.Context.Flush();
            measured = timer.Collect();
        }

        Assert.NotNull(measured);
        Assert.InRange(measured.Value, 0, 1000);
    }

    [Fact]
    public void Collect_WithNothingTimed_ReportsNothing()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var timer = new GpuFrameTimer(gpu);

        Assert.Null(timer.Collect());
    }

    [Fact]
    public void ManyFramesWithoutCollecting_NeverThrow()
    {
        WindowsOnly.Require();
        using var gpu = GpuDevice.Create(useWarp: true);
        using var target = new OffscreenTarget(gpu, Target);
        using var timer = new GpuFrameTimer(gpu);

        var ex = Record.Exception(() =>
        {
            for (var i = 0; i < 20; i++)
            {
                timer.Begin();
                gpu.Context.ClearRenderTargetView(target.View, new Vortice.Mathematics.Color4(0, 0, 0, 1));
                timer.End();
            }
        });

        Assert.Null(ex);
    }
}
