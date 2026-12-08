using System.Diagnostics;
using Microsoft.Win32;

namespace TokenGauge;

public interface IInstallerLauncher
{
    void LaunchInstaller(string installerPath);
    void OpenFolder(string folderPath);
}

public sealed class InstallerLauncher : IInstallerLauncher
{
    public void LaunchInstaller(string installerPath)
    {
        if (string.IsNullOrWhiteSpace(installerPath))
            throw new ArgumentException("安装包路径不能为空。", nameof(installerPath));

        var fullPath = Path.GetFullPath(installerPath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("未找到已验证的安装包文件。", fullPath);
        if (!fullPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("只允许启动 .exe 安装程序。");

        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? "",
            UseShellExecute = false,
            Arguments = BuildInstallerArguments(
                Path.Combine(AppContext.BaseDirectory, "TokenGauge.exe"),
                ReadRegisteredInstallDirectory())
        };
        using var installer = Process.Start(startInfo);
        if (installer is null)
            throw new InvalidOperationException("未能启动安装向导进程。");
    }

    private static string? ReadRegisteredInstallDirectory()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\TokenGauge");
        return key?.GetValue("InstallDir") as string;
    }

    internal static string BuildInstallerArguments(string appExecutablePath, string? registeredInstallDirectory)
    {
        var appDirectory = Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(Path.GetFullPath(appExecutablePath))!);
        if (!string.IsNullOrWhiteSpace(registeredInstallDirectory) &&
            Path.IsPathFullyQualified(registeredInstallDirectory) &&
            string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registeredInstallDirectory)),
                appDirectory, StringComparison.OrdinalIgnoreCase))
            return "";

        // NSIS 要求 /D= 为末尾参数，目录中有空格时也不能加引号。
        return "/PORTABLE=1 /D=" + appDirectory;
    }

    public void OpenFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath)) return;
        var fullPath = Path.GetFullPath(folderPath);
        Directory.CreateDirectory(fullPath);
        var startInfo = new ProcessStartInfo
        {
            FileName = "explorer.exe",
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(fullPath);
        Process.Start(startInfo);
    }
}
