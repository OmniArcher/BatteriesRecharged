using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Enums.Hideout;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Services.Profile;

namespace BatteriesRecharged.Server;

/// <summary>
/// The server side of the Charging Station, a new hideout area.
///
///  - The area itself (its levels, and what each level costs) goes into SPT's hideout database.
///    The game asks the server for this list, so the client learns about our station from here.
///  - Its name and level descriptions go into the game's text ("locale") database.
///  - Every profile needs an entry for it (its current level), so we add one when the game starts.
///
/// The client plugin uses the same area type number (100).
/// </summary>
public static class ChargingStationArea
{
    public const int AreaTypeNumber = 100;
    public static readonly HideoutAreas AreaType = (HideoutAreas)AreaTypeNumber;
    public static readonly MongoId AreaId = LootAndTraders.StableId("BatteriesRecharged charging station area");

    /// <summary>One level: what it costs, how long it takes to build, and the battery bays it ADDS.</summary>
    private record Level(int Number, double BuildHours, int NewSlots,
        (HideoutAreas Area, int Level)[] Stations, (string Item, int Count, bool FoundInRaid)[] Items);

    /// <summary>The prerequisites. No level costs money. Items are (item ID, how many, must be found in raid).</summary>
    private static readonly Level[] Levels =
    [
        new(1, BuildHours: 1, NewSlots: 2,
            [(HideoutAreas.Generator, 2)],
            [
                ("59e36c6f86f774176c10a2a7", 4, true), // Power cord
                ("5909e99886f7740c983b9984", 4, false), // USB Adapter
                ("5af0561e86f7745f5f3ad6ac", 2, true), // Portable Powerbank
                ("590a3b0486f7743954552bdb", 4, false), // Printed circuit board
            ]),
        new(2, BuildHours: 6, NewSlots: 2,
            [(HideoutAreas.Generator, 2), (HideoutAreas.Workbench, 2)],
            [
                ("5af0561e86f7745f5f3ad6ac", 3, false), // Portable Powerbank
                ("590a3b0486f7743954552bdb", 4, false), // Printed circuit board
                ("57347c2e24597744902c94a1", 2, true), // Power supply unit
                ("5e2aedd986f7746d404f3aa4", 2, true), // GreenBat lithium battery
            ]),
        new(3, BuildHours: 18, NewSlots: 2,
            [(HideoutAreas.Generator, 3), (HideoutAreas.Workbench, 3)],
            [
                ("5e2aedd986f7746d404f3aa4", 2, false), // GreenBat lithium battery
                ("5e2aee0a86f774755a234b62", 2, true), // Cyclon rechargeable battery
                ("5d0376a486f7747d8050965c", 2, false), // Military circuit board
                ("5d0378d486f77420421a5ff4", 1, true), // Military power filter
            ]),
    ];

    /// <summary>Every item that levels 1 to 3 cost together (for the test kit).</summary>
    public static IEnumerable<(string Item, int Count)> BuildMaterials => Levels.SelectMany(l => l.Items).Select(i => (i.Item, i.Count));

    /// <summary>Bays at max level. Profiles get this many slots up front; each level's bonus unlocks some of them.</summary>
    public static int MaxSlots => Levels.Sum(l => l.NewSlots);

    /// <summary>Only rechargeable batteries fit in the plain bays. The multimeter and wireless devices get their own bays (WirelessBays).</summary>
    private static List<string> SlotFilter =>
        BatteryDefinitions.RechargeableBatteryIds.ToList();

