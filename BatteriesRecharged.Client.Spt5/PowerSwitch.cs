using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;

namespace BatteriesRecharged.Client;

/// <summary>
/// The power switch of devices the game has no switch for: NVGs and thermal goggles, headsets, NV / thermal scopes and
/// red dots. (Lights and lasers use the game's own switch, see LightToggle.)
///
/// Devices are on unless you switch them off. The game has nowhere to store this, so we keep a list of the devices
/// that are OFF (by item ID) in a small text file next to the other BepInEx settings. It's only about your own view,
/// so other players don't need to know.
/// </summary>
public static class PowerSwitch
{
    private static readonly string FilePath = Path.Combine(BepInEx.Paths.ConfigPath, "BatteriesRecharged_switched_off.txt");
    private static HashSet<string> _off;

    /// <summary>Motion-activated sights, which have no power button. To imitate that, they only drain while their weapon is in your hands.</summary>
    private static readonly HashSet<string> NoSwitch = new HashSet<string>
    {
        "58d268fc86f774111273f8c2", // Leupold DeltaPoint
    };

    private static HashSet<string> Off
    {
        get
        {
            if (_off != null) return _off;
            _off = new HashSet<string>();
            try
            {
                if (File.Exists(FilePath)) _off = new HashSet<string>(File.ReadAllLines(FilePath).Where(l => l.Length > 0));
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Couldn't read {FilePath}: {e.Message}");
            }
            return _off;
        }
    }

    /// <summary>
    /// Does this device have our power switch? Red dots only have a battery slot if the server's enableRedDots is on,
    /// and headsets only have a switch if its headsetPowerSwitch is on.
    /// </summary>
    public static bool HasSwitch(Item item)
    {
        if (item == null || Power.BatterySlot(item) == null) return false;
        if (GogglePower.IsGoggles(item)) return true;
        switch (Power.Category(item))
        {
            case "Headphones":
                return ServerSettings.Get()?.HeadsetPowerSwitch == true;
            case "SpecialScope":
            case "Collimator":
            case "CompactCollimator":
                return !NoSwitch.Contains(item.TemplateId.ToString());
            default:
                return false;
        }
    }

    /// <summary>The switch position. Devices without a switch are always on.</summary>
    public static bool IsOn(Item device) => device == null || !Off.Contains(device.Id.ToString()) || !HasSwitch(device);

    /// <summary>Switched on, and the battery has charge. True for items that aren't powered devices.</summary>
    public static bool IsWorking(Item device) => Power.IsPowered(device) && IsOn(device);

    public static void Toggle(Item device)
    {
        var id = device.Id.ToString();
        if (IsOn(device))
        {
            Off.Add(id);
        }
        else
        {
            if (!Power.IsPowered(device))
            {
                if (Plugin.DeadMessages.Value) NotificationManager.DisplayWarningNotification($"{device.ShortName.Localized()}: {Power.NoPowerText(device)}");
                return;
            }
            Off.Remove(id);
        }
        Save();
        device.RaiseRefreshEvent(); // redraw the item, so its icon changes
    }

    /// <summary>Switches these off together (StoredDevices), with one write of the file.</summary>
    internal static void SwitchOff(IEnumerable<Item> devices)
    {
        var changed = devices.Where(d => HasSwitch(d) && Off.Add(d.Id.ToString())).ToList();
        if (changed.Count == 0) return;
        Save();
        foreach (var device in changed) device.RaiseRefreshEvent();
    }

    private static void Save()
    {
        try
        {
            File.WriteAllLines(FilePath, Off);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Couldn't save {FilePath}: {e.Message}");
        }
    }
}
