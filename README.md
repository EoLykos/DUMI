# Darrow's UE4SS Mods Installer (DUMI)

An installer for Unreal Engine games that installs [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS) and Lua mods. The first version targets Cronos: The New Dawn.

## What's in this repository

- `App\CronosModsInstaller.cs`: the Windows app (a window with buttons). It runs the installer script.
- `App\build.ps1`: builds the app with the C# compiler that comes with Windows.
- `App\app.ico`: the app's icon.
- `Installer\Install-CronosMods.ps1`: the installer script, which does the work. It's plain PowerShell and easy to read.
- `Installer\payload\`: the mod files and the UE4SS settings file the installer writes.

The repository doesn't include the built `.exe` or the UE4SS zip. The app downloads UE4SS itself.
## Mods
Both mods are plain Lua scripts under `Installer\payload\ue4ss\Mods\`. Each has a `config.txt` you can edit. Restart the game after a change.
### InfiniteAmmoCharges
Refills a weapon's magazine to full after each shot. Reserve ammo is never touched. `scope=all` applies it to every weapon that uses the game's ammo component (base-game guns and the shotgun included), and `scope=gladius` limits it to the Lazarus Gladius.
### DirectionalSprintBoost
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
2. Download or clone this repository, and keep the `App` and `Installer` folders together.
3. Open PowerShell in the `App` folder and run:

   ```
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

4. The built app is written to `Installer\DUMI.exe`.

## UE4SS download

When you click an install button, the app downloads UE4SS 4.0.0 from its [GitHub release](https://github.com/UE4SS-RE/RE-UE4SS/releases/tag/v4.0.0). It checks the file's SHA-256 against this value before installing anything:

`251AD0D1381A241750E036F5918CBF2B5D7EC58EBC608CB2DD09D459D0C81E45`

The verified copy is kept in `%LOCALAPPDATA%\CronosModsInstaller\downloads`. If the download or the check fails, nothing is installed.

## Using the app

1. Close the game.
2. Run `DUMI.exe`. Windows may show a warning because the app isn't signed. Click "More info", then "Run anyway".
3. Check the game folder at the top, and use "Choose..." if it's wrong.
4. Click the button for what you want to do.

## Source and review

All code is here. The `.exe` is built from `App\CronosModsInstaller.cs` by `App\build.ps1`. The installer script is `Installer\Install-CronosMods.ps1`. Please read the source before running any build.

## Status

- Standalone install (UE4SS and InfiniteAmmoCharges) tested on a Steam install of the game.
- DirectionalSprintBoost tested in the base game and in Lazarus. It has not yet been tested through DUMI's installer, only by copying the files into the game.
- U+ install and uninstall tested.
- Epic Games and GOG installs are not yet tested.

## License

Not yet chosen.
