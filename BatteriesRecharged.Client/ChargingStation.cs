using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Hideout;
using EFT.InventoryLogic;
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
        foreach (var pair in source.DefaultSounds) template.DefaultSounds[pair.Key] = pair.Value;
        foreach (var pair in source.PowerDelays) template.PowerDelays[pair.Key] = pair.Value;

        // Our own behaviour (what the station's menu does). Empty for now, slots come in step 3.
        template.AreaBehaviour = new ChargingStationBehaviour();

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
/// What the Charging Station's menu does: it has battery bays.
///
/// The game's slot menu (FuelSupplyPanel, the one the Generator uses for fuel) works with any station whose
/// behaviour is an "IConsumer": something with item slots ("UsingItems"), a slot count and filter ("Slots",
/// which the game builds from the level bonuses), and a way to install items. So we implement IConsumer.
/// The Generator's consumer DRAINS its items; ours doesn't touch them. The server does the charging (step 4).
/// </summary>
public class ChargingStationBehaviour : AreaBehaviour, IConsumer, IUpdate
{
    /// <summary>
    /// The live charge display. The hideout calls Update(deltaTime) every frame on every station behaviour that is an
    /// "IUpdate" (the Generator burns its fuel the same way). The SERVER does the real charging; we repeat the same
    /// sum here so you can watch the number go up. When the profile reloads, the server's value takes over.
    /// </summary>
    public void Update(float deltaTime)
    {
        if (Data == null || Data.CurrentLevel <= 0 || _usingItems.Length == 0) return;
        var energy = Singleton<HideoutRepresentation>.Instance?.EnergyController;
        if (energy == null || !energy.IsEnergyGenerationOn) return; // generator off: no charging
        var settings = ServerSettings.Get();
        if (settings == null) return;

        foreach (var battery in _usingItems)
        {
            if (battery == null) continue;
            var charge = battery.GetItemComponent<ResourceComponent>();
            if (charge == null || charge.Value >= charge.MaxResource) continue;
            if (!settings.ChargeHours.TryGetValue(battery.TemplateId.ToString(), out var hours)) continue; // not rechargeable
            charge.Value = Mathf.Min(charge.MaxResource, charge.Value + deltaTime * 100f / (Mathf.Max(0.01f, hours) * 3600f));
        }

        // The special bays: the wireless bay charges a device's sealed cell, the USB bay charges the multimeter directly.
        if (WirelessCount == 0) return;
        foreach (var item in _wireless)
        {
            if (item == null) continue;
            var charge = ChargeOf(item);
            if (charge == null || charge.Value >= charge.MaxResource) continue;
            var hoursKey = Power.IsWireless(item) ? ChargingStation.SealedCellId : item.TemplateId.ToString();
            if (!settings.ChargeHours.TryGetValue(hoursKey, out var hours)) continue;
            charge.Value = Mathf.Min(charge.MaxResource, charge.Value + deltaTime * 100f / (Mathf.Max(0.01f, hours) * 3600f));
        }
    }

    [NonSerialized] private Item[] _wireless = new Item[ChargingStation.WirelessBays];

    /// <summary>The device in each wireless bay (null = empty).</summary>
    public Item[] WirelessItems => _wireless;

    /// <summary>How many wireless bays this level has (0 below level 2).</summary>
    public int WirelessCount => (Data?.CurrentLevel ?? 0) >= ChargingStation.WirelessMinLevel ? ChargingStation.WirelessBays : 0;

    /// <summary>The charge of a sealed cell inside a wireless device, or null.</summary>
    public static ResourceComponent CellOf(Item device) =>
        Power.BatterySlot(device)?.ContainedItem?.GetItemComponent<ResourceComponent>();

    /// <summary>The charge to show for an item in a bay: a battery's own, or the sealed cell of a wireless device.</summary>
    public static ResourceComponent ChargeOf(Item item) => item?.GetItemComponent<ResourceComponent>() ?? CellOf(item);

    /// <summary>The station's built level in your hideout (0 = not built). Known from the profile load on.</summary>
    public static int BuiltLevel { get; private set; }

