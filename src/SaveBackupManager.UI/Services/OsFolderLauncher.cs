using System.Diagnostics;

namespace SaveBackupManager.UI.Services;

public sealed class OsFolderLauncher : IFolderLauncher
{
    public bool OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var targetDir = File.Exists(path) ? Path.GetDirectoryName(path) : path;
        if (string.IsNullOrWhiteSpace(targetDir) || !Directory.Exists(targetDir))
        {
            return false;
        }

        try
        {
            var startInfo = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("explorer.exe", $"\"{targetDir}\"") { UseShellExecute = true }
                : new ProcessStartInfo(targetDir) { UseShellExecute = true };

            Process.Start(startInfo);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
