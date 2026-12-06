# Builds DUMI.exe into the Installer folder, using the C# compiler that ships with Windows.
# The installer script (Installer\Install-CronosMods.ps1) is embedded in the exe, so DUMI.exe works on its own.
# Run from this App folder:  powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
$ErrorActionPreference = "Stop"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found at $csc. This build needs .NET Framework 4.x." }
$src = Join-Path $PSScriptRoot "CronosModsInstaller.cs"
$outDir = Join-Path $PSScriptRoot "..\Installer"
$out = Join-Path $outDir "DUMI.exe"
# The script that gets embedded. The exe refuses to build without it.
$script = (Resolve-Path -LiteralPath (Join-Path $outDir "Install-CronosMods.ps1")).Path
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
