// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battle;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Stages;

/// <summary>
/// The battle's sprites and effect drawings as retail links them, each as screen polygons in the 320x224 frame at its
/// ordering-table entry. The entry stands at the view depth <see cref="BattleCamera.EntryViewZ"/> (64 battle units to the
/// engine's world unit, as the camera's eye is placed), and the engine sets each polygon at that depth so the depth-tested
/// scene covers it or is covered by it. The polygons of one entry are one engine key, listed in the order the GPU draws
/// them: retail links each new primitive at the head of its entry, so the last one added is drawn first.
/// <list type="bullet">
/// <item>Sprite objects (<see cref="SpritePieces"/>, 8001e148 / 8001e3d8, the shadow 8001e9bc): the combatants (800ba984
/// with the draw 800bab0c) and the effect tasks of drawing types 0, 5, 6 and 0eh (80025258), in the kernel draw list's
/// order (8001c9f8: the newest object first). Nothing while 800c3664 holds the combatants (the effect tasks only with +b0
/// bit 8). A camera-space task (+3c bit 24) builds its object matrix (80022038), takes its place as the translation and
/// links its parts at fffh with +3c bit 25, else at its bias +30; any other at its parent's +2e with +3c bit 29, else its
/// own.</item>
/// <item>Flat primitives: type 8 (8002541c) a TILE_1, type 9 (80025544) a TILE, the lines 800b5df4 / 800b6004.</item>
/// <item>Module drawings: module 2's wave (801fc020), module 3's shatter (801fc1a8), module 4's stretch (801fc508),
/// module 5's trail (801fc5c4), and the ribbon (ec 01, 800b56e4).</item>
/// </list>
/// </summary>
public sealed partial class PortableBattleStage
{
    private static readonly GteMatrix CameraSpace = new(0x1000, 0, 0, 0, 0x1000, 0, 0, 0, 0x1000, 0, 0, 0);
    private static readonly Vector2[] WholeUv = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];

    // ---- the ordering table ------------------------------------------------------------------------------------------

    private readonly List<(int Entry, PortableScreenPolygon Polygon)> _screenPolygons = new();
    private readonly Dictionary<int, List<PortableScreenPolygon>> _entryPolygons = new();
    private readonly HashSet<int> _shownEntries = new(), _drawnEntries = new();

    private static float EntryDepth(int entry) => BattleCamera.EntryViewZ(entry) / 64f;
    private static string EntryKey(int entry) => "battle-order-" + entry.ToString(CultureInfo.InvariantCulture);

    /// <summary>Files a polygon at <paramref name="entry"/> (corners in the 320x224 frame, packet order 0, 1, 2, 3).</summary>
    private void AddPolygon(int entry, string? texture, Vector2[] corners, Vector2[] uv, Vector4[] colours, string blend, float lift = 0)
        => _screenPolygons.Add((entry, new PortableScreenPolygon(corners, colours, uv, texture, blend, 0, EntryDepth(entry) - lift)));

    /// <summary>How far a sprite object's polygons stand in front of their entry (two entries, 32 view units, in engine
    /// units). Retail files the battle ground by polygon, behind the combatants standing on it; the engine tests it per
    /// pixel, so the ground's own depth at a combatant's feet, nearer than the entry's middle, covered the feet.</summary>
    private const float SpriteLift = 32 / 64f;

    /// <summary>The frame's polygons, one engine key per entry (drawn last-added first); keys of entries no longer used are hidden.</summary>
    private void ShowScreenPolygons()
    {
        foreach (var list in _entryPolygons.Values) list.Clear();
        _drawnEntries.Clear();
        for (int index = _screenPolygons.Count - 1; index >= 0; index--)
        {
            var (entry, polygon) = _screenPolygons[index];
            if (!_entryPolygons.TryGetValue(entry, out var list)) _entryPolygons[entry] = list = new();
            list.Add(polygon); _drawnEntries.Add(entry);
        }
        foreach (int entry in _drawnEntries)
            if (!_mount.Field.ShowScreenPolygons(EntryKey(entry), _entryPolygons[entry]))
                throw new InvalidOperationException($"The battle's screen polygons at order entry {entry} cannot be drawn.");
        foreach (int entry in _shownEntries) if (!_drawnEntries.Contains(entry)) _mount.Field.HideScreenPolygons(EntryKey(entry));
        _shownEntries.Clear(); _shownEntries.UnionWith(_drawnEntries);
    }

    private static Vector4[] Corners(Vector4 tint) => [tint, tint, tint, tint];
    private static Vector2 Point((int X, int Y) p) => new(p.X, p.Y);

    /// <summary>A semi-transparency rate as the screen polygons draw it: 0 averages (half alpha), 1 adds, 2 subtracts, 3 adds
    /// a quarter; -1 opaque.</summary>
    private static (Vector4 Tint, string Blend) Blended(float r, float g, float b, int rate) => rate switch
    {
        1 => (new Vector4(r, g, b, 1), "add"),
        2 => (new Vector4(r, g, b, 1), "subtract"),
        3 => (new Vector4(r * .25f, g * .25f, b * .25f, 1), "add"),
        0 => (new Vector4(r, g, b, .5f), "mix"),
        _ => (new Vector4(r, g, b, 1), "mix"),
    };

    // ---- live VRAM pictures ------------------------------------------------------------------------------------------

    /// <summary>A picture read from the battle's VRAM, registered with the stage under its name and read again when the VRAM
    /// under it is written.</summary>
    private sealed class LivePictureEntry(string name, (int X, int Y, int Width, int Height)[] reads, Func<RasterImage> render)
    {
        public readonly string Name = name;
        public readonly (int X, int Y, int Width, int Height)[] Reads = reads;
        public readonly Func<RasterImage> Render = render;
        public bool Stale = true;
    }
    private readonly Dictionary<string, LivePictureEntry> _livePictures = new(StringComparer.Ordinal);

    private void LivePicturesWritten(int x, int y, int width, int height)
    {
        foreach (var picture in _livePictures.Values)
        {
            if (picture.Stale) continue;
            foreach (var r in picture.Reads)
                if (x < r.X + r.Width && r.X < x + width && y < r.Y + r.Height && r.Y < y + height) { picture.Stale = true; break; }
        }
    }

    /// <summary>The picture <paramref name="name"/>, made (or read again, when stale) and registered with the stage.</summary>
    private string LivePicture(string name, Func<(int X, int Y, int Width, int Height)[]> reads, Func<RasterImage> render, bool model = true)
    {
        if (!_livePictures.TryGetValue(name, out var picture)) _livePictures[name] = picture = new LivePictureEntry(name, reads(), render);
        if (picture.Stale)
        {
            // A model's picture may be sampled as pixel art by the presentation (SetPixelArtModels); a sprite's part and a
            // swatch stay exact.
            if (model) _mount.Field.RegisterModelTexture(name, picture.Render());
            else _mount.Field.RegisterTexture(name, picture.Render());
            picture.Stale = false;
        }
        return name;
    }

    private static (int X, int Y, int Width, int Height) Clamped(int x, int y, int width, int height) =>
        (x, y, Math.Min(width, PsxVram.Width - x), Math.Min(height, PsxVram.Height - y));

    /// <summary>A texture page through a CLUT as the GPU reads it (256 x 256 texels, wrapping at 1024 words; texel or palette
    /// word 0 transparent): <paramref name="kind"/> 0 every texel, 1 only texels without STP, 2 only those with it, 3 every
    /// texel with the STP ones at half alpha (an average over the frame).</summary>
    private string PagePicture(int page, int clut, int kind)
    {
        page &= 0x19f; if ((page >> 7 & 3) == 2) clut = 0;
        int depth = page >> 7 & 3, tx = (page & 15) * 64, ty = (page >> 4 & 1) * 256, cx = (clut & 63) * 16, cy = clut >> 6 & 0x1ff;
        return LivePicture($"bpage:{page:x3}:{clut:x4}:{kind}", () =>
        {
            var area = VramPictureSet.PageWords(page, 0, 0, 256, 256);
            var reads = new List<(int, int, int, int)> { Clamped(area.X, area.Y, area.Width, area.Height) };
            if (depth < 2) reads.Add(Clamped(cx, cy, depth == 0 ? 16 : 256, 1));
            return reads.ToArray();
        }, () =>
        {
            var pixels = new byte[256 * 256 * 4]; var words = Vram.Words;
            for (int v = 0; v < 256; v++)
                for (int u = 0; u < 256; u++)
                {
                    int row = (ty + v) & 511;
                    ushort word = depth == 2 ? words[row * 1024 + ((tx + u) & 1023)]
                        : words[cy * 1024 + ((cx + (words[row * 1024 + ((tx + u / (depth == 0 ? 4 : 2)) & 1023)] >> (depth == 0 ? (u & 3) * 4 : (u & 1) * 8) & (depth == 0 ? 15 : 255))) & 1023)];
                    var target = pixels.AsSpan((v * 256 + u) * 4, 4);
                    PsxVram.Color(word, target, kind == 3);
                    if (kind is 1 or 2 && ((word & 0x8000) != 0) != (kind == 2)) target[3] = 0;
                }
            return new RasterImage(256, 256, RasterFormat.Rgba8, pixels);
        });
    }

    /// <summary>A part's texels as the GPU samples them: texture page (x (page &amp; f) * 64, y (page &amp; 10h) * 16, depth
    /// bits 7..8: 4-bit, 8-bit or direct), u .. u + w - 1, v .. v + h - 1 (wrapping in the page), CLUT (x (clut &amp; 3f) *
    /// 16, y clut &gt;&gt; 6); colour word 0 is transparent. Null for an empty part.</summary>
    private string? PartPicture(int u, int v, int w, int h, int page, int clut)
    {
        if (w <= 0 || h <= 0) return null;
        int px = (page & 0xf) * 64, py = (page & 0x10) << 4, depth = (page >> 7) & 3, cx = (clut & 0x3f) * 16, cy = (clut >> 6) & 0x1ff;
        return LivePicture($"bpart:{u}:{v}:{w}:{h}:{page:x}:{clut:x}", () =>
        {
            var reads = new List<(int, int, int, int)> { Clamped(px, py, 64, 256) };
            if (depth < 2) reads.Add(Clamped(cx, cy, depth == 0 ? 16 : 256, 1));
            return reads.ToArray();
        }, () =>
        {
            var pixels = new byte[w * h * 4];
            for (int row = 0; row < h; row++)
                for (int column = 0; column < w; column++)
                {
                    int tu = (u + column) & 0xff, tv = (py + ((v + row) & 0xff)) & 0x1ff; ushort colour;
                    if (depth == 0) colour = Vram[(cx + ((Vram[(px + tu / 4) & 0x3ff, tv] >> (tu % 4 * 4)) & 0xf)) & 0x3ff, cy];
                    else if (depth == 1) colour = Vram[(cx + ((Vram[(px + tu / 2) & 0x3ff, tv] >> (tu % 2 * 8)) & 0xff)) & 0x3ff, cy];
                    else colour = Vram[(px + tu) & 0x3ff, tv];
                    if (colour != 0) PsxVram.Color(colour, pixels.AsSpan((row * w + column) * 4, 4));
                }
            return new RasterImage(w, h, RasterFormat.Rgba8, pixels);
        }, model: false);
    }

    /// <summary>The 8 x 8 texels at (3f0h, 1f0h) (4-bit, two words per row of eight) through the CLUT at (3f0h, 1eeh): the
    /// swatch f9 3d captured, which the ribbons sample.</summary>
    private string Swatch() => LivePicture("bswatch", () => [(0x3f0, 0x1f0, 2, 8), (0x3f0, 0x1ee, 16, 1)], () =>
    {
        var pixels = new byte[8 * 8 * 4];
        for (int row = 0; row < 8; row++)
            for (int column = 0; column < 8; column++)
            {
                int index = (Vram[0x3f0 + column / 4, 0x1f0 + row] >> (column % 4 * 4)) & 0xf;
                ushort colour = Vram[0x3f0 + index, 0x1ee];
                if (colour != 0) PsxVram.Color(colour, pixels.AsSpan((row * 8 + column) * 4, 4));
            }
        return new RasterImage(8, 8, RasterFormat.Rgba8, pixels);
    }, model: false);

    // ---- the frame ---------------------------------------------------------------------------------------------------

    /// <summary>The frame's view matrix 8004fbb8: the camera's view with the scene shake (800c354c) in its translation.</summary>
    private GteMatrix FrameView()
    {
        var cam = Playback.Camera; var v = cam.View(); var s = cam.ShakeOffset;
        return v with { TX = v.TX + s.X, TY = v.TY + s.Y, TZ = v.TZ + s.Z };
    }

    private (int X, int Y) Screen(in GteMatrix view, int x, int y, int z) =>
        FieldProjection.RotTransPers(view, (x, y, z), BattleCamera.ScreenDistance, Playback.Camera.GeomOffsetX, Playback.Camera.GeomOffsetY);

    private readonly List<BattleEffectTask> _drawOrder = new();
    private int[]? _splineWeights;

    /// <summary>Once per battle frame: every sprite object, flat primitive and module drawing, task by task in the kernel's
    /// draw list order (8001c9f8: the newest object first), then the frame's polygons on screen.</summary>
    private void PresentDrawings()
    {
        _screenPolygons.Clear();
        var frame = FrameView();
        _drawOrder.Clear(); _drawOrder.AddRange(Playback.Vm.Tasks);
        _drawOrder.Sort(static (a, b) => b.Serial.CompareTo(a.Serial));
        foreach (var task in _drawOrder)
        {
            if (task.Released) continue;
            if (SpriteRoutine(task) is var routine and not 0) { DrawSpritePieces(task, routine, frame); continue; }
            if (task.ModuleDrawing == null && PresentFlat(task, frame)) continue;
            switch (task.ModuleDrawing)
            {
                case BattleWaveDrawing wave: PresentWave(wave, frame); break;
                case BattleStretchDrawing stretch: PresentStretch(stretch, frame); break;
                case BattleTrailDrawing trail: PresentTrail(trail, frame); break;
                case BattleRibbonDrawing ribbon: PresentRibbon(ribbon, frame); break;
                case BattleShatterDrawing shatter: PresentShatter(shatter, frame); break;
            }
        }
        ShowScreenPolygons();
    }

    // ---- sprite objects ----------------------------------------------------------------------------------------------

    private readonly List<SpritePiecePacket> _piecePackets = new();

    /// <summary>Drawing types whose kernel draw routine is 80025258 (table 8004fd40: types 0, 5, 6 and 0eh).</summary>
    private static bool SpriteDrawingType(int type) => type is 0 or 5 or 6 or 0xe;

    /// <summary>The draw routine that draws <paramref name="task"/> as a sprite object, or 0 when another routine draws it (a
    /// module drawing, a flat primitive, a model) or none.</summary>
    private uint SpriteRoutine(BattleEffectTask task)
    {
        if (task.Released || task.ModuleDrawing != null || task.Ticker == BattleEffectTicker.ModuleDrawing) return 0;
        // 800ba984 / 801e9978 make their objects with the tick 800bac50 and the draw 800bab0c. A Gear's body record
        // (800afb4c) is no sprite object: its Gear draws.
        if (task.Ticker == BattleEffectTicker.Sprite)
            return Array.IndexOf(Playback.Bodies, task) is var slot && slot >= 0 && Playback.Sprites[slot] != task ? 0 : 0x800bab0cu;
        if (task.DrawRoutine != 0) return 0;
        return SpriteDrawingType((int)((task.U32(0x40) >> 13) & 0xf)) ? 0x80025258u : 0;
    }

    /// <summary>8002526c..8002531c: a sprite's +2e from its place through the frame's view (0 when FLAG bit 15 is set).</summary>
    private int SpriteEntryOf(BattleEffectTask task, in GteMatrix frame) =>
        Playback.Camera.CuedSpriteEntry(PsxGte.RotTrans(frame, task.S16(2), task.S16(6), task.S16(0xa)).Z, (short)task.S16(0x30));

    /// <summary>A task's order-table entry as the module draws compute it (module 2 801fc09c..801fc198, module 4
    /// 801fc57c..801fc678): the sprite's +2e; for a screen-space sprite (+3c bit 24) fffh with +3c bit 25, else its bias
    /// +30; with +3c bit 29 its parent's (+70) +2e.</summary>
    private int ModuleEntry(BattleEffectTask task, in GteMatrix frame)
    {
        uint flags = task.U32(0x3c);
        if ((flags & 0x01000000u) != 0) return (flags & 0x02000000u) != 0 ? 0xfff : task.S16(0x30);
        if ((flags & 0x20000000u) != 0 && task.Parent is { } parent) return SpriteEntryOf(parent, frame);
        return SpriteEntryOf(task, frame);
    }

    private void DrawSpritePieces(BattleEffectTask task, uint routine, in GteMatrix frame)
    {
        // 800bab0c..800bab20 / 80025270..80025294: nothing while 800c3664 holds the combatants (the effect tasks only with +b0 bit 8).
        if (Playback.Vm.CombatantsFrozen && (routine == 0x800bab0c || (task.U32(0xb0) & 0x100) != 0)) return;
        int stored = SpriteEntryOf(task, frame);
        task.Set16(0x2e, stored);
        uint mode = task.U32(0x3c);
        int h = BattleCamera.ScreenDistance, ox = Playback.Camera.GeomOffsetX, oy = Playback.Camera.GeomOffsetY;
        _piecePackets.Clear();
        int entry;
        if (routine == 0x80025258 && (mode & 0x01000000u) != 0)
        {
            // 80025320..800253b0: camera space, no 8001e148 and no shadow.
            entry = (mode & 0x02000000u) != 0 ? 0xfff : task.S16(0x30);
            if (!BattleCamera.EntryDrawn(entry)) return;
            RedrawObject(task);
            var matrix = BattleEffectVm.ObjectMatrix(task) with { TX = task.S16(2), TY = task.S16(6), TZ = task.S16(0xa) };
            SpritePieces.Project(task, matrix, h, ox, oy, _piecePackets);
            Link(task, entry, _piecePackets.Count);
            return;
        }
        entry = routine == 0x80025258 && (mode & 0x20000000u) != 0
            ? (task.Parent ?? throw new InvalidOperationException($"Battle sprite {task.Name} files at its parent's entry (+3c bit 29, 800253d0) and has no parent (+70).")).S16(0x2e)
            : stored;
        if (!BattleCamera.EntryDrawn(entry)) return;
        // 8001e298: 8001e148 (80022038, the place), 8001e3d8, 8001e9bc.
        RedrawObject(task);
        var sprite = SpritePieces.Place(task, BattleEffectVm.ObjectMatrix(task), frame);
        SpritePieces.Project(task, sprite, h, ox, oy, _piecePackets);
        int parts = _piecePackets.Count;
        if ((mode & 4) != 0) SpritePieces.Shadow(task, frame, h, ox, oy, _piecePackets);
        Link(task, entry, parts);
    }

    /// <summary>80022038: with +3c bit 28 the object's matrix +0c is built again (80022090) and the bit cleared.</summary>
    private static void RedrawObject(BattleEffectTask task)
    {
        if ((task.U32(0x3c) & 0x10000000u) == 0) return;
        BattleEffectVm.ObjectRotation(task);
        task.Set32(0x3c, task.U32(0x3c) & ~0x10000000u);
    }

    /// <summary>The packets of <see cref="_piecePackets"/> in link order as screen polygons: the first <paramref name="parts"/>
    /// are the parts (at their entries, <see cref="SpritePieces.Entry"/>), the rest the shadow's (at <paramref name="entry"/>).
    /// A semi-transparent packet draws its texels without STP opaque and blends those with it at the page's rate; the list is
    /// drawn last-added first, so the blended layer is added before the opaque one.</summary>
    private void Link(BattleEffectTask task, int entry, int parts)
    {
        for (int index = 0; index < _piecePackets.Count; index++)
        {
            var p = _piecePackets[index];
            int at = index >= parts ? entry : SpritePieces.Entry(task, entry, p);
            Vector2[] corners = [new(p.X0, p.Y0), new(p.X1, p.Y1), new(p.X2, p.Y2), new(p.X3, p.Y3)];
            Vector2[] uv = [new(p.U0 / 256f, p.V0 / 256f), new(p.U1 / 256f, p.V1 / 256f), new(p.U2 / 256f, p.V2 / 256f), new(p.U3 / 256f, p.V3 / 256f)];
            Vector4 Colour(float scale, float alpha) => p.Raw ? new Vector4(scale, scale, scale, alpha)
                : new Vector4((p.Colour & 0xff) / 128f * scale, (p.Colour >> 8 & 0xff) / 128f * scale, (p.Colour >> 16 & 0xff) / 128f * scale, alpha);
            if (!p.SemiTransparent) { AddPolygon(at, PagePicture(p.Page, p.Clut, 0), corners, uv, Corners(Colour(1, 1)), "mix", SpriteLift); continue; }
            // Rate 0 averages: one layer, the STP texels at half alpha over the frame, the others opaque.
            if (p.Rate == 0) { AddPolygon(at, PagePicture(p.Page, p.Clut, 3), corners, uv, Corners(Colour(1, 1)), "mix", SpriteLift); continue; }
            var (_, blend) = Blended(1, 1, 1, p.Rate);
            float gain = p.Rate == 3 ? .25f : 1f;
            AddPolygon(at, PagePicture(p.Page, p.Clut, 2), corners, uv, Corners(Colour(gain, 1)), blend, SpriteLift);
            AddPolygon(at, PagePicture(p.Page, p.Clut, 1), corners, uv, Corners(Colour(1, 1)), "mix", SpriteLift);
        }
    }

    // ---- flat primitives ---------------------------------------------------------------------------------------------

    /// <summary>The colour and semi-transparency of a flat primitive: colour +28..+2a, code +2b (bit 1 semi-transparent),
    /// <paramref name="rate"/> the DR_TPAGE's rate (-1: none was set).</summary>
    private static (Vector4 Tint, string Blend) FlatLook(BattleEffectTask task, int rate)
    {
        float r = task.U8(0x28) / 255f, g = task.U8(0x29) / 255f, b = task.U8(0x2a) / 255f;
        return Blended(r, g, b, (task.U8(0x2b) & 2) == 0 ? -1 : rate < 0 ? 0 : rate);
    }

    /// <summary>The entry a flat primitive files at: RotTransPers' otz of the place (SZ3 &gt;&gt; 2) &gt;&gt; [80050100].</summary>
    private static int FlatEntry(BattleEffectTask task, in GteMatrix view) => BattleCamera.FlatEntry(PsxGte.RotTrans(view, task.S16(2), task.S16(6), task.S16(0xa)).Z);

    /// <summary>A task's flat primitive (types 8 / 9, the lines 800b5df4 / 800b6004) at its order-table entry; false when the
    /// task has none. Each files its packet, then its DR_TPAGE, at the place's flat entry: no depth bias and no range gate.</summary>
    private bool PresentFlat(BattleEffectTask task, in GteMatrix frame)
    {
        if (task.Frame != 0) return false;
        int type = (int)((task.U32(0x40) >> 13) & 0xf);
        switch (task.DrawRoutine)
        {
            case 0x800b5df4:
            {
                // 800b5e60..800b5e94: the task's matrix (camera space with +3c bit 24, else the frame's view) projects both
                // points; the entry is the first one's.
                var view = (task.U32(0x3c) & 0x01000000u) != 0 ? CameraSpace : frame;
                int shift = task.U16(0x36) + 8;
                var from = Screen(view, task.S16(2), task.S16(6), task.S16(0xa));
                var to = Screen(view, (short)(task.S16(2) - (task.S32(0xc) >> shift)), (short)(task.S16(6) - (task.S32(0x10) >> shift)), (short)(task.S16(0xa) - (task.S32(0x14) >> shift)));
                int bits = task.U8(0x3c) >> 5;
                AddLine(FlatEntry(task, view), from, to, FlatLook(task, bits == 0 ? -1 : (bits - 1) & 3));
                return true;
            }
            case 0x800b6004:
            {
                var parent = task.Parent ?? throw new InvalidOperationException($"Battle effect task {task.Name} draws a line to its parent (800b6004) and has none.");
                var from = Screen(frame, task.S16(2), task.S16(6), task.S16(0xa));
                var to = Screen(frame, parent.S16(2), parent.S16(6), parent.S16(0xa));
                int bits = task.U8(0x3c) >> 5;
                AddLine(FlatEntry(task, frame), from, to, FlatLook(task, bits == 0 ? -1 : (bits - 1) & 3));
                return true;
            }
            case 0: break;
            default: return false;
        }
        if (type == 8)
        {
            var at = Screen(frame, task.S16(2), task.S16(6), task.S16(0xa));
            AddRectangle(FlatEntry(task, frame), at.X, at.Y, 1, 1, FlatLook(task, (int)(task.U32(0x3c) >> 5) & 3));
            return true;
        }
        if (type == 9)
        {
            // RotTransPers3 (8004a67c) of (place, place + (+36, 0, 0), place): the entry is the third's (the place's).
            var at = Screen(frame, task.S16(2), task.S16(6), task.S16(0xa));
            var edge = Screen(frame, (short)(task.S16(2) + task.U16(0x36)), task.S16(6), task.S16(0xa));
            int side = edge.X - at.X; if (side == 0) side = 1; if (side < 0) side = -side;
            AddRectangle(FlatEntry(task, frame), at.X - side / 2, at.Y - side / 2, side, side, FlatLook(task, (int)(task.U32(0x3c) >> 5) & 3));
            return true;
        }
        return false;
    }

    /// <summary>A TILE / one run of a line: an untextured rectangle of whole pixels at an entry.</summary>
    private void AddRectangle(int entry, int x, int y, int width, int height, (Vector4 Tint, string Blend) look)
        => AddPolygon(entry, null, [new(x, y), new(x + width, y), new(x, y + height), new(x + width, y + height)], WholeUv, Corners(look.Tint), look.Blend);

    /// <summary>A one-pixel LINE_F2 rasterised as runs of pixels along its major axis (both end points drawn), at an entry.</summary>
    private void AddLine(int entry, (int X, int Y) from, (int X, int Y) to, (Vector4 Tint, string Blend) look)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y, steps = Math.Max(Math.Abs(dx), Math.Abs(dy));
        if (steps == 0) { AddRectangle(entry, from.X, from.Y, 1, 1, look); return; }
        bool major = Math.Abs(dx) >= Math.Abs(dy);
        int runStart = 0; int RunKey(int n) => major ? (int)MathF.Round(from.Y + (float)dy * n / steps) : (int)MathF.Round(from.X + (float)dx * n / steps);
        int key = RunKey(0);
        for (int n = 1; n <= steps + 1; n++)
        {
            int next = n <= steps ? RunKey(n) : int.MinValue;
            if (next == key) continue;
            int a = major ? from.X + dx * runStart / steps : from.Y + dy * runStart / steps, b = major ? from.X + dx * (n - 1) / steps : from.Y + dy * (n - 1) / steps;
            int low = Math.Min(a, b), length = Math.Abs(b - a) + 1;
            if (major) AddRectangle(entry, low, key, length, 1, look); else AddRectangle(entry, key, low, 1, length, look);
            runStart = n; key = next;
        }
    }

    // ---- module drawings ---------------------------------------------------------------------------------------------

    /// <summary>A part's colour word +10..+13 and semi-transparency: texel x colour / 128 unless the raw bit (code bit 0);
    /// semi-transparent (code bit 1) at the page's rate (bits 5..6).</summary>
    private static (Vector4 Tint, string Blend) PartLook(byte[] p, int at)
    {
        bool raw = (p[at + 0x13] & 1) != 0;
        float r = raw ? 1 : Math.Min(2f, p[at + 0x10] / 128f), g = raw ? 1 : Math.Min(2f, p[at + 0x11] / 128f), b = raw ? 1 : Math.Min(2f, p[at + 0x12] / 128f);
        return Blended(r, g, b, (p[at + 0x13] & 2) == 0 ? -1 : (p[at + 0xa] >> 5) & 3);
    }

    /// <summary>The sprite's primitive look (<see cref="SpritePrimitiveLook"/>, 8001f6b0) as a screen quad's colour and blend.</summary>
    private static (Vector4 Tint, string Blend) SpriteLookOf(BattleEffectTask sprite)
    {
        var look = SpritePrimitiveLook.Of(sprite);
        float r = look.Raw ? 1 : Math.Min(2f, look.Red / 128f), g = look.Raw ? 1 : Math.Min(2f, look.Green / 128f), b = look.Raw ? 1 : Math.Min(2f, look.Blue / 128f);
        return Blended(r, g, b, look.Rate);
    }

    private string? BuiltPartPicture(byte[] p, int n)
    {
        int at = n * SpriteBank.PartSize;
        return PartPicture(p[at + 4], p[at + 5], p[at + 6], p[at + 7], p[at + 0xa] | p[at + 0xb] << 8, p[at + 0xc] | p[at + 0xd] << 8);
    }

    private static int Shift(int phase, int amplitude) { int v = BattlingMath.Sin(phase) * amplitude; if (v < 0) v += 0xfff; return v >> 12; }

    /// <summary>Module 2's wave (draw 801fc020): the first built part of the sprite's current frame (object +30: x +0, y +2,
    /// u +4, v +5, w +6, h +7) redrawn in strips of four lines from the bottom up, each strip's top corners shifted by
    /// rsin(phase) * amplitude &gt;&gt; 12 and its bottom corners by the strip below's; per strip the phase grows by the step
    /// (kept &lt;&lt; 8, itself growing by +48 / 256) and the amplitude by +40 / 256. The corners are shifted up by the sprite's
    /// +40 bits 8..12 and stand in the sprite's camera-facing frame (8001e148, scale +2c), projected by RotTransPers4; every
    /// strip is filed at the sprite's entry.</summary>
    private void PresentWave(BattleWaveDrawing wave, in GteMatrix frame)
    {
        var sprite = wave.Sprite; var p = sprite.Parts;
        if (sprite.Released || !sprite.PartsBuilt || sprite.PartCount == 0) return;
        int width = p[6], height = p[7], x0 = (short)(p[0] | p[1] << 8), y0 = (short)(p[2] | p[3] << 8);
        if (BuiltPartPicture(p, 0) is not { } picture) return;
        int entry = ModuleEntry(sprite, frame);
        if (!BattleCamera.EntryDrawn(entry)) return;
        int scaleShift = (int)((sprite.U32(0x40) >> 8) & 0x1f), scale = sprite.S16(0x2c);
        var centre = PsxGte.RotTrans(frame, sprite.S16(2), sprite.S16(6), sprite.S16(0xa));
        var at = CameraSpace with { TX = centre.X, TY = centre.Y, TZ = centre.Z };
        Vector2 Corner(int x, int y) { var q = FieldProjection.RotTransPers(at, ((short)((short)x << scaleShift) * scale >> 12, (short)((short)y << scaleShift) * scale >> 12, 0), BattleCamera.ScreenDistance, Playback.Camera.GeomOffsetX, Playback.Camera.GeomOffsetY); return new(q.X, q.Y); }
        int Depth(int x, int y) => PsxGte.RotTrans(at, (short)((short)x << scaleShift) * scale >> 12, (short)((short)y << scaleShift) * scale >> 12, 0).Z;
        var (tint, blend) = SpriteLookOf(sprite);
        int phase = wave.Phase, amplitude = wave.Amplitude << 8, step = wave.PhaseStep << 8;
        int previous = Shift(phase, wave.Amplitude);
        for (int s4 = y0 + height - 4; y0 < s4; s4 -= 4)
        {
            int shift = Shift(phase, amplitude >> 8);
            int row = height + s4, top = y0 + height + s4;
            // 801fc498..801fc4b0: a strip whose RotTransPers4 FLAG has bit 15 (its bottom corners' MAC0) is not filed.
            if (row >= 0 && row + 4 <= height && !Playback.Camera.QuadDepthCueOverflow(Depth(x0 + previous, top + 4), Depth(x0 + width + previous, top + 4)))
            {
                float v0 = row / (float)height, v1 = (row + 4) / (float)height;
                AddPolygon(entry, picture, [Corner(x0 + shift, top), Corner(x0 + width + shift, top), Corner(x0 + previous, top + 4), Corner(x0 + width + previous, top + 4)],
                    [new(0, v0), new(1, v0), new(0, v1), new(1, v1)], Corners(tint), blend);
            }
            previous = shift;
            phase += step >> 8; step += wave.PhaseStepGrowth; amplitude += wave.AmplitudeStep;
        }
    }

    /// <summary>Module 5's trail draw (801fc5c4): the task's built parts 16 times side by side, projected through the task's
    /// object matrix at the trail's start, each part a POLY_FT4 filed at its own entry.</summary>
    private void PresentTrail(BattleTrailDrawing trail, in GteMatrix frame)
    {
        var sprite = trail.Task; int count = sprite.PartCount;
        if (sprite.Released || !sprite.PartsBuilt || count == 0) return;
        var p = sprite.Parts; int shift = (int)((sprite.U32(0x40) >> 8) & 0x1f); short bias = (short)sprite.S16(0x30);
        var m = trail.Matrix(frame);
        Span<int> z = stackalloc int[4];
        foreach (int dx in trail.Offsets(BattleTrailDrawing.Width(p, count)))
            for (int n = 0; n < count; n++)
            {
                if (BattleTrailDrawing.PartCorners(p, n, dx, shift) is not { } v) continue;
                // RotTransPers4: v0, v1, v2, v3 to packet corners 0, 1, 3, 2.
                var screen = new Vector2[4];
                for (int k = 0; k < 4; k++) { z[k] = PsxGte.RotTrans(m, v[k].X, v[k].Y, 0).Z; screen[k] = Point(Screen(m, v[k].X, v[k].Y, 0)); }
                int entry = BattleCamera.QuadEntry(BattleCamera.QuadOtz(z[0], z[1], z[2], z[3]), bias);
                // 801fc410..801fc42c: FLAG bit 15 or an entry outside 1..fffh files nothing.
                if (Playback.Camera.QuadDepthCueOverflow(z[2], z[3]) || !BattleCamera.EntryDrawn(entry)) continue;
                if (BuiltPartPicture(p, n) is not { } picture) continue;
                var (tint, blend) = PartLook(p, n * SpriteBank.PartSize);
                AddPolygon(entry, picture, [screen[0], screen[1], screen[3], screen[2]], WholeUv, Corners(tint), blend);
            }
    }

    /// <summary>Module 4's stretch draw (801fc508): the sprite's built parts in the camera-facing frame at its place (scaled
    /// by +2c), repeated along x at the offset's whole y (+3e), each part a POLY_FT4, all filed at the sprite's entry. A
    /// screen-space sprite (+3c bit 24, drawn through its own matrix 80022038) is not drawn here.</summary>
    private void PresentStretch(BattleStretchDrawing stretch, in GteMatrix frame)
    {
        var sprite = stretch.Task; int count = sprite.PartCount;
        if (sprite.Released || !sprite.PartsBuilt || count == 0) return;
        if ((sprite.U32(0x3c) & 0x01000000u) != 0)
            throw new InvalidOperationException($"Battle stretch on {sprite.Name}: 801fc508 draws a screen-space sprite (+3c bit 24) through its own matrix (80022038), which is not ported.");
        int entry = ModuleEntry(sprite, frame);
        if (!BattleCamera.EntryDrawn(entry)) return;
        int shift = (int)((sprite.U32(0x40) >> 8) & 0x1f), scale = sprite.S16(0x2c);
        var centre = PsxGte.RotTrans(frame, sprite.S16(2), sprite.S16(6), sprite.S16(0xa));
        var at = new GteMatrix((short)scale, 0, 0, 0, (short)scale, 0, 0, 0, (short)scale, centre.X, centre.Y, centre.Z);
        var copies = stretch.Copies(sprite.Parts, count, (x, y) => Screen(at, x, y, 0).X);
        var p = sprite.Parts; int dy = (short)(stretch.Y >> 16);
        foreach (int dx in copies)
            for (int n = 0; n < count; n++)
            {
                var c = BattleStretchDrawing.PartCorners(p, n, dx, dy, shift);
                if (BuiltPartPicture(p, n) is not { } picture) continue;
                var (tint, blend) = PartLook(p, n * SpriteBank.PartSize);
                AddPolygon(entry, picture, [Point(Screen(at, c[0].X, c[0].Y, 0)), Point(Screen(at, c[1].X, c[1].Y, 0)), Point(Screen(at, c[2].X, c[2].Y, 0)), Point(Screen(at, c[3].X, c[3].Y, 0))], WholeUv, Corners(tint), blend);
            }
    }

    /// <summary>The ribbon a sprite draws behind or in front of it (ec 01; draw 800b56e4): its five drawn points through the
    /// spline walk 800c08cc in the owner's frame, each pair projected and drawn as 800b51b0's POLY_FT4: raw-textured from
    /// the swatch f9 3d captured, filed at the owner's +2e plus 2 (behind) or minus 2 (in front) by its layer byte.</summary>
    private void PresentRibbon(BattleRibbonDrawing ribbon, in GteMatrix frame)
    {
        var owner = ribbon.Owner; if (owner.Released) return;
        var weights = _splineWeights ??= new BattleOverlayTables(_disc).SplineWeights();
        var arctangent = Playback.Vm.Arctangent ?? throw new InvalidOperationException("The battle ribbon draws with the effect interpreter's arctangent table, which it has not set up.");
        string swatch = Swatch();
        int ownerEntry = SpriteEntryOf(owner, frame);
        var centre = PsxGte.RotTrans(frame, owner.S16(2), owner.S16(6), owner.S16(0xa));
        var at = CameraSpace with { TX = centre.X, TY = centre.Y, TZ = centre.Z };
        var points = new (short X, short Y, short Z)[5];
        for (int k = 0; k < 5; k++) points[k] = ((short)ribbon.Drawn[k].X, (short)ribbon.Drawn[k].Y, 0);
        ((int, int), (int, int))? previous = null; int n = 0;
        foreach (var (from, to) in BattleSpline.Segments(weights, points))
        {
            if (from == to) continue;
            int entry = BattleRibbonDrawing.Entry(ownerEntry, ribbon.OperandByte(n >> 3));
            if (!BattleCamera.EntryDrawn(entry)) continue;
            var a = Screen(at, (short)from.X, (short)from.Y, (short)from.Z); var b = Screen(at, (short)to.X, (short)to.Y, (short)to.Z);
            var q = BattleRibbonDrawing.Quad(arctangent, a, b, ribbon.Width, previous);
            var t = BattleRibbonDrawing.Texture(n, ribbon.SemiTransparency);
            Vector2 Uv(int u, int v) => new((u - 0xc0) / 8f, (v - 0xf0) / 8f);
            AddPolygon(entry, swatch, [Point(q.C0), Point(q.C1), Point(q.C2), Point(q.C3)], [Uv(t.U0, t.V0), Uv(t.U1, t.V0), Uv(t.U0, t.V1), Uv(t.U1, t.V1)], Corners(Vector4.One), "mix");
            previous = (q.C2, q.C3); n++;
        }
    }

    /// <summary>The shattered TMDs' primitives by bank (by reference) and header offset.</summary>
    private readonly Dictionary<(byte[] Model, int At), TmdPrimitive[]> _shatterPrimitives = new();

    /// <summary>Module 3's shatter draw (801fc1a8): per fragment its matrix and corner offsets projected into the fragment's
    /// own packet, the TMD primitive it was made from; every packet goes to entry 0, the frame's front.</summary>
    private void PresentShatter(BattleShatterDrawing shatter, in GteMatrix frame)
    {
        if (!_shatterPrimitives.TryGetValue((shatter.Model, shatter.ModelAt), out var primitives))
            _shatterPrimitives[(shatter.Model, shatter.ModelAt)] = primitives = PsxTmd.Decode(shatter.Model, shatter.ModelAt)[0].Primitives;
        int bits = (int)((shatter.Source.U32(0x3c) >> 5) & 7), rate = bits == 0 ? -1 : (bits - 1) & 3;
        for (int n = 0; n < shatter.Count; n++)
        {
            var p = primitives[n]; var at = shatter.FragmentMatrix(frame, n); var vectors = shatter.FragmentCorners(n);
            var screen = new Vector2[vectors.Length];
            for (int k = 0; k < vectors.Length; k++) screen[k] = Point(Screen(at, vectors[k].X, vectors[k].Y, vectors[k].Z));
            var (texture, uv, colours, blend) = ShatterLook(p, shatter.Colours.AsSpan(n * BattleModelPackets.Stride, BattleModelPackets.Stride), screen.Length, rate);
            AddPolygon(0, texture, screen, uv, colours, blend);
        }
    }

    /// <summary>A shattered TMD primitive's texture, corner u/v, colours (texel x colour / 128, untextured colour / 255; a raw
    /// texture ignores them) and blend (the model task's rate, else the page's).</summary>
    private (string? Texture, Vector2[] Uv, Vector4[] Colours, string Blend) ShatterLook(TmdPrimitive p, ReadOnlySpan<byte> packet, int corners, int rate)
    {
        var uv = new Vector2[corners]; var colours = new Vector4[corners];
        string? texture = null;
        bool textured = (p.Mode & 4) != 0;
        if (textured)
        {
            int u0 = 0xff, v0 = 0xff, u1 = 0, v1 = 0;
            for (int k = 0; k < corners; k++) { u0 = Math.Min(u0, p.Uv[k * 2]); v0 = Math.Min(v0, p.Uv[k * 2 + 1]); u1 = Math.Max(u1, p.Uv[k * 2]); v1 = Math.Max(v1, p.Uv[k * 2 + 1]); }
            int w = u1 - u0 + 1, h = v1 - v0 + 1;
            texture = PartPicture(u0, v0, w, h, p.TexturePage, p.Clut);
            for (int k = 0; k < corners; k++) uv[k] = new((p.Uv[k * 2] - u0) / (float)w, (p.Uv[k * 2 + 1] - v0) / (float)h);
        }
        for (int k = 0; k < corners; k++)
        {
            if (textured && (p.Mode & 1) != 0) { colours[k] = Vector4.One; continue; }
            int c = k * 3; float scale = textured ? 128f : 255f;
            colours[k] = new(packet[c] / scale, packet[c + 1] / scale, packet[c + 2] / scale, 1);
        }
        string blend = "mix";
        if ((p.Mode & 2) != 0)
        {
            int semi = rate >= 0 ? rate : (p.TexturePage >> 5) & 3;
            switch (semi)
            {
                case 1: blend = "add"; break;
                case 2: blend = "subtract"; break;
                case 3: blend = "add"; for (int k = 0; k < corners; k++) colours[k] = new(colours[k].X * .25f, colours[k].Y * .25f, colours[k].Z * .25f, 1); break;
                default: for (int k = 0; k < corners; k++) colours[k].W = .5f; break;
            }
        }
        return (texture, uv, colours, blend);
    }
}
