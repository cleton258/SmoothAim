using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SmoothAim.Core;

/// <summary>
/// Aplica o DPI por eixo em jogos e apps através do driver Raw Accel (instalado à parte pelo utilizador).
/// Só altera a sensibilidade X e a proporção Y/X do settings.json; o resto da configuração fica igual.
/// </summary>
public sealed class RawAccel
{
    // Nomes dos campos do Raw Accel 1.7.1 (wrapper.cpp).
    public const string DpiKey = "Output DPI";
    public const string RatioKey = "Y/X output DPI ratio (vertical sens multiplier)";
    public const string SpeedKey = "Input speed calculation parameters";
    public const string SmoothKey = "Time in ms after which an output is weighted at half its original value.";
    public const double MaxSmoothMs = 20;
    public const string SnapKey = "Degrees of angle snapping";
    public const double MaxSnapDegrees = 45;
    private const string Backup = "settings.godal-backup.json";

    private readonly string _dir;
    public RawAccel(string dir) => _dir = dir;

    private string Settings => Path.Combine(_dir, "settings.json");
    private string Writer => Path.Combine(_dir, "writer.exe");

    /// <summary>Driver: saída = entrada × (Output DPI / 1000); o Y leva ainda a proporção Y/X. Logo X = sx e Y = sy.</summary>
    public static string SetScale(string json, double sx, double sy, double smoothMs = 0, double snapDegrees = 0)
    {
        if (!(snapDegrees >= 0 && snapDegrees <= MaxSnapDegrees)) throw new ArgumentOutOfRangeException(nameof(snapDegrees), $"Angle snapping entre 0 e {MaxSnapDegrees} graus.");
        if (!(sx > 0 && sy > 0 && double.IsFinite(sx) && double.IsFinite(sy))) throw new ArgumentOutOfRangeException(nameof(sx));
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("settings.json inválido.");
        if (!(smoothMs >= 0 && smoothMs <= MaxSmoothMs)) throw new ArgumentOutOfRangeException(nameof(smoothMs), $"Suavização entre 0 e {MaxSmoothMs} ms.");
        var configs = new List<JsonNode?> { root["defaultDeviceConfig"] };
        if (root["devices"] is JsonArray devices) configs.AddRange(devices.Select(d => d?["config"]));
        if (configs.OfType<JsonObject>().Any(c => c.Any(p => p.Key.StartsWith("DPI") && p.Value?.GetValue<double>() != 0)))
            throw new InvalidDataException("No Raw Accel, ponha o DPI do dispositivo em 0 (a normalização mudaria as contas).");
        if (root["profiles"] is not JsonArray profiles || profiles.Count == 0)
            throw new InvalidDataException("settings.json sem perfis. Abra o Raw Accel e carregue em Apply.");
        foreach (var node in profiles)
        {
            if (node is not JsonObject p || !p.ContainsKey(DpiKey) || !p.ContainsKey(RatioKey) || p[SpeedKey] is not JsonObject speed || !speed.ContainsKey(SmoothKey))
                throw new InvalidDataException("Versão do Raw Accel não suportada (use a 1.7.1 incluída).");
            // O driver tem um único ângulo por perfil: vale para X e Y.
            if (snapDegrees > 0 || p.ContainsKey(SnapKey)) p[SnapKey] = snapDegrees;
            p[DpiKey] = 1000 * sx;
            speed[SmoothKey] = smoothMs;
            p[RatioKey] = sy / sx;
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Instala ou remove o driver (pede administrador; só tem efeito depois de reiniciar).</summary>
    public void Driver(bool install)
    {
        var exe = Path.Combine(_dir, install ? "installer.exe" : "uninstaller.exe");
        if (!File.Exists(exe)) throw new FileNotFoundException("Não encontrei " + exe);
        using var p = Process.Start(new ProcessStartInfo(exe) { WorkingDirectory = _dir, UseShellExecute = true, Verb = "runas" });
    }

    private void CheckInstall()
    {
        // Sem settings.json, o writer.exe cria um com os valores por omissão (mostra um aviso: carregar em OK).
        if (File.Exists(Writer) && !File.Exists(Settings))
            try { Run(); } catch (InvalidOperationException) { }
        if (!File.Exists(Writer) || !File.Exists(Settings))
            throw new FileNotFoundException("Indique a pasta do Raw Accel (com writer.exe e settings.json).");
    }

    public void Apply(double sx, double sy, double smoothMs = 0, double snapDegrees = 0)
    {
        CheckInstall();
        var backup = Path.Combine(_dir, Backup);
        var original = File.ReadAllText(Settings);
        var changed = SetScale(original, sx, sy, smoothMs, snapDegrees);
        if (!File.Exists(backup)) File.WriteAllText(backup, original);
        File.WriteAllText(Settings, changed);
        try { Run(); }
        catch { File.WriteAllText(Settings, original); throw; }
    }

    /// <summary>Envia de novo a configuração atual (o driver perde-a quando o PC desliga).</summary>
    public void Reapply() { CheckInstall(); Run(); }

    public bool Restore()
    {
        var backup = Path.Combine(_dir, Backup);
        if (!File.Exists(backup)) return false;
        File.Copy(backup, Settings, true);
        Run();
        File.Delete(backup);
        return true;
    }

    private void Run()
    {
        using var p = Process.Start(new ProcessStartInfo(Writer, "settings.json") { WorkingDirectory = _dir, UseShellExecute = false })!;
        if (!p.WaitForExit(60000)) { p.Kill(); throw new TimeoutException("writer.exe não respondeu."); }
        if (p.ExitCode != 0) throw new InvalidOperationException($"writer.exe falhou (código {p.ExitCode}). O driver está instalado e o PC foi reiniciado?");
    }
}