    /// <summary>The station's behaviour from the last profile load (its bays), or null.</summary>
    public static ChargingStationBehaviour Current { get; private set; }

    /// <summary>Is this battery in one of the station's bays right now?</summary>
    public static bool InBay(Item battery)
    {
        var items = Current?._usingItems;
        if (battery == null || items == null) return false;
        var id = battery.Id.ToString();
        foreach (var item in items)
            if (item != null && item.Id.ToString() == id) return true;
        return false;
    }

    [NonSerialized] private BarterItem[] _usingItems = Array.Empty<BarterItem>();

    /// <summary>The battery in each bay (null = empty bay).</summary>
    public BarterItem[] UsingItems => _usingItems;

    /// <summary>"Slots" comes from AreaBehaviour: the number of bays and which items fit, from the level bonuses.</summary>
    AdditionalSlotsBonus IConsumer.Slots => Slots;

    /// <summary>Can batteries be swapped while in the bays? Yes, unless the server data says otherwise.</summary>
    public bool Changeable => !Data.Template.TakeFromSlotLocked;

    /// <summary>The fuel menu shows "time left" from these. We don't consume anything; that text is hidden by a patch.</summary>
    public float Consumption => 0f;
    public float ConsumptionReduction => 0f;

    public event Action<Item, int> OnConsumableItemChanged;

    /// <summary>Runs when the hideout loads: put the batteries saved in the profile's bays into UsingItems.</summary>
    public override void Init(AreaData area, AreaInfo profileInfo, InventoryController inventoryController, IEftSession session)
    {
        base.Init(area, profileInfo, inventoryController, session);
        BuiltLevel = area?.CurrentLevel ?? 0;
        Current = this;

        var items = new BarterItem[Slots?.NumberOfSlots ?? 0];
        var saved = profileInfo.Slots ?? Array.Empty<HideoutSlot>();
        for (var i = 0; i < saved.Length && i < items.Length; i++)
        {
            var slot = saved[i];
            if (slot?.Items == null || slot.Items.Length == 0) continue;
            // The profile stores items as a flat list; the item factory turns that back into real items.
            items[i] = Singleton<ItemFactory>.Instance.FlatItemsToTree(slot.Items).Items.FirstOrDefault().Value as BarterItem;
        }
        _usingItems = items;

        // The wireless bays follow the battery bays in the profile: a flat list, device first, then its cell.
        _wireless = new Item[ChargingStation.WirelessBays];
        for (var k = 0; k < ChargingStation.WirelessBays; k++)
        {
            var index = ChargingStation.WirelessFirst + k;
            if (index >= saved.Length || saved[index]?.Items == null || saved[index].Items.Length == 0) continue;
            var flat = saved[index].Items;
            var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat);
            tree.Items.TryGetValue(flat[0]._id.ToString(), out _wireless[k]);
        }
    }

    /// <summary>After an upgrade there are more bays: grow the array, keeping the batteries already in place.</summary>
    public override void LevelUpdatedHandler()
    {
        base.LevelUpdatedHandler();
        BuiltLevel = Data?.CurrentLevel ?? BuiltLevel;
        var count = Slots?.NumberOfSlots ?? 0;
        if (_usingItems.Length == count) return;
        var resized = new BarterItem[count];
        Array.Copy(_usingItems, resized, Math.Min(_usingItems.Length, count));
        _usingItems = resized;
    }

    /// <summary>The menu calls this after you put a battery in or take one out (it has already told the server).</summary>
    public void InstallConsumableItems(BarterItem[] installedSupplies)
    {
        var items = new BarterItem[_usingItems.Length];
        Array.Copy(installedSupplies, items, Math.Min(installedSupplies.Length, items.Length));
        _usingItems = items;
        PlaySound(EAreaActivityType.ItemInstall);
    }

    /// <summary>Lets other code (later: the charge display) tell the menu that a bay's battery changed.</summary>
    public void RaiseItemChanged(Item item, int index) => OnConsumableItemChanged?.Invoke(item, index);
}
