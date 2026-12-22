using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace SmoothAim.Core;

/// <summary>Registo da última alteração do buffer. Previous/Value = null significa "predefinição do Windows".</summary>
public sealed record BufferChange(DateTime ChangedUtc, int? Previous, int? Value);

/// <summary>
/// MouseDataQueueSize (driver mouclass): nº de relatórios do rato que o driver consegue guardar.
/// Só tem efeito depois de REINICIAR o Windows. Escrever exige permissão de administrador (pedida via UAC).
/// </summary>
public sealed class MouseBuffer
{
    public const int Min = 16, Max = 1000, WindowsDefault = 100;
    public static readonly int[] Presets = { 16, 20, 32, 50, 100, 200 };
    private const string Key = @"SYSTEM\CurrentControlSet\Services\mouclass\Parameters";
    private const string Name = "MouseDataQueueSize";

    private readonly string _changeFile, _originalFile;

    public MouseBuffer(string dir)
    {
        Directory.CreateDirectory(dir);
        _changeFile = Path.Combine(dir, "mousebuffer-change.json");
        _originalFile = Path.Combine(dir, "mousebuffer-original.json");
    }

    /// <summary>Valor no registo; null = não definido (o Windows usa 100).</summary>
    public int? Read()
    {
        using var k = Registry.LocalMachine.OpenSubKey(Key);
        return k?.GetValue(Name) as int?;
    }

    public BufferChange? LastChange() => Load<BufferChange>(_changeFile);

    /// <summary>A alteração ainda não está ativa se o PC não reiniciou desde então.</summary>
    public static bool IsPending(BufferChange? c, DateTime bootUtc) => c != null && c.ChangedUtc > bootUtc;

    public static DateTime BootUtc() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public bool Pending => IsPending(LastChange(), BootUtc());

    /// <summary>Valor que o driver está realmente a usar agora.</summary>
    public int ActiveValue() => (Pending ? LastChange()!.Previous : Read()) ?? WindowsDefault;

    /// <summary>Grava o valor (null = remover, volta à predefinição). False se o utilizador recusar o UAC.</summary>
    public bool Write(int? value)
    {
        if (value is < Min or > Max) throw new ArgumentOutOfRangeException(nameof(value), $"Use um valor entre {Min} e {Max}.");
        var current = Read();
        if (current == value) return true;
        // Se já havia uma alteração por ativar, o valor ativo continua a ser o anterior a essa.
        var active = Pending ? LastChange()!.Previous : current;
        if (!File.Exists(_originalFile)) Save(_originalFile, new BufferChange(DateTime.UtcNow, current, current));

        var args = value is null
            ? $"delete \"HKLM\\{Key}\" /v {Name} /f"
            : $"add \"HKLM\\{Key}\" /v {Name} /t REG_DWORD /d {value} /f";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), args)
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })!;
            p.WaitForExit();
            if (p.ExitCode != 0) throw new InvalidOperationException($"reg.exe falhou (código {p.ExitCode}).");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return false; }   // UAC cancelado

        if (value == active) File.Delete(_changeFile);
        else Save(_changeFile, new BufferChange(DateTime.UtcNow, active, value));
        return true;
    }

    /// <summary>Repõe o valor que existia antes da primeira alteração feita pelo software.</summary>
    public bool RestoreOriginal()
    {
        var o = Load<BufferChange>(_originalFile);
        return o is null || Write(o.Value);
    }

    private static void Save<T>(string path, T v) => File.WriteAllText(path, JsonSerializer.Serialize(v));

    private static T? Load<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (JsonException) { return null; }
    }
}
