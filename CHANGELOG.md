# Changelog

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
