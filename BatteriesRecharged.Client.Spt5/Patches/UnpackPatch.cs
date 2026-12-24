using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.Trading;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine.EventSystems;
using Input = UnityEngine.Input;
using KeyCode = UnityEngine.KeyCode;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Battery packs behave like sealed ammo packs: you can't open them to look inside, you can only Unpack them.
///
/// The packs are small containers (a copy of the Simple wallet). Four patches change how the game treats them:
///  1. PackButtonsPatch:      their right-click buttons lose "Open" and gain the game's own "Unpack"
///                            (so it sits in the usual place in the menu, not at the bottom)
///  2. PackUnpackActivePatch: the game only allows Unpack out of raid; our packs may unpack in raid too
///  3. PackUnpackRunPatch:    clicking Unpack runs OUR unpack (below) instead of asking the server
///  4. PackOpenBlockPatch:    anything else that tries to open a pack's grid is refused
///
/// Our unpack moves each battery out with the game's normal Move operation (the same as dragging an item), run as a
/// network transaction, so it works in and out of raid, the server saves it, and Fika syncs it.
/// YOUR inventory controller does the moving, also for a pack on a body or in a loot container: that item's own
/// owner can't run your transactions.
/// Batteries go to free space in the same container as the pack first (any of its pockets), then onto your gear. If some don't fit,
/// they stay in the pack and the pack is kept; otherwise the empty pack is removed.
/// </summary>
public static class BatteryPacks
{
    // The 5 battery packs from the server mod (see the server's ItemIds.cs).
    private static readonly HashSet<string> PackIds = new HashSet<string>
    {
        "2c3cd8c960d209a50920263e", // CR123A x2
        "70108fc11f472643535369c5", // CR2032 x2
        "f7c157e8ccd97a39689c14ea", // CR1632 x2
        "d05785399a0c162b5e82eb5d", // CR1225 x2
        "0acf96521acdcd77ffdfc773", // 1/3N x2
        "65552ba1469d188fbee6bb19", // AAA x4
        "ce6a4e1208f5ca7bd241ecae", // AA x4
        "ce43d814c852670fefc8583a", // D x2
    };

    public static bool IsPack(Item item) => item != null && PackIds.Contains(item.TemplateId.ToString());

    private static bool _busy; // one unpack at a time

    public static async Task<IResult> Unpack(CompoundItem pack, InventoryController controller)
    {
        if (_busy) return new FailedResult("Already unpacking");
        _busy = true;
        try
        {
            if (controller == null)
                return new FailedResult("Couldn't find your inventory");

            var homeGrid = pack.Parent?.Container as Grid; // the container the pack is in
            // A rig or vest has many small grids: the pack's own grid first, then the others of that item.
            var homeGrids = (homeGrid?.ParentItem as CompoundItem)?.Grids.OrderBy(g => g == homeGrid ? 0 : 1).ToList()
                            ?? new List<Grid>();
            var batteries = pack.Grids.SelectMany(g => g.Items).ToList();
            if (batteries.Count == 0)
            {
                // A pack that came without batteries (before MailPackPatch on the server): keep it, say why.
                NotificationManager.DisplayWarningNotification("This pack is empty");
                Plugin.Log.LogWarning($"Unpack: pack {pack.Id} has no batteries inside.");
                return new FailedResult("The pack is empty");
            }
            var moved = 0;

            foreach (var battery in batteries)
            {
                var target = homeGrids.Select(g => g.FindLocationForItem(battery)).FirstOrDefault(t => t != null)
                             ?? controller.FindGridToPickUp(battery); // fallback: anywhere on your gear
                if (target == null) break;

                var move = ItemManipulator.Move(battery, target, controller, simulate: true);
                if (move.Failed) break;
                // Run it for real and wait, so the next battery sees this one's new spot as taken.
                var result = await controller.TryRunNetworkTransaction(move);
                if (result.Failed)
                {
                    Plugin.Log.LogWarning($"Unpack: moving a battery out of pack {pack.Id} failed: {result.Error}");
                    break;
                }
                moved++;
            }

            if (moved == batteries.Count)
            {
                var remove = ItemManipulator.Remove(pack, controller, simulate: true);
                if (remove.Succeeded) await controller.TryRunNetworkTransaction(remove);
            }
            else
            {
                NotificationManager.DisplayWarningNotification(
                    $"Not enough space: unpacked {moved} of {batteries.Count}, the rest stay in the pack");
            }
            return SuccessfulResult.New;
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Unpack failed: {e}");
            return new FailedResult(e.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}

/// <summary>1. Packs: no "Open" button, add the game's "Unpack" button.</summary>
public class PackButtonsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.PropertyGetter(typeof(SimpleContainer), nameof(SimpleContainer.ItemInteractionButtons));

    [PatchPostfix]
    public static void Postfix(SimpleContainer __instance, ref Il.IEnumerable<EItemInfoButton> __result)
    {
        if (!BatteryPacks.IsPack(__instance)) return;
        var buttons = __result.Where(b => b != EItemInfoButton.Open).Append(EItemInfoButton.Unpack).ToList();
        // The game needs an IL2CPP list. With a .NET list this getter throws, and the pack loses its whole menu and Inspect.
        __result = buttons.ToIl2CppList();
        FirstRun.Log("battery pack menu: " + string.Join(", ", buttons));
    }
}

/// <summary>2. The game hides Unpack during a raid. Our packs can be unpacked in raid too.</summary>
public class PackUnpackActivePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemContextInteractionsSwitcher), nameof(ItemContextInteractionsSwitcher.IsActive));

    [PatchPostfix]
    public static void Postfix(ItemContextInteractionsSwitcher __instance, EItemInfoButton button, ref bool __result)
    {
        if (button == EItemInfoButton.Unpack && BatteryPacks.IsPack(__instance._item) && (__instance._item as CompoundItem)?.Grids.Any(g => g.Items.Any()) == true)
            __result = true;
    }
}

