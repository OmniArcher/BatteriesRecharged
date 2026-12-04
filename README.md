# Batteries Recharged

An SPT 4.1.x mod. Powered devices need real batteries: night vision, thermals, flashlights, lasers, headsets and
(optionally) red dots. Batteries drain in raid, and rechargeable ones charge at a new hideout area.

It has a **client plugin** (BepInEx) and a **server mod**. You need both.

## Features

- Powered devices have a battery slot. Without power they do not work: a dead thermal shows a black screen, and a
  dead headset gives muffled hearing.
- New batteries: CR123A, CR2032, AAA, RCR123A, 18650, rechargeable AA and AAA. Vanilla AA and D batteries get a charge.
- Sealed battery packs. Right-click and **Unpack**, also in raid.
- Batteries and packs in loot containers and on the floor. Bots use batteries and can carry spares.
- Mechanic sells packs and barters rechargeable batteries.
- **Charging Station**: a new hideout area with 3 levels (2, 4 and 6 bays).
- On / Off switches for goggles, headsets, scopes and red dots.
- Low battery signs: lights and lasers fade from 30% charge and flicker below 5%, night vision gets noisy, headsets
  beep, and the battery bar in thermal scopes blinks.
- Quick battery change in raid (default key `;`).
- Own 3D models for the batteries, packs and the station.

## Install

1. Close the game, the launcher and the SPT server.
2. Back up your profile (`SPT_Runtime\user\profiles`).
3. Extract the zip into your SPT folder (the folder with `EscapeFromTarkov.exe`).
4. Start the server, then the game.

You get these folders:

- `BepInEx\plugins\BatteriesRecharged`
- `SPT_Runtime\user\mods\BatteriesRecharged`

## Update

Extract the new zip over the old files. This replaces `config.json`, so keep a copy of your changed settings.

## Remove

The mod adds items and a hideout area to your profile. **Removal has not been tested.** Restore the profile backup
that you made before you installed the mod, then delete the two folders.

## Settings

- Server: `SPT_Runtime\user\mods\BatteriesRecharged\config.json`. Each setting has a comment. Restart the server
  after a change. Examples: drain speed, runtime hours for each device type, red dots on or off, loot amount, bot
  spare chances, charge times.
- Client: press **F12** in game. Examples: quick change key, headset beep, light dimming, battery messages.

## Compatibility

Optional. None of these is required.

| Mod | Notes |
| --- | --- |
| Fika | **Experimental.** It has not been tested with two clients. |
| BorkelRNVG | Dead and low battery effects work on its night vision. |
| Better Flashlights | Its default intensity becomes 5 and its auto flickering is locked off. |
| Lots of Loot Redux | Battery packs spawn full. |

The client plugin talks only to your own SPT server (to read the mod's settings and, with the test tools on, to set a
battery charge). With Fika, it sends battery charge to the other players in your raid.

## Report a bug

Set `debugLogging` to `true` in `config.json`, and turn on **Debug logging** in F12 (Advanced settings). Reproduce the
bug. Send `BepInEx\LogOutput.log` and the server log.

## Build from source

You need the .NET 10 SDK and an installed SPT 4.1.x.

```
dotnet build BatteriesRecharged.Client -c Release -p:SptDir="C:\SPT"
dotnet build BatteriesRecharged.Fika.Client -c Release -p:SptDir="C:\SPT"
dotnet build BatteriesRecharged.Server -c Release -p:SptDir="C:\SPT"
```

A build also copies the files into that SPT folder. The Fika project needs Fika installed. The model bundle is built
from `Art\Unity` with Unity 2022.3.43f1 (menu: the script `BuildModBundle`). The sources of the models are in `Art`.

## License

MIT. See [LICENSE](LICENSE). The license does not cover `Art\Sound\beep2.mp3`.
