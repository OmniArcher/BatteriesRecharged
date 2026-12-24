using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// The drain loop. A Unity "MonoBehaviour": Unity calls Update() on it every frame.
///
/// Once a second, during a raid, it looks at YOUR equipped gear (helmet, headset, face cover, eyewear, weapons)
/// and, for every powered device that's on, takes charge out of its battery. When a battery runs out, or there's
/// no battery: lights and lasers are switched off using the game's own methods (so Fika sends it to other players);
/// NVGs and thermal goggles stay on but show black (GoggleBlackout); scopes show black (ScopePower); red dots lose
/// their dot; headsets lose their boost (HeadsetPowerPatch).
///
/// Nothing drains in the hideout.
///
/// "On" means:
///  - NVGs / thermal goggles: flipped down and switched on (see PowerSwitch)
///  - flashlights, lasers, tactical devices: switched on (weapon-mounted ones only while that weapon is in your hands)
///  - headsets: worn and switched on
///  - scopes and red dots: switched on, also while their weapon is on your back. The Leupold DeltaPoint is motion-activated
///    and has no power switch: while its weapon is in your hands
///
/// Only your own player is drained, so in Fika every player's game drains their own gear.
/// </summary>
public class BatteryDrainer : MonoBehaviour
{
    public BatteryDrainer(IntPtr pointer) : base(pointer) { }

    private const float TickSeconds = 1f;

