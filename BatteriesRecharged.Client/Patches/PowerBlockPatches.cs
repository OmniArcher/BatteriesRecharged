using System.Linq;
using System.Reflection;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Flashlights, lasers and tactical devices: never switch ON without power.
///
/// Every light change ends in LightComponent.SetLightState (weapon lights, helmet lights, bots). If it's asked to
/// switch on an unpowered light, we change the request to "stay off". The helmet-light network packet is built from
/// these states afterwards, so other players see it off too.
/// </summary>
public class LightPowerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(LightComponent), nameof(LightComponent.SetLightState));

    [PatchPrefix]
    public static void Prefix(LightComponent __instance, ref LightsState state)
    {
        if (state.IsActive && !Power.IsPowered(__instance.Item)) state.IsActive = false;
    }
}

/// <summary>
/// Weapon lights: the light switch on the weapon in your hands goes through FirearmController.SetLightsState,
/// which sets each light's IsActive DIRECTLY (it never calls LightComponent.SetLightState, so LightPowerPatch
/// can't catch it). Without this, an unpowered light visibly flashed on until the drain loop switched it off.
///
/// Several classes override SetLightsState: the base Player.FirearmController, ClientFirearmController (online),
/// and possibly Fika's own controllers, which may send their network packet before calling the base. So we patch
/// every one of them: Plugin finds all firearm controller types with their own SetLightsState at startup
/// (PatchAll below) and creates one of these patches for each.
/// Before any of them runs, unpowered lights in the request are changed to "off": the switch clicks, nothing lights.
/// </summary>
public class WeaponLightsPowerPatch : ModulePatch
{
    private readonly MethodBase _target;

    private WeaponLightsPowerPatch(MethodBase target) : base($"BatteriesRecharged_WeaponLights_{target.DeclaringType?.Name}")
    {
        _target = target;
    }

    protected override MethodBase GetTargetMethod() => _target;

    /// <summary>Patches SetLightsState on Player.FirearmController and every subclass that overrides it.</summary>
    public static void PatchAll()
    {
        var baseType = typeof(Player.FirearmController);
        foreach (var type in AccessTools.AllTypes().Where(t => baseType.IsAssignableFrom(t)))
        {
            var method = type.GetMethod(nameof(Player.FirearmController.SetLightsState),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (method == null || method.IsAbstract) continue;
            new WeaponLightsPowerPatch(method).Enable();
            Plugin.Verbose($"Weapon light power check added to {type.FullName}.SetLightsState");
        }
    }

    [PatchPrefix]
    public static void Prefix(Player.FirearmController __instance, LightsState[] lightsStates)
    {
        if (lightsStates == null) return;
        var parts = __instance.Item?.GetAllItems().ToList();
        if (parts == null) return;
        for (var i = 0; i < lightsStates.Length; i++)
        {
            if (!lightsStates[i].IsActive) continue;
            var id = lightsStates[i].Id;
            var device = parts.FirstOrDefault(p => p.Id.ToString() == id);
            if (device != null && !Power.IsPowered(device)) lightsStates[i].IsActive = false;
        }
    }
}
