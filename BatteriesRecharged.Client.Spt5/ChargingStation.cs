using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// The Charging Station: a new hideout area.
///
/// The game keeps two things for every hideout station:
///  1. an AreaTemplate: its icon, its levels ("stages") and the "behaviour" that drives its menu.
///     The server sends the requirements and bonuses for each level, and the game copies them into the template.
///  2. a HideoutArea: the object in the 3D hideout scene, with one 3D model per level.
/// The game only has these for its own 28 stations, so we make both for ours.
/// For now we borrow the Intelligence Center's icon, sounds and 3D object.
/// </summary>
public static class ChargingStation
{
    /// <summary>Our area type number. The game's own go from 0 to 27; the server mod uses the same number.</summary>
    public const int AreaTypeNumber = 100;
    public static readonly EAreaType AreaType = (EAreaType)AreaTypeNumber;

    /// <summary>The station we borrow icon, sounds and 3D object from (for now).</summary>
    public const EAreaType CopyFrom = EAreaType.IntelligenceCenter;

    /// <summary>
    /// The two special bays: slots 6 and 7 of the station in the profile, from level 2. Must match the server
    /// (WirelessBays). Slot 6 ("Wireless charger") takes any wireless device; slot 7 ("USB charger") takes the multimeter.
    /// </summary>
    public const int WirelessFirst = 6;
    public const int WirelessBays = 2;
    public const int UsbSlot = WirelessFirst + 1;
    public const int WirelessMinLevel = 2;

    /// <summary>The sealed cell inside wireless devices (server: ItemIds.SealedCell).</summary>
    public const string SealedCellId = "2dbd04858739f0cd05871905";

    /// <summary>Level 0 (not built yet) plus 3 upgrade levels. Must match the server's stages.</summary>
    public const int StageCount = 4;

    private static AreaTemplate _template;

    /// <summary>Makes our station's template once, and returns the same one afterwards.</summary>
    public static AreaTemplate GetOrCreateTemplate(AreaTemplate source)
    {
        if (_template != null) return _template;

        // AreaTemplate is a Unity "ScriptableObject", so it's created with CreateInstance, not "new".
        var template = ScriptableObject.CreateInstance<AreaTemplate>();
        template.name = "ChargingStationTemplate";
        template.hideFlags = HideFlags.DontUnloadUnusedAsset; // stop Unity from cleaning it up between scenes

        // These get overwritten by the server's data when it arrives, but start with sensible values.
        template.Type = AreaType;
        template.Enabled = true;
        template.NeedsFuel = true;
        template.DisplayLevel = true;

        // Borrowed from the source station for now.
        template.AreaIcon = source.AreaIcon;
        template.CameraTimePosition = source.CameraTimePosition;
        template.stashGridStep = source.stashGridStep;
        foreach (var pair in source.DefaultSounds.ToManagedDictionary()) template.DefaultSounds[pair.Key] = pair.Value;
        foreach (var pair in source.PowerDelays.ToManagedDictionary()) template.PowerDelays[pair.Key] = pair.Value;

        // What the station's menu does: battery bays (see ChargingStationBehaviour below).
        template.AreaBehaviour = new AirFilteringUnitBehaviour();

        // One fresh Stage per level. The server's requirements and bonuses are copied into these.
        for (var level = 0; level < StageCount; level++)
            template.Stages[level] = new Stage();
        template.Init();

        _template = template;
        Plugin.Verbose($"Created the Charging Station template (area type {AreaTypeNumber}).");
        return template;
    }
}

/// <summary>
/// The Charging Station's battery bays.
///
/// The game's slot menu (FuelSupplyPanel, the one the Generator uses for fuel) works with any station whose behaviour
/// is an "IConsumer". The 5.0 game is native code, and a class of ours can't safely be an IConsumer there. So the
/// station uses the game's own Air Filtering Unit behaviour as its "host", with a consumption of 0: it keeps the
/// batteries and drives the menu, but it never drains them. This class adds our own parts: the wireless bays and the
/// live charge display.
/// </summary>
public static class ChargingStationBehaviour
{
    /// <summary>The host from the last profile load, or null.</summary>
    private static AirFilteringUnitBehaviour _host;

    /// <summary>The station's built level in your hideout (0 = not built). Known from the profile load on.</summary>
    public static int BuiltLevel => _host?.Data?.CurrentLevel ?? 0;

