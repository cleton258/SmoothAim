namespace SmoothAim.Core;

/// <summary>
/// DPI efetivo por eixo (software). Não altera o DPI físico do sensor: multiplica o movimento
/// por (DPI alvo / DPI do sensor). Calculado na UI; o motor só faz 2 multiplicações por evento.
/// </summary>
public static class DpiScale
{
    public const int MinDpi = 100, MaxDpi = 32000;
    public const double MinFactor = 0.05, MaxFactor = 40.0;   // igual ao motor C++

    public static double Factor(double targetDpi, double sensorDpi)
    {
        if (!(sensorDpi > 0) || !(targetDpi > 0)) return 1.0;
        return Math.Clamp(targetDpi / sensorDpi, MinFactor, MaxFactor);
    }

    /// <summary>Posição 0..1000 de um slider logarítmico (mesma resolução para DPI baixo e alto: facilita movimentos lentos).</summary>
    public static double ToPos(double dpi)
    {
        dpi = Math.Clamp(dpi, MinDpi, MaxDpi);
        return 1000.0 * Math.Log(dpi / MinDpi) / Math.Log((double)MaxDpi / MinDpi);
    }

    public static int FromPos(double pos)
    {
        pos = Math.Clamp(pos, 0, 1000);
        double dpi = MinDpi * Math.Pow((double)MaxDpi / MinDpi, pos / 1000.0);
        return Math.Clamp((int)(Math.Round(dpi / 10.0) * 10), MinDpi, MaxDpi);
    }

    /// <summary>DPI alvo para um factor sobre o DPI do sensor (0.5 = metade da velocidade).</summary>
    public static int DpiForFactor(double factor, int sensorDpi) =>
        Math.Clamp((int)Math.Round(sensorDpi * Math.Clamp(factor, MinFactor, MaxFactor)), MinDpi, MaxDpi);

    public static string SpeedLabel(double factor) =>
        factor < 0.995 ? FormattableString.Invariant($"{(1 - factor) * 100:0}% mais lento")
        : factor > 1.005 ? FormattableString.Invariant($"{(factor - 1) * 100:0}% mais rápido")
        : "1:1";

    public static string Describe(int dpiX, int dpiY, int sensorDpi) =>
        FormattableString.Invariant($"X ×{Factor(dpiX, sensorDpi):0.00} · Y ×{Factor(dpiY, sensorDpi):0.00}");
}
