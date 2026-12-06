using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Networking;

namespace BatteriesRecharged.Client;

/// <summary>
/// Lights and lasers get dimmer when their battery is low, and flicker just before it's empty (the numbers are in
/// BatteriesRechargedApi). On your screen: your helmet's lights and those on the weapon in your hands, and in Fika
/// also the other human players' lights (their charge is simulated by OtherPlayers). Also bots' lights and switched-on
/// lights on the ground near you (NearbyMeters): they use their item's own battery and condition.
///
/// The other low battery signs are elsewhere: goggles' noise (LowBatteryGoggles), the headset's beep (LowBatteryBeep)
/// and the blinking battery in thermal scopes (ScopeBatteryBar).
/// </summary>
public class LowBatteryEffects : MonoBehaviour
{
    private const float RescanSeconds = 1f;
    private const float LowestRange = 0.25f; // the part of its range a beam keeps as the brightness nears 0
    private const float ReportSeconds = 2f;  // "Debug logging": how often a dimmed light is written to the log
    private const float NearbyMeters = 75f;  // bots' and dropped lights farther away are left alone

    /// <summary>Every light model the game has drawn (DeadLightBeamPatch). Models are pooled, so the set stays small.</summary>
    private static readonly HashSet<TacticalComboVisualController> _seen = new HashSet<TacticalComboVisualController>();

    internal static void Seen(TacticalComboVisualController controller)
    {
        if (controller != null) _seen.Add(controller);
    }

    private static readonly AccessTools.FieldRef<Player, IEnumerable<TacticalComboVisualController>> HelmetLights =
        AccessTools.FieldRefAccess<Player, IEnumerable<TacticalComboVisualController>>("_helmetLightControllers");

    private class Beam
    {
        public TacticalComboVisualController Controller;
        public Light[] Lights;
        public LaserBeam[] Lasers;
        public bool OtherPlayer; // another player's light: see OtherPlayers.Brightness
        public bool Nearby;      // a bot's light or one on the ground (for the log only)
    }

    /// <summary>A brightness we've changed: what it was, and what we made it.</summary>
    private struct Dimmed
    {
        public float Normal, Ours;
    }

    private readonly List<Beam> _beams = new List<Beam>();
    private readonly Dictionary<Light, Dimmed> _lights = new Dictionary<Light, Dimmed>();
    private readonly Dictionary<LaserBeam, Dimmed> _lasers = new Dictionary<LaserBeam, Dimmed>();
    private readonly Dictionary<Light, Dimmed> _ranges = new Dictionary<Light, Dimmed>();
    private Light _reported; // check this light again when the camera draws
    private float _reportTimer;
    private Item _hands;
    private float _rescanTimer;
    private bool _failed;
    private string _lastSummary = "";

    private void OnEnable() => Camera.onPreCull += ReportAtDraw;

    private void OnDisable() => Camera.onPreCull -= ReportAtDraw;

    /// <summary>"Debug logging": the values the camera really draws with, to show if something changes them after us.</summary>
    private void ReportAtDraw(Camera camera)
    {
        if (_reported == null || camera != Camera.main) return;
        Plugin.Verbose($"Low battery light '{_reported.name}' at draw: intensity {_reported.intensity:0.##}, range {_reported.range:0.#}.");
        _reported = null;
    }

    private void LateUpdate()
    {
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null)
            {
                if (_beams.Count > 0) Rescan(null);
                return;
            }

            _rescanTimer += Time.deltaTime;
            if (_rescanTimer >= RescanSeconds || player.HandsController?.Item != _hands) Rescan(player);

            _reportTimer += Time.deltaTime;
            var report = _reportTimer >= ReportSeconds;
            if (report) _reportTimer = 0f;

