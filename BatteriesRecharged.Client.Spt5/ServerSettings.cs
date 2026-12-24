using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT.InventoryLogic;
using System.Text.Json;
using System.Text.Json.Serialization;
using UnityEngine;
using SPTushonka.Common.Http;

namespace BatteriesRecharged.Client;

/// <summary>JSON for our own classes. The game's Newtonsoft is an IL2CPP wrapper and cannot fill C# classes.</summary>
internal static class Json
{
    public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
    {
        IncludeFields = true, PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };
}

/// <summary>The settings the server mod sends us (see the server's ClientConfigRouter).</summary>
public class ClientSettings
{
    [JsonPropertyName("drainMultiplier")] public float DrainMultiplier = 1f;
    [JsonPropertyName("devices")] public Dictionary<string, DeviceInfo> Devices = new Dictionary<string, DeviceInfo>();
    [JsonPropertyName("chargeHours")] public Dictionary<string, float> ChargeHours = new Dictionary<string, float>();
    [JsonPropertyName("deadHeadsetMuffle")] public string DeadHeadsetMuffle = "Low";
    [JsonPropertyName("headsetPowerSwitch")] public bool HeadsetPowerSwitch = true;
    [JsonPropertyName("allowClientTestSettings")] public bool AllowClientTestSettings = false;
    [JsonPropertyName("multimeterUsePercent")] public float MultimeterUsePercent = 2f;
    [JsonPropertyName("multimeterIntellectXp")] public float MultimeterIntellectXp = 2f;

    /// <summary>
    /// The drain speed for YOUR gear: the server's multiplier times the F12 test multiplier (if the server allows it).
    /// Other players' devices (simulated on your screen) use the server's DrainMultiplier alone.
    /// </summary>
    [JsonIgnore] public float Drain => DrainMultiplier * (AllowClientTestSettings ? Plugin.TestDrainMultiplier.Value : 1f);

    /// <summary>How much faster the Charging Station charges: the F12 test setting (if the server allows it).</summary>
    [JsonIgnore] public float Recharge => AllowClientTestSettings ? Plugin.RechargeSpeed.Value : 1f;
}

public class DeviceInfo
{
    [JsonPropertyName("category")] public string Category = "";
    [JsonPropertyName("hours")] public float Hours = 5f;
    [JsonPropertyName("cells")] public int Cells = 1;
    [JsonPropertyName("wireless")] public bool Wireless;
    [JsonPropertyName("etched")] public bool Etched;
}

/// <summary>
/// Asks the server for its settings once, in the background, and keeps the answer.
/// Until the answer arrives, Get() returns null and callers simply wait (try again next time).
/// </summary>
public static class ServerSettings
{
    private static ClientSettings _settings;
    private static bool _loading;
    private static DateTime _nextTry = DateTime.MinValue;

    /// <summary>
    /// True when the server answered "not found" for our route: the server part of the mod is not installed.
    /// Then we stop asking, and Plugin.Update() switches the client part off.
    /// </summary>
    public static volatile bool ServerMissing;

    /// <summary>
    /// Checks a failed request. "Http response status code: NotFound" means the server has no route for us,
    /// so the server mod is missing (other errors, such as a restarting server, are worth a retry).
    /// Returns true when the server mod is missing.
    /// </summary>
    public static bool CheckServerMissing(Exception e)
    {
        for (var x = e; x != null; x = x.InnerException)
        {
            if (x.Message != null && x.Message.Contains("NotFound"))
            {
                ServerMissing = true;
                return true;
            }
        }
        return false;
    }

    /// <summary>The settings if they are here already. Unlike Get(), this never asks the server.</summary>
    public static ClientSettings Loaded => _settings;

    public static ClientSettings Get()
    {
        if (ServerMissing) return null;
        if (_settings != null || _loading || DateTime.UtcNow < _nextTry) return _settings;
        _loading = true;
        Task.Run(async () =>
        {
            try
            {
                var json = await RequestHandler.PostJsonAsync("/batteriesrecharged/clientconfig", "{}");
                _settings = JsonSerializer.Deserialize<ClientSettings>(json, Json.Options);
                Plugin.Log.LogInfo($"Got settings from the server: {_settings.Devices.Count} powered devices, drain x{_settings.DrainMultiplier}.");
            }
            catch (Exception e)
            {
                if (CheckServerMissing(e)) return; // Plugin.Update() logs it and switches the client part off
                Plugin.Log.LogError($"Couldn't get settings from the server (will retry in 30 s): {e.Message}");
                _nextTry = DateTime.UtcNow.AddSeconds(30);
            }
            finally
            {
                _loading = false;
            }
        });
        return null;
    }
}

