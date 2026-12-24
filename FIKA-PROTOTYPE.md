# Fika charge prototype — SPT 5.0

This is an untested prototype, not the public 2.0.0 release. It synchronizes the charge of batteries in carried devices through a Fika inventory operation. In Fika raids, dropped lit lights keep their charge; normal solo ground-light drain is unchanged. Device condition is not synchronized.

Both players and a headless host, if used, need the same SPT, Fika and prototype versions, and the same Fika-compatible mods. Back up the test profiles and existing Batteries Recharged settings first. Extract the test zip into each SPT folder with the game, launcher and server closed. Do not install it over a normal profile without a backup.

In a two-player raid, equip a powered flashlight on a carried weapon. Turn it on. Enable the Batteries Recharged status overlay and debug logging on both clients. The overlay and test drain multiplier require `allowClientTestSettings` on the test server. Increase the drain multiplier for the test. Watch the owner's charge fall. Switch player roles and repeat. Check that the other client's log receives and applies the same operations. Check low and empty batteries and the light switching off. Restore the test settings after the test.

Each operation should log `Fika charge send` on the sender, and `Fika charge receive` and `Fika charge apply` on the host and other client. The owner also logs `Fika charge apply`. An operation failure, rejected inventory operation, missing receive/apply, out-of-order value, inventory desync or exception is a failure. Do not use a dropped light to test this prototype.
