# Changelog

## 1.3.1

- **Fixed pack icons**: battery pack inventory icons showed a plain white card that hid the batteries. The icons now show
  the card with the batteries visible. The 3D preview and inspect view are unchanged.
- **Fixed the CR2032 icon**: it was too bright (a plain white disc). It is dimmed in the icon only.
- **Double left click** on a battery pack now opens the inspect window, like other items.
- **devices.json**: one line per device with the item ID: `"<item ID>": { "cells": 2, "cellType": ["AA", "AAA"] }`.
  Categories take `cellType` too. The old `batteries` name and the `devices` section still work.

## 1.3.0

- **Wireless devices**: the Peltor TEP-300 earbuds (now sold by Mechanic and tradeable on the flea market), FLIR RS-32,
  MP-155 Ultima and Cyclone Shakhin have a sealed built-in cell instead of battery slots. The cell cannot be removed. It
  is filled in loot (30-100%), on bots, on purchases (full) and in old saves. The examine window shows its charge
  directly ("Battery Charge").
- **Charging Station**: level 2 and up add a **Wireless charger** bay (any wireless device) and a **USB charger** bay
  (the multimeter), alongside the plain battery bays (2/4/6 across the three levels; 8 bays total at level 3). M&IT's
  hideout screen does not show the two new bays yet.
- **devices.json** (server mod folder): which devices take which battery, how many cells, hours, and `wireless`.
- **Multi-cell devices**: PEQ-2, X400 Ultra, Zenit 2D, Zeus-Pro, GPNVG-18 and the ComTac headsets take 2 or 4 batteries.
  The device works only when every cell is charged.
- **For other mods**: a `batteriesrecharged.json` drop-in file or `DeviceRegistry.Register(...)` adds devices; client API v5
  (`GetCellCount`, `GetCellPercents`, `GetCategory`, ...).

## 1.2.1

- Removed the F12 debug option "Spawn bot with night vision". It was a test tool.

## 1.2.0

- **S&M PRT radios**: each radio gets a battery slot (AA or CR123A, as PRT says) and drains while it is switched on, for
  PRT's own runtime (2.5 to 8 hours). With no battery or a dead one, PRT switches the radio off. PRT's HUD battery readout
  works, and is hidden with Realistic battery charge.

- **M&IT**: with M&IT's own menu, stash and in-raid inventory, our right-click entries (Measure, Drop-check, On / Off,
  Flip up / down) show in its menu, battery charge and ON / OFF show on its item tiles, and the Charging Station bays
  work in its hideout screen. The quick battery change stops when its Tab inventory opens.
- **That's Lit**: a dim, flickering or worn light or laser exposes you less. A bot's night vision goggles and scopes
  give no bonus when they have no power or are broken, and a smaller one when worn. F12 "That's Lit" has the settings
  and an exposure readout (advanced).
- **Bots** flip up night vision that has no power or is broken, 1-2 seconds after it fails, also in a fight.

## 1.1.1

Hotfix.

- **Removal**: tested, with steps in the README. SPT refuses a profile that still has the mod's items, so set
  `removeModItemsFromProfile` in SPT's `core.json` for one server start after you delete the mod.
- **Client without the server part**: the client now switches itself off and writes one warning to the BepInEx log.
  Before, it asked the server for its settings every 30 seconds (an `[UNHANDLED]` error in the server log each time)
  and some features half-worked, such as the power icon on goggles.

## 1.1.0

- **Damaged devices** (with Component Wear): a worn light or laser dims and flickers, and a broken one gives no power.
  A worn scope gets static and brownouts (thermal and night vision) or a flickering reticle (red dot). Worn night vision
  and thermal goggles get noise and cut-outs, and show black at 0%.
- **Brutal Realistic** (F12, needs a server restart): turns on Component Wear's condition for optics and tactical
  devices, and gives night vision and thermal goggles a condition too. Bullet hits wear what they hit: lights, lasers and
  sights on guns (needs Damageable Weapons) and goggles on heads. F12 "Damage from hits" sets how much.
- Bots: their devices can be worn, by tier (set in `config.json`). Calm bots switch off a badly damaged weapon light.
  Bots from loadout mods get batteries too.
- Lights on the ground and in bots' guns flicker when damaged.
- **Portable multimeter**: measure a battery and your character remembers the reading.
- **Drop-check**: right-click a loose battery and listen.
- Support for devices and bots from other mods (APBS, Black Division, RUAF Come Home, UNTARGH, Aftermath and more).
  Batteries and packs fit in any container that takes vanilla batteries.
- Fika (experimental): device condition syncs to the other players as well as battery charge.

## 1.0.0

First release, for SPT 4.1.x. A separate, experimental download is for SPT 4.0.x (client not tested in game, no Fika).

- Battery slots for night vision, thermals, flashlights, lasers, headsets and (optionally) red dots.
- Seven new batteries, five sealed battery packs, loot, bot spares and trader offers.
- Charging Station hideout area.
- Power switches, low battery signs and quick battery change.
- Optional support for Fika (experimental), BorkelRNVG, Better Flashlights and Lots of Loot Redux.