/// <summary>Battery helpers shared by the drain loop and the patches.</summary>
public static class Power
{
    /// <summary>The name of the battery slot the server mod adds to every powered device.</summary>
    public const string SlotName = "mod_battery";

    /// <summary>Is this one of our battery slots ("mod_battery", or "mod_battery_2" and up for devices with several cells)?</summary>
    public static bool IsCellSlot(string slotId) =>
        slotId != null && (slotId == SlotName || slotId.StartsWith(SlotName + "_", StringComparison.Ordinal));

    /// <summary>The device's battery slot (the first one), or null if it isn't a powered device.</summary>
    public static Slot BatterySlot(Item device) =>
        (device as CompoundItem)?.Slots?.FirstOrDefault(s => s.ID == SlotName);

    /// <summary>Every battery slot of the device, in order (one for most devices, up to four for some).</summary>
    public static List<Slot> CellSlots(Item device)
    {
        var result = new List<Slot>(1);
        var slots = (device as CompoundItem)?.Slots;
        if (slots == null) return result;
        foreach (var slot in slots)
            if (IsCellSlot(slot.ID)) result.Add(slot);
        return result;
    }

    /// <summary>Is this a wireless device (sealed built-in cell, charged in a wireless bay)?</summary>
    public static bool IsWireless(Item device)
    {
        var settings = ServerSettings.Get();
        return device != null && settings != null && settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info) && info.Wireless;
    }

    /// <summary>How many battery slots the device has (0 = not a powered device).</summary>
    public static int CellCount(Item device) => CellSlots(device).Count;

    /// <summary>Is this a sight whose reticle stays visible, but unlit, with no power (etched or daylight reticle)?</summary>
    public static bool IsEtched(Item device)
    {
        var settings = ServerSettings.Get();
        return device != null && settings != null && settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info) && info.Etched;
    }

    /// <summary>The device's category (e.g. "NightVision"). Null if it isn't a powered device, or the server hasn't answered yet.</summary>
    public static string Category(Item device)
    {
        var settings = ServerSettings.Get();
        return device != null && settings != null && settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info) ? info.Category : null;
    }

    /// <summary>Is this a red dot or holo sight? (The glass works without power; only the dot needs it.)</summary>
    public static bool IsRedDot(Item device)
    {
        var category = Category(device);
        return category == "Collimator" || category == "CompactCollimator";
    }

    /// <summary>
    /// The charge of the battery in the device (null = no battery). With several cells: the weakest cell, and null
    /// while any slot is empty, because the device needs every cell.
    /// </summary>
    public static ResourceComponent BatteryCharge(Item device)
    {
        var slots = CellSlots(device);
        ResourceComponent weakest = null;
        foreach (var slot in slots)
        {
            var charge = slot.ContainedItem?.GetItemComponent<ResourceComponent>();
            if (charge == null) return null;
            if (weakest == null || charge.Value < weakest.Value) weakest = charge;
        }
        return weakest;
    }

    /// <summary>The slot to refill first: an empty one, otherwise the cell with the least charge.</summary>
    public static Slot WeakestSlot(Item device)
    {
        Slot weakest = null;
        var weakestValue = float.MaxValue;
        foreach (var slot in CellSlots(device))
        {
            if (slot.ContainedItem == null) return slot;
            var charge = slot.ContainedItem.GetItemComponent<ResourceComponent>();
            var value = charge?.Value ?? 0f;
            if (weakest == null || value < weakestValue) { weakest = slot; weakestValue = value; }
        }
        return weakest;
    }

    /// <summary>Takes charge off every cell of the device (they drain together), never below "floor".</summary>
    public static void DrainAll(Item device, float amount, float floor = 0f)
    {
        foreach (var slot in CellSlots(device))
        {
            var charge = slot.ContainedItem?.GetItemComponent<ResourceComponent>();
            if (charge != null) charge.Value = Mathf.Max(floor, charge.Value - amount);
        }
    }

    /// <summary>Why an unpowered device doesn't switch on.</summary>
    public static string NoPowerText(Item device) => DeviceCondition.IsBroken(device) ? "broken" : "no power";

    /// <summary>
    /// Can this device run? True for items without a battery slot (not ours to manage),
    /// otherwise only if a battery is inserted and has charge left.
    /// </summary>
    public static bool IsPowered(Item device)
    {
        if (device == null) return true;
        var slot = BatterySlot(device);
        if (slot == null) return true;
        if (DeviceCondition.IsBroken(device)) return false;
        var charge = BatteryCharge(device);
        return charge != null && charge.Value > 0.001f;
    }
}
