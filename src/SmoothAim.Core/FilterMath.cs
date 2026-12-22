namespace SmoothAim.Core;

/// <summary>
/// Atraso teórico do filtro em movimento lento (o que a interface mostra).
/// TEM de coincidir com EstimatedDelayMs() do motor nativo (native/src/filters.hpp);
/// os testes comparam com os valores calculados pelo próprio motor C++.
/// </summary>
public static class FilterMath
{
    public static double DelayMs(FilterAlgorithm algorithm, int smooth)
    {
        double t = (Math.Clamp(smooth, 1, 100) - 1) / 99.0;
        return algorithm switch
        {
            FilterAlgorithm.Ema => 50.0 * Math.Pow(t, 1.5),
            FilterAlgorithm.OneEuro => 1000.0 / (2 * Math.PI * 5000.0 * Math.Pow(0.0003, t)),
            FilterAlgorithm.AdaptiveLowPass => 60.0 * t,
            _ => 0.0,
        };
    }
}
