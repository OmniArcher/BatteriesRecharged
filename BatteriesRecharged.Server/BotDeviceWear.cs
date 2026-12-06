using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace BatteriesRecharged.Server;

/// <summary>
/// Wears the powered devices (lights, lasers, scopes...) of a finished bot, by tier. The client turns a low condition
/// into flicker and static (Component Wear's "Optics" and "TacticalDevices" give the devices a durability).
///
/// Runs in BotFinishedPatch, after SPT and every loadout mod built the inventory, so these values replace Component
/// Wear's own bot wear on the same devices (it works on the part's weapon, at the end of GenerateInventory).
/// A device that is not worn gets full durability. Devices whose template has no durability are left alone.
/// </summary>
internal static class BotDeviceWear
{
    internal static ModConfig Config = new();
    internal static Dictionary<MongoId, TemplateItem>? Templates; // set by DeviceSlotPass
    internal static Action<string>? Log; // only with debugLogging

    internal static Action<string>? Info; // always: one summary line when the first bot is generated

    private static int _noDurabilityLogged, _reported;

    internal static void Apply(string? role, List<Item> items)
    {
        if (!Config.BotDeviceWearEnabled || Templates is null) return;
        if (Interlocked.Exchange(ref _reported, 1) == 0)
        {
            // Component Wear loads after our slot pass, so only now do the templates show its durabilities.
            var durable = BotDeviceFillPatch.Devices.Keys.Count(id =>
                Templates.TryGetValue(new MongoId(id), out var t) && (t.Properties?.MaxDurability ?? 0) > 0);
            Info?.Invoke($"Bot device wear: {durable} of {BotDeviceFillPatch.Devices.Count} powered devices have a durability" +
                         (BrutalRealistic.Enabled ? $"; Brutal Realistic forced {ComponentWearBrutalPatch.Forced} Component Wear category checks." : "."));
            if (BrutalRealistic.Enabled && ComponentWearBrutalPatch.Target != null && ComponentWearBrutalPatch.Forced == 0)
                Info?.Invoke("WARNING: Brutal Realistic could not force Component Wear on (it loaded first, or both categories are already on).");
        }
        var tier = BotBatteryChargePatch.TierFor(role);
        var min = Math.Clamp(tier.WearMin, 1, 100);
        var max = Math.Clamp(Math.Max(min, tier.WearMax), 1, 100);

        int total = 0, worn = 0;
        foreach (var device in items)
        {
            if (!BotDeviceFillPatch.Devices.ContainsKey(device.Template.ToString())) continue;
            if (!Templates.TryGetValue(device.Template, out var template)) continue;
            var maxDurability = template.Properties?.MaxDurability ?? 0;
            if (maxDurability <= 0) continue;

            total++;
            var condition = 100.0;
            if (Random.Shared.NextDouble() * 100 < tier.WearChance)
            {
                condition = min + Random.Shared.NextDouble() * (max - min);
                worn++;
            }
            device.Upd ??= new Upd();
            device.Upd.Repairable = new UpdRepairable
            {
                MaxDurability = maxDurability,
                Durability = Math.Round(maxDurability * condition / 100, 1),
            };
        }

        if (total > 0) Log?.Invoke($"Bot device wear: {role}, worn {worn} of {total}.");
        else if (Interlocked.Increment(ref _noDurabilityLogged) == 1)
            Log?.Invoke("Bot device wear: a bot has powered devices without a durability (Component Wear's Optics / TacticalDevices are off), so they are not worn.");
    }
}