    public static void AddToDatabase(HideoutTable hideout, LocaleTable locales, Action<string> log)
    {
        if (hideout.Areas.Any(a => a.Type == AreaType))
        {
            log($"Hideout area {AreaTypeNumber} already exists, not adding the Charging Station.");
            return;
        }

        var stages = new Dictionary<string, Stage>
        {
            // Level 0 = not built yet. It has no requirements of its own.
            ["0"] = NewStage([]),
        };
        foreach (var level in Levels)
        {
            var requirements = new List<StageRequirement>();
            foreach (var (area, areaLevel) in level.Stations)
                requirements.Add(new StageRequirement { Type = "Area", AreaType = (int)area, RequiredLevel = areaLevel });
            foreach (var (item, count, foundInRaid) in level.Items)
                requirements.Add(new StageRequirement
                {
                    Type = "Item", TemplateId = new MongoId(item), Count = count,
                    IsFunctional = false, IsEncoded = false, IsSpawnedInSession = foundInRaid,
                });

            var stage = NewStage(requirements, (int)(level.BuildHours * 3600));
            // The "additional slots" bonus: the same kind the Generator uses for its fuel slots.
            // The game adds up the bonuses of every level you've built to get the number of bays.
            stage.Bonuses!.Add(new Bonus
            {
                Id = LootAndTraders.StableId($"BatteriesRecharged charging station slots {level.Number}"),
                Type = BonusType.AdditionalSlots,
                Value = level.NewSlots,
                Filter = SlotFilter,
                IsPassive = true,     // works even when the generator is off (charging itself still needs power)
                IsProduction = false,
                IsVisible = true,
                Icon = "/files/Hideout/icon_hideout_fuelslots.png",
            });
            stages[level.Number.ToString()] = stage;
        }

        hideout.Areas.Add(new HideoutArea
        {
            Id = AreaId,
            Type = AreaType,
            IsEnabled = true,
            NeedsFuel = true,
            IsTakeFromSlotLocked = false,
            CraftGivesExperience = false,
            DisplayLevel = true,
            EnableAreaRequirements = false,
            Requirements = [],
            Stages = stages,
        });

        // The game looks up a station's text by its area number.
        var text = new Dictionary<string, string>
        {
            [$"hideout_area_{AreaTypeNumber}_name"] = "Charging Station",
            // The first-person "Switch to (...)" prompt looks up the area type's enum NAME (e.g. "IntelligenceCenter").
            // Our type has no name in the game's enum, so its "name" is just the number.
            [$"{AreaTypeNumber}"] = "CHARGING STATION",
            [$"hideout_area_{AreaTypeNumber}_stage_0_description"] = "A spot on the wall with a power socket. With a bench and some parts, it could charge batteries.",
            [$"hideout_area_{AreaTypeNumber}_stage_1_description"] = "A basic charging bench. Rechargeable batteries placed here charge while the generator is running.",
            [$"hideout_area_{AreaTypeNumber}_stage_2_description"] = "An improved charging bench with more bays.",
            [$"hideout_area_{AreaTypeNumber}_stage_3_description"] = "A full charging station with smart chargers in every bay.",
        };
        foreach (var locale in locales.Global.Values)
            locale.AddTransformer(data =>
            {
                if (data is null) return data!;
                foreach (var (key, value) in text) data[key] = value;
                return data;
            });

        log($"Added the Charging Station hideout area (type {AreaTypeNumber}, {Levels.Length} levels, " +
            $"bays {string.Join("/", Levels.Select(l => Levels.Where(x => x.Number <= l.Number).Sum(x => x.NewSlots)))}).");
    }

    private static Stage NewStage(List<StageRequirement> requirements, int buildSeconds = 0) => new()
    {
        Requirements = requirements,
        Bonuses = [],
        Slots = 0,
        ConstructionTime = buildSeconds,
        Description = "",
        AutoUpgrade = false,
        DisplayInterface = true,
        Improvements = [],
#if SPT5
        Container = "", // required on 5.0; vanilla stages without a container have ""
#endif
    };

    /// <summary>The top level number (3): every prerequisite is already met, used for new SPT Developer profiles.</summary>
    public static int MaxLevel => Levels[^1].Number;

