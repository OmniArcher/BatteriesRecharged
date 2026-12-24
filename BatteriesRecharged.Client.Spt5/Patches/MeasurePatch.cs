using System;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using Grid = EFT.InventoryLogic.Grid;

namespace BatteriesRecharged.Client.Patches;

/// <summary>Right-click "MEASURE" on a loose battery: read it with the multimeter (see Multimeter).</summary>
public class MeasurePatch : ModulePatch
{
    private const string InteractionKey = "MEASURE";

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

    [PatchPostfix]
    public static void Postfix(ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
    {
        try
        {
            var item = itemContext?.Item;
            if (__result == null || !BatteryChargeDisplay.IsBattery(item) || !(item.CurrentAddress?.Container is Grid)) return; // loose ones only
            if (__result._dynamicInteractions.ContainsKey(InteractionKey)) return;
            __result.AddDynamicInteraction("batteriesrecharged_measure", InteractionKey, new Action(() => Multimeter.Measure(item)));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Measure menu: {e}");
        }
    }
}
