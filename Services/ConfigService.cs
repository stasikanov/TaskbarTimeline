using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TaskbarTimeline.Models;

namespace TaskbarTimeline.Services;

/// <summary>
/// Loads, saves, normalizes, and hot-reloads <see cref="AppConfig"/> from config.json.
/// </summary>
public sealed class ConfigService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new MonitorDisplayModeJsonConverter(),
            new TickAlignmentJsonConverter(),
            new IdleOverlapPriorityJsonConverter(),
            new JsonStringEnumConverter()
        }
    };

    private readonly object _syncRoot = new();
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer _debounceTimer;
    private DateTime _suppressWatcherUntilUtc = DateTime.MinValue;
    private bool _disposed;

    public string ConfigDirectory { get; }
    public string ConfigFilePath { get; }
    public AppConfig CurrentConfig { get; private set; } = AppConfig.CreateDefault();

    public event EventHandler<AppConfig>? ConfigChanged;

    public ConfigService(string? configDirectoryOverride = null, bool enableFileWatcher = true)
    {
        ConfigDirectory = string.IsNullOrWhiteSpace(configDirectoryOverride)
            ? AppPaths.ConfigDirectory
            : configDirectoryOverride;

        Directory.CreateDirectory(ConfigDirectory);
        ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");

        _debounceTimer = new System.Threading.Timer(_ => OnDebounceElapsed(), null, Timeout.Infinite, Timeout.Infinite);

        if (enableFileWatcher)
        {
            _watcher = new FileSystemWatcher(ConfigDirectory, "config.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size
            };
            _watcher.Changed += OnWatcherEvent;
            _watcher.Created += OnWatcherEvent;
            _watcher.Renamed += OnWatcherEvent;
            _watcher.EnableRaisingEvents = true;
        }
    }

    /// <summary>
    /// Loads config.json, creating a default file if missing, or backing up corrupt JSON to config.json.bak.
    /// </summary>
    public AppConfig Load()
    {
        lock (_syncRoot)
        {
            if (!File.Exists(ConfigFilePath))
            {
                AppConfig defaults = AppConfig.CreateDefault();
                SaveInternal(defaults);
                CurrentConfig = defaults;
                return defaults.Clone();
            }

            try
            {
                string json = ReadAllTextWithRetry(ConfigFilePath);
                AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (parsed is null)
                {
                    throw new JsonException("Deserialized configuration was null.");
                }

                parsed.Normalize();
                CurrentConfig = parsed;
                return parsed.Clone();
            }
            catch (Exception)
            {
                BackupCorruptConfig();
                AppConfig fallback = AppConfig.CreateDefault();
                SaveInternal(fallback);
                CurrentConfig = fallback;
                return fallback.Clone();
            }
        }
    }

    /// <summary>
    /// Normalizes and atomically saves the configuration to config.json.
    /// </summary>
    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        lock (_syncRoot)
        {
            AppConfig normalized = config.Clone();
            normalized.Normalize();
            SaveInternal(normalized);
            CurrentConfig = normalized;
        }
    }

    private void SaveInternal(AppConfig config)
    {
        Directory.CreateDirectory(ConfigDirectory);
        string json = JsonSerializer.Serialize(config, JsonOptions);
        string tempPath = ConfigFilePath + ".tmp";

        _suppressWatcherUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
        File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tempPath, ConfigFilePath, overwrite: true);
        _suppressWatcherUntilUtc = DateTime.UtcNow.AddMilliseconds(600);
    }

    private void BackupCorruptConfig()
    {
        try
        {
            if (!File.Exists(ConfigFilePath))
            {
                return;
            }

            string backupPath = ConfigFilePath + ".bak";
            File.Copy(ConfigFilePath, backupPath, overwrite: true);
        }
        catch
        {
            // Best-effort backup
        }
    }

    private void OnWatcherEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (DateTime.UtcNow <= _suppressWatcherUntilUtc)
        {
            return;
        }

        try
        {
            _debounceTimer.Change(250, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void OnDebounceElapsed()
    {
        if (_disposed || DateTime.UtcNow <= _suppressWatcherUntilUtc)
        {
            return;
        }

        AppConfig? reloaded = null;
        lock (_syncRoot)
        {
            if (!File.Exists(ConfigFilePath))
            {
                return;
            }

            try
            {
                string json = ReadAllTextWithRetry(ConfigFilePath);
                AppConfig? parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (parsed is null)
                {
                    return;
                }

                parsed.Normalize();
                CurrentConfig = parsed;
                reloaded = parsed.Clone();
            }
            catch
            {
                return;
            }
        }

        if (reloaded is not null)
        {
            ConfigChanged?.Invoke(this, reloaded);
        }
    }

    private static string ReadAllTextWithRetry(string path)
    {
        const int maxAttempts = 6;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                return reader.ReadToEnd();
            }
            catch (IOException) when (attempt < maxAttempts - 1)
            {
                Thread.Sleep(50);
            }
        }

        using var finalStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var finalReader = new StreamReader(finalStream, Encoding.UTF8);
        return finalReader.ReadToEnd();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnWatcherEvent;
            _watcher.Created -= OnWatcherEvent;
            _watcher.Renamed -= OnWatcherEvent;
            _watcher.Dispose();
        }
        _debounceTimer.Dispose();
    }
}