    internal static readonly EquipmentSlot[] WornSlots =
    {
        EquipmentSlot.Headwear, EquipmentSlot.Earpiece, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear,
    };
    internal static readonly EquipmentSlot[] WeaponSlots =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster,
    };

    private static Il2CppSystem.Collections.Generic.IEnumerable<TacticalComboVisualController> HelmetLights(Player x) => x._helmetLightControllers;

    private float _timer;
    private readonly HashSet<string> _warned = new HashSet<string>(); // devices we've already announced as dead
    private readonly List<Item> _goggles = new List<Item>();          // worn NVGs / thermal goggles, refreshed each tick

    // ---------------------------------------------------------------- red dot / holo reticles
    //
    // A red dot's reticle is drawn by a CollimatorSight component on the sight's 3D model. The game's scope renderer
    // keeps a list of enabled CollimatorSights (they join when enabled, leave when disabled), and the mesh itself is a
    // normal MeshRenderer. So for a sight with no power we disable both; with power we enable them again.
    // The 5.0 game switches the renderer on again while you aim: DeadReticlePatch stops that.
    // Each sight model has a SightModVisualControllers component that points at its inventory item (SightMod.Item),
    // which is how we find its battery.

    private const float ReticleCheckSeconds = 0.25f;
    private const float ReticleRescanSeconds = 3f;
    private float _reticleTimer, _rescanTimer;
    private int _lastReticleCount = -1;
    private bool _reticleDamaged; // a watched sight is damaged: check every frame, so its flicker is smooth
    private Player _reticlePlayer;
    private Item _reticleHands;
    private readonly List<(SightModVisualControllers Sight, List<Reticle> Reticles)> _sights =
        new List<(SightModVisualControllers, List<Reticle>)>();
    private readonly Dictionary<int, ReticleState> _reticleShown = new Dictionary<int, ReticleState>(); // by Reticle.Id

    /// <summary>One reticle. Collimator is null for a sight whose model has only the glass with the reticle (Hensoldt RV).</summary>
    private sealed class Reticle
    {
        public int Id;
        public CollimatorSight Collimator;
        public Renderer Mesh;
    }

    private static readonly int MarkTexture = Shader.PropertyToID("_MarkTex"); // the reticle picture in the game's red dot shader

    /// <summary>The reticles of this sight only, not those of a sight mounted on it (an RV or red dot on the HKV carry handle).</summary>
    private static List<Reticle> FindReticles(SightModVisualControllers sight)
    {
        bool Mine(Component part) => part.GetComponentInParent<SightModVisualControllers>(true)?.GetInstanceID() == sight.GetInstanceID();

        var found = new List<Reticle>();
        foreach (var collimator in sight.GetComponentsInChildren<CollimatorSight>(includeInactive: true))
            if (Mine(collimator)) found.Add(new Reticle { Id = collimator.GetInstanceID(), Collimator = collimator, Mesh = collimator.Renderer });
        if (found.Count > 0 || !Power.IsRedDot(sight.SightMod?.Item)) return found;

        foreach (var mesh in sight.GetComponentsInChildren<MeshRenderer>(includeInactive: true))
        {
            var material = mesh.sharedMaterial;
            if (material == null || !material.HasProperty(MarkTexture) || !Mine(mesh)) continue;
            found.Add(new Reticle { Id = mesh.GetInstanceID(), Mesh = mesh });
            FirstRun.Log($"reticle of {sight.SightMod.Item.ShortName.Localized()}: no CollimatorSight, using its glass '{mesh.name}'.");
        }
        return found;
    }

    private static readonly HashSet<int> HiddenReticles = new HashSet<int>(); // instance IDs, for DeadReticlePatch

    /// <summary>Is this a red dot or holo sight without power, whose dot we hide?</summary>
    internal static bool IsReticleHidden(RenderStackStructure.ScopeMaskRenderingStructure.IOpticSight sight)
    {
        if (sight == null || HiddenReticles.Count == 0) return false;
        var reticle = sight.TryCast<CollimatorSight>();
        return reticle != null && HiddenReticles.Contains(reticle.GetInstanceID());
    }

    private static bool _checkDevices, _checkSights;

    /// <summary>A charge was changed by hand (DEBUG: SET CHARGE): don't wait for the next check.</summary>
    internal static void CheckNow() => _checkDevices = _checkSights = true;

    private void LateUpdate()
    {
        // Every frame: black screen while you wear goggles with no power (cheap: only the cached goggles).
        // Deliberately NOT only while switched on: flipping them up switches them off at once, but the game's NV
        // effect keeps drawing during its short fade-out, which briefly showed a working picture. When the goggles are
        // up the effect isn't drawn at all, so keeping the blackout armed then changes nothing.
        try
        {
            var me = Singleton<GameWorld>.Instance?.MainPlayer;
            var dark = me != null && me.HealthController.IsAlive &&
                       _goggles.Any(g => !PowerSwitch.IsWorking(g)); // dead or switched off
            GoggleBlackout.Set(dark);
            BotDamagedLights.Tick(Time.deltaTime); // calm bots switch off badly damaged lights
            BotDeadGoggles.Tick(Time.deltaTime);
            LowBatteryGoggles.Set(_goggles);
            Patches.GoggleLights.Refresh();
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Goggle blackout error: {e.Message}");
        }

        _reticleTimer += Time.deltaTime;
        _rescanTimer += Time.deltaTime;
        var due = _reticleTimer >= ReticleCheckSeconds || _checkSights;
        _checkSights = false;
        if (!due && !_reticleDamaged) return;
        if (due) _reticleTimer = 0f;

        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null) { _sights.Clear(); _reticleShown.Clear(); HiddenReticles.Clear(); _reticlePlayer = null; return; }

            if (due) Patches.ScopePower.Refresh(); // NV/thermal scope you're looking through: black if dead

            // Re-find the sights when the player or the weapon in hands changes, and every few seconds
            // (attachments can be swapped in raid).
            var hands = player.HandsController?.Item;
            if (due && (player != _reticlePlayer || hands != _reticleHands || _rescanTimer >= ReticleRescanSeconds))
            {
                _reticlePlayer = player;
                _reticleHands = hands;
                _rescanTimer = 0f;
                _sights.Clear();
                _reticleShown.Clear();
                // The weapon in your hands (first person) is built under the hands controller's own object, which is
                // NOT a child of the player object, so search both.
                var roots = new List<GameObject> { player.gameObject };
                var handsObject = player.HandsController?.ControllerGameObject;
                if (handsObject != null) roots.Add(handsObject);
                foreach (var sight in roots.SelectMany(r => r.GetComponentsInChildren<SightModVisualControllers>(includeInactive: true)).Distinct())
                {
                    var reticles = FindReticles(sight);
                    if (reticles.Count > 0) _sights.Add((sight, reticles));
                }
                var count = _sights.Sum(s => s.Reticles.Count);
                if (count != _lastReticleCount)
                {
                    _lastReticleCount = count;
                    Plugin.Verbose($"Reticle check: watching {count} red dot reticles on {_sights.Count} sights " +
                                       $"({string.Join(", ", _sights.Select(s => s.Sight.SightMod?.Item?.ShortName.Localized() ?? "?"))}).");
                }
            }

            _reticleDamaged = false;
            foreach (var (sight, reticles) in _sights)
            {
                if (sight == null) continue; // destroyed (weapon dropped etc.)
                var sightItem = sight.SightMod?.Item;
                var powered = PowerSwitch.IsWorking(sightItem);
                // A damaged red dot: the reticle cuts out now and then (the same loose contact as a damaged light).
                if (powered && DeviceCondition.Severity(sightItem) > 0f)
                {
                    _reticleDamaged = true;
                    powered = DeviceCondition.Contact(sightItem, BatteriesRechargedApi.Seed(sightItem), BatteriesRechargedApi.SharedTime) >= 1f;
                }
                // No power: a red dot loses its dot. An etched reticle stays, only its light goes out.
                var state = powered ? ReticleState.Lit : Power.IsEtched(sightItem) ? ReticleState.Unlit : ReticleState.Hidden;
                foreach (var reticle in reticles)
                {
                    if (reticle.Collimator == null && reticle.Mesh == null) continue; // destroyed
                    if (_reticleShown.TryGetValue(reticle.Id, out var shown) && shown == state) continue; // no change
                    if (state == ReticleState.Hidden) HiddenReticles.Add(reticle.Id);
                    else HiddenReticles.Remove(reticle.Id);
                    FirstRun.Log($"reticle of {sightItem?.ShortName.Localized()}: {state} (switch {(PowerSwitch.IsOn(sightItem) ? "on" : "off")}, battery {(Power.IsPowered(sightItem) ? "ok" : "dead")}).");
                    if (reticle.Collimator != null) reticle.Collimator.enabled = state != ReticleState.Hidden;
                    var mesh = reticle.Collimator != null ? reticle.Collimator.Renderer : reticle.Mesh;
                    if (mesh != null)
                    {
                        mesh.enabled = state != ReticleState.Hidden;
                        UnlitReticle.Set(mesh, state == ReticleState.Unlit);
                    }
                    _reticleShown[reticle.Id] = state;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Reticle check error: {e}");
        }
    }

    private void Update()
    {
        _timer += Time.deltaTime;
        if (_timer < TickSeconds && !_checkDevices) return;
        _checkDevices = false;
        var seconds = _timer;
        _timer = 0f;

        try
        {
            var world = Singleton<GameWorld>.Instance;
            var player = world?.MainPlayer;
            if (player == null || world is HideoutGameWorld)
            {
                DroppedLights.Clear();
                StoredDevices.CheckMenu();
            }
            if (player == null || !player.HealthController.IsAlive) return;
            var settings = ServerSettings.Get();
            if (settings == null) return;
            var inRaid = !(world is HideoutGameWorld);
            Tick(player, settings, seconds, drain: inRaid);
            if (inRaid) DroppedLights.Tick(settings, seconds);
            if (inRaid) LowBatteryBeep.Tick(player, seconds);
            if (inRaid) OtherPlayers.Tick(world, settings, seconds); // Fika: other players' lights dim on your screen too
            Patches.Headset.Refresh(player); // dead/revived headset → re-pick hearing
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Drain loop error: {e}");
        }
    }

    private void Tick(Player player, ClientSettings settings, float seconds, bool drain)
    {
        var equipment = player.Inventory.Equipment;
        var handsItem = player.HandsController?.Item;
        var inHands = handsItem != null ? new HashSet<Item>(handsItem.GetAllItems()) : new HashSet<Item>();
        _goggles.Clear();

        foreach (var slotName in WornSlots.Concat(WeaponSlots))
        {
            var root = equipment.GetSlot(slotName)?.ContainedItem;
            if (root == null) continue;
            var onWeapon = WeaponSlots.Contains(slotName);

            foreach (var device in root.GetAllItems())
            {
                if (!settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) continue;
                if (!onWeapon && (info.Category == "NightVision" || info.Category == "ThermalVision")) _goggles.Add(device);
                ReportNoSwitch(device, info.Category);
                if (!IsOn(device, info.Category, onWeapon, inHands.Contains(device))) continue;
                if (DeviceCondition.IsBroken(device)) continue; // a broken device draws nothing

                var charge = Power.BatteryCharge(device);
                if (drain && charge != null && charge.Value > 0f)
                {
                    var perSecond = 100f / (Mathf.Max(0.01f, info.Hours) * 3600f) * settings.Drain;
                    Power.DrainAll(device, seconds * perSecond);
                }

                if (charge == null || charge.Value <= 0.001f)
                    PowerOff(player, device, info.Category, onWeapon);
                else
                    _warned.Remove(device.Id.ToString());
            }
        }

        DrainExtraDevices(player, settings, seconds, drain, inHands);
    }

    /// <summary>Devices another mod holds outside our slots (BatteriesRechargedApi.ExtraActiveDevices) drain like a worn flashlight.</summary>
    private void DrainExtraDevices(Player player, ClientSettings settings, float seconds, bool drain, HashSet<Item> inHands)
    {
        var source = BatteriesRechargedApi.ExtraActiveDevices;
        if (source == null) return;
        IEnumerable<Item> extra;
        try { extra = source(player); }
        catch (Exception e)
        {
            Plugin.Verbose($"ExtraActiveDevices threw: {e.Message}");
            return;
        }
        if (extra == null) return;

        foreach (var device in extra.Distinct())
        {
            if (device == null || !settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) continue;
            if (!IsOn(device, info.Category, onWeapon: false, inHands.Contains(device))) continue;
            if (DeviceCondition.IsBroken(device)) continue;

            var charge = Power.BatteryCharge(device);
            if (drain && charge != null && charge.Value > 0f)
            {
                var perSecond = 100f / (Mathf.Max(0.01f, info.Hours) * 3600f) * settings.Drain;
                Power.DrainAll(device, seconds * perSecond);
            }

            if (charge == null || charge.Value <= 0.001f)
            {
                var custom = BatteriesRechargedApi.ExtraDevicePowerOff;
                if (custom != null)
                {
                    try { custom(device); }
                    catch (Exception e) { Plugin.Verbose($"ExtraDevicePowerOff threw: {e.Message}"); }
                }
                else
                    PowerOff(player, device, info.Category, onWeapon: false);
            }
            else
                _warned.Remove(device.Id.ToString());
        }
    }

    private static readonly HashSet<string> NoSwitchReported = new HashSet<string>(); // template IDs

    /// <summary>
    /// A device (usually from another mod) that lacks the game component its category switches with never counts as on,
    /// so it never drains. Said once per item type, to help with bug reports.
    /// </summary>
    private static void ReportNoSwitch(Item device, string category)
    {
        bool missing;
        switch (category)
        {
            case "NightVision":
            case "ThermalVision":
                missing = Togglable(device) == null;
                break;
            case "Flashlight":
            case "TacticalCombo":
            case "LightLaser":
                missing = device.GetItemComponent<LightComponent>() == null;
                break;
            default:
                return; // headsets, scopes and red dots use our own switch
        }
        if (missing && NoSwitchReported.Add(device.TemplateId.ToString()))
            Plugin.Verbose($"{device.LocalizedName()} ({device.TemplateId}, {category}) has no on/off control we know, so it never drains.");
    }

    internal static bool IsOn(Item device, string category, bool onWeapon, bool inHands)
    {
        switch (category)
        {
            case "NightVision":
            case "ThermalVision":
                return Togglable(device)?.On == true && PowerSwitch.IsOn(device);
            case "Flashlight":
            case "TacticalCombo":
            case "LightLaser":
                var light = device.GetItemComponent<LightComponent>();
                return light != null && light.IsActive && (!onWeapon || inHands);
            case "Headphones":
                return PowerSwitch.IsOn(device); // worn, and not switched off
            case "SpecialScope":
            case "Collimator":
            case "CompactCollimator":
                return PowerSwitch.HasSwitch(device) ? PowerSwitch.IsOn(device) : inHands;
            default:
                return false;
        }
    }

    private static TogglableComponent Togglable(Item device) =>
        device.GetItemComponent<NightVisionComponent>()?.Togglable ?? device.GetItemComponent<ThermalVisionComponent>()?.Togglable;

    /// <summary>Switches a device off because it has no power, using the game's own (network-synced) ways.</summary>
    private void PowerOff(Player player, Item device, string category, bool onWeapon)
    {
        var switchedOff = false;
        switch (category)
        {
            case "NightVision":
            case "ThermalVision":
                // Goggles stay on (flipped down); with no power you just see black (GoggleBlackout).
                break;

            case "Flashlight":
            case "TacticalCombo":
            case "LightLaser":
                var light = device.GetItemComponent<LightComponent>();
                if (light == null || !light.IsActive) break;
                var off = new LightsState { Id = device.Id.ToString(), IsActive = false, LightMode = light.SelectedMode };
                if (onWeapon && player.HandsController is Player.FirearmController firearm)
                {
                    firearm.SetLightsState(new[] { off }, force: true);
                }
                else
                {
                    // A helmet-mounted light: switch it off, update its beam, and send the headlights packet.
                    light.SetLightState(off);
                    foreach (var controller in HelmetLights(player) ?? new Il.List<TacticalComboVisualController>())
                        if (controller.LightMod == light) controller.UpdateBeams(player.IsYourPlayer);
                    player.SendHeadlightsPacket(isSilent: false);
                }
                switchedOff = true;
                break;

            // Headsets, scopes and red dots stay switched on: ScopePower, HeadsetPowerPatch and the reticle check handle them.
        }

        var key = device.Id.ToString();
        if (_warned.Add(key))
        {
            if (Plugin.DeadMessages.Value) NotificationManager.DisplayWarningNotification($"{device.ShortName.Localized()}: battery dead");
            Plugin.Verbose($"{device.LocalizedName()} has no power{(switchedOff ? ", switched it off" : "")}.");
        }
    }
}
