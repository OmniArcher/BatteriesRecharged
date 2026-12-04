using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using EFT;
using Diz.Jobs;
using EFT.CameraControl;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace BatteriesRecharged.Client.Patches;

/// <summary>
/// Gives our batteries and packs their own models.
///
/// On the server our new batteries are copies of the AA battery and our packs copies of the wallet, so the game
/// builds them from those prefabs. Every item model (on the ground, in the inspect view and for inventory icons)
/// comes from ObjectsFactory.CreateItemAsync. After it, for our items, we hide the borrowed model and show ours
/// (ItemModelSwap). The game reuses item objects from a pool keyed by the prefab, so a real AA battery can get an
/// object that showed one of ours before: then the swap is undone.
/// </summary>
public class ItemModelPatch : ModulePatch
{
    // Item template ID -> prefab in our bundle. The IDs are the server's (BatteriesRecharged.Server/ItemIds.cs).
    internal static readonly Dictionary<string, string> Models = new()
    {
        ["c6a9333ec824665bb8fea284"] = "Cell_CR123A",
        ["2ce3df847bd3dfb42dcb699a"] = "Cell_CR2032",
        ["11b5e7e0198a55a24fce9c0b"] = "Cell_AAA",
        ["9fecfae334987a86add19da4"] = "Cell_RCR123A",
        ["5095364572822821c3033f4c"] = "Cell_NiMH_AA",
        ["9977d5ed2db0e2369915f8b7"] = "Cell_NiMH_AAA",
        ["446f69514b50fb543d2cfbaf"] = "Cell_Li18650",
        ["2c3cd8c960d209a50920263e"] = "Pack_CR123A",
        ["70108fc11f472643535369c5"] = "Pack_CR2032",
        ["65552ba1469d188fbee6bb19"] = "Pack_AAA",
        ["ce6a4e1208f5ca7bd241ecae"] = "Pack_AA",
        ["ce43d814c852670fefc8583a"] = "Pack_D",
    };

    protected override MethodBase GetTargetMethod() =>
        AccessTools.Method(typeof(ObjectsFactory), nameof(ObjectsFactory.CreateItemAsync),
            new[] { typeof(Item), typeof(ECameraType), typeof(IPlayer), typeof(bool), typeof(YieldDelegate), typeof(CancellationToken) });

    [PatchPostfix]
    public static void Postfix(Item item, ref Task<GameObject> __result)
    {
        __result = AfterCreate(__result, item);
    }

    // Runs when the game's task is done (at once if it already is), on the game's main thread.
    private static async Task<GameObject> AfterCreate(Task<GameObject> create, Item item)
    {
        var go = await create;
        if (go == null) return go;
        try
        {
            var swap = go.GetComponent<ItemModelSwap>();
            if (item != null && Models.TryGetValue(item.TemplateId.ToString(), out var model))
                (swap ?? go.AddComponent<ItemModelSwap>()).Show(model);
            else if (swap != null)
                swap.Restore();
        }
        catch (System.Exception e)
        {
            Plugin.Log.LogError($"Models: swap failed for {item?.TemplateId}: {e}");
        }
        return go;
    }
}

/// <summary>
/// On a pooled item object: our model as a child, the borrowed model's renderers hidden. Our model is turned and
/// placed to fill the same box as the borrowed one (longest side on its longest side, and so on), so the game's
/// collider, inventory icon camera and inspect view still fit.
/// </summary>
internal class ItemModelSwap : MonoBehaviour
{
    private Renderer[] _originals;
    private GameObject _model;
    private string _name;

    public void Show(string name)
    {
        if (_originals == null)
            _originals = GetComponentsInChildren<Renderer>(true).ToArray();
        foreach (var r in _originals) if (r != null) r.forceRenderingOff = true;
        if (_model != null && _name == name) { _model.SetActive(true); return; }
        if (_model != null) Destroy(_model);
        _model = ModelBundle.Spawn(name, transform);
        _name = name;
        if (_model == null) { Restore(); return; }
        Fit();
        Plugin.Verbose($"Models: '{gameObject.name}' shows {name}.");
    }

    public void Restore()
    {
        if (_originals != null)
            foreach (var r in _originals) if (r != null) r.forceRenderingOff = false;
        if (_model != null) _model.SetActive(false); // kept for the next of our items that gets this object
    }

    private void Fit()
    {
        var target = LocalBounds(transform, _originals);
        var ours = LocalBounds(_model.transform, _model.GetComponentsInChildren<Renderer>(true));
        if (target.size == Vector3.zero || ours.size == Vector3.zero) return;

        // Our axes sorted by size, mapped onto theirs sorted by size.
        int[] Order(Vector3 s) => new[] { 0, 1, 2 }.OrderByDescending(i => s[i]).ToArray();
        var from = Order(ours.size);
        var to = Order(target.size);
        var cols = new Vector3[3];
        for (var k = 0; k < 3; k++) cols[from[k]] = Axis(to[k]);
        // A proper turn (no mirror): flip the smallest axis if needed.
        if (Vector3.Dot(Vector3.Cross(cols[0], cols[1]), cols[2]) < 0) cols[from[2]] = -cols[from[2]];
        var rotation = Quaternion.LookRotation(cols[2], cols[1]);

        _model.transform.localRotation = rotation;
        _model.transform.localPosition = target.center - rotation * ours.center;
    }

    private static Vector3 Axis(int i) => i == 0 ? Vector3.right : i == 1 ? Vector3.up : Vector3.forward;

    /// <summary>The box around the renderers' meshes, in the space of 'space'.</summary>
    private static Bounds LocalBounds(Transform space, IEnumerable<Renderer> renderers)
    {
        var bounds = new Bounds();
        var first = true;
        foreach (var r in renderers)
        {
            if (r == null || r.GetComponent<MeshFilter>()?.sharedMesh is not Mesh mesh) continue;
            if (r.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.StartsWith("shadow"))) continue; // fake shadow planes
            foreach (var corner in StationModel.Corners(mesh.bounds))
            {
                var p = space.InverseTransformPoint(r.transform.TransformPoint(corner));
                if (first) { bounds = new Bounds(p, Vector3.zero); first = false; }
                else bounds.Encapsulate(p);
            }
        }
        return bounds;
    }
}
