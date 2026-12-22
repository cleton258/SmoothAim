namespace SmoothAim.Core;

/// <summary>Buffer circular fixo (sem alocações por ponto) para o gráfico em tempo real.</summary>
public sealed class ChartData
{
    public const int Capacity = 300;
    private readonly double[] _raw = new double[Capacity];
    private readonly double[] _filt = new double[Capacity];
    private int _head;

    public event Action? Updated;

    public void Push(double raw, double filtered)
    {
        _raw[_head] = raw;
        _filt[_head] = filtered;
        _head = (_head + 1) % Capacity;
        Updated?.Invoke();
    }

    /// <summary>i = 0 é o ponto mais antigo, Capacity-1 o mais recente.</summary>
    public (double Raw, double Filtered) At(int i)
    {
        int idx = (_head + i) % Capacity;
        return (_raw[idx], _filt[idx]);
    }

    public void Clear() { Array.Clear(_raw); Array.Clear(_filt); _head = 0; Updated?.Invoke(); }
}
