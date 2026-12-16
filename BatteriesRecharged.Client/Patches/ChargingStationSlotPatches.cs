using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using TMPro;
using UnityEngine;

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
        var charge = WirelessRows.ChargeShown(__instance);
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
        var charge = WirelessRows.ChargeShown(__instance);
        if (charge != null && __instance._details != null)
        {
            __instance._details.text = BatteryChargeDisplay.Visible(charge.Item) ? BatteryChargeDisplay.Percent(charge) : "?";
            WirelessRows.SetShown(__instance, charge.Value); // a device has no charge of its own: remember the cell's, so the cell is not redrawn every frame
        }
    }
}

/// <summary>
/// The Charging Station's wireless bays: after the battery bays, the station menu shows one more row for each wireless bay
/// (from level 2). It is the game's own bay row (the one the Generator uses), but it takes wireless devices from the stash.
/// The server keeps the device together with its sealed cell, and the cell charges while the device sits in the bay.
/// </summary>
public class WirelessRows : ModulePatch
{
    private static readonly AccessTools.FieldRef<ItemSelectionCell, Item> CurrentOf =
        AccessTools.FieldRefAccess<ItemSelectionCell, Item>("CurrentItem");
    private static readonly AccessTools.FieldRef<FuelSelectionCell, float> ShownValue =
        AccessTools.FieldRefAccess<FuelSelectionCell, float>("_resourceCount");

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSupplyPanel), nameof(FuelSupplyPanel.CreateViews));

    /// <summary>The charge a bay row shows: the item's own (a battery or the multimeter), or a wireless device's sealed cell.</summary>
    public static ResourceComponent ChargeShown(FuelSelectionCell cell) =>
        cell.FuelItem ?? ChargingStationBehaviour.ChargeOf(CurrentOf(cell));

    public static void SetShown(FuelSelectionCell cell, float value) => ShownValue(cell) = value;

    /// <summary>CreateViews is async: the rows are added once the original has built the battery bays.</summary>
    [PatchPostfix]
    public static void Postfix(FuelSupplyPanel __instance, IConsumer consumer, ref Task __result)
    {
        if (consumer is not ChargingStationBehaviour behaviour || behaviour.WirelessCount == 0) return;
        __result = AddRows(__result, __instance, behaviour);
    }

    private static async Task AddRows(Task original, FuelSupplyPanel panel, ChargingStationBehaviour behaviour)
    {
        await original;
        if (panel == null || panel._fuelTankTemplate == null) return;

        // Bay 0 ("Wireless charger") takes every wireless device the server told us about; bay 1 ("USB charger") takes
        // only the multimeter.
        var settings = ServerSettings.Get();
        var devices = settings == null ? new List<MongoID>()
            : settings.Devices.Where(kv => kv.Value.Wireless).Select(kv => new MongoID(kv.Key)).ToList();
        var usb = new List<MongoID> { new(Multimeter.Id) };

        for (var k = 0; k < behaviour.WirelessCount; k++)
        {
            var bay = k;
            var slot = ChargingStation.WirelessFirst + bay;
            var cell = UnityEngine.Object.Instantiate(panel._fuelTankTemplate, panel._fuelTankListContainer);
            cell.Show(behaviour.WirelessItems[bay], behaviour,
                // Called with the item that is leaving the bay: take it out first (the server returns device and cell).
                leaving =>
                {
                    if (leaving == null) return true;
                    if (!Singleton<HideoutRepresentation>.Instance.TakeItemsFromAreaSlot(ChargingStation.AreaType, slot, leaving.TemplateId))
                    {
                        cell.SetItem(leaving);
                        return false;
                    }
                    behaviour.WirelessItems[bay] = null;
                    return true;
                },
                selected =>
                {
                    if (selected != null) Singleton<HideoutRepresentation>.Instance.PutItemInAreaSlot(ChargingStation.AreaType, slot, selected);
                    behaviour.WirelessItems[bay] = selected;
                });
            cell.SelectingItems = bay == 0 ? devices : usb; // Show() set the battery filter: replace it
            AddBayLabel(cell, bay == 0 ? "WIRELESS" : "USB");
            panel.AddDisposable(() =>
            {
                cell.Close();
                UnityEngine.Object.Destroy(cell.gameObject);
            });
            await Task.Yield();
        }
    }

    /// <summary>
    /// A small permanent label above a special bay ("WIRELESS" / "USB"), so you can tell the two apart at a glance
    /// without opening the dropdown. Cloned from the cell's own charge-text (guaranteed visible font/style) rather
    /// than reusing that same text field, which would have to share space with the charge percentage once filled.
    /// </summary>
    private static void AddBayLabel(FuelSelectionCell cell, string text)
    {
        if (cell._details == null) return;
        var label = UnityEngine.Object.Instantiate(cell._details, cell.transform);
        label.name = "BR_BayLabel";
        label.text = text;
        label.fontSize = Mathf.Max(8f, cell._details.fontSize * 0.8f);
        label.alignment = TextAlignmentOptions.Center;
        var rt = label.rectTransform;
        rt.anchorMin = new Vector2(0f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.pivot = new Vector2(0.5f, 0f);
        rt.anchoredPosition = new Vector2(0f, 2f);
        rt.sizeDelta = new Vector2(0f, 14f);
    }
}
