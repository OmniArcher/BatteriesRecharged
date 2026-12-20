# 🔋 Batteries Recharged

## Mod info {.tabset}

### Description

**Your gear needs power now.** Night vision, thermals, flashlights, lasers, headsets and (optionally) red dots get a battery slot. The batteries drain while you use the device in raid.

No power, no device. A dead thermal shows a black screen. A dead headset leaves you with muffled hearing. A dying flashlight fades and flickers at the worst moment.

Bring spares, swap them fast, and charge your rechargeable batteries at the new **Charging Station** in your hideout.

Inspired by Ozen's BatteriesNotIncluded.

> **SPT version:** 4.1.x. SPT 4.0.x stays on 1.2.1 (experimental, separate download)  |  **Required mods:** none

> ⚠️ **SPT 4.0.x:** the server mod loads on SPT 4.0.13, but the client plugin has **not been tested in game**. There is no Fika support. Reports are welcome.

Source code (MIT): [github.com/OmniArcher/BatteriesRecharged](https://github.com/OmniArcher/BatteriesRecharged)

### Features

- **Battery-powered devices** – night vision, thermals, flashlights, lasers, headsets and (optionally) red dots.
- **New batteries and battery packs** – found in loot, carried by bots, and sold by Mechanic.
- **Wireless and multi-cell devices** – some devices have a sealed cell that you charge in the hideout, and some take 2 or 4 batteries.
- **Charging Station** – a new hideout area to recharge your batteries.
- **Power switches** – turn devices on and off to save charge.
- **Low battery warnings** – fading lights, noisy night vision and headset beeps.
- **Quick battery change** in raid.
- **Damaged devices** (with Component Wear) – worn lights flicker, worn scopes and goggles get static and brownouts, broken devices do not work.
- **Brutal Realistic** (F12, off by default) – bullet hits wear lights, lasers, sights and goggles, and bots carry worn devices.
- **Portable multimeter** and **drop-check** – find out how full a battery is.

### Installation

Extract the zip for your SPT version into your SPT folder (the folder with `EscapeFromTarkov.exe`). The folders go here:

- `BepInEx\plugins\BatteriesRecharged`
- `SPT_Runtime\user\mods\BatteriesRecharged` (SPT 4.0.x: `SPT\user\mods\BatteriesRecharged`)

#### Update

Extract the new zip over the old files. This replaces `config.json`, so keep a copy of your changed settings first.

#### Removal

Restore the profile backup that you made before the install, or keep your progress and remove only the mod's items:

1. Close the game, the launcher and the SPT server.
2. Back up your profiles (`SPT_Runtime\user\profiles`).
3. Delete both folders: `BepInEx\plugins\BatteriesRecharged` and `SPT_Runtime\user\mods\BatteriesRecharged`. Delete the folders themselves: an empty folder in `user\mods` gives an error at server start.
4. Optional: delete the settings, `BepInEx\config\com.omnia.batteriesrecharged.cfg` and the `BatteriesRecharged*` files next to it.
5. Open `SPT_Runtime\SPT_Data\configs\core.json` and set `"removeModItemsFromProfile": true`.
6. Start the server once. It deletes the mod's items (batteries, packs, multimeter) from your profiles: the server log shows a "Deleting item id" line for each. Your devices and vanilla batteries stay.
7. Stop the server and set `removeModItemsFromProfile` back to `false`.

Step 5 is needed: without it the server says "DO NOT USE THIS PROFILE" for every profile that has one of the mod's
items, also a battery inside a device. The setting works on all profiles in `user\profiles`, and it also removes the
items of other mods that you removed. To keep a profile untouched, move it out of the folder before step 6.

Remove both parts. With only the server part, devices work without batteries and their battery slots look empty. With
only the client part, the client switches itself off and writes a warning to the BepInEx log (1.1.1 and later).

### Configurations

#### Server configuration

File: `SPT_Runtime\user\mods\BatteriesRecharged\config.json` (SPT 4.0.x: under `SPT\user`). Each setting has a comment. Restart the server after a change.

- Drain speed and runtime hours for each device type
- Red dots on or off
- Loot amount and bot spare chances
- Charge times at the Charging Station

#### Client configuration

Press **F12** in game.

- Quick change key
- Headset beep
- Light dimming
- Battery messages
- Damaged devices and damage from hits
- **Brutal Realistic**: turn it on, then restart the server. It switches on Component Wear's Optics and TacticalDevices conditions and gives night vision and thermal goggles a condition. Gun-part hits need Damageable Weapons;

### Compatibility

All optional. None of these mods is required.

| Mod | Status | Notes |
| --- | --- | --- |
| Fika | ⚠️ Experimental | Battery charge and device condition sync to the other players in your raid. Not tested with two clients yet. SPT 4.1.x only. |
| Component Wear | ✅ Supported | Brutal Realistic setting gives lights, lasers and scopes a condition, shown as damage and adds goggles. |
| Damageable Weapons | ✅ Supported | With Brutal Realistic, hits on a gun's lights, lasers and sights wear them. |
| SAIN | ✅ Supported | Calm bots switch off badly damaged weapon lights. |
| BorkelRNVG | ✅ Supported | Dead and low battery effects work on its night vision. |
| Better Flashlights | ✅ Supported | Overrides its flickering effect |
| S&M PRT radios | ✅ Supported | Each radio gets a battery slot (AA or CR123A) and drains while it is on. With no power, the radio switches off. |
| M&IT | ✅ Supported | Its menu, item tiles and hideout screen show the battery entries, charge and Charging Station bays. |
| That's Lit | ✅ Supported | Dim or broken lights expose you less, and bots with dead night vision get no night bonus. SPT 4.1.x only. |
| Lots of Loot Redux | ✅ Supported | Battery packs spawn full. |

#### Network use

The client plugin talks only to your own SPT server. With Fika, it sends battery charge and device condition to the other players in your raid.


#### Report a bug

1. Set `debugLogging` to `true` in `config.json`.
2. In game, press F12 and turn on **Debug logging** (Advanced settings).
3. Reproduce the bug.
4. Send `BepInEx\LogOutput.log` and the server log, with a short description of what you did.

Post on [GitHub issues](https://github.com/OmniArcher/BatteriesRecharged/issues) or in the comments on this page.

#### Changelog

**1.3.1** – Fixed pack and CR2032 inventory icons. Double left click on a pack opens the inspect window. `devices.json` takes one line per item ID with `cells` and `cellType`. SPT 4.1.x only.

**1.3.0** – Wireless devices with a sealed cell (TEP-300, FLIR RS-32, MP-155 Ultima, Cyclone Shakhin). Multi-cell devices take 2 or 4 batteries. New Wireless and USB charger bays at the Charging Station. SPT 4.1.x only.

**1.2.1** – Removed a debug option (spawn a test bot).

**1.2.0** – S&M PRT radios need batteries now. Support for M&IT and That's Lit. Bots flip up night vision that has no power.

**1.1.1** – Hotfix: tested removal steps (see Removal). Without the server part, the client switches itself off with one warning in the BepInEx log, instead of asking the server again every 30 seconds.

**1.1.0** – Damaged devices (with Component Wear): flickering lights, static and brownouts in scopes and goggles. Brutal Realistic (with Damageable Weapons): bullet hits wear devices, and bots carry worn ones. Portable multimeter, drop-check(Check battery level with sound), more mod support, Fika condition sync (experimental).

**1.0.0** – First release, for SPT 4.1.x. A separate, experimental download is for SPT 4.0.x (client not tested in game, no Fika).

### ☕ Ko-fi

Batteries Recharged is free, and it stays free. If you enjoy it and want to say thanks, you can buy me a coffee. Every bit helps me put more time into mods.

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/omniarcher)

Thanks for playing, and keep spare batteries in your rig.

{.endtabset}
