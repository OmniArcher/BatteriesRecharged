using BepInEx;
using BepInEx.Configuration;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using BatteriesRecharged.Client.Patches;
using HarmonyLib;
using UnityEngine;

// The Fika DLL uses the plugin's internal members (log, FikaTick).
[assembly: InternalsVisibleTo("BatteriesRecharged.Fika")]
// The That's Lit DLL uses the plugin's internal members (log, ConfigurationManagerAttributes).
[assembly: InternalsVisibleTo("BatteriesRecharged.ThatsLit")]

namespace BatteriesRecharged.Client;

/// <summary>
/// The client plugin's entry point.
/// [BepInPlugin] tells BepInEx "this is a plugin": its unique ID, name and version.
/// [BepInDependency] makes BepInEx load SPT's core plugin before ours.
/// BepInEx creates this class when the game starts and calls Awake() once.
/// </summary>
[BepInPlugin(Guid, Name, Version)]
[BepInDependency("com.SPT.core", BepInDependency.DependencyFlags.HardDependency)]
// Fika is optional: if it is installed, load after it (FikaBatterySync uses it).
[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.SoftDependency)]
// BorkelRNVG is optional: if it is installed, load after it (BorkelCompatPatches finds its renderer by name).
[BepInDependency("com.borkel.nvgmasks", BepInDependency.DependencyFlags.SoftDependency)]
// Better Flashlights is optional: if it is installed, load after it (BetterFlashlightsCompat changes two of its settings).
[BepInDependency(BetterFlashlightsCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
// Damageable Weapons is optional: load after it, so DamageableWeaponsCompat can patch it.
[BepInDependency(DamageableWeaponsCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
// Aftermath is optional: load after it, so AftermathCompat can patch it.
[BepInDependency(AftermathCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
// M&IT is optional: load after it, so MitCompat can find its types and patch them.
[BepInDependency(MitCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
// S&M PRT is optional: load after it, so PrtCompat can find its plugin and patch it.
[BepInDependency(PrtCompat.Guid, BepInDependency.DependencyFlags.SoftDependency)]
// That's Lit is optional: load after it, so the That's Lit part (BatteriesRecharged.ThatsLit.dll) can patch it.
[BepInDependency(Plugin.ThatsLitGuid, BepInDependency.DependencyFlags.SoftDependency)]
public class Plugin : BaseUnityPlugin
{
    internal const string ThatsLitGuid = "bastudio.thatslit";

    // Same ID as the server mod, so it's clear they belong together.
    public const string Guid = "com.omnia.batteriesrecharged";
    public const string Name = "OmniArcher-BatteriesRecharged"; // the Forge wants "Author-ModName"
    public const string Version = "1.3.1";

    /// <summary>Our logger. Lines go to BepInEx\LogOutput.log (and the BepInEx console, if it's turned on).</summary>
    internal static ManualLogSource Log;

    /// <summary>F12 menu setting: show "DEBUG: DRAIN BATTERY" when right-clicking a battery.</summary>
    internal static ConfigEntry<bool> DebugDrainOption;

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

    /// <summary>F12 menu settings: damaged lights and lasers, from Component Wear's condition (DeviceCondition).</summary>
    internal static ConfigEntry<bool> DamagedDevices;
    internal static ConfigEntry<float> DamageStart;
    internal static ConfigEntry<float> DamageFromHits;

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

    /// <summary>
    /// Fika's battery sync (FikaBatterySync.Tick), or null without Fika. The drain loop calls it once a second in raid.
    /// A plain delegate, so the drain loop never touches a Fika type itself.
    /// </summary>
    internal static Action<EFT.Player, float> FikaTick;
    /// <summary>Set by the Fika DLL: a hit changed this device's condition (Fika step 4 sends it to the other players).</summary>
    internal static Action<EFT.InventoryLogic.Item> FikaConditionChanged;

    /// <summary>
    /// FikaBatterySync lives in BatteriesRecharged.Fika.dll (next to this DLL), loaded here only when Fika is installed.
    /// This DLL must not reference Fika: without Fika, such types fail to load and the game then reads item data wrong.
    /// </summary>
    private static void InitFika()
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location), "BatteriesRecharged.Fika.dll");
            Assembly.LoadFrom(path).GetType("BatteriesRecharged.Client.FikaBatterySync", true)
                .GetMethod("Init").Invoke(null, null);
        }
        catch (Exception e)
        {
            Log.LogError($"Fika battery sync could not start (different Fika version?): {e.Message}");
        }
    }

    /// <summary>
    /// The That's Lit part lives in BatteriesRecharged.ThatsLit.dll (next to this DLL), loaded here only when That's Lit
    /// is installed, for the same reason as the Fika DLL: its types need That's Lit's assembly.
    /// </summary>
    private void InitThatsLit()
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location), "BatteriesRecharged.ThatsLit.dll");
            Assembly.LoadFrom(path).GetType("BatteriesRecharged.Client.ThatsLitSupport", true)
                .GetMethod("Init").Invoke(null, new object[] { Config });
        }
        catch (Exception e)
        {
            Log.LogWarning($"That's Lit found, but its support could not start (different That's Lit version, or BatteriesRecharged.ThatsLit.dll missing): {e.GetBaseException().Message}");
        }
    }


    private void Awake()
    {
        Log = Logger;
        Log.LogInfo($"{Name} {Version} loaded.");

        // Config.Bind creates a setting. BepInEx saves it in BepInEx\config\com.omnia.batteriesrecharged.cfg,
        // and SPT's configuration manager shows it in the F12 menu under this plugin's name.
        // Test tools are "advanced": the F12 menu shows them only when "Advanced settings" is ticked at its top.
        DebugDrainOption = Config.Bind(
            "Debug",
            "Drain battery option",
            false,
            new ConfigDescription(
                "Adds 'DEBUG: DRAIN BATTERY' to a battery's right-click menu. It sets the battery's charge to 0, for testing charging. Does nothing if the server has allowClientTestSettings off.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        DebugShowCharge = Config.Bind(
            "Debug",
            "Show battery charges",
            false,
            new ConfigDescription(
                "Shows every battery's charge, also with 'Realistic battery charge' on, for testing. Does nothing if the server has allowClientTestSettings off.",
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

        BrutalRealisticOption.Bind(Config);

        DamageFromHits = Config.Bind(
            "Effects",
            "Damage from hits",
            1f,
            new ConfigDescription(
                "With Brutal Realistic: how much a bullet hit wears a light, laser, sight or night vision goggle. 1 = a 5.45 BT round takes about 16% " +
                "of a device's condition, a 9x19 round about 6%. 0 = hits do no damage. Hits on gun parts need Damageable Weapons; hits on goggles do not.",
                new AcceptableValueRange<float>(0f, 3f)));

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
                "For testing only: every bot weapon light counts as badly damaged, so calm bots keep it off and switch it off. Needs 'Damaged devices'.",
                null,
                new ConfigurationManagerAttributes { IsAdvanced = true }));

        TestBotNvgDead = Config.Bind(
            "Debug",
            "Test: bot night vision dies",
            false,
            new ConfigDescription(
                "For testing only: a bot that switches its night vision on flips it up again 1-2 seconds later, as if the battery had died. Needs 'Bots flip up dead night vision'.",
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


        // Patches: each one hooks a method in the game's code. Enable() switches it on.
        new ChargingStationTemplatePatch().Enable();
        new ChargingStationScenePatch().Enable();
        new ItemModelPatch().Enable(); // own models for our batteries and packs
        new BatteryExaminePatch().Enable(); // battery charge as %, or hidden (Realistic battery charge)
        new BatteryCellValuePatch().Enable();
        new ChargingStationSupplyDataPatch().Enable();
        new ChargingStationPickEmptyPatch().Enable();
        new ChargingStationCellDetailsPatch().Enable();
        new ChargingStationCellRefreshPatch().Enable();
        new WirelessRows().Enable();
        TestKitOption.Bind(Config);
        new DebugDrainPatch().Enable();
        new MeasurePatch().Enable(); // "MEASURE" on loose batteries, with the multimeter
        new DropCheckPatch().Enable(); // "Drop-check" on loose batteries (Realistic battery charge)

        // Phase 3: no power = no switching on, and the drain loop.
        // (TogglePowerPatch is no longer used: dead goggles may be switched on, and show black instead.)
        new LightPowerPatch().Enable();
        new DeadLightBeamPatch().Enable(); // no beam without power, also on the ground
        new BotDamagedLightOnPatch().Enable(); // calm bots don't switch on a badly damaged light (vanilla AI and SAIN)
        new BotNightVisionSwitchOnPatch().Enable(); // bots don't flip dead night vision down again
        new LightButtonsPatch().Enable(); // Turn On / Turn Off in the right-click menu of lights, scopes and red dots
        new HeadsetButtonsPatch().Enable(); // and of headsets
        new LightButtonActivePatch().Enable();
        new LightButtonRunPatch().Enable();
        new ContextMenuNamesPatch().Enable(); // On / Off wording
        new InspectButtonNamesPatch().Enable();
        new GoggleFlipPatch().Enable();
        WeaponLightsPowerPatch.PatchAll();
        new HeadsetPowerPatch().Enable();
        new ScopePowerPatch().Enable();
        new NightVisionBlackoutPatch().Enable(); // dead goggles: NV / thermal picture goes black
        new ThermalBlackoutPatch().Enable();
        new GoggleLightInitPatch().Enable(); // dead NVGs: no eyepiece glow
        new GoggleLightDeinitPatch().Enable();

        // On/off and battery state on device icons and in the examine window.
        new PowerIconPatch().Enable();
        new PowerExaminePatch().Enable();
        gameObject.AddComponent<BatteryDrainer>(); // Unity runs its Update() every frame from now on

        // Low battery signs (the scopes' is part of ScopeBatteryBar).
        gameObject.AddComponent<LowBatteryEffects>(); // dim and flickering lights
        new NightVisionNoisePatch().Enable(); // noisier goggles
        new ThermalNoisePatch().Enable();

        // Quick battery change.
        gameObject.AddComponent<QuickBatteryChange>();
        HandsBusyPatch.PatchAll();

        // Battery packs: sealed, can't be opened, only Unpacked (like ammo packs).
        new PackButtonsPatch().Enable();
        new PackUnpackActivePatch().Enable();
        new PackUnpackRunPatch().Enable();
        new PackOpenBlockPatch().Enable();
        new PackDoubleClickPatch().Enable();
        new PackTradeablePatch().Enable();
        new PackWorldSearchPatch().Enable();

        // Icon for the empty battery slot.
        new BatterySlotIconPatch().Enable();
        new BoneErrorFilterPatch().Enable(); // hides the harmless "bone mod_battery not found" error

        // Fika: send our batteries' real charge to the other players (only if Fika is installed).
        if (Chainloader.PluginInfos.ContainsKey("com.fika.core")) InitFika();

        // Better Flashlights: a lower default intensity, and no flickering of its own.
        BetterFlashlightsCompat.Apply(Config);

        // Aftermath: the batteries on its bodies are old.
        AftermathCompat.Apply(new Harmony("batteriesrecharged.aftermath"));

        // Brutal Realistic: bullet hits wear devices (gun parts through Damageable Weapons; goggles on heads by themselves).
        DamageableWeaponsCompat.Apply(new Harmony("batteriesrecharged.hits"));
        GoggleHits.Apply(new Harmony("batteriesrecharged.goggle.hits"));

        // That's Lit: your lights and lasers count less with a low battery or wear.
        if (Chainloader.PluginInfos.ContainsKey(ThatsLitGuid)) InitThatsLit();

        // M&IT draws its own stash, inventory and menus: add our menu entries and charge badges there.
        MitCompat.Apply(new Harmony("batteriesrecharged.mit"));

        // S&M PRT: its radios take our batteries, drain while switched on, and switch off when the battery is dead.
        PrtCompat.Apply(new Harmony("batteriesrecharged.prt"));

        // BorkelRNVG draws its own NV picture: give it our blackout, darkening and noise too.
        if (BorkelCompat.Available)
        {
            new BorkelBlackoutPatch().Enable();
            new BorkelLowBatteryPatch().Enable();
            Log.LogInfo("BorkelRNVG found: night vision blackout and low battery effects added to its renderer.");
        }
    }

    private bool _switchedOff;

    /// <summary>
    /// When the server part of the mod is missing (see ServerSettings.ServerMissing), switch the client part off:
    /// without it there are no settings and no battery items, and half-working patches only confuse the player.
    /// Harmony must be changed on the main thread, so this runs here and not in the request task.
    /// </summary>
    private void Update()
    {
        if (_switchedOff || !ServerSettings.ServerMissing) return;
        _switchedOff = true;
        var removed = 0;
        try
        {
            // Our patches: every patch method that comes from one of our DLLs (client, Fika).
            foreach (var original in Harmony.GetAllPatchedMethods().ToList())
            {
                var info = Harmony.GetPatchInfo(original);
                if (info == null) continue;
                var ours = info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)
                    .Where(p => p.PatchMethod?.DeclaringType?.Assembly.GetName().Name.StartsWith("BatteriesRecharged") == true)
                    .ToList();
                foreach (var patch in ours)
                {
                    new Harmony(patch.owner).Unpatch(original, patch.PatchMethod);
                    removed++;
                }
            }
        }
        catch (Exception e)
        {
            Log.LogError($"Couldn't switch off all patches ({removed} done): {e}");
        }
        // Our helpers on this GameObject (drain loop, low battery flicker, quick change) stop too.
        foreach (var c in GetComponents<MonoBehaviour>())
            if (c != this && c.GetType().Assembly == GetType().Assembly) c.enabled = false;
        Log.LogWarning($"The server part of BatteriesRecharged is not installed (user/mods/BatteriesRecharged). " +
                       $"The client part is switched off ({removed} patches removed). Install both parts, or remove both.");
    }
}
