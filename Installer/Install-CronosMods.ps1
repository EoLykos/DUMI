#requires -Version 5.1
<#
.SYNOPSIS
    Installs UE4SS and UE4SS script mods into the game (Cronos: The New Dawn).

.DESCRIPTION
    Use -Mods to pick which mods to install or remove (comma-separated names). Without -Mods, every mod in the
    payload folder is used. Use -PayloadDir to read the mods from another folder, for example a downloaded copy.

    Standalone edition: installs the pinned UE4SS core (dwmapi.dll and the ue4ss\ files, never the Mods folder),
    then the script mods. Keeps an existing config.txt.

    U+ edition: never touches dwmapi.dll or UE4SS core. Copies the script mods and adds their mods.txt lines
    if missing. Re-run it after an UltraPlus update.

    Every file the installer replaces is copied to a backup folder first. Uninstall removes the script mods and
    can restore UE4SS core files from the latest Standalone backup. CheckUpdate reads the latest UE4SS release
    from GitHub and installs only after you confirm.

.EXAMPLE
    .\Install-CronosMods.ps1 -Edition UPlus -Action Install

.EXAMPLE
    .\Install-CronosMods.ps1 -Action CheckUpdate
#>
[CmdletBinding()]
param(
    [string]$GameDir = "C:\Program Files (x86)\Steam\steamapps\common\Cronos. The New Dawn",

    [ValidateSet("Standalone", "UPlus")]
    [string]$Edition,

    # Detect: lists any UE4SS install in the game folder and changes nothing (exit code 4 when there is none).
    # RemoveAll: backs up and removes UE4SS (any known layout) together with every mod inside it. Undo restores it.
    [ValidateSet("Install", "Uninstall", "RemoveMod", "CheckUpdate", "Detect", "RemoveAll")]
    [string]$Action = "Install",

    [string]$UE4SSZip,

    [string]$ExpectedSha256 = "251AD0D1381A241750E036F5918CBF2B5D7EC58EBC608CB2DD09D459D0C81E45",

    [string]$DataDir = (Join-Path $env:LOCALAPPDATA "CronosModsInstaller"),

    # Folder that holds ue4ss\UE4SS-settings.ini and ue4ss\Mods\<mod>\... Default: the payload folder next to this script.
    [string]$PayloadDir,

    # Comma-separated mod names to install or remove (for example "InfiniteAmmoCharges,FasterMovement").
    # Left out, Install uses every mod in the payload and RemoveMod removes every payload mod.
    [string]$Mods,

    # Standalone install of the UE4SS core and settings only. Mods already in the game are left as they are.
    [switch]$CoreOnly,

    # Skips the Y/N prompts for Install and Uninstall. CheckUpdate always asks.
    [switch]$Yes
)

$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

# $PSScriptRoot can be empty depending on how the script is started, so fall back to the known folder.
$ScriptDir = $PSScriptRoot
if (-not $ScriptDir) { $ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $ScriptDir) { $ScriptDir = "G:\0 - Kiro Work Folder\Cronos_Modding\Installer" }
if (-not $UE4SSZip) { $UE4SSZip = Join-Path $ScriptDir "core\UE4SS_v4.0.0.zip" }
if (-not $PayloadDir) { $PayloadDir = Join-Path $ScriptDir "payload" }

$Win64      = Join-Path $GameDir "Cronos\Binaries\Win64"
$Ue4ss      = Join-Path $Win64 "ue4ss"
$ModsDir    = Join-Path $Ue4ss "Mods"
$ModsTxt    = Join-Path $ModsDir "mods.txt"
$Payload    = Join-Path $PayloadDir "ue4ss\Mods"
$BackupRoot = Join-Path $DataDir "backups"
$LogFile    = Join-Path $DataDir "install.log"

# Old mod folder names that this installer replaces: old name -> current name.
$LegacyMods = @{ "GladiusMagFill" = "InfiniteAmmoCharges"; "DirectionalSprintBoost" = "FasterMovement" }
$LegacyNames = @($LegacyMods.Keys)

# The mods chosen with -Mods, or $null when -Mods was not given. Names become folder names under Mods, and they
# can come from a downloaded list, so only letters, digits, underscore and hyphen are accepted. No paths.
$SelectedMods = $null
if ($Mods) {
    $SelectedMods = @($Mods -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -Unique)
    if ($SelectedMods.Count -eq 0) { throw "-Mods was given but contains no mod names." }
    foreach ($m in $SelectedMods) {
        if ($m -notmatch '^[A-Za-z0-9_-]+$') { throw "Invalid mod name '$m'. Use letters, digits, underscore and hyphen only." }
    }
}

# Old names to clean up, but only for mods that are part of this run. An old folder is never touched on behalf of a
# mod that was not selected.
function Get-LegacyNamesFor {
    param([string[]]$Names)
    return @($LegacyMods.Keys | Where-Object { $Names -contains $LegacyMods[$_] })
}

function Write-Log {
    param([string]$Message)
    if (-not (Test-Path -LiteralPath $DataDir)) { New-Item -ItemType Directory -Force -Path $DataDir | Out-Null }
    $stamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    Write-Host $Message
    Add-Content -LiteralPath $LogFile -Value "$stamp $Message"
}

function Read-YesNo {
    param([string]$Question)
    $answer = Read-Host "$Question (Y/N)"
    return ($answer -match '^(y|yes)$')
}

