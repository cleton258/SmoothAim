using System.Text.Json.Serialization;

namespace SmoothAim.Core;

public enum FilterAlgorithm { Off = 0, Ema = 1, OneEuro = 2, AdaptiveLowPass = 3 }

/// <summary>Definições do utilizador (perfil). Guardadas em JSON.</summary>
public sealed class AppSettings
{
    public string Name { get; set; } = "Default";
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FilterAlgorithm Algorithm { get; set; } = FilterAlgorithm.Ema;
    public int Smooth { get; set; } = 1;                 // 1..100
    public int PointerSpeedPosition { get; set; } = 6;   // 1..11 (slider do Windows), 6 = padrão
    public bool DisableAcceleration { get; set; } = true;
    public bool StartWithWindows { get; set; }
    public int SensorDpi { get; set; } = 800;    // DPI físico declarado pelo utilizador (software não o muda)
    public int MouseHz { get; set; } = PollingRate.DefaultHz;   // taxa de polling do rato (125..8000 típico)
    public int DpiX { get; set; } = 800;         // DPI efetivo (software) no eixo X
    public int DpiY { get; set; } = 800;         // DPI efetivo (software) no eixo Y
    public bool LinkXY { get; set; } = false;   // X e Y independentes por defeito

    public AppSettings Normalized()
    {
        return new AppSettings
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Default" : Name.Trim(),
            Algorithm = Enum.IsDefined(Algorithm) ? Algorithm : FilterAlgorithm.Off,
            Smooth = Math.Clamp(Smooth, 1, 100),
            PointerSpeedPosition = Math.Clamp(PointerSpeedPosition, 1, 11),
            DisableAcceleration = DisableAcceleration,
            StartWithWindows = StartWithWindows,
            SensorDpi = Math.Clamp(SensorDpi, DpiScale.MinDpi, DpiScale.MaxDpi),
            MouseHz = PollingRate.Clamp(MouseHz),
            DpiX = Math.Clamp(DpiX, DpiScale.MinDpi, DpiScale.MaxDpi),
            DpiY = Math.Clamp(DpiY, DpiScale.MinDpi, DpiScale.MaxDpi),
            LinkXY = LinkXY,
        };
    }
}

/// <summary>Parâmetros do rato do Windows (SPI_GETMOUSE / SPI_GETMOUSESPEED).</summary>
public sealed record MouseSettings(int MouseSpeedAccel, int Threshold1, int Threshold2, int PointerSpeed)
{
    /// <summary>Slider do Painel de Controlo (1..11) -> valor SPI (1..20). 6/11 = 10 = padrão, escala 1:1.</summary>
    private static readonly int[] SpiSpeedByPosition = { 1, 2, 4, 6, 8, 10, 12, 14, 16, 18, 20 };

    public static int PositionToSpi(int position) => SpiSpeedByPosition[Math.Clamp(position, 1, 11) - 1];

    public static int SpiToPosition(int spi)
    {
        int best = 1, bestDiff = int.MaxValue;
        for (int i = 0; i < SpiSpeedByPosition.Length; i++)
        {
            int d = Math.Abs(SpiSpeedByPosition[i] - spi);
            if (d < bestDiff) { bestDiff = d; best = i + 1; }
        }
        return best;
    }

    public int Position => SpiToPosition(PointerSpeed);
    public bool AccelerationEnabled => MouseSpeedAccel != 0;

    /// <summary>Aceleração OFF (Enhance pointer precision desligado) + velocidade pedida.</summary>
    public static MouseSettings NoAcceleration(int position) => new(0, 0, 0, PositionToSpi(position));
    /// <summary>Predefinição do Windows: aceleração ON (1, 6, 10), velocidade 6/11.</summary>
    public static MouseSettings WindowsDefault => new(1, 6, 10, 10);
}
