# Darrow's UE4SS Mods Installer (DUMI)

An installer for Unreal Engine games that installs [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS) and Lua mods. The first version targets Cronos: The New Dawn.

## What's in this repository

- `App\CronosModsInstaller.cs`: the Windows app (a window with a mod list and buttons). It runs the installer script.
- `App\build.ps1`: builds the app with the C# compiler that comes with Windows, and embeds the installer script in it.
- `App\app.ico`: the app's icon.
- `Installer\Install-CronosMods.ps1`: the installer script, which does the work. It's plain PowerShell and easy to read.
- `Installer\payload\`: the mod files, the UE4SS settings file, and `manifest.json`, the list of mods and files with their SHA-256 hashes. The app downloads from here.
- `Tools\Make-Manifest.ps1`: rebuilds `manifest.json` after a mod changes, and checks the files on GitHub against it.
- `.gitattributes`: keeps the payload files byte-for-byte, so the hashes stay valid.

The repository doesn't include the built `.exe` or the UE4SS zip. The app downloads UE4SS and the mods itself.
## Mods
The mods are plain Lua scripts under `Installer\payload\ue4ss\Mods\`. Each mod has a `mod.json` (name, version, summary, description) and a `config.txt` you can edit. Restart the game after a change.
### InfiniteAmmoCharges
Refills a weapon's magazine to full after each shot. Reserve ammo is never touched. `scope=all` applies it to every weapon that uses the game's ammo component (base-game guns and the shotgun included), and `scope=gladius` limits it to the Lazarus Gladius.
### FasterMovement
Speeds up the player when moving straight ahead of the camera. Strafing and diagonal movement (W+A, W+D) stay at normal speed, so turning corners still feels right.
- The game's own speed multiplier is used, because the game resets `MaxWalkSpeed` every frame. The game applies that multiplier twice, so the mod sends the square root of your setting. Each number in the config is the real speed change: `1.4` means 40% faster.
- It picks a profile by checking which character is loaded: the base game or the Lazarus DLC. Each profile has its own walk and sprint boost.
- Settings (`config.txt`, range 1.0 to 3.0, 1.0 means no boost):

  | Setting | Default | Meaning |
  |---|---|---|
  | `base_walk` | 1.4 | Walk boost in the base game |
  | `base_sprint` | 1.4 | Sprint boost in the base game |
  | `lazarus_walk` | 1.0 | Walk boost in Lazarus |
  | `lazarus_sprint` | 1.15 | Sprint boost in Lazarus |
  | `angle` | 30 | Degrees from the camera direction within which the boost turns on |
  | `angle_exit` | 31 | Degrees at which the boost turns off again |

- Lazarus walking is left at 1.0 on purpose. That character's walk animation has a limp and looks wrong at higher speeds. You can raise `lazarus_walk` anyway.
- The script polls every 150 ms. A faster loop (16 ms) crashed the game, because UE4SS ran out of callback slots.

## Build the app

1. Install nothing extra. Windows includes the C# compiler this uses (.NET Framework 4).
2. Download or clone this repository, and keep the `App` and `Installer` folders together. The build reads `Installer\Install-CronosMods.ps1`.
3. Open PowerShell in the `App` folder and run:

   ```
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

4. The built app is written to `Installer\DUMI.exe`.

The build embeds `Installer\Install-CronosMods.ps1` inside the exe, so `DUMI.exe` works when copied on its own. It needs nothing beside it. When it runs, the app writes that script to `%LOCALAPPDATA%\CronosModsInstaller\bin` and runs it from there with PowerShell. The script in `bin` is always a byte-for-byte copy of the one built into the exe.

## UE4SS download

When you click an install button, the app downloads UE4SS 4.0.0 from its [GitHub release](https://github.com/UE4SS-RE/RE-UE4SS/releases/tag/v4.0.0). It checks the file's SHA-256 against this value before installing anything:

`251AD0D1381A241750E036F5918CBF2B5D7EC58EBC608CB2DD09D459D0C81E45`

The verified copy is kept in `%LOCALAPPDATA%\CronosModsInstaller\downloads`. If the download or the check fails, nothing is installed.

## Where the mods come from

The app doesn't carry the mods. When it opens, it downloads `manifest.json` from this repository (`Installer/payload/manifest.json` on the `main` branch) and shows the mods listed there. Nothing is ticked by default.

Before it installs anything, the app checks the files it downloaded:
- Every file is hashed with SHA-256 and compared with the manifest. A file that doesn't match is refused, and nothing is installed.
- Paths must stay inside `ue4ss/Mods/<mod>/`. Only `.lua`, `.txt`, and `.ini` files are accepted, with size limits. Anything else in the manifest makes the app refuse the list.
- Only `https` addresses are used for downloads.
- Verified files are cached in `%LOCALAPPDATA%\CronosModsInstaller\cache`, and the last good mod list is kept there too, so an install can run offline after the first download.

The hashes live in the same repository as the mods, so they protect against corrupted or half-uploaded files. They don't protect against someone who controls the repository. The mods are Lua scripts that run inside the game, so read them before you install them. They are all in this repository.

## Using the app

1. Close the game.
2. Run `DUMI.exe`. Windows may show a warning because the app isn't signed. Click "More info", then "Run anyway".
3. Check the game folder at the top, and use "Choose..." if it's wrong.
4. Tick the mods you want. Click a mod to read what it does.
5. Click **Install UE4SS + selected mods**, or **Install selected mods only** if UE4SS is already installed (for example by UltraPlus).
6. To remove mods, tick them and click **Remove selected mods**. **Undo the last install** restores the backup the last install made.

Every file the installer replaces is copied to a backup folder first (`%LOCALAPPDATA%\CronosModsInstaller\backups`).

## Updating a mod (for the maintainer)

1. Change the files under `Installer\payload`, and the `version` in the mod's `mod.json`.
2. Run `Tools\Make-Manifest.ps1` to rewrite `manifest.json`.
3. Upload the changed files with GitHub's **Upload files** (don't paste file contents into the web editor, because that can change line endings and break the hashes).
4. After a few minutes, run `Tools\Make-Manifest.ps1 -Verify` to check that GitHub serves exactly what the manifest lists.

## Source and review

All code is here. The `.exe` is built from `App\CronosModsInstaller.cs` by `App\build.ps1`. The installer script is `Installer\Install-CronosMods.ps1`. Please read the source before running any build.

## Status

- Standalone install (UE4SS and InfiniteAmmoCharges) tested on a Steam install of the game.
- FasterMovement tested in the base game and in Lazarus.
- The mod list, download checks, and the install, remove, and undo actions are tested on a fake game folder. The mod list loads from GitHub, and each file is verified against the manifest. "Remove selected mods" is tested through the window on a Steam install of the game.
- "Install UE4SS + selected mods" and the UE4SS update button have been tested only on a fake game folder, not yet through the window on a real install.
- U+ install and uninstall (the older all-mods version) were tested on a real game install.
- Epic Games and GOG installs are not yet tested.

## License

MIT. See the `LICENSE` file. It covers the app, the installer script, the tools, and the mods in this repository. It doesn't cover UE4SS, which the app downloads from its own project (also MIT), or the game itself.
