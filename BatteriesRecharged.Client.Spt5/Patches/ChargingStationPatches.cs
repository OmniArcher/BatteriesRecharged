using System.Linq;
using System.Reflection;
using EFT;
using EFT.Hideout;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Adds the Charging Station's template to the game's list of station templates.
///
/// When your profile loads, the game reads its station templates (HideoutRepresentation._areaTemplates),
/// then SetupControllers builds the data for each station from that list. We run just before that
/// (a "prefix") and add our template, so the game builds data for our station like any other.
/// </summary>
public class ChargingStationTemplatePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutRepresentation), nameof(HideoutRepresentation.SetupControllers));

    [PatchPrefix]
    public static void Prefix(HideoutRepresentation __instance)
    {
        var templates = __instance._areaTemplates;
        if (templates == null || templates.Any(t => t != null && t.Type == ChargingStation.AreaType)) return;

        var source = templates.FirstOrDefault(t => t != null && t.Type == ChargingStation.CopyFrom);
        if (source == null)
        {
            Plugin.Log.LogError($"Charging Station: couldn't find the {ChargingStation.CopyFrom} template to copy from.");
            return;
        }

        __instance._areaTemplates = new Il2CppReferenceArray<AreaTemplate>(
            templates.Append(ChargingStation.GetOrCreateTemplate(source)).ToArray());
        Plugin.Verbose("Charging Station: template added to the hideout.");
    }
}

/// <summary>
/// Adds the Charging Station's object to the 3D hideout.
///
/// When you enter the hideout, InitHideoutAreas connects each scene object to its station data.
/// Just before that, we copy the Intelligence Center's scene object, point the copy at our template,
/// and add it to the controller's list of stations.
/// For now the copy sits exactly on top of the original, so it isn't visible as a second object.
/// </summary>
public class ChargingStationScenePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(HideoutController), nameof(HideoutController.InitHideoutAreas));

    [PatchPrefix]
    public static void Prefix(HideoutController __instance, HideoutRepresentation hideout)
    {
        var areas = __instance._areas;
        if (areas == null || areas.ContainsKey(ChargingStation.AreaType)) return;

        var template = hideout._areaTemplates?.FirstOrDefault(t => t != null && t.Type == ChargingStation.AreaType);
        if (template == null)
        {
            Plugin.Log.LogError("Charging Station: no template, so it can't be added to the hideout scene.");
            return;
        }
        if (!areas.TryGetValue(ChargingStation.CopyFrom, out var source) || source == null)
        {
            Plugin.Log.LogError($"Charging Station: couldn't find the {ChargingStation.CopyFrom} scene object to copy.");
            return;
        }

        var copy = Object.Instantiate(source.gameObject, source.transform.parent);
        copy.name = $"{ChargingStation.AreaTypeNumber}_charging_station";
        var area = copy.GetComponent<HideoutArea>();
        area._areaTemplate = template;

        // The game hides every level's model when the hideout wakes up; our copy missed that, so do it here.
        foreach (var level in area.AreaLevels) level.Disable();
        StationModel.Attach(area); // our own table model on each level, instead of the Intelligence Center's
        OwnIconPoint(source, area);

        areas[ChargingStation.AreaType] = area;
        _copy = copy.transform;
        _sourcePosition = source.transform.position;
        _sourceRotation = source.transform.rotation;
        ApplyPlacement();
        Plugin.Verbose($"Charging Station: scene object '{copy.name}' added at {copy.transform.position}.");
    }

    /// <summary>
    /// The hideout menu's clickable world-space icon follows HideoutArea._areaIconPoint. Object.Instantiate only
    /// remaps references to things inside the cloned hierarchy; if that Transform isn't actually a child of the
    /// Intelligence Center's own object (e.g. a shared marker kept elsewhere in the scene), our copy's own field
    /// would still point at the Intelligence Center's original, unmoved point. Give our copy its own point instead,
    /// at the same offset from its root the original had from Intelligence Center's root.
    /// </summary>
    private static void OwnIconPoint(HideoutArea source, HideoutArea area)
    {
        var sourcePoint = source._areaIconPoint;
        if (sourcePoint == null) return;
        var localPosition = source.transform.InverseTransformPoint(sourcePoint.position);
        var localRotation = Quaternion.Inverse(source.transform.rotation) * sourcePoint.rotation;

        var point = new GameObject("BR_AreaIconPoint").transform;
        point.SetParent(area.transform, false);
        point.localPosition = localPosition;
        point.localRotation = localRotation;
        area._areaIconPoint = point;
    }

    private static Transform _copy;
    private static bool _logged;
    private static Vector3 _sourcePosition;
    private static Quaternion _sourceRotation;

    /// <summary>
    /// Moves the station by the F12 "Station placement" values: an offset from the Intelligence Center's position
    /// (in metres, world axes) and a turn around the vertical axis. Runs when the station is created and each time
    /// one of those values changes, so it moves live in the hideout.
    /// </summary>
    internal static void ApplyPlacement()
    {
        if (_copy == null) return; // not in the hideout
        var offset = new Vector3(Plugin.StationOffsetX.Value, Plugin.StationOffsetY.Value, Plugin.StationOffsetZ.Value);
        var before = _copy.position;
        _copy.position = _sourcePosition + offset;
        _copy.rotation = Quaternion.Euler(0f, Plugin.StationTurn.Value, 0f) * _sourceRotation;
        if (_logged && (before - _copy.position).sqrMagnitude < 0.0001f) return; // StationModel repeats this each frame at first
        _logged = true;
        Plugin.Verbose($"Charging Station placed at {_copy.position} (offset {offset}, turn {Plugin.StationTurn.Value:0}).");
    }
}
