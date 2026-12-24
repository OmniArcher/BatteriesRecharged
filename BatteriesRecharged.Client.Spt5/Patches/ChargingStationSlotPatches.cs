using System;
using System.Threading.Tasks;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using TMPro;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// The station's host (see ChargingStationBehaviour) loads its batteries from the profile. The two wireless bays are
/// also in the profile's slot list, but the host has no room for them: show it the battery bays only, and read the
/// wireless bays ourselves.
/// </summary>
public class ChargingStationInitPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(AirFilteringUnitBehaviour), nameof(AirFilteringUnitBehaviour.Init),
            new[] { typeof(AreaData), typeof(AreaInfo), typeof(InventoryController), typeof(IEftSession) });

    [PatchPrefix]
    public static void Prefix(AirFilteringUnitBehaviour __instance, AreaData area, AreaInfo profileInfo,
        ref Il2CppReferenceArray<HideoutSlot> __state)
    {
        if (area?.Template?.Type != ChargingStation.AreaType || profileInfo == null) return;
        var saved = profileInfo.Slots ?? new Il2CppReferenceArray<HideoutSlot>(0);
        ChargingStationBehaviour.Load(__instance, saved);
        __instance.ResourceConsumer.Consumption = 0f; // a charger uses nothing up

        __state = saved;
        var bays = new Il2CppReferenceArray<HideoutSlot>(Math.Min(saved.Length, ChargingStation.WirelessFirst));
        for (var i = 0; i < bays.Length; i++) bays[i] = saved[i];
        profileInfo.Slots = bays;
    }

    [PatchPostfix]
    public static void Postfix(AreaInfo profileInfo, Il2CppReferenceArray<HideoutSlot> __state)
    {
        if (__state != null) profileInfo.Slots = __state;
    }
}

/// <summary>
/// The hideout keeps a list with one place for each of its own area types (0-27) and looks up "which items does this
/// area use up" in it. Our area number is 100, so that failed with IndexOutOfRangeException and stopped the host's
/// Init halfway. A charger uses nothing up: skip it.
/// </summary>
public class ChargingStationConsumptionPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutRepresentation), nameof(HideoutRepresentation.OnResourceConsumptionChanged));

    [PatchPrefix]
    public static bool Prefix(EAreaType areaType)
    {
        if (areaType != ChargingStation.AreaType) return true;
        FirstRun.Log("Charging Station: consumption list skipped.");
        return false;
    }
}

/// <summary>The hideout updates the station's host every frame: update the live charge display too.</summary>
public class ChargingStationTickPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(AirFilteringUnitBehaviour), nameof(AirFilteringUnitBehaviour.Update));

    [PatchPostfix]
    public static void Postfix(AirFilteringUnitBehaviour __instance, float deltaTime)
    {
        if (ChargingStationBehaviour.IsOurHost(__instance)) ChargingStationBehaviour.Tick(deltaTime);
    }
}

/// <summary>
/// Shows the slot menu (the Generator's "fuel" panel) for the Charging Station.
///
/// That panel only appears for a level that has "fuel supply" data. The game fills that data in itself, only for
/// the Generator and Air filter, while it copies the server's levels into the template. We do the same afterwards.
/// </summary>
public class ChargingStationSupplyDataPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutRepresentation), nameof(HideoutRepresentation.UpdateAreaStages));

    [PatchPostfix]
    public static void Postfix(AreaTemplate areaTemplate)
    {
        if (areaTemplate?.Type != ChargingStation.AreaType) return;
        for (var level = 1; level < ChargingStation.StageCount; level++)
        {
            if (!areaTemplate.Stages.TryGetValue(level, out var stage) || stage == null) continue;
            var data = new Il.List<FuelConsumption>();
            data.Add(new FuelConsumption { AmountPerSecond = 0f });
            stage.FuelSupply.Data = data;
        }
    }
}

/// <summary>
/// The list of items you can pick for a slot normally hides items with 0 charge (an empty fuel can is useless).
/// For the Charging Station, empty batteries are exactly what you want to put in, so show them too.
/// </summary>
public class ChargingStationPickEmptyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.PropertyGetter(typeof(ItemSelectionCell), nameof(ItemSelectionCell.AvailableItems));

    [PatchPostfix]
    public static void Postfix(ItemSelectionCell __instance, ref Il.IEnumerable<Item> __result)
    {
        if (__instance is not FuelSelectionCell cell || !ChargingStationBehaviour.IsOurs(cell._consumer)) return;
        __result = Singleton<HideoutRepresentation>.Instance.GetAvailableItemsByFilter<Item>(cell.SelectingItems);
    }
}

