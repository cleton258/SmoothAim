using System.Text.Json;

namespace SmoothAim.Core;

public sealed record MovementResult(int Reports, double Hz, double IntervalMs, double P99Ms, double JitterMs, double LatePercent, int Spikes);

/// <summary>Análise do teste de movimento (tempos de chegada dos relatórios do rato ao programa).</summary>
public static class MovementAnalysis
{
    public const int MinReports = 200;
    private const double PauseMs = 50;   // intervalos maiores = a mão parou; não contam

    public static MovementResult? Analyze(IReadOnlyList<(long TimeUs, double Dx, double Dy)> s)
    {
        var gaps = new List<double>();
        for (int i = 1; i < s.Count; i++)
        {
            double ms = (s[i].TimeUs - s[i - 1].TimeUs) / 1000.0;
            if (ms >= 0 && ms < PauseMs) gaps.Add(ms);
        }
        if (gaps.Count < MinReports) return null;

        var sorted = gaps.OrderBy(g => g).ToList();
        double median = (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
        double p99 = sorted[(int)((sorted.Count - 1) * 0.99)];
        double mean = gaps.Average();
        double jitter = Math.Sqrt(gaps.Sum(g => (g - mean) * (g - mean)) / gaps.Count);
        double late = 100.0 * gaps.Count(g => g > median * 2) / gaps.Count;

        // Pico: um relatório muito maior do que os dois vizinhos (possível salto do sensor).
        int spikes = 0;
        for (int i = 1; i < s.Count - 1; i++)
        {
            if ((s[i].TimeUs - s[i - 1].TimeUs) / 1000.0 >= PauseMs || (s[i + 1].TimeUs - s[i].TimeUs) / 1000.0 >= PauseMs) continue;   // início/fim de pausa
            double m = Len(s[i]), around = (Len(s[i - 1]) + Len(s[i + 1])) / 2;
            if (m > 30 && m > around * 4) spikes++;
        }
        return new MovementResult(s.Count, median > 0 ? 1000.0 / median : 0, median, p99, jitter, late, spikes);
    }

    private static double Len((long TimeUs, double Dx, double Dy) p) => Math.Sqrt(p.Dx * p.Dx + p.Dy * p.Dy);
}

/// <summary>Uma linha do histórico, para comparar antes e depois de alterar as definições.</summary>
public sealed record TestEntry(DateTime When, int Buffer, string Text);

public sealed class TestHistory
{
    private const int Keep = 30;
    private readonly string _path;
    public TestHistory(string path) => _path = path;

    public List<TestEntry> Load()
    {
        try { return File.Exists(_path) ? JsonSerializer.Deserialize<List<TestEntry>>(File.ReadAllText(_path)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    public void Add(TestEntry e)
    {
        var list = Load();
        list.Insert(0, e);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        File.WriteAllText(_path, JsonSerializer.Serialize(list.Take(Keep)));
    }
}
