using Microsoft.Win32;

namespace TokenGauge.Core;

public sealed record TraeDeviceInfo(string Model, string Manufacturer, string OsName, string OsVersion, string CpuBrand)
{
    public static TraeDeviceInfo Current()
    {
        var model = ReadWindowsValue("SystemProductName") ?? Environment.MachineName;
        var manufacturer = ReadWindowsValue("SystemManufacturer") ?? "Microsoft";
        var cpu = ReadWindowsValue("ProcessorNameString", @"HARDWARE\DESCRIPTION\System\CentralProcessor\0") ?? "";
        return new(model, manufacturer, "windows", ReadWindowsOsVersion(), cpu);
    }

    private static string ReadWindowsOsVersion()
    {
        var fallback = Environment.OSVersion.VersionString;
        if (!OperatingSystem.IsWindows()) return fallback;
        var product = ReadWindowsValue("ProductName", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        if (product is null) return fallback;
        var version = Environment.OSVersion.Version;
        if (version.Build >= 22000 && product.StartsWith("Windows 10 ", StringComparison.OrdinalIgnoreCase))
            return "Windows 11" + product["Windows 10".Length..];
        return product;
    }

    private static string? ReadWindowsValue(string name, string subKey = @"HARDWARE\DESCRIPTION\System\BIOS")
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
            var value = key?.GetValue(name) as string;
            return string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ? null : value.Trim();
        }
        catch (Exception) when (OperatingSystem.IsWindows())
        {
            return null;
        }
    }
}
