using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using EFT.Visual;
using HarmonyLib;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// "Brutal Realistic": bullet hits wear the devices they hit.
/// Weapon lights, lasers and sights: Damageable Weapons finds which part of a gun a bullet hit (we only read its result).
/// Night vision and thermal goggles on a head: a head hit whose hit point is on the goggle model. This needs no other mod.
/// The wear goes into the device's Component Wear condition (RepairableComponent), which the damage effects already read.
/// The server gives lights, lasers, scopes and (Brutal Realistic) goggles that condition.
/// </summary>
internal static class HitDamage
{
    private const float ExpandMeters = 0.03f, NearMeters = 0.1f;

    /// <summary>Kinetic energy of a bullet in joules: 5.45x39 BT is about 1300, 5.56x45 about 1000, 9x19 about 520, a buckshot pellet about 300.</summary>
    internal static float Energy(float massGram, float speedSqr) => 0.5f * massGram / 1000f * speedSqr;

    /// <summary>Durability points (of 100) a hit takes: F12 "Damage from hits" x energy / 80 (a 5.45 BT hit takes about 16 points: six hits break a light).</summary>
    internal static float Loss(float energy) => (Plugin.DamageFromHits?.Value ?? 1f) * energy / 80f;

    internal static void Apply(Item device, float energy, string where)
    {
        var repairable = device?.GetItemComponent<RepairableComponent>();
        var loss = Loss(energy);
        if (repairable == null || loss <= 0f) return;
        var before = repairable.Durability;
        repairable.Durability = Mathf.Max(0f, before - loss);
        device.RaiseRefreshEvent();
        Plugin.Verbose($"Hit: {device.ShortName.Localized()} ({device.Id}) on {where} lost {loss:0.#} (now {DeviceCondition.Condition(device):P0}).");
        Plugin.FikaConditionChanged?.Invoke(device);
    }

    /// <summary>The device whose model contains the point (with a small margin), else the nearest one within 10 cm.</summary>
    internal static T Pick<T>(IEnumerable<(T Owner, Renderer[] Renderers)> candidates, Vector3 point)
    {
        var best = default(T);
        var bestDistance = float.MaxValue;
        foreach (var (owner, renderers) in candidates)
        {
            var bounds = default(Bounds);
            var any = false;
            foreach (var r in renderers)
            {
                if (r == null) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (!any) continue;
            bounds.Expand(ExpandMeters * 2f);
            var distance = bounds.Contains(point) ? 0f : Mathf.Sqrt(bounds.SqrDistance(point));
            if (distance <= NearMeters && distance < bestDistance)
            {
                best = owner;
                bestDistance = distance;
            }
        }
        return best;
    }
}

/// <summary>
/// Damageable Weapons (optional) tracks guns on players, bots and the ground, and tests each bullet against boxes
/// around their parts. After a hit on an "Attachment" box, we wear the light, laser or sight there.
/// Its types are internal, so everything is found by reflection (no reference to its DLL).
/// </summary>
internal static class DamageableWeaponsCompat
{
    internal const string Guid = "com.dmnv.damageableweapons";

    private static MethodInfo _decides, _sourceOf;
    private static FieldInfo _candTarget, _candPart, _candEnter, _gunRoot, _gunModel, _gunOwner, _gunWeapon, _modelKinds;
    private static bool _loggedFailure;

