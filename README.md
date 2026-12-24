# Batteries Recharged 2.0.0

Powered gear needs batteries in SPT 5.0. Night vision, thermals, flashlights, lasers and headsets use power in raid. Red dots are optional and off by default.

## Features

- Find batteries and packs in loot, buy them from traders, and recharge cells at the three-level Charging Station.
- Replace cells in multi-cell devices. Charge sealed wireless devices and the multimeter in their station bays.
- Low batteries dim lights, affect vision and make headsets beep. Change batteries quickly in raid.
- Switched-on lights on the ground drain in solo raids, but keep their charge in Fika raids. Devices in containers or on dead bodies switch off.
- Some sights have an etched reticle that remains visible without power. The Hensoldt RV is one.
- `devices.json` controls device types, cell counts and runtimes. Other mods can provide a `batteriesrecharged.json` file.

## Installation

Use SPT 5.0. Close the game, launcher and server. Back up your profiles. Extract the zip into the SPT folder containing `EscapeFromTarkov.exe`. Both folders are required:

- `BepInEx/plugins/BatteriesRecharged`
- `SPT_Runtime/user/mods/BatteriesRecharged`

Back up your settings before updating: extraction replaces `config.json`. The server config controls red dots, drain, loot and test tools. Restart the server after changes. Client settings are in F12. Test tools are disabled by default.

## Compatibility and limits

- Better Flashlights 2.0.0: its auto flicker is disabled and locked, so battery flicker controls the light.
- Lots of Loot Redux 5.0.0: battery packs are filled; loose batteries and packs were tested in raid.
- Fika support is included for SPT 5.0. Only a solo startup and a solo log showing charge being applied have been tested. **Two-player charge sync is not verified.** Device condition sync is not included.
- Other 4.1-specific integrations are not ported to 5.0 unless stated above.

## Removal

Back up your profiles first. The mod adds items to profiles; removing it without cleaning those items can prevent profiles from loading. Restore a backup made before installation, or follow the SPT profile cleanup process before removing both mod folders. Cleanup may remove missing items from other mods too.

Report problems with `BepInEx/LogOutput.log`, the server log and steps to reproduce.