function Confirm-Step {
    param([string]$Question)
    if ($Yes) { return $true }
    return (Read-YesNo $Question)
}

function Assert-GameDir {
    if (-not (Test-Path -LiteralPath $Win64 -PathType Container)) {
        throw "Game folder not found. Expected: $Win64"
    }
}

function Test-GameRunning {
    foreach ($p in (Get-Process -ErrorAction SilentlyContinue)) {
        try {
            if ($p.Path -and $p.Path.StartsWith($GameDir, [StringComparison]::OrdinalIgnoreCase)) { return $true }
        } catch { }
    }
    return $false
}

# The path of a file relative to the game's Win64 folder. It cuts at the "\Cronos\Binaries\Win64\" marker instead of
# at a fixed length, because the same folder can be spelled two ways (for example C:\Users\DARROW~1 and
# C:\Users\Darrow Lykos), and a fixed length would cut in the wrong place.
function Get-RelPath {
    param([string]$FullPath)
    $marker = "\Cronos\Binaries\Win64\"
    $i = $FullPath.IndexOf($marker, [StringComparison]::OrdinalIgnoreCase)
    if ($i -ge 0) { return $FullPath.Substring($i + $marker.Length) }
    return $FullPath.Substring($Win64.Length).TrimStart('\')
}

function New-Session {
    param([string]$Edition)
    $name = "{0}_{1}" -f (Get-Date -Format "yyyyMMdd_HHmmss"), $Edition
    $dir = Join-Path $BackupRoot $name
    New-Item -ItemType Directory -Force -Path (Join-Path $dir "files") | Out-Null
    New-Item -ItemType File -Force -Path (Join-Path $dir "manifest.txt") | Out-Null
    return $dir
}

# Records the target in the session manifest and copies the current file (if any) into the backup.
function Save-Backup {
    param([string]$Target, [string]$Session)
    $rel = Get-RelPath $Target
    $manifest = Join-Path $Session "manifest.txt"
    if (Test-Path -LiteralPath $Target -PathType Leaf) {
        $backup = Join-Path (Join-Path $Session "files") $rel
        New-Item -ItemType Directory -Force -Path (Split-Path $backup) | Out-Null
        Copy-Item -LiteralPath $Target -Destination $backup -Force
        Add-Content -LiteralPath $manifest -Value "REPLACED $rel"
    } else {
        Add-Content -LiteralPath $manifest -Value "ADDED $rel"
    }
}

function Set-FileWithBackup {
    param([string]$Source, [string]$Target, [string]$Session)
    Save-Backup -Target $Target -Session $Session
    New-Item -ItemType Directory -Force -Path (Split-Path $Target) | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Target -Force
    Write-Log ("  wrote " + (Get-RelPath $Target))
}

function Test-ModLine {
    param([string]$Line, [string[]]$Names)
    foreach ($n in $Names) {
        if ($Line -match ("^\s*" + [regex]::Escape($n) + "\s*:")) { return $true }
    }
    return $false
}

# Sets "<name> : 1" for each name, keeps every other line as it is.
function Set-ModsTxtEnabled {
    param([string[]]$Names, [string]$Session)
    if (-not (Test-Path -LiteralPath $ModsDir)) { throw "Mods folder not found: $ModsDir" }
    $lines = @()
    if (Test-Path -LiteralPath $ModsTxt) {
        Save-Backup -Target $ModsTxt -Session $Session
        $lines = @(Get-Content -LiteralPath $ModsTxt)
    } else {
        Save-Backup -Target $ModsTxt -Session $Session
    }
    # Drop lines for old mod names that these mods replace, so mods.txt never lists a mod that no longer exists.
    $oldNames = @(Get-LegacyNamesFor -Names $Names)
    if ($oldNames.Count -gt 0) {
        $lines = @($lines | Where-Object { -not (Test-ModLine -Line $_ -Names $oldNames) })
    }
    foreach ($name in $Names) {
        $found = $false
        $new = @()
        foreach ($line in $lines) {
            if ($line -match ("^\s*" + [regex]::Escape($name) + "\s*:")) {
                $found = $true
                $new += ("{0} : 1" -f $name)
            } else {
                $new += $line
            }
        }
        if (-not $found) { $new += ("{0} : 1" -f $name) }
        $lines = $new
    }
    Set-Content -LiteralPath $ModsTxt -Value $lines -Encoding ASCII
    Write-Log "  mods.txt: enabled $($Names -join ', ')"
}

function Get-PayloadMods {
    if (-not (Test-Path -LiteralPath $Payload)) { throw "Payload folder missing: $Payload" }
    return @(Get-ChildItem -LiteralPath $Payload -Directory | ForEach-Object { $_.Name })
}

# The mods this run works on: the -Mods list, or every mod in the payload.
function Get-ModNames {
    if ($SelectedMods) { return $SelectedMods }
    return Get-PayloadMods
}

# Moves the scope setting from an old mod folder to the new one, then removes the old folder (copy kept in backup).
function Update-LegacyMods {
    param([string]$Session, [string[]]$Names)
    foreach ($old in (Get-LegacyNamesFor -Names $Names)) {
        $new = $LegacyMods[$old]
        $oldFolder = Join-Path $ModsDir $old
        if (-not (Test-Path -LiteralPath $oldFolder)) { continue }
        $oldConfig = Join-Path $oldFolder "config.txt"
        $newConfig = Join-Path (Join-Path $ModsDir $new) "config.txt"
        if ((Test-Path -LiteralPath $oldConfig) -and -not (Test-Path -LiteralPath $newConfig)) {
            Set-FileWithBackup -Source $oldConfig -Target $newConfig -Session $Session
            Write-Log "  carried your scope setting from $old to $new"
        }
        $dest = Join-Path (Join-Path $Session "files\ue4ss\Mods") $old
        New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
        Copy-Item -LiteralPath $oldFolder -Destination $dest -Recurse -Force
        Remove-Item -LiteralPath $oldFolder -Recurse -Force
        Write-Log "  removed old mod folder $old (copy kept in backup)"
    }
}

# Stops before anything is written or backed up if a chosen mod is not in the payload.
function Assert-ModsAvailable {
    $names = @(Get-ModNames)
    if ($names.Count -eq 0) { throw "No mods to install." }
    foreach ($name in $names) {
        if (-not (Test-Path -LiteralPath (Join-Path $Payload $name) -PathType Container)) {
            throw "Mod '$name' was not found in $Payload. Nothing was installed."
        }
    }
}

function Install-ScriptMods {
    param([string]$Session)
    $names = @(Get-ModNames)
    Update-LegacyMods -Session $Session -Names $names
    foreach ($name in $names) {
        Write-Log "Script mod: $name"
        $modSource = Join-Path $Payload $name
        Push-Location -LiteralPath $modSource
        try { $relNames = @(Get-ChildItem -Recurse -File -Name) } finally { Pop-Location }
        foreach ($relInMod in $relNames) {
            # mod.json is the description shown in the app. It is not a game file.
            if ($relInMod -eq "mod.json") { continue }
            $target = Join-Path (Join-Path $ModsDir $name) $relInMod
            if ($relInMod -eq "config.txt" -and (Test-Path -LiteralPath $target)) {
                Write-Log "  kept your existing $name\config.txt"
                continue
            }
            Set-FileWithBackup -Source (Join-Path $modSource $relInMod) -Target $target -Session $Session
        }
    }
    Set-ModsTxtEnabled -Names $names -Session $Session
}

function Test-ZipHash {
    param([string]$Path, [string]$Expected)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Expected.ToUpper()) {
        throw "SHA-256 mismatch for $Path. Expected $($Expected.ToUpper()), got $actual. Nothing was installed."
    }
    Write-Log "  SHA-256 OK ($actual)"
}

