using System.Text.Json.Serialization;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Ipc;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(ApplyWallpaper), "apply")]
[JsonDerivedType(typeof(UpdateSnow), "snow")]
[JsonDerivedType(typeof(UpdateRain), "rain")]
[JsonDerivedType(typeof(UpdateGlass), "glass")]
[JsonDerivedType(typeof(UpdateWater), "water")]
[JsonDerivedType(typeof(UpdateWind), "wind")]
[JsonDerivedType(typeof(UpdateLights), "lights")]
[JsonDerivedType(typeof(UpdateSparkle), "sparkle")]
[JsonDerivedType(typeof(UpdateRegions), "regions")]
[JsonDerivedType(typeof(SetPaused), "pause")]
[JsonDerivedType(typeof(SetPreferences), "prefs")]
[JsonDerivedType(typeof(GetStatus), "status")]
[JsonDerivedType(typeof(Reload), "reload")]
[JsonDerivedType(typeof(Shutdown), "shutdown")]
public abstract record EngineRequest;

public sealed record ApplyWallpaper(Guid LibraryItemId, string MonitorSelector, WallpaperScaling Scaling) : EngineRequest;

public sealed record UpdateSnow(Guid LibraryItemId, SnowSettings Snow) : EngineRequest;

public sealed record UpdateRain(Guid LibraryItemId, RainSettings Rain) : EngineRequest;

public sealed record UpdateGlass(Guid LibraryItemId, GlassSettings Glass) : EngineRequest;

public sealed record UpdateWater(Guid LibraryItemId, WaterSettings Water) : EngineRequest;

public sealed record UpdateWind(Guid LibraryItemId, WindSettings Wind) : EngineRequest;

public sealed record UpdateLights(Guid LibraryItemId, LightsSettings Lights) : EngineRequest;

public sealed record UpdateSparkle(Guid LibraryItemId, SparkleSettings Sparkle) : EngineRequest;

public sealed record UpdateRegions(Guid LibraryItemId, EffectKind Effect, RegionSet Regions) : EngineRequest;

public sealed record SetPaused(bool Paused) : EngineRequest;

public sealed record SetPreferences(
    FrameRateMode FrameRate,
    WallpaperScaling DefaultScaling,
    bool KeepRunningWhenAppCloses,
    bool CheckForUpdatesOnOpen,
    bool SkipTestBuilds) : EngineRequest;

public sealed record GetStatus : EngineRequest;

public sealed record Reload : EngineRequest;

public sealed record Shutdown : EngineRequest;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Ok), "ok")]
[JsonDerivedType(typeof(StatusReport), "status")]
[JsonDerivedType(typeof(Failed), "error")]
public abstract record EngineResponse;

public sealed record Ok : EngineResponse;

public sealed record Failed(string Message) : EngineResponse;

public sealed record StatusReport(EngineStatus Status) : EngineResponse;

/// <summary>
/// One screen. <c>IsCovered</c>: a maximized or full-screen window hides its wallpaper, so the engine has stopped drawing it.
/// <c>Timings</c>: how its frames went over the last second; null while it isn't drawing.
/// </summary>
public sealed record MonitorStatus(string MonitorId, string DeviceName, int Width, int Height, bool IsPrimary, Guid? LibraryItemId, WallpaperScaling? Scaling, bool IsShown,
    bool IsCovered = false, MonitorTimings? Timings = null);

/// <summary>Average milliseconds per frame for one screen over the last second.</summary>
/// <param name="DrawMs">Processor time to prepare and submit the frame's drawing.</param>
/// <param name="PresentMs">Time spent in Present, handing the frame to Windows; long when the graphics card or Windows holds it back.</param>
/// <param name="GpuMs">Graphics-card time to draw the frame; null when the card can't time it.</param>
public sealed record MonitorTimings(double DrawMs, double PresentMs, double? GpuMs);

/// <summary>Engine-wide frame timings over the last second, in milliseconds.</summary>
/// <param name="TimerLateMs">Average delay between a frame's due time and the moment it started.</param>
/// <param name="TimerLatePeakMs">The longest such delay.</param>
/// <param name="FrameMs">Average time for a whole frame, all screens together.</param>
public sealed record FrameTimings(double TimerLateMs, double TimerLatePeakMs, double FrameMs);

public sealed record EngineStatus(
    bool IsPaused,
    double Fps,
    long PrivateBytes,
    double CpuPercent,
    int ActiveParticles,
    IReadOnlyList<MonitorStatus> Monitors,
    AppSettings Settings,
    string? Problem,
    int ProtocolVersion = 0,
    FrameTimings? Timings = null);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(EngineRequest))]
[JsonSerializable(typeof(EngineResponse))]
public sealed partial class IpcJsonContext : JsonSerializerContext;
