using System.Linq;
using System.Reflection;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// The headlight key: the game switches your helmet lights on or off. Any light it switched on without power goes off again.
/// (LightComponent.SetLightState can't be patched on 5.0: the game never runs a patch on it.)
/// </summary>
public class HeadLightsPowerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Player), nameof(Player.SwitchHeadLights));

    [PatchPostfix]
    public static void Postfix(Player __instance)
    {
        var controllers = __instance._helmetLightControllers;
        if (controllers == null) return;
        foreach (var controller in controllers)
        {
            var light = controller?.LightMod;
            if (light == null || !light.IsActive || Power.IsPowered(light.Item)) continue;
            light.SetLightState(new LightsState { Id = light.Item.Id.ToString(), IsActive = false, LightMode = light.SelectedMode });
            controller.UpdateBeams(__instance.IsYourPlayer);
        }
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
        foreach (var type in new[] { typeof(Player.FirearmController), typeof(ClientFirearmController) })
        {
            var method = type.GetMethod(nameof(Player.FirearmController.SetLightsState),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (method == null || method.IsAbstract) continue;
            Plugin.Enable(new WeaponLightsPowerPatch(method));
            Plugin.Verbose($"Weapon light power check added to {type.FullName}.SetLightsState");
        }
    }

    [PatchPrefix]
    public static void Prefix(Player.FirearmController __instance, Il2CppReferenceArray<LightsState> lightsStates)
    {
        if (lightsStates == null) return;
        var parts = __instance.Item?.GetAllItems().ToList();
        if (parts == null) return;
        for (var i = 0; i < lightsStates.Length; i++)
        {
            var state = lightsStates[i]; // a copy: the game keeps structs in the array
            if (!state.IsActive) continue;
            var id = state.Id;
            var device = parts.FirstOrDefault(p => p.Id.ToString() == id);
            if (device == null || Power.IsPowered(device)) continue;
            state.IsActive = false;
            lightsStates[i] = state;
        }
    }
}
