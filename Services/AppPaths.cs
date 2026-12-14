using System.IO;

namespace TaskbarTimeline.Services;

/// <summary>
/// Resolves portable storage directories (config/ and logs/) alongside the executable.
/// </summary>
public static class AppPaths
{
    public static string BaseDirectory
    {
        get
        {
            string? processDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDir))
            {
                return processDir;
            }

            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    public static string ConfigDirectory => Path.Combine(BaseDirectory, "config");
    public static string LogsDirectory => Path.Combine(BaseDirectory, "logs");

    public static string ConfigFilePath => Path.Combine(ConfigDirectory, "config.json");
    public static string CacheFilePath => Path.Combine(ConfigDirectory, "cache.json");
    public static string ErrorLogPath => Path.Combine(LogsDirectory, "error.log");

    public static void EnsureDirectories()
    {
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
