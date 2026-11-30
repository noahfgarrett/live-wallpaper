namespace LiveWallpaper.Core.Lights;

/// <summary>One bright bulb found in a photo. X and Y are 0..1 of the image; Radius is a fraction of the image height; the colour's brightest channel is 1.</summary>
public readonly record struct Bulb(float X, float Y, float Radius, float R, float G, float B, uint Seed);

/// <summary>The bulbs found in one photo, brightest first.</summary>
public sealed record LightList(IReadOnlyList<Bulb> Bulbs)
{
    public static LightList Empty { get; } = new([]);
}
