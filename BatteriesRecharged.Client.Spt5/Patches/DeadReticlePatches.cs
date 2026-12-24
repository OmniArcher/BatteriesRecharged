using System.Reflection;
using EFT.CameraControl;
using HarmonyLib;
using RenderStackStructure.Core;
using RenderStackStructure.ScopeMaskRenderingStructure;
using RenderStackStructure.ImageEffects.CrosshairEffectStructure;
using SPTushonka.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Keeps the dot of a dead or switched-off sight hidden (all red dots and holographic sights).
///
/// New in 5.0: while you aim, the camera manager tells its CrosshairEffectController which sight you look through, and
/// that switches the sight's renderer on again (off only when the thermal goggles draw the dot themselves). So hiding the
/// renderer in the reticle check (BatteryDrainer) was undone at once. Here "show" becomes "hide" for those sights.
/// </summary>
public class DeadReticlePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(CrosshairEffectController), nameof(CrosshairEffectController.SetCollimatorRendererVisible));

    [PatchPrefix]
    public static void Prefix(IOpticSight opticSight, ref bool isVisible)
    {
        if (!isVisible || !BatteryDrainer.IsReticleHidden(opticSight)) return;
        isVisible = false;
        FirstRun.Log("red dot: the game tried to show the reticle of a sight without power, kept hidden.");
    }
}

/// <summary>The same with thermal goggles on: then this effect draws the dot, not the sight's own renderer.</summary>
public class DeadReticleThermalPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(CrosshairEffect), nameof(CrosshairEffect.Render));

    [PatchPrefix]
    public static bool Prefix(CrosshairEffect __instance, ref RenderResult __result)
    {
        if (!BatteryDrainer.IsReticleHidden(__instance._opticSight)) return true;
        __result = RenderResult.Skip; // draws nothing
        FirstRun.Log("red dot: reticle without power not drawn in the thermal picture.");
        return false;
    }
}
