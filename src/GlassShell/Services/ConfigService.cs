using System.IO;
using System.Text.Json;
using System.Windows;
using GlassShell.Models;

namespace GlassShell.Services;

public sealed class ConfigService : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly string _configPath;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _debounceCts;
    private DateTime _suppressWatcherUntilUtc = DateTime.MinValue;
    private readonly object _syncLock = new();

    public string ConfigPath => _configPath;
    public AppConfig Current { get; private set; } = new();

    public event Action<AppConfig>? ConfigChanged;

    public ConfigService(string? configPath = null)
    {
        _configPath = configPath ?? Path.Combine(AppContext.BaseDirectory, "config.json");
        Load();
        StartWatching();
    }

    public void Load()
    {
        lock (_syncLock)
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    Current = AppConfig.CreateDefault();
                    SaveInternal(Current, suppressWatcher: false);
                }
                else
                {
                    string json = File.ReadAllText(_configPath);
                    var loaded = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                    Current = loaded ?? AppConfig.CreateDefault();
                }

                Normalize(Current);
            }
            catch
            {
                Current = AppConfig.CreateDefault();
            }
        }
    }

    public void Save(AppConfig updated, bool syncStartupRegistry = true)
    {
        lock (_syncLock)
        {
            Normalize(updated);
            Current = updated;
            SaveInternal(updated, suppressWatcher: true);

            if (syncStartupRegistry)
            {
                StartupService.SetEnabled(updated.General.LaunchAtStartup);
            }
        }

        ConfigChanged?.Invoke(Current);
    }

    public void ReloadAndNotify()
    {
        Load();
        ConfigChanged?.Invoke(Current);
    }

    private void SaveInternal(AppConfig config, bool suppressWatcher)
    {
        if (suppressWatcher)
            _suppressWatcherUntilUtc = DateTime.UtcNow.AddMilliseconds(900);

        string? dir = Path.GetDirectoryName(_configPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(_configPath, json);
    }

    private static void Normalize(AppConfig cfg)
    {
        cfg.Appearance.GlassOpacity = Math.Clamp(cfg.Appearance.GlassOpacity, 0.04, 0.85);
        cfg.Appearance.TopBarGlassOpacity = Math.Clamp(cfg.Appearance.TopBarGlassOpacity, 0.04, 0.85);
        cfg.Appearance.BorderOpacity = Math.Clamp(cfg.Appearance.BorderOpacity, 0.10, 0.95);
        cfg.Appearance.DockCornerRadius = Math.Clamp(cfg.Appearance.DockCornerRadius, 8, 32);
        cfg.Appearance.DockBottomMargin = Math.Clamp(cfg.Appearance.DockBottomMargin, 4, 48);
        cfg.Appearance.TopBarHeight = Math.Clamp(cfg.Appearance.TopBarHeight, 24, 44);
        if (string.IsNullOrWhiteSpace(cfg.Appearance.Theme))
            cfg.Appearance.Theme = "light";

        cfg.Appearance.BlurMode = cfg.Appearance.NormalizedBlurMode;
        cfg.Appearance.BlurStrength = cfg.Appearance.ClampedBlurStrength;
        cfg.Appearance.EnableBackdropBlur = !string.Equals(cfg.Appearance.BlurMode, "off", StringComparison.OrdinalIgnoreCase);

        cfg.Dock.IconSize = Math.Clamp(cfg.Dock.IconSize, 30, 72);
        cfg.Dock.IconSpacing = Math.Clamp(cfg.Dock.IconSpacing, 2, 20);
        cfg.Dock.MagnificationScale = Math.Clamp(cfg.Dock.MagnificationScale, 1.0, 2.2);
        cfg.Dock.MagnificationRadius = Math.Clamp(cfg.Dock.MagnificationRadius, 60, 260);
    }

    private void StartWatching()
    {
        try
        {
            string? dir = Path.GetDirectoryName(_configPath);
            string file = Path.GetFileName(_configPath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            _watcher = new FileSystemWatcher(dir, file)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            _watcher.Changed += OnFileEvent;
            _watcher.Created += OnFileEvent;
            _watcher.Renamed += OnFileEvent;
        }
        catch
        {
            // Ignore watcher issues cleanly
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (DateTime.UtcNow < _suppressWatcherUntilUtc)
            return;

        _debounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _debounceCts = cts;

        Task.Delay(320, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (DateTime.UtcNow < _suppressWatcherUntilUtc) return;
                Load();
                ConfigChanged?.Invoke(Current);
            });
        }, TaskScheduler.Default);
    }

    public void Dispose()
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }
    }
}
