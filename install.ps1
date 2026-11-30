# Installs Illogic for the current user, like any other Windows app. No admin rights are needed.
#
#   .\install.ps1               installs the build in bin\ that suits this PC
#   .\install.ps1 -Exe <path>   installs that exe instead
#   .\install.ps1 -NoStart      installs without starting it afterwards
#   .\install.ps1 -Uninstall    removes the app; your settings stay in %APPDATA%\Illogic
#
# Installing copies the app to %LOCALAPPDATA%\Programs\Illogic, adds it to the Start menu and lists it in
# Settings > Apps > Installed apps, where it can be uninstalled. Run it again to update: a running copy
# is closed first and started again afterwards.
param(
    [string]$Exe,
    [switch]$NoStart,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
$name     = 'Illogic'
$dir      = Join-Path $env:LOCALAPPDATA "Programs\$name"
$target   = Join-Path $dir "$name.exe"
$script   = Join-Path $dir 'install.ps1'
$shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) "$name.lnk"
$appsKey  = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$name"
$runKey   = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

# Ends copies of the app that run from the install folder, so the exe can be replaced or deleted.
# Returns $true if one was running. The app saves its settings as they change, so nothing is lost.
function Stop-Installed {
    $running = @(Get-Process -Name $name -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path -ieq $target })
    foreach ($p in $running) {
        Stop-Process -Id $p.Id -Force
        $p.WaitForExit(5000) | Out-Null
    }
    return $running.Count -gt 0
}

function Get-RunValue {
    $run = Get-ItemProperty $runKey -ErrorAction SilentlyContinue
    if ($run) { return $run.$name }
}

if ($Uninstall) {
    Stop-Installed | Out-Null
    $run = Get-RunValue
    if ($run -and $run.ToLower().Contains($dir.ToLower())) { Remove-ItemProperty $runKey -Name $name }
    Remove-Item $shortcut -ErrorAction SilentlyContinue
    Remove-Item $appsKey -Recurse -ErrorAction SilentlyContinue
    Set-Location $env:TEMP     # so the install folder isn't in use
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    Write-Host "$name is uninstalled. Your settings are still in $env:APPDATA\$name."
    return
}

if (-not $Exe) {
    # Prefer the native build for this processor; the AnyCPU build runs everywhere.
    $bin = Join-Path $PSScriptRoot 'bin'
    $arm = (Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture -eq 12
    $names = if ($arm) { 'Illogic-arm64.exe', 'Illogic.exe' } else { 'Illogic-x64.exe', 'Illogic.exe' }
    $Exe = $names | ForEach-Object { Join-Path $bin $_ } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $Exe) { throw "There's no build in $bin. Run .\build.ps1 first." }
}
$Exe = (Resolve-Path $Exe).Path

$wasRunning = Stop-Installed
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item $Exe $target -Force
Unblock-File $target                                   # a downloaded exe would otherwise warn on every start
if ($PSCommandPath -ine $script) { Copy-Item $PSCommandPath $script -Force }   # kept for uninstalling

# Start menu shortcut.
$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($shortcut)
$lnk.TargetPath = $target
$lnk.WorkingDirectory = $dir
$lnk.Description = 'Ring light, camera and voice effects'
$lnk.Save()

# Entry in Settings > Apps > Installed apps.
$file = Get-Item $target
$version = $file.VersionInfo.FileVersion
if (-not $version -or $version -eq '0.0.0.0') { $version = $file.LastWriteTime.ToString('yyyy.M.d') }
$ps = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
$remove = "`"$ps`" -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$script`" -Uninstall"
New-Item $appsKey -Force | Out-Null
$values = [ordered]@{
    DisplayName          = $name
    DisplayIcon          = "$target,0"
    DisplayVersion       = $version
    InstallLocation      = $dir
    InstallDate          = (Get-Date).ToString('yyyyMMdd')
    UninstallString      = $remove
    QuietUninstallString = $remove
}
foreach ($k in $values.Keys) { New-ItemProperty $appsKey -Name $k -Value $values[$k] -PropertyType String -Force | Out-Null }
$sizeKb = [int][math]::Ceiling($file.Length / 1KB)
foreach ($pair in @(@('NoModify', 1), @('NoRepair', 1), @('EstimatedSize', $sizeKb))) {
    New-ItemProperty $appsKey -Name $pair[0] -Value $pair[1] -PropertyType DWord -Force | Out-Null
}

# If Start with Windows is on but points at another copy, point it here.
$run = Get-RunValue
if ($run -and -not $run.ToLower().Contains($target.ToLower())) {
    Set-ItemProperty $runKey -Name $name -Value "`"$target`" --tray"
}

# Start the app: quietly in the tray after an update, with its settings window after a first install.
if ($NoStart) { Write-Host "Start $name from the Start menu." }
elseif ($wasRunning) { Start-Process $target -ArgumentList '--tray' } else { Start-Process $target }
Write-Host "Installed $name $version in $dir"
