using System.Drawing;
using System.Runtime.InteropServices;
using LiveWallpaper.Core.Lights;
using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LiveWallpaper.Rendering;

/// <summary>Makes the photo's own bulbs twinkle: one additive glow per bulb found by LightFinder, swaying with Wind.</summary>
public sealed class LightsEffect : IEffect
{
    public const string ShaderResource = "Lights.hlsl";

    private const uint FrameSlot = 0;
    private const uint BulbSlot = 0;
    private const uint SamplerSlot = 0;

    private readonly GpuDevice _gpu;
    private readonly uint _seed;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _frameBuffer;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11BlendState _additive;
    private readonly ID3D11RasterizerState _noCulling;
    private readonly LightsClock _clock = new();
    private LightsSettings _settings = new();
    private LightList _lights = LightList.Empty;
    private LightList? _uploaded;
    private ID3D11Buffer? _bulbBuffer;
    private ID3D11ShaderResourceView? _bulbView;
    private uint _bulbCount;
    private RectangleF _imageBounds;
    private LightsFrameConstants _constants;

    /// <param name="gpu">The device to draw with.</param>
    /// <param name="seed">Mixed into every bulb's seed, so screens showing the same photo don't twinkle in step.</param>
    public LightsEffect(GpuDevice gpu, uint seed)
    {
        _gpu = gpu;
        _seed = seed;
        _vertexShader = gpu.Device.CreateVertexShader(ShaderCompiler.Compile(ShaderResource, "VSMain", "vs_5_0").Span);
        _pixelShader = gpu.Device.CreatePixelShader(ShaderCompiler.Compile(ShaderResource, "PSMain", "ps_5_0").Span);
        _frameBuffer = gpu.Device.CreateBuffer((uint)Marshal.SizeOf<LightsFrameConstants>(), BindFlags.ConstantBuffer);
        _sampler = gpu.Device.CreateSamplerState(SamplerDescription.LinearClamp);
        // Colour: ONE, ONE (premultiplied, additive). Alpha: ZERO, ONE, so the target's alpha is kept.
        _additive = gpu.Device.CreateBlendState(new BlendDescription(Blend.One, Blend.One, Blend.Zero, Blend.One));
        _noCulling = gpu.Device.CreateRasterizerState(RasterizerDescription.CullNone);
    }

    public EffectKind Kind => EffectKind.Lights;

    public int ActiveParticles => Volatile.Read(ref _settings).Enabled ? Volatile.Read(ref _lights).Bulbs.Count : 0;

    public bool IsAnimated => Volatile.Read(ref _settings).Enabled && Volatile.Read(ref _lights).Bulbs.Count > 0;

    public bool NeedsFrameCopy => false;

    public void Apply(LightsSettings settings) => Volatile.Write(ref _settings, settings);

    /// <summary>Sets the bulbs to draw. Safe from any thread; the render thread uploads them on its next <see cref="Render"/>.</summary>
    public void SetLights(LightList list)
    {
        ArgumentNullException.ThrowIfNull(list);
        Volatile.Write(ref _lights, list);
    }

    public void SetGeometry(RegionSet regions, RectangleF imageBounds, Size targetPixels)
    {
        ArgumentNullException.ThrowIfNull(regions);
        // Bulbs are placed on the whole displayed image, not the decoded crop.
        _imageBounds = imageBounds;
    }

    public void Update(in FrameTime time, Size targetPixels)
    {
        _clock.Step(time.DeltaSeconds, Volatile.Read(ref _settings).HowOftenPct);
    }

    public void Render(ID3D11RenderTargetView target, Size targetPixels, in EffectInputs inputs)
    {
        var settings = Volatile.Read(ref _settings);
        if (!settings.Enabled)
        {
            return;
        }
        var lights = Volatile.Read(ref _lights);
        if (!ReferenceEquals(lights, _uploaded))
        {
            Upload(lights);
        }
        if (_bulbView is null)
        {
            return;
        }
        var wind = inputs.Wind;
        LightsFrameBuilder.Build(_clock.TwinklePhase, _clock.TimePhase, settings, _imageBounds, targetPixels, ref _constants);
        _constants.WindOn = wind is null ? 0 : 1;
        var context = _gpu.Context;
        context.UpdateSubresource(in _constants, _frameBuffer);
        context.OMSetRenderTargets(target);
        context.OMSetBlendState(_additive);
        context.RSSetState(_noCulling);
        context.RSSetViewport(0, 0, targetPixels.Width, targetPixels.Height);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        context.VSSetShader(_vertexShader);
        context.VSSetConstantBuffer(FrameSlot, _frameBuffer);
        context.VSSetShaderResource(BulbSlot, _bulbView);
        context.VSSetSampler(SamplerSlot, _sampler);
        if (wind is { } w)
        {
            context.VSSetConstantBuffer(WindEffect.ConstantsSlot, w.Constants);
            context.VSSetShaderResource(WindEffect.MaskSlot, w.Mask);
            context.VSSetShaderResource(WindEffect.FieldSlot, w.Field);
        }
        context.PSSetShader(_pixelShader);
        context.PSSetConstantBuffer(FrameSlot, _frameBuffer);
        context.DrawInstanced(4, _bulbCount, 0, 0);
        // The scene unsets the vertex-shader views; the wind constants are Wind's buffer, so let go of them here too.
        context.VSUnsetConstantBuffer(WindEffect.ConstantsSlot);
    }

    /// <summary>Replaces the immutable bulb buffer; runs only when the list changes.</summary>
    private void Upload(LightList lights)
    {
        _bulbView?.Dispose();
        _bulbBuffer?.Dispose();
        _bulbView = null;
        _bulbBuffer = null;
        _bulbCount = 0;
        _uploaded = lights;
        var count = lights.Bulbs.Count;
        if (count == 0)
        {
            return;
        }
        var instances = new LightInstance[count];
        LightsFrameBuilder.WriteInstances(lights, instances);
        for (var i = 0; i < instances.Length; i++)
        {
            instances[i].Seed ^= _seed;
        }
        _bulbBuffer = _gpu.Device.CreateBuffer(instances, BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None,
            ResourceOptionFlags.BufferStructured, structureByteStride: (uint)Marshal.SizeOf<LightInstance>());
        _bulbView = _gpu.Device.CreateShaderResourceView(_bulbBuffer, new ShaderResourceViewDescription(_bulbBuffer, Format.Unknown, 0, (uint)count));
        _bulbCount = (uint)count;
    }

    public void Dispose()
    {
        _bulbView?.Dispose();
        _bulbBuffer?.Dispose();
        _bulbView = null;
        _bulbBuffer = null;
        _uploaded = null;
        _noCulling.Dispose();
        _additive.Dispose();
        _sampler.Dispose();
        _frameBuffer.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }
}
