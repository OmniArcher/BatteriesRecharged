using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BatteriesRecharged.Client.Patches;
using BepInEx.Bootstrap;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Grid = EFT.InventoryLogic.Grid;

namespace BatteriesRecharged.Client;

/// <summary>
/// M&amp;IT (com.spt.fastmenu) replaces the stash, the inventory and the right-click menu with its own screens. Those never
/// use the game's item views, so our patches on them (charge numbers, power icons, our menu entries) don't show there.
/// With M&amp;IT installed, this class adds the same things to M&amp;IT's own menu and item tiles.
///
/// Soft: nothing here is referenced at compile time. Every M&amp;IT type, method and field is found by name at startup. If
/// one is missing (a new M&amp;IT version), the whole compat switches itself off with one log line.
///
///  - MenuPostfix:  our entries (Measure, Drop-check, power switch, flip, debug drain) at the end of M&amp;IT's item menu.
///  - BadgePostfix: the number in the corner of an item tile (battery charge, ON / OFF of a powered device).
///  - InventoryOpen: M&amp;IT's own in-raid inventory, which the game's inventory screen check doesn't know (QuickBatteryChange).
/// </summary>
internal static class MitCompat
{
    public const string Guid = "com.spt.fastmenu";

    private delegate Button CreateButtonFn(Transform parent, TMP_FontAsset font, string label, float fontSize, Color background, Color text, Action onClick);

    private delegate TextMeshProUGUI CreateTextFn(Transform parent, TMP_FontAsset font, string text, float fontSize, Vector2 anchorMin, Vector2 anchorMax, TextAlignmentOptions align, Color color, bool raycast);

    /// <summary>Bays the Charging Station gains per level (README: 2, 4 and 6).</summary>
    private const int BaysPerLevel = 2;

    private static CreateTextFn _createText;
    private static MethodInfo _generatorStatus; // optional
    private static MethodInfo _buildSlotsRow;
    private static FieldInfo _zonePanel, _viewFont, _draggableItem;
    private static Type _draggableType;
    private static CreateButtonFn _createButton;
    private static Action _closeMenu;
    private static FieldInfo _activeMenu;
    private static FieldInfo _refresh;
    private static Func<bool> _inventoryOpen;
    private static Color _button, _gold, _beige;

    private static readonly Color Green = new(0.37f, 0.83f, 0.37f, 1f);
    private static readonly Color Red = new(0.9f, 0.3f, 0.27f, 1f);
    private static readonly Color Cream = new(0.85f, 0.85f, 0.74f, 1f);

    /// <summary>M&amp;IT's own Tab inventory is open right now (false without M&amp;IT).</summary>
    public static bool InventoryOpen
    {
        get
        {
            try { return _inventoryOpen != null && _inventoryOpen(); }
            catch { return false; }
        }
    }