            foreach (var beam in _beams)
            {
                if (beam.Controller == null) continue; // destroyed
                var light = beam.Controller.LightMod;
                var brightness = light == null || !light.IsActive || BatteriesRechargedApi.LightsHandledByOtherMod
                    ? 1f
                    : beam.OtherPlayer ? OtherPlayers.Brightness(light.Item) : BatteriesRechargedApi.GetBrightness(light.Item);
                // A shorter beam too: on a very bright light (Better Flashlights) less intensity alone hardly shows.
                var reach = brightness >= 1f ? 1f : Mathf.Lerp(LowestRange, 1f, brightness);
                foreach (var l in beam.Lights)
                {
                    if (l == null) continue;
                    float intensity = l.intensity, range = l.range;
                    l.intensity = Apply(_lights, l, intensity, brightness);
                    l.range = Apply(_ranges, l, range, reach);
                    if (!report || brightness >= 1f || !l.isActiveAndEnabled) continue;
                    Plugin.Verbose($"Low battery light '{l.name}' of {light.Item.ShortName.Localized()} at {BatteriesRechargedApi.GetBatteryPercent(light.Item):0.#}%: " +
                                   (DeviceCondition.HasCondition(light.Item)
                               ? $"condition {DeviceCondition.Condition(light.Item):P0}, contact {DeviceCondition.Contact(light.Item, BatteriesRechargedApi.Seed(light.Item), BatteriesRechargedApi.SharedTime):0.##}, "
                               : "") +
                           $"brightness {brightness:0.##}, intensity {intensity:0.##} -> {l.intensity:0.##}, range {range:0.#} -> {l.range:0.#}.");
                    _reported = l;
                }
                foreach (var l in beam.Lasers)
                    if (l != null) l.IntensityFactor = Apply(_lasers, l, l.IntensityFactor, brightness);
            }
        }
        catch (Exception e)
        {
            if (!_failed) Plugin.Log.LogError($"Low battery lights error: {e}"); // once: this runs every frame
            _failed = true;
        }
    }

    /// <summary>Finds your lights again, and puts back the brightness of those that aren't yours any more.</summary>
    private void Rescan(Player player)
    {
        _rescanTimer = 0f;
        _hands = player?.HandsController?.Item;
        _beams.Clear();
        if (player != null)
        {
            // Yours: helmet lights, and the first-person weapon (built under the hands controller's own object).
            AddBeams(HelmetLights(player), player.HandsController?.ControllerGameObject, null, otherPlayer: false);
            // Fika: the other human players' lights, as you see them (their whole body, and their hands object).
            foreach (var other in OtherPlayers.Humans(Singleton<GameWorld>.Instance))
                AddBeams(HelmetLights(other), other.HandsController?.ControllerGameObject, other.gameObject, otherPlayer: true);
            // Bots' lights and lights on the ground: every other switched-on light near you. Their item has its own
            // battery and condition, so no simulation is needed.
            _seen.RemoveWhere(c => c == null);
            var here = player.Position;
            AddBeams(_seen.Where(c => c.gameObject.activeInHierarchy && c.LightMod != null && c.LightMod.IsActive
                                      && (c.transform.position - here).sqrMagnitude <= NearbyMeters * NearbyMeters),
                     null, null, otherPlayer: false, nearby: true);
        }

        // Log the list when it changes, so a mix-up between devices shows in LogOutput.log.
        var summary = string.Join("; ", _beams.Select(b =>
            $"{(b.OtherPlayer ? "other player's " : b.Nearby ? "nearby " : "")}{b.Controller.LightMod?.Item?.ShortName.Localized() ?? "?"} ({b.Controller.name}): " +
            $"{b.Lights.Length} lights, {b.Lasers.Length} lasers" +
            (DeviceCondition.HasCondition(b.Controller.LightMod?.Item) ? $", condition {DeviceCondition.Condition(b.Controller.LightMod.Item):P0}" : "")));
        if (summary != _lastSummary)
        {
            _lastSummary = summary;
            if (summary.Length > 0) Plugin.Verbose($"Low battery lights: {summary}");
        }

        foreach (var l in _lights.Keys.Where(l => l == null || !_beams.Any(b => b.Lights.Contains(l))).ToList())
        {
            if (l != null) l.intensity = Apply(_lights, l, l.intensity, 1f);
            else _lights.Remove(l);
        }
        foreach (var l in _ranges.Keys.Where(l => l == null || !_beams.Any(b => b.Lights.Contains(l))).ToList())
        {
            if (l != null) l.range = Apply(_ranges, l, l.range, 1f);
            else _ranges.Remove(l);
        }
        foreach (var l in _lasers.Keys.Where(l => l == null || !_beams.Any(b => b.Lasers.Contains(l))).ToList())
        {
            if (l != null) l.IntensityFactor = Apply(_lasers, l, l.IntensityFactor, 1f);
            else _lasers.Remove(l);
        }
    }

    /// <summary>Adds a beam for every light controller found in these places (each controller once).</summary>
    private void AddBeams(IEnumerable<TacticalComboVisualController> helmet, GameObject handsObject, GameObject body, bool otherPlayer, bool nearby = false)
    {
        var controllers = new List<TacticalComboVisualController>(helmet ?? Enumerable.Empty<TacticalComboVisualController>());
        if (handsObject != null) controllers.AddRange(handsObject.GetComponentsInChildren<TacticalComboVisualController>(includeInactive: true));
        if (body != null) controllers.AddRange(body.GetComponentsInChildren<TacticalComboVisualController>(includeInactive: true));
        foreach (var controller in controllers.Where(c => c != null).Distinct())
        {
            if (_beams.Any(b => b.Controller == controller)) continue;
            // Only the lights that belong to THIS device: a device can be mounted inside another device's model
            // (for example on its rail), and then GetComponentsInChildren also finds the other device's lights.
            bool Own(Component c) => c.GetComponentInParent<TacticalComboVisualController>(true) == controller;
            _beams.Add(new Beam
            {
                Controller = controller,
                // A laser sets the brightness of its own dot's light every frame, from its IntensityFactor.
                Lights = controller.GetComponentsInChildren<Light>(includeInactive: true).Where(l => l.name != "laserBeamLight" && Own(l)).ToArray(),
                Lasers = controller.GetComponentsInChildren<LaserBeam>(includeInactive: true).Where(Own).ToArray(),
                OtherPlayer = otherPlayer,
                Nearby = nearby,
            });
        }
    }

    /// <summary>The brightness to set now. If something else changed it since our last time, that's the new normal.</summary>
    private static float Apply<T>(Dictionary<T, Dimmed> known, T key, float current, float brightness)
    {
        var dimmed = known.TryGetValue(key, out var d);
        var normal = dimmed && Mathf.Approximately(current, d.Ours) ? d.Normal : current;
        if (brightness >= 1f)
        {
            if (dimmed) known.Remove(key);
            return normal;
        }
        var ours = normal * brightness;
        known[key] = new Dimmed { Normal = normal, Ours = ours };
        return ours;
    }
}

