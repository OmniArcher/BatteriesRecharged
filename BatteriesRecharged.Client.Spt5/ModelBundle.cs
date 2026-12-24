using System.Collections.Generic;
using System.IO;
using System.Linq;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Our own 3D models (station, batteries, packs): the asset bundle "batteriesrecharged.bundle" next to our DLL.
/// It is built by Art/Unity (BuildModBundle). Loaded the first time a model is needed.
///
/// The game's shaders can't be put in our bundle, so our materials use stand-in shaders ("BR/Stub/...") with the
/// same property names as the game's. After loading, each material gets the game's real shader; the textures and
/// values carry over by name.
/// </summary>
internal static class ModelBundle
{
    private const string FileName = "batteriesrecharged.bundle";

    // Stand-in shader -> the game's shader.
    private static readonly Dictionary<string, string> GameShaders = new()
    {
        ["BR/Stub/Bumped Specular SMap"] = "p0/Reflective/Bumped Specular SMap",
        ["BR/Stub/Bumped Emissive Specular SMap"] = "p0/Reflective/Bumped Emissive Specular SMap",
        ["BR/Stub/Transparent Reflective Specular"] = "p0/Transparent/Reflective/Specular",
    };

    private static AssetBundle _bundle;
    private static bool _tried;
    private static readonly Dictionary<string, GameObject> Prefabs = new();

    /// <summary>The prefab with this name (for example "Station_L2", "Cell_AAA", "Pack_AA"), or null.</summary>
    public static GameObject GetPrefab(string name)
    {
        if (!Load()) return null;
        if (Prefabs.TryGetValue(name, out var prefab)) return prefab;
        prefab = _bundle.LoadAsset<GameObject>(name);
        if (prefab != null) prefab.KeepLoaded();
        if (prefab == null) Plugin.Log.LogWarning($"Models: '{name}' is not in {FileName}.");
        Prefabs[name] = prefab;
        return prefab;
    }

    /// <summary>A copy of the prefab under parent, on the parent's layer. Null if the prefab is missing.</summary>
    public static GameObject Spawn(string name, Transform parent)
    {
        var prefab = GetPrefab(name);
        if (prefab == null) return null;
        var go = Object.Instantiate(prefab, parent, false);
        go.name = "BR_" + name;
        SetLayer(go.transform, parent.gameObject.layer);
        return go;
    }

    public static void SetLayer(Transform root, int layer)
    {
        root.gameObject.layer = layer;
        for (var i = 0; i < root.childCount; i++) SetLayer(root.GetChild(i), layer);
    }

    private static bool Load()
    {
        if (_tried) return _bundle != null;
        _tried = true;
        var path = Path.Combine(Path.GetDirectoryName(typeof(ModelBundle).Assembly.Location) ?? ".", FileName);
        if (!File.Exists(path))
        {
            Plugin.Log.LogWarning($"Models: {path} not found; items and the station keep the game's models.");
            return false;
        }
        _bundle = AssetBundle.LoadFromFile(path);
        if (_bundle == null)
        {
            Plugin.Log.LogError($"Models: could not load {path}.");
            return false;
        }
        UseGameShaders();
        Plugin.Verbose($"Models: loaded {FileName} ({_bundle.GetAllAssetNames().Length} assets).");
        return true;
    }

    /// <summary>
    /// The game shader for one of our materials: from its stand-in shader, or, if the stand-in didn't load (Unity's
    /// error shader), from the material's name. Null for a material that isn't ours.
    /// </summary>
    private static string GameShaderFor(Material mat, string current)
    {
        if (GameShaders.TryGetValue(current, out var gameName)) return gameName;
        if (current != "Hidden/InternalErrorShader" && !current.StartsWith("BR/")) return null;
        if (mat.name.StartsWith("Blister")) return "p0/Transparent/Reflective/Specular";
        if (mat.name.StartsWith("LED") || mat.name.StartsWith("Screen") || mat.name.StartsWith("Bulb"))
            return "p0/Reflective/Bumped Emissive Specular SMap";
        return "p0/Reflective/Bumped Specular SMap";
    }

    private static void UseGameShaders()
    {
        var allShaders = Resources.FindObjectsOfTypeAll<Shader>();
        var cube = Resources.FindObjectsOfTypeAll<Cubemap>().FirstOrDefault(c => c.name == "patron_cubemap_metall");
        var found = new Dictionary<string, Shader>();
        // The materials are in the bundle only as parts of the prefabs, so collect them from the prefabs' renderers.
        var byId = new Dictionary<int, Material>();
        foreach (var asset in _bundle.LoadAllAssets(Il2CppType.Of<Material>()))
            if (asset.TryCast<Material>() is { } m) byId[m.GetInstanceID()] = m;
        foreach (var asset in _bundle.LoadAllAssets(Il2CppType.Of<GameObject>()))
        {
            if (asset.TryCast<GameObject>() is not { } prefab) continue;
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            foreach (var m in r.sharedMaterials)
                if (m != null) byId[m.GetInstanceID()] = m;
        }
        var materials = byId.Values;

        var swapped = 0;
        var other = new HashSet<string>();
        foreach (var mat in materials)
        {
            var current = mat.shader != null ? mat.shader.name : "(none)";
            var gameName = GameShaderFor(mat, current);
            if (gameName == null) { other.Add(current); continue; }
            if (!found.TryGetValue(gameName, out var shader))
            {
                shader = Shader.Find(gameName) ?? allShaders.FirstOrDefault(s => s.name == gameName);
                found[gameName] = shader;
                if (shader == null) Plugin.Log.LogWarning($"Models: game shader '{gameName}' not found; using the stand-in.");
            }
            if (shader == null) continue;
            var queue = mat.renderQueue;
            mat.shader = shader;
            mat.renderQueue = queue;
            if (cube != null && mat.HasProperty("_Cube")) mat.SetTexture("_Cube", cube);
            swapped++;
        }
        Plugin.Verbose($"Models: {swapped} of {materials.Count} materials use the game's shaders " +
                           $"({string.Join(", ", found.Select(p => $"{p.Key}={(p.Value != null ? "ok" : "MISSING")}"))}); " +
                           $"reflection cubemap {(cube != null ? "ok" : "not found")}" +
                           (other.Count > 0 ? $"; other shaders: {string.Join(", ", other)}" : "") + ".");
    }
}
