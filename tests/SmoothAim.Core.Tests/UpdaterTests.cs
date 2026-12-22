using System;
using System.IO;
using SmoothAim.Core;
using Xunit;

public class UpdaterTests
{
    private const string Json = "{\"tag_name\":\"v1.0.5\",\"assets\":[{\"name\":\"SmoothAim.exe\",\"browser_download_url\":\"u\",\"digest\":\"sha256:ab\"}]}";

    [Fact]
    public void OnlyNewerVersionsAreAccepted()
    {
        Assert.NotNull(Updater.Parse(Json, new Version(1, 0, 4)));
        Assert.Null(Updater.Parse(Json, new Version(1, 0, 5)));
        Assert.Null(Updater.Parse("lixo", new Version(1, 0, 0)));
        Assert.Null(Updater.Parse(Json.Replace("digest", "x"), new Version(1, 0, 0)));
    }

    [Fact]
    public void WrongHashIsRejected() => Assert.False(Updater.HashMatches(new byte[] { 1 }, "ab"));

    [Fact]
    public void ReplaceKeepsOldCopy()
    {
        var exe = Path.GetTempFileName();
        File.WriteAllText(exe, "velho");
        Updater.Replace(exe, new byte[] { 65 });
        Assert.Equal("A", File.ReadAllText(exe));
        Assert.Equal("velho", File.ReadAllText(exe + ".old"));
        File.Delete(exe); File.Delete(exe + ".old");
    }
}
