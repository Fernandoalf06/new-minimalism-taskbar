param(
    [string]$InstallDir = "$env:LOCALAPPDATA\GlassShell",
    [switch]$NoLaunch
)

$ErrorActionPreference = "Stop"

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$releaseDir = Join-Path $scriptRoot "src\GlassShell\bin\Release\net8.0-windows"
$restoreScript = Join-Path $scriptRoot "restore-taskbar.ps1"

if (-not (Test-Path (Join-Path $releaseDir "GlassShell.exe"))) {
    throw "Release build not found at '$releaseDir'. Run 'dotnet build GlassShell.sln -c Release' first."
}

# 1. Stop any running GlassShell instance cleanly
Get-Process -Name "GlassShell" -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(2000)) {
        $_.Kill()
        $_.WaitForExit(2000) | Out-Null
    }
}

# 2. Copy build artifacts and recovery script to permanent location
New-Item -ItemType Directory -Force -Path $InstallDir | Out-Null
Copy-Item -Path (Join-Path $releaseDir "*") -Destination $InstallDir -Recurse -Force
if (Test-Path $restoreScript) {
    Copy-Item -Path $restoreScript -Destination $InstallDir -Force
}

# 3. Ensure config.json has permanent replacement settings enabled
$configPath = Join-Path $InstallDir "config.json"
$config = Get-Content -Path $configPath -Raw -Encoding UTF8 | ConvertFrom-Json
$config.general.hideWindowsTaskbar = $true
$config.general.reserveTopBarWorkArea = $true
$config.general.launchAtStartup = $true
$config | ConvertTo-Json -Depth 10 | Set-Content -Path $configPath -Encoding UTF8

# 4. Register HKCU Run startup entry
$exePath = Join-Path $InstallDir "GlassShell.exe"
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (-not (Test-Path $runKeyPath)) {
    New-Item -Path $runKeyPath -Force | Out-Null
}
Set-ItemProperty -Path $runKeyPath -Name "GlassShell" -Value "`"$exePath`""

Write-Host "GlassShell installed permanently to: $InstallDir" -ForegroundColor Green
Write-Host "Startup registry registered at: $runKeyPath\GlassShell" -ForegroundColor Green

# 5. Launch GlassShell immediately unless -NoLaunch
if (-not $NoLaunch) {
    Start-Process -FilePath $exePath -WorkingDirectory $InstallDir
    Start-Sleep -Milliseconds 1200
    $proc = Get-Process -Name "GlassShell" -ErrorAction SilentlyContinue
    if ($proc) {
        Write-Host "GlassShell is running (PID: $($proc.Id -join ', '))." -ForegroundColor Cyan
    } else {
        throw "GlassShell failed to stay running after launch."
    }
}
