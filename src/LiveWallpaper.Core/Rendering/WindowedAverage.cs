namespace LiveWallpaper.Core.Rendering;

/// <summary>
/// Averages a per-frame measurement over one-second windows, for the Performance page. Reports the last completed
/// window, and nothing once measurements stop for <see cref="StaleAfterSeconds"/>.
/// </summary>
public sealed class WindowedAverage
{
    private const double WindowSeconds = 1;
    private const double StaleAfterSeconds = 2;

    private double _windowStart = double.NaN;
    private double _sum;
    private double _max;
    private int _count;
    private double _lastAdd = double.NegativeInfinity;
    private double? _average;
    private double? _peak;

    public void Add(double value, double nowSeconds)
    {
        if (double.IsNaN(_windowStart))
        {
            _windowStart = nowSeconds;
        }
        _sum += value;
        _max = _count == 0 ? value : Math.Max(_max, value);
        _count++;
        _lastAdd = nowSeconds;
        if (nowSeconds - _windowStart >= WindowSeconds)
        {
            _average = _sum / _count;
            _peak = _max;
            _sum = 0;
            _max = 0;
            _count = 0;
            _windowStart = nowSeconds;
        }
    }

    public double? Average(double nowSeconds) => IsStale(nowSeconds) ? null : _average;

    public double? Peak(double nowSeconds) => IsStale(nowSeconds) ? null : _peak;

    private bool IsStale(double nowSeconds) => nowSeconds - _lastAdd > StaleAfterSeconds;
}
