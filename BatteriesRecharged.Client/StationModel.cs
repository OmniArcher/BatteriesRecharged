using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT.Hideout;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Puts our own station model (Station_L0..L3 from the bundle) into the Charging Station's scene object.
///
/// The scene object is a copy of the Intelligence Center (ChargingStationScenePatch). Its level objects
/// (HideoutArea.AreaLevels, one per level: 0 = not built) keep working as before: the game switches the current
/// level on and the others off. We only change what you see and touch:
/// - the copy's own renderers stop drawing (forceRenderingOff: the game never sets it back), its lights light
///   nothing, its sounds are muted, and its solid colliders are switched off (the interaction triggers stay);
/// - each level object gets our model for that level, a box collider around it, and its highlight outline.
/// </summary>
internal static class StationModel
{
    public static void Attach(HideoutArea area)
    {
        if (ModelBundle.GetPrefab("Station_L0") == null) return;
        var root = area.transform;
        var layer = HideOriginal(root, out var colliderLayer);

        var levels = area.AreaLevels;
        for (var i = 0; i < levels.Length; i++)
        {
            var level = levels[i];
            var model = ModelBundle.Spawn($"Station_L{Mathf.Min(i, 3)}", level.transform);
            if (model == null) continue;
            // At the area's own origin, so the F12 placement (which moves the whole copy) moves the model too.
            model.transform.SetPositionAndRotation(root.position, root.rotation);
            ModelBundle.SetLayer(model.transform, layer);
            AddCollider(model, colliderLayer);
            level.HighlightTransform = model.transform;
            model.AddComponent<StationVisuals>();
        }
        Plugin.Verbose($"Charging Station: own model put on {levels.Length} levels.");
        foreach (var c in root.GetComponentsInChildren<Collider>(true).Where(c => c.GetComponentInParent<InteractableObject>() != null))
            Plugin.Verbose($"Charging Station: interaction collider '{c.name}' local centre {root.InverseTransformPoint(c.bounds.center)}, size {c.bounds.size} (our table is about 1.0 x 0.9 x 0.6 m).");
    }

    /// <summary>Hides everything the copy brought from the Intelligence Center. Returns the layer its models used.</summary>
    private static int HideOriginal(Transform root, out int colliderLayer)
    {
        var layer = root.gameObject.layer;
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        var meshRenderer = renderers.FirstOrDefault(r => r is MeshRenderer);
        if (meshRenderer != null) layer = meshRenderer.gameObject.layer;
        foreach (var r in renderers) r.forceRenderingOff = true;

        foreach (var light in root.GetComponentsInChildren<Light>(true))
        {
            light.cullingMask = 0;
            light.shadows = LightShadows.None;
        }
        foreach (var audio in root.GetComponentsInChildren<AudioSource>(true)) audio.mute = true;

        colliderLayer = layer;
        var solid = 0;
        foreach (var c in root.GetComponentsInChildren<Collider>(true))
        {
            if (c.isTrigger || c.GetComponentInParent<InteractableObject>() != null) continue;
            if (solid++ == 0) colliderLayer = c.gameObject.layer;
            c.enabled = false;
        }
        Plugin.Verbose($"Charging Station: hid the copy's {renderers.Length} renderers, {solid} solid colliders " +
                       $"(model layer {LayerMask.LayerToName(layer)}, collider layer {LayerMask.LayerToName(colliderLayer)}).");
        return layer;
    }

