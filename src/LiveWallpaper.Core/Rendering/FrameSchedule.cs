namespace LiveWallpaper.Core.Rendering;

/// <summary>
/// Keeps frames on a fixed grid: each frame is due one interval after the previous frame's due time, not one interval
/// after the previous frame finished, so the time spent drawing doesn't lower the frame rate.
/// </summary>
public sealed class FrameSchedule
{
    // A wake this close to the due time counts as on time; the timer can fire a little early.
    private const double EarlyToleranceSeconds = 0.001;

    /// <summary>When the next frame is due, in seconds on the engine clock; null when no frame is scheduled.</summary>
    public double? Due { get; private set; }

    /// <summary>
    /// Call when a frame has finished at <paramref name="nowSeconds"/>. Returns how long to wait for the next one.
    /// A frame that finishes before the due time was an extra one (drawn at once for a settings change); the scheduled
    /// frame still comes at its time, so extra frames never push the grid ahead of the clock. A frame that fell more than
    /// an interval behind is drawn at once and the grid restarts from it, with no burst of catch-up frames.
    /// </summary>
    public TimeSpan Next(double nowSeconds, TimeSpan interval)
    {
        if (IsEarly(nowSeconds) && Due is { } pending)
        {
            return TimeSpan.FromSeconds(pending - nowSeconds);
        }
        var next = Due is { } due ? due + interval.TotalSeconds : nowSeconds + interval.TotalSeconds;
        if (next <= nowSeconds)
        {
            Due = nowSeconds;
            return TimeSpan.Zero;
        }
        Due = next;
        return TimeSpan.FromSeconds(next - nowSeconds);
    }

    /// <summary>Forgets the grid; call when the loop goes idle.</summary>
    public void Reset() => Due = null;

    /// <summary>How many milliseconds after its due time a frame started at <paramref name="nowSeconds"/>; 0 when on time or none was due.</summary>
    public double LatenessMs(double nowSeconds) => Due is { } due && nowSeconds > due ? (nowSeconds - due) * 1000 : 0;

    /// <summary>True when the loop woke well before the next frame is due, for example to answer a request.</summary>
    public bool IsEarly(double nowSeconds) => Due is { } due && nowSeconds < due - EarlyToleranceSeconds;
}
