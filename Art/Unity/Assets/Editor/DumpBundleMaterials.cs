using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Reference tool: loads some of the game's asset bundles (with their dependencies) and logs each material's shader
/// and saved properties, so the client can set the same properties on our materials.
/// Batch mode: -executeMethod DumpBundleMaterials.Run -bundles "a.bundle;b.bundle;..." (all paths absolute)
/// </summary>
public static class DumpBundleMaterials
{
    public static void Run()
    {
        var args = System.Environment.GetCommandLineArgs();
        string list = null;
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i] == "-bundles") list = args[i + 1];
        var bundles = new System.Collections.Generic.List<AssetBundle>();
        foreach (var path in list.Split(';'))
        {
            var b = AssetBundle.LoadFromFile(path);
            Debug.Log($"MAT bundle {Path.GetFileName(path)}: {(b == null ? "FAILED" : "ok")}");
            if (b != null) bundles.Add(b);
        }
        var mats = new System.Collections.Generic.List<Material>();
        foreach (var b in bundles)
        {
            mats.AddRange(b.LoadAllAssets<Material>());
            foreach (var go in b.LoadAllAssets<GameObject>())
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
                mats.AddRange(r.sharedMaterials);
        }
        foreach (var mat in new System.Collections.Generic.HashSet<Material>(mats))
        {
            if (mat == null) continue;
            var shader = mat.shader;
            Debug.Log($"MAT material {mat.name}: shader '{shader?.name}' keywords [{string.Join(" ", mat.shaderKeywords)}] queue {mat.renderQueue}");
            var so = new SerializedObject(mat);
            var saved = so.FindProperty("m_SavedProperties");
            foreach (var group in new[] { "m_TexEnvs", "m_Floats", "m_Colors" })
            {
                var arr = saved.FindPropertyRelative(group);
                for (var i = 0; i < arr.arraySize; i++)
                {
                    var el = arr.GetArrayElementAtIndex(i);
                    var name = el.FindPropertyRelative("first").stringValue;
                    var second = el.FindPropertyRelative("second");
                    string value = group == "m_TexEnvs"
                        ? (second.FindPropertyRelative("m_Texture").objectReferenceValue?.name ?? "-")
                        : group == "m_Floats" ? second.floatValue.ToString("0.###") : second.colorValue.ToString();
                    Debug.Log($"MAT   {group} {name} = {value}");
                }
            }
        }
        foreach (var b in bundles)
        foreach (var s in b.LoadAllAssets<Shader>())
        {
            if (s.name.Contains("Specular") || s.name.Contains("Transparent") || s.name.Contains("Glass"))
                Debug.Log($"MAT shader available: {s.name}");
            if (s.name == "p0/Reflective/Bumped Specular SMap" || s.name == "p0/Reflective/Bumped Emissive Specular SMap"
                || s.name == "p0/Transparent/Reflective/Specular" || s.name == "EFT/Glass")
                for (var i = 0; i < ShaderUtil.GetPropertyCount(s); i++)
                    Debug.Log($"MAT   prop {s.name}: {ShaderUtil.GetPropertyName(s, i)} ({ShaderUtil.GetPropertyType(s, i)}) {ShaderUtil.GetPropertyDescription(s, i)}");
        }
    }
}
