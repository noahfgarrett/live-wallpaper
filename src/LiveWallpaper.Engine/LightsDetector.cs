using System.Diagnostics;
using System.Drawing;
using LiveWallpaper.Core.Diagnostics;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Media;
using LiveWallpaper.Rendering;

namespace LiveWallpaper.Engine;

/// <summary>What a detection depends on: the photo, the Lights regions and Sensitivity. The same key always finds the same bulbs.</summary>
internal sealed record LightsKey(string ImagePath, RegionSet Regions, double SensitivityPct);

/// <summary>
/// Keeps one library item's bulbs current on every monitor showing it. Detection runs on the whole, uncropped photo,
/// decoded at <see cref="LightFinder.DetectionSize"/> on a worker thread: at once for the first, then again (debounced)
/// when the Lights regions or Sensitivity change. Bulbs already found for the same key before a rebuild are shown at once
/// instead. The previous bulbs stay until a newer list is ready; a failed decode keeps them.
/// </summary>
/// <remarks>Apply, SetRegions and Dispose are called on the engine's UI thread only.</remarks>
internal sealed class LightsDetector : IDisposable
{
    public static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);

    private readonly string _imagePath;
    private readonly DetectionScheduler<LightsKey, Detected?> _scheduler;
    private LightsSettings _settings;
    private RegionSet _regions;
    private LightsKey? _requested;
    private Detected? _latest;

    /// <param name="itemId">The library item, for the log.</param>
    /// <param name="imagePath">The item's source image file.</param>
    /// <param name="lights">The item's Lights settings and regions as the wallpapers were built.</param>
    /// <param name="targets">The Lights effect of every monitor showing the item.</param>
    /// <param name="known">The bulbs already found for this item's photo, regions and Sensitivity (before a rebuild), or null.</param>
    /// <param name="onPublished">Called on the worker after a new list is set, so the render loop can wake.</param>
    /// <param name="time">The clock for the debounce.</param>
    public LightsDetector(Guid itemId, string imagePath, LightsSlot lights, IReadOnlyList<LightsEffect> targets, LightList? known, Action onPublished, TimeProvider time)
    {
        LightsEffect[] effects = [.. targets];
        _imagePath = imagePath;
        _settings = lights.Settings;
        _regions = lights.Regions;
        _scheduler = new DetectionScheduler<LightsKey, Detected?>(Debounce, (key, token) => Detect(itemId, key, token), detected => Publish(detected, effects, onPublished), time);
        if (known is not null)
        {
            // Shown at once, and asked for already, so no run starts unless the regions or Sensitivity change.
            var key = Key();
            foreach (var effect in effects)
            {
                effect.SetLights(known);
            }
            _requested = key;
            _latest = new Detected(key, known);
            return;
        }
        Refresh();
    }

    /// <summary>
    /// The last bulbs shown and the key they were found for, to carry over a rebuild; null before any. Read it on the
    /// engine's UI thread after <see cref="Dispose"/>, when no worker can publish any more.
    /// </summary>
    public Detected? Latest => Volatile.Read(ref _latest);

    public LightsKey Key() => new(_imagePath, _regions, _settings.SensitivityPct);

    public void Apply(LightsSettings settings)
    {
        _settings = settings;
        Refresh();
    }

    public void SetRegions(RegionSet regions)
    {
        _regions = regions;
        Refresh();
    }

    public void Dispose() => _scheduler.Dispose();

    /// <summary>Asks for a detection when Lights is on and the regions or Sensitivity differ from the last one asked for. Other settings never re-detect.</summary>
    private void Refresh()
    {
        if (!_settings.Enabled)
        {
            return;
        }
        var next = Key();
        if (next.Equals(_requested))
        {
            return;
        }
        var isFirst = _requested is null;
        _requested = next;
        if (isFirst && _regions.Regions.Count == 0)
        {
            // Nothing was ever published, so the effects already hold no bulbs: no run needed.
            return;
        }
        if (isFirst)
        {
            // No burst of edits to wait out yet: find the bulbs as soon as a worker is free.
            _scheduler.RequestNow(next);
            return;
        }
        _scheduler.Request(next);
    }

    /// <summary>Runs on a worker thread. Returns null when the photo couldn't be read, so the previous bulbs stay.</summary>
    private static Detected? Detect(Guid itemId, LightsKey request, CancellationToken token)
    {
        if (request.Regions.Regions.Count == 0)
        {
            return new Detected(request, LightList.Empty);
        }
        try
        {
            var started = Stopwatch.GetTimestamp();
            var source = WicImageLoader.ReadSize(request.ImagePath);
            var (width, height) = LightFinder.DetectionSize(source.Width, source.Height);
            token.ThrowIfCancellationRequested();
            var image = WicImageLoader.Load(request.ImagePath, new Size(width, height));
            token.ThrowIfCancellationRequested();
            // The decoded pixels live only for this call; nothing keeps a reference once it returns.
            var list = LightFinder.Find(image.Pixels, image.Width, image.Height, image.Stride, request.Regions, request.SensitivityPct);
            Log.Info("engine", $"event=lights-detected item={itemId} bulbs={list.Bulbs.Count} decoded={image.Width}x{image.Height} sensitivity={request.SensitivityPct} ms={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            return new Detected(request, list);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            Log.Error("engine", $"event=lights-detect-failed item={itemId} action=keep-previous", ex);
            return null;
        }
    }

    private void Publish(Detected? detected, LightsEffect[] effects, Action onPublished)
    {
        if (detected is null)
        {
            return;
        }
        foreach (var effect in effects)
        {
            effect.SetLights(detected.List);
        }
        Volatile.Write(ref _latest, detected);
        onPublished();
    }

    /// <summary>A bulb list and the key it was found for.</summary>
    internal sealed record Detected(LightsKey Key, LightList List);
}
