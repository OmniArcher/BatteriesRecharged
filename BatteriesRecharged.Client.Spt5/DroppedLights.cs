using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Switched-on lights and lasers on the ground drain like worn ones, also when they are on a dropped weapon or helmet
/// (5.0 only, 4.1 does not do this). When the battery is empty, the light goes out.
///
/// No world scan: DeadLightBeamPatch reports every light model that the game draws (LowBatteryEffects.SeenLights).
/// Once a second we look which of those belong to a loot item. The charge is changed on the item itself, so it stays
/// when somebody picks the item up. Lights on dead bodies are left alone, like the lights of living bots.
/// </summary>
internal static class DroppedLights
{
    private const float ReportSeconds = 15f; // "Debug logging": how often the charge is written to the log

    internal class Dropped
    {
        public Item Device;
        public LootItem Loot;
        public string RootId; // the item on the ground: the device itself, or the weapon it is on
        public TacticalComboVisualController Model;
    }

    private static readonly Dictionary<string, Dropped> Tracked = new Dictionary<string, Dropped>(); // by device ID
    private static readonly HashSet<string> Failed = new HashSet<string>();
    private static float _report;

    /// <summary>For the status overlay.</summary>
    internal static IEnumerable<Item> Devices => Tracked.Values.Select(d => d.Device);

    /// <summary>The raid ended.</summary>
    internal static void Clear()
    {
        if (Tracked.Count > 0) Plugin.Verbose($"Dropped lights: raid ended, {Tracked.Count} forgotten.");
        Tracked.Clear();
        Failed.Clear();
        _report = 0f;
    }

    /// <summary>Called once a second in raid.</summary>
    internal static void Tick(ClientSettings settings, float seconds)
    {
        FindNew(settings);
        if (Tracked.Count == 0) return;

        _report += seconds;
        var report = _report >= ReportSeconds;
        if (report) _report = 0f;

        foreach (var id in Tracked.Keys.ToList())
        {
            var dropped = Tracked[id];
            try
            {
                if (!Drain(dropped, settings, seconds, report)) Tracked.Remove(id);
            }
            catch (Exception e)
            {
                Tracked.Remove(id);
                if (Failed.Add(id)) Plugin.Log.LogError($"Dropped light error: {e}");
            }
        }
    }

    private static void FindNew(ClientSettings settings)
    {
        foreach (var model in LowBatteryEffects.SeenLights)
        {
            if (model == null) continue; // destroyed
            var light = model.LightMod;
            if (light == null || !light.IsActive) continue;
            var device = light.Item;
            if (device == null) continue;
            var id = device.Id.ToString();
            if (Tracked.ContainsKey(id) || Failed.Contains(id)) continue;
            if (!settings.Devices.ContainsKey(device.TemplateId.ToString())) continue;

            // Models are pooled, so a held or worn one can still have an old loot component, and a part can have its own.
            // Only the component that shows the item at the top of the owner is a real one.
            var root = RootId(device);
            if (root == null) continue;
            LootItem loot = null;
            foreach (var candidate in model.GetComponentsInParent<LootItem>(true))
                if (candidate != null && candidate.Item?.Id.ToString() == root) loot = candidate;
            if (loot == null || loot.TryCast<Corpse>() != null) continue;

            Tracked[id] = new Dropped { Device = device, Loot = loot, RootId = root, Model = model };
            FirstRun.Log("dropped light: a switched-on light on the ground is watched.");
            Plugin.Verbose($"Dropped light: {Name(device)} on the ground, switched on, {Percent(device)}.");
        }
    }

    /// <summary>One tick for one light. False: stop watching it.</summary>
    private static bool Drain(Dropped dropped, ClientSettings settings, float seconds, bool report)
    {
        var device = dropped.Device;
        if (dropped.Loot == null || RootId(device) != dropped.RootId)
        {
            FirstRun.Log("dropped light: picked up, it keeps its charge.");
            Plugin.Verbose($"Dropped light: {Name(device)} is no longer on the ground, {Percent(device)}.");
            return false;
        }
        var light = device.GetItemComponent<LightComponent>();
        if (light == null || !light.IsActive) return false; // switched off (FindNew finds it again when it is on)
        if (DeviceCondition.IsBroken(device)) return true;  // draws nothing, like a worn one
        if (!settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) return false;

        var charge = Power.BatteryCharge(device);
        if (charge != null && charge.Value > 0f)
        {
            Power.DrainAll(device, seconds * 100f / (Mathf.Max(0.01f, info.Hours) * 3600f) * settings.Drain);
            FirstRun.Log("dropped light: drained on the ground.");
        }
        if (charge != null && charge.Value > 0.001f)
        {
            if (report) Plugin.Verbose($"Dropped light: {Name(device)} at {Percent(device)}.");
            return true;
        }

        // Empty: switch it off, as with a worn light, and redraw its model (which may already show another item).
        light.SetLightState(new LightsState { Id = device.Id.ToString(), IsActive = false, LightMode = light.SelectedMode });
        if (dropped.Model != null && dropped.Model.LightMod?.Item?.Id.ToString() == device.Id.ToString())
            dropped.Model.UpdateBeams(false);
        FirstRun.Log("dropped light: battery empty, switched off on the ground.");
        Plugin.Verbose($"Dropped light: {Name(device)} has no power, switched it off.");
        return false;
    }

    /// <summary>
    /// The top item of the owner: on the ground the dropped item itself, in an inventory the equipment. (Not GetRootItem:
    /// that stops at a container, so a light in a backpack would still count as on the ground.)
    /// </summary>
    private static string RootId(Item device)
    {
        try { return device.CurrentAddress?.GetOwner()?.RootItem?.Id.ToString(); }
        catch (Exception) { return null; } // the game throws for an item that was removed from the world
    }

    private static string Name(Item device) => device.ShortName.Localized();
    private static string Percent(Item device) => $"{BatteriesRechargedApi.GetBatteryPercent(device):0.#}%";
}
