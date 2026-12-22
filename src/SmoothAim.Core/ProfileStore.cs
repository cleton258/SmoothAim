using System.Text.Json;

namespace SmoothAim.Core;

/// <summary>Perfis e definições actuais em JSON (um ficheiro por perfil).</summary>
public sealed class ProfileStore
{
    private readonly string _dir;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public ProfileStore(string directory) { _dir = directory; }

    public static string SanitizeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? "").Trim().Where(c => !invalid.Contains(c) && c != '.').ToArray());
        if (cleaned.Length > 64) cleaned = cleaned[..64];
        return cleaned.Length == 0 ? "Default" : cleaned;
    }

    private string PathFor(string name) => Path.Combine(_dir, SanitizeName(name) + ".json");

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(_dir);
        var s = settings.Normalized();
        s.Name = SanitizeName(s.Name);
        var tmp = PathFor(s.Name) + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, PathFor(s.Name), overwrite: true);   // escrita atómica
    }

    /// <summary>Devolve null se não existir ou se o JSON estiver inválido (nunca lança por ficheiro corrompido).</summary>
    public AppSettings? Load(string name)
    {
        var p = PathFor(name);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(p))?.Normalized(); }
        catch (JsonException) { return null; }
    }

    public IReadOnlyList<string> List()
    {
        if (!Directory.Exists(_dir)) return Array.Empty<string>();
        return Directory.GetFiles(_dir, "*.json").Select(Path.GetFileNameWithoutExtension).Where(n => n != null)
            .Select(n => n!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public bool Delete(string name)
    {
        var p = PathFor(name);
        if (!File.Exists(p)) return false;
        File.Delete(p);
        return true;
    }
}
