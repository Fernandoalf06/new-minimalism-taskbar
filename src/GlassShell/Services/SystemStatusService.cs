using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows.Threading;
using GlassShell.Models;
using GlassShell.Win32Interop;

namespace GlassShell.Services;

public enum NetworkConnectionKind
{
    Disconnected,
    WiFi,
    Ethernet
}

public sealed class SystemStatusService : IDisposable
{
    private readonly ConfigService _configService;
    private readonly CoreAudioHelper _audioHelper;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _hardwareTimer;

    public string ClockText { get; private set; } = string.Empty;
    public NetworkConnectionKind NetworkKind { get; private set; }
    public string NetworkDescription { get; private set; } = "Disconnected";
    public int VolumePercent { get; private set; }
    public bool IsMuted { get; private set; }
    public bool AudioAvailable => _audioHelper.IsAvailable;
    public bool HasBattery { get; private set; }
    public int BatteryPercent { get; private set; } = 100;
    public bool IsCharging { get; private set; }

    public event Action? StatusChanged;

    public SystemStatusService(ConfigService configService, CoreAudioHelper audioHelper)
    {
        _configService = configService;
        _audioHelper = audioHelper;

        UpdateClock();
        UpdateHardwareStatus();

        _clockTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _clockTimer.Tick += (_, _) =>
        {
            string prev = ClockText;
            UpdateClock();
            if (prev != ClockText)
                StatusChanged?.Invoke();
        };
        _clockTimer.Start();

        _hardwareTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _hardwareTimer.Tick += (_, _) =>
        {
            UpdateHardwareStatus();
            StatusChanged?.Invoke();
        };
        _hardwareTimer.Start();
    }

    public void RefreshAll()
    {
        UpdateClock();
        UpdateHardwareStatus();
        StatusChanged?.Invoke();
    }

    public void SetVolume(int percent)
    {
        int clamped = Math.Clamp(percent, 0, 100);
        _audioHelper.SetVolumePercent(clamped);
        if (clamped > 0 && IsMuted)
            _audioHelper.SetMute(false);

        VolumePercent = _audioHelper.GetVolumePercent();
        IsMuted = _audioHelper.GetMute();
        StatusChanged?.Invoke();
    }

    public void AdjustVolume(int delta)
    {
        SetVolume(VolumePercent + delta);
    }

    public void ToggleMute()
    {
        _audioHelper.SetMute(!IsMuted);
        IsMuted = _audioHelper.GetMute();
        StatusChanged?.Invoke();
    }

    private void UpdateClock()
    {
        var general = _configService.Current.General;
        CultureInfo culture;
        try
        {
            culture = CultureInfo.GetCultureInfo(string.IsNullOrWhiteSpace(general.ClockLocale) ? "id-ID" : general.ClockLocale);
        }
        catch
        {
            culture = CultureInfo.CurrentCulture;
        }

        string format = general.Use24HourClock ? "ddd, d MMM  HH\\:mm" : "ddd, d MMM  hh\\:mm tt";
        ClockText = DateTime.Now.ToString(format, culture);
    }

    private void UpdateHardwareStatus()
    {
        UpdateNetwork();
        UpdateAudio();
        UpdateBattery();
    }

    private void UpdateNetwork()
    {
        try
        {
            var interfaces = NetworkInterface.GetAllNetworkInterfaces();
            NetworkInterface? wifi = null;
            NetworkInterface? ethernet = null;

            foreach (var nic in interfaces)
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    nic.NetworkInterfaceType == NetworkInterfaceType.Tunnel)
                    continue;

                string desc = nic.Description ?? string.Empty;
                if (desc.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Virtual", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("WSL", StringComparison.OrdinalIgnoreCase) ||
                    desc.Contains("Loopback", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 && wifi == null)
                    wifi = nic;
                else if ((nic.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                          nic.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) && ethernet == null)
                    ethernet = nic;
            }

            if (wifi != null)
            {
                NetworkKind = NetworkConnectionKind.WiFi;
                NetworkDescription = $"Wi-Fi Connected ({wifi.Name})";
            }
            else if (ethernet != null)
            {
                NetworkKind = NetworkConnectionKind.Ethernet;
                NetworkDescription = $"Ethernet Connected ({ethernet.Name})";
            }
            else
            {
                NetworkKind = NetworkConnectionKind.Disconnected;
                NetworkDescription = "No Internet Connection";
            }
        }
        catch
        {
            NetworkKind = NetworkConnectionKind.Disconnected;
            NetworkDescription = "Network Unavailable";
        }
    }

    private void UpdateAudio()
    {
        if (_audioHelper.IsAvailable)
        {
            VolumePercent = _audioHelper.GetVolumePercent();
            IsMuted = _audioHelper.GetMute();
        }
    }

    private void UpdateBattery()
    {
        try
        {
            if (NativeMethods.GetSystemPowerStatus(out var status))
            {
                // BatteryFlag 128 = No system battery, 255 = Unknown
                HasBattery = status.BatteryFlag != 128 && status.BatteryFlag != 255;
                BatteryPercent = status.BatteryLifePercent <= 100 ? status.BatteryLifePercent : 100;
                IsCharging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
            }
        }
        catch
        {
            HasBattery = false;
        }
    }

    public void Dispose()
    {
        _clockTimer.Stop();
        _hardwareTimer.Stop();
    }
}
