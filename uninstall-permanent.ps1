param(
    [string]$InstallDir = "$env:LOCALAPPDATA\GlassShell",
    [switch]$KeepFiles
)

$ErrorActionPreference = "SilentlyContinue"

# 1. Remove startup registry entry
$runKeyPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path $runKeyPath) {
    Remove-ItemProperty -Path $runKeyPath -Name "GlassShell" -ErrorAction SilentlyContinue
}

# 2. Stop running GlassShell processes
Get-Process -Name "GlassShell" -ErrorAction SilentlyContinue | ForEach-Object {
    $_.CloseMainWindow() | Out-Null
    if (-not $_.WaitForExit(2000)) {
        $_.Kill()
        $_.WaitForExit(2000) | Out-Null
    }
}

# 3. Restore native Windows 11 taskbar immediately
$exePath = Join-Path $InstallDir "GlassShell.exe"
if (Test-Path $exePath) {
    Start-Process -FilePath $exePath -ArgumentList "--restore-taskbar" -Wait | Out-Null
}

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$restoreScript = Join-Path $scriptRoot "restore-taskbar.ps1"
if (Test-Path $restoreScript) {
    & $restoreScript
}

# 4. Remove installed files
if (-not $KeepFiles -and (Test-Path $InstallDir)) {
    Remove-Item -Path $InstallDir -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host "GlassShell uninstalled and Windows 11 taskbar restored." -ForegroundColor Green
