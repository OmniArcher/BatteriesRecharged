using System;
using System.Collections.Generic;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Shows whether a device is switched on or off on its inventory icon.
///
/// The game already has a small green / red icon in the corner of item icons, used for goggles that are flipped down
/// or up. We reuse it for the power switch of our powered devices: green = on, red = off.
/// Nothing about the battery: that's only in the examine window. Devices with no switch don't get the icon.
/// </summary>
public class PowerIconPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(GridItemView), nameof(GridItemView.UpdateInfo));

    [PatchPostfix]
    public static void Postfix(GridItemView __instance)
    {
        try
        {
            var icon = __instance.TogglableIcon;
            var item = __instance.Item;
            if (icon == null || item == null) return;
            if (Power.BatterySlot(item) == null) return; // not a powered device
            if (__instance.ItemContext == null ||
                !__instance.ItemContext.HasViewComponent(EItemViewComponent.TogglableComponent)) return; // e.g. trader screens

            var switchOn = PowerState.SwitchPosition(item);
            if (!switchOn.HasValue) return;
            var icons = EFTHardSettings.Instance.StaticIcons;
            icon.gameObject.SetActive(true);
            icon.sprite = switchOn.Value ? icons.TogglableOn : icons.TogglableOff;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Power icon failed: {e.Message}");
        }
    }
}

/// <summary>Our own IDs for the two lines we add to the examine (inspect) window.</summary>
public enum BatteryAttributeId
{
    Power = 91000,
    Battery,
    Charge,
}

/// <summary>
/// Adds two lines to a powered device's examine (inspect) window:
///  - POWER: ON / OFF (only for devices with a switch)
///  - BATTERY: 82% (~2.3 h), EMPTY, or NONE
/// They're added to the item the first time it's inspected, and work out their text each time the window opens.
/// </summary>
public class PowerExaminePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemSpecificationPanel), nameof(ItemSpecificationPanel.Show));

    [PatchPrefix]
    public static void Prefix(ItemContext itemContext)
    {
        try
        {
            var item = itemContext?.Item;
            if (item == null || Power.BatterySlot(item) == null) return;
            var attributes = item.Attributes;

            if (PowerState.SwitchPosition(item).HasValue && !Has(attributes, BatteryAttributeId.Power))
            {
                attributes.Add(Line(BatteryAttributeId.Power, "Power", () => PowerText(item)));
            }
            if (!Has(attributes, BatteryAttributeId.Battery))
            {
                attributes.Add(Line(BatteryAttributeId.Battery, "Battery", () => BatteryText(item)));
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Power examine lines failed: {e.Message}");
        }
    }

    /// <summary>A text line for the examine window. Our IDs are numbers that the game's own enum doesn't use.</summary>
    internal static ItemAttribute Line(BatteryAttributeId id, string label, Func<string> text) =>
        new(((EItemAttributeId)(int)id).BoxIl2Cpp().Cast<Il2CppSystem.Enum>())
        {
            Name = label.ToUpperInvariant(), // also how Has finds the line again
            DisplayNameFunc = new Func<string>(() => label),
            Base = new Func<float>(() => 0f),
            StringValue = text,
            DisplayType = new Func<EItemAttributeDisplayType>(() => EItemAttributeDisplayType.Compact),
        };

    private static bool Has(Il.List<ItemAttribute> attributes, BatteryAttributeId id) =>
        Has(attributes, id.ToString().ToUpperInvariant());

    internal static bool Has(Il.List<ItemAttribute> attributes, string name)
    {
        foreach (var a in attributes)
            if (a.Name == name) return true;
        return false;
    }

    internal static string PowerText(Item item)
    {
        var on = PowerState.SwitchPosition(item) == true;
        if (!Power.IsPowered(item)) return $"<color=#ff4433>{(on ? "ON" : "OFF")} ({Power.NoPowerText(item).ToUpperInvariant()})</color>";
        return on ? "<color=#5fd35f>ON</color>" : "<color=#a0a0a0>OFF</color>";
    }

    internal static string BatteryText(Item item)
    {
        var charge = Power.BatteryCharge(item);
        if (charge == null) return "<color=#ff4433>NONE</color>";
        // Realistic: you can't see how full the battery is (the POWER line still says when the device is dead).
        if (Plugin.ChargeHidden) return "INSTALLED";
        var percent = charge.MaxResource > 0f ? charge.Value / charge.MaxResource * 100f : 0f;
        if (charge.Value <= 0.001f) return "<color=#ff4433>EMPTY</color>";

        var colour = percent < 15f ? "#ff4433" : percent < 40f ? "#e8c547" : "#5fd35f";
        var text = $"<color={colour}>{Mathf.CeilToInt(percent)}%</color>";

        // Time left while switched on, from the server's runtime table for this device.
        var settings = ServerSettings.Get();
        if (settings != null && settings.Devices.TryGetValue(item.TemplateId.ToString(), out var info) && settings.Drain > 0f)
        {
            var hoursLeft = charge.Value / 100f * info.Hours / settings.Drain;
            text += hoursLeft >= 1f ? $" (~{hoursLeft:0.#} h)" : $" (~{Mathf.CeilToInt(hoursLeft * 60f)} min)";
        }
        return text;
    }
}

public static class PowerState
{
    /// <summary>
    /// The position of the device's on/off switch, or null if it has no switch.
    /// Goggles, headsets, scopes and red dots have our own power switch (PowerSwitch); lights and lasers are on when their light is active.
    /// </summary>
    public static bool? SwitchPosition(Item item)
    {
        if (PowerSwitch.HasSwitch(item)) return PowerSwitch.IsOn(item) && !StoredDevices.IsStored(item); // also in a crate or on a body
        var light = item.GetItemComponent<LightComponent>();
        if (light != null) return light.IsActive;
        return null;
    }
}
