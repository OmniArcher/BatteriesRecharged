# Batteries Recharged

An SPT 4.1.x mod. Powered devices need real batteries: night vision, thermals, flashlights, lasers, headsets and
(optionally) red dots. Batteries drain in raid, and rechargeable ones charge at a new hideout area.

It has a **client plugin** (BepInEx) and a **server mod**. You need both.

**SPT 4.0.x** has its own zip (`...-SPT4.0.x.zip`) and is experimental: the server mod loads on SPT 4.0.13, but the
client plugin has not been tested in game, and there is no Fika support. In that zip and install, read
`SPT\user` where this file says `SPT_Runtime\user`.

## Features

- Powered devices have a battery slot. Without power they do not work: a dead thermal shows a black screen, and a
  dead headset gives muffled hearing.
- New batteries: CR123A, CR2032, AAA, RCR123A, 18650, rechargeable AA and AAA. Vanilla AA and D batteries get a charge.
- Sealed battery packs. Right-click and **Unpack**, also in raid.
- Batteries and packs in loot containers and on the floor. Bots use batteries and can carry spares.
- Mechanic sells packs and barters rechargeable batteries.
- **Charging Station**: a new hideout area with 3 levels (2, 4 and 6 battery bays); level 2 and up also add a
  **Wireless charger** bay and a **USB charger** bay (for the multimeter).
- On / Off switches for goggles, headsets, scopes and red dots.
- Low battery signs: lights and lasers fade from 30% charge and flicker below 5%, night vision gets noisy, headsets
  beep, and the battery bar in thermal scopes blinks.
- Quick battery change in raid (default key `;`).
- **Drop-check** (with F12 "Realistic battery charge" on): right-click a loose battery and listen. A full one gives a
  dull thud, a flat one clatters.
- **Portable multimeter** (Mechanic, tech loot; fits the special slots): right-click a loose battery and select
  **MEASURE** to read its voltage and charge. Your character remembers the reading (with "Realistic battery charge",
  the battery shows `~78%`) until the battery drains further; the Intellect skill makes this last longer and gains points
  from each reading. The multimeter has its own charge: charge it in the Charging Station.
- **Damaged devices** (needs Component Wear): worn lights flicker and dim, worn scopes and goggles get static and
  brownouts, and a broken device does not work.
- **Brutal Realistic** (F12, off by default): bullet hits wear lights, lasers, sights and goggles. Bots carry worn
  devices too. Read the note under Settings.
- **Wireless devices** (Peltor TEP-300 earbuds, now sold by Mechanic and tradeable on the flea market, FLIR RS-32,
  MP-155 Ultima, Cyclone Shakhin): a sealed built-in cell instead of battery slots. Put the whole device in a
  **wireless bay** of the Charging Station (level 2 and up, in the vanilla hideout screen; M&IT's screen does not show
  it yet) to charge it. The cell is filled in loot, on bots, on purchases and in old saves. The examine window shows
  its charge directly ("Battery Charge").
- **More cells**: some devices (PEQ-2, X400, Zenit 2D, Zeus-Pro, GPNVG-18, ComTac headsets) take 2 to 4 batteries.
- **devices.json** in the server mod folder: change which devices take batteries, which cell types fit, cell counts and
  runtime, one line per device: `"<item ID>": { "cells": 2, "cellType": ["AA", "AAA"] }`. Other mods can ship a
  `batteriesrecharged.json` to add their devices.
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

The mod adds items to your profile. Restore the profile backup that you made before you installed the mod, or keep
your progress and remove only the mod's items:

1. Close the game, the launcher and the SPT server.
2. Back up your profiles (`SPT_Runtime\user\profiles`).
3. Delete both folders: `BepInEx\plugins\BatteriesRecharged` and `SPT_Runtime\user\mods\BatteriesRecharged`.
   Delete the folders themselves: an empty folder in `user\mods` gives an error at server start.
4. Optional: delete the settings, `BepInEx\config\com.omnia.batteriesrecharged.cfg` and the `BatteriesRecharged*`
   files next to it.
5. Open `SPT_Runtime\SPT_Data\configs\core.json` and set `"removeModItemsFromProfile": true`.
6. Start the server once. It deletes the mod's items (batteries, packs, multimeter) from your profiles: the server log
   shows a "Deleting item id" line for each. Your devices and vanilla batteries stay.
7. Stop the server and set `removeModItemsFromProfile` back to `false`.

