using System.Text.Json.Serialization;

namespace GlassShell.Models;

public sealed class AppConfig
{
    [JsonPropertyName("general")]
    public GeneralSettings General { get; set; } = new();

    [JsonPropertyName("appearance")]
    public AppearanceSettings Appearance { get; set; } = new();

    [JsonPropertyName("dock")]
    public DockSettings Dock { get; set; } = new();

    [JsonPropertyName("pinnedApps")]
    public List<PinnedAppConfig> PinnedApps { get; set; } = new();

    public AppConfig Clone()
    {
        return new AppConfig
        {
            General = new GeneralSettings
            {
                HideWindowsTaskbar = General.HideWindowsTaskbar,
                ReserveTopBarWorkArea = General.ReserveTopBarWorkArea,
                LaunchAtStartup = General.LaunchAtStartup,
                Use24HourClock = General.Use24HourClock,
                ClockLocale = General.ClockLocale,
                ShowNotificationCenterButton = General.ShowNotificationCenterButton,
                ShowBatteryWhenDesktop = General.ShowBatteryWhenDesktop,
                ShowInlineTrayIcons = General.ShowInlineTrayIcons,
                AutoHideOnMaximize = General.AutoHideOnMaximize
            },
            Appearance = new AppearanceSettings
            {
                Theme = Appearance.Theme,
                GlassOpacity = Appearance.GlassOpacity,
                TopBarGlassOpacity = Appearance.TopBarGlassOpacity,
                BorderOpacity = Appearance.BorderOpacity,
                DockCornerRadius = Appearance.DockCornerRadius,
                DockBottomMargin = Appearance.DockBottomMargin,
                TopBarHeight = Appearance.TopBarHeight,
                EnableBackdropBlur = Appearance.EnableBackdropBlur,
                BlurMode = Appearance.BlurMode,
                BlurStrength = Appearance.BlurStrength
            },
            Dock = new DockSettings
            {
                IconSize = Dock.IconSize,
                IconSpacing = Dock.IconSpacing,
                MagnificationEnabled = Dock.MagnificationEnabled,
                MagnificationScale = Dock.MagnificationScale,
                MagnificationRadius = Dock.MagnificationRadius,
                BounceOnLaunch = Dock.BounceOnLaunch,
                ShowRunningUnpinnedApps = Dock.ShowRunningUnpinnedApps,
                ShowRecycleBin = Dock.ShowRecycleBin,
                ShowHoverWindowPreview = Dock.ShowHoverWindowPreview
            },
            PinnedApps = PinnedApps.Select(p => new PinnedAppConfig
            {
                Id = p.Id,
                Name = p.Name,
                Target = p.Target,
                FallbackTarget = p.FallbackTarget,
                Arguments = p.Arguments,
                IconPath = p.IconPath,
                ProcessNames = new List<string>(p.ProcessNames),
                WindowClass = p.WindowClass
            }).ToList()
        };
    }

    public static AppConfig CreateDefault() => new()
    {
        PinnedApps = new List<PinnedAppConfig>
        {
            new()
            {
                Id = "file-explorer",
                Name = "File Explorer",
                Target = "explorer.exe",
                FallbackTarget = @"C:\Windows\explorer.exe",
                ProcessNames = new List<string> { "explorer" },
                WindowClass = "CabinetWClass"
            },
            new()
            {
                Id = "whatsapp",
                Name = "WhatsApp",
                Target = @"shell:AppsFolder\5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App",
                ProcessNames = new List<string> { "WhatsApp", "WhatsApp.Root" }
            },
            new()
            {
                Id = "microsoft-edge",
                Name = "Microsoft Edge",
                Target = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                FallbackTarget = @"shell:AppsFolder\MSEdge",
                ProcessNames = new List<string> { "msedge" }
            },
            new()
            {
                Id = "discord",
                Name = "Discord",
                Target = @"%LOCALAPPDATA%\Discord\Update.exe",
                FallbackTarget = @"shell:AppsFolder\com.squirrel.Discord.Discord",
                Arguments = "--processStart Discord.exe",
                IconPath = @"%LOCALAPPDATA%\Discord\app.ico",
                ProcessNames = new List<string> { "Discord" }
            },
            new()
            {
                Id = "steam",
                Name = "Steam",
                Target = @"C:\Program Files (x86)\Steam\steam.exe",
                ProcessNames = new List<string> { "steam", "steamwebhelper" }
            },
            new()
            {
                Id = "cyberspace",
                Name = "Cyberspace",
                Target = @"C:\Program Files\CyberSpace\CyberSpace.exe",
                FallbackTarget = @"shell:AppsFolder\com.cyberspace.app",
                ProcessNames = new List<string> { "CyberSpace" }
            },
            new()
            {
                Id = "spotify",
                Name = "Spotify",
                Target = @"%APPDATA%\Spotify\Spotify.exe",
                ProcessNames = new List<string> { "Spotify" }
            }
        }
    };
}

