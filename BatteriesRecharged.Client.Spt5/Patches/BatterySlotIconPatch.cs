using System.Reflection;
using EFT.InventoryLogic;
using EFT.Utilities;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Gives the empty "mod_battery" slot an icon.
///
/// The modding screen shows each empty slot with a faint outline icon, loaded by the slot's name ("Slots/mod_scope",
/// "Slots/mod_tactical"...). There's no "Slots/mod_battery" in the game, so the slot was drawn as a plain white square.
/// We draw a battery outline once (in code, so no image file is needed) and put it in the game's sprite cache
/// (ResourcesCache) under "Slots/mod_battery", just before a slot view looks for it. The game then finds and uses it
/// itself. (Setting it after Show also worked, but the game had already logged "Icon mod_battery is null" by then.)
/// </summary>
public class BatterySlotIconPatch : ModulePatch
{
    private static Sprite _icon;

    // DeclaredMethod = only ModSlotView's own Show. Its parent class also has a Show, and AccessTools.Method
    // cannot choose between the two (it throws AmbiguousMatchException).
    protected override MethodBase GetTargetMethod() =>
        AccessTools.DeclaredMethod(typeof(ModSlotView), nameof(ModSlotView.Show));

    [PatchPrefix]
    public static void Prefix(Slot slot)
    {
        if (!Power.IsCellSlot(slot?.ID)) return;
        var key = "Slots/" + slot.Name;
        // Set it again if it's missing or was cached as "not found" (null) before we got here.
        if (!(ResourcesCache._storage.TryGetValue(key, out var cached) && cached is Sprite))
            ResourcesCache._storage[key] = _icon ??= DrawBatteryIcon();
    }

    /// <summary>A white battery outline on a transparent background, like the game's other slot icons.</summary>
    private static Sprite DrawBatteryIcon()
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false) { filterMode = FilterMode.Bilinear };
        var clear = new Color(1f, 1f, 1f, 0f);
        var line = new Color(1f, 1f, 1f, 0.55f);
        var fill = new Color(1f, 1f, 1f, 0.25f);
        var pixels = new Color[size * size];
        for (var i = 0; i < pixels.Length; i++) pixels[i] = clear;

        void Rect(int x0, int y0, int x1, int y1, Color c)
        {
            for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
                pixels[y * size + x] = c;
        }

        // Body: an outlined rectangle (lying on its side), with a "terminal" nub on the right.
        const int left = 8, right = 52, bottom = 20, top = 44, t = 3;
        Rect(left, bottom, right, bottom + t - 1, line);   // bottom edge
        Rect(left, top - t + 1, right, top, line);         // top edge
        Rect(left, bottom, left + t - 1, top, line);       // left edge
        Rect(right - t + 1, bottom, right, top, line);     // right edge
        Rect(right + 1, 27, right + 5, 37, line);          // terminal nub
        Rect(left + t + 2, bottom + t + 2, left + 20, top - t - 2, fill); // a little "charge" fill

        texture.SetPixels(pixels);
        texture.Apply();
        return Sprite.Create(texture, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
    }
}

/// <summary>
/// Hides one harmless game error: "bone mod_battery not found in GameObject ...".
///
/// When the game builds an item's 3D model, it looks for an attachment point (a "bone") named after each slot, to put
/// the part in that slot on the model. Our battery slots are new, so the device models have no "mod_battery" bone.
/// The game logs an error for each device, every time a model is built, and then simply doesn't show the battery,
/// which is what we want anyway. So we drop only this one message; every other log line is left alone.
/// </summary>
public class BoneErrorFilterPatch : ModulePatch
{
    private static readonly string Message = "bone " + Power.SlotName + " not found";

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(AbstractLogger), nameof(AbstractLogger.LogError), new[] { typeof(string), typeof(Il2CppReferenceArray<Il2CppSystem.Object>) });

    [PatchPrefix]
    public static bool Prefix(string format) =>
        format == null || !format.StartsWith(Message, System.StringComparison.Ordinal); // false = don't log it
}
