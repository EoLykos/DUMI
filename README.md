# Darrow's UE4SS Mods Installer (DUMI)

An installer for Unreal Engine games that installs [UE4SS](https://github.com/UE4SS-RE/RE-UE4SS) and Lua mods. The first version targets Cronos: The New Dawn.

## What's in this repository

- `App\CronosModsInstaller.cs`: the Windows app (a window with buttons). It runs the installer script.
- `App\build.ps1`: builds the app with the C# compiler that comes with Windows.
- `App\app.ico`: the app's icon.
- `Installer\Install-CronosMods.ps1`: the installer script, which does the work. It's plain PowerShell and easy to read.
- `Installer\payload\`: the mod files and the UE4SS settings file the installer writes.

The repository doesn't include the built `.exe` or the UE4SS zip. You build the app yourself, following the steps below.

## Build the app

1. Install nothing extra. Windows includes the C# compiler this uses (.NET Framework 4).
2. Download or clone this repository, and keep the `App` and `Installer` folders together.
3. Open PowerShell in the `App` folder and run:

   ```
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```

4. The built app is written to `Installer\CronosModsInstaller.exe`.

The current version also expects the pinned UE4SS release at `Installer\core\UE4SS_v4.0.0.zip`. That zip isn't in this repository, so download it from the [UE4SS releases page](https://github.com/UE4SS-RE/RE-UE4SS/releases/tag/v4.0.0). Its SHA-256 is `251AD0D1381A241750E036F5918CBF2B5D7EC58EBC608CB2DD09D459D0C81E45`. A future version will download and check this file automatically.

## Using the app

1. Close the game.
2. Run `CronosModsInstaller.exe`. Windows may show a warning because the app isn't signed. Click "More info", then "Run anyway".
3. Check the game folder at the top, and use "Choose..." if it's wrong.
4. Click the button for what you want to do.

## Source and review

All code is here. The `.exe` is built from `App\CronosModsInstaller.cs` by `App\build.ps1`. The installer script is `Installer\Install-CronosMods.ps1`. Please read the source before running any build.

## Status

- Standalone and U+ installs work on Steam installs of the game.
- Epic Games and GOG installs are not yet tested.
- Mod versions are listed in the repository history.

## License

Not yet chosen.
