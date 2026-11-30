using System.Text.Json;

using LiveWallpaper.Core.Models;
using LiveWallpaper.Core.Regions;

namespace LiveWallpaper.Core.Tests.Regions;

public sealed class EffectRulesNewKindsTests
{
    private static Region Triangle() => new([new(0.1, 0.1), new(0.5, 0.1), new(0.3, 0.5)]);

    [Fact]
    public void Repair_WindMissingFlow_GetsDefault()
    {
        var repaired = EffectRules.Repair(EffectKind.Wind, new RegionSet([Triangle()], Invert: true));

        Assert.Equal(EffectRules.DefaultFlow, Assert.Single(repaired.Regions).Flow);
        Assert.False(repaired.Invert);
    }

    [Fact]
    public void DefaultFlowFor_Wind_PointsSidewaysWithAspectLengthOfDefault()
    {
        var flow = EffectRules.DefaultFlowFor(EffectKind.Wind, 2);

        Assert.Equal(new RegionPoint(-0.06, 0), flow);
    }

    [Fact]
    public void DefaultFlowFor_Water_IsDefaultFlow() =>
        Assert.Equal(EffectRules.DefaultFlow, EffectRules.DefaultFlowFor(EffectKind.Water, 2));

    [Fact]
    public void DefaultFlowFor_WindOnVeryTallImage_StaysValid() =>
        Assert.True(EffectRules.IsValidFlow(EffectRules.DefaultFlowFor(EffectKind.Wind, 0.05)));

    [Fact]
    public void IsValid_WindInvalidFlow_False()
    {
        var set = new RegionSet([Triangle() with { Flow = new RegionPoint(double.PositiveInfinity, 0) }]);

        Assert.False(EffectRules.IsValid(EffectKind.Wind, set));
    }

    [Fact]
    public void IsValid_WindMissingFlow_False() =>
        Assert.False(EffectRules.IsValid(EffectKind.Wind, new RegionSet([Triangle()])));

    [Fact]
    public void Repair_LightsInvert_Cleared()
    {
        var repaired = EffectRules.Repair(EffectKind.Lights, new RegionSet([Triangle()], Invert: true));

        Assert.False(repaired.Invert);
        Assert.Single(repaired.Regions);
    }

    [Fact]
    public void IsValid_LightsInverted_False() =>
        Assert.False(EffectRules.IsValid(EffectKind.Lights, new RegionSet([Triangle()], Invert: true)));

    [Fact]
    public void Repair_SparkleInvert_Kept()
    {
        var repaired = EffectRules.Repair(EffectKind.Sparkle, new RegionSet([Triangle()], Invert: true));

        Assert.True(repaired.Invert);
    }

    [Fact]
    public void IsValid_SparkleInverted_True() =>
        Assert.True(EffectRules.IsValid(EffectKind.Sparkle, new RegionSet([Triangle()], Invert: true)));

    [Theory]
    [InlineData(EffectKind.Wind, "\"wind\"")]
    [InlineData(EffectKind.Lights, "\"lights\"")]
    [InlineData(EffectKind.Sparkle, "\"sparkle\"")]
    public void EffectKind_JsonNames(EffectKind kind, string json)
    {
        Assert.Equal(json, JsonSerializer.Serialize(kind));
        Assert.Equal(kind, JsonSerializer.Deserialize<EffectKind>(json));
    }

    [Fact]
    public void EffectKind_IntegerIsRejected() =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<EffectKind>("4"));
}
