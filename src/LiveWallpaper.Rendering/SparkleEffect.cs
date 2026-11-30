using System.Drawing;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Sparkle;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace LiveWallpaper.Rendering;

/// <summary>Brief star-shaped glints on the bright parts of the photo (snow, frost, water), added on top of it.</summary>
public sealed class SparkleEffect : IEffect
{
    public const string ShaderResource = "Sparkle.hlsl";

    private const uint FrameSlot = 0;
    private const uint ImageSlot = 0;
    private const uint MaskSlot = 1;
    private const uint SamplerSlot = 0;

    /// <summary>2^32, so a seed maps to a start phase in [0, 1) of the period.</summary>
    private const double SeedRange = 4294967296.0;

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _frameBuffer;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11BlendState _additive;
    private readonly ID3D11RasterizerState _noCulling;
    private readonly SparkleClock _clock = new();
    private SparkleSettings _settings = new();
    private SparkleFrameConstants _constants;
    private bool _hasRegions;

    /// <param name="gpu">The device to draw with.</param>
    /// <param name="seed">Sets where the clock starts in its period, so screens showing the same photo don't glint in step.</param>
    public SparkleEffect(GpuDevice gpu, uint seed)
    {
        _gpu = gpu;
        _clock.Step(seed / SeedRange * SparkleClock.PeriodSeconds);
        _vertexShader = gpu.Device.CreateVertexShader(ShaderCompiler.Compile(ShaderResource, "VSMain", "vs_5_0").Span);
        _pixelShader = gpu.Device.CreatePixelShader(ShaderCompiler.Compile(ShaderResource, "PSMain", "ps_5_0").Span);
        _frameBuffer = gpu.Device.CreateBuffer((uint)Marshal.SizeOf<SparkleFrameConstants>(), BindFlags.ConstantBuffer);
        _sampler = gpu.Device.CreateSamplerState(SamplerDescription.LinearClamp);
        // Colour: ONE, ONE (additive). Alpha: ZERO, ONE, so the target's alpha is kept.
        _additive = gpu.Device.CreateBlendState(new BlendDescription(Blend.One, Blend.One, Blend.Zero, Blend.One));
        _noCulling = gpu.Device.CreateRasterizerState(RasterizerDescription.CullNone);
    }

    public EffectKind Kind => EffectKind.Sparkle;

    public int ActiveParticles => 0;

    public bool IsAnimated => Volatile.Read(ref _settings).Enabled;

    public bool NeedsFrameCopy => false;

    public void Apply(SparkleSettings settings) => Volatile.Write(ref _settings, settings);

    public void SetGeometry(RegionSet regions, RectangleF imageBounds, Size targetPixels)
    {
        ArgumentNullException.ThrowIfNull(regions);
        // No regions means glints land everywhere; with regions the scene's mask (inverted when asked) gates them.
        _hasRegions = regions.Regions.Count > 0;
    }

    public void Update(in FrameTime time, Size targetPixels)
    {
        _clock.Step(time.DeltaSeconds);
    }

    public void Render(ID3D11RenderTargetView target, Size targetPixels, in EffectInputs inputs)
    {
        var settings = Volatile.Read(ref _settings);
        if (!settings.Enabled)
        {
            return;
        }
        // The shader samples the photo texture, so it needs where that texture (possibly a crop) is drawn.
        SparkleFrameBuilder.Build(_clock.TimePhase, settings, inputs.ImageDestination, targetPixels, _hasRegions, ref _constants);
        var context = _gpu.Context;
        context.UpdateSubresource(in _constants, _frameBuffer);
        context.OMSetRenderTargets(target);
        context.OMSetBlendState(_additive);
        context.RSSetState(_noCulling);
        context.RSSetViewport(0, 0, targetPixels.Width, targetPixels.Height);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_vertexShader);
        context.PSSetShader(_pixelShader);
        context.PSSetConstantBuffer(FrameSlot, _frameBuffer);
        context.PSSetShaderResource(ImageSlot, inputs.Image);
        context.PSSetShaderResource(MaskSlot, inputs.Mask);
        context.PSSetSampler(SamplerSlot, _sampler);
        context.Draw(3, 0);
    }

    public void Dispose()
    {
        _noCulling.Dispose();
        _additive.Dispose();
        _sampler.Dispose();
        _frameBuffer.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}