    internal static void Apply(Harmony harmony)
    {
        if (!Chainloader.PluginInfos.TryGetValue(Guid, out var info) || info.Instance == null) return;
        try
        {
            var asm = info.Instance.GetType().Assembly;
            var detector = asm.GetType("DamageableWeapons.Client.Hits.HitDetector");
            var hit = detector == null ? null : AccessTools.Method(detector, "Hit");
            var candidate = detector?.GetNestedType("Candidate", BindingFlags.NonPublic);
            var gun = asm.GetType("DamageableWeapons.Client.Targets.TrackedGun");
            var link = asm.GetType("DamageableWeapons.Client.Network.NetLink");
            _decides = link == null ? null : AccessTools.Method(link, "Decides");
            _sourceOf = detector == null ? null : AccessTools.Method(detector, "SourceOf");
            _candTarget = candidate == null ? null : AccessTools.Field(candidate, "Target");
            _candPart = candidate == null ? null : AccessTools.Field(candidate, "Part");
            _candEnter = candidate == null ? null : AccessTools.Field(candidate, "Enter");
            _gunRoot = gun == null ? null : AccessTools.Field(gun, "Root");
            _gunModel = gun == null ? null : AccessTools.Field(gun, "Model");
            _gunOwner = gun == null ? null : AccessTools.Field(gun, "Owner");
            _gunWeapon = gun == null ? null : AccessTools.Field(gun, "Weapon");
            _modelKinds = _gunModel == null ? null : AccessTools.Field(_gunModel.FieldType, "Kinds");
            if (hit == null || _decides == null || _sourceOf == null || _candTarget == null || _candPart == null || _candEnter == null ||
                _gunRoot == null || _gunModel == null || _gunOwner == null || _gunWeapon == null || _modelKinds == null)
            {
                Plugin.Log.LogWarning("Damageable Weapons: its hit code wasn't found, so hits don't wear lights and sights.");
                return;
            }
            harmony.Patch(hit, postfix: new HarmonyMethod(typeof(DamageableWeaponsCompat), nameof(Postfix)));
            Plugin.Log.LogInfo("Damageable Weapons found: with Brutal Realistic, hits wear lights, lasers and sights.");
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"Damageable Weapons: couldn't patch it: {e.Message}");
        }
    }

    // Hit(Shot shot, Vector3 from, Vector3 to, ref Candidate hit, out Vector3 point)
    private static void Postfix(object[] __args)
    {
        if (!BrutalRealisticOption.On) return;
        try
        {
            var shot = (Shot)__args[0];
            var from = (Vector3)__args[1];
            var to = (Vector3)__args[2];
            var candidate = __args[3];
            var target = _candTarget.GetValue(candidate);
            var kinds = (Array)_modelKinds.GetValue(_gunModel.GetValue(target));
            var part = (int)_candPart.GetValue(candidate);
            if (kinds == null || part < 0 || part >= kinds.Length || kinds.GetValue(part).ToString() != "Attachment") return;

            // Only the machine that decides this hit applies it (the same rule Damageable Weapons uses for gun damage).
            var owner = _gunOwner.GetValue(target) as Player;
            if (!(bool)_decides.Invoke(null, new[] { shot, _sourceOf.Invoke(null, new object[] { shot }), owner })) return;

            var root = _gunRoot.GetValue(target) as Transform;
            if (root == null) return;
            var point = from + (to - from) * (float)_candEnter.GetValue(candidate);

            var devices = new List<(Item, Renderer[])>();
            foreach (var c in root.GetComponentsInChildren<TacticalComboVisualController>(true))
            {
                var item = c.LightMod?.Item;
                if (item != null && DeviceCondition.HasCondition(item))
                    devices.Add((item, c.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<TacticalComboVisualController>(true) == c).ToArray()));
            }
            foreach (var s in root.GetComponentsInChildren<SightModVisualControllers>(true))
            {
                var item = s.SightMod?.Item;
                if (item != null && DeviceCondition.HasCondition(item))
                    devices.Add((item, s.GetComponentsInChildren<Renderer>(true).Where(r => r.GetComponentInParent<SightModVisualControllers>(true) == s).ToArray()));
            }
            var hitItem = HitDamage.Pick(devices, point);
            if (hitItem == null) return;
            var weapon = _gunWeapon.GetValue(target) as Item;
            HitDamage.Apply(hitItem, HitDamage.Energy(shot.BulletMassGram, shot.VelocitySqrMagnitude), weapon?.ShortName.Localized() ?? "a weapon");
        }
        catch (Exception e)
        {
            if (_loggedFailure) return;
            _loggedFailure = true; // once: this runs for every hit
            Plugin.Log.LogError($"Hit on a device failed: {e}");
        }
    }
}

