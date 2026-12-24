using System;
using System.Linq;
using System.Reflection;
using BSG.CameraEffects;
using Comfort.Common;
using EFT;
using EFT.ActiveHeadphones;
using EFT.CameraControl;
using EFT.DataProviding;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Headsets with no power (or switched off) lose their hearing boost.
///
/// The game picks your "hearing" in Player.UpdatePhonesReally: it finds your headset (ear slot, or built into the
/// helmet) and applies its sound template (the amplified, compressed sound). With no headset it uses the muffled
/// sound of your helmet/face cover instead. It runs whenever your head gear changes; the drain loop also asks for
/// it again when a headset's battery dies or is replaced (see Headset.Refresh).
///
/// A dead headset still covers your ears, so after the game has picked, we replace a dead headset's template
/// with a "passive ear protection" one: muffled by the amount in the server config (deadHeadsetMuffle).
/// </summary>
public class HeadsetPowerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player), nameof(Player.UpdatePhonesReally));

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        try
        {
            if (!__instance.IsYourPlayer) return;
            var headset = Headset.Find(__instance);
            if (headset == null || PowerSwitch.IsWorking(headset)) return;
            if (!DataProvider.TryGetData<HeadphonesLocalTemplatesContainer>(out var templates)) return;

            var muffle = ServerSettings.Get()?.DeadHeadsetMuffle ?? "Low";
            var strength = Enum.TryParse<EDeafStrength>(muffle, ignoreCase: true, out var s) ? s : EDeafStrength.Low;
            Singleton<BetterAudio>.Instance.ApplyHeadphonesTemplate(templates.GetHeadphonesTemplateByDeaf(strength));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Headset power check failed: {e.Message}");
        }
    }
}

/// <summary>Headset helpers.</summary>
public static class Headset
{
    private static bool? _lastPowered;

    /// <summary>Your active headset: in the ear slot, or built into the helmet (the same search the game does).</summary>
    public static Headphones Find(Player player)
    {
        var equipment = player.Equipment;
        if (equipment.GetSlot(EquipmentSlot.Earpiece).ContainedItem is Headphones earpiece) return earpiece;
        return (equipment.GetSlot(EquipmentSlot.Headwear).ContainedItem as CompoundItem)?
            .GetAllItemsFromCollection().OfType<Headphones>().FirstOrDefault();
    }

    /// <summary>
    /// Called by the drain loop once a second: if your headset's power state changed (battery died, or a fresh one
    /// was put in), ask the game to pick your hearing again, which runs HeadsetPowerPatch.
    /// </summary>
    public static void Refresh(Player player)
    {
        var headset = Find(player);
        bool? powered = headset == null ? (bool?)null : PowerSwitch.IsWorking(headset);
        if (powered == _lastPowered) return;
        _lastPowered = powered;
        player.UpdatePhones();
    }
}

/// <summary>
/// NV and thermal scopes with no power (or switched off) show black. Thermal scopes also lose everything painted on the
/// lens (ScopeBatteryBar). Red dots with a magnifier (EOTech HHS-1) only lose their reticle: the glass needs no power.
///
/// When you aim through a scope, OpticCameraUpdaterRs.CopyComponentFromOptic sets up the scope's camera (zoom
/// effects, thermal or night vision...). Afterwards, if the scope is a powered device with no charge, we make that
/// camera draw nothing but black and switch its thermal/NV effect off: a dead digital screen.
/// The drain loop calls ScopePower.Refresh 4 times a second, so a battery dying (or being replaced) while you aim
/// takes effect straight away. Normal glass scopes have no battery slot, so they're never affected.
/// </summary>
public class ScopePowerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(OpticCameraUpdaterRs), nameof(OpticCameraUpdaterRs.CopyComponentFromOptic));

    [PatchPostfix]
    public static void Postfix(OpticCameraUpdaterRs __instance, OpticSight opticSight)
    {
        ScopePower.OnScopeSetUp(__instance, opticSight);
    }
}

public static class ScopePower
{
    private static OpticCameraUpdaterRs _updater;
    private static OpticSight _sight;
    private static Item _item;   // the item of the scope you look through (set by Refresh)
    private static bool _thermal; // a thermal scope?
    private static bool _blackedOut;
    private static bool _reapplying;

    // The camera settings we change, saved so they can be put back exactly.
    private static int _savedCullingMask;
    private static CameraClearFlags _savedClearFlags;
    private static Color _savedBackground;
    private static bool _savedThermal, _savedNight; // were the thermal / NV effects on before we blacked out?