/// <summary>
/// Keeps each bay's "48/100" number current while the battery charges. The game's cell only refreshes when the value
/// changes AND was above 0 (fuel only ever goes down), so a battery charging up from 0 would never refresh.
/// </summary>
public class ChargingStationCellRefreshPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.Update));

    [PatchPostfix]
    public static void Postfix(FuelSelectionCell __instance)
    {
        if (!ChargingStationBehaviour.IsOurs(__instance._consumer)) return;
        var charge = WirelessRows.ChargeShown(__instance);
        if (charge != null && UnityEngine.Mathf.Abs(charge.Value - __instance._resourceCount) >= 0.5f)
            __instance.UpdateDetails();
    }
}

/// <summary>
/// Each slot shows the item's charge ("48/100"), plus a "time left" clock and a "no fuel" warning meant for fuel.
/// Those two don't make sense for a charger, so hide them for our station.
/// </summary>
public class ChargingStationCellDetailsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSelectionCell), nameof(FuelSelectionCell.UpdateDetails));

    [PatchPostfix]
    public static void Postfix(FuelSelectionCell __instance)
    {
        if (!ChargingStationBehaviour.IsOurs(__instance._consumer)) return;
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
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(FuelSupplyPanel), nameof(FuelSupplyPanel.ShowContents));

    /// <summary>The charge a bay row shows: the item's own (a battery or the multimeter), or a wireless device's sealed cell.</summary>
    public static ResourceComponent ChargeShown(FuelSelectionCell cell) =>
        cell.FuelItem ?? ChargingStationBehaviour.ChargeOf(cell.CurrentItem);

    public static void SetShown(FuelSelectionCell cell, float value) => cell._resourceCount = value;

    /// <summary>
    /// ShowContents is async: the rows are added once the original has built the battery bays.
    /// (Not CreateViews: in 5.0 that is compiled into ShowContents, so a patch on it never runs.)
    /// </summary>
    [PatchPostfix]
    public static void Postfix(FuelSupplyPanel __instance, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        var consumer = __instance.Consumer;
        if (__result == null || !ChargingStationBehaviour.IsOurs(consumer) || ChargingStationBehaviour.WirelessCount == 0) return;
        __result = AddRows(__result.AsManaged(), __instance, consumer).ToIl2Cpp();
    }

    private static async Task AddRows(Task original, FuelSupplyPanel panel, IConsumer consumer)
    {
        await original;
        if (panel == null || panel._fuelTankTemplate == null) return;
        FirstRun.Log("Charging Station: wireless and USB bay rows added.");

        // Bay 0 ("Wireless charger") takes every wireless device the server told us about; bay 1 ("USB charger") takes
        // only the multimeter.
        var settings = ServerSettings.Get();
        var devices = new Il.List<MongoID>();
        if (settings != null)
            foreach (var pair in settings.Devices)
                if (pair.Value.Wireless) devices.Add(new MongoID(pair.Key));
        var usb = new Il.List<MongoID>();
        usb.Add(new MongoID(Multimeter.Id));

        for (var k = 0; k < ChargingStationBehaviour.WirelessCount; k++)
        {
            var bay = k;
            var slot = ChargingStation.WirelessFirst + bay;
            var cell = UnityEngine.Object.Instantiate(panel._fuelTankTemplate, panel._fuelTankListContainer);
            cell.Show(ChargingStationBehaviour.WirelessItems[bay], consumer,
                // Called with the item that is leaving the bay: take it out first (the server returns device and cell).
                new Func<Item, bool>(leaving =>
                {
                    if (leaving == null) return true;
                    if (!Singleton<HideoutRepresentation>.Instance.TakeItemsFromAreaSlot(ChargingStation.AreaType, slot, leaving.TemplateId))
                    {
                        cell.SetItem(leaving);
                        return false;
                    }
                    ChargingStationBehaviour.WirelessItems[bay] = null;
                    return true;
                }),
                new Action<Item>(selected =>
                {
                    if (selected != null) Singleton<HideoutRepresentation>.Instance.PutItemInAreaSlot(ChargingStation.AreaType, slot, selected);
                    ChargingStationBehaviour.WirelessItems[bay] = selected;
                }));
            cell.SelectingItems = (bay == 0 ? devices : usb).Cast<Il.IEnumerable<MongoID>>(); // Show() set the battery filter: replace it
            AddBayLabel(cell, bay == 0 ? "WIRELESS" : "USB");
            panel.AddDisposable(new Action(() =>
            {
                cell.Close();
                UnityEngine.Object.Destroy(cell.gameObject);
            }));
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
