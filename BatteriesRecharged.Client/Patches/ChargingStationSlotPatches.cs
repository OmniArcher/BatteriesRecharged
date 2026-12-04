using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT.Hideout;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Shows the slot menu (the Generator's "fuel" panel) for the Charging Station.
///
/// That panel only appears for a level that has "fuel supply" data. The game fills that data in itself, only for
/// the Generator and Air filter (in PrepareConsumptionData). After it runs, we fill it in for our station too.
/// </summary>
public class ChargingStationSupplyDataPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutRepresentation), nameof(HideoutRepresentation.PrepareConsumptionData));

    [PatchPostfix]
    public static void Postfix(Stage stage, int level, EFT.EAreaType type)
    {
        if (type != ChargingStation.AreaType || level <= 0) return;
        stage.FuelSupply.Data = new List<FuelConsumption> { new FuelConsumption { AmountPerSecond = 0f } };
    }
}

/// <summary>
/// The list of items you can pick for a slot normally hides items with 0 charge (an empty fuel can is useless).
/// For the Charging Station, empty batteries are exactly what you want to put in, so show them too.
/// </summary>
public class ChargingStationPickEmptyPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<FuelSelectionCell, IConsumer> ConsumerOf =
        AccessTools.FieldRefAccess<FuelSelectionCell, IConsumer>("_consumer");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.PropertyGetter(typeof(ItemSelectionCell), nameof(ItemSelectionCell.AvailableItems));

    [PatchPostfix]
    public static void Postfix(ItemSelectionCell __instance, ref IEnumerable<Item> __result)
    {
        if (__instance is not FuelSelectionCell cell || ConsumerOf(cell) is not ChargingStationBehaviour) return;
        __result = Singleton<HideoutRepresentation>.Instance.GetAvailableItemsByFilter<Item>(cell.SelectingItems);
    }
}

/// <summary>
/// Keeps each bay's "48/100" number current while the battery charges. The game's cell only refreshes when the value
/// changes AND was above 0 (fuel only ever goes down), so a battery charging up from 0 would never refresh.
/// </summary>
public class ChargingStationCellRefreshPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<FuelSelectionCell, IConsumer> ConsumerOf =
        AccessTools.FieldRefAccess<FuelSelectionCell, IConsumer>("_consumer");
    private static readonly AccessTools.FieldRef<FuelSelectionCell, float> ShownValue =
        AccessTools.FieldRefAccess<FuelSelectionCell, float>("_resourceCount");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.Update));

    [PatchPostfix]
    public static void Postfix(FuelSelectionCell __instance)
    {
        if (ConsumerOf(__instance) is not ChargingStationBehaviour) return;
        var charge = __instance.FuelItem;
        if (charge != null && UnityEngine.Mathf.Abs(charge.Value - ShownValue(__instance)) >= 0.5f)
            __instance.UpdateDetails();
    }
}

/// <summary>
/// Each slot shows the item's charge ("48/100"), plus a "time left" clock and a "no fuel" warning meant for fuel.
/// Those two don't make sense for a charger, so hide them for our station.
/// </summary>
public class ChargingStationCellDetailsPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<FuelSelectionCell, IConsumer> ConsumerOf =
        AccessTools.FieldRefAccess<FuelSelectionCell, IConsumer>("_consumer");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.UpdateDetails));

    [PatchPostfix]
    public static void Postfix(FuelSelectionCell __instance)
    {
        if (ConsumerOf(__instance) is not ChargingStationBehaviour) return;
        if (__instance._timePanel != null) __instance._timePanel.SetActive(false);
        if (__instance._noFuelPanel != null) __instance._noFuelPanel.SetActive(false);
        // The charge as "82%", or "?" when it can't be seen (F12 "Realistic battery charge", BatteryChargeDisplay).
        var charge = __instance.FuelItem;
        if (charge != null && __instance._details != null)
            __instance._details.text = BatteryChargeDisplay.Visible(charge.Item) ? BatteryChargeDisplay.Percent(charge) : "?";
    }
}
