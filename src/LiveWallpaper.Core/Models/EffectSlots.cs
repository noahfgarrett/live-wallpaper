using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Models;

public sealed record RainSlot(RainSettings Settings, RegionSet Regions)
{
    public static RainSlot Default { get; } = new(new RainSettings(), RegionSet.Empty);
}

public sealed record GlassSlot(GlassSettings Settings, RegionSet Regions)
{
    public static GlassSlot Default { get; } = new(new GlassSettings(), RegionSet.Empty);
}

public sealed record WaterSlot(WaterSettings Settings, RegionSet Regions)
{
    public static WaterSlot Default { get; } = new(new WaterSettings(), RegionSet.Empty);
}

public sealed record WindSlot(WindSettings Settings, RegionSet Regions)
{
    public static WindSlot Default { get; } = new(new WindSettings(), RegionSet.Empty);
}

public sealed record LightsSlot(LightsSettings Settings, RegionSet Regions)
{
    public static LightsSlot Default { get; } = new(new LightsSettings(), RegionSet.Empty);
}

public sealed record SparkleSlot(SparkleSettings Settings, RegionSet Regions)
{
    public static SparkleSlot Default { get; } = new(new SparkleSettings(), RegionSet.Empty);
}
