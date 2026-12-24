using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Utils.Cloners;

namespace BatteriesRecharged.Server;

/// <summary>
/// The F12 test setting "Recharge speed", per profile. The server does the real charging, also for the time you were
/// away, so it must know the speed. It is kept in a small file, so that it still applies after a server restart.
/// </summary>
public static class TestRechargeSpeed
{
    public const double Max = 1000;
    private static readonly object Gate = new();
    private static Dictionary<string, double>? _speeds;
    private static string FilePath => System.IO.Path.Combine(BatteriesRechargedMod.ModFolder, "test-recharge-speed.json");

    /// <summary>The multiplier for this profile. Always 1 while allowClientTestSettings is off.</summary>
    public static double For(MongoId sessionId)
    {
        if (!ClientConfigRouter.Config.AllowClientTestSettings) return 1;
        lock (Gate) return Load().GetValueOrDefault(sessionId.ToString(), 1);
    }

    /// <summary>Returns false when nothing changed.</summary>
    public static bool Set(MongoId sessionId, double value)
    {
        value = double.IsFinite(value) ? Math.Clamp(value, 1, Max) : 1;
        lock (Gate)
        {
            var speeds = Load();
            if (Math.Abs(speeds.GetValueOrDefault(sessionId.ToString(), 1) - value) < 0.001) return false;
            if (value > 1) speeds[sessionId.ToString()] = value;
            else speeds.Remove(sessionId.ToString());
            File.WriteAllText(FilePath, JsonSerializer.Serialize(speeds));
            return true;
        }
    }

    private static Dictionary<string, double> Load()
    {
        if (_speeds is not null) return _speeds;
        try
        {
            if (File.Exists(FilePath)) _speeds = JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(FilePath));
        }
        catch (Exception e)
        {
            BatteryCharger.Log($"Could not read {FilePath}: {e.Message}");
        }
        return _speeds ??= [];
    }
}

/// <summary>The F12 test kit: everything the in-game tests need, in three mails, found in raid.</summary>
public static class TestKit
{
    /// <summary>(item, charge) pairs.</summary>
    private static readonly (string Template, double Charge)[] Batteries =
    [
        (ItemIds.Multimeter, 100), (ItemIds.Multimeter, 20),
        (ItemIds.AABattery, 100), (ItemIds.AABattery, 100), (ItemIds.AABattery, 100), (ItemIds.AABattery, 100),
        (ItemIds.AABattery, 75), (ItemIds.AABattery, 50), (ItemIds.AABattery, 25), (ItemIds.AABattery, 10), (ItemIds.AABattery, 0),
        (ItemIds.CR123A, 100), (ItemIds.CR123A, 100), (ItemIds.CR123A, 100), (ItemIds.CR123A, 100), (ItemIds.CR123A, 10), (ItemIds.CR123A, 0),
        (ItemIds.CR2032, 100), (ItemIds.CR2032, 100), (ItemIds.CR2032, 10),
        (ItemIds.CR1632, 100), (ItemIds.CR1632, 100), (ItemIds.CR1225, 100), (ItemIds.CR1225, 100),
        (ItemIds.Lithium13N, 100), (ItemIds.Lithium13N, 100),
        (ItemIds.AAA, 100), (ItemIds.AAA, 100), (ItemIds.AAA, 100), (ItemIds.AAA, 10),
        (ItemIds.DBattery, 100), (ItemIds.DBattery, 10),
        (ItemIds.NiMH_AA, 100), (ItemIds.NiMH_AA, 50), (ItemIds.NiMH_AA, 10), (ItemIds.NiMH_AA, 0),
        (ItemIds.NiMH_AAA, 50), (ItemIds.NiMH_AAA, 10),
        (ItemIds.RCR123A, 50), (ItemIds.RCR123A, 10),
        (ItemIds.Li18650, 50), (ItemIds.Li18650, 10),
    ];

