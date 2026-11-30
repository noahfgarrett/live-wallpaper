using System.Drawing;
using System.Numerics;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Wind;

/// <summary>
/// The wind field, four floats per cell. Red and green hold the sway vector: the arrow's unit direction on screen times
/// the peak amplitude (target pixels, before the Sway multiplier) times the height weight (0 at a region's bottom, 1 at its
/// top). Blue holds the same product as a plain length, before arrows that point different ways cancel where regions
/// blend, and alpha the height weight.
/// </summary>
/// <param name="Width">The field's width in cells.</param>
/// <param name="Height">The field's height in cells.</param>
/// <param name="Pixels">Four floats per cell, row-major.</param>
/// <param name="Travel">The unit direction, on screen, that gust fronts cross the whole scene in.</param>
/// <param name="MaxPeak">The largest peak amplitude of any region, in target pixels.</param>
public sealed record WindImage(int Width, int Height, float[] Pixels, Vector2 Travel, float MaxPeak);

/// <summary>
/// Rasterizes wind regions into a quarter-resolution field. Each region's own field (its arrow, peak and height weight)
/// fills the cells it owns (the last region drawn wins where they overlap) and, past its edge, the empty cells nearest
/// it. Where two regions' cells meet, their fields blend over <see cref="BlendRadiusCells"/> cells, so the sway never
/// jumps from one cell to the next: no shear line where regions overlap or touch.
/// </summary>
public static class WindField
{
    public const int Downscale = 4;

    /// <summary>
    /// Peak sway as a fraction of the displayed image height, per image height of arrow. Tuned in the M6 spike: the
    /// design's 0.08 gave about 3 px of visible tip swing at 1080 p, and 0.12 (about 5 px) still read as "super subtle".
    /// </summary>
    public const double AmplitudePerArrow = 0.18;

    /// <summary>
    /// The most peak sway per pixel of region height, per unit of the arrow's vertical part. Along a vertical arrow the
    /// height weight ramps the sway from 0 at the region's bottom to full at its top (up to 1.5 / region height per px),
    /// so a long arrow on a short region would fold the photo; at Sway 100 with full gusts and rock (×2 × 1.55) this keeps
    /// that gradient near 0.4.
    /// </summary>
    public const double MaxPeakPerRegionHeight = 0.09;

    /// <summary>
    /// The most the sway vector changes from one cell to the next where regions blend, in target pixels:
    /// <see cref="MaxSeamGradient"/> × <see cref="Downscale"/> / <see cref="MaxSwayGain"/>.
    /// </summary>
    public const double MaxSeamStepPx = MaxSeamGradient * Downscale / MaxSwayGain;

    /// <summary>
    /// The largest factor the shader multiplies the sway vector by: Sway 100 with full gusts and the rock at its peak
    /// (2 × (1 + 0.55)).
    /// </summary>
    private const double MaxSwayGain = 3.1;

    /// <summary>
    /// The steepest the offset may change across a blend, in pixels per pixel, at <see cref="MaxSwayGain"/>. Below 1 the
    /// photo never folds there; checked with the design-time fold model.
    /// </summary>
    private const double MaxSeamGradient = 0.8;

    private const int MinBlendRadiusCells = 2;
    private const int Channels = 4;
    private const double HeightExponent = 1.5;
    private const float Straight = 1f;
    private const float Diagonal = 1.4142135f;

