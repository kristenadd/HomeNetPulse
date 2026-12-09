<#
.SYNOPSIS
  Installs HomeNet Pulse for Windows from a GitHub release.

.DESCRIPTION
  Downloads HomeNetPulse-X.Y.Z-windows.zip from the release, checks it against the release's
  SHA-256 list, quits the running copy, and installs HomeNetPulse.exe (and, in releases that have it,
  HomeNetPulseUpdater.exe, which installs later updates from inside the app) for the current user in
  %LOCALAPPDATA%\Programs\HomeNet Pulse (no administrator rights needed). It adds a Start menu
  shortcut and an entry in Settings > Apps, keeps "Launch at sign-in" pointing at the installed
  copy, and opens the app.

  Run it again to update (or use Check for Updates in the app). Settings, history and the gateway access code are stored separately
  (%APPDATA%\HomeNetPulse, %LOCALAPPDATA%\HomeNetPulse, Credential Manager), so updating or
  uninstalling keeps them.

  Only release builds are installed here. For local testing use windows/build.ps1 -Configuration
  Debug, which builds "HomeNet Pulse (Debug)", a separate app with its own settings.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1            # the latest release
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1 1.0.7      # a specific version
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\install-windows.ps1 -Uninstall
#>
param(
    [string]$Version,
    [switch]$NoLaunch,
    [switch]$Uninstall
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # Invoke-WebRequest is very slow with the progress bar
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$repo = "kristenadd/HomeNetPulse"
$appName = "HomeNet Pulse"
$appId = "HomeNetPulse"                     # AppInfo.AppID in the release build
$installDir = Join-Path $env:LOCALAPPDATA "Programs\$appName"
$exe = Join-Path $installDir "HomeNetPulse.exe"
$shortcut = Join-Path ([Environment]::GetFolderPath("Programs")) "$appName.lnk"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$appId"

# Quits every release copy of the app: the installed one and any other (e.g. windows\bin\Release),
# since only one release copy can run at a time. "HomeNet Pulse (Debug)" builds are left alone.
function Stop-App {
    $running = @(Get-Process -Name HomeNetPulse -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path -notmatch "\\bin\\Debug\\" })
    foreach ($p in $running) {
        Write-Host "Quitting $appName ($($p.Path))"
        Stop-Process -Id $p.Id -Force
        $p.WaitForExit(10000) | Out-Null
    }
    return $running.Count -gt 0
}

if ($Uninstall) {
    Stop-App | Out-Null
    if (Test-Path $installDir) { Remove-Item -Recurse -Force $installDir }
    if (Test-Path $shortcut) { Remove-Item -Force $shortcut }
    if (Test-Path $uninstallKey) { Remove-Item -Recurse -Force $uninstallKey }
    $run = Get-ItemProperty -Path $runKey -Name $appId -ErrorAction SilentlyContinue
    if ($run -and $run.$appId -like "*$installDir*") { Remove-ItemProperty -Path $runKey -Name $appId }
    Write-Host "Uninstalled $appName. Settings and history are kept in %APPDATA%\HomeNetPulse and %LOCALAPPDATA%\HomeNetPulse."
    return
}

