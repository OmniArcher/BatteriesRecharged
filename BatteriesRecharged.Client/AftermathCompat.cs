using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BatteriesRecharged.Client.Patches;
using BepInEx.Bootstrap;
using EFT.InventoryLogic;
using HarmonyLib;
using Random = UnityEngine.Random;

namespace BatteriesRecharged.Client;

/// <summary>
/// Aftermath (optional) puts bodies of earlier fights on the map. Their batteries are old: each one on the body (in
/// devices and spares) is either gone, or has little charge left.
/// Aftermath asks the server for a bot, strips its inventory (LootStripper.Apply), and only then spawns it, so we
/// change the inventory right after that step. Only the raid host spawns bodies; Fika sends them on as they are.
/// Found by reflection: no reference to its DLL.
/// </summary>
internal static class AftermathCompat
{
    internal const string Guid = "com.lu7e.aftermath";
    private const float MissingChance = 0.3f, MaxCharge = 0.25f;

    internal static void Apply(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
        try
        {
            var stripper = info.Instance.GetType().Assembly.GetType("Aftermath.LootStripper");
            // The longest overload is the one the body spawner calls.
            var method = stripper?.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.Name == "Apply")
                .OrderByDescending(m => m.GetParameters().Length)
                .FirstOrDefault();
            if (method == null)
            {
                Plugin.Log.LogWarning("Aftermath: its loot method wasn't found, so bodies keep normal battery charge.");
                return;
            }
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(AftermathCompat), nameof(Postfix)));
            Plugin.Log.LogInfo("Aftermath found: its bodies get old batteries.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Aftermath: couldn't patch it: {e.Message}");
        }
    }

    private static void Postfix(Inventory inventory, List<Item> spilled)
    {
        try
        {
            if (inventory?.Equipment == null) return;
            int found = 0, removed = 0;

            foreach (var battery in inventory.Equipment.GetAllItems().Where(BatteryChargeDisplay.IsBattery).ToList())
            {
                found++;
                if (Random.value < MissingChance && battery.Parent != null)
                {
                    battery.Parent.RemoveWithoutRestrictions(battery);
                    removed++;
                }
                else Age(battery);
            }

            // Things Aftermath scattered around the body: lower their charge too.
            if (spilled != null)
                foreach (var battery in spilled.Where(i => i != null).SelectMany(i => i.GetAllItems())
                             .Where(BatteryChargeDisplay.IsBattery).ToList())
                {
                    found++;
                    Age(battery);
                }

            Plugin.Log.LogInfo($"Aftermath body: {found} batteries, {removed} removed.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Aftermath body batteries: {e}");
        }
    }

    private static void Age(Item battery)
    {
        var charge = battery.GetItemComponent<ResourceComponent>();
        if (charge != null) charge.Value = Math.Min(charge.Value, charge.MaxResource * Random.Range(0f, MaxCharge));
    }
}
