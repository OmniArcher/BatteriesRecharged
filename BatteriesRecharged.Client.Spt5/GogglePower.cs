using EFT.InventoryLogic;

namespace BatteriesRecharged.Client;

/// <summary>
/// NVGs and thermal goggles. In the game they only have "flipped down / up"; their power switch is PowerSwitch.
/// Goggles that are switched off show black when flipped down, and don't use their battery.
/// </summary>
public static class GogglePower
{
    /// <summary>Is this item NVGs or thermal goggles that run on batteries?</summary>
    public static bool IsGoggles(Item item) =>
        item != null && Power.BatterySlot(item) != null &&
        (item.GetItemComponent<NightVisionComponent>() != null || item.GetItemComponent<ThermalVisionComponent>() != null);

    /// <summary>
    /// The item that offers "Flip up / down" for these goggles: the base of their mount (the last part before the
    /// helmet), or the goggles themselves if they aren't on a mount.
    /// </summary>
    public static Item FlipBase(Item goggles)
    {
        var part = goggles;
        while (part.CurrentAddress?.Container?.ParentItem is Mod parent) part = parent;
        return part;
    }
}
