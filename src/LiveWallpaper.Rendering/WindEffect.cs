using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using LiveWallpaper.Core.Wind;
using Vortice.Direct3D;
using Vortice.Direct3D11;

namespace LiveWallpaper.Rendering;

/// <summary>Sways the photo's own pixels inside each wind region along its arrow, with gusts and a leafy flutter.</summary>
public sealed class WindEffect : IEffect
{
    public const string ShaderResource = "Wind.hlsl";

    /// <summary>The slots WindMotion.hlsli reads: constants at b1, the wind mask at t1 and the field at t2.</summary>
    public const uint ConstantsSlot = 1;
    public const uint MaskSlot = 1;
    public const uint FieldSlot = 2;

    private const uint ImageSlot = 0;

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _frameBuffer;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11RasterizerState _noCulling;
    private readonly WindTexture _field;
    private readonly WindGustClock _clock;
    private WindSettings _settings = new();
    private WindFrameConstants _constants;
    private double _imageHeightPx;
    private Vector2 _travel = Vector2.UnitX;
    private double _maxPeakPx;
    private bool _hasRegions;

    public WindEffect(GpuDevice gpu, uint seed)
    {
        _gpu = gpu;
        _clock = new WindGustClock(seed);
        _vertexShader = gpu.Device.CreateVertexShader(ShaderCompiler.Compile(ShaderResource, "VSMain", "vs_5_0").Span);
        _pixelShader = gpu.Device.CreatePixelShader(ShaderCompiler.Compile(ShaderResource, "PSMain", "ps_5_0").Span);
        _frameBuffer = gpu.Device.CreateBuffer((uint)Marshal.SizeOf<WindFrameConstants>(), BindFlags.ConstantBuffer);
        _sampler = gpu.Device.CreateSamplerState(SamplerDescription.LinearClamp);
        _blend = gpu.Device.CreateBlendState(BlendDescription.AlphaBlend);
        _noCulling = gpu.Device.CreateRasterizerState(RasterizerDescription.CullNone);
        _field = new WindTexture(gpu);
    }

    public EffectKind Kind => EffectKind.Wind;

    public int ActiveParticles => 0;

    public bool IsAnimated => Volatile.Read(ref _settings).Enabled && Volatile.Read(ref _hasRegions);

    public bool NeedsFrameCopy => false;

    /// <summary>
    /// The field, mask and constants this frame's <see cref="Render"/> drew with, for effects drawn after it (Lights);
    /// null when it drew nothing. Read on the render thread only.
    /// </summary>
    public WindInputs? Published { get; private set; }

    public void Apply(WindSettings settings) => Volatile.Write(ref _settings, settings);

    public void SetGeometry(RegionSet regions, RectangleF imageBounds, Size targetPixels)
    {
        ArgumentNullException.ThrowIfNull(regions);
        _imageHeightPx = imageBounds.Height;
        var field = WindField.Build(regions, imageBounds, targetPixels);
        if (field is not null)
        {
            _field.Update(field);
            _travel = field.Travel;
            _maxPeakPx = field.MaxPeak;
        }
        Volatile.Write(ref _hasRegions, field is not null);
    }

    public void Update(in FrameTime time, Size targetPixels)
    {
        _clock.Step(time.DeltaSeconds, Volatile.Read(ref _settings).GustsPct);
    }

    public void Render(ID3D11RenderTargetView target, Size targetPixels, in EffectInputs inputs)
    {
        Published = null;
        var settings = Volatile.Read(ref _settings);
        if (!settings.Enabled || !Volatile.Read(ref _hasRegions))
        {
            return;
        }
        WindFrameBuilder.Build(_clock, settings, inputs.ImageDestination, _imageHeightPx, targetPixels, _field.PixelSize, _travel, _maxPeakPx, ref _constants);
        var context = _gpu.Context;
        context.UpdateSubresource(in _constants, _frameBuffer);
        context.OMSetRenderTargets(target);
        context.OMSetBlendState(_blend);
        context.RSSetState(_noCulling);
        context.RSSetViewport(0, 0, targetPixels.Width, targetPixels.Height);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(_vertexShader);
        context.PSSetShader(_pixelShader);
        context.PSSetConstantBuffer(ConstantsSlot, _frameBuffer);
        context.PSSetShaderResource(ImageSlot, inputs.Image);
        context.PSSetShaderResource(MaskSlot, inputs.Mask);
        context.PSSetShaderResource(FieldSlot, _field.View);
        context.PSSetSampler(0, _sampler);
        context.Draw(3, 0);
        Published = new WindInputs(_field.View, _field.PixelSize, inputs.Mask, _frameBuffer);
    }

    public void Dispose()
    {
        Published = null;
        _field.Dispose();
        _noCulling.Dispose();
        _blend.Dispose();
        _sampler.Dispose();
        _frameBuffer.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}