/// <summary>3. Clicking Unpack on a pack runs our unpack instead of the game's (which asks the server for random loot).</summary>
public class PackUnpackRunPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.UnpackItem));

    [PatchPrefix]
    public static bool Prefix(ItemUiContext __instance, Item targetItem, ref Il2CppSystem.Threading.Tasks.Task<IResult> __result)
    {
        if (!BatteryPacks.IsPack(targetItem) || !(targetItem is CompoundItem pack)) return true; // not ours: game's own Unpack
        __result = BatteryPacks.Unpack(pack, __instance._inventoryController).ToIl2Cpp();
        return false;
    }
}

/// <summary>
/// 5. Packs can be bought (and sold) at traders.
///
/// The game refuses to trade any container that isn't empty (HandoverExtensions.IsExchangeable: "a CompoundItem with
/// something in its grid can't be exchanged"), so a trader showed no price or barter for a pack.
/// Vanilla ammo packs don't hit this because their rounds sit in a special slot, not a grid.
/// In 5.0 that check is compiled into each method that uses it, so a patch on it never runs. We patch the two
/// methods that look up a trader's price instead: for our packs they look it up again without the check.
/// </summary>
public class PackSchemePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Assortment), nameof(Assortment.GetSchemeForItem));

    [PatchPostfix]
    public static void Postfix(Assortment __instance, Item item, ref BarterScheme __result)
    {
        if (__result == null && BatteryPacks.IsPack(item)) __result = Find(__instance, item);
    }

    internal static BarterScheme Find(Assortment assortment, Item original) =>
        assortment._schemes != null && assortment._schemes.TryGetValue(original.Id.ToString(), out var scheme) ? scheme : null;
}

/// <summary>5b. The same for the copy of an offer that the trade screen shows.</summary>
public class PackCloneSchemePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(Assortment), nameof(Assortment.GetSchemeForClone));

    [PatchPostfix]
    public static void Postfix(Assortment __instance, Item item, ref BarterScheme __result)
    {
        if (__result != null || !BatteryPacks.IsPack(item)) return;
        if (__instance._clones != null && __instance._clones.TryGetValue(item, out var original) && original != null)
            __result = PackSchemePatch.Find(__instance, original);
    }
}

/// <summary>5c. A trader's list greys every container that has something in it. A pack for sale is meant to be full.</summary>
public class PackTraderIconPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(TradingItemView), nameof(TradingItemView.UpdateInfo));

    [PatchPostfix]
    public static void Postfix(TradingItemView __instance)
    {
        // Out of stock, no price or being sold: those stay grey.
        if (!BatteryPacks.IsPack(__instance.Item) || __instance.IsTransparent) return;
        __instance.CanvasGroup.SetUnlockStatus(true, false);
        FirstRun.Log("pack icon at a trader: not grey.");
    }
}

/// <summary>
/// 6. Packs lying in the world: no "Search".
///
/// When you look at a loose item on the ground, the game builds its action list (Pick up, Examine, ...) in
/// InteractionContextHelper.GetAvailableInteractionState, and adds "Search" for anything that's a container,
/// which opens its grid. For our packs we remove "Search": pick the pack up, then Unpack it.
/// </summary>
public class PackWorldSearchPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(EFT.InteractionContextHelper), nameof(EFT.InteractionContextHelper.GetAvailableInteractionState));

    [PatchPostfix]
    public static void Postfix(Item rootItem, AvailableInteractionState __result)
    {
        if (__result?.Actions == null || !BatteryPacks.IsPack(rootItem)) return;
        __result.Actions.RemoveAll(a => a.Name == "Search");
    }
}

/// <summary>
/// 7. Double left click on a pack inspects it. The game's double click means "Open" for a container (and "Inspect"
/// for everything else); packs have no Open (patch 1), so the click did nothing.
/// </summary>
public class PackDoubleClickPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(EFT.UI.DragAndDrop.ItemView), nameof(EFT.UI.DragAndDrop.ItemView.OnClick));

    [PatchPrefix]
    public static bool Prefix(EFT.UI.DragAndDrop.ItemView __instance, PointerEventData.InputButton button, bool doubleClick)
    {
        if (button != PointerEventData.InputButton.Left || !doubleClick || !BatteryPacks.IsPack(__instance.Item)) return true;
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) || Input.GetKey(KeyCode.LeftAlt)
            || Input.GetKey(KeyCode.RightAlt) || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            return true; // quick-move clicks stay the game's
        var inspected = __instance.NewContextInteractions.ExecuteInteraction(EItemInfoButton.Inspect);
        FirstRun.Log($"battery pack double click: inspect {(inspected ? "opened" : "refused")}.");
        return !inspected;
    }
}

/// <summary>4. Never open a pack's grid (no peeking inside).</summary>
public class PackOpenBlockPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.OpenItem));

    [PatchPrefix]
    public static bool Prefix(CompoundItem item) => !BatteryPacks.IsPack(item);
}