    /// <summary>One box around the table and what's on it, so you can't walk through it.</summary>
    private static void AddCollider(GameObject model, int layer)
    {
        var renderers = model.GetComponentsInChildren<Renderer>(true);
        if (renderers.Length == 0) return;
        var t = model.transform;
        var bounds = new Bounds();
        var first = true;
        foreach (var r in renderers)
        {
            if (r is not MeshRenderer mr || mr.GetComponent<MeshFilter>()?.sharedMesh == null) continue;
            var mesh = mr.GetComponent<MeshFilter>().sharedMesh.bounds;
            foreach (var corner in Corners(mesh))
            {
                var p = t.InverseTransformPoint(r.transform.TransformPoint(corner));
                if (first) { bounds = new Bounds(p, Vector3.zero); first = false; }
                else bounds.Encapsulate(p);
            }
        }
        var holder = new GameObject("BR_Collider") { layer = layer };
        holder.transform.SetParent(t, false);
        var box = holder.AddComponent<BoxCollider>();
        box.center = bounds.center;
        box.size = bounds.size;
    }

    internal static IEnumerable<Vector3> Corners(Bounds b)
    {
        for (var i = 0; i < 8; i++)
            yield return new Vector3(i % 2 == 0 ? b.min.x : b.max.x, i / 2 % 2 == 0 ? b.min.y : b.max.y,
                i / 4 == 0 ? b.min.z : b.max.z);
    }
}

/// <summary>
/// The live parts of one level's station model, updated twice a second while that level is shown:
/// - the desk lamp's light and the glow of the bulb and screens: on while the hideout generator runs;
/// - a battery model in each charger bay that holds a battery (the bay's "Bay_n" marker);
/// - each bay's LED ("LED_n"): off when the bay is empty or the generator is off, red while charging, green when full.
/// The batteries and their charge come from ChargingStationBehaviour.UsingItems (the bays of the station menu).
/// </summary>
internal class StationVisuals : MonoBehaviour
{
    private static readonly Color Red = new(1f, 0.12f, 0.06f);
    private static readonly Color Green = new(0.15f, 1f, 0.2f);
    private const float SlotFloor = 0.0075f; // the Bay marker is this far above the bottom of the slot

    private class Bay
    {
        public Transform Marker;
        public Material Led;
        public GameObject Battery;
        public string BatteryId;
        public int LedState = -1; // 0 off, 1 red, 2 green
    }

    private Light _light;
    private readonly List<Material> _glowing = new();
    private readonly Dictionary<int, Bay> _bays = new();
    private ChargingStationBehaviour _behaviour;
    private float _next;
    private bool? _powered;

    /// <summary>
    /// Some hideout UI (the clickable area icon) reads the station's position later than we place it, and keeps
    /// its own stale copy from where the Intelligence Center originally was. Keep re-applying our placement for a
    /// few seconds after the model appears, in case that UI (re)reads the position again during that window.
    /// </summary>
    private float _placementRetryUntil;

    private void Awake()
    {
        _placementRetryUntil = Time.time + 5f;
        var all = GetComponentsInChildren<Transform>(true);
        var marker = all.FirstOrDefault(t => t.name == "LampLight");
        if (marker != null)
        {
            var holder = new GameObject("BR_LampLight");
            holder.transform.SetParent(marker, false);
            // Down onto the table, tilted a little to the front.
            holder.transform.rotation = transform.rotation * Quaternion.LookRotation(new Vector3(0f, -1f, 0.15f), Vector3.forward);
            _light = holder.AddComponent<Light>();
            _light.type = LightType.Spot;
            _light.spotAngle = 85f;
            _light.range = 2.2f;
            _light.intensity = 1.6f;
            _light.color = new Color(1f, 0.82f, 0.58f);
            _light.shadows = LightShadows.Soft;
            _light.enabled = false;
        }

        foreach (var t in all)
        {
            var bay = BayNumber(t.name, "_Bay_");
            if (bay > 0) GetBay(bay).Marker = t;
        }
        foreach (var r in GetComponentsInChildren<Renderer>(true))
        {
            if (!r.sharedMaterials.Any(m => m != null && m.HasProperty("_EmissionVisibility"))) continue;
            var led = BayNumber(r.name, "_LED_");
            foreach (var m in r.materials) // own copies, so the other levels' models aren't touched
            {
                if (!m.HasProperty("_EmissionVisibility")) continue;
                if (led > 0) GetBay(led).Led = m;
                else _glowing.Add(m);
            }
        }
        foreach (var bay in _bays.Values) bay.Led?.SetFloat("_EmissionVisibility", 0f);
    }

