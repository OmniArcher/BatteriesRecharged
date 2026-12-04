using System.IO;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Reference tool: loads one of the game's asset bundles and saves its textures as PNG files, so our models can
/// match the game's colours. Batch mode: -executeMethod DumpBundleTextures.Run -bundle &lt;path&gt; -out &lt;folder&gt;
/// Only for looking at the game's art; nothing from it goes into our mod.
/// </summary>
public static class DumpBundleTextures
{
    public static void Run()
    {
        var args = System.Environment.GetCommandLineArgs();
        string bundlePath = null, outDir = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-bundle") bundlePath = args[i + 1];
            if (args[i] == "-out") outDir = args[i + 1];
        }
        Directory.CreateDirectory(outDir);
        var bundle = AssetBundle.LoadFromFile(bundlePath);
        if (bundle == null) { Debug.LogError("DUMP: could not load " + bundlePath); return; }
        foreach (var name in bundle.GetAllAssetNames()) Debug.Log("DUMP asset: " + name);
        foreach (var tex in bundle.LoadAllAssets<Texture2D>())
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var copy = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            copy.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            File.WriteAllBytes(Path.Combine(outDir, tex.name + ".png"), copy.EncodeToPNG());
            Debug.Log($"DUMP texture: {tex.name} {tex.width}x{tex.height} {tex.format}");
        }
        foreach (var mat in bundle.LoadAllAssets<Material>())
            Debug.Log($"DUMP material: {mat.name} shader={mat.shader?.name}");
        bundle.Unload(true);
    }
}