/// <summary>Your active headset beeps when its battery is low.</summary>
public static class LowBatteryBeep
{
    private const float LowEverySeconds = 60f, CriticalEverySeconds = 20f;

    private static AudioClip _clip;
    private static float _wait;
    private static string _lastState;

    /// <summary>Called once a second in raid.</summary>
    public static void Tick(Player player, float seconds)
    {
        CustomClip(); // load the "iykyk" sound early, so it's ready for the first beep
        var headset = Patches.Headset.Find(player);
        var percent = headset == null ? -1f : BatteriesRechargedApi.GetBatteryPercent(headset);
        var working = headset != null && PowerSwitch.IsWorking(headset);

        // Verbose log: why it beeps or not, once per change.
        var state = headset == null ? "no headset found"
            : !Plugin.LowBatteryBeepOn.Value ? "beep switched off in F12"
            : !working ? $"{headset.ShortName.Localized()} not working (dead or switched off)"
            : percent >= BatteriesRechargedApi.LowPercent ? $"{headset.ShortName.Localized()} not low"
            : $"{headset.ShortName.Localized()} low, beeping";
        if (state != _lastState)
        {
            _lastState = state;
            Plugin.Verbose($"Headset beep: {state} ({percent:0.#}%).");
        }

        if (!Plugin.LowBatteryBeepOn.Value || percent <= 0f || percent >= BatteriesRechargedApi.LowPercent || !working)
        {
            _wait = 0f; // so the first beep comes as soon as it's low
            return;
        }
        _wait -= seconds;
        var every = percent < BatteriesRechargedApi.CriticalPercent ? CriticalEverySeconds : LowEverySeconds;
        if (_wait > every) _wait = every; // it became critical while waiting for the next "low" beep
        if (_wait > 0f) return;
        _wait = every;
        var audio = Singleton<BetterAudio>.Instance;
        if (audio == null)
        {
            Plugin.Verbose("Headset beep: no audio system yet.");
            _wait = 0f; // try again next second
            return;
        }
        var custom = CustomClip();
        audio.PlayNonspatial(custom ?? Clip, BetterAudio.AudioSourceGroupType.Nonspatial, 0f, Plugin.LowBatteryBeepVolume.Value);
        Plugin.Verbose($"Headset beep played ({(custom != null ? "beep2.mp3" : "default")}, {percent:0.#}%, volume {Plugin.LowBatteryBeepVolume.Value:0.##}).");
    }

