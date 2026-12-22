using System.Runtime.InteropServices;
using System.Text.Json;

namespace SmoothAim.Core;

public interface IMouseSettingsApi
{
    MouseSettings Read();
    void Write(MouseSettings settings);
}

/// <summary>Implementação real (user32 SystemParametersInfo). Só funciona em Windows.</summary>
public sealed class Win32MouseSettingsApi : IMouseSettingsApi
{
    private const uint SPI_GETMOUSE = 0x0003, SPI_SETMOUSE = 0x0004;
    private const uint SPI_GETMOUSESPEED = 0x0070, SPI_SETMOUSESPEED = 0x0071;
    private const uint SPIF_UPDATEINIFILE = 0x01, SPIF_SENDCHANGE = 0x02;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint winIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint winIni);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

    public MouseSettings Read()
    {
        var m = new int[3];
        if (!SystemParametersInfo(SPI_GETMOUSE, 0, m, 0)) throw new InvalidOperationException($"SPI_GETMOUSE falhou ({Marshal.GetLastWin32Error()})");
        int speed = 0;
        if (!SystemParametersInfo(SPI_GETMOUSESPEED, 0, ref speed, 0)) throw new InvalidOperationException($"SPI_GETMOUSESPEED falhou ({Marshal.GetLastWin32Error()})");
        return new MouseSettings(m[2], m[0], m[1], speed);   // SPI_GETMOUSE = {threshold1, threshold2, acceleration}
    }

    public void Write(MouseSettings s)
    {
        const uint flags = SPIF_UPDATEINIFILE | SPIF_SENDCHANGE;   // persistente e imediato, sem reiniciar
        var m = new int[] { s.Threshold1, s.Threshold2, s.MouseSpeedAccel };
        if (!SystemParametersInfo(SPI_SETMOUSE, 0, m, flags)) throw new InvalidOperationException($"SPI_SETMOUSE falhou ({Marshal.GetLastWin32Error()})");
        // O valor de SPI_SETMOUSESPEED é passado no parâmetro pvParam (como ponteiro).
        if (!SystemParametersInfo(SPI_SETMOUSESPEED, 0, (IntPtr)s.PointerSpeed, flags)) throw new InvalidOperationException($"SPI_SETMOUSESPEED falhou ({Marshal.GetLastWin32Error()})");
    }
}

public sealed record BackupInfo(string Path, DateTime CreatedUtc);

/// <summary>Aplica definições do rato com backup automático antes de cada alteração.</summary>
public sealed class MouseSettingsService
{
    private readonly IMouseSettingsApi _api;
    private readonly string _backupDir;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public MouseSettingsService(IMouseSettingsApi api, string backupDir)
    {
        _api = api;
        _backupDir = backupDir;
    }

    public MouseSettings Current() => _api.Read();

    /// <summary>Cria backup do estado actual e só depois aplica. Se o backup falhar, não aplica.</summary>
    public BackupInfo Apply(MouseSettings target)
    {
        var backup = CreateBackup();
        _api.Write(target);
        return backup;
    }

    public BackupInfo CreateBackup()
    {
        Directory.CreateDirectory(_backupDir);
        var now = DateTime.UtcNow;
        var current = _api.Read();
        var path = Path.Combine(_backupDir, $"mouse-{now:yyyyMMdd-HHmmss-fff}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(current, Json));
        var original = Path.Combine(_backupDir, "original.json");   // 1º estado de sempre, nunca sobrescrito
        if (!File.Exists(original)) File.WriteAllText(original, JsonSerializer.Serialize(current, Json));
        return new BackupInfo(path, now);
    }

    public IReadOnlyList<BackupInfo> ListBackups()
    {
        if (!Directory.Exists(_backupDir)) return Array.Empty<BackupInfo>();
        return Directory.GetFiles(_backupDir, "mouse-*.json")
            .Select(f => new BackupInfo(f, File.GetCreationTimeUtc(f)))
            .OrderBy(b => b.Path, StringComparer.Ordinal)   // o nome contém a data/hora
            .ToList();
    }

    /// <summary>Restaura o último backup (o estado anterior à última alteração). Devolve false se não existir.</summary>
    public bool RestoreLatest()
    {
        var last = ListBackups().LastOrDefault();
        if (last is null) return false;
        var s = JsonSerializer.Deserialize<MouseSettings>(File.ReadAllText(last.Path));
        if (s is null) return false;
        _api.Write(s);
        File.Delete(last.Path);   // consome o backup: restaurar de novo recua para o anterior
        return true;
    }

    /// <summary>Restaura o estado original guardado na primeira utilização.</summary>
    public bool RestoreOriginal()
    {
        var p = Path.Combine(_backupDir, "original.json");
        if (!File.Exists(p)) return false;
        var s = JsonSerializer.Deserialize<MouseSettings>(File.ReadAllText(p));
        if (s is null) return false;
        _api.Write(s);
        return true;
    }

    /// <summary>RESTORE DEFAULTS: predefinição do Windows (com backup antes).</summary>
    public BackupInfo RestoreWindowsDefaults() => Apply(MouseSettings.WindowsDefault);
}