    /// <summary>The test devices, with the mounts and guns that hold them.</summary>
    private static readonly string[] Devices =
    [
        "5a16bb52fcdbcb001a3b00dc", // Skull Lock head mount
        "5a16b8a9fcdbcb00165aa6ca", // TATM mount (on the Skull Lock)
        "5c0695860db834001b735461", // PNV-10T adapter (on the TATM)
        "5c0696830db834001d23f5da", // PNV-10T night vision
        "5c11046cd174af02a012e42b", // PVS-7 adapter (on the TATM)
        "5c110624d174af029e69734c", // T-7 thermal goggles
        "5b432d215acfc4771e1c6624", // LShZ helmet
        "5c0558060db834001b735271", // GPNVG-18 night vision (on the LShZ)
        ItemIds.PeltorTep300,       // wireless headset
        "5447a9cd4bdc2dbd208b4567", // M4A1, for the RS-32
        ItemIds.FlirRs32,           // thermal scope, wireless
        "5447a9cd4bdc2dbd208b4567", // M4A1, for the EXPS3
        "558022b54bdc2dac148b458d", // EXPS3
        "55d459824bdc2d892f8b4573", // KAC RIS handguard: rails for the light and the laser
        "57d17e212459775a1179a0f5", // 25 mm ring
        "59d790f486f77403cb06aec6", // XHP35 flashlight (in the ring)
        "5c06595c0db834001a66af6c", // LA-5B laser
        "623063e994fc3f7b302a9696", // G36
        "622b4d7df9cfc87d675d2ded", // HKV 3x carry handle scope (on the G36)
        "622efbcb99f4ea1a4d6c9a15", // Hensoldt RV (on the HKV)
    ];

    private const string MetalFuelTank = "5d1b36a186f7742523398433"; // the station only charges while the generator runs

    /// <summary>The three mails: a text and its items.</summary>
    public static IEnumerable<(string Text, List<Item> Items)> Mails(PresetHelper presets, ICloner cloner)
    {
        var batteries = Batteries.Select(b => Single(b.Template, b.Charge)).ToList();
        foreach (var pack in BatteryDefinitions.Packs)
        {
            var root = Single(pack.Id);
            batteries.Add(root);
            batteries.AddRange(LootAndTraders.PackContents(pack, root.Id, randomIds: true));
        }
        yield return ("BatteriesRecharged test kit 1 of 3: multimeters, every battery type and every pack.", FoundInRaid(batteries));

        var devices = Devices.SelectMany(d => Device(d, presets, cloner)).ToList();
        yield return ("BatteriesRecharged test kit 2 of 3: test devices, with the mounts and guns that hold them.", FoundInRaid(devices));

        var materials = ChargingStationArea.BuildMaterials.SelectMany(m => Enumerable.Range(0, m.Count).Select(_ => Single(m.Item))).ToList();
        materials.Add(Single(MetalFuelTank, 100));
        yield return ("BatteriesRecharged test kit 3 of 3: materials for Charging Station levels 1 to 3, and fuel for the generator.", FoundInRaid(materials));
    }

    private static Item Single(string template, double? charge = null) => new()
    {
        Id = new MongoId(),
        Template = template,
        Upd = new Upd
        {
            StackObjectsCount = 1,
            Resource = charge is { } value ? new UpdResource { Value = value, UnitsConsumed = 0 } : null,
        },
    };

    /// <summary>A device with its parts (the game's default build, for guns and helmets), and with its sealed cell if it is wireless.</summary>
    private static List<Item> Device(string template, PresetHelper presets, ICloner cloner)
    {
        var preset = presets.GetDefaultPreset(template)?.Items;
        var items = preset is { Count: > 0 } ? cloner.Clone(preset)!.ReplaceIDs().ToList() : [Single(template)];
        if (WirelessCells.Devices.Contains(template)) items.Add(WirelessCells.NewCell(items[0].Id.ToString(), 100));
        return items;
    }

    private static List<Item> FoundInRaid(List<Item> items)
    {
        foreach (var item in items)
        {
            item.Upd ??= new Upd();
            item.Upd.SpawnedInSession = true;
        }
        return items;
    }
}

/// <summary>Developer check at server start (BATTERIES_SELFTEST=1): builds the test kit without mailing it, and checks each item.</summary>
[Injectable(TypePriority = int.MaxValue)]
public class TestKitSelfTest(ISptLogger<TestKitSelfTest> logger, PresetHelper presets, ICloner cloner, TemplateTable templates) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        if (Environment.GetEnvironmentVariable("BATTERIES_SELFTEST") != "1") return Task.CompletedTask;
        foreach (var (text, items) in TestKit.Mails(presets, cloner))
        {
            var ids = items.Select(i => i.Id.ToString()).ToHashSet();
            var unknown = items.Where(i => !templates.Items.ContainsKey(i.Template)).Select(i => i.Template.ToString()).ToList();
            var roots = items.Count(i => i.ParentId is null || !ids.Contains(i.ParentId));
            var lost = items.Count(i => i.ParentId is not null && !ids.Contains(i.ParentId) && i.SlotId is not null and not "hideout");
            logger.Info($"[BatteriesRecharged] SELFTEST {text} roots={roots} items={items.Count} uniqueIds={ids.Count} " +
                        $"foundInRaid={items.Count(i => i.Upd?.SpawnedInSession == true)} lostParts={lost} unknown=[{string.Join(",", unknown)}]");
        }
        return Task.CompletedTask;
    }
}