    /// <summary>The device in each wireless bay (null = empty).</summary>
    public static readonly Item[] WirelessItems = new Item[ChargingStation.WirelessBays];

    /// <summary>How many wireless bays this level has (0 below level 2).</summary>
    public static int WirelessCount => BuiltLevel >= ChargingStation.WirelessMinLevel ? ChargingStation.WirelessBays : 0;

    /// <summary>The battery in each bay (null = empty bay), or null before the hideout is loaded.</summary>
    public static Il2CppReferenceArray<BarterItem> UsingItems => _host?.UsingItems;

    /// <summary>Is this behaviour our station's, and not the real Air Filtering Unit's?</summary>
    public static bool IsOurHost(AreaBehaviour behaviour) => behaviour?.Data?.Template?.Type == ChargingStation.AreaType;

    public static bool IsOurs(IConsumer consumer) => IsOurHost((consumer as Il2CppObjectBase)?.TryCast<AirFilteringUnitBehaviour>());

    /// <summary>The charge of a sealed cell inside a wireless device, or null.</summary>
    public static ResourceComponent CellOf(Item device) =>
        Power.BatterySlot(device)?.ContainedItem?.GetItemComponent<ResourceComponent>();

    /// <summary>The charge to show for an item in a bay: a battery's own, or the sealed cell of a wireless device.</summary>
    public static ResourceComponent ChargeOf(Item item) => item?.GetItemComponent<ResourceComponent>() ?? CellOf(item);

    /// <summary>Is this battery in one of the station's bays right now?</summary>
    public static bool InBay(Item battery)
    {
        var items = UsingItems;
        if (battery == null || items == null) return false;
        var id = battery.Id.ToString();
        foreach (var item in items)
            if (item != null && item.Id.ToString() == id) return true;
        return false;
    }

    /// <summary>The profile loads: keep the host, and read the wireless bays (they follow the battery bays).</summary>
    internal static void Load(AirFilteringUnitBehaviour host, Il2CppReferenceArray<HideoutSlot> saved)
    {
        _host = host;
        _sinceCharge = 0f;
        for (var k = 0; k < ChargingStation.WirelessBays; k++)
        {
            var index = ChargingStation.WirelessFirst + k;
            WirelessItems[k] = saved != null && index < saved.Length ? saved[index]?.Item : null;
        }
    }

    private const float ChargeStep = 0.25f;
    private static float _sinceCharge;

    /// <summary>
    /// The live charge display. The hideout calls the host's Update every frame. The SERVER does the real charging; we
    /// repeat the same sum here so you can watch the number go up. When the profile reloads, the server's value takes over.
    /// </summary>
    internal static void Tick(float deltaTime)
    {
        _sinceCharge += deltaTime;
        if (_sinceCharge < ChargeStep) return;
        var time = _sinceCharge;
        _sinceCharge = 0f;

        if (BuiltLevel <= 0) return;
        var energy = Singleton<HideoutRepresentation>.Instance?.EnergyController;
        if (energy == null || !energy.IsEnergyGenerationOn) return; // generator off: no charging
        var settings = ServerSettings.Get();
        if (settings == null) return;
        time *= settings.Recharge; // F12 test setting; the server uses the same number

        var items = UsingItems;
        if (items != null)
            foreach (var battery in items)
                if (battery != null) Charge(battery.GetItemComponent<ResourceComponent>(), battery.TemplateId.ToString(), time, settings.ChargeHours);

        // The special bays: the wireless bay charges a device's sealed cell, the USB bay charges the multimeter directly.
        if (WirelessCount == 0) return;
        foreach (var item in WirelessItems)
            if (item != null) Charge(ChargeOf(item), Power.IsWireless(item) ? ChargingStation.SealedCellId : item.TemplateId.ToString(), time, settings.ChargeHours);
    }

    private static void Charge(ResourceComponent charge, string id, float time, Dictionary<string, float> chargeHours)
    {
        if (charge == null || charge.Value >= charge.MaxResource) return;
        if (!chargeHours.TryGetValue(id, out var hours)) return; // not rechargeable
        charge.Value = Mathf.Min(charge.MaxResource, charge.Value + time * 100f / (Mathf.Max(0.01f, hours) * 3600f));
    }
}
