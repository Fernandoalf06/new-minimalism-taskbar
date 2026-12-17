using System.Runtime.InteropServices;

namespace GlassShell.Win32Interop;

public sealed class CoreAudioHelper : IDisposable
{
    private const int ERender = 0;
    private const int ERoleMultimedia = 1;
    private const uint ClsctxAll = 23;
    private static readonly Guid IidIAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    private IAudioEndpointVolume? _endpointVolume;

    public bool IsAvailable { get; private set; }

    public CoreAudioHelper()
    {
        Initialize();
    }

    public void Initialize()
    {
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (type == null) return;

            var enumerator = Activator.CreateInstance(type) as IMMDeviceEnumerator;
            if (enumerator == null) return;

            try
            {
                int hr = enumerator.GetDefaultAudioEndpoint(ERender, ERoleMultimedia, out var device);
                if (hr == 0 && device != null)
                {
                    try
                    {
                        Guid iid = IidIAudioEndpointVolume;
                        hr = device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var volObj);
                        if (hr == 0 && volObj is IAudioEndpointVolume vol)
                        {
                            _endpointVolume = vol;
                            IsAvailable = true;
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(enumerator);
            }
        }
        catch
        {
            IsAvailable = false;
            _endpointVolume = null;
        }
    }

    public int GetVolumePercent()
    {
        if (_endpointVolume == null) return 0;
        try
        {
            _endpointVolume.GetMasterVolumeLevelScalar(out float level);
            return Math.Clamp((int)Math.Round(level * 100f), 0, 100);
        }
        catch
        {
            ReinitializeSafe();
            return 0;
        }
    }

    public void SetVolumePercent(int percent)
    {
        if (_endpointVolume == null) return;
        try
        {
            float scalar = Math.Clamp(percent, 0, 100) / 100f;
            Guid ctx = Guid.Empty;
            _endpointVolume.SetMasterVolumeLevelScalar(scalar, ref ctx);
        }
        catch
        {
            ReinitializeSafe();
        }
    }

    public bool GetMute()
    {
        if (_endpointVolume == null) return false;
        try
        {
            _endpointVolume.GetMute(out bool muted);
            return muted;
        }
        catch
        {
            ReinitializeSafe();
            return false;
        }
    }

    public void SetMute(bool mute)
    {
        if (_endpointVolume == null) return;
        try
        {
            Guid ctx = Guid.Empty;
            _endpointVolume.SetMute(mute, ref ctx);
        }
        catch
        {
            ReinitializeSafe();
        }
    }

    private void ReinitializeSafe()
    {
        ReleaseCom();
        Initialize();
    }

    private void ReleaseCom()
    {
        if (_endpointVolume != null)
        {
            try { Marshal.ReleaseComObject(_endpointVolume); } catch { }
            _endpointVolume = null;
        }
        IsAvailable = false;
    }

    public void Dispose() => ReleaseCom();

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);

        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);

        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr pClient);

        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig]
        int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);

        [PreserveSig]
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);

        [PreserveSig]
        int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig]
        int RegisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int UnregisterControlChangeNotify(IntPtr pNotify);

        [PreserveSig]
        int GetChannelCount(out uint pnChannelCount);

        [PreserveSig]
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMasterVolumeLevel(out float pfLevelDB);

        [PreserveSig]
        int GetMasterVolumeLevelScalar(out float pfLevel);

        [PreserveSig]
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);

        [PreserveSig]
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);

        [PreserveSig]
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);

        [PreserveSig]
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);

        [PreserveSig]
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);

        [PreserveSig]
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);

        [PreserveSig]
        int GetVolumeStepInfo(out uint pnStep, out uint pnStepCount);

        [PreserveSig]
        int VolumeStepUp(ref Guid pguidEventContext);

        [PreserveSig]
        int VolumeStepDown(ref Guid pguidEventContext);

        [PreserveSig]
        int QueryHardwareSupport(out uint pdwHardwareSupportMask);

        [PreserveSig]
        int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }
}
