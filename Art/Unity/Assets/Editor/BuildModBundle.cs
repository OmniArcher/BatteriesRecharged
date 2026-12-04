using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Builds the mod's asset bundle from the Blender output (Art/Station and Art/Cells).
/// Batch mode: Unity.exe -batchmode -quit -projectPath Art/Unity -executeMethod BuildModBundle.Run -logFile <file>
///
/// 1. Copies the FBX files and textures into Assets/BatteriesRecharged/Source (generated: Blender output is the
///    only source; do not edit these copies).
/// 2. Repacks each texture set the game's way: _D (albedo RGB, specular A, sRGB), _G (gloss, linear), _normal.
/// 3. One material per texture set on stand-in shaders with the game's property names (BR/Stub/...), plus the plain
///    colour materials and the clear "Blister". The client swaps in the game's own shaders at load time.
/// 4. One prefab per FBX, with our materials put on by name, in the bundle "batteriesrecharged.bundle".
/// 5. Builds the bundle (Windows 64, LZ4) to Art/Unity/Bundles and logs each prefab ("BUNDLE ..." lines).
/// </summary>
public static class BuildModBundle
{
    const string Root = "Assets/BatteriesRecharged";
    const string BundleName = "batteriesrecharged.bundle";

    // Plain colour materials from the Blender scripts (colours in sRGB, as Unity shows them).
    static readonly Dictionary<string, (Color color, float gloss, Color emission)> Flat = new()
    {
        ["TablePaint"] = (new Color(0.44f, 0.48f, 0.42f), 0.4f, Color.black),
        ["Contact"] = (new Color(0.88f, 0.82f, 0.63f), 0.7f, Color.black),
        ["LED"] = (new Color(0.95f, 0.95f, 0.95f), 0.7f, new Color(1.0f, 0.42f, 0.35f)),
        ["Screen"] = (new Color(0.25f, 0.33f, 0.30f), 0.8f, new Color(0.54f, 0.80f, 0.70f) * 0.6f),
        ["Bulb"] = (new Color(1.0f, 0.97f, 0.89f), 0.8f, new Color(1.0f, 0.94f, 0.80f)),
        ["Dial"] = (new Color(0.95f, 0.94f, 0.90f), 0.5f, Color.black),
    };

