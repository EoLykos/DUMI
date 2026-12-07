# Builds DUMI.exe using the C# compiler that ships with Windows.
# The installer script (Installer\Install-CronosMods.ps1) is embedded in the exe, so DUMI.exe works on its own:
# it needs no script, no payload folder and nothing else beside it. It downloads UE4SS and the mods from GitHub.
#
# The exe is written to its own folder, Release\DUMI_<version>\DUMI.exe, with nothing else in it but what you add.
# Run from this App folder:  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
# Another version number:    powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -Version 1.2.0
param([string]$Version = "1.1.0")

$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found at $csc. This build needs .NET Framework 4.x." }
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw "Version must look like 1.2.0, not '$Version'." }
$src = Join-Path $PSScriptRoot "CronosModsInstaller.cs"
$outDir = Join-Path $PSScriptRoot "..\Release\DUMI_$Version"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$out = Join-Path (Resolve-Path -LiteralPath $outDir).Path "DUMI.exe"
# The script that gets embedded. The exe refuses to build without it.
$script = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "..\Installer\Install-CronosMods.ps1")).Path
# Optional icon: put app.ico (multi-size: 16, 32, 48, 256) in this App folder and it is embedded in the exe.
$iconArgs = @()
$ico = Join-Path $PSScriptRoot "app.ico"
if (Test-Path -LiteralPath $ico) { $iconArgs = @("/win32icon:$ico") }
$refs = @("System.dll", "System.Core.dll", "System.Windows.Forms.dll", "System.Drawing.dll",
          "System.Web.Extensions.dll", "System.Net.Http.dll")
$refArgs = $refs | ForEach-Object { "/r:$_" }
& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/out:$out" "/resource:$script,Install-CronosMods.ps1" $iconArgs $refArgs $src
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
Write-Host "Built $out"