    /// <returns>The field, or null when there are no regions.</returns>
    public static WindImage? Build(RegionSet wind, RectangleF imageBounds, Size target)
    {
        if (target.Width <= 0 || target.Height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), target, "Width and height must be positive.");
        }
        if (wind.Regions.Count == 0 || imageBounds.Width <= 0 || imageBounds.Height <= 0)
        {
            return null;
        }

        var width = (target.Width + Downscale - 1) / Downscale;
        var height = (target.Height + Downscale - 1) / Downscale;
        var pixels = new float[width * height * Channels];
        var arrows = wind.Regions.Select(region => Arrow.Of(region, imageBounds)).ToArray();

        var owner = new int[width * height];
        Array.Fill(owner, -1);
        var crossings = new List<double>();
        for (var i = 0; i < arrows.Length; i++)
        {
            if (arrows[i] is not null)
            {
                Paint(i, wind.Regions[i], imageBounds, width, height, owner, crossings);
            }
        }

        var travel = Travel(arrows, owner);
        var maxPeak = arrows.Max(a => a?.Peak ?? 0);
        var radius = BlendRadiusCells(arrows, wind.FeatherPct / 100 * imageBounds.Width);

        // Every cell a painted cell's blend window can reach takes the nearest region's field, so a lone region keeps its
        // own values right across its edge, where the mask fades it out.
        var reach = (radius * Diagonal) + Straight;
        var distance = new float[owner.Length];
        for (var i = 0; i < owner.Length; i++)
        {
            distance[i] = owner[i] >= 0 ? 0 : float.PositiveInfinity;
        }
        Dilate(owner, distance, width, height);

        // Each region's field, weighted by its territory blurred over the blend radius. The weights add up to 1 wherever a
        // cell's whole blend window lies in territories, so inside a lone region its own field is unchanged.
        var boxes = TerritoryBoxes(arrows.Length, owner, distance, reach, width, radius);
        var weight = new float[owner.Length];
        var scratch = new float[owner.Length];
        var sums = new double[width];
        for (var i = 0; i < arrows.Length; i++)
        {
            if (arrows[i] is not { } arrow || boxes[i].IsEmpty)
            {
                continue;
            }
            var box = boxes[i].Grow(radius).ClampTo(width, height);
            Territory(i, owner, distance, reach, width, box, weight);
            BoxBlur(weight, scratch, width, box, radius, sums);
            Accumulate(arrow, weight, width, box, pixels);
        }
        return new WindImage(width, height, pixels, travel, (float)maxPeak);
    }

    /// <summary>The cells each region owns after dilation, as one bounding box per region (empty when it owns none).</summary>
    private static CellBox[] TerritoryBoxes(int count, int[] owner, float[] distance, float reach, int width, int radius)
    {
        var boxes = new CellBox[count];
        Array.Fill(boxes, CellBox.Empty);
        for (var i = 0; i < owner.Length; i++)
        {
            if (owner[i] >= 0 && distance[i] <= reach)
            {
                boxes[owner[i]] = boxes[owner[i]].Include(i % width, i / width);
            }
        }
        return boxes;
    }

    /// <summary>
    /// How many cells either side of a seam two regions' fields blend over. Wide enough that the largest jump of the
    /// sway vector between any two regions (or between a region and still air) spreads to <see cref="MaxSeamStepPx"/>
    /// per cell, and at least as soft as the region set's soft edge.
    /// </summary>
    private static int BlendRadiusCells(Arrow?[] arrows, double featherPx)
    {
        var jump = 0.0;
        foreach (var a in arrows)
        {
            if (a is null)
            {
                continue;
            }
            jump = Math.Max(jump, a.Peak);
            foreach (var b in arrows)
            {
                if (b is not null)
                {
                    jump = Math.Max(jump, Math.Sqrt(Square((a.DirX * a.Peak) - (b.DirX * b.Peak)) + Square((a.DirY * a.Peak) - (b.DirY * b.Peak))));
                }
            }
        }
        var seam = (int)Math.Ceiling(((jump / MaxSeamStepPx) - 1) / 2);
        var feather = (int)Math.Round(Math.Max(0, featherPx) / (2.0 * Downscale));
        return Math.Max(MinBlendRadiusCells, Math.Max(seam, feather));
    }

    /// <summary>
    /// The way gust fronts travel: the regions' arrows weighted by how many cells each owns, so the gusts' phase is one
    /// smooth wave across every region and never jumps where regions meet. When the arrows cancel, the largest region's.
    /// </summary>
    private static Vector2 Travel(Arrow?[] arrows, int[] owner)
    {
        var counts = new int[arrows.Length];
        foreach (var o in owner)
        {
            if (o >= 0)
            {
                counts[o]++;
            }
        }
        double sumX = 0;
        double sumY = 0;
        var total = 0;
        var largest = -1;
        for (var i = 0; i < arrows.Length; i++)
        {
            if (arrows[i] is not { } arrow)
            {
                continue;
            }
            sumX += counts[i] * arrow.DirX;
            sumY += counts[i] * arrow.DirY;
            total += counts[i];
            if (largest < 0 || counts[i] > counts[largest])
            {
                largest = i;
            }
        }
        var length = Math.Sqrt((sumX * sumX) + (sumY * sumY));
        if (total > 0 && length >= 1e-3 * total)
        {
            return new Vector2((float)(sumX / length), (float)(sumY / length));
        }
        return arrows.ElementAtOrDefault(largest) is { } fallback ? new Vector2((float)fallback.DirX, (float)fallback.DirY) : Vector2.UnitX;
    }

    private static double Square(double v) => v * v;

    /// <summary>Writes 1 into <paramref name="weight"/> where the region owns the cell after dilation, and 0 elsewhere in the box.</summary>
    private static void Territory(int region, int[] owner, float[] distance, float reach, int width, CellBox box, float[] weight)
    {
        for (var y = box.Top; y <= box.Bottom; y++)
        {
            for (var x = box.Left; x <= box.Right; x++)
            {
                var i = (y * width) + x;
                weight[i] = owner[i] == region && distance[i] <= reach ? 1 : 0;
            }
        }
    }

    /// <summary>Adds a region's own field, scaled by its blurred territory, into the field within the box.</summary>
    private static void Accumulate(Arrow arrow, float[] weight, int width, CellBox box, float[] pixels)
    {
        for (var y = box.Top; y <= box.Bottom; y++)
        {
            var py = (y + 0.5) * Downscale;
            var h = Math.Clamp((arrow.Bottom - py) / arrow.Span, 0, 1);
            var heightWeight = Math.Pow(h, HeightExponent);
            var sway = arrow.Peak * heightWeight;
            for (var x = box.Left; x <= box.Right; x++)
            {
                var w = weight[(y * width) + x];
                if (w <= 0)
                {
                    continue;
                }
                var index = ((y * width) + x) * Channels;
                pixels[index] += (float)(w * arrow.DirX * sway);
                pixels[index + 1] += (float)(w * arrow.DirY * sway);
                pixels[index + 2] += (float)(w * sway);
                pixels[index + 3] += (float)(w * heightWeight);
            }
        }
    }

    /// <summary>
    /// A box blur of radius <paramref name="radius"/> cells within the box, rows then columns, with running sums. Reads
    /// clamp to the box: the caller grows it by the radius past the territory (so its border cells are 0, as everything
    /// outside is) or to the field's edge (so the edge is extended).
    /// </summary>
    private static void BoxBlur(float[] values, float[] scratch, int width, CellBox box, int radius, double[] sums)
    {
        var window = (2.0 * radius) + 1;
        for (var y = box.Top; y <= box.Bottom; y++)
        {
            var row = y * width;
            var sum = 0.0;
            for (var k = box.Left - radius; k <= box.Left + radius; k++)
            {
                sum += values[row + Math.Clamp(k, box.Left, box.Right)];
            }
            for (var x = box.Left; x <= box.Right; x++)
            {
                scratch[row + x] = (float)(sum / window);
                sum += values[row + Math.Min(x + radius + 1, box.Right)] - values[row + Math.Max(x - radius, box.Left)];
            }
        }

        Array.Clear(sums, box.Left, box.Width);
        for (var k = box.Top - radius; k <= box.Top + radius; k++)
        {
            var row = Math.Clamp(k, box.Top, box.Bottom) * width;
            for (var x = box.Left; x <= box.Right; x++)
            {
                sums[x] += scratch[row + x];
            }
        }
        for (var y = box.Top; y <= box.Bottom; y++)
        {
            var row = y * width;
            var add = Math.Min(y + radius + 1, box.Bottom) * width;
            var remove = Math.Max(y - radius, box.Top) * width;
            for (var x = box.Left; x <= box.Right; x++)
            {
                values[row + x] = (float)(sums[x] / window);
                sums[x] += scratch[add + x] - scratch[remove + x];
            }
        }
    }

    private static void Paint(int index, Region region, RectangleF bounds, int width, int height, int[] owner, List<double> crossings)
    {
        var points = region.Points;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);
        var left = Math.Max(0, (int)Math.Floor((((minX * bounds.Width) + bounds.X) / Downscale) - 1));
        var right = Math.Min(width - 1, (int)Math.Ceiling((((maxX * bounds.Width) + bounds.X) / Downscale) + 1));
        var top = Math.Max(0, (int)Math.Floor((((minY * bounds.Height) + bounds.Y) / Downscale) - 1));
        var bottom = Math.Min(height - 1, (int)Math.Ceiling((((maxY * bounds.Height) + bounds.Y) / Downscale) + 1));

        for (var y = top; y <= bottom; y++)
        {
            var ny = (((y + 0.5) * Downscale) - bounds.Y) / bounds.Height;
            crossings.Clear();
            for (int i = 0, j = points.Count - 1; i < points.Count; j = i++)
            {
                var a = points[i];
                var b = points[j];
                if ((a.Y > ny) != (b.Y > ny))
                {
                    crossings.Add(((b.X - a.X) * (ny - a.Y) / (b.Y - a.Y)) + a.X);
                }
            }
            if (crossings.Count == 0)
            {
                continue;
            }
            crossings.Sort();

            // Even-odd, matching RegionGeometry.ContainsPoint: a cell is inside when an odd number of crossings lie at or left of it.
            var next = 0;
            for (var x = left; x <= right; x++)
            {
                var nx = (((x + 0.5) * Downscale) - bounds.X) / bounds.Width;
                while (next < crossings.Count && crossings[next] <= nx)
                {
                    next++;
                }
                if ((next & 1) == 1)
                {
                    owner[(y * width) + x] = index;
                }
            }
        }
    }

    /// <summary>Two-pass chamfer distance transform that carries the nearest region along with the distance, as FlowField's.</summary>
    private static void Dilate(int[] owner, float[] distance, int width, int height)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width) + x;
                Relax(owner, distance, index, x - 1, y, Straight, width, height);
                Relax(owner, distance, index, x - 1, y - 1, Diagonal, width, height);
                Relax(owner, distance, index, x, y - 1, Straight, width, height);
                Relax(owner, distance, index, x + 1, y - 1, Diagonal, width, height);
            }
        }
        for (var y = height - 1; y >= 0; y--)
        {
            for (var x = width - 1; x >= 0; x--)
            {
                var index = (y * width) + x;
                Relax(owner, distance, index, x + 1, y, Straight, width, height);
                Relax(owner, distance, index, x + 1, y + 1, Diagonal, width, height);
                Relax(owner, distance, index, x, y + 1, Straight, width, height);
                Relax(owner, distance, index, x - 1, y + 1, Diagonal, width, height);
            }
        }
    }

    private static void Relax(int[] owner, float[] distance, int index, int nx, int ny, float step, int width, int height)
    {
        if (nx < 0 || ny < 0 || nx >= width || ny >= height)
        {
            return;
        }
        var neighbour = (ny * width) + nx;
        var candidate = distance[neighbour] + step;
        if (candidate < distance[index])
        {
            distance[index] = candidate;
            owner[index] = owner[neighbour];
        }
    }

    /// <summary>An inclusive rectangle of cells.</summary>
    private readonly record struct CellBox(int Left, int Top, int Right, int Bottom)
    {
        public static CellBox Empty { get; } = new(int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);

        public bool IsEmpty => Right < Left || Bottom < Top;

        public int Width => Right - Left + 1;

        public CellBox Include(int x, int y) => new(Math.Min(Left, x), Math.Min(Top, y), Math.Max(Right, x), Math.Max(Bottom, y));

        public CellBox Grow(int by) => new(Left - by, Top - by, Right + by, Bottom + by);

        public CellBox ClampTo(int width, int height) =>
            new(Math.Max(0, Left), Math.Max(0, Top), Math.Min(width - 1, Right), Math.Min(height - 1, Bottom));
    }

    /// <summary>A region's arrow on screen: its unit direction, its peak sway and the vertical span its height weight ramps over.</summary>
    private sealed record Arrow(double DirX, double DirY, double Peak, double Bottom, double Span)
    {
        /// <returns>Null for a region without a usable arrow or area.</returns>
        public static Arrow? Of(Region region, RectangleF bounds)
        {
            if (region.Flow is not { } flow || region.Points.Count < 3)
            {
                return null;
            }
            var dx = flow.X * bounds.Width;
            var dy = flow.Y * bounds.Height;
            var dirLength = Math.Sqrt((dx * dx) + (dy * dy));
            if (dirLength <= 0 || !double.IsFinite(dirLength))
            {
                return null;
            }
            var aspectX = flow.X * bounds.Width / bounds.Height;
            var arrowLength = Math.Sqrt((aspectX * aspectX) + (flow.Y * flow.Y));
            var top = (region.Points.Min(p => p.Y) * bounds.Height) + bounds.Y;
            var bottom = (region.Points.Max(p => p.Y) * bounds.Height) + bounds.Y;
            var span = bottom - top;
            if (span <= 0)
            {
                return null;
            }
            var peak = Math.Min(
                arrowLength * AmplitudePerArrow * bounds.Height,
                MaxPeakPerRegionHeight * span / Math.Max(Math.Abs(dy / dirLength), 1e-3));
            return new Arrow(dx / dirLength, dy / dirLength, peak, bottom, span);
        }
    }
}