    /// <summary>
    /// Makes sure a profile's hideout has the Charging Station (added if missing), with all its bays.
    /// Like the game's other slot stations, the profile holds every bay up front (numbered 0..MaxSlots-1);
    /// the level bonuses decide how many the game lets you use.
    /// A newly added area starts at level 0, or at MaxLevel for an SPT Developer profile.
    /// Returns a description of what changed, or null if nothing did.
    /// </summary>
    public static string? EnsureInProfile(PmcData pmc, bool developer = false)
    {
        var areas = pmc.Hideout?.Areas;
        if (areas is null) return null;

        string? changed = null;
        var area = areas.FirstOrDefault(a => a.Type == AreaType);
        if (area is null)
        {
            var level = developer ? MaxLevel : 0;
            area = new BotHideoutArea
            {
                Type = AreaType,
                Level = level,
                Active = true,
                PassiveBonusesEnabled = true,
                CompleteTime = 0,
                Constructing = false,
                Slots = [],
            };
            areas.Add(area);
            changed = level > 0 ? $"added the Charging Station at level {level} (SPT Developer profile)" : "added the Charging Station";
        }

        area.Slots ??= [];
        var added = 0;
        for (var i = 0; i < MaxSlots + WirelessBays.Count; i++) // battery bays, then the wireless bays
        {
            if (area.Slots.Any(s => s.LocationIndex == i)) continue;
            area.Slots.Add(new HideoutSlot { LocationIndex = i });
            added++;
        }
        if (added > 0) changed = (changed is null ? "" : changed + ", ") + $"added {added} bays";
        return changed;
    }

    /// <summary>The bays holding a battery: (bay, battery). Used by charging (step 4) and the take-out patch.</summary>
    public static BotHideoutArea? FindInProfile(PmcData pmc) => pmc.Hideout?.Areas?.FirstOrDefault(a => a.Type == AreaType);
}

/// <summary>
/// Runs during "game start" (when you log in), at the point where SPT fixes up hideout data in your profile,
/// and adds the Charging Station to profiles that don't have it yet.
/// </summary>
public class ChargingStationProfilePatch : AbstractPatch
{
    public static Action<string> Log = _ => { };

    /// <summary>ProfileHelper.IsDeveloperAccount, set by BatteriesRechargedMod.</summary>
    public static Func<MongoId, bool>? IsDeveloper;

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(ProfileFixerService), nameof(ProfileFixerService.AddMissingHideoutBonusesToProfile));

    [PatchPrefix]
    public static void Prefix(PmcData pmcProfile)
    {
        var developer = pmcProfile.SessionId is { } sessionId && (IsDeveloper?.Invoke(sessionId) ?? false);
        Log($"Charging Station: profile {pmcProfile.Id}, sessionId={pmcProfile.SessionId}, developer={developer}, " +
            $"areaAlreadyPresent={ChargingStationArea.FindInProfile(pmcProfile) is not null}.");
        if (ChargingStationArea.EnsureInProfile(pmcProfile, developer) is { } changed)
            Log($"Charging Station: {changed} in profile {pmcProfile.Id}.");
        if (WirelessCells.FillProfile(pmcProfile) is { } cells)
            Log($"Wireless devices in profile {pmcProfile.Id}: {cells}.");
    }
}

/// <summary>
/// Taking a battery OUT of a bay.
///
/// SPT's HideoutController.TakeItemsFromAreaSlots only allows a fixed list of stations (Generator, Water collector,
/// Air filter, Bitcoin farm, Rest space) and throws an error for any other. For our station we run SPT's own
/// "take the item from the slot and put it in the stash" code (RemoveResourceFromArea) and skip the original.
/// </summary>
public class ChargingStationTakeOutPatch : AbstractPatch
{
    public static EventOutputHolder? Output;

    private static readonly MethodInfo RemoveResourceFromArea =
        AccessTools.Method(typeof(HideoutController), "RemoveResourceFromArea");

    protected override MethodBase? GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutController), nameof(HideoutController.TakeItemsFromAreaSlots));

    // Returning false from a prefix means "don't run the original method"; __result is then what the caller gets.
    [PatchPrefix]
    public static bool Prefix(HideoutController __instance, PmcData pmcData, HideoutTakeItemOutRequestData request,
        MongoId sessionID, ref ItemEventRouterResponse __result)
    {
        if (request.AreaType != ChargingStationArea.AreaType || Output is null) return true; // not ours: run SPT's code

        BatteryCharger.Settle(sessionID);
        var output = Output.GetOutput(sessionID);
        var area = ChargingStationArea.FindInProfile(pmcData);
        if (area?.Slots is null || area.Slots.Count == 0)
        {
            __result = output;
            return false;
        }
        if (WirelessBays.TakeOut(pmcData, request, sessionID, ref __result)) return false; // a wireless bay: device and cell together

        __result = (ItemEventRouterResponse)RemoveResourceFromArea.Invoke(__instance, [sessionID, pmcData, request, output, area])!;
        return false;
    }
}
