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
        (ServerSettings.Get()?.ChargeHours.ContainsKey(item.TemplateId.ToString()) == true || Power.IsWireless(item));

    public static bool IsBattery(Item item) =>
        item != null && (Disposables.Contains(item.TemplateId.ToString()) || IsRechargeable(item));

    /// <summary>The item's own charge: a loose battery's own component, or a wireless device's sealed cell.</summary>
    public static ResourceComponent Charge(Item item) =>
        Power.IsWireless(item) ? Power.BatteryCharge(item) : item?.GetItemComponent<ResourceComponent>();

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
            var charge = BatteryChargeDisplay.Charge(item);
            if (charge == null) return;

            string ValueText() => BatteryChargeDisplay.Visible(item)
                ? BatteryChargeDisplay.Percent(charge)
                : BatteryMemory.Recall(item) is { } known
                    ? $"~{Mathf.FloorToInt(known + 0.001f)}% (measured)"
                    : BatteryChargeDisplay.Hidden(item);

            if (Power.IsWireless(item))
            {
                // A wireless device's cell is locked inside it and can never be examined on its own, so the game
                // never gives the device itself a "Resource" line. Add one, the same way PowerExaminePatch adds its
                // POWER/BATTERY lines: a custom attribute ID, not a real EItemAttributeId.
                //
                // The label text itself must not be the single word "Charge": the vanilla locale file has an
                // unrelated entry "Charge": "Bolt" (English), and whatever draws this row resolves the label through
                // the locale table when a matching key exists, showing "Bolt" instead of our text ("BOLT" in the
                // examine window's small-caps style). "Battery Charge" cannot collide with any single-word key.
                item.Attributes ??= new List<ItemAttribute>();
                if (!item.Attributes.Exists(a => a.Id is BatteryAttributeId mine && mine == BatteryAttributeId.Charge))
                {
                    item.Attributes.Add(new ItemAttribute(BatteryAttributeId.Charge)
                    {
                        Name = "BATTERY CHARGE",
                        DisplayNameFunc = () => "Battery Charge",
                        Base = () => 0f,
                        StringValue = ValueText,
                        DisplayType = () => EItemAttributeDisplayType.Compact,
                    });
                }
                return;
            }

            // A real battery: rename its own native "Resource" line instead of adding a new one.
            ItemAttribute attribute = null;
            foreach (var a in item.Attributes)
                if (a.Id is EItemAttributeId id && id == EItemAttributeId.Resource) { attribute = a; break; }
            if (attribute == null) return;

            // Worked out each time the window draws, so the F12 setting and the station level apply at once.
            // Not the single word "Charge": see the comment above the wireless-device branch.
            attribute.Name = "Battery Charge";
            attribute.StringValue = ValueText;
            attribute.DisplayType = () => EItemAttributeDisplayType.Compact; // text only, no bar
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
            // A wireless device's grid icon gets its charge from the examine window's attribute row instead
            // (BatteryExaminePatch); showing it here too would read as a duplicate on the same screen.
            if (Power.IsWireless(item)) return;
            if (!meter && !BatteryChargeDisplay.IsBattery(item) || !__instance.Examined) return;
            var charge = meter ? item.GetItemComponent<ResourceComponent>() : BatteryChargeDisplay.Charge(item);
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