    public static void Apply(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info)) return;
        try
        {
            var asm = info.Instance.GetType().Assembly;
            var widgets = asm.GetType("FastMenu.FastMenuWidgets", true);
            var show = AccessTools.Method(widgets, "ShowItemContextMenu") ?? throw new MissingMethodException("ShowItemContextMenu");
            var badge = AccessTools.Method(widgets, "GetItemBottomRightBadge") ?? throw new MissingMethodException("GetItemBottomRightBadge");
            _createButton = (CreateButtonFn)Delegate.CreateDelegate(typeof(CreateButtonFn),
                AccessTools.Method(widgets, "CreateButton") ?? throw new MissingMethodException("CreateButton"));
            _closeMenu = (Action)Delegate.CreateDelegate(typeof(Action),
                AccessTools.Method(widgets, "CloseContextMenu") ?? throw new MissingMethodException("CloseContextMenu"));
            _activeMenu = AccessTools.Field(widgets, "_activeContextMenu") ?? throw new MissingFieldException("_activeContextMenu");
            _button = (Color)AccessTools.Field(widgets, "BtnNormal").GetValue(null);
            _gold = (Color)AccessTools.Field(widgets, "TextGold").GetValue(null);
            _beige = (Color)AccessTools.Field(widgets, "TextBeige").GetValue(null);
            _refresh = AccessTools.Field(asm.GetType("FastMenu.CustomDragState", true), "OnRefreshRequested"); // optional: null is fine

            var hud = asm.GetType("FastMenu.InRaidInventoryHUD", true);
            var getter = AccessTools.PropertyGetter(hud, "IsOpen");
            if (getter != null) _inventoryOpen = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
            else
            {
                var field = AccessTools.Field(hud, "IsOpen") ?? throw new MissingMemberException("IsOpen");
                _inventoryOpen = () => (bool)field.GetValue(null);
            }

            // The hideout screen: the Charging Station's bays.
            var hideout = asm.GetType("FastMenu.CustomHideoutView", true);
            var zone = AccessTools.Method(hideout, "RefreshZoneControlsPanel") ?? throw new MissingMethodException("RefreshZoneControlsPanel");
            var slotMatch = AccessTools.Method(hideout, "IsSlotItemMatch") ?? throw new MissingMethodException("IsSlotItemMatch");
            _buildSlotsRow = AccessTools.Method(hideout, "BuildAreaSlotsRow") ?? throw new MissingMethodException("BuildAreaSlotsRow");
            _zonePanel = AccessTools.Field(hideout, "_zoneControlsPanel") ?? throw new MissingFieldException("_zoneControlsPanel");
            _viewFont = AccessTools.Field(hideout, "_font") ?? throw new MissingFieldException("_font");
            _createText = (CreateTextFn)Delegate.CreateDelegate(typeof(CreateTextFn),
                AccessTools.Method(widgets, "CreateText") ?? throw new MissingMethodException("CreateText"));
            _draggableType = asm.GetType("FastMenu.HideoutSlotDraggable", true);
            _draggableItem = AccessTools.Field(_draggableType, "Item") ?? throw new MissingFieldException("HideoutSlotDraggable.Item");

            // Devices open on their INFO view (their battery lines are there), not on the slot view M&IT picks for items with slots.
            var inspectWindow = asm.GetType("FastMenu.CustomInspectWindow", true);
            var open = AccessTools.Method(inspectWindow, "Open") ?? throw new MissingMethodException("CustomInspectWindow.Open");
            _openWindows = AccessTools.Field(inspectWindow, "OpenWindows") ?? throw new MissingFieldException("OpenWindows");
            _showInfoField = AccessTools.Field(inspectWindow, "_showInfo") ?? throw new MissingFieldException("_showInfo");
            _updateInfoButton = AccessTools.Method(inspectWindow, "UpdateInfoButtonStyle") ?? throw new MissingMethodException("UpdateInfoButtonStyle");
            _refreshWindow = AccessTools.Method(inspectWindow, "Refresh", Type.EmptyTypes) ?? throw new MissingMethodException("Refresh");
            _refreshAllWindows = AccessTools.Method(inspectWindow, "RefreshAllOpen");
            harmony.Patch(open, prefix: new HarmonyMethod(typeof(MitCompat), nameof(OpenPrefix)), postfix: new HarmonyMethod(typeof(MitCompat), nameof(OpenPostfix)));

            // Our charge numbers depend on F12 settings: redraw M&IT's screens when they change (it only redraws on its own events).
            var dragState = asm.GetType("FastMenu.CustomDragState", false);
            _refreshRequested = dragState == null ? null : AccessTools.Field(dragState, "OnRefreshRequested");
            if (Plugin.DebugShowCharge != null) Plugin.DebugShowCharge.SettingChanged += (_, __) => RefreshScreens();
            if (Plugin.RealisticCharge != null) Plugin.RealisticCharge.SettingChanged += (_, __) => RefreshScreens();

            var tooltip = AccessTools.Method(widgets, "ShowTooltip") ?? throw new MissingMethodException("ShowTooltip");
            harmony.Patch(tooltip, prefix: new HarmonyMethod(typeof(MitCompat), nameof(TooltipPrefix)));
            harmony.Patch(show, postfix: new HarmonyMethod(typeof(MitCompat), nameof(MenuPostfix)));
            harmony.Patch(badge, postfix: new HarmonyMethod(typeof(MitCompat), nameof(BadgePostfix)));
            _generatorStatus = AccessTools.Method(hideout, "GetGeneratorPowerStatus");
            var inspect = AccessTools.Method(asm.GetType("FastMenu.CustomInspectWindow", true), "BuildDetailedStatsText") ?? throw new MissingMethodException("BuildDetailedStatsText");
            harmony.Patch(inspect, postfix: new HarmonyMethod(typeof(MitCompat), nameof(InspectPostfix)));
            harmony.Patch(zone, prefix: new HarmonyMethod(typeof(MitCompat), nameof(ZonePrefix)));
            harmony.Patch(slotMatch, postfix: new HarmonyMethod(typeof(MitCompat), nameof(SlotMatchPostfix)));
            Plugin.Log.LogInfo("M&IT found: our menu entries, charge badges and the Charging Station bays are added to its screens.");
        }
        catch (Exception e)
        {
            _inventoryOpen = null;
            Plugin.Log.LogWarning($"M&IT found, but its code is different from what this mod expects ({e.GetType().Name}: {e.Message}). " +
                                  "The M&IT compat is off: our menu entries and charge numbers won't show on M&IT's screens.");
        }
    }

    /// <summary>The hover tooltip of an item: a battery or the multimeter gets its charge, a powered device its Power and Battery lines (as an extra line at the end).</summary>
    public static void TooltipPrefix(Item item, ref string extraLine)
    {
        try
        {
            if (item == null) return;
            string add = null;
            var charge = item.GetItemComponent<ResourceComponent>();
            if (charge != null && (Multimeter.Is(item) || BatteryChargeDisplay.IsBattery(item)))
            {
                add = "Charge: " + (Multimeter.Is(item) || BatteryChargeDisplay.Visible(item)
                    ? BatteryChargeDisplay.Percent(charge)
                    : BatteryMemory.Recall(item) is { } known ? $"~{Mathf.FloorToInt(known + 0.001f)}% (measured)" : BatteryChargeDisplay.Hidden(item));
            }
            else if (Power.BatterySlot(item) != null)
            {
                add = PowerState.SwitchPosition(item).HasValue
                    ? "Power: " + PowerExaminePatch.PowerText(item) + "\nBattery: " + PowerExaminePatch.BatteryText(item)
                    : "Battery: " + PowerExaminePatch.BatteryText(item);
            }
            if (add != null) extraLine = string.IsNullOrEmpty(extraLine) ? add : extraLine + "\n" + add;
        }
        catch (Exception e)
        {
            Plugin.Verbose($"M&IT tooltip: {e.Message}");
        }
    }

    private static FieldInfo _openWindows, _showInfoField, _refreshRequested;
    private static MethodInfo _updateInfoButton, _refreshWindow, _refreshAllWindows;

    /// <summary>Asks M&amp;IT to redraw its stash and its open inspect windows now.</summary>
    private static void RefreshScreens()
    {
        try
        {
            (_refreshRequested?.GetValue(null) as Action)?.Invoke();
            _refreshAllWindows?.Invoke(null, null);
        }
        catch (Exception e)
        {
            Plugin.Verbose($"M&IT refresh: {e.Message}");
        }
    }

    /// <summary>Remembers whether this item's inspect window is not open yet (so Open will make a new one).</summary>
    public static void OpenPrefix(Item item, ref bool __state)
    {
        try { __state = item != null && _openWindows.GetValue(null) is System.Collections.IDictionary windows && !windows.Contains(item.Id); }
        catch { __state = false; }
    }

    /// <summary>A new inspect window for a powered device starts on its INFO view.</summary>
    public static void OpenPostfix(Item item, bool __state)
    {
        try
        {
            if (!__state || item == null || Power.BatterySlot(item) == null) return;
            if (_openWindows.GetValue(null) is not System.Collections.IDictionary windows || !windows.Contains(item.Id)) return;
            var window = windows[item.Id];
            if (window == null || (bool)_showInfoField.GetValue(window)) return;
            _showInfoField.SetValue(window, true);
            _updateInfoButton.Invoke(window, null);
            _refreshWindow.Invoke(window, null);
        }
        catch (Exception e)
        {
            Plugin.Verbose($"M&IT inspect view: {e.Message}");
        }
    }

    /// <summary>After M&amp;IT has built its item menu: add our entries at the end and make the menu taller.</summary>
    public static void MenuPostfix(InventoryController invController, TMP_FontAsset font, Item item, bool readOnlyShopItem)
    {
        try
        {
            if (readOnlyShopItem || item == null || invController == null) return;
            var blocker = _activeMenu.GetValue(null) as GameObject;
            if (blocker == null) return; // M&IT closed the menu again: it had no entries
            var menu = blocker.transform.Find("ItemContextMenu") as RectTransform;
            if (menu == null) return;

            var entries = Entries(invController, item);
            if (entries.Count == 0) return;
            foreach (var (label, important, action) in entries)
            {
                var click = action;
                var button = _createButton(menu, font, label, 12f, _button, important ? _gold : _beige, () =>
                {
                    _closeMenu();
                    try
                    {
                        click();
                        (_refresh?.GetValue(null) as Action)?.Invoke(); // M&IT redraws its tiles
                    }
                    catch (Exception e)
                    {
                        Plugin.Log.LogError($"M&IT menu entry '{label}': {e}");
                    }
                });
                button.gameObject.AddComponent<LayoutElement>().preferredHeight = 25f;
            }

            // M&IT sizes the menu from its own entry count: each of ours adds 25 + 3 (spacing). The menu's top edge stays,
            // and it moves up if it would now run off the bottom of the screen.
            var height = menu.sizeDelta.y + entries.Count * 28f;
            menu.sizeDelta = new Vector2(menu.sizeDelta.x, height);
            var minY = height * menu.lossyScale.y + 8f;
            var position = menu.position;
            if (position.y < minY) menu.position = new Vector3(position.x, minY, position.z);
            LayoutRebuilder.ForceRebuildLayoutImmediate(menu);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"M&IT menu entries: {e}");
        }
    }

    /// <summary>The entries our own patches would add to the game's menu for this item (see MeasurePatch, DropCheckPatch, ...).</summary>
    private static List<(string Label, bool Important, Action Action)> Entries(InventoryController controller, Item item)
    {
        var list = new List<(string, bool, Action)>();
        var mine = ReferenceEquals(item.Owner, controller) && ((ItemController)controller).Examined(item);

        if (BatteryChargeDisplay.IsBattery(item) && item.CurrentAddress?.Container is Grid) // loose ones only
        {
            list.Add(("MEASURE", true, () => Multimeter.Measure(item)));
            var charge = item.GetItemComponent<ResourceComponent>();
            if (Plugin.RealisticCharge.Value && charge != null && charge.MaxResource > 0f)
                list.Add(("DROP-CHECK", false, () => DropCheck.Play(charge.Value / charge.MaxResource)));
        }
        if (DebugDrainPatch.TryGetDrainable(item, out var chargeItem, out var drain))
            list.Add(("DEBUG: DRAIN BATTERY", false, () => DebugDrainPatch.Drain(item, chargeItem, drain)));

        if (mine)
        {
            var light = LightToggle.LightOf(item);
            if (light != null)
                list.Add((light.IsActive ? "TURN OFF" : "TURN ON", true, () => LightToggle.Toggle(item, light)));
            else if (PowerSwitch.HasSwitch(item))
                list.Add((PowerSwitch.IsOn(item) ? "TURN OFF" : "TURN ON", true, () => PowerSwitch.Toggle(item)));

            // Goggles flip on the base of their mount (or themselves, when not on a mount): same rule as the game's menu.
            var goggles = item.GetAllItems().FirstOrDefault(g => GogglePower.IsGoggles(g) && GogglePower.FlipBase(g) == item);
            var flip = goggles?.GetItemComponent<TogglableComponent>();
            if (flip != null)
                list.Add((flip.On ? "FLIP UP" : "FLIP DOWN", false, () => { _ = ItemUiContext.Instance.ToggleItem(flip); }));
        }
        return list;
    }

    /// <summary>
    /// M&amp;IT's hideout screen only knows the vanilla rooms: for any other room it shows no panel. For the Charging Station
    /// we build the panel ourselves, with M&amp;IT's own slot row (the same one the Generator uses), so you can drag
    /// batteries into the bays and click them out. Putting in and taking out is M&amp;IT's generic code (the server does the rest).
    /// </summary>
    public static bool ZonePrefix(object __instance, AreaInfo area, ref bool __result)
    {
        if (area == null || area.AreaType != ChargingStation.AreaType || area.Level <= 0) return true; // not ours: M&IT's own code
        var full = area.Slots;
        try
        {
            var bays = Math.Min(full?.Length ?? 0, area.Level * BaysPerLevel); // the others are not unlocked yet
            var panel = _zonePanel.GetValue(__instance) as GameObject;
            if (panel == null || bays == 0) return true;
            var font = _viewFont.GetValue(__instance) as TMP_FontAsset;

            for (var i = panel.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(panel.transform.GetChild(i).gameObject);
            _createText(panel.transform, font, $"CHARGING STATION (LV. {area.Level}) — {bays} BAYS", 11.5f,
                new Vector2(0.02f, 0.8f), new Vector2(0.98f, 0.97f), TextAlignmentOptions.MidlineLeft, _gold, false);
            _createText(panel.transform, font, "Drag rechargeable batteries into the bays to charge them. Click a bay to take its battery out.", 12f,
                new Vector2(0.02f, 0.66f), new Vector2(0.98f, 0.8f), TextAlignmentOptions.MidlineLeft, _beige, false);

            area.Slots = full.Take(bays).ToArray(); // M&IT's row shows every slot it is given
            try { _buildSlotsRow.Invoke(__instance, new object[] { area, 0.06f, 0.64f, 0.02f, 0.98f }); }
            finally { area.Slots = full; }

            ShowChargeInBays(panel.transform, area, __instance);
            __result = true;
            return false; // M&IT's own code would have shown nothing
        }
        catch (Exception e)
        {
            area.Slots = full;
            Plugin.Log.LogError($"M&IT Charging Station panel: {e}");
            return true;
        }
    }

    /// <summary>The text under a bay's item, as the game's own bay shows it: "48%", or "?" when the charge can't be seen.</summary>
    private static string BayText(Item item, ResourceComponent charge, int stationLevel)
    {
        if (!Plugin.ChargeHidden || Multimeter.Is(item) || (stationLevel >= ChargingStation.StageCount - 1 && BatteryChargeDisplay.IsRechargeable(item)))
            return BatteryChargeDisplay.Percent(charge);
        return BatteryMemory.Recall(item) is { } known ? $"~{Mathf.FloorToInt(known + 0.001f)}%" : "?";
    }

    /// <summary>
    /// M&amp;IT writes "48/100" under a bay's item (a snapshot of the profile). We replace it with BayText and make it live:
    /// BayLive adds the charge the station gives while the generator runs, like the game's own station does.
    /// </summary>
    private static void ShowChargeInBays(Transform panel, AreaInfo area, object view)
    {
        var row = panel.Find("AreaSlotsRow");
        if (row == null) return;
        var bays = new List<BayLive.Bay>();
        foreach (var draggable in row.GetComponentsInChildren(_draggableType, true))
        {
            var item = _draggableItem.GetValue(draggable) as Item;
            var charge = item?.GetItemComponent<ResourceComponent>();
            if (charge == null || charge.MaxResource <= 0f) continue;
            foreach (var text in ((Component)draggable).GetComponentsInChildren<TMP_Text>(true))
            {
                if (!text.text.Contains('/') || !char.IsDigit(text.text[0])) continue; // the "48/100" line only
                text.text = BayText(item, charge, area.Level);
                bays.Add(new BayLive.Bay { Text = text, Item = item, Charge = charge });
            }
        }
        if (bays.Count == 0) return;
        var live = row.gameObject.AddComponent<BayLive>();
        live.Bays = bays;
        live.Level = area.Level;
        live.GeneratorOn = () => GeneratorRunning(view);
    }

    /// <summary>M&amp;IT's own answer to "is the generator running with fuel?". If it can't be asked, assume yes.</summary>
    private static bool GeneratorRunning(object view)
    {
        if (_generatorStatus == null) return true;
        try
        {
            var args = new object[] { false, false };
            _generatorStatus.Invoke(view, args);
            return (bool)args[0] && (bool)args[1]; // hasFuel, powerOn
        }
        catch { return true; }
    }

    /// <summary>Lives on a bay row while the hideout screen shows it: once a second, the charge of each bay goes up as the server's does.</summary>
    private class BayLive : MonoBehaviour
    {
        public class Bay { public TMP_Text Text; public Item Item; public ResourceComponent Charge; }

        public List<Bay> Bays;
        public int Level;
        public Func<bool> GeneratorOn;
        private float _elapsed, _logTimer;

        private void Update()
        {
            _elapsed += Time.unscaledDeltaTime;
            if (_elapsed < 1f) return;
            var seconds = _elapsed;
            _elapsed = 0f;
            var settings = ServerSettings.Get();
            var generator = GeneratorOn();
            if ((_logTimer += seconds) >= 10f)
            {
                _logTimer = 0f;
                Plugin.Verbose($"M&IT bays: {Bays.Count} bays, generator {(generator ? "running" : "NOT running")}, server settings {(settings == null ? "missing" : "ok")}, " +
                               string.Join(", ", Bays.Select(b => b.Text == null ? "gone" : $"{b.Item.TemplateId}={b.Charge.Value:0.##}")));
            }
            if (settings == null || !generator) return; // no generator, no charging (same rule as the game's own station)
            foreach (var bay in Bays)
            {
                if (bay.Text == null || bay.Charge.Value >= bay.Charge.MaxResource) continue;
                if (!settings.ChargeHours.TryGetValue(bay.Item.TemplateId.ToString(), out var hours)) continue;
                bay.Charge.Value = Mathf.Min(bay.Charge.MaxResource, bay.Charge.Value + seconds * 100f / (Mathf.Max(0.01f, hours) * 3600f));
                bay.Text.text = BayText(bay.Item, bay.Charge, Level);
            }
        }
    }

    /// <summary>
    /// M&amp;IT's inspect window lists an item's numbers as plain text lines. A battery's "Resource: 48 / 100" becomes our
    /// "82%" (or UNKNOWN / "~78% (measured)" with Realistic charge), and a powered device gets the POWER and BATTERY lines.
    /// </summary>
    public static void InspectPostfix(Item item, ref string __result)
    {
        try
        {
            if (item == null || __result == null) return;
            var lines = new List<string>(__result.Split('\n'));
            var changed = false;

            var charge = item.GetItemComponent<ResourceComponent>();
            if (charge != null && (Multimeter.Is(item) || BatteryChargeDisplay.IsBattery(item)))
            {
                var value = Multimeter.Is(item) || BatteryChargeDisplay.Visible(item)
                    ? BatteryChargeDisplay.Percent(charge)
                    : BatteryMemory.Recall(item) is { } known
                        ? $"~{Mathf.FloorToInt(known + 0.001f)}% (measured)"
                        : BatteryChargeDisplay.Hidden(item);
                for (var i = 0; i < lines.Count; i++)
                {
                    if (!ResourceLine.IsMatch(lines[i])) continue;
                    lines[i] = ResourceLine.Replace(lines[i], $"<color=#E0C060>{value}</color>");
                    changed = true;
                }
            }
            else if (Power.BatterySlot(item) != null)
            {
                if (PowerState.SwitchPosition(item).HasValue) lines.Add("Power: " + PowerExaminePatch.PowerText(item));
                lines.Add("Battery: " + PowerExaminePatch.BatteryText(item));
                changed = true;
            }
            if (changed) __result = string.Join("\n", lines);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"M&IT inspect lines: {e.Message}");
        }
    }

    private static readonly System.Text.RegularExpressions.Regex ResourceLine =
        new(@"<color=#E0C060>[\d.,]+ / [\d.,]+</color>$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Which items M&amp;IT's bay accepts is a fixed list per room. The Charging Station takes what the server's slot filter takes.</summary>
    public static void SlotMatchPostfix(EAreaType areaType, Item it, ref bool __result)
    {
        if (areaType == ChargingStation.AreaType)
            __result = it != null && (BatteryChargeDisplay.IsRechargeable(it) || Multimeter.Is(it));
    }

    /// <summary>The small text in the corner of an item tile: M&amp;IT shows "48/100" for a battery; we show what our own cells show.</summary>
    public static void BadgePostfix(InventoryController invCtrl, Item item, ref (string, Color)? __result)
    {
        try
        {
            if (item == null) return;
            var meter = Multimeter.Is(item); // it has a screen: its own charge always shows
            if (meter || BatteryChargeDisplay.IsBattery(item))
            {
                var charge = item.GetItemComponent<ResourceComponent>();
                if (charge == null || charge.MaxResource <= 0f) return;
                if (invCtrl != null && !((ItemController)invCtrl).Examined(item)) return; // M&IT's own handling
                if (meter || BatteryChargeDisplay.Visible(item))
                    __result = (BatteryChargeDisplay.Percent(charge), Cream);
                else if (BatteryMemory.Recall(item) is { } known) // measured with the multimeter
                    __result = ($"~{Mathf.FloorToInt(known + 0.001f)}%",
                        ColorUtility.TryParseHtmlString(Multimeter.Colour(known), out var colour) ? colour : Cream);
                else
                    __result = null; // can't be seen: nothing, as in the game's cell
                return;
            }
            if (__result == null && Power.BatterySlot(item) != null && PowerState.SwitchPosition(item) is { } on)
                __result = on ? ("ON", Green) : ("OFF", Red);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"M&IT tile badge: {e.Message}");
        }
    }
}
