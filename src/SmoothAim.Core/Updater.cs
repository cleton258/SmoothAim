using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;

namespace SmoothAim.Core;

public sealed record Release(Version Version, string ExeUrl, string Sha256);

public static class Updater
{
    public static Release? Parse(string json, Version current)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!Version.TryParse(r.GetProperty("tag_name").GetString()!.TrimStart('v'), out var v) || v <= current) return null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != "SmoothAim.exe") continue;
                var digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (digest is null || !digest.StartsWith("sha256:")) return null;   // sem hash não se instala
                return new Release(v, a.GetProperty("browser_download_url").GetString()!, digest[7..]);
            }
            return null;
        }
        catch (Exception) { return null; }
    }

    public static bool HashMatches(byte[] data, string hex) =>
        Convert.ToHexString(SHA256.HashData(data)).Equals(hex, StringComparison.OrdinalIgnoreCase);

    // Devolve true se o exe foi substituído.
    public static async Task<bool> TryUpdateAsync(string repo, Version current, string exe)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("SmoothAim");
            var rel = Parse(await http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest"), current);
            if (rel is null) return false;
            var data = await http.GetByteArrayAsync(rel.ExeUrl);
            if (!HashMatches(data, rel.Sha256)) return false;
            Replace(exe, data);
            return true;
        }
        catch (Exception) { return false; }
    }

    public static void Replace(string exe, byte[] data)
    {
        File.WriteAllBytes(exe + ".new", data);
        File.Move(exe, exe + ".old", true);
        try { File.Move(exe + ".new", exe); }
        catch { File.Move(exe + ".old", exe); throw; }
    }
}
