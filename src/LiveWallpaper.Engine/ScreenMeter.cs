using LiveWallpaper.Core.Ipc;
using LiveWallpaper.Core.Rendering;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Engine;

/// <summary>One screen's frame timings for the Performance page: processor drawing time, Present time and graphics-card time.</summary>
internal sealed class ScreenMeter : IDisposable
{
    private readonly WindowedAverage _draw = new();
    private readonly WindowedAverage _present = new();
    private readonly WindowedAverage _gpu = new();

    public ScreenMeter(GpuDevice gpu)
    {
        Gpu = new GpuFrameTimer(gpu);
    }

    public GpuFrameTimer Gpu { get; }

    public void Record(double drawMs, double presentMs, double nowSeconds)
    {
        _draw.Add(drawMs, nowSeconds);
        _present.Add(presentMs, nowSeconds);
        if (Gpu.Collect() is { } gpuMs)
        {
            _gpu.Add(gpuMs, nowSeconds);
        }
    }

    /// <summary>The last second's averages; null when this screen hasn't drawn for a while.</summary>
    public MonitorTimings? Timings(double nowSeconds) =>
        _draw.Average(nowSeconds) is { } draw && _present.Average(nowSeconds) is { } present
            ? new MonitorTimings(Math.Round(draw, 2), Math.Round(present, 2), _gpu.Average(nowSeconds) is { } gpu ? Math.Round(gpu, 2) : null)
            : null;

    public void Dispose() => Gpu.Dispose();
}
