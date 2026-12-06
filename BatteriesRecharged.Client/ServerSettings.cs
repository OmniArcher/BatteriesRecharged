using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using SPT.Common.Http;

namespace BatteriesRecharged.Client;

/// <summary>The settings the server mod sends us (see the server's ClientConfigRouter).</summary>
public class ClientSettings
{
    [JsonProperty("drainMultiplier")] public float DrainMultiplier = 1f;
    [JsonProperty("devices")] public Dictionary<string, DeviceInfo> Devices = new Dictionary<string, DeviceInfo>();
    [JsonProperty("chargeHours")] public Dictionary<string, float> ChargeHours = new Dictionary<string, float>();
    [JsonProperty("deadHeadsetMuffle")] public string DeadHeadsetMuffle = "Low";
    [JsonProperty("headsetPowerSwitch")] public bool HeadsetPowerSwitch = true;
    [JsonProperty("allowClientTestSettings")] public bool AllowClientTestSettings = true;
    [JsonProperty("multimeterUsePercent")] public float MultimeterUsePercent = 2f;
    [JsonProperty("multimeterIntellectXp")] public float MultimeterIntellectXp = 2f;

    /// <summary>
    /// The drain speed for YOUR gear: the server's multiplier times the F12 test multiplier (if the server allows it).
    /// Other players' devices (simulated on your screen) use the server's DrainMultiplier alone.
    /// </summary>
    [JsonIgnore] public float Drain => DrainMultiplier * (AllowClientTestSettings ? Plugin.TestDrainMultiplier.Value : 1f);
}

public class DeviceInfo
{
    [JsonProperty("category")] public string Category = "";
    [JsonProperty("hours")] public float Hours = 5f;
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
                _settings = JsonConvert.DeserializeObject<ClientSettings>(json);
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

    /// <summary>The device's battery slot, or null if it isn't a powered device.</summary>
    public static Slot BatterySlot(Item device) =>
        (device as CompoundItem)?.Slots?.FirstOrDefault(s => s.ID == SlotName);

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

    /// <summary>The charge of the battery in the device (null = no battery).</summary>
    public static ResourceComponent BatteryCharge(Item device) =>
        BatterySlot(device)?.ContainedItem?.GetItemComponent<ResourceComponent>();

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
        var charge = slot.ContainedItem?.GetItemComponent<ResourceComponent>();
        return charge != null && charge.Value > 0.001f;
    }
}
