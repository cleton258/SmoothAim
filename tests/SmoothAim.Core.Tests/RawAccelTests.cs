using System.Text.Json.Nodes;
using SmoothAim.Core;
using Xunit;

public class RawAccelTests
{
    private const string Json = """
    {"version":"1.6.0","defaultDeviceConfig":{"disable":false,"DPI (normalizes)":0},
     "profiles":[{"name":"default","Output DPI":1000.0,"Y/X output DPI ratio (vertical sens multiplier)":1.0,"Input speed calculation parameters":{"Time in ms after which an output is weighted at half its original value.":0},"Degrees of rotation":-2.0}],"devices":[]}
    """;

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(0.5, 2.0)]
    [InlineData(2.0, 0.25)]
    public void SaidaDeCadaEixoBate(double sx, double sy)
    {
        var p = JsonNode.Parse(RawAccel.SetScale(Json, sx, sy, 4.5))!["profiles"]![0]!;
        double s = p[RawAccel.DpiKey]!.GetValue<double>() / 1000, r = p[RawAccel.RatioKey]!.GetValue<double>();
        Assert.Equal(100 * sx, 100 * s, 9);
        Assert.Equal(100 * sy, 100 * s * r, 9);
        Assert.Equal(4.5, p[RawAccel.SpeedKey]![RawAccel.SmoothKey]!.GetValue<double>(), 9);
        Assert.Equal(-2.0, p["Degrees of rotation"]!.GetValue<double>(), 9);
    }

    [Fact]
    public void RecusaConfiguracoesQueDariamContasErradas()
    {
        Assert.Throws<InvalidDataException>(() => RawAccel.SetScale(Json.Replace("(normalizes)\":0", "(normalizes)\":800"), 1, 1));
        Assert.Throws<InvalidDataException>(() => RawAccel.SetScale("{\"profiles\":[{}]}", 1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RawAccel.SetScale(Json, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => RawAccel.SetScale(Json, 1, 1, 50));
    }

    [Fact]
    public void AngleSnapping_EscreveUmValor_E_ValidaLimites()
    {
        var p = JsonNode.Parse(RawAccel.SetScale(Json, 1, 1, 0, 5))!["profiles"]![0]!;
        Assert.Equal(5, p[RawAccel.SnapKey]!.GetValue<double>());
        Assert.Throws<ArgumentOutOfRangeException>(() => RawAccel.SetScale(Json, 1, 1, 0, 46));
    }
}
