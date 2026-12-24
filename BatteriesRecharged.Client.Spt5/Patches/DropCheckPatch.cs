using System;
using System.Collections;
using System.Reflection;
using Comfort.Common;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Grid = EFT.InventoryLogic.Grid;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Right-click "Drop-check" on a loose battery, only with "Realistic battery charge" on (F12). The old trick: drop a
/// battery and listen. A full one lands with a dull thud, a flat one clatters and bounces. It tells you roughly how
/// much charge is left, never the number.
/// Nothing moves: it only plays a sound that you alone hear, so it is safe with Fika.
/// </summary>
public class DropCheckPatch : ModulePatch
{
    private const string InteractionKey = "DROP-CHECK";

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ItemUiContext), nameof(ItemUiContext.GetItemContextInteractions));

    [PatchPostfix]
    public static void Postfix(ItemContext itemContext, ContextInteractions<EItemInfoButton> __result)
    {
        try
        {
            if (!Plugin.RealisticCharge.Value || __result == null) return;
            var item = itemContext?.Item;
            if (!BatteryChargeDisplay.IsBattery(item) || !(item.CurrentAddress?.Container is Grid)) return; // loose ones only
            var charge = item.GetItemComponent<ResourceComponent>();
            if (charge == null || charge.MaxResource <= 0f || __result._dynamicInteractions.ContainsKey(InteractionKey)) return;

            __result.AddDynamicInteraction("batteriesrecharged_drop_check", InteractionKey,
                new Action(() => DropCheck.Play(charge.Value / charge.MaxResource)));
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"Drop-check menu: {e}");
        }
    }
}

/// <summary>Plays the drop-check sound: the game's own item drop clips, on our own source so that we can change the pitch.</summary>
public class DropCheck : MonoBehaviour
{
    public DropCheck(IntPtr pointer) : base(pointer) { }

    private const float Cooldown = 1.5f;
    private const string Dull = "generic", Metal = "smallmetal";

    /// <summary>One landing or bounce: seconds after the one before, which clip, and how loud.</summary>
    private readonly struct Hit
    {
        public readonly float Delay, Volume;
        public readonly string Group;
        public Hit(float delay, string group, float volume) { Delay = delay; Group = group; Volume = volume; }
    }

    private static readonly Hit[] Full = { new(0f, Dull, 1f) };
    private static readonly Hit[] Half = { new(0f, Dull, 0.9f), new(0.22f, Metal, 0.35f) };
    private static readonly Hit[] Flat = { new(0f, Metal, 1f), new(0.2f, Metal, 0.7f), new(0.14f, Metal, 0.5f), new(0.09f, Metal, 0.35f), new(0.06f, Metal, 0.25f) };

    private static DropCheck _instance;
    private static float _readyAt;
    private AudioSource _source;

    /// <param name="charge">0 to 1.</param>
    public static void Play(float charge)
    {
        try
        {
            if (Time.unscaledTime < _readyAt) return;
            _readyAt = Time.unscaledTime + Cooldown;

            if (_instance == null)
            {
                var host = new GameObject("BatteriesRechargedDropCheck");
                DontDestroyOnLoad(host);
                _instance = host.AddComponent<DropCheck>();
                _instance._source = host.AddComponent<AudioSource>();
                _instance._source.spatialBlend = 0f; // an inventory sound, not placed in the world
                _instance._source.playOnAwake = false;
            }

            var (hits, pitch) = charge > 0.66f ? (Full, 0.7f) : charge >= 0.33f ? (Half, 0.95f) : (Flat, 1.25f);
            _instance.StopAllCoroutines();
            _instance.StartCoroutine(_instance.Run(hits, pitch));
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Drop-check sound failed: {e.Message}");
        }
    }

    private IEnumerator Run(Hit[] hits, float pitch)
    {
        var sounds = Singleton<GUISounds>.Instance;
        if (sounds == null) yield break;
        _source.outputAudioMixerGroup = sounds.GetCommonSoundsMixerGroup();
        _source.pitch = pitch * UnityEngine.Random.Range(0.96f, 1.04f);
        foreach (var hit in hits)
        {
            if (hit.Delay > 0f) yield return new WaitForSecondsRealtime(hit.Delay);
            var clip = sounds.GetItemClip(hit.Group, EInventorySoundType.drop) ?? sounds.GetItemClip(Dull, EInventorySoundType.drop);
            if (clip == null)
            {
                Plugin.Log.LogWarning($"Drop-check: no drop sound for '{hit.Group}'.");
                yield break;
            }
            Plugin.Verbose($"Drop-check hit: {clip.name}, pitch {_source.pitch:0.00}, volume {hit.Volume:0.00}.");
            _source.PlayOneShot(clip, hit.Volume * sounds.GetCommonSoundsVolume());
        }
    }
}
