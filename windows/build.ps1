<#
.SYNOPSIS
  Builds HomeNet Pulse for Windows (and optionally runs its tests).

.DESCRIPTION
  The app is WPF on .NET Framework 4.8, which ships with Windows 10 and 11, so the build has no
  NuGet packages and the result runs without installing anything. It compiles with the Roslyn
  C# compiler from Visual Studio 2022 or later (any edition, or the Build Tools).

.EXAMPLE
  ./build.ps1                       # Release build: windows/bin/Release/HomeNetPulse.exe
  ./build.ps1 -Configuration Debug  # "HomeNet Pulse (Debug)", with its own settings and credential
  ./build.ps1 -Test                 # build, then run the parser and model tests
  ./build.ps1 -Version 1.2.0 -Build 57 -Zip   # stamped release build plus HomeNetPulse-1.2.0-windows.zip
#>
param(
    [ValidateSet("Release", "Debug")] [string]$Configuration = "Release",
    [string]$Version = "1.0.0",
    [int]$Build = 0,
    [switch]$Test,
    [switch]$Zip
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$src = Join-Path $root "HomeNetPulse.Windows"
$out = Join-Path $root "bin\$Configuration"
$obj = Join-Path $root "obj\$Configuration"
New-Item -ItemType Directory -Force $out, $obj | Out-Null

function Find-Csc {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $found = & $vswhere -latest -prerelease -products * -find "MSBuild\**\Bin\Roslyn\csc.exe" | Select-Object -First 1
        if ($found) { return $found }
    }
    foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        $hit = Get-ChildItem -Path (Join-Path $base "Microsoft Visual Studio") -Filter csc.exe -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "Roslyn\\csc.exe$" } | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    throw "No C# compiler found. Install Visual Studio 2022 or later, or the Visual Studio Build Tools, with the .NET desktop workload."
}

$csc = Find-Csc
$refDir = Join-Path ${env:ProgramFiles(x86)} "Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
if (-not (Test-Path $refDir)) { throw ".NET Framework 4.8 reference assemblies not found at $refDir (install the .NET Framework 4.8 targeting pack)." }
$refs = "mscorlib System System.Core System.Xml System.Xaml WindowsBase PresentationCore PresentationFramework System.Net.Http System.Runtime.Serialization System.Windows.Forms System.Drawing System.IO.Compression" -split " " |
    ForEach-Object { "-r:" + (Join-Path $refDir "$_.dll") }
$wpf = Join-Path $refDir "System.Windows.Presentation.dll"
if (Test-Path $wpf) { $refs += "-r:$wpf" }

# Version stamp
$parts = ($Version -split "\.") + @("0", "0", "0")
$assemblyVersion = "{0}.{1}.{2}.{3}" -f $parts[0], $parts[1], $parts[2], $Build
$info = Join-Path $obj "AssemblyInfo.g.cs"
@"
using System.Reflection;
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
[assembly: AssemblyTitle("HomeNet Pulse")]
[assembly: AssemblyProduct("HomeNet Pulse")]
[assembly: AssemblyCompany("kristenadd")]
[assembly: AssemblyCopyright("Copyright (c) kristenadd")]
[assembly: AssemblyVersion("$assemblyVersion")]
[assembly: AssemblyFileVersion("$assemblyVersion")]
[assembly: AssemblyInformationalVersion("$Version ($Build)")]
"@ | Set-Content -Encoding UTF8 $info

$manuf = Join-Path $root "..\HomeNetPulse\Resources\manuf.tsv"
$common = @("-nologo", "-langversion:latest", "-noconfig", "-nostdlib", "-utf8output", "-warn:4", "-nowarn:1591,CS8632,CS0649") + $refs
if ($Configuration -eq "Debug") { $common += @("-define:DEBUG;TRACE", "-debug:portable", "-optimize-") }
else { $common += @("-define:TRACE", "-debug:portable", "-optimize+") }

function Get-Sources($dir) { @(Get-ChildItem -Path $dir -Filter *.cs -Recurse | ForEach-Object { $_.FullName }) }
# Shared/ (update signing and URLs) is compiled into both the app and the updater.
$shared = Get-Sources (Join-Path $root "Shared")
$icon = Join-Path $src "Assets\AppIcon.ico"
$manifest = "-win32manifest:" + (Join-Path $src "app.manifest")

$exe = Join-Path $out "HomeNetPulse.exe"
$cscArgs = $common + @("-target:winexe", "-out:$exe", "-resource:$manuf,manuf.tsv", "-resource:$icon,AppIcon.ico", "-win32icon:$icon", $manifest) +
    (Get-Sources $src) + $shared + $info
Write-Host "Compiling HomeNetPulse.exe ($Configuration, $Version build $Build)..."
& $csc @cscArgs | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Build failed." }
Write-Host "Built $exe"

$updaterExe = Join-Path $out "HomeNetPulseUpdater.exe"
$cscArgs = $common + @("-target:winexe", "-out:$updaterExe", "-resource:$icon,AppIcon.ico", "-win32icon:$icon", $manifest) +
    (Get-Sources (Join-Path $root "HomeNetPulseUpdater")) + $shared + $info
Write-Host "Compiling HomeNetPulseUpdater.exe..."
& $csc @cscArgs | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Updater build failed." }
Write-Host "Built $updaterExe"

if ($Test) {
    $testExe = Join-Path $out "HomeNetPulse.Tests.exe"
    $testSources = Get-ChildItem -Path (Join-Path $root "HomeNetPulse.Windows.Tests") -Filter *.cs -Recurse | ForEach-Object { $_.FullName }
    & $csc @($common + @("-target:exe", "-out:$testExe", "-r:$exe") + $testSources) | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Test build failed." }
    & $testExe | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

if ($Zip) {
    $zipPath = Join-Path $root "bin\HomeNetPulse-$Version-windows.zip"
    if (Test-Path $zipPath) { Remove-Item $zipPath }
    Compress-Archive -Path $exe, $updaterExe -DestinationPath $zipPath
    Write-Host "Packaged $zipPath"
}