/// <summary>
/// A head hit whose hit point is on a night vision or thermal goggle model wears those goggles. Works without
/// Damageable Weapons. ClientPlayer (you) overrides ApplyShot; every other player and bot uses the base method.
/// </summary>
internal static class GoggleHits
{
    private static readonly AccessTools.FieldRef<NightVisionDevice, NightVisionComponent> NightVisionOf =
        AccessTools.FieldRefAccess<NightVisionDevice, NightVisionComponent>("_nightVision");
    private static readonly AccessTools.FieldRef<ThermalVisionDevice, ThermalVisionComponent> ThermalVisionOf =
        AccessTools.FieldRefAccess<ThermalVisionDevice, ThermalVisionComponent>("_thermalVision");
    private static bool _loggedFailure;

    internal static void Apply(Harmony harmony)
    {
        var post = new HarmonyMethod(typeof(GoggleHits), nameof(Postfix));
        harmony.Patch(AccessTools.Method(typeof(Player), "ApplyShot"), postfix: post);
        var own = AccessTools.DeclaredMethod(typeof(ClientPlayer), "ApplyShot");
        if (own != null) harmony.Patch(own, postfix: post);
    }

    // ApplyShot(DamageInfo damageInfo, EBodyPart bodyPartType, ...)
    private static void Postfix(Player __instance, DamageInfo damageInfo, EBodyPart bodyPartType)
    {
        if (bodyPartType != EBodyPart.Head || !BrutalRealisticOption.On) return;
        try
        {
            var devices = new List<(Item, Renderer[])>();
            foreach (var view in __instance.GetComponentsInChildren<NightVisionDevice>(true))
                Add(devices, view, NightVisionOf(view)?.Item);
            foreach (var view in __instance.GetComponentsInChildren<ThermalVisionDevice>(true))
                Add(devices, view, ThermalVisionOf(view)?.Item);
            if (devices.Count == 0) return;
            var hitItem = HitDamage.Pick(devices, damageInfo.HitPoint);
            if (hitItem == null) return;

            // The model may hold a different Item object than the inventory (what a looter sees): wear the inventory one.
            var owned = __instance.Inventory?.Equipment?.GetAllItems().FirstOrDefault(i => i.Id == hitItem.Id);
            if (owned != null && !ReferenceEquals(owned, hitItem))
            {
                Plugin.Verbose($"Goggle hit: model item differs from equipment item ({hitItem.Id}).");
                hitItem = owned;
            }

            float energy;
            var factory = Singleton<ItemFactory>.Instantiated ? Singleton<ItemFactory>.Instance : null;
            if (!string.IsNullOrEmpty(damageInfo.SourceId) && factory != null &&
                factory.ItemTemplates.TryGetValue(damageInfo.SourceId, out var template) && template is AmmoTemplate ammo)
                energy = HitDamage.Energy(ammo.BulletMassGram, ammo.InitialSpeed * ammo.InitialSpeed);
            else
                energy = damageInfo.Damage * 25f; // unknown ammo (explosions, fragments)
            HitDamage.Apply(hitItem, energy, __instance.Profile?.Nickname ?? "a head");
        }
        catch (Exception e)
        {
            if (_loggedFailure) return;
            _loggedFailure = true;
            Plugin.Log.LogError($"Goggle hit failed: {e}");
        }
    }

    private static void Add(List<(Item, Renderer[])> devices, Component view, Item item)
    {
        if (item != null && DeviceCondition.HasCondition(item))
            devices.Add((item, view.GetComponentsInChildren<Renderer>(true)));
    }
}
