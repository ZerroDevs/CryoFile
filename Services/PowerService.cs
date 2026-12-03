using System.Diagnostics;
using System.IO;

namespace CryoFile.Services;

/// <summary>
/// Handles system power actions such as initiating an immediate reboot.
/// </summary>
public sealed class PowerService
{
    /// <summary>
    /// Initiates an immediate Windows restart using shutdown.exe.
    /// </summary>
    public void RestartComputer()
    {
        string shutdownPath = Path.Combine(Environment.SystemDirectory, "shutdown.exe");

        var startInfo = new ProcessStartInfo
        {
            FileName = shutdownPath,
            Arguments = "/r /t 0",
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using Process? process = Process.Start(startInfo);
        if (process is null)
        {
            throw new InvalidOperationException("Failed to launch Windows shutdown utility.");
        }
    }
}
