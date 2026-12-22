namespace SmoothAim.Core;

/// <summary>
/// Taxa de polling do rato (Hz) declarada pelo utilizador. Usada nos cálculos dos filtros e nas
/// estimativas de latência (intervalo entre relatórios, atraso do filtro expresso em eventos).
/// </summary>
public static class PollingRate
{
    public const int MinHz = 100, MaxHz = 16000, DefaultHz = 1000;
    public static readonly int[] Presets = { 125, 250, 500, 1000, 2000, 4000, 8000 };

    public static int Clamp(int hz) => Math.Clamp(hz, MinHz, MaxHz);

    /// <summary>Intervalo nominal entre relatórios, em ms (1000 Hz = 1 ms).</summary>
    public static double IntervalMs(double hz) => 1000.0 / Math.Clamp(double.IsFinite(hz) ? hz : DefaultHz, MinHz, MaxHz);

    /// <summary>Espera média até o próximo relatório (meio intervalo), em ms.</summary>
    public static double AverageWaitMs(double hz) => IntervalMs(hz) / 2.0;

    /// <summary>Quantos eventos do rato cabem num dado atraso (ms) à taxa indicada.</summary>
    public static double EventsIn(double ms, double hz) => ms / IntervalMs(hz);

    public static string Describe(int hz) =>
        FormattableString.Invariant($"{Clamp(hz)} Hz · intervalo {IntervalMs(hz):0.000} ms");
}