function Install-Core {
    param([string]$Zip, [string]$Session)
    $tmp = Join-Path $env:TEMP ("ue4ss_extract_" + [guid]::NewGuid().ToString("N"))
    try {
        Expand-Archive -LiteralPath $Zip -DestinationPath $tmp -Force
        if (-not (Test-Path -LiteralPath (Join-Path $tmp "dwmapi.dll"))) {
            throw "dwmapi.dll not found at the top of $Zip. Nothing was installed."
        }
        # Relative names come from inside the folder, so no path-length arithmetic (8.3 short names can differ).
        Push-Location -LiteralPath $tmp
        try { $rels = @(Get-ChildItem -Recurse -File -Name) } finally { Pop-Location }
        foreach ($rel in $rels) {
            if ($rel -like "ue4ss\Mods\*") { continue }
            $target = Join-Path $Win64 $rel
            # The settings file comes from payload\ue4ss (Install-Settings), not from the zip.
            if ($rel -eq "ue4ss\UE4SS-settings.ini") { continue }
            Set-FileWithBackup -Source (Join-Path $tmp $rel) -Target $target -Session $Session
        }
    } finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

# Writes the tuned UE4SS-settings.ini (engine version 5.5, forced GUObjectArray iteration).
# Any existing settings file is backed up first, so custom settings are kept in the session folder.
function Install-Settings {
    param([string]$Session)
    $source = Join-Path $PayloadDir "ue4ss\UE4SS-settings.ini"
    if (-not (Test-Path -LiteralPath $source)) { throw "Settings file missing: $source" }
    $target = Join-Path $Ue4ss "UE4SS-settings.ini"
    Set-FileWithBackup -Source $source -Target $target -Session $Session
}

function Install-Standalone {
    param([string]$Zip, [string]$Expected)
    Assert-GameDir
    if (Test-GameRunning) { throw "The game is running. Close it, then run the installer again." }
    if (-not $CoreOnly) { Assert-ModsAvailable }
    # Check everything this install needs before anything is backed up or written.
    $settingsFile = Join-Path $PayloadDir "ue4ss\UE4SS-settings.ini"
    if (-not (Test-Path -LiteralPath $settingsFile)) { throw "Settings file missing: $settingsFile. Nothing was installed." }
    if (-not (Test-Path -LiteralPath $Zip)) { throw "UE4SS zip not found: $Zip" }
    Test-ZipHash -Path $Zip -Expected $Expected
    $what = if ($CoreOnly) { "UE4SS core" } else { "UE4SS core and script mods" }
    if (-not (Confirm-Step "Install $what into $Win64?")) { Write-Log "Cancelled. No change made."; return }
    $session = New-Session "Standalone"
    Write-Log "Standalone install. Backups: $session"
    Save-BeforeState -Session $session
    Install-Core -Zip $Zip -Session $session
    Install-Settings -Session $session
    if ($CoreOnly) {
        Write-Log "Core only: the mods in the game were left as they are."
    } else {
        Install-ScriptMods -Session $session
    }
    Write-Log "Standalone install finished. Start the game and check ue4ss\UE4SS.log."
}

function Install-UPlus {
    Assert-GameDir
    if (-not (Test-Path -LiteralPath (Join-Path $Win64 "dwmapi.dll"))) {
        throw "dwmapi.dll not found in $Win64. Install UE4SS first (UltraPlus or Standalone)."
    }
    if (Test-GameRunning) { throw "The game is running. Close it, then run the installer again." }
    Assert-ModsAvailable
    if (-not (Confirm-Step "Copy script mods and mods.txt lines into $ModsDir? UE4SS core is not touched.")) { Write-Log "Cancelled. No change made."; return }
    $session = New-Session "UPlus"
    Write-Log "U+ install. Backups: $session"
    Save-BeforeState -Session $session
    Install-ScriptMods -Session $session
    Write-Log "U+ install finished. Re-run after any UltraPlus update."
}

function Uninstall-Mods {
    param([string]$Edition)
    Assert-GameDir
    if (Test-GameRunning) { throw "The game is running. Close it, then run the uninstaller again." }
    if ($SelectedMods) {
        $chosen = @($SelectedMods)
    } else {
        $chosen = @(Get-PayloadMods)
    }
    # Old names are removed only together with the mod that replaced them. With no -Mods list, that is all of them.
    $names = @($chosen) + @(Get-LegacyNamesFor -Names $chosen)
    if (-not (Confirm-Step "Remove script mods [$($names -join ', ')] and their mods.txt lines?")) { Write-Log "Cancelled. No change made."; return }
    $session = New-Session "Uninstall$Edition"
    Write-Log "Uninstall. Backups: $session"
    foreach ($name in $names) {
        $folder = Join-Path $ModsDir $name
        if (Test-Path -LiteralPath $folder) {
            $dest = Join-Path (Join-Path $session "files\ue4ss\Mods") $name
            New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
            Copy-Item -LiteralPath $folder -Destination $dest -Recurse -Force
            Remove-Item -LiteralPath $folder -Recurse -Force
            Write-Log "  removed $name (copy kept in backup)"
        }
    }
    if (Test-Path -LiteralPath $ModsTxt) {
        Save-Backup -Target $ModsTxt -Session $session
        $lines = @(Get-Content -LiteralPath $ModsTxt)
        $keep = @($lines | Where-Object { -not (Test-ModLine -Line $_ -Names $names) })
        Set-Content -LiteralPath $ModsTxt -Value $keep -Encoding ASCII
        Write-Log "  mods.txt: removed lines for $($names -join ', ')"
    }
    return $session
}

# Records every file under the ue4ss folder before a standalone install (relative paths, one per line).
# Uninstall uses this list to tell files UE4SS created later (logs, layout files) from files that were there before.
function Save-BeforeState {
    param([string]$Session)
    $list = Join-Path $Session "before-files.txt"
    $rels = @()
    if (Test-Path -LiteralPath $Ue4ss) {
        Push-Location -LiteralPath $Ue4ss
        try { $rels = @(Get-ChildItem -Recurse -File -Name) } finally { Pop-Location }
    }
    Set-Content -LiteralPath $list -Value $rels -Encoding ASCII
}

# Removes folders under Root that are now empty. Mods is skipped, because mod folders belong to the user.
function Remove-EmptyFolders {
    param([string]$Root)
    if (-not (Test-Path -LiteralPath $Root)) { return }
    Push-Location -LiteralPath $Root
    try { $dirs = @(Get-ChildItem -Recurse -Directory -Name) } finally { Pop-Location }
    foreach ($rel in ($dirs | Sort-Object Length -Descending)) {
        if ($rel -like "Mods*") { continue }
        $full = Join-Path $Root $rel
        if ((Test-Path -LiteralPath $full) -and -not (Get-ChildItem -LiteralPath $full -Force)) {
            Remove-Item -LiteralPath $full -Force
        }
    }
}

# Returns @{ Fresh = <bool>; Session = <folder> }. Fresh means UE4SS was not installed before the standalone install.
# The newest install backup (standalone or U+). Backups that were already restored are renamed *_uninstalled.
function Get-LatestInstallSession {
    return Get-ChildItem -LiteralPath $BackupRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '_(Standalone|UPlus|RemoveAll)$' } |
        Sort-Object Name -Descending |
        Select-Object -First 1
}

