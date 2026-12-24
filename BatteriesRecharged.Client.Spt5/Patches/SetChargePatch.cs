using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// TEST TOOL: adds "DEBUG: SET CHARGE" to the right-click menu of a battery, or of a device with batteries in it (all
/// its cells, also a sealed one). The charge comes from the F12 slider "Set charge value".
///
/// The game builds a fresh list of menu actions every time you right-click an item
/// (ItemUiContext.GetItemContextInteractions). Besides its fixed actions it supports "dynamic" ones:
/// a label and a function to call. After the list is built, we add ours.
///
/// Clicking it sets the charge in two places:
///  - the game's own copy of the item, so you see it straight away
///  - the server's copy (your profile), through our debug web route, so it sticks. In raid, the raid's end saves it.
/// </summary>
public class SetChargePatch : ModulePatch
{
    private const string InteractionKey = "DEBUG: SET CHARGE";

    // The same battery IDs as the server mod's: our new batteries plus vanilla AA and D.
    private static readonly HashSet<string> BatteryIds = new HashSet<string>
    {
        "c6a9333ec824665bb8fea284", // CR123A
        "2ce3df847bd3dfb42dcb699a", // CR2032
        "ef1e263266dfadabc26f4001", // CR1632
        "311bbb8f5e4d020ce0de1118", // CR1225
        "dedee526d8b686b660b74639", // 1/3N
        "11b5e7e0198a55a24fce9c0b", // AAA
        "9fecfae334987a86add19da4", // RCR123A
        "5095364572822821c3033f4c", // NiMH AA
        "9977d5ed2db0e2369915f8b7", // NiMH AAA
        "446f69514b50fb543d2cfbaf", // 18650
        "5672cb124bdc2d1a0f8b4568", // AA (vanilla)
        "5672cb304bdc2dc2088b456a", // D (vanilla)
        Multimeter.Id,              // the multimeter (to test "NO POWER")
    };

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

    [PatchPostfix]
    public static void Postfix(ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
    {
        if (__result == null || !Plugin.SetChargeOption.Value) return;
        if (ServerSettings.Get()?.AllowClientTestSettings != true) return; // locked by the server (allowClientTestSettings)
        var item = itemContext?.Item;
        if (item == null || ChargeHolders(item).Count == 0) return;
        if (__result._dynamicInteractions.ContainsKey(InteractionKey)) return;

        __result.AddDynamicInteraction("batteriesrecharged_debug_setcharge", InteractionKey, new Action(() => SetCharge(item)));
    }

    /// <summary>The items that hold the charge: the battery itself, or every cell in the device.</summary>
    private static List<Item> ChargeHolders(Item item)
    {
        if (BatteryIds.Contains(item.TemplateId.ToString())) return new List<Item> { item };
        return Power.CellSlots(item).Select(s => s.ContainedItem).Where(c => c?.GetItemComponent<ResourceComponent>() != null).ToList();
    }

    private static void SetCharge(Item item)
    {
        var percent = Mathf.Clamp(Plugin.SetChargeValue.Value, 0, 100);
        var holders = ChargeHolders(item);
        var ids = holders.Select(h => h.Id.ToString()).ToList();
        foreach (var holder in holders.Concat(OtherCopies(ids)))
        {
            var charge = holder.GetItemComponent<ResourceComponent>();
            if (charge != null) charge.Value = charge.MaxResource * percent / 100f;
            holder.RaiseRefreshEvent();
        }
        item.RaiseRefreshEvent();

        BatteryDrainer.CheckNow(); // lights, goggles, sights and the headset follow at once
        BatteryChargeDisplay.RedrawViews(out _, out _, out _);

        var json = JsonSerializer.Serialize(new Dictionary<string, object> { ["itemIds"] = ids, ["value"] = percent });
        var name = item.LocalizedName(); // game code: not on the background thread
        // Send it in the background so the game doesn't freeze while waiting for the server.
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/debug/setcharge", json);
                Plugin.Log.LogInfo($"Debug set charge: {name}, {ids.Count} cell(s) to {percent}%. Server: {reply}");
            }
            catch (Exception e)
            {
                Plugin.Log.LogError($"Debug set charge: couldn't reach the server: {e.Message}");
            }
        });
    }

    /// <summary>In the hideout your character has its own copy of the gear you see in the menu. Both must change.</summary>
    private static List<Item> OtherCopies(List<string> ids)
    {
        var result = new List<Item>();
        try
        {
            foreach (var inventory in new[] { Multimeter.MenuController?.Inventory, Singleton<GameWorld>.Instance?.MainPlayer?.Inventory })
            {
                if (inventory?.Equipment == null) continue;
                foreach (var item in inventory.Equipment.GetAllItems())
                    if (ids.Contains(item.Id.ToString())) result.Add(item);
            }
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Debug set charge: couldn't check the worn gear: {e.Message}");
        }
        return result;
    }
}
