using LiveWallpaper.Rendering;

namespace LiveWallpaper.Windows.Tests;

public sealed class ShaderCompilerTests
{
    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Compile_ImageQuadShaders_ReturnsBytecode(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(ImageQuadRenderer.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Rain_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(RainEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Water_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(WaterEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Wind_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(WindEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Lights_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(LightsEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Sparkle_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(SparkleEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Fact]
    public void ResolveIncludes_TwoIncludes_InlinesBothInOrder()
    {
        WindowsOnly.Require();

        var source = ShaderCompiler.ResolveIncludes("#include \"Noise.hlsli\"\n#include \"WindMotion.hlsli\"\n", "Test.hlsl");

        Assert.True(source.IndexOf("float Noise(float2 p)", StringComparison.Ordinal) < source.IndexOf("float2 WindOffset(float2 px)", StringComparison.Ordinal)
            && !source.Contains("#include \"", StringComparison.Ordinal));
    }

    [Fact]
    public void ResolveIncludes_InlinesTheEmbeddedInclude()
    {
        WindowsOnly.Require();

        var source = ShaderCompiler.ResolveIncludes("float a;\n#include \"WindMotion.hlsli\"\nfloat b;\n", "Test.hlsl");

        Assert.Contains("float2 WindOffset(float2 px)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("#include \"WindMotion.hlsli\"", source, StringComparison.Ordinal);
        Assert.Contains("#line 3 \"Test.hlsl\"\nfloat b;", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveIncludes_MissingInclude_Throws()
    {
        WindowsOnly.Require();

        Assert.Throws<InvalidOperationException>(() => ShaderCompiler.ResolveIncludes("#include \"Nope.hlsli\"\n", "Test.hlsl"));
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void Glass_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(GlassEffect.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSMain", "ps_5_0")]
    public void PreviewBlit_Compiles(string entryPoint, string profile)
    {
        WindowsOnly.Require();

        Assert.False(ShaderCompiler.Compile(PreviewPresenter.ShaderResource, entryPoint, profile).IsEmpty);
    }

    [Fact]
    public void Compile_MissingResource_Throws()
    {
        WindowsOnly.Require();

        Assert.Throws<InvalidOperationException>(() => ShaderCompiler.Compile("Nope.hlsl", "VSMain", "vs_5_0"));
    }
}