# Puts back the files from one install backup. Returns $true when UE4SS was fresh (not installed before).
function Restore-Install {
    param([System.IO.DirectoryInfo]$Session)
    $dir = $Session.FullName
    $manifest = @(Get-Content -LiteralPath (Join-Path $dir "manifest.txt"))

    # A standalone install adds dwmapi.dll only when it was missing. Then UE4SS was not installed before.
    $fresh = ($Session.Name -like "*_Standalone") -and (@($manifest | Where-Object { $_ -eq "ADDED dwmapi.dll" }).Count -gt 0)
    if ($fresh) {
        if (Test-Path -LiteralPath $Ue4ss) {
            Remove-Item -LiteralPath $Ue4ss -Recurse -Force
            Write-Log "  removed the ue4ss folder (UE4SS was not installed before)"
        }
        $dw = Join-Path $Win64 "dwmapi.dll"
        if (Test-Path -LiteralPath $dw -PathType Leaf) {
            Remove-Item -LiteralPath $dw -Force
            Write-Log "  removed dwmapi.dll (UE4SS was not installed before)"
        }
        return $true
    }

    Write-Log "Restoring files from $dir"
    foreach ($line in $manifest) {
        if ($line -notmatch '^(REPLACED|ADDED) (.+)$') { continue }
        $kind = $Matches[1]
        $rel = $Matches[2]
        $target = Join-Path $Win64 $rel
        if ($kind -eq "REPLACED") {
            # The folder may be gone (after "remove everything"), so make sure it exists first.
            New-Item -ItemType Directory -Force -Path (Split-Path $target) | Out-Null
            Copy-Item -LiteralPath (Join-Path (Join-Path $dir "files") $rel) -Destination $target -Force
        } elseif (Test-Path -LiteralPath $target -PathType Leaf) {
            Remove-Item -LiteralPath $target -Force
        }
        Write-Log "  restored $rel ($kind)"
    }

    # Old mod folders that the install moved out of the way (for example GladiusMagFill before the rename).
    $oldMods = Join-Path $dir "files\ue4ss\Mods"
    if (Test-Path -LiteralPath $oldMods) {
        foreach ($d in @(Get-ChildItem -LiteralPath $oldMods -Directory)) {
            $target = Join-Path $ModsDir $d.Name
            if (-not (Test-Path -LiteralPath $target)) {
                Copy-Item -LiteralPath $d.FullName -Destination $target -Recurse -Force
                Write-Log "  restored old mod folder $($d.Name)"
            }
        }
    }

    # Mod folders this install created and left empty. The names come from the backup record, so this works
    # without the payload folder.
    $touchedMods = @($manifest | ForEach-Object {
        if ($_ -match '^(?:REPLACED|ADDED) ue4ss\\Mods\\([^\\]+)\\') { $Matches[1] }
    } | Select-Object -Unique)
    foreach ($name in ($touchedMods + $LegacyNames)) {
        $folder = Join-Path $ModsDir $name
        if (Test-Path -LiteralPath $folder) {
            Remove-EmptyFolders -Root $folder
            if (-not (Get-ChildItem -LiteralPath $folder -Force)) { Remove-Item -LiteralPath $folder -Force }
        }
    }

    # Files UE4SS created after the install (logs, layout files). Mods are skipped.
    $beforePath = Join-Path $dir "before-files.txt"
    if ((Test-Path -LiteralPath $Ue4ss) -and (Test-Path -LiteralPath $beforePath)) {
        $before = @{}
        foreach ($b in @(Get-Content -LiteralPath $beforePath)) { if ($b) { $before[$b] = $true } }
        Push-Location -LiteralPath $Ue4ss
        try { $now = @(Get-ChildItem -Recurse -File -Name) } finally { Pop-Location }
        foreach ($rel in $now) {
            if ($rel -like "Mods\*") { continue }
            if (-not $before.ContainsKey($rel)) {
                Remove-Item -LiteralPath (Join-Path $Ue4ss $rel) -Force
                Write-Log "  removed file created by UE4SS after the install: ue4ss\$rel"
            }
        }
        Remove-EmptyFolders -Root $Ue4ss
    } elseif (Test-Path -LiteralPath $Ue4ss) {
        Write-Log "  no file list from before the install, so UE4SS files created later were left in place"
    }
    return $false
}

