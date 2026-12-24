using System.Collections.Generic;
using System.Linq;
using EFT.CameraControl;
using EFT.InventoryLogic;
using UnityEngine;

namespace BatteriesRecharged.Client;

/// <summary>
/// Makes the battery picture inside thermal scopes show the real charge, and hides everything on the lens (crosshair,
/// battery, text) when the scope has no power, so the display is just black.
///
/// All of that is one painted texture (the lens material's "_MarkTex"), so there's nothing to switch on or off.
/// Instead we put our own copy of it on the lens, with the used-up part of the battery painted over, or a fully
/// transparent texture for a scope without power.
/// Only textures listed in Layouts (or with a solid green battery, see FindSolidGreen) get a working bar.
/// </summary>
public static class ScopeBatteryBar
{
    private static readonly int MarkTexId = Shader.PropertyToID("_MarkTex");

    private enum Paint
    {
        ChargedWhite, // the painted cells are black = used; charged cells get the white of the gap right of the first cell
        UsedBlack,    // the picture shows a full battery; used cells become black
        UsedClear,    // the picture shows lit segments on nothing; used segments disappear
    }

    private class Layout
    {
        public Paint Paint;
        public RectInt[] Cells; // in pixels, in the order they fill up. Unity counts y from the BOTTOM.
    }

    private static readonly Dictionary<string, Layout> Layouts = new Dictionary<string, Layout>
    {
        ["scope_base_trijicon_reap-ir_mark"] = new Layout
        {
            Paint = Paint.ChargedWhite,
            Cells = new[] { new RectInt(29, 95, 9, 14), new RectInt(40, 95, 9, 14), new RectInt(51, 95, 9, 14), new RectInt(62, 95, 9, 14) },
        },
        // FLIR RS-32 (one texture per mode). The MP-155 Ultima's camera uses the 9x one too.
        ["scope_all_flir_rs32_225_9x_35_60hz_mark_225x"] = new Layout { Paint = Paint.UsedBlack, Cells = Strips(new RectInt(30, 85, 34, 16)) },
        ["scope_all_flir_rs32_225_9x_35_60hz_mark_9x"] = new Layout { Paint = Paint.UsedBlack, Cells = Strips(new RectInt(30, 85, 34, 16)) },
        // T12W: an upright battery, so from the bottom up.
        ["scope_all_torrey_pines_logic_t12_w_30hz_LOD0_mark"] = new Layout
        {
            Paint = Paint.UsedClear,
            Cells = new[] { new RectInt(39, 107, 24, 17), new RectInt(39, 124, 24, 16), new RectInt(39, 140, 24, 17), new RectInt(39, 157, 24, 17) },
        },
        ["scope_base_ciklon_shakhin_37x_LOD0_mark"] = new Layout
        {
            Paint = Paint.UsedClear,
            Cells = new[] { new RectInt(87, 193, 9, 29), new RectInt(97, 193, 10, 29), new RectInt(108, 193, 10, 29), new RectInt(119, 193, 9, 29) },
        },
    };

    /// <summary>Scopes whose textures (one per mode) show a solid green block for the battery: found in the picture itself.</summary>
    private static readonly string[] SolidGreenPrefixes =
    {
        "scope_base_armasight_zeus_pro_640", "scope_all_sig_sauer_echo1",
    };

    /// <summary>What we keep per original texture.</summary>
    private class Mark
    {
        public Texture Original;   // the game's own texture
        public Layout Layout;      // null = no working bar
        public Color32[] Pixels;   // the original's pixels
        public Texture2D Copy;     // our copy, showing Level
        public int Level = -1;
        public Texture2D Empty;    // our copy with the battery drawn as empty
        public Texture2D Clear;    // fully transparent
    }

    private static readonly Dictionary<string, Mark> Marks = new Dictionary<string, Mark>();

    /// <summary>
    /// Called a few times a second for the scope you last aimed through.
    /// hideWhenOff: the lens picture needs power (thermal displays, and the reticle of a red dot with a magnifier).
    /// </summary>
    public static void Refresh(OpticSight sight, Item item, bool hideWhenOff)
    {
        if (sight.LensRenderer == null || Power.BatterySlot(item) == null) return;
        // .material (not .sharedMaterial): the game's upscaler draws the lens with this same instance.
        var material = sight.LensRenderer.material;
        if (material == null || !material.HasProperty(MarkTexId)) return;
        var current = material.GetTexture(MarkTexId);
        if (current == null) return;

        var name = current.name.Split('#')[0]; // the original's name, also when it's one of our copies
        if (!Marks.TryGetValue(name, out var mark)) Marks[name] = mark = NewMark(name, current);

        var wanted = mark.Original;
        if (!PowerSwitch.IsWorking(item))
        {
            if (hideWhenOff)
            {
                if (mark.Clear == null) mark.Clear = NewClear(name);
                wanted = mark.Clear;
            }
        }
        else if (mark.Layout != null)
        {
            var cells = mark.Layout.Cells;
            var level = Mathf.Clamp(Mathf.CeilToInt(Power.BatteryCharge(item).RelativeValue * cells.Length), 1, cells.Length);
            if (mark.Level != level)
            {
                Draw(mark, mark.Copy, level);
                mark.Level = level;
            }
            wanted = mark.Copy;

            // Low battery: the bar blinks between its level and empty, once a second.
            if (BatteriesRechargedApi.GetBatteryPercent(item) < BatteriesRechargedApi.LowPercent && Time.time % 1f >= 0.5f)
            {
                if (mark.Empty == null)
                {
                    mark.Empty = Object.Instantiate(mark.Copy);
                    mark.Empty.name = mark.Copy.name;
                    mark.Empty.hideFlags = mark.Copy.hideFlags;
                    Draw(mark, mark.Empty, 0);
                }
                wanted = mark.Empty;
            }
        }
        if (current != wanted) material.SetTexture(MarkTexId, wanted);
    }

