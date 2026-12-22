using System.Reflection;
using System.Runtime.InteropServices;

namespace SmoothAim.Core;

[StructLayout(LayoutKind.Sequential)]
public struct SaSample   // 24 bytes (igual a SA_Sample em engine_api.h)
{
    public long TimestampUs;
    public float RawDx, RawDy, FiltDx, FiltDy;
}

[StructLayout(LayoutKind.Sequential)]
public struct SaStats    // 176 bytes (igual a SA_Stats em engine_api.h)
{
    public ulong MoveEvents;
    public ulong ClickTransitions;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ulong[] ButtonDowns;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public ulong[] ButtonUps;
    public ulong ClickAnomalies;
    public double MoveRateHz;
    public double ClickRateHz;
    public double AvgProcessingUs;
    public double MaxProcessingUs;
    public double AvgClickLatencyUs;
    public double MaxClickLatencyUs;
    public double EstimatedFilterDelayMs;
    public ulong DroppedSamples;
    public int Running;
    public int FilterActive;
}

public interface IEngine : IDisposable
{
    bool IsRunning { get; }
    /// <summary>0 = ok. Valores negativos: erro ao registar Raw Input.</summary>
    int Start();
    void Stop();
    void Configure(FilterAlgorithm algorithm, int smooth);
    /// <summary>DPI efetivo por eixo como factores (DPI alvo / DPI do sensor).</summary>
    void SetAxisScale(double scaleX, double scaleY);
    /// <summary>Taxa de polling do rato em Hz (ajuda os cálculos dos filtros).</summary>
    void SetPollingRate(double hz);
    /// <summary>Liga/desliga a observação de cliques no motor (nunca altera os cliques do sistema).</summary>
    void SetClickMonitor(bool enabled);
    SaStats GetStats();
    int Drain(SaSample[] buffer);
    void ResetStats();
}

internal static class NativeMethods
{
    public const string Lib = "SmoothAimEngine";

    static NativeMethods()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, Resolve);
    }

    private static IntPtr Resolve(string name, Assembly asm, DllImportSearchPath? path)
    {
        if (name != Lib) return IntPtr.Zero;
        foreach (var dir in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(Environment.ProcessPath) ?? "" })
        {
            var p = Path.Combine(dir, Lib + ".dll");
            if (File.Exists(p) && NativeLibrary.TryLoad(p, out var h)) return h;
        }
        return IntPtr.Zero;   // deixa o carregador por omissão tentar
    }

    [DllImport(Lib)] public static extern int SA_Version();
    [DllImport(Lib)] public static extern int SA_Start();
    [DllImport(Lib)] public static extern void SA_Stop();
    [DllImport(Lib)] public static extern void SA_Configure(int algorithm, int smooth);
    [DllImport(Lib)] public static extern void SA_SetAxisScale(double scaleX, double scaleY);
    [DllImport(Lib)] public static extern void SA_SetPollingRate(double hz);
    [DllImport(Lib)] public static extern void SA_SetClickMonitor(int enabled);
    [DllImport(Lib)] public static extern void SA_GetStats(out SaStats stats);
    [DllImport(Lib)] public static extern int SA_DrainSamples([Out] SaSample[] buffer, int max);
    [DllImport(Lib)] public static extern void SA_ResetStats();
}

/// <summary>Ponte para o motor C++ (SmoothAimEngine.dll).</summary>
public sealed class NativeEngine : IEngine
{
    private bool _running;
    public bool IsRunning => _running;

    public int Start()
    {
        int rc = NativeMethods.SA_Start();
        _running = rc >= 0;
        return rc < 0 ? rc : 0;
    }

    public void Stop() { if (_running) NativeMethods.SA_Stop(); _running = false; }
    public void Configure(FilterAlgorithm a, int smooth) => NativeMethods.SA_Configure((int)a, Math.Clamp(smooth, 1, 100));
    public void SetAxisScale(double sx, double sy) => NativeMethods.SA_SetAxisScale(sx, sy);
    public void SetPollingRate(double hz) => NativeMethods.SA_SetPollingRate(hz);
    public void SetClickMonitor(bool enabled) => NativeMethods.SA_SetClickMonitor(enabled ? 1 : 0);
    public SaStats GetStats() { NativeMethods.SA_GetStats(out var s); return s; }
    public int Drain(SaSample[] buffer) => NativeMethods.SA_DrainSamples(buffer, buffer.Length);
    public void ResetStats() => NativeMethods.SA_ResetStats();
    public void Dispose() => Stop();
}

/// <summary>
/// Camada de integração de saída (cursor). O Raw Input só LÊ eventos; aplicar a suavização ao cursor
/// real exige uma camada separada e segura que NÃO está implementada nesta versão.
/// </summary>
public interface ICursorOutputLayer
{
    bool IsAvailable { get; }
    string StatusMessage { get; }
}

public sealed class NoCursorOutputLayer : ICursorOutputLayer
{
    public bool IsAvailable => false;
    public string StatusMessage =>
        "Suavização aplicada ao cursor: NÃO DISPONÍVEL. O motor analisa o rato via Raw Input (só leitura) " +
        "e mostra o movimento filtrado no monitor; não altera o cursor nem os jogos.";
}
