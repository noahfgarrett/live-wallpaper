using System.Drawing;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using Vortice.Direct3D11;

namespace LiveWallpaper.Rendering;

public readonly record struct FrameTime(double DeltaSeconds, double TotalSeconds);

/// <summary>What an effect can see while it renders.</summary>
/// <param name="Mask">Its region mask, sampled across the whole target; one white pixel when it has no regions.</param>
/// <param name="Image">The background image, possibly a crop of the source.</param>
/// <param name="ImageDestination">Where <paramref name="Image"/> is drawn, in target pixels.</param>
/// <param name="Frame">A copy of the frame so far with a full mip chain; null unless the effect needs it.</param>
/// <param name="Wind">What the Wind effect drew with this frame, for effects drawn after it; null when Wind is off or has no regions.</param>
public readonly record struct EffectInputs(ID3D11ShaderResourceView Mask, ID3D11ShaderResourceView Image, RectangleF ImageDestination, ID3D11ShaderResourceView? Frame, WindInputs? Wind);

/// <summary>
/// The wind state WindMotion.hlsli reads, owned by the Wind effect and the scene and valid for the current frame.
/// Bind them at <see cref="WindEffect.ConstantsSlot"/>, <see cref="WindEffect.MaskSlot"/> and <see cref="WindEffect.FieldSlot"/>.
/// </summary>
/// <param name="Field">The wind field (direction, peak amplitude, height weight per cell).</param>
/// <param name="FieldSize">The field size, in cells of WindField.Downscale target pixels.</param>
/// <param name="Mask">The wind regions' mask, sampled across the whole target.</param>
/// <param name="Constants">The frame's WindFrameConstants, already uploaded.</param>
public readonly record struct WindInputs(ID3D11ShaderResourceView Field, Size FieldSize, ID3D11ShaderResourceView Mask, ID3D11Buffer Constants);

public interface IEffect : IDisposable
{
    EffectKind Kind { get; }

    int ActiveParticles { get; }

    bool IsAnimated { get; }

    bool NeedsFrameCopy { get; }

    /// <summary>Called by the scene when this effect's regions or the target change, and once before it first draws.</summary>
    void SetGeometry(RegionSet regions, RectangleF imageBounds, Size targetPixels);

    void Update(in FrameTime time, Size targetPixels);

    void Render(ID3D11RenderTargetView target, Size targetPixels, in EffectInputs inputs);
}
