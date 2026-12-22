using SmoothAim.Core;
using Xunit;

public class InputTestTests
{
    private static List<(long, double, double)> Steady(int n, long stepUs) =>
        Enumerable.Range(0, n).Select(i => (i * stepUs, 5.0, 0.0)).ToList();

    [Theory]
    [InlineData(8000, 125)]
    [InlineData(1000, 1000)]
    [InlineData(125, 8000)]
    public void TaxaEIntervalo(long stepUs, double hz)
    {
        var r = MovementAnalysis.Analyze(Steady(500, stepUs))!;
        Assert.Equal(hz, r.Hz, 3);
        Assert.Equal(stepUs / 1000.0, r.P99Ms, 6);
        Assert.Equal(0.0, r.JitterMs, 6);
        Assert.Equal(0, r.Spikes);
    }

    [Fact]
    public void JitterEAtrasadosConhecidos()
    {
        // 400 intervalos: 300 de 1 ms e 100 de 3 ms -> mediana 1, desvio padrão sqrt(0,75), 25% atrasados.
        var s = new List<(long, double, double)> { (0, 5, 0) };
        long t = 0;
        for (int i = 0; i < 400; i++) { t += i % 4 == 0 ? 3000 : 1000; s.Add((t, 5, 0)); }
        var r = MovementAnalysis.Analyze(s)!;
        Assert.Equal(1.0, r.IntervalMs, 6);
        Assert.Equal(Math.Sqrt(0.75), r.JitterMs, 6);
        Assert.Equal(25.0, r.LatePercent, 6);
    }

    [Fact]
    public void PicoDetectadoEPoucosDadosRejeitados()
    {
        var s = Steady(500, 1000);
        s[250] = (250000, 200, 0);
        Assert.Equal(1, MovementAnalysis.Analyze(s)!.Spikes);
        Assert.Null(MovementAnalysis.Analyze(Steady(100, 1000)));
    }

    [Fact]
    public void BufferPendenteAteReiniciar()
    {
        var boot = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(MouseBuffer.IsPending(new BufferChange(boot.AddMinutes(5), null, 32), boot));
        Assert.False(MouseBuffer.IsPending(new BufferChange(boot.AddMinutes(-5), null, 32), boot));
        Assert.False(MouseBuffer.IsPending(null, boot));
    }

    [Fact]
    public void HistoricoMaisRecentePrimeiroELimitado()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var h = new TestHistory(path);
        for (int i = 0; i < 35; i++) h.Add(new TestEntry(DateTime.Now, 100, "t" + i));
        var list = h.Load();
        Assert.Equal(30, list.Count);
        Assert.Equal("t34", list[0].Text);
        File.Delete(path);
    }
}