# Which release
if ($Version) {
    $tag = "v" + $Version.TrimStart("v")
} else {
    $latest = Invoke-RestMethod -Uri "https://api.github.com/repos/$repo/releases/latest" -Headers @{ "User-Agent" = "HomeNetPulse-Installer" }
    $tag = $latest.tag_name
}
$ver = $tag.TrimStart("v")
$zipName = "HomeNetPulse-$ver-windows.zip"
$base = "https://github.com/$repo/releases/download/$tag"

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("HomeNetPulse-install-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    # Download and verify
    $zip = Join-Path $tmp $zipName
    try {
        Invoke-WebRequest -Uri "$base/$zipName" -OutFile $zip -UseBasicParsing
    } catch {
        throw "Couldn't download $zipName from release $tag. Releases before 1.0.7 have no Windows build. ($($_.Exception.Message))"
    }
    $sums = (Invoke-WebRequest -Uri "$base/HomeNetPulse-$ver.sha256" -UseBasicParsing).Content
    if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }
    $pattern = "^\s*([0-9a-fA-F]{64})\s+\*?$([regex]::Escape($zipName))\s*$"
    $line = $sums -split "`n" | Where-Object { $_ -match $pattern } | Select-Object -First 1
    if (-not ($line -and $line -match $pattern)) { throw "HomeNetPulse-$ver.sha256 has no checksum for $zipName." }
    $expected = $Matches[1].ToLowerInvariant()
    $actual = (Get-FileHash -Path $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) { throw "Checksum mismatch for ${zipName}: expected $expected, got $actual." }
    Write-Host "Downloaded $zipName (SHA-256 verified)"

    Expand-Archive -Path $zip -DestinationPath (Join-Path $tmp "x")
    $newExe = Join-Path $tmp "x\HomeNetPulse.exe"
    if (-not (Test-Path $newExe)) { throw "$zipName doesn't contain HomeNetPulse.exe." }
    $info = (Get-Item $newExe).VersionInfo
    if ($info.ProductVersion -notlike "$ver*") { throw "$zipName contains version $($info.ProductVersion), expected $ver." }

    # Replace the installed copy: the app and (in releases that have it) HomeNetPulseUpdater.exe, which
    # installs later updates from inside the app.
    Stop-App | Out-Null
    Get-Process -Name HomeNetPulseUpdater -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -like "$installDir\*" } | Stop-Process -Force -ErrorAction SilentlyContinue
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    foreach ($name in "HomeNetPulse.exe", "HomeNetPulseUpdater.exe") {
        $source = Join-Path $tmp "x\$name"
        if (-not (Test-Path $source)) { continue }
        $target = Join-Path $installDir $name
        Copy-Item -Path $source -Destination "$target.new" -Force
        for ($i = 0; ; $i++) {
            try { Move-Item -Path "$target.new" -Destination $target -Force; break }
            catch { if ($i -ge 20) { throw "Couldn't replace $target; is it still running? ($($_.Exception.Message))" }; Start-Sleep -Milliseconds 500 }
        }
        Unblock-File -Path $target -ErrorAction SilentlyContinue
    }
    # Leftovers of an earlier in-app update
    foreach ($name in "HomeNetPulseUpdate.zip", "HomeNetPulseUpdate.zip.sig", "HomeNetPulse.exe.old") {
        Remove-Item -Path (Join-Path $installDir $name) -Force -ErrorAction SilentlyContinue
    }

    # Start menu shortcut
    $shell = New-Object -ComObject WScript.Shell
    $lnk = $shell.CreateShortcut($shortcut)
    $lnk.TargetPath = $exe
    $lnk.WorkingDirectory = $installDir
    $lnk.IconLocation = "$exe,0"
    $lnk.Description = "Monitor your home network"
    $lnk.Save()

    # Settings > Apps entry, with an uninstaller (a copy of this script)
    $script = Join-Path $installDir "install-windows.ps1"
    if ($PSCommandPath -and ($PSCommandPath -ne $script)) { Copy-Item -Path $PSCommandPath -Destination $script -Force }
    New-Item -Path $uninstallKey -Force | Out-Null
    $props = @{
        DisplayName     = $appName
        DisplayVersion  = $ver
        Publisher       = "kristenadd"
        DisplayIcon     = "$exe,0"
        InstallLocation = $installDir
        URLInfoAbout    = "https://github.com/$repo"
        UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$script`" -Uninstall"
    }
    foreach ($k in $props.Keys) { Set-ItemProperty -Path $uninstallKey -Name $k -Value $props[$k] }
    Set-ItemProperty -Path $uninstallKey -Name NoModify -Value 1 -Type DWord
    Set-ItemProperty -Path $uninstallKey -Name NoRepair -Value 1 -Type DWord
    Set-ItemProperty -Path $uninstallKey -Name EstimatedSize -Value ([int]((Get-Item $exe).Length / 1KB)) -Type DWord

    # If "Launch at sign-in" is on, point it at the installed copy.
    $run = Get-ItemProperty -Path $runKey -Name $appId -ErrorAction SilentlyContinue
    if ($run) { Set-ItemProperty -Path $runKey -Name $appId -Value "`"$exe`" --background" }

    if (-not $NoLaunch) { Start-Process -FilePath $exe }
    Write-Host "Installed $appName $($info.ProductVersion) in $installDir"
}
finally {
    Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue
}
