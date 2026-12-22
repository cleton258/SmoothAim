using System.IO;
namespace SmoothAim.App;

internal static class AppPaths
{
    public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SmoothAim");
    public static string Profiles => Path.Combine(Root, "profiles");
    public static string Backups => Path.Combine(Root, "backups");
    public static string State => Path.Combine(Root, "state");
    public static string Log => Path.Combine(Root, "smoothaim.log");
}