    /// <summary>The scope you look through now, as an item (null if none).</summary>
    public static Item CurrentItem => _sight != null ? _item : null;

    /// <summary>The camera of the scope you look through (null if none). RenderStackVision changes its picture.</summary>
    public static Camera ScopeCamera
    {
        get
        {
            if (_updater == null) return null;
            var camera = _updater._opticCamera;
            return camera != null ? camera : _updater.GetComponent<Camera>();
        }
    }

    /// <summary>Is the scope you look through dead (no power, or switched off)?</summary>
    public static bool IsDark => _blackedOut && _sight != null;

    /// <summary>Is this effect component on the scope's own camera (not the main camera)?</summary>
    public static bool IsScopeCamera(Component effect) =>
        _updater != null && effect != null && effect.gameObject == _updater.gameObject;

    public static void OnScopeSetUp(OpticCameraUpdaterRs updater, OpticSight sight)
    {
        if (_reapplying) return;
        // The game just reset the camera for this scope, so whatever we changed before no longer applies.
        // (Effects only if it's the same scope: for a new scope the game has just set its own effects up.)
        if (_blackedOut && _updater != null) RestoreCamera(restoreEffects: sight == _sight);
        _updater = updater;
        _sight = sight;
        var data = sight != null ? sight.GetComponentInChildren<ScopeData>(true) : null;
        var thermalData = data != null ? data.ThermalVisionData : null;
        // 5.0 keeps this in OpticSettings; ScopeData is the older place.
        var settings = sight != null ? sight.OpticSettings : null;
        _thermal = thermalData != null && thermalData.ThermalVision ||
                   settings != null && settings.ThermalVision?.IsEnabled == true;
        Refresh();
    }

    /// <summary>Black out the current scope if it has no power; bring it back if it has.</summary>
    public static void Refresh()
    {
        try
        {
            if (_updater == null || _sight == null) return;
            var item = _sight.GetComponentInParent<SightModVisualControllers>()?.SightMod?.Item;
            _item = item;
            var redDot = Power.IsRedDot(item);
            var powered = redDot || PowerSwitch.IsWorking(item);

            if (!powered && !_blackedOut)
            {
                var camera = ScopeCamera;
                if (camera == null) return;
                _savedCullingMask = camera.cullingMask;
                _savedClearFlags = camera.clearFlags;
                _savedBackground = camera.backgroundColor;
                camera.cullingMask = 0;                       // draw no objects...
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;         // ...just black
                SaveEffects();
                SetEffects(false, false);
                _blackedOut = true;
                FirstRun.Log("scope camera: black, no power.");
            }
            else if (powered && _blackedOut)
            {
                RestoreCamera(restoreEffects: true);
                // Let the game set the scope up again (thermal/NV effects etc.) for this sight.
                _reapplying = true;
                try { _updater.CopyComponentFromOptic(_sight); }
                finally { _reapplying = false; }
            }

            ScopeBatteryBar.Refresh(_sight, item, hideWhenOff: _thermal || redDot); // last, so a problem here can't stop the blackout above
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Scope power check failed: {e.Message}");
        }
    }

    private static void RestoreCamera(bool restoreEffects)
    {
        var camera = ScopeCamera;
        if (camera != null)
        {
            camera.cullingMask = _savedCullingMask;
            camera.clearFlags = _savedClearFlags;
            camera.backgroundColor = _savedBackground;
            // Put the thermal / NV effects back as they were. (Asking the game to set the scope up again isn't
            // enough: it skips that when it's the same scope as last time, which left a revived thermal scope in colour.)
            if (restoreEffects) SetEffects(_savedThermal, _savedNight);
        }
        _blackedOut = false;
    }

    private static void SaveEffects()
    {
        _savedThermal = _updater.GetComponent<global::ThermalVision>()?.enabled ?? false;
        _savedNight = _updater.GetComponent<BSG.CameraEffects.NightVision>()?.enabled ?? false;
    }

    private static void SetEffects(bool thermalOn, bool nightOn)
    {
        var thermal = _updater.GetComponent<global::ThermalVision>();
        if (thermal != null) thermal.enabled = thermalOn;
        var night = _updater.GetComponent<BSG.CameraEffects.NightVision>();
        if (night != null) night.enabled = nightOn;
    }
}