    private Bay GetBay(int n) => _bays.TryGetValue(n, out var bay) ? bay : _bays[n] = new Bay();

    /// <summary>"L2_ChargerB_Bay_3" -> 3 for "_Bay_"; 0 if the name doesn't have it.</summary>
    private static int BayNumber(string name, string tag)
    {
        var i = name.LastIndexOf(tag, System.StringComparison.Ordinal);
        return i >= 0 && int.TryParse(name.Substring(i + tag.Length), out var n) ? n : 0;
    }

    private void Update()
    {
        if (Time.time < _placementRetryUntil) Patches.ChargingStationScenePatch.ApplyPlacement();
        if (Time.time < _next) return;
        _next = Time.time + 0.5f;
        var powered = Singleton<HideoutRepresentation>.Instance?.EnergyController?.IsEnergyGenerationOn == true;
        if (_powered != powered)
        {
            _powered = powered;
            if (_light != null) _light.enabled = powered;
            foreach (var m in _glowing) m.SetFloat("_EmissionVisibility", powered ? 1f : 0f);
            Plugin.Verbose($"Charging Station: lamp {(powered ? "on" : "off")} (generator {(powered ? "running" : "off")}).");
        }

        _behaviour ??= GetComponentInParent<HideoutArea>()?.Data?.Template?.AreaBehaviour as ChargingStationBehaviour;
        var items = _behaviour?.UsingItems;
        foreach (var pair in _bays)
        {
            var item = items != null && pair.Key - 1 < items.Length ? items[pair.Key - 1] : null;
            ShowBattery(pair.Key, pair.Value, item);
            SetLed(pair.Value, LedState(item, powered));
        }
    }

    private static int LedState(Item item, bool powered)
    {
        if (item == null || !powered) return 0;
        var charge = item.GetItemComponent<ResourceComponent>();
        return charge != null && charge.Value < charge.MaxResource - 0.01f ? 1 : 2;
    }

    private static void SetLed(Bay bay, int state)
    {
        if (bay.Led == null || bay.LedState == state) return;
        bay.LedState = state;
        bay.Led.SetFloat("_EmissionVisibility", state == 0 ? 0f : 1f);
        if (state > 0)
        {
            bay.Led.SetColor("_EmissiveColor", state == 1 ? Red : Green);
            if (bay.Led.HasProperty("_Color")) bay.Led.SetColor("_Color", state == 1 ? Red : Green);
        }
        else if (bay.Led.HasProperty("_Color")) bay.Led.SetColor("_Color", new Color(0.35f, 0.33f, 0.32f));
    }

    private static void ShowBattery(int number, Bay bay, Item item)
    {
        var id = item?.Id.ToString();
        if (bay.BatteryId == id) return;
        bay.BatteryId = id;
        if (bay.Battery != null) Destroy(bay.Battery);
        bay.Battery = null;
        if (item == null || bay.Marker == null) return;
        if (!Patches.ItemModelPatch.Models.TryGetValue(item.TemplateId.ToString(), out var prefab)) return;
        var battery = ModelBundle.Spawn(prefab, bay.Marker);
        if (battery == null) return;
        // Our cells lie along local Z and are centred on their axis: lay it in the slot, on the slot's floor.
        var size = Vector3.zero;
        var centre = Vector3.zero;
        var mesh = battery.GetComponentInChildren<MeshFilter>()?.sharedMesh;
        if (mesh != null) { size = mesh.bounds.size; centre = mesh.bounds.center; }
        battery.transform.localRotation = Quaternion.identity;
        battery.transform.localPosition = new Vector3(0f, size.y / 2f - SlotFloor, 0f) - centre;
        bay.Battery = battery;
        Plugin.Verbose($"Charging Station: bay {number} shows {prefab}.");
    }
}