    // ---------------------------------------------------------------- "iykyk": a sound file instead of our beep

    private static UnityWebRequest _request;
    private static AudioClip _customClip;
    private static bool _customFailed;

    private static string CustomPath =>
        Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? "", "beep2.mp3"); // ships with the mod

    /// <summary>Forget the loaded file, so it's loaded again (the F12 setting changed).</summary>
    public static void ResetCustomClip()
    {
        _request?.Dispose();
        _request = null;
        _customClip = null;
        _customFailed = false;
    }

    /// <summary>
    /// The beep2.mp3 sound when "iykyk" is on and the file has loaded; otherwise null (then our own beep plays).
    /// Loading takes a moment, so this starts it at once and is asked again each second.
    /// </summary>
    private static AudioClip CustomClip()
    {
        if (Plugin.Iykyk?.Value != true || _customFailed) return null;
        if (_customClip != null) return _customClip;
        try
        {
            if (_request == null)
            {
                var path = CustomPath;
                if (!File.Exists(path))
                {
                    _customFailed = true;
                    Plugin.Log.LogWarning($"iykyk: {path} not found, using the normal beep.");
                    return null;
                }
                _request = UnityWebRequestMultimedia.GetAudioClip(new Uri(path).AbsoluteUri, AudioType.MPEG);
                _request.SendWebRequest();
                return null;
            }
            if (!_request.isDone) return null;
            if (_request.result != UnityWebRequest.Result.Success)
            {
                _customFailed = true;
                Plugin.Log.LogWarning($"iykyk: couldn't load beep2.mp3 ({_request.error}), using the normal beep.");
            }
            else
            {
                _customClip = DownloadHandlerAudioClip.GetContent(_request);
                _customClip.name = "BatteriesRecharged_iykyk";
                _customClip.hideFlags = HideFlags.DontUnloadUnusedAsset;
                Plugin.Verbose($"iykyk: loaded beep2.mp3 ({_customClip.length:0.##} s).");
            }
            _request.Dispose();
            _request = null;
        }
        catch (Exception e)
        {
            _customFailed = true;
            Plugin.Log.LogWarning($"iykyk: couldn't load beep2.mp3 ({e.Message}), using the normal beep.");
        }
        return _customClip;
    }

    /// <summary>
    /// Two short 1.2 kHz beeps, in STEREO. The first version was mono and was never heard in game, although the game
    /// reported it as played; a stereo MP3 through the same call was heard. (The game's audio treats mono sounds as
    /// 3D sounds, and this one sits exactly at your head.)
    /// </summary>
    private static AudioClip Clip
    {
        get
        {
            if (_clip != null) return _clip;
            const int rate = 44100, channels = 2;
            const float beep = 0.09f, gap = 0.07f;
            var frames = (int)(rate * (2 * beep + gap));
            var samples = new float[frames * channels]; // left and right samples take turns: L R L R ...
            for (var i = 0; i < frames; i++)
            {
                var t = (float)i / rate;
                if (t > beep) t -= beep + gap; // the second beep
                if (t < 0f || t > beep) continue; // the gap
                var fade = Mathf.Clamp01(Mathf.Min(t, beep - t) / 0.008f); // no clicks at the ends
                var value = Mathf.Sin(2f * Mathf.PI * 1200f * t) * fade * 0.9f; // loud clip; the F12 volume scales it
                samples[i * channels] = value;
                samples[i * channels + 1] = value;
            }
            _clip = AudioClip.Create("BatteriesRecharged_low", frames, channels, rate, false);
            _clip.SetData(samples, 0);
            _clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            return _clip;
        }
    }
}