    private static Mark NewMark(string name, Texture original)
    {
        var mark = new Mark { Original = original };
        var solidGreen = SolidGreenPrefixes.Any(p => name.StartsWith(p));
        if (!Layouts.TryGetValue(name, out mark.Layout) && !solidGreen)
        {
            // Normal for scopes without a battery picture. For a modded thermal scope, this name is what a layout needs.
            Plugin.Verbose($"Scope battery bar: no layout for lens texture '{name}' {original.width}x{original.height}, no bar.");
            return mark;
        }

        mark.Copy = ReadBack(original);
        mark.Pixels = mark.Copy.GetPixels32();
        if (solidGreen) mark.Layout = FindSolidGreen(mark.Pixels, mark.Copy.width);
        Plugin.Verbose($"Scope battery bar in '{name}' {mark.Copy.width}x{mark.Copy.height}: " +
                           (mark.Layout == null ? "not found" : $"{mark.Layout.Cells.Length} cells from {mark.Layout.Cells[0]}"));
        return mark;
    }

    /// <summary>Cuts a battery into 10 cells, left to right.</summary>
    private static RectInt[] Strips(RectInt area)
    {
        var cells = new RectInt[10];
        for (var i = 0; i < cells.Length; i++)
        {
            var from = area.x + area.width * i / cells.Length;
            var to = area.x + area.width * (i + 1) / cells.Length;
            cells[i] = new RectInt(from, area.y, to - from, area.height);
        }
        return cells;
    }

    /// <summary>The battery is the solid green block in the top right corner (crosshairs can be green too). Null if there isn't one.</summary>
    private static Layout FindSolidGreen(Color32[] pixels, int width)
    {
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1, count = 0;
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            if (p.a < 200 || p.g < 150 || p.r > 60 || p.b > 60) continue;
            int x = i % width, y = i / width;
            if (x < width * 3 / 4 || y < pixels.Length / width * 3 / 4) continue; // not the top right corner
            minX = Mathf.Min(minX, x);
            maxX = Mathf.Max(maxX, x);
            minY = Mathf.Min(minY, y);
            maxY = Mathf.Max(maxY, y);
            count++;
        }
        if (count == 0) return null;
        var area = new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
        if (area.width < 10 || count < area.width * area.height * 0.9f) return null; // not one solid block
        return new Layout { Paint = Paint.UsedBlack, Cells = Strips(area) };
    }

    private static void Draw(Mark mark, Texture2D copy, int level)
    {
        var pixels = (Color32[])mark.Pixels.Clone();
        var cells = mark.Layout.Cells;

        var first = cells[0];
        var white = mark.Pixels[(first.y + first.height / 2) * copy.width + first.xMax];
        for (var i = 0; i < cells.Length; i++)
        {
            var charged = i < level;
            if (charged != (mark.Layout.Paint == Paint.ChargedWhite)) continue; // this cell stays as it's painted
            for (var y = cells[i].yMin; y < cells[i].yMax; y++)
            {
                for (var x = cells[i].xMin; x < cells[i].xMax; x++)
                {
                    var at = y * copy.width + x;
                    switch (mark.Layout.Paint)
                    {
                        case Paint.ChargedWhite: pixels[at] = white; break;
                        case Paint.UsedBlack: pixels[at] = new Color32(0, 0, 0, pixels[at].a); break;
                        case Paint.UsedClear: pixels[at] = new Color32(0, 0, 0, 0); break;
                    }
                }
            }
        }
        copy.SetPixels32(pixels);
        copy.Apply(updateMipmaps: true);
    }

    private static Texture2D NewClear(string name)
    {
        var clear = new Texture2D(8, 8, TextureFormat.RGBA32, mipChain: false)
        {
            name = name + "#clear",
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        clear.SetPixels32(new Color32[64]); // all transparent
        clear.Apply();
        return clear;
    }

    /// <summary>Code can't read game textures directly, so draw it into a render texture and read that back.</summary>
    private static Texture2D ReadBack(Texture source)
    {
        var rt = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            var copy = new Texture2D(source.width, source.height, TextureFormat.RGBA32, mipChain: source.mipmapCount > 1)
            {
                name = source.name + "#bar",
                wrapMode = source.wrapMode,
                filterMode = source.filterMode,
                anisoLevel = source.anisoLevel,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            copy.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            copy.Apply(updateMipmaps: true);
            return copy;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
        }
    }
}