public sealed class GeneralSettings
{
    [JsonPropertyName("hideWindowsTaskbar")]
    public bool HideWindowsTaskbar { get; set; } = true;

    [JsonPropertyName("reserveTopBarWorkArea")]
    public bool ReserveTopBarWorkArea { get; set; } = true;

    [JsonPropertyName("launchAtStartup")]
    public bool LaunchAtStartup { get; set; } = false;

    [JsonPropertyName("use24HourClock")]
    public bool Use24HourClock { get; set; } = true;

    [JsonPropertyName("clockLocale")]
    public string ClockLocale { get; set; } = "id-ID";

    [JsonPropertyName("showNotificationCenterButton")]
    public bool ShowNotificationCenterButton { get; set; } = true;

    [JsonPropertyName("showBatteryWhenDesktop")]
    public bool ShowBatteryWhenDesktop { get; set; } = false;

    [JsonPropertyName("showInlineTrayIcons")]
    public bool ShowInlineTrayIcons { get; set; } = true;

    [JsonPropertyName("autoHideOnMaximize")]
    public bool AutoHideOnMaximize { get; set; } = true;
}

public sealed class AppearanceSettings
{
    [JsonPropertyName("theme")]
    public string Theme { get; set; } = "light";

    [JsonPropertyName("glassOpacity")]
    public double GlassOpacity { get; set; } = 0.26;

    [JsonPropertyName("topBarGlassOpacity")]
    public double TopBarGlassOpacity { get; set; } = 0.28;

    [JsonPropertyName("borderOpacity")]
    public double BorderOpacity { get; set; } = 0.56;

    [JsonPropertyName("dockCornerRadius")]
    public double DockCornerRadius { get; set; } = 20;

    [JsonPropertyName("dockBottomMargin")]
    public double DockBottomMargin { get; set; } = 12;

    [JsonPropertyName("topBarHeight")]
    public double TopBarHeight { get; set; } = 28;

    [JsonPropertyName("enableBackdropBlur")]
    public bool EnableBackdropBlur { get; set; } = true;

    [JsonPropertyName("blurMode")]
    public string BlurMode { get; set; } = "overlap";

    [JsonPropertyName("blurStrength")]
    public double BlurStrength { get; set; } = 0.60;

    [JsonIgnore]
    public string NormalizedBlurMode
    {
        get
        {
            if (string.IsNullOrWhiteSpace(BlurMode))
                return EnableBackdropBlur ? "overlap" : "off";

            return BlurMode.Trim().ToLowerInvariant() switch
            {
                "always" => "always",
                "off" => "off",
                _ => "overlap"
            };
        }
    }

    [JsonIgnore]
    public double ClampedBlurStrength => Math.Clamp(BlurStrength <= 0 ? 0.60 : BlurStrength, 0.25, 1.00);

    [JsonIgnore]
    public bool IsDarkTheme => string.Equals(Theme, "dark", StringComparison.OrdinalIgnoreCase);
}

public sealed class DockSettings
{
    [JsonPropertyName("iconSize")]
    public double IconSize { get; set; } = 46;

    [JsonPropertyName("iconSpacing")]
    public double IconSpacing { get; set; } = 8;

    [JsonPropertyName("magnificationEnabled")]
    public bool MagnificationEnabled { get; set; } = true;

    [JsonPropertyName("magnificationScale")]
    public double MagnificationScale { get; set; } = 1.55;

    [JsonPropertyName("magnificationRadius")]
    public double MagnificationRadius { get; set; } = 140;

    [JsonPropertyName("bounceOnLaunch")]
    public bool BounceOnLaunch { get; set; } = true;

    [JsonPropertyName("showRunningUnpinnedApps")]
    public bool ShowRunningUnpinnedApps { get; set; } = true;

    [JsonPropertyName("showRecycleBin")]
    public bool ShowRecycleBin { get; set; } = true;

    [JsonPropertyName("showHoverWindowPreview")]
    public bool ShowHoverWindowPreview { get; set; } = true;
}

public sealed class PinnedAppConfig
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("target")]
    public string Target { get; set; } = string.Empty;

    [JsonPropertyName("fallbackTarget")]
    public string FallbackTarget { get; set; } = string.Empty;

    [JsonPropertyName("arguments")]
    public string Arguments { get; set; } = string.Empty;

    [JsonPropertyName("iconPath")]
    public string IconPath { get; set; } = string.Empty;

    [JsonPropertyName("processNames")]
    public List<string> ProcessNames { get; set; } = new();

    [JsonPropertyName("windowClass")]
    public string WindowClass { get; set; } = string.Empty;
}
