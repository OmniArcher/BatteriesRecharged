using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// How a battery's own charge is shown: in its examine window, on its inventory cell and in the Charging Station's
/// bay panel. The game shows it as "82.00" with a bar, and "82/100" on the cell.
/// - Default: a percentage ("82%").
/// - F12 "Realistic battery charge": you can't see how full a battery is. Disposables never show it; rechargeables
///   show it only while they sit in a bay of a level 3 Charging Station (its smart chargers have screens).
/// </summary>
public static class BatteryChargeDisplay
{
    // Disposables: CR123A, CR2032, AAA (ours) and the game's AA and D. Rechargeables come from the server (chargeHours).
    private static readonly HashSet<string> Disposables = new()
    {
        "c6a9333ec824665bb8fea284", "2ce3df847bd3dfb42dcb699a", "11b5e7e0198a55a24fce9c0b",
        "5672cb124bdc2d1a0f8b4568", "5672cb304bdc2dc2088b456a",
    };

    public static bool IsRechargeable(Item item) =>
        item != null && !Multimeter.Is(item) && // the multimeter charges in the station too, but it isn't a battery
        ServerSettings.Get()?.ChargeHours.ContainsKey(item.TemplateId.ToString()) == true;

    public static bool IsBattery(Item item) =>
        item != null && (Disposables.Contains(item.TemplateId.ToString()) || IsRechargeable(item));

    /// <summary>Can you see this battery's charge right now?</summary>
    public static bool Visible(Item item)
    {
        if (!Plugin.ChargeHidden) return true;
        // Realistic: only a rechargeable sitting in a bay of the top-level station (its smart chargers have screens).
        return IsRechargeable(item) && ChargingStationBehaviour.BuiltLevel >= ChargingStation.StageCount - 1 &&
               ChargingStationBehaviour.InBay(item);
    }

    public static string Percent(ResourceComponent charge) =>
        charge.MaxResource > 0f ? $"{Mathf.FloorToInt(charge.Value / charge.MaxResource * 100f + 0.001f)}%" : "0%";

    /// <summary>The text when the charge can't be seen.</summary>
    public static string Hidden(Item item) =>
        IsRechargeable(item) ? $"UNKNOWN (put it in a level {ChargingStation.StageCount - 1} Charging Station)" : "UNKNOWN";
}

/// <summary>Examine window: the game's "Resource" line of a battery becomes "82%", or UNKNOWN (realistic).</summary>
public class BatteryExaminePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.Show));

    [PatchPrefix]
    public static void Prefix(ItemContext itemContext)
    {
        try
        {
            var item = itemContext?.Item;
            if (!BatteryChargeDisplay.IsBattery(item)) return;
            var charge = item.GetItemComponent<ResourceComponent>();
            if (charge == null) return;
            foreach (var attribute in item.Attributes)
            {
                if (attribute.Id is not EItemAttributeId id || id != EItemAttributeId.Resource) continue;
                // Worked out each time the window draws, so the F12 setting and the station level apply at once.
                attribute.StringValue = () => BatteryChargeDisplay.Visible(item)
                    ? BatteryChargeDisplay.Percent(charge)
                    : BatteryMemory.Recall(item) is { } known
                        ? $"~{Mathf.FloorToInt(known + 0.001f)}% (measured)"
                        : BatteryChargeDisplay.Hidden(item);
                attribute.DisplayType = () => BatteryChargeDisplay.Visible(item)
                    ? EItemAttributeDisplayType.FullBar
                    : EItemAttributeDisplayType.Compact; // no bar: the bar would give the charge away
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Battery examine line failed: {e.Message}");
        }
    }
}

/// <summary>Inventory cell: "82/100" becomes "82%", or nothing (realistic).</summary>
public class BatteryCellValuePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(GridItemView), nameof(GridItemView.UpdateInfo));

    [PatchPostfix]
    public static void Postfix(GridItemView __instance)
    {
        try
        {
            var item = __instance.Item;
            var meter = Multimeter.Is(item); // it has a screen: its own charge always shows
            if (!meter && !BatteryChargeDisplay.IsBattery(item) || !__instance.Examined) return;
            var charge = item.GetItemComponent<ResourceComponent>();
            if (charge == null || charge.MaxResource <= 0f) return;
            if (meter || BatteryChargeDisplay.Visible(item))
                __instance.UpdateItemValue($"<color=#dadabc>{BatteryChargeDisplay.Percent(charge)}</color>");
            else
                __instance.UpdateItemValue(BatteryMemory.Recall(item) is { } known // measured with the multimeter
                    ? $"<color={Multimeter.Colour(known)}>~{Mathf.FloorToInt(known + 0.001f)}%</color>"
                    : string.Empty);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Battery cell value failed: {e.Message}");
        }
    }
}
