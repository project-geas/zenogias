// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Xeno.Battle;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Stages;

/// <summary>
/// The screen warp (c3 54, module 6) holds the battle frame while its own VSync loop runs (<see cref="BattleEffectVm.HoldFrame"/>,
/// one blank per frame), on a layer above everything (the battle's interface included), over its black clear. c3 54
/// copies the frame on screen to VRAM (2c0h, 100h) as 15-bit words (<see cref="BattleEffectVm.CaptureDisplay"/>: the
/// stage's screen frame read back at 320 x 224, each channel's top five bits). Each POLY_GT3 of
/// <see cref="BattleScreenWarp.Draw"/> is projected with H 200h and offset (a0h, 70h) and sorted into the 1000h-entry table
/// by otz &gt;&gt; 6 (ClearOTagR: the far entries drawn first, within an entry the last added first), textured from that
/// copy (every word's bit 15 set, so every texel blends), its corner colours / 128, semi-transparent at rate 0 (half the
/// texel over half the black). The two frames after the loop show the last warp frame; the third the cleared screen.
/// </summary>
public sealed partial class PortableBattleStage
{
    private const string WarpLayer = "battle_warp", WarpAtlas = "battle_warp_copy";
    private bool _warpShown;
    private OverlayLayer? _warpFrame;

    /// <summary>The blanks the next frame lasts: one while the screen warp holds the battle frame.</summary>
    private double FrameVblanks => Playback.Vm.ScreenWarp != null ? 1 : Clock.FrameVblanks;

    /// <summary>The frame on screen as 15-bit words (bit 15 clear), or null where nothing is shown (headless).</summary>
    private ushort[]? CaptureDisplay()
    {
        if (_mount.Field.CaptureScreen(320, 224) is not { } frame) return null;
        var pixels = frame.Pixels; var words = new ushort[320 * 224];
        for (int index = 0; index < words.Length; index++)
            words[index] = (ushort)((pixels[index * 4] >> 3) | ((pixels[index * 4 + 1] >> 3) << 5) | ((pixels[index * 4 + 2] >> 3) << 10));
        return words;
    }

    /// <summary>One held battle frame: the warp's tick and its layer.</summary>
    private void HoldWarpFrame()
    {
        var vm = Playback.Vm; var warp = vm.ScreenWarp!;
        bool looping = warp.FramesLeft > 0;
        vm.HoldFrame();
        if (looping) _warpFrame = WarpFrame(warp);
        else if (vm.ScreenWarp == null) _warpFrame = null;
        var layer = _warpFrame ?? BlackFrame();
        _mount.EffectsOverlay.SetLayer(WarpLayer, layer);
        _warpShown = true;
    }

    /// <summary>The warp layer leaves the screen when the battle frame goes on.</summary>
    private void EndWarp()
    {
        if (!_warpShown) return;
        _mount.EffectsOverlay.ClearLayer(WarpLayer);
        _warpShown = false; _warpFrame = null;
    }

    private static OverlayLayer BlackFrame()
    {
        var layer = new OverlayLayer { VirtualWidth = 320, VirtualHeight = 224, Order = 1000 };
        layer.Pin(OverlayPin.Center);
        layer.Rect(0, 0, 320, 224, new Rgba32(0, 0, 0, 255));
        return layer;
    }

    private OverlayLayer WarpFrame(BattleScreenWarp warp)
    {
        // The frame copy: VRAM (2c0h, 100h, 320, 224), 15-bit words as the GPU samples them (a zero word transparent).
        var pixels = new byte[320 * 224 * 4];
        for (int row = 0; row < 224; row++)
            for (int column = 0; column < 320; column++)
            {
                ushort word = Vram[BattleScreenWarp.CopyX + column, BattleScreenWarp.CopyY + row];
                if (word != 0) PsxVram.Color(word, pixels.AsSpan((row * 320 + column) * 4, 4));
            }
        _mount.EffectsOverlay.RegisterAtlas(WarpAtlas, new RasterImage(320, 224, RasterFormat.Rgba8, pixels));
        var layer = BlackFrame();
        var (matrix, triangles) = warp.Draw();
        var sorted = new List<(int Entry, int Order, Vector2[] Corners, Vector2[] Uv, Vector4[] Colours)>(triangles.Count);
        for (int n = 0; n < triangles.Count; n++)
        {
            var t = triangles[n]; var corners = new Vector2[4]; var uv = new Vector2[4]; var colours = new Vector4[4];
            for (int k = 0; k < 3; k++)
            {
                var (x, y, z) = t.Vectors[k];
                var p = FieldProjection.RotTransPers(matrix, (x, y, z), 0x200, 0xa0, 0x70); corners[k] = new(p.X, p.Y);
                int pageBase = t.PageX & 0x3c0;
                uv[k] = new((pageBase + t.Uv[k].U - BattleScreenWarp.CopyX) / 320f, t.Uv[k].V / 224f);
                colours[k] = new(t.Colours[k] / 128f, t.Colours[k] / 128f, t.Colours[k] / 128f, .5f);
            }
            // The overlay draws four corners as a strip (0, 1, 3, 2): the third corner twice makes the triangle.
            corners[3] = corners[2]; uv[3] = uv[2]; colours[3] = colours[2];
            // RotTransPers3 hands back the third corner's SZ / 4; the draw files the triangle at that >> 6.
            int sz = Math.Clamp(PsxGte.RotTrans(matrix, t.Vectors[2].X, t.Vectors[2].Y, t.Vectors[2].Z).Z, 0, 0xffff);
            sorted.Add(((sz >> 2) >> 6, n, corners, uv, colours));
        }
        sorted.Sort((a, b) => a.Entry != b.Entry ? b.Entry.CompareTo(a.Entry) : b.Order.CompareTo(a.Order));
        foreach (var s in sorted) layer.Quad(WarpAtlas, s.Corners, s.Uv, s.Colours);
        return layer;
    }
}
