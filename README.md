<div align="center">

<img src="docs/assets/logo.svg" alt="GlassShell Logo" width="128" height="128" />

# GlassShell

**Windows 11 macOS-Inspired Frosted Glass Desktop Shell**

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?style=for-the-badge&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Windows 11](https://img.shields.io/badge/Windows-11-0078D6?style=for-the-badge&logo=windows11&logoColor=white)](https://www.microsoft.com/windows)
[![WPF + Win32](https://img.shields.io/badge/UI-WPF%20%2B%20Win32%20DWM-0EA5E9?style=for-the-badge)](#arsitektur--teknologi)
[![Refresh Rate Sync](https://img.shields.io/badge/Motion-Up%20to%20165Hz%20Sync-10B981?style=for-the-badge)](#fitur-utama)
[![Zero Dependencies](https://img.shields.io/badge/NuGet-Zero%20Dependencies-6366F1?style=for-the-badge)](#arsitektur--teknologi)

Pengganti taskbar bawaan Windows 11 yang ringan, minimalis, dan terinspirasi dari **macOS Big Sur / Sonoma** dengan efek **Frosted Glassmorphism** adaptif, **165 Hz hardware-synced animation**, **per-pixel partial blur**, dan integrasi native **Win32 API / DWM / CoreAudio COM** tanpa ketergantungan NuGet pihak ketiga.

<br />

<img src="docs/assets/preview-light.png" alt="GlassShell Light Frosted Glass Showcase" width="100%" />

</div>

---

## Preview & Gallery

<table>
  <tr>
    <th width="50%">Light Frosted Glass Mode</th>
    <th width="50%">Dark Frosted Glass + Control Center</th>
  </tr>
  <tr>
    <td>
      <img src="docs/assets/preview-light.png" alt="Light Frosted Glass Mode" width="100%" />
    </td>
    <td>
      <img src="docs/assets/preview-dark.png" alt="Dark Frosted Glass Mode & Control Center" width="100%" />
    </td>
  </tr>
  <tr>
    <td>
      <sub>Top Menu Bar transparan dengan logo Windows, nama app aktif, tray & status Wi-Fi/Audio/Baterai, serta Floating Glass Dock dengan ikon HD native 256x256.</sub>
    </td>
    <td>
      <sub>Tema Dark Frosted Glass menyeluruh dari TopBar, Control Center bergaya Big Sur (Wi-Fi, Volume slider, Dark Glass toggle), hingga Dock dengan indikator aktif putih.</sub>
    </td>
  </tr>
</table>

<div align="center">

### Dynamic Per-Pixel Partial Blur & Context Menu

<img src="docs/assets/preview-blur-features.png" alt="Dynamic Per-Pixel Partial Blur and Dock Context Menu" width="88%" />

<sub>Saat jendela aplikasi digeser sebagian melewati Dock atau TopBar, hanya area yang tertutup jendela yang otomatis mem-blur dengan Acrylic sementara area di atas wallpaper kosong tetap sebening kaca. Klik kanan menghadirkan menu cepat termasuk <b>Close Window</b> dan <b>End Task</b>.</sub>

</div>

---

## Fitur Utama

### 1. Top Menu Bar (Selalu di Atas & Adaptif)
- **Windows System Menu:** Logo Windows di pojok kiri atas membuka menu cepat (*System Settings, Task Manager, Preferences & Config, Lock Screen, Sleep, Restart, Shut Down, Quit GlassShell*).
- **Active App Indicator:** Menampilkan nama dan judul jendela aplikasi yang sedang aktif (*foreground*).
- **System Tray & Background Apps:** Mendeteksi proses yang berjalan di background/tray (`HKCU\Control Panel\NotifyIconSettings` + proses aktif seperti **Riot Vanguard**, **Riot Client**, **NVIDIA Settings**, **Discord**, **Steam**, **WhatsApp**, **Motrix**) melalui ikon mini inline + **Tray Popup** (*Open / Focus, Open File Location, End Task*).
- **Status Strip:** Indikator **Wi-Fi / Ethernet** (`Win+A` / Settings), **Volume** (slider cepat + scroll wheel ±4%), **Baterai** (persentase & status charging), **Big Sur Control Center**, **Jam 24 Jam** (`Kam, 17 Des  22:12` / `Win+N`), dan **Notification Center**.

### 2. Bottom Floating Glass Dock
- **Urutan Slot:** Tombol **Start** → **Pinned Apps** → **Aplikasi Aktif Non-Pinned** → **Vertical Divider** → **Recycle Bin** (ikon dinamis kosong/penuh 256×256, klik kiri buka, klik kanan *Empty Recycle Bin*).
- **Ikon HD Native 256×256:** Diekstrak via `IconBitmapDecoder` (`.ico`), `PrivateExtractIconsW(256)`, `SHGetImageList(SHIL_JUMBO)`, dan `IShellItemImageFactory` (`GetDIBits` 32bpp BGRA) dengan `BitmapScalingMode="Fant"`.
- **Efek Interaktif Native Refresh Rate (60–165+ Hz):**
  - Sinkronisasi `Timeline.DesiredFrameRateProperty` ke refresh rate native monitor (`EnumDisplaySettings`, misalnya **165 Hz**) dengan delta timing `Stopwatch.GetTimestamp()`.
  - **Wave Magnification** halus + tooltip gelembung Big Sur di atas ikon.
  - **Launch Bounce Animation** & **Active Dot Indicator** monokrom adaptif (putih pada Dark Glass, gelap pada Light Glass; hanya tampil untuk jendela yang terbuka).
  - **Live Window Thumbnail Preview:** Hover ikon aplikasi yang berjalan menampilkan preview jendela real-time via `DwmRegisterThumbnail` lengkap dengan tombol tutup `×`.
  - **Big Sur Context Menu:** Klik kanan menampilkan menu (*Show / Switch, Open New Window, Run as Administrator, Pin/Unpin, Open File Location, Close, End Task*) dengan **Global Mouse Hook (`WH_MOUSE_LL`)** sehingga klik di luar menu langsung menutup menu seketika.
  - **Seamless Drag & Drop:**
    - Tarik ikon pinned ke kiri/kanan → ikon ghost HD mengikuti kursor dan slot Dock bertukar langsung (*live swap*).
    - Tarik ikon pinned ke atas (>85px) → badge **Remove** untuk unpin.
    - Seret `.exe`, `.lnk`, atau folder dari Explorer ke Dock → langsung ter-pin di posisi sisip.
    - Seret file ke **Recycle Bin** → masuk Recycle Bin (`FOF_ALLOWUNDO`), atau seret file ke ikon app → buka dengan app tersebut.

### 3. Dynamic Partial Blur, Custom Blur Controls & Maximize Auto-Hide
- **Native Windows 11 GPU Blur (`Windows.UI.Composition`):** TopBar dan Dock menggunakan host komposisi native (`WS_EX_NOREDIRECTIONBITMAP` + `HostBackdropBrush` + Direct2D `GaussianBlur` + `CompositionRoundedRectangleGeometry`) tanpa NuGet eksternal sehingga sudut membulat **Dock Corner Radius** selalu presisi dan tidak pernah membentuk kotak persegi.
- **3 Mode Blur Pilihan (`blurMode`):** Pengguna dapat memilih **On Window Overlap** (`"overlap"`, blur parsial hanya pada area yang beririsan jendela di belakangnya), **Always On** (`"always"`, blur penuh membulat sepanjang waktu), atau **Off** (`"off"`, kaca bening tanpa blur).
- **Blur Strength (`blurStrength`, 25%–100%):** Mengatur intensitas kekuatan blur GPU (dengan batas minimum 25% agar efek frosted tetap terlihat, terpisah dari **Glass Tint Opacity** yang mengatur transparansi warna kaca).
- **Auto-Hide on Maximize + Push-Down Sync:** Saat ada jendela yang di-maximize, TopBar dan Dock otomatis bersembunyi agar jendela penuh ke tepi layar. Hover mouse ke tepi atas/bawah memunculkan TopBar/Dock dengan frosted blur penuh — dan ketika TopBar turun saat di-hover, jendela maximize di belakangnya otomatis terdorong tepat ke bawah TopBar (`RegisterTopBar` + `SyncMaximizedWindowsToCurrentWorkArea`), lalu kembali ke posisi penuh saat mouse turun.

---

## Struktur Folder Proyek

```text
new-minimalism-taskbar/
├── GlassShell.sln
├── README.md
├── .gitignore
├── install-permanent.ps1            # Pasang permanen ke %LOCALAPPDATA%\GlassShell + auto-startup
├── uninstall-permanent.ps1          # Hapus startup, hentikan app, kembalikan taskbar Windows
├── restore-taskbar.ps1              # Skrip darurat mengembalikan taskbar Windows 11
└── src/GlassShell/
    ├── GlassShell.csproj
    ├── app.manifest                 # PerMonitorV2 DPI awareness
    ├── App.xaml / App.xaml.cs       # Lifecycle, single-instance, --self-test, --restore-taskbar
    ├── config.json                  # Konfigurasi hot-reload
    ├── Assets/
    │   ├── Styles/GlassTheme.xaml   # Token & style Light/Dark Frosted Glass
    │   └── Icons/VectorIcons.xaml   # Ikon vektor crisp TopBar, Menu, & Control Center
    ├── Models/
    │   ├── AppConfig.cs
    │   ├── DockItemModel.cs
    │   ├── RunningAppInfo.cs
    │   └── TrayAppInfo.cs
    ├── Win32Interop/
    │   ├── NativeStructs.cs
    │   ├── NativeMethods.cs
    │   ├── DisplayHelper.cs         # Deteksi refresh rate native (165Hz) & frame pacing
    │   ├── DwmGlassHelper.cs        # Live Acrylic + CombineRgn partial region clipping
    │   ├── AppBarHelper.cs          # SHAppBarMessage + SyncMaximizedWindowsToCurrentWorkArea
    │   ├── TaskbarHider.cs          # Hide/Restore Shell_TrayWnd & Shell_SecondaryTrayWnd
    │   ├── CoreAudioHelper.cs       # COM IMMDeviceEnumerator & IAudioEndpointVolume
    │   ├── ShellIconExtractor.cs    # Ekstraksi ikon HD 256px & IShellLinkW resolver
    │   ├── KeyboardHelper.cs        # SendInput (Win, Win+A, Win+N)
    │   └── GlobalMouseHook.cs       # WH_MOUSE_LL outside-click popup dismissal
    ├── Services/
    │   ├── ThemeManager.cs          # Sinkronisasi brush DynamicResource Light <-> Dark Glass
    │   ├── ConfigService.cs         # Load/Save + FileSystemWatcher hot-reload
    │   ├── StartupService.cs        # HKCU\...\Run auto-startup
    │   ├── WindowTrackerService.cs  # SetWinEventHook tracking app aktif & UWP child core
    │   ├── WindowOverlapService.cs  # Pelacakan real-time posisi & status maximize semua jendela
    │   ├── TrayIconService.cs       # Deteksi aplikasi tray & background aktif
    │   ├── RecycleBinService.cs     # SHQueryRecycleBin, SHEmptyRecycleBin, SHFileOperation
    │   └── AppLauncherService.cs    # Launch, Focus/Minimize, RunAs, Close, EndTask
    ├── TopBar/
    │   ├── TopBarBackdropWindow.xaml/.cs
    │   ├── TopBarWindow.xaml/.cs
    │   ├── SystemMenuPopup.xaml/.cs
    │   ├── VolumePopup.xaml/.cs
    │   ├── TrayPopup.xaml/.cs
    │   ├── ControlCenterPopup.xaml/.cs
    │   └── PreferencesWindow.xaml/.cs
    └── Dock/
        ├── DockBackdropWindow.xaml/.cs
        ├── DockWindow.xaml/.cs
        ├── DockItemControl.xaml/.cs
        ├── DockContextMenuPopup.xaml/.cs
        └── WindowPreviewPopup.xaml/.cs
```

---

## Engineering Invariants & Catatan Penting (Anti-Regresi)

Bagian ini mendokumentasikan akar masalah dari bug-bug sebelumnya agar tidak pernah terulang kembali saat pengembangan berikutnya:

1. **Jangan pernah memanggil `BackdropWindow.Show()` saat awal startup untuk jendela `AllowsTransparency="False"`:**
   - Jendela WPF `AllowsTransparency="False"` yang di-`Show()` sebelum punya region/ukuran final akan tampil sebagai kotak/bar **putih solid** di `(104, 104)` (`200×64`) atau `(0, 0)` (`1920×28`).
   - **Wajib:** Gunakan `EnsureCreated()` (`new WindowInteropHelper(this).EnsureHandle()`) dan kontrol visibilitas secara eksplisit menggunakan `NativeMethods.IsWindowVisible(_hwnd)` (bukan flag boolean lokal yang bisa basi).
2. **Jangan gunakan `DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_TRANSIENTWINDOW` untuk overlay `WS_EX_NOACTIVATE`:**
   - Windows 11 mengubah `DWMSBT_TRANSIENTWINDOW` menjadi putih solid saat jendela tidak fokus. Selalu set `DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_NONE` lalu gunakan `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)` dengan tint opacity halus (`0.22–0.34` Light / `0.42–0.56` Dark).
3. **Jangan gunakan `Owner = _backdropWindow` antara `DockWindow` dan `DockBackdropWindow`:**
   - Jika `DockWindow` ber-`Owner` ke `_backdropWindow`, menyembunyikan `_backdropWindow` saat di atas wallpaper kosong ikut menyembunyikan `DockWindow`. Gunakan `SetWindowPos(_hwnd, ownerOverlayHwnd, ...)` untuk menjaga Z-order langsung di belakang overlay.
4. **Jangan mengandalkan `SetWindowRgn` untuk memotong `ACCENT_ENABLE_ACRYLICBLURBEHIND` pada Windows 11:**
   - Pada Windows 11 modern, `SetWindowCompositionAttribute(ACCENT_ENABLE_ACRYLICBLURBEHIND)` mengabaikan region GDI dan tetap merender persegi tajam penuh. Gunakan `CompositionBackdropHost` (`Windows.UI.Composition` + `CompositionRoundedRectangleGeometry` + `ICompositionGeometricClip`) untuk radius sudut dan partial blur parsial, serta set `FillRule.Nonzero` pada `OverlapTintLayer.Clip` agar beberapa jendela bertumpuk tidak saling melubangi mask (`EvenOdd`).
5. **Selalu jaga `_syncWpfBoundsOnPosChanged = false` saat auto-hide aktif:**
   - `ABN_POSCHANGED` di `AppBarHelper` tidak boleh mereset `TopBarWindow.Top = 0` saat TopBar sedang bersembunyi atau slide.
6. **Gunakan `WH_MOUSE_LL` (`GlobalMouseHook`) untuk semua popup `WS_EX_NOACTIVATE` & `Stopwatch.GetTimestamp()` untuk animasi 165Hz+.**
7. **Jangan pernah menahan status fullscreen hanya dari `ABN_FULLSCREENAPP`:**
   - Saat AppBar dilepas (`ABM_REMOVE` karena `AutoHideOnMaximize`), Windows tidak lagi mengirim `ABN_FULLSCREENAPP(0)` ketika mode fullscreen berakhir — akibatnya `_isFullscreen` bisa terkunci `true` selamanya (`Top = -28` & `HWND_BOTTOM`). `WindowOverlapService.IsFullscreenActive` menghitung status fullscreen secara langsung & *self-healing* via foreground handle + `WS_CAPTION` + `SHQueryUserNotificationState`, disertai pemulihan otomatis pada timer guard (1.5s), `DisplaySettingsChanged`, `PowerModeChanged`, dan `SessionSwitch`.

---

## Cara Build, Test, & Instalasi Permanen

### 1. Build & Self-Test
```powershell
# Jika global dotnet tidak memiliki SDK, arahkan ke dotnet SDK lokal:
$dotnet = "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) { $dotnet = "dotnet" }

# Build Release
& $dotnet build .\GlassShell.sln -c Release

# Jalankan Self-Test (aman, tidak menyembunyikan taskbar)
Start-Process -FilePath ".\src\GlassShell\bin\Release\net8.0-windows\GlassShell.exe" -ArgumentList "--self-test" -Wait -PassThru
```

### 2. Instalasi Permanen (Menggantikan Taskbar & Auto-Startup)
```powershell
.\install-permanent.ps1
```
Aplikasi terpasang di `%LOCALAPPDATA%\GlassShell\` dan otomatis berjalan setiap Windows dinyalakan / di-restart melalui `HKCU:\Software\Microsoft\Windows\CurrentVersion\Run\GlassShell`.

### 3. Mengembalikan Taskbar Bawaan Windows (Normal & Darurat)
- **Normal:** Klik logo Windows di pojok kiri atas TopBar (atau klik kanan tombol Start di Dock) → **Quit GlassShell**.
- **Uninstall Permanen:** `.\uninstall-permanent.ps1`
- **Darurat CLI:** `GlassShell.exe --restore-taskbar` atau `.\restore-taskbar.ps1 -RestartExplorer`
- **Task Manager:** `Ctrl + Shift + Esc` → klik kanan **Windows Explorer** → **Restart**.

---

## Referensi Konfigurasi (`config.json`)

File `config.json` mendukung **hot-reload** otomatis:
- `general`: `hideWindowsTaskbar`, `reserveTopBarWorkArea`, `autoHideOnMaximize`, `launchAtStartup`, `use24HourClock`, `clockLocale`, `showNotificationCenterButton`, `showBatteryWhenDesktop`, `showInlineTrayIcons`.
- `appearance`: `theme` (`"light"` / `"dark"`), `glassOpacity`, `topBarGlassOpacity`, `borderOpacity`, `dockCornerRadius`, `dockBottomMargin`, `topBarHeight`, `enableBackdropBlur`, `blurMode` (`"overlap"` | `"always"` | `"off"`), `blurStrength` (`0.25–1.00`).
- `dock`: `iconSize`, `iconSpacing`, `magnificationEnabled`, `magnificationScale`, `magnificationRadius`, `bounceOnLaunch`, `showRunningUnpinnedApps`, `showRecycleBin`, `showHoverWindowPreview`.
- `pinnedApps`: daftar aplikasi (`id`, `name`, `target`, `fallbackTarget`, `arguments`, `iconPath`, `processNames`, `windowClass`).
