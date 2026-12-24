using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums.Hideout;
using SPTarkov.Server.Core.Utils;

namespace BatteriesRecharged.Server;

/// <summary>
/// Charging: rechargeable batteries in the Charging Station's bays gain charge while the hideout generator runs.
///
/// SPT regularly runs HideoutHelper.UpdatePlayerHideout to burn generator fuel and advance crafts.
/// It runs every few seconds while you're online, and once when you log back in (covering the time you were away).
/// Just before it runs, we look at how many seconds passed since its last run and charge the batteries.
/// </summary>
public static class BatteryCharger
{
    public static ModConfig Config = new();
    public static ProfileHelper? Profiles;
    public static TimeUtil? Time;
    public static Action<string> Log = _ => { };

    /// <summary>SPT's hideout helper, known after its first update (which runs at login).</summary>
    internal static HideoutHelper? Hideout;

    /// <summary>
    /// Only with the F12 test speed on: run SPT's hideout update now instead of within 10 seconds. At x1000 those seconds
    /// are a full charge, so without this a battery you put in or take out would have the wrong charge.
    /// </summary>
    public static void Settle(MongoId sessionId, bool always = false)
    {
        if (Hideout is null || !always && TestRechargeSpeed.For(sessionId) <= 1) return;
        try { Hideout.UpdatePlayerHideout(sessionId); }
        catch (Exception e) { Log($"Hideout update failed: {e.Message}"); }
    }

    private static readonly HashSet<string> Rechargeables = BatteryDefinitions.ChargeableIds.Append(ItemIds.SealedCell).ToHashSet(); // with the multimeter and the sealed cells (in wireless bays)

    /// <summary>
    /// Charges the batteries in the Charging Station's bays, by `seconds` worth of charging.
    /// Items in a hideout station's slots aren't in your inventory: the profile stores them inside the station
    /// (Hideout.Areas[...].Slots[...].Items), with the same "upd" values as an inventory item, charge included.
    /// The game client can't see these changes until it reloads the profile; the plugin will simulate them (step 5).
    /// </summary>
    public static void ChargeStation(PmcData pmc, double seconds)
    {
        var station = ChargingStationArea.FindInProfile(pmc);
        if (station?.Slots is null || (station.Level ?? 0) <= 0 || seconds <= 0) return; // not built yet

        var charged = 0;
        foreach (var slot in station.Slots)
        foreach (var battery in slot.Items ?? [])
        {
            if (!Rechargeables.Contains(battery.Template)) continue;
            var current = battery.Upd?.Resource?.Value ?? 100; // no saved charge = full
            if (current >= 100) continue;

            // Each battery type charges at its own speed (config: batteryChargeHours).
            var perSecond = 100.0 / (Config.ChargeHoursFor(battery.Template) * 3600.0);
            battery.Upd ??= new Upd();
            battery.Upd.Resource ??= new UpdResource();
            battery.Upd.Resource.Value = Math.Min(100, Math.Round(current + seconds * perSecond, 2));
            charged++;
        }

        if (charged > 0 && Config.DebugLogging)
            Log($"Charging Station: charged {charged} batteries by {seconds}s worth.");
    }
}

/// <summary>Runs just before SPT's hideout update and charges batteries for the time since the last update.</summary>
public class ChargerHideoutUpdatePatch : AbstractPatch
{
    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutHelper), nameof(HideoutHelper.UpdatePlayerHideout));

    [PatchPrefix]
#if SPT40 // Harmony matches arguments by name, and SPT 4.0 spells this one "sessionID"
    public static void Prefix(MongoId sessionID)
    {
        var sessionId = sessionID;
#else
    public static void Prefix(MongoId sessionId, HideoutHelper __instance)
    {
        BatteryCharger.Hideout = __instance;
#endif
        try
        {
            var pmc = BatteryCharger.Profiles?.GetPmcProfile(sessionId);

            // A profile created (or recreated) after login misses the check at game start, so check here too.
            // Without the station in the profile, SPT would take the build items and then fail.
            if (pmc is not null && ChargingStationArea.EnsureInProfile(pmc) is { } changed)
                BatteryCharger.Log($"Charging Station: {changed} in profile {pmc.Id}.");
            if (pmc is not null && WirelessCells.FillProfile(pmc) is { } cells)
                BatteryCharger.Log($"Wireless devices in profile {pmc.Id}: {cells}.");

            var hideout = pmc?.Hideout;
            if (hideout?.SptUpdateLastRunTimestamp is not { } lastRun || BatteryCharger.Time is null) return;

            // The generator has to be on. (If it ran out of fuel while you were away, SPT turns it off
            // in this same update, so the time before that still counts. Close enough.)
            var generatorOn = hideout.Areas?.FirstOrDefault(a => a.Type == HideoutAreas.Generator)?.Active == true;
            if (!generatorOn) return;

            BatteryCharger.ChargeStation(pmc!, (BatteryCharger.Time.GetTimeStamp() - lastRun) * TestRechargeSpeed.For(sessionId));
        }
        catch (Exception e)
        {
            // Never let our code break SPT's hideout update.
            BatteryCharger.Log($"Charger error: {e.Message}");
        }
    }
}
