using BepInEx;
using BepInEx.Configuration;
using System;
using System.Collections.Generic;
using BepInEx.Unity.IL2CPP;
using KeyboardShortcut = BepInEx.Unity.IL2CPP.Configuration.KeyboardShortcut;
using SPTushonka.Reflection.Patching;
using BepInEx.Logging;
using BatteriesRecharged.Client.Patches;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// The client plugin's entry point.
/// [BepInPlugin] tells BepInEx "this is a plugin": its unique ID, name and version.
/// [BepInDependency] makes BepInEx load SPT's core plugin before ours.
/// BepInEx creates this class when the game starts and calls Load() once.
/// Better Flashlights is optional and loads first when installed.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("com.sptushonka.core", BepInDependency.DependencyFlags.HardDependency)]
[BepInDependency(BetterFlashlightsCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BasePlugin
{
    // Same ID as the server mod, so it's clear they belong together.
    public const string Guid = "com.omnia.batteriesrecharged";
    public const string Name = "OmniArcher-BatteriesRecharged"; // the Forge wants "Author-ModName"
    public const string Version = "2.0.0";

    /// <summary>Our logger. Lines go to BepInEx\LogOutput.log (and the BepInEx console, if it's turned on).</summary>
    internal static new ManualLogSource Log;

    /// <summary>F12 test tools: "DEBUG: SET CHARGE" in the right-click menu, and the charge it gives (SetChargePatch).</summary>
    internal static ConfigEntry<bool> SetChargeOption;
    internal static ConfigEntry<int> SetChargeValue;

    /// <summary>F12 test tool: how much faster the Charging Station charges (RechargeSpeedSync).</summary>
    internal static ConfigEntry<float> RechargeSpeed;

    /// <summary>F12 test tool: the list of your devices on the screen (StatusOverlay).</summary>
    internal static ConfigEntry<bool> StatusOverlayOn;

    /// <summary>F12 test (advanced): bots whose night vision is on flip it up 1-2 s later, as if it had died.</summary>
    internal static ConfigEntry<bool> TestBotNvgDead;

    /// <summary>F12 menu setting (advanced): multiplies the server's drain multiplier, for testing.</summary>
    internal static ConfigEntry<float> TestDrainMultiplier;

    /// <summary>F12 menu setting: the key that changes the battery of a device you use (QuickBatteryChange).</summary>
    internal static ConfigEntry<KeyboardShortcut> QuickChangeKey;

    /// <summary>F12 menu setting: how much noise NVGs/thermals get at 0% charge (LowBatteryGoggles).</summary>
    internal static ConfigEntry<float> LowBatteryNoise;

    /// <summary>F12 menu settings: the low battery beep of headsets (LowBatteryBeep).</summary>
    internal static ConfigEntry<bool> LowBatteryBeepOn;
    internal static ConfigEntry<float> LowBatteryBeepVolume;
    internal static ConfigEntry<bool> Iykyk; // advanced: play the mod's beep2.mp3 instead

    /// <summary>F12 menu settings: dimming and flicker of lights and lasers (LowBatteryEffects, BatteriesRechargedApi).</summary>
    internal static ConfigEntry<bool> LightDimming;
    internal static ConfigEntry<float> LowestBrightness;

    /// <summary>F12 menu setting: how bright an etched reticle is without power (UnlitReticle).</summary>
    internal static ConfigEntry<float> UnlitReticleBrightness;

    /// <summary>F12 menu settings: damaged lights and lasers, from Component Wear's condition (DeviceCondition).</summary>
    internal static ConfigEntry<bool> DamagedDevices;
    internal static ConfigEntry<float> DamageStart;

    /// <summary>F12 menu setting: bots with dead night vision flip it up (BotDeadGoggles).</summary>
    internal static ConfigEntry<bool> BotFlipDeadNvg;

    /// <summary>F12 menu setting: "battery dead" and "no power" messages.</summary>
    internal static ConfigEntry<bool> DeadMessages;

    /// <summary>F12 menu setting (advanced): write test details to the log (see Verbose).</summary>
    internal static ConfigEntry<bool> VerboseLog;
    internal static ConfigEntry<bool> TestBotLights; // advanced test: every bot weapon light counts as badly damaged

    /// <summary>F12 menu: hide battery charge (disposables always, rechargeables below Charging Station level 3).</summary>
    internal static ConfigEntry<bool> RealisticCharge;

    /// <summary>F12 menu setting (advanced): show every battery charge, also with RealisticCharge on.</summary>
    internal static ConfigEntry<bool> DebugShowCharge;

    /// <summary>Realistic charge is on, and the debug option doesn't override it (that needs allowClientTestSettings).</summary>
    internal static bool ChargeHidden =>
        RealisticCharge.Value && !(DebugShowCharge.Value && ServerSettings.Get()?.AllowClientTestSettings == true);

    /// <summary>Where the Charging Station stands in the hideout (ChargingStationScenePatch).</summary>
    internal static readonly StationPlacement StationOffsetX = new(2f), StationOffsetY = new(-0.55f), StationOffsetZ = new(-4.8f), StationTurn = new(180f);

    /// <summary>A fixed number (not an F12 setting): where the Charging Station stands is not for players to change.</summary>
    internal sealed class StationPlacement { public readonly float Value; public StationPlacement(float value) { Value = value; } }

    /// <summary>Writes a test detail to the log, only when "Debug logging" is on.</summary>
    internal static void Verbose(string message)
    {
        if (VerboseLog?.Value == true) Log.LogInfo(message);
    }

    private static readonly List<ModulePatch> Enabled = new List<ModulePatch>();

    /// <summary>Switches a patch on. One bad patch (a game update) must not stop the others.</summary>
    internal static void Enable(ModulePatch patch)
    {
        try
        {
            patch.Enable();
            Enabled.Add(patch);
        }
        catch (Exception e)
        {
            Log.LogError($"Patch {patch.GetType().Name} could not start: {e.GetBaseException().Message}");
        }
    }

    public override void Load()
    {
        Log = base.Log;
        Log.LogInfo($"{Name} {Version} loaded.");
        BetterFlashlightsCompat.Apply();
        SPTushonka.Reflection.Il2Cpp.Il2CppInjection.RegisterAll(typeof(Plugin).Assembly, Log); // our Unity components, before any of them is used

        // Config.Bind creates a setting. BepInEx saves it in BepInEx\config\com.omnia.batteriesrecharged.cfg,
        // and SPT's configuration manager shows it in the F12 menu under this plugin's name.
        // Test tools are "advanced": the F12 menu shows them only when "Advanced settings" is ticked at its top.
        SetChargeOption = Config.Bind(
            "Debug",
            "Set charge option",
            false,
            new ConfigDescription(
                "Adds 'DEBUG: SET CHARGE' to the right-click menu of batteries and of devices with a battery (all their cells). It gives them the charge of 'Set charge value'. Works in the stash and in raid. Does nothing if the server has allowClientTestSettings off.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        SetChargeValue = Config.Bind(
            "Debug",
            "Set charge value",
            0,
            new ConfigDescription(
                "The charge in percent that 'DEBUG: SET CHARGE' gives. 0 = empty.",
                new AcceptableValueRange<int>(0, 100),
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        RechargeSpeed = Config.Bind(
            "Debug",
            "Recharge speed",
            1f,
            new ConfigDescription(
                "Makes the Charging Station charge faster, for testing. 100 = a hundred times faster. The server uses it too, so it also counts for the time you are in raid or not in the game. The generator must run. Does nothing if the server has allowClientTestSettings off.",
                new AcceptableValueRange<float>(1f, 1000f),
                new ConfigurationManagerAttributes { IsAdvanced = true }));
        RechargeSpeed.SettingChanged += (_, __) => RechargeSpeedSync.Changed();

        StatusOverlayOn = Config.Bind(
            "Debug",
            "Status overlay",
            false,
            new ConfigDescription(
                "Shows your powered devices on the screen: batteries and charge, switch, power, and if they are in use. Does nothing if the server has allowClientTestSettings off.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));
        StatusOverlayOn.SettingChanged += (_, __) => StatusOverlay.Apply();

        DebugShowCharge = Config.Bind(
            "Debug",
            "Show battery charges",
            false,
            new ConfigDescription(
                "For testing: shows every battery's charge while 'Realistic battery charge' is on. To HIDE charges, use 'Realistic battery charge'; while that is off, charges always show and this does nothing. Also does nothing if the server has allowClientTestSettings off.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        TestDrainMultiplier = Config.Bind(
            "Debug",
            "Drain multiplier",
            1f,
            new ConfigDescription(
                "Makes your batteries drain faster in raid, for testing. Multiplies the server's drainMultiplier (config.json): " +
                "10 = ten times faster. Only your own gear. Does nothing if the server has allowClientTestSettings off.",
                new AcceptableValueRange<float>(0.1f, 100f),
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        QuickChangeKey = Config.Bind(
            "Controls",
            "Quick battery change",
            new KeyboardShortcut(KeyCode.Semicolon),
            "In raid: changes the battery of the device with the least charge (worn gear and the weapon in your hands), with a spare from your rig or pockets.");

        LowBatteryNoise = Config.Bind(
            "Effects",
            "Low battery noise",
            1.5f,
            new ConfigDescription(
                "Extra noise on NVGs and thermal goggles at 0% charge. It starts at 15% and grows as the charge falls. 0 = off. " +
                "Night vision also gets darker and browns out below 5%: see 'Light dimming and flicker'.",
                new AcceptableValueRange<float>(0f, 3f)));

        LowBatteryBeepOn = Config.Bind(
            "Effects",
            "Headset beep",
            true,
            "Your headset beeps when its battery is below 15%: every 60 s, and every 20 s below 5%.");

        LowBatteryBeepVolume = Config.Bind(
            "Effects",
            "Headset beep volume",
            0.6f,
            new ConfigDescription("How loud the low battery beep is.", new AcceptableValueRange<float>(0.05f, 1f)));

        Iykyk = Config.Bind(
            "Effects",
            "iykyk",
            false,
            new ConfigDescription(
                "Headsets play a different sound (beep2.mp3, in the mod's folder) instead of the normal low battery beep.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));
        Iykyk.SettingChanged += (_, __) => LowBatteryBeep.ResetCustomClip(); // try loading again after a change

        LightDimming = Config.Bind(
            "Effects",
            "Light dimming and flicker",
            true,
            "Lights and lasers fade below 30% charge, night vision gets dimmer below 15%, and both flicker below 5%. Only on your own screen.");

        LowestBrightness = Config.Bind(
            "Effects",
            "Lowest light brightness",
            0.35f,
            new ConfigDescription(
                "How bright a light or night vision is just before its battery is empty (1 = full brightness). Flickering goes darker than this.",
                new AcceptableValueRange<float>(0.1f, 1f)));

        UnlitReticleBrightness = Config.Bind(
            "Effects",
            "Unlit reticle brightness",
            0.05f,
            new ConfigDescription(
                "How bright the reticle of an etched or daylight sight (for example the Hensoldt RV) is with no battery power. 1 = as if lit.",
                new AcceptableValueRange<float>(0f, 1f)));

        DamagedDevices = Config.Bind(
            "Effects",
            "Damaged devices",
            true,
            "With Component Wear: worn lights and lasers flicker like a loose contact, and a broken one (0% condition) doesn't switch on.");

        BotFlipDeadNvg = Config.Bind(
            "Effects",
            "Bots flip up dead night vision",
            true,
            "A bot whose night vision has no power (empty battery or broken) notices after 1-2 seconds, flips it up, and doesn't flip it down again.");

        DamageStart = Config.Bind(
            "Effects",
            "Damage effects start below",
            0.5f,
            new ConfigDescription(
                "A light or laser starts to flicker below this condition (0.5 = 50%). The flicker gets worse as the condition falls.",
                new AcceptableValueRange<float>(0.1f, 0.9f)));

        DeadMessages = Config.Bind(
            "Messages",
            "Battery dead messages",
            true,
            "Shows 'battery dead' when a battery runs out, and 'no power' when you switch on a device with no power.");

        TestBotLights = Config.Bind(
            "Debug",
            "Test: bot lights count as damaged",
            false,
            new ConfigDescription(
                "For testing only: every bot weapon light counts as badly damaged, so calm bots keep it off and switch it off. Needs 'Damaged devices' and server test settings.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        TestBotNvgDead = Config.Bind(
            "Debug",
            "Test: bot night vision dies",
            false,
            new ConfigDescription(
                "For testing only: a bot that switches its night vision on flips it up again 1-2 seconds later, as if the battery had died. Needs 'Bots flip up dead night vision' and server test settings.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        VerboseLog = Config.Bind(
            "Debug",
            "Debug logging",
            false,
            new ConfigDescription(
                "Writes test details to BepInEx\\LogOutput.log: sights and lights found, scope battery bars, headset beeps, " +
                "dead devices, the Charging Station. Turn it on before you report a bug.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        RealisticCharge = Config.Bind(
            "Batteries",
            "Realistic battery charge",
            false,
            "Off: a battery shows its charge as a percentage. On: you can't see how full a battery is. Disposable " +
            "batteries never show it; rechargeable ones show it only when your Charging Station is at level 3.");
        RealisticCharge.SettingChanged += (_, __) => BatteryChargeDisplay.Redraw();
        DebugShowCharge.SettingChanged += (_, __) => BatteryChargeDisplay.Redraw();


        // Patches: each one hooks a method in the game's code. Enable() switches it on.
        Enable(new ChargingStationTemplatePatch());
        Enable(new ChargingStationScenePatch());
        Enable(new IconModelPatch());
        Enable(new ItemModelPatch()); // own models for our batteries and packs
        Enable(new BatteryExaminePatch()); // battery charge as %, or hidden (Realistic battery charge)
        Enable(new BatteryCellValuePatch());
        Enable(new BatteryTextCellValuePatch());
        Enable(new BatteryPickListPatch());
        Enable(new ChargingStationInitPatch());
        Enable(new ChargingStationConsumptionPatch()); // our area number does not fit in the hideout's list
        Enable(new ChargingStationTickPatch());
        Enable(new ChargingStationSupplyDataPatch());
        Enable(new ChargingStationPickEmptyPatch());
        Enable(new ChargingStationCellDetailsPatch());
        Enable(new ChargingStationCellRefreshPatch());
        Enable(new WirelessRows());
        TestKitOption.Bind(Config);
        Enable(new SetChargePatch());
        Enable(new MeasurePatch()); // "MEASURE" on loose batteries, with the multimeter
        Enable(new DropCheckPatch()); // "Drop-check" on loose batteries (Realistic battery charge)

        // Phase 3: no power = no switching on, and the drain loop.
        // (TogglePowerPatch is no longer used: dead goggles may be switched on, and show black instead.)
        Enable(new HeadLightsPowerPatch());
        Enable(new DeadLightBeamPatch()); // no beam without power, also on the ground
        Enable(new DeviceStoredPatch()); // devices in a bag, the stash or on a body are switched off
        Enable(new DeviceTakenPatch());
        Enable(new DeviceOwnerDiedPatch());
        Enable(new BotDamagedLightOnPatch()); // calm bots don't switch on a badly damaged light (vanilla AI and SAIN)
        Enable(new BotNightVisionSwitchOnPatch()); // bots don't flip dead night vision down again
        Enable(new LightButtonsPatch()); // Turn On / Turn Off in the right-click menu of lights, scopes and red dots
        Enable(new HeadsetButtonsPatch()); // and of headsets
        Enable(new LightButtonActivePatch());
        Enable(new LightButtonRunPatch());
        Enable(new ContextMenuNamesPatch()); // On / Off wording
        Enable(new GoggleFlipPatch());
        WeaponLightsPowerPatch.PatchAll();
        Enable(new HeadsetPowerPatch());
        Enable(new ScopePowerPatch());
        Enable(new DeadReticlePatch()); // dead or switched off red dots: the game may not show the dot again
        Enable(new DeadReticleThermalPatch());
        Enable(new NightVisionBlackoutPatch()); // dead goggles: NV / thermal picture goes black
        Enable(new ThermalBlackoutPatch());
        Enable(new StackNightVisionPatch()); // the same, and low battery, in the 5.0 render stack
        Enable(new StackThermalMaterialPatch());
        Enable(new StackThermalRenderPatch());
        Enable(new GoggleLightInitPatch()); // dead NVGs: no eyepiece glow

        // On/off and battery state on device icons and in the examine window.
        Enable(new PowerIconPatch());
        Enable(new PowerExaminePatch());
        AddComponent<BatteryDrainer>(); // Unity runs its Update() every frame from now on

        // Low battery signs (the scopes' is part of ScopeBatteryBar).
        AddComponent<LowBatteryEffects>(); // dim and flickering lights
        Enable(new NightVisionNoisePatch()); // noisier goggles
        Enable(new ThermalNoisePatch());

        // Quick battery change.
        AddComponent<QuickBatteryChange>();
        HandsBusyPatch.PatchAll();

        // Battery packs: sealed, can't be opened, only Unpacked (like ammo packs).
        Enable(new PackButtonsPatch());
        Enable(new PackUnpackActivePatch());
        Enable(new PackUnpackRunPatch());
        Enable(new PackOpenBlockPatch());
        Enable(new PackDoubleClickPatch());
        Enable(new PackSchemePatch());
        Enable(new PackCloneSchemePatch());
        Enable(new PackWorldSearchPatch());
        Enable(new PackTraderIconPatch()); // packs for sale are not grey

        // Icon for the empty battery slot.
        Enable(new BatterySlotIconPatch());
        Enable(new BoneErrorFilterPatch()); // hides the harmless "bone mod_battery not found" error

        AddComponent<RechargeSpeedSync>();
        AddComponent<StatusOverlay>();
        AddComponent<ServerCheck>();
    }

    /// <summary>
    /// When the server part of the mod is missing (see ServerSettings.ServerMissing), switch the client part off:
    /// without it there are no settings and no battery items, and half-working patches only confuse the player.
    /// </summary>
    internal static void SwitchOff(GameObject host)
    {
        var removed = 0;
        foreach (var patch in Enabled)
        {
            try { patch.Disable(); removed++; }
            catch (Exception e) { Log.LogError($"Patch {patch.GetType().Name} could not stop: {e.Message}"); }
        }
        Enabled.Clear();
        foreach (var c in new MonoBehaviour[] { host.GetComponent<BatteryDrainer>(), host.GetComponent<LowBatteryEffects>(), host.GetComponent<QuickBatteryChange>(), host.GetComponent<RechargeSpeedSync>(), host.GetComponent<StatusOverlay>() })
            if (c != null) c.enabled = false;
        Log.LogWarning($"The server part of BatteriesRecharged is not installed (user/mods/BatteriesRecharged). " +
                       $"The client part is switched off ({removed} patches removed). Install both parts, or remove both.");
    }
}

/// <summary>Watches for a missing server mod. Patches must be changed on the main thread, so this is a Unity component.</summary>
public class ServerCheck : MonoBehaviour
{
    public ServerCheck(IntPtr pointer) : base(pointer) { }

    private void Update()
    {
        if (!ServerSettings.ServerMissing) return;
        enabled = false;
        Plugin.SwitchOff(gameObject);
    }
}
