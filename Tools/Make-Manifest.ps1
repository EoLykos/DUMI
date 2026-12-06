#requires -Version 5.1
<#
.SYNOPSIS
    Writes Installer\payload\manifest.json: the list of mods and files (with SHA-256 hashes) that DUMI downloads.

.DESCRIPTION
    Run this after you change any file under Installer\payload, then upload the payload folder and manifest.json
    to GitHub. Each mod folder under payload\ue4ss\Mods needs a mod.json (id, name, version, summary, description).
    mod.json is read for the list but is not downloaded into the game.

    -Verify downloads every listed file from GitHub and compares it with the manifest. Run it after uploading.
    GitHub's raw files can take a few minutes to update.

.EXAMPLE
    .\Make-Manifest.ps1

.EXAMPLE
    .\Make-Manifest.ps1 -Verify
#>
[CmdletBinding()]
param(
    [string]$PayloadDir,
    [switch]$Verify,
    [string]$BaseUrl = "https://raw.githubusercontent.com/EoLykos/DUMI/main/Installer/payload"
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$here = $PSScriptRoot
if (-not $here) { $here = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $PayloadDir) { $PayloadDir = Join-Path $here "..\Installer\payload" }
$PayloadDir = (Resolve-Path -LiteralPath $PayloadDir).Path
$manifestPath = Join-Path $PayloadDir "manifest.json"
$modsRoot = Join-Path $PayloadDir "ue4ss\Mods"
$coreFiles = @("ue4ss\UE4SS-settings.ini")

function Get-FileEntry {
    param([string]$RelPath)
    $full = Join-Path $PayloadDir $RelPath
    if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "Missing file: $full" }
    return [ordered]@{
        path   = ($RelPath -replace '\\', '/')
        sha256 = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToUpper()
        size   = (Get-Item -LiteralPath $full).Length
    }
}

function Get-AllEntries {
    param($Manifest)
    $all = @()
    $all += @($Manifest.core.files)
    foreach ($m in $Manifest.mods) { $all += @($m.files) }
    return $all
}

function New-Manifest {
    $core = [ordered]@{ files = @($coreFiles | ForEach-Object { Get-FileEntry $_ }) }
    $mods = @()
    foreach ($dir in (Get-ChildItem -LiteralPath $modsRoot -Directory | Sort-Object Name)) {
        $metaPath = Join-Path $dir.FullName "mod.json"
        if (-not (Test-Path -LiteralPath $metaPath)) { throw "$($dir.Name) has no mod.json. Add one (id, name, version, summary, description)." }
        $meta = Get-Content -LiteralPath $metaPath -Raw | ConvertFrom-Json
        foreach ($field in "id", "name", "version", "summary", "description") {
            if (-not $meta.$field) { throw "$($dir.Name)\mod.json is missing '$field'." }
        }
        if ($meta.id -ne $dir.Name) { throw "$($dir.Name)\mod.json has id '$($meta.id)'. It must match the folder name." }
        if ($meta.id -notmatch '^[A-Za-z0-9_-]+$') { throw "Mod id '$($meta.id)' may only use letters, digits, underscore and hyphen." }

        Push-Location -LiteralPath $dir.FullName
        try { $rels = @(Get-ChildItem -Recurse -File -Name | Where-Object { $_ -ne "mod.json" } | Sort-Object { $_.ToLowerInvariant() }) } finally { Pop-Location }
        if ($rels.Count -eq 0) { throw "$($dir.Name) has no files besides mod.json." }
        $files = @($rels | ForEach-Object { Get-FileEntry (Join-Path "ue4ss\Mods\$($dir.Name)" $_) })
        $mods += [ordered]@{
            id          = $meta.id
            name        = $meta.name
            version     = $meta.version
            summary     = $meta.summary
            description = $meta.description
            files       = $files
        }
    }
    if ($mods.Count -eq 0) { throw "No mods found under $modsRoot." }
    return [ordered]@{ schema = 1; game = "Cronos: The New Dawn"; core = $core; mods = $mods }
}

function Get-Sha256OfBytes {
    param([byte[]]$Bytes)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes)) -replace '-', '') } finally { $sha.Dispose() }
}

if ($Verify) {
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw "No manifest.json yet. Run this script without -Verify first." }
    $local = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $problems = 0
    $targets = @([pscustomobject]@{ path = "manifest.json"; sha256 = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToUpper() })
    $targets += @(Get-AllEntries $local)
    foreach ($t in $targets) {
        $url = "$BaseUrl/$($t.path)"
        try {
            $resp = Invoke-WebRequest -Uri $url -UseBasicParsing -Headers @{ "Cache-Control" = "no-cache" }
            $bytes = $resp.Content
            if ($bytes -is [string]) { $bytes = [Text.Encoding]::UTF8.GetBytes($bytes) }
            $actual = Get-Sha256OfBytes $bytes
            if ($actual -eq $t.sha256) { Write-Host ("OK        " + $t.path) }
            else { Write-Host ("MISMATCH  " + $t.path + "  (GitHub has " + $actual + ")"); $problems++ }
        } catch {
            Write-Host ("MISSING   " + $t.path + "  (" + $_.Exception.Message + ")"); $problems++
        }
    }
    if ($problems -gt 0) { Write-Host "$problems problem(s). If you only just uploaded, wait a few minutes and run -Verify again."; exit 1 }
    Write-Host "All files on GitHub match the manifest."
    return
}

$manifest = New-Manifest
$json = ConvertTo-Json -InputObject $manifest -Depth 8
[IO.File]::WriteAllText($manifestPath, ($json + "`n"), (New-Object Text.UTF8Encoding($false)))
$count = @(Get-AllEntries $manifest).Count
Write-Host "Wrote $manifestPath"
Write-Host ("{0} mod(s), {1} file(s):" -f $manifest.mods.Count, $count)
foreach ($m in $manifest.mods) { Write-Host ("  {0} {1} ({2} files)" -f $m.id, $m.version, @($m.files).Count) }