Step 5 is needed: without it the server says "DO NOT USE THIS PROFILE" for every profile that has one of the mod's
items, also a battery inside a device. The setting works on all profiles in `user\profiles`, and it also removes the
items of other mods that you removed. To keep a profile untouched, move it out of the folder before step 6.

Remove both parts. With only the server part, devices work without batteries and their battery slots look empty. With
only the client part, the client switches itself off and writes a warning to the BepInEx log (1.1.1 and later).

## Settings

- Server: `SPT_Runtime\user\mods\BatteriesRecharged\config.json`. Each setting has a comment. Restart the server
  after a change. Examples: drain speed, runtime hours for each device type, red dots on or off, loot amount, bot
  spare chances, charge times.
- Client: press **F12** in game. Examples: quick change key, headset beep, light dimming, battery messages, damaged
  devices, damage from hits.
- **Brutal Realistic**: turn it on in F12, then **restart the server**. At the next start the mod switches on Component
  Wear's Optics and TacticalDevices conditions (your Component Wear `config.json` is not changed) and gives night vision
  and thermal goggles a condition. Gun-part hits need Damageable Weapons; goggle hits do not.
- Bot device wear: `botDeviceWearEnabled` and `botBatteryTiers` (`wearChance`, `wearMin`, `wearMax`) in `config.json`.

## Compatibility

None of the mods below is required.

**Gear from other mods** needs no setup:

- A powered device from an item mod (light, laser, night vision, thermal, headset, red dot) gets a battery slot and
  uses the default battery of its type.
- A bag, pouch or container that takes vanilla batteries also takes the new batteries and packs.
- Bots get batteries in their devices when they are generated, whatever chose their gear. Batteries do not drain in
  bots' devices.

| Mod | Notes |
| --- | --- |
| Fika | **Experimental.** Battery charge and device condition sync to the other players. It has not been tested with two clients. |
| Component Wear | Gives lights, lasers and scopes a condition, which this mod shows as damage. Brutal Realistic switches on its Optics and TacticalDevices parts and adds goggles. |
| Damageable Weapons | With Brutal Realistic, hits on a gun's lights, lasers and sights wear them. |
| SAIN | Calm bots switch off badly damaged weapon lights. |
| APBS, ABPS | Bots from these mods get batteries. |
| Black Division, RUAF Come Home, UNTARGH | Their bots get batteries with high charge and can carry spares. Only Black Division has been seen in a test raid. |
| Aftermath | Batteries on its bodies are old: about 30% are missing, the others have 25% charge or less. |
| S&M PRT radios | Each radio gets a battery slot (AA or CR123A) and drains while it is on. With no power, PRT switches it off. |
| M&IT | Its menu, item tiles and hideout screen show our menu entries, charge and the Charging Station bays. |
| That's Lit | Dim, flickering or worn lights expose you less. Bots with dead or broken night vision get no night bonus. SPT 4.1.x only. |
| WTT item mods, Pack 'n' Strap | Their devices and containers work as described above. |
| BorkelRNVG | Dead and low battery effects work on its night vision. |
| Better Flashlights | Its own intensity is kept, and a low battery dims it from there. Its auto flickering is locked off, so only a low battery makes a light flicker. |
| Lots of Loot Redux | Battery packs spawn full. |

Known limit: the battery bar inside a thermal or night vision scope shows only in the game's own scope displays. A
scope from another mod with its own display has no bar.

The client plugin talks only to your own SPT server (to read the mod's settings and, with the test tools on, to set a
battery charge). With Fika, it sends battery charge and device condition to the other players in your raid.

## Report a bug

Set `debugLogging` to `true` in `config.json`, and turn on **Debug logging** in F12 (Advanced settings). Reproduce the
bug. Send `BepInEx\LogOutput.log` and the server log.

## Build from source

You need the .NET 10 SDK and an installed SPT 4.1.x.

```
dotnet build BatteriesRecharged.Client -c Release -p:SptDir="C:\SPT"
dotnet build BatteriesRecharged.Fika.Client -c Release -p:SptDir="C:\SPT"
dotnet build BatteriesRecharged.ThatsLit.Client -c Release -p:SptDir="C:\SPT"
dotnet build BatteriesRecharged.Server -c Release -p:SptDir="C:\SPT"
```

A build also copies the files into that SPT folder. The Fika project needs Fika installed, and the
That's Lit project needs That's Lit. The model bundle is built
from `Art\Unity` with Unity 2022.3.43f1 (menu: the script `BuildModBundle`). The sources of the models are in `Art`.

## License

MIT. See [LICENSE](LICENSE). The license does not cover `Art\Sound\beep2.mp3`.