# ---- Finding and removing any UE4SS install ----

# SHA-256 of the main DLL of every official release (checked 2026-12-06 against the GitHub release assets).
# Used only to put a version name on what was found. A build that is not listed is still recognised as UE4SS.
$KnownUE4SS = @{
    '3843D81A8280096B0DE3C750EEBF15507E374C250DC551CBF07E7BE7ACC1E2BA' = '4.0.0'
    '8AC18FBFFC1EF96B0662D4A2D537B3F224C26D65CAABA7989A9404C566102B26' = '3.0.1'
    '42990CF41297746956D512CA63A9187645F46FCBF304D25410E7B850D9CAA123' = '3.0.0'
    '8BF573BE46A78A16ADB64FD25F6A6D0DCFD946FE2FDF10E24C9D40848212DA93' = '2.5.2 (Standard build)'
    'D8761783ED2612A7F2CAC2F629562882FDA9F3C8B2BBA479DD00183605D4602E' = '2.5.2 (Xinput build)'
    'B762C775DA000F190836D641B6AF85656F537879B0C5BEF85D0057224EDB9A85' = '2.5.1 (Standard build)'
    '20084CB578C6E5D3D54D736C29555B948A0EA5B5070AE3E4DA1A97A2F94E36EA' = '2.5.1 (Xinput build)'
    'ED025BE0D03CC80967AEFB4885BE7D5495F7E1199CF62E8EB1C9DEF5EE4A447A' = '2.3.1 (Standard build)'
    '49B9AFD4EECEB54961309E2A16BA6F72EAE18DD38BB9ABB9D9C49527FB442E7F' = '2.3.1 (Xinput build)'
    '16E1AE29FD85FF68C4A0BADD9DFE63DEDCB91CD511F955CADBBEF4FD0B2559D9' = '2.3.0 (Standard build)'
    'F0C0E21836E3D216AE8AA3D32A6A43F01523524D5DF918B943C11CDCFC212E5A' = '2.3.0 (Xinput build)'
    '12A5DCEEC64795A6627EA83A0B0F4A5545D653E48B2A061C869247DA0F64FA2D' = '2.2.1 (Standard build)'
    '8C6C1EBEBCB5A88D91006B1CB52AF9E68A18CB3AB79402B45226F9405BAA9C77' = '2.2.1 (Xinput build)'
    '2A03DB20C4F930DFE741DFB028FFB7C51C6465D9AE1F22816CC881D90634581F' = '2.2.0 (Standard build)'
    '2E23214793231D56F84941E4F288FB73AF058CA2B17902B6DE4C96D18AAEDACA' = '2.2.0 (Xinput build)'
    '599C7B6469D43156EA5D75AF4120B7F2B0794D11F79750D689657090729347E2' = '2.1.1 (Standard build)'
    '5EF7E6E0BFE14AEF15FA7CC9B3BAFE082EB9995E2715DEA0E95E3181C80A5D59' = '2.1.1 (Xinput build)'
    'C6457D890376D52BB2C2FF6302EE826B7546365CE6EF85A948F589F5A8BFCBA9' = '2.1.0 (Standard build)'
    'C3E42A6B82B7DD810915E7EF177464DAC0DCB23908212C37290AD9A3BDC18EE5' = '2.1.0 (Xinput build)'
    'CDBBA1EBC7C0F4B706AF746743C4F98BE56C797852356DCDF7ED3BC811460274' = '1.3.5-RE (Standard build)'
    '7D9E1A0DCD25B27C6BEFA0F8DA69B723801D8FA441ED64D394111779E9511927' = '1.3.5-RE (Xinput build)'
}
$DumiModNames  = @('InfiniteAmmoCharges', 'FasterMovement', 'GladiusMagFill', 'DirectionalSprintBoost')
$BundledModNames = @('ActorDumperMod', 'BPML_GenericFunctions', 'BPModLoaderMod', 'CheatManagerEnablerMod', 'ConsoleCommandsMod',
                     'ConsoleEnablerMod', 'Keybinds', 'LineTraceMod', 'SplitScreenMod', 'jsbLuaProfilerMod', 'shared')

