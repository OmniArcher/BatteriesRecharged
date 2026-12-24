using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BatteriesRecharged.Client.Patches;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using SPTushonka.Common.Http;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// TEST TOOL: tells the server the F12 "Recharge speed". The server does the real charging (also while you are away),
/// the game only shows it. Sent once after the settings arrive, and half a second after the slider stops moving.
/// </summary>
public class RechargeSpeedSync : MonoBehaviour
{
    public RechargeSpeedSync(IntPtr pointer) : base(pointer) { }

    private static float _sendAt; // 0 = nothing to send. Starts "due", so the first send happens at the start
    private static volatile bool _failed;

    internal static void Changed() => _sendAt = Time.unscaledTime + 0.5f;

    private void Start() => Changed();

    private void Update()
    {
        if (_failed) { _failed = false; _sendAt = Time.unscaledTime + 10f; } // try again
        if (_sendAt == 0f || Time.unscaledTime < _sendAt) return;
        var settings = ServerSettings.Loaded; // don't ask for them here: too early in the game's start
        if (settings == null) return;
        _sendAt = 0f;
        if (!settings.AllowClientTestSettings) return;

        var json = "{\"value\":" + settings.Recharge.ToString(CultureInfo.InvariantCulture) + "}";
        Task.Run(async () =>
        {
            try
            {
                var reply = await RequestHandler.PostJsonAsync("/batteriesrecharged/debug/rechargespeed", json);
                Plugin.Verbose($"Recharge speed {json}: server says {reply}");
            }
            catch (Exception e)
            {
                if (ServerSettings.CheckServerMissing(e)) return;
                Plugin.Log.LogWarning($"Recharge speed: couldn't reach the server: {e.Message}");
                _failed = true;
            }
        });
    }
}

/// <summary>
/// TEST TOOL: a small text box on the screen with every powered device you wear or carry in a weapon slot: its batteries
/// with their charge, its switch, whether it has power, and whether it is in use (draining, in raid).
/// The text is worked out four times a second; the frames in between only draw it. Switched off, it costs nothing.
/// </summary>
public class StatusOverlay : MonoBehaviour
{
    public StatusOverlay(IntPtr pointer) : base(pointer) { }

    private const float RefreshSeconds = 0.25f;

    private static StatusOverlay _instance;
    private float _next;
    private string _text = "";
    private bool _measure;
    private GUIContent _content;
    private GUIStyle _style;
    private Rect _box, _label;

    /// <summary>The F12 setting changed: a disabled component gets no Update and no OnGUI.</summary>
    internal static void Apply()
    {
        if (_instance != null) _instance.enabled = Plugin.StatusOverlayOn.Value;
    }

    private void Awake()
    {
        _instance = this;
        useGUILayout = false; // we place the text ourselves: no layout pass each frame
        Apply();
    }

    private void Update()
    {
        if (Time.unscaledTime < _next) return;
        _next = Time.unscaledTime + RefreshSeconds;
        string text;
        try { text = Build(); }
        catch (Exception e) { text = $"BatteriesRecharged status: {e.Message}"; }
        if (text == _text) return;
        _text = text;
        _measure = true;
    }

    private void OnGUI()
    {
        if (_text.Length == 0 || Event.current.type != EventType.Repaint) return;
        try
        {
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { richText = true, wordWrap = false };
                _content = new GUIContent();
                _measure = true;
            }
            if (_measure)
            {
                _measure = false;
                _style.fontSize = Mathf.Max(11, Mathf.RoundToInt(Screen.height / 1080f * 14f));
                _content.text = _text;
                var size = _style.CalcSize(_content);
                _label = new Rect(18f, Screen.height * 0.12f, size.x, size.y);
                _box = new Rect(_label.x - 8f, _label.y - 6f, size.x + 16f, size.y + 12f);
            }
            GUI.Box(_box, GUIContent.none);
            GUI.Label(_label, _content, _style);
        }
        catch (Exception e)
        {
            enabled = false;
            Plugin.Log.LogError($"Status overlay stopped: {e}");
        }
    }

    private static string Build()
    {
        var settings = ServerSettings.Loaded ?? (Multimeter.MenuController != null ? ServerSettings.Get() : null); // not before the menu is there
        if (settings == null || !settings.AllowClientTestSettings) return "";

        // In raid: your character. Otherwise the gear in the menu (in the hideout your character only has a copy of it).
        var world = Singleton<GameWorld>.Instance;
        var player = world?.MainPlayer;
        var inRaid = player != null && !(world is HideoutGameWorld);
        var inventory = inRaid ? player.Inventory : Multimeter.MenuController?.Inventory ?? player?.Inventory;
        if (inventory?.Equipment == null) return "";

        var hands = player?.HandsController?.Item;
        var text = new StringBuilder("<b>BatteriesRecharged</b>  drain x").Append(settings.Drain.ToString("0.##"))
            .Append(inRaid ? "" : " (only in raid)").Append("  recharge x").Append(settings.Recharge.ToString("0.##"));
        var found = false;
        foreach (var slotName in BatteryDrainer.WornSlots.Concat(BatteryDrainer.WeaponSlots))
        {
            var root = inventory.Equipment.GetSlot(slotName)?.ContainedItem;
            if (root == null) continue;
            var onWeapon = BatteryDrainer.WeaponSlots.Contains(slotName);
            var inHands = hands != null && hands.Id.ToString() == root.Id.ToString();
            foreach (var device in root.GetAllItems())
            {
                if (!settings.Devices.TryGetValue(device.TemplateId.ToString(), out var info)) continue;
                var slots = Power.CellSlots(device);
                if (slots.Count == 0) continue;
                found = true;

                var cells = Cells(device);
                var position = PowerState.SwitchPosition(device);
                var powered = Power.IsPowered(device);
                var state = DeviceCondition.IsBroken(device) ? "<color=#ff7070>BROKEN</color>"
                    : powered ? "<color=#80e080>POWERED</color>" : "<color=#ff7070>NO POWER</color>";
                var inUse = powered && BatteryDrainer.IsOn(device, info.Category, onWeapon, inHands);
                text.Append('\n').Append(device.ShortName.Localized()).Append(":  ").Append(cells)
                    .Append("  |  ").Append(position == null ? "no switch" : position.Value ? "ON" : "OFF")
                    .Append("  |  ").Append(state)
                    .Append(inUse ? inRaid ? "  |  draining" : "  |  in use" : "");
            }
        }
        if (!found) text.Append("\nno powered devices equipped");
        if (inRaid)
            foreach (var device in DroppedLights.Devices)
                text.Append("\non the ground: ").Append(device.ShortName.Localized()).Append(":  ").Append(Cells(device))
                    .Append(DeviceCondition.IsBroken(device) ? "  |  <color=#ff7070>BROKEN</color>" : "  |  ON  |  draining");
        return text.ToString();
    }

    private static string Cells(Item device) => string.Join(" + ", Power.CellSlots(device).Select(s =>
    {
        var cell = s.ContainedItem;
        var charge = cell?.GetItemComponent<ResourceComponent>();
        return cell == null ? "<color=#ff7070>no battery</color>"
            : $"{cell.ShortName.Localized()} {(charge == null || charge.MaxResource <= 0f ? "?" : (charge.Value / charge.MaxResource * 100f).ToString("0.0"))}%";
    }));
}