    public static void Run()
    {
        var art = Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));
        var source = Root + "/Source";
        CopyArt(Path.Combine(art, "Station"), source + "/Station");
        CopyArt(Path.Combine(art, "Cells"), source + "/Cells");
        RepackTextures(source);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        SetupTextures(source);
        var materials = MakeMaterials(source);
        var prefabs = MakePrefabs(source, materials);

        var outDir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Bundles"));
        Directory.CreateDirectory(outDir);
        var build = new AssetBundleBuild
        {
            assetBundleName = BundleName,
            assetNames = prefabs.ToArray(),
        };
        var manifest = BuildPipeline.BuildAssetBundles(outDir, new[] { build },
            BuildAssetBundleOptions.ChunkBasedCompression, BuildTarget.StandaloneWindows64);
        if (manifest == null)
        {
            Debug.LogError("BUNDLE build FAILED");
            EditorApplication.Exit(1);
            return;
        }
        var file = new FileInfo(Path.Combine(outDir, BundleName));
        Debug.Log($"BUNDLE built: {file.FullName} ({file.Length / 1024} KB, {prefabs.Count} prefabs)");
    }

    // ------------------------------------------------------------------------------------------- copy

    static void CopyArt(string from, string to)
    {
        var target = Path.GetFullPath(Path.Combine(Application.dataPath, "..", to));
        foreach (var (sub, pattern) in new[] { ("export", "*.fbx"), ("textures", "*.png") })
        {
            var dir = Path.Combine(target, sub);
            Directory.CreateDirectory(dir);
            var wanted = Directory.GetFiles(Path.Combine(from, sub), pattern)
                .Where(f => !Path.GetFileName(f).Contains("_debug_")).ToList();
            foreach (var old in Directory.GetFiles(dir, pattern))
                if (!wanted.Any(w => Path.GetFileName(w) == Path.GetFileName(old))
                    && !old.EndsWith("_D.png") && !old.EndsWith("_G.png")) // made by RepackTextures
                    File.Delete(old);
            foreach (var f in wanted)
            {
                var dest = Path.Combine(dir, Path.GetFileName(f));
                if (!File.Exists(dest) || File.GetLastWriteTimeUtc(dest) < File.GetLastWriteTimeUtc(f))
                    File.Copy(f, dest, true);
            }
        }
    }

    // ------------------------------------------------------------------------------------------- textures

    /// <summary>
    /// Repacks each texture set the game's way (like its own items, for "p0/Reflective/Bumped Specular SMap"):
    /// &lt;set&gt;_D.png = albedo RGB + specular level in A; &lt;set&gt;_G.png = gloss (grey). The normal map stays as it is.
    /// </summary>
    static void RepackTextures(string source)
    {
        foreach (var dir in Directory.GetDirectories(Path.GetFullPath(Path.Combine(Application.dataPath, "..", source)), "textures", SearchOption.AllDirectories))
        foreach (var albedoPath in Directory.GetFiles(dir, "*_albedo.png"))
        {
            var set = Path.GetFileNameWithoutExtension(albedoPath).Replace("_albedo", "");
            var specPath = Path.Combine(dir, set + "_spec.png");
            var dPath = Path.Combine(dir, set + "_D.png");
            var gPath = Path.Combine(dir, set + "_G.png");
            var newest = System.DateTime.Compare(File.GetLastWriteTimeUtc(albedoPath), File.GetLastWriteTimeUtc(specPath)) > 0
                ? File.GetLastWriteTimeUtc(albedoPath) : File.GetLastWriteTimeUtc(specPath);
            if (File.Exists(dPath) && File.Exists(gPath) && File.GetLastWriteTimeUtc(dPath) >= newest) continue;

            var albedo = Load(albedoPath);
            var spec = Load(specPath);
            var a = albedo.GetPixels32();
            var s = spec.GetPixels32();
            var d = new Color32[a.Length];
            var g = new Color32[a.Length];
            for (var i = 0; i < a.Length; i++)
            {
                d[i] = new Color32(a[i].r, a[i].g, a[i].b, s[i].r);
                g[i] = new Color32(s[i].a, s[i].a, s[i].a, 255);
            }
            File.WriteAllBytes(dPath, Encode(d, albedo.width, albedo.height));
            File.WriteAllBytes(gPath, Encode(g, spec.width, spec.height));
        }
    }

    static Texture2D Load(string path)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
        tex.LoadImage(File.ReadAllBytes(path));
        return tex;
    }

    static byte[] Encode(Color32[] pixels, int w, int h)
    {
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, true);
        tex.SetPixels32(pixels);
        return tex.EncodeToPNG();
    }

    static void SetupTextures(string source)
    {
        foreach (var guid in AssetDatabase.FindAssets("t:Texture2D", new[] { source }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            var name = Path.GetFileNameWithoutExtension(path);
            var changed = false;
            void Set<T>(T current, T wanted, System.Action<T> apply)
            {
                if (!EqualityComparer<T>.Default.Equals(current, wanted)) { apply(wanted); changed = true; }
            }
            Set(imp.textureType, name.EndsWith("_normal") ? TextureImporterType.NormalMap : TextureImporterType.Default,
                v => imp.textureType = v);
            Set(imp.sRGBTexture, name.EndsWith("_D") || name.EndsWith("_albedo"), v => imp.sRGBTexture = v);
            Set(imp.alphaSource, name.EndsWith("_D") ? TextureImporterAlphaSource.FromInput
                : TextureImporterAlphaSource.None, v => imp.alphaSource = v);
            Set(imp.mipmapEnabled, true, v => imp.mipmapEnabled = v);
            Set(imp.maxTextureSize, 2048, v => imp.maxTextureSize = v);
            Set(imp.textureCompression, TextureImporterCompression.Compressed, v => imp.textureCompression = v);
            if (changed) imp.SaveAndReimport();
        }
    }

    // ------------------------------------------------------------------------------------------- materials

    // Values from the game's own items that use "p0/Reflective/Bumped Specular SMap" (e.g. the military battery).
    static void GameDefaults(Material mat)
    {
        mat.SetColor("_Color", new Color(0.963f, 0.963f, 0.963f, 1f));
        mat.SetColor("_SpecColor", new Color(0.963f, 0.963f, 0.963f, 1f));
        mat.SetColor("_ReflectColor", new Color(0.118f, 0.118f, 0.118f, 0.5f));
        mat.SetFloat("_Glossness", 1f);
        mat.SetFloat("_Specularness", 1f);
        mat.SetVector("_SpecVals", new Vector4(1.1f, 2f, 0f, 0f));
        mat.SetVector("_DefVals", new Vector4(1f, 0.4f, 0f, 0f));
        mat.SetFloat("_BumpTiling", 1f);
        mat.SetFloat("_NormalIntensity", 1f);
        mat.SetFloat("_NormalUVMultiplier", 1f);
    }

    static Dictionary<string, Material> MakeMaterials(string source)
    {
        var folder = Root + "/Materials";
        Directory.CreateDirectory(folder);
        var smap = Shader.Find("BR/Stub/Bumped Specular SMap");
        var emissive = Shader.Find("BR/Stub/Bumped Emissive Specular SMap");
        var transparent = Shader.Find("BR/Stub/Transparent Reflective Specular");
        var result = new Dictionary<string, Material>();

        Material Get(string name, Shader shader)
        {
            var path = $"{folder}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader) { name = name };
                AssetDatabase.CreateAsset(mat, path);
            }
            mat.shader = shader;
            mat.shaderKeywords = new string[0];
            result[name] = mat;
            return mat;
        }

        foreach (var guid in AssetDatabase.FindAssets("_D t:Texture2D", new[] { source }))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            if (!path.EndsWith("_D.png")) continue;
            var file = Path.GetFileNameWithoutExtension(path);
            var set = file.Substring(0, file.Length - 2); // without the "_D" at the end
            var dir = Path.GetDirectoryName(path).Replace('\\', '/');
            var mat = Get(set, smap);
            GameDefaults(mat);
            mat.SetTexture("_MainTex", AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            mat.SetTexture("_SpecMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{set}_G.png"));
            mat.SetTexture("_BumpMap", AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{set}_normal.png"));
            EditorUtility.SetDirty(mat);
        }

        foreach (var pair in Flat)
        {
            var glowing = pair.Value.emission.maxColorComponent > 0;
            var mat = Get(pair.Key, glowing ? emissive : smap);
            GameDefaults(mat);
            mat.SetColor("_Color", pair.Value.color);
            mat.SetColor("_SpecColor", Color.white * (0.15f + 0.5f * pair.Value.gloss));
            if (glowing)
            {
                mat.SetColor("_EmissiveColor", pair.Value.emission);
                mat.SetFloat("_EmissionPower", 1f);
                mat.SetFloat("_EmissionVisibility", 1f);
            }
            EditorUtility.SetDirty(mat);
        }

        // Clear blister plastic.
        var blister = Get("Blister", transparent);
        blister.SetColor("_Color", new Color(0.9f, 0.92f, 0.95f, 0.15f));
        blister.SetColor("_SpecColor", Color.white);
        blister.SetColor("_ReflectColor", new Color(0.35f, 0.35f, 0.35f, 0.5f));
        blister.renderQueue = 3000;
        EditorUtility.SetDirty(blister);

        AssetDatabase.SaveAssets();
        return result;
    }

    // ------------------------------------------------------------------------------------------- prefabs

    static List<string> MakePrefabs(string source, Dictionary<string, Material> materials)
    {
        var folder = Root + "/Prefabs";
        Directory.CreateDirectory(folder);
        var prefabs = new List<string>();
        foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { source }).OrderBy(g => g))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            if (imp.importAnimation || imp.importCameras || imp.importLights || imp.isReadable)
            {
                imp.importAnimation = false;
                imp.importCameras = false;
                imp.importLights = false;
                imp.isReadable = false;
                imp.SaveAndReimport();
            }

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            var go = (GameObject)Object.Instantiate(model);
            go.name = model.name;
            var missing = new HashSet<string>();
            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                r.sharedMaterials = r.sharedMaterials.Select(m =>
                {
                    var key = Regex.Replace(m != null ? m.name : "", @"(\.\d{3})|( \(Instance\))$", "");
                    if (materials.TryGetValue(key, out var ours)) return ours;
                    missing.Add(key);
                    return m;
                }).ToArray();
            }
            var prefabPath = $"{folder}/{model.name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(go, prefabPath);
            prefabs.Add(prefabPath);

            var renderers = go.GetComponentsInChildren<Renderer>();
            var bounds = renderers.Length > 0 ? renderers[0].bounds : new Bounds();
            foreach (var r in renderers) bounds.Encapsulate(r.bounds);
            var tris = go.GetComponentsInChildren<MeshFilter>().Sum(f => f.sharedMesh.triangles.Length / 3);
            var nodes = string.Join(",", go.GetComponentsInChildren<Transform>()
                .Where(t => t.GetComponent<Renderer>() == null && t != go.transform).Select(t => t.name));
            Debug.Log($"BUNDLE prefab {model.name}: {renderers.Length} renderers, {tris} tris, " +
                      $"size {bounds.size.x:0.000} x {bounds.size.y:0.000} x {bounds.size.z:0.000} m, " +
                      $"centre {bounds.center}, root rot {go.transform.localEulerAngles}, scale {go.transform.localScale}" +
                      (missing.Count > 0 ? $", MISSING materials: {string.Join(",", missing)}" : "") +
                      (nodes.Length > 0 ? $", markers: {nodes}" : ""));
            Object.DestroyImmediate(go);
        }
        return prefabs;
    }
}
