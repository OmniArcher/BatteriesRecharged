# 🔋 Batteries Recharged

## Mod info {.tabset}

### Description

**Your gear needs power.** Night vision, thermals, flashlights, lasers and headsets use batteries in raid. Bring spares and charge rechargeable cells at the Charging Station.

> **SPT version:** 5.0.x  |  **Required mods:** none

### Features

- Batteries and packs spawn in loot and are sold by traders.
- Multi-cell devices and sealed wireless devices need the right power.
- The Charging Station charges batteries, wireless devices and the multimeter.
- Low batteries dim lights, affect vision and make headsets beep.
- Dropped lit lights drain in solo raids but retain charge in Fika raids. Stored devices and devices on bodies switch off.
- Optional red dots need batteries; etched reticles remain visible without power.

### Installation

Close the game, launcher and server. Back up your profiles. Extract the zip into the SPT folder containing `EscapeFromTarkov.exe`.

- `BepInEx/plugins/BatteriesRecharged`
- `SPT_Runtime/user/mods/BatteriesRecharged`

#### Update

Back up your settings first. The zip replaces `config.json`.

#### Removal

Back up your profiles. The mod adds profile items. Restore a backup from before installation or use SPT's profile cleanup process before removing both folders.

### Configurations

The server `config.json` controls battery drain, loot and device types. Red dots and test tools are off by default. Restart the server after changes. Press **F12** for client settings.

### Compatibility

- **Better Flashlights 2.0.0:** automatic flicker is disabled and locked; the battery controls flicker.
- **Lots of Loot Redux 5.0.0:** battery packs fill with batteries.
- **Fika:** support is included on SPT 5.0.x. A solo startup passed and a solo log showed charge being applied. **Two-player charge sync is not verified.** Device condition sync is not included.
- Other 4.1-specific integrations are not ported unless stated above.

#### Report a bug

Send the client and server logs and steps to reproduce through the Forge listing or GitHub issues.

#### Changelog

**2.0.0** – SPT 5.0 port, new battery types, etched reticles and dropped-light drain.

#### Credits

Inspired by Ozen's BatteriesNotIncluded.

### ☕ Ko-fi

If you enjoy the mod, [support OmniArcher on Ko-fi](https://ko-fi.com/omniarcher).

{.endtabset}
