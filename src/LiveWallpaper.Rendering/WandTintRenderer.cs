using System.Drawing;
using LiveWallpaper.Core.Regions.Wand;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace LiveWallpaper.Rendering;

/// <summary>Tints the pixels the magic wand grabbed over the editor preview: blue for an add, red for a remove, with a brighter edge.</summary>
public sealed unsafe class WandTintRenderer : IDisposable
{
    public const string ShaderResource = "WandTint.hlsl";

    private const float TintOpacity = 0.45f;

    private readonly GpuDevice _gpu;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11Buffer _constants;
    private readonly ID3D11BlendState _blend;
    private readonly ID3D11RasterizerState _noCulling;
    private readonly ID3D11SamplerState _sampler;
    private readonly float[] _data = new float[12];
    private ID3D11Texture2D? _texture;
    private ID3D11ShaderResourceView? _view;
    private byte[] _upload = [];
    private PixelMask? _lastGrab;
    private bool _lastIsRemove;
    private int _lastVersion;

    public WandTintRenderer(GpuDevice gpu)
    {
        _gpu = gpu;
        _vertexShader = gpu.Device.CreateVertexShader(ShaderCompiler.Compile(ShaderResource, "VSMain", "vs_5_0").Span);
        _pixelShader = gpu.Device.CreatePixelShader(ShaderCompiler.Compile(ShaderResource, "PSMain", "ps_5_0").Span);
        _constants = gpu.Device.CreateBuffer((uint)(_data.Length * sizeof(float)), BindFlags.ConstantBuffer);
        _blend = gpu.Device.CreateBlendState(BlendDescription.AlphaBlend);
        _noCulling = gpu.Device.CreateRasterizerState(RasterizerDescription.CullNone);
        _sampler = gpu.Device.CreateSamplerState(SamplerDescription.LinearClamp);
    }

    /// <summary>
    /// Sets what to tint. The mask is uploaded only when <paramref name="grab"/> is a different instance, <paramref name="isRemove"/>
    /// changed, or <paramref name="version"/> differs from the last call. A brush stroke grows one <see cref="PixelMask"/> in place,
    /// so the caller bumps <paramref name="version"/> each time it changes to force a re-upload. <c>null</c> clears the tint.
    /// </summary>
    public void Update(PixelMask? grab, bool isRemove, int version)
    {
        if (ReferenceEquals(grab, _lastGrab) && isRemove == _lastIsRemove && version == _lastVersion)
        {
            return;
        }
        _lastGrab = grab;
        _lastIsRemove = isRemove;
        _lastVersion = version;

        if (grab is null || grab.Width == 0 || grab.Height == 0)
        {
            ReleaseTexture();
            return;
        }
        Upload(grab);
    }

    /// <param name="target">The render target.</param>
    /// <param name="targetPixels">Its size in pixels.</param>
    /// <param name="imageBounds">Where the whole source image lands, in pixels; it may extend past the target.</param>
    public void Draw(ID3D11RenderTargetView target, Size targetPixels, RectangleF imageBounds)
    {
        if (_view is null)
        {
            return;
        }
        _data[0] = imageBounds.X;
        _data[1] = imageBounds.Y;
        _data[2] = imageBounds.Width;
        _data[3] = imageBounds.Height;
        _data[4] = _lastIsRemove ? 1.0f : 0.25f;
        _data[5] = _lastIsRemove ? 0.35f : 0.55f;
        _data[6] = _lastIsRemove ? 0.3f : 1.0f;
        _data[7] = TintOpacity;
        _data[8] = targetPixels.Width;
        _data[9] = targetPixels.Height;

        var context = _gpu.Context;
        context.UpdateSubresource(_data, _constants);
        context.OMSetRenderTargets(target);
        context.OMSetBlendState(_blend);
        context.RSSetState(_noCulling);
        context.RSSetViewport(0, 0, targetPixels.Width, targetPixels.Height);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        context.VSSetShader(_vertexShader);
        context.VSSetConstantBuffer(0, _constants);
        context.PSSetShader(_pixelShader);
        context.PSSetConstantBuffer(0, _constants);
        context.PSSetShaderResource(0, _view);
        context.PSSetSampler(0, _sampler);
        context.Draw(4, 0);
    }

    public void Dispose()
    {
        ReleaseTexture();
        _sampler.Dispose();
        _noCulling.Dispose();
        _blend.Dispose();
        _constants.Dispose();
        _pixelShader.Dispose();
        _vertexShader.Dispose();
    }

    private void Upload(PixelMask grab)
    {
        var bits = grab.Bits;
        if (_upload.Length != bits.Length)
        {
            _upload = new byte[bits.Length];
        }
        for (var i = 0; i < bits.Length; i++)
        {
            _upload[i] = bits[i] == 0 ? (byte)0 : (byte)255;
        }

        if (_texture is null || _texture.Description.Width != (uint)grab.Width || _texture.Description.Height != (uint)grab.Height)
        {
            ReleaseTexture();
            var desc = new Texture2DDescription(Format.R8_UNorm, (uint)grab.Width, (uint)grab.Height, 1, 1,
                BindFlags.ShaderResource, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None);
            _texture = _gpu.Device.CreateTexture2D(desc);
            _view = _gpu.Device.CreateShaderResourceView(_texture);
        }
        fixed (byte* pixels = _upload)
        {
            _gpu.Context.UpdateSubresource(_texture, 0, null, (nint)pixels, (uint)grab.Width, 0);
        }
    }

    private void ReleaseTexture()
    {
        _view?.Dispose();
        _view = null;
        _texture?.Dispose();
        _texture = null;
    }
}
