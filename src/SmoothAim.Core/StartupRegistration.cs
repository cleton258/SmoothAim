using Microsoft.Win32;

namespace SmoothAim.Core;

public interface IStartupRegistration
{
    bool IsEnabled();
    void SetEnabled(bool enabled, string exePath);
}

/// <summary>Iniciar com o Windows: HKCU\...\Run (não requer administrador).</summary>
public sealed class RegistryStartupRegistration : IStartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "SmoothAim";

    public bool IsEnabled()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var k = Registry.CurrentUser.OpenSubKey(RunKey, false);
        return k?.GetValue(ValueName) is string;
    }

    public void SetEnabled(bool enabled, string exePath)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(ValueName, $"\"{exePath}\" --minimized");
        else k.DeleteValue(ValueName, false);
    }
}