# A short name for the UE4SS DLL: its official version when the checksum is known, otherwise the build's commit id.
function Get-Ue4ssLabel {
    param([string]$DllPath)
    $hash = (Get-FileHash -LiteralPath $DllPath -Algorithm SHA256).Hash
    if ($KnownUE4SS.ContainsKey($hash)) { return "version " + $KnownUE4SS[$hash] }
    $pv = (Get-Item -LiteralPath $DllPath).VersionInfo.ProductVersion
    if ($pv) { return "a build that is not on the official list (commit $pv)" }
    return "a version that is not on the official list"
}

# Looks for UE4SS in the game's exe folder, in every layout it has used:
#   current:  dwmapi.dll (proxy) + ue4ss\UE4SS.dll, settings and Mods inside the ue4ss folder
#   3.0.x:    dwmapi.dll (proxy) + UE4SS.dll + UE4SS-settings.ini + Mods, all beside the game exe
#   2.x:      ue4ss.dll (Standard build) or xinput1_3.dll (Xinput build), plus UE4SS-settings.ini and Mods
# Nothing is changed. A DLL is only counted when it is clearly UE4SS: the proxy by its file properties, and a main DLL
# by its checksum or by sitting next to UE4SS-settings.ini.
function Find-UE4SS {
    $files = New-Object System.Collections.Generic.List[string]
    $folders = New-Object System.Collections.Generic.List[string]
    $installs = New-Object System.Collections.Generic.List[string]
    $modDirs = New-Object System.Collections.Generic.List[string]

    $proxies = @(Get-ChildItem -LiteralPath $Win64 -File -Filter *.dll -ErrorAction SilentlyContinue |
        Where-Object { $_.VersionInfo.ProductName -eq 'UE4SS Injection Proxy' })

    # Current layout: everything lives in the ue4ss folder.
    $newDll = Join-Path $Ue4ss "UE4SS.dll"
    $newIni = Join-Path $Ue4ss "UE4SS-settings.ini"
    if ((Test-Path -LiteralPath $newDll -PathType Leaf) -or (Test-Path -LiteralPath $newIni -PathType Leaf)) {
        if (Test-Path -LiteralPath $newDll -PathType Leaf) { $installs.Add("UE4SS " + (Get-Ue4ssLabel $newDll) + ", in the ue4ss folder") }
        else { $installs.Add("the leftovers of a UE4SS install in the ue4ss folder (no UE4SS.dll)") }
        $folders.Add($Ue4ss)
        $modDirs.Add($ModsDir)
    }

    # Older layouts: the files sit beside the game exe.
    $rootIni = Join-Path $Win64 "UE4SS-settings.ini"
    $rootHasIni = Test-Path -LiteralPath $rootIni -PathType Leaf
    $rootFound = $false
    foreach ($n in 'UE4SS.dll', 'xinput1_3.dll') {
        $p = Join-Path $Win64 $n
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { continue }
        $known = $KnownUE4SS.ContainsKey((Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash)
        $big = (Get-Item -LiteralPath $p).Length -gt 1MB
        if ($known -or ($rootHasIni -and $big)) {
            $installs.Add("UE4SS " + (Get-Ue4ssLabel $p) + ", beside the game exe ($n, older layout)")
            $files.Add($p); $rootFound = $true
        }
    }
    if ($rootFound) {
        if ($rootHasIni) { $files.Add($rootIni) }
        $log = Join-Path $Win64 "UE4SS.log"
        if (Test-Path -LiteralPath $log -PathType Leaf) { $files.Add($log) }
        $rootMods = Join-Path $Win64 "Mods"
        if (Test-Path -LiteralPath (Join-Path $rootMods "mods.txt") -PathType Leaf) { $folders.Add($rootMods); $modDirs.Add($rootMods) }
    }

    # The proxy DLL belongs to UE4SS in every layout, and is a leftover on its own when UE4SS.dll is gone.
    if ($proxies.Count -gt 0) {
        if ($installs.Count -eq 0) { $installs.Add("a UE4SS proxy DLL ($($proxies.Name -join ', ')) with no UE4SS.dll next to it") }
        foreach ($p in $proxies) { $files.Add($p.FullName) }
    }

    return [pscustomobject]@{
        Installs = @($installs)
        Files    = @($files | Select-Object -Unique)
        Folders  = @($folders | Select-Object -Unique)
        ModDirs  = @($modDirs | Select-Object -Unique)
    }
}

# Writes what Find-UE4SS found, in plain words.
function Show-Ue4ssDetection {
    param($Found)
    Write-Log "Found:"
    foreach ($i in $Found.Installs) { Write-Log "  - $i" }
    Write-Log "Would be removed:"
    foreach ($f in $Found.Files) { Write-Log ("  file    {0}  ({1:N0} bytes)" -f (Get-RelPath $f), (Get-Item -LiteralPath $f).Length) }
    foreach ($d in $Found.Folders) {
        $all = @(Get-ChildItem -LiteralPath $d -Recurse -File -Force -ErrorAction SilentlyContinue)
        $bytes = ($all | Measure-Object Length -Sum).Sum
        Write-Log ("  folder  {0}\  ({1} files, {2:N1} MB)" -f (Get-RelPath $d), $all.Count, ($bytes / 1MB))
    }
    $dumi = @(); $bundled = @(); $other = @()
    foreach ($md in $Found.ModDirs) {
        if (-not (Test-Path -LiteralPath $md)) { continue }
        foreach ($m in Get-ChildItem -LiteralPath $md -Directory -ErrorAction SilentlyContinue) {
            if ($DumiModNames -contains $m.Name) { $dumi += $m.Name }
            elseif ($BundledModNames -contains $m.Name) { $bundled += $m.Name }
            else { $other += $m.Name }
        }
    }
    $dumi = @($dumi | Sort-Object -Unique); $bundled = @($bundled | Sort-Object -Unique); $other = @($other | Sort-Object -Unique)
    Write-Log "Mods inside, which go too:"
    Write-Log ("  from this installer : " + $(if ($dumi.Count) { $dumi -join ', ' } else { "none" }))
    Write-Log ("  bundled with UE4SS  : " + $(if ($bundled.Count) { $bundled -join ', ' } else { "none" }))
    Write-Log ("  other mods          : " + $(if ($other.Count) { $other -join ', ' } else { "none" }))
    if (@($other | Where-Object { $_ -like 'UltraPlus*' }).Count -gt 0) {
        Write-Log "  NOTE: UltraPlus is installed. Removing UE4SS switches UltraPlus off until it is reinstalled."
    }
    Write-Log "Not touched: the game files, pak mods in Content\Paks\~mods, and other DLLs such as ReShade."
}

# Backs up and removes UE4SS and every mod inside it. Returns $true when something was removed.
function Remove-Ue4ssEverything {
    Assert-GameDir
    if (Test-GameRunning) { throw "The game is running. Close it, then run this again." }
    $found = Find-UE4SS
    if ($found.Installs.Count -eq 0) { Write-Log "No UE4SS install was found in $Win64. Nothing to remove."; return $false }
    Show-Ue4ssDetection -Found $found
    if (-not (Confirm-Step "Remove UE4SS and all the mods listed above? A backup is made first and Undo restores it.")) { Write-Log "Cancelled. No change made."; return $false }

    $session = New-Session "RemoveAll"
    Write-Log "Remove everything. Backups: $session"

    # Copy every file into the backup first, and check the copies, before anything is deleted.
    $all = New-Object System.Collections.Generic.List[string]
    foreach ($f in $found.Files) { if (Test-Path -LiteralPath $f -PathType Leaf) { $all.Add($f) } }
    foreach ($d in $found.Folders) { foreach ($f in Get-ChildItem -LiteralPath $d -Recurse -File -Force) { $all.Add($f.FullName) } }
    foreach ($f in $all) { Save-Backup -Target $f -Session $session }
    foreach ($f in $all) {
        $b = Join-Path (Join-Path $session "files") (Get-RelPath $f)
        if (-not (Test-Path -LiteralPath $b -PathType Leaf) -or (Get-Item -LiteralPath $b).Length -ne (Get-Item -LiteralPath $f).Length) {
            throw "The backup of $(Get-RelPath $f) is incomplete, so nothing was removed. The partial backup is in $session."
        }
    }
    Write-Log "  backed up $($all.Count) files"

    foreach ($f in $found.Files) { if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force; Write-Log ("  removed " + (Get-RelPath $f)) } }
    foreach ($d in $found.Folders) { if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force; Write-Log ("  removed " + (Get-RelPath $d) + "\") } }

    $left = Find-UE4SS
    if ($left.Installs.Count -gt 0) { Write-Log "  WARNING: something is still detected: $($left.Installs -join '; ')" }
    return $true
}

function Invoke-CheckUpdate {
    $api = "https://api.github.com/repos/UE4SS-RE/RE-UE4SS/releases/latest"
    $headers = @{ "User-Agent" = "CronosModsInstaller" }
    $release = Invoke-RestMethod -Uri $api -Headers $headers
    $asset = $release.assets | Where-Object { $_.name -like "UE4SS_v*.zip" } | Select-Object -First 1
    if (-not $asset) { throw "No UE4SS_v*.zip asset in release $($release.tag_name)." }

    Write-Log ("Latest UE4SS release: {0} (published {1})" -f $release.tag_name, $release.published_at)
    Write-Log ("Asset: {0}, {1} bytes" -f $asset.name, $asset.size)
    if ($release.tag_name -eq "v4.0.0") { Write-Log "This is the pinned version." }

    $published = $null
    if ($asset.digest) {
        $published = ($asset.digest -replace '^sha256:', '').ToUpper()
        Write-Log "GitHub SHA-256: $published"
    } else {
        Write-Log "GitHub did not publish a SHA-256 for this asset. The hash is checked by you after download."
    }

    if (-not (Read-YesNo "Download $($release.tag_name) and install it as Standalone? Nothing installs until you say yes")) {
        Write-Log "No change made."
        return
    }
    if (Test-GameRunning) { throw "The game is running. Close it, then run the update again." }

    $dl = Join-Path $DataDir "downloads"
    New-Item -ItemType Directory -Force -Path $dl | Out-Null
    $zipPath = Join-Path $dl $asset.name
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $zipPath -Headers $headers -UseBasicParsing
    $actual = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
    Write-Log "Downloaded $zipPath"
    Write-Log "Downloaded SHA-256: $actual"

    if ($published) {
        if ($published -ne $actual) { throw "Hash does not match GitHub's SHA-256. Not installed. Delete $zipPath." }
        Write-Log "  matches GitHub's SHA-256"
    } elseif (-not (Read-YesNo "Does $actual match the SHA-256 shown on the release page?")) {
        Write-Log "Not installed. Delete $zipPath if you do not need it."
        return
    }

    Install-Standalone -Zip $zipPath -Expected $actual
}

# ---- Entry point ----

if ($Action -eq "CheckUpdate") {
    Invoke-CheckUpdate
    return
}

if (-not $Edition -and $Action -notin "Uninstall", "Detect", "RemoveAll") {
    Write-Host "1) Standalone  (UE4SS core and script mods)"
    Write-Host "2) U+ edition  (script mods only, UE4SS core is never touched)"
    $pick = Read-Host "Choose 1 or 2"
    if ($pick -eq "1") { $Edition = "Standalone" } elseif ($pick -eq "2") { $Edition = "UPlus" } else { throw "No edition chosen." }
}

switch ($Action) {
    "Install" {
        if ($Edition -eq "Standalone") {
            Install-Standalone -Zip $UE4SSZip -Expected $ExpectedSha256
        } else {
            Install-UPlus
        }
    }
    "Uninstall" {
        # Restores the newest install (standalone or U+), whichever it was.
        Assert-GameDir
        if (Test-GameRunning) { throw "The game is running. Close it, then run the uninstaller again." }
        $session = Get-LatestInstallSession
        if (-not $session) { throw "No install backup found in $BackupRoot. Use RemoveMod to remove only the mod files." }
        $kind = if ($session.Name -like "*_UPlus") { "U+ edition install" } elseif ($session.Name -like "*_RemoveAll") { "remove-everything" } else { "standalone install" }
        if (-not (Confirm-Step "Restore the files from the last $kind backup ($($session.Name))?")) { Write-Log "Cancelled. No change made."; return }
        $fresh = Restore-Install -Session $session
        if ($fresh) {
            Remove-Item -LiteralPath $session.FullName -Recurse -Force
            Write-Log "Removed the backup folder for this install."
        } else {
            Rename-Item -LiteralPath $session.FullName -NewName ($session.Name + "_uninstalled")
            Write-Log "Backup kept as $($session.Name)_uninstalled."
        }
        Write-Log "Uninstall finished."
    }
    "Detect" {
        # Reports any UE4SS install and changes nothing. Exit code 4 means none was found.
        Assert-GameDir
        $found = Find-UE4SS
        if ($found.Installs.Count -eq 0) { Write-Log "No UE4SS install was found in $Win64."; exit 4 }
        Show-Ue4ssDetection -Found $found
    }
    "RemoveAll" {
        # Removes UE4SS (any known layout) and every mod inside it, after a full backup. "Undo" restores it.
        $removed = Remove-Ue4ssEverything
        if ($removed) { Write-Log "UE4SS and its mods were removed. Use Undo to put them back." }
        else { exit 4 }
    }
    "RemoveMod" {
        # Removes only the payload mods' files and mods.txt lines. UE4SS stays in place.
        Uninstall-Mods -Edition $Edition | Out-Null
        Write-Log "Mod removed. UE4SS was left in place."
    }
}
