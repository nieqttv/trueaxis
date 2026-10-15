# TrueAxis

Use any wheel, gamepad, or your mouse and keyboard as an Xbox 360 controller on Windows 10 and 11.

TrueAxis reads the device with SDL2 and sends it to games as a virtual Xbox 360 controller through the
[ViGEmBus](https://github.com/nefarius/ViGEmBus) driver. Mouse steering works like
[rlm2c](https://github.com/bozbez/rlm2c): by mouse speed over a short window, or by position. It is one exe that is also its own installer and updater.

## Build

Needs the .NET SDK (8 or newer) on Windows. The app itself targets .NET Framework 4.8, which every Windows 10 and 11
already has.

```powershell
dotnet build src/TrueAxis.csproj -c Release
```

The output is `src/bin/Release/net48/TrueAxis.exe`. Named `TrueAxisSetup.exe`, or started with `--install`, the same
exe opens the installer.

## Layout

| Folder | What is in it |
| --- | --- |
| `src/Core` | Settings files (same format as 4.x), paths, install and update, tray, autostart, themes |
| `src/Engine` | Reading controllers and the mouse, mapping and steering curves, the virtual controller, wheel hardware, macros, updates |
| `src/Views` | The Drive, Wheel (or Mouse) and Setup pages and the sheets that open over them |
| `src/Themes` | Colors, controls and icons, shared with Taelo |
| `src/Native` | SDL2 and the MOZA SDK, embedded into the exe and unpacked on first use |
| `tools` | `make_icon.py` draws the app icon; `JsonCheck` checks that settings files round-trip byte for byte |

## How input flows

One input thread reads every opened controller, maps the values and submits them to the virtual controller in the same
step: every millisecond while active, on a high-resolution timer. The window only reads the latest values to draw them,
so the UI never sits between the wheel and the game.

## Settings

Settings, button mappings and macros live in `%AppData%\TrueAxis`, in the same files 4.x used. Updates and reinstalls
never touch them; uninstalling keeps them unless you choose to remove them.
