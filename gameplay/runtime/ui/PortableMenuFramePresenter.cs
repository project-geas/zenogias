// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Ui;

/// <summary>
/// Backend-free PlayStation 1 menu packet presenter: decodes retail GPU DrawOTag packets (DR_MODE, DR_TWIN, DR_MOVE,
/// POLY_FT4/GT4/F3/F4/G3/G4, LINE_F2, SPRT, TILE) from <see cref="PsxVram"/> and submits them as an
/// <see cref="OverlayLayer"/> to any <see cref="IScreenOverlay"/>. Zero Godot references.
/// </summary>
public sealed class PortableMenuFramePresenter : IDisposable
{
    public static readonly Vector2 Frame = new(320f, 224f);
    private readonly record struct RectI(int X, int Y, int W, int H)
    {
        public bool Intersects(RectI o) => W > 0 && H > 0 && o.W > 0 && o.H > 0 && X < o.X + o.W && X + W > o.X && Y < o.Y + o.H && Y + H > o.Y;
    }

    private readonly IScreenOverlay _overlay;
    private readonly string _layerId;
    private readonly string _prefix;
    private readonly HashSet<string> _textures = new(StringComparer.Ordinal);
    private readonly List<string> _copies = new();
    private readonly Dictionary<string, (RectI Texels, RectI Colours)> _reads = new(StringComparer.Ordinal);
    private int _copySeq;

    public PsxVram? Vram { get; set; }
    public int DrawAreaX { get; set; }
    public int DrawAreaY { get; set; }

    public PortableMenuFramePresenter(IScreenOverlay overlay, string layerId, int order = 0)
    {
        _overlay = overlay;
        _layerId = layerId;
        _prefix = layerId + ":";
        Order = order;
    }

    public int Order { get; set; }

    public void Present(IEnumerable<MenuPacket> packets)
    {
        foreach (string copy in _copies) _overlay.UnregisterAtlas(copy);
        _copies.Clear();
        var layer = new OverlayLayer { VirtualWidth = Frame.X, VirtualHeight = Frame.Y, Order = Order };
        layer.Pin(OverlayPin.Center);

        int mode = 0;
        uint window = 0;
        var white = Vector4.One;
        Vector2[] zeroUv = [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero];
        Vector2[] unitUv = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY, Vector2.One];

        foreach (var packet in packets)
        {
            var w = packet.Words;
            int at = 0;
            while (at < w.Length)
            {
                int code = (int)(w[at] >> 24);
                if (code == 0xe1) { mode = (int)(w[at] & 0x7ff); at++; continue; }
                if (code == 0xe2) { window = w[at] & 0xfffff; at++; continue; }
                if (code is >= 0xe2 and <= 0xe6 || w[at] == 0 || code == 0x01) { at++; continue; }
                if (code == 0x80)
                {
                    int sx = (int)(w[at + 1] & 0xffff), sy = (int)(w[at + 1] >> 16);
                    int dx = (int)(w[at + 2] & 0xffff) - DrawAreaX, dy = (int)(w[at + 2] >> 16) - DrawAreaY;
                    int cw = (int)(w[at + 3] & 0xffff), ch = (int)(w[at + 3] >> 16);
                    if (Vram != null && cw > 0 && ch > 0)
                    {
                        var picture = Vram.DecodeDirect(sx, sy, cw, ch);
                        string id = $"{_prefix}copy:{++_copySeq}";
                        _overlay.RegisterAtlas(id, new RasterImage(cw, ch, RasterFormat.Rgba8, picture.Pixels));
                        _copies.Add(id);
                        var o = new Vector2(dx, dy);
                        layer.Quad(id, [o, o + new Vector2(cw, 0), o + new Vector2(0, ch), o + new Vector2(cw, ch)], unitUv, [white, white, white, white]);
                    }
                    at += 4; continue;
                }
                Vector2 P(int i) => new((short)(w[i] & 0xffff), (short)(w[i] >> 16));
                if (code is >= 0x2c and <= 0x2f or >= 0x3c and <= 0x3f)
                {
                    bool shaded = code >= 0x3c, semi = (code & 2) != 0, raw = (code & 1) != 0;
                    int stride = shaded ? 3 : 2;
                    int Xy(int corner) => at + 1 + corner * stride;
                    int Uv(int corner) => Xy(corner) + 1;
                    int clut = (int)(w[Uv(0)] >> 16), page = (int)(w[Uv(1)] >> 16 & 0xffff);
                    Span<int> us = [(int)(w[Uv(0)] & 0xff), (int)(w[Uv(1)] & 0xff), (int)(w[Uv(2)] & 0xff), (int)(w[Uv(3)] & 0xff)];
                    Span<int> vs = [(int)(w[Uv(0)] >> 8 & 0xff), (int)(w[Uv(1)] >> 8 & 0xff), (int)(w[Uv(2)] >> 8 & 0xff), (int)(w[Uv(3)] >> 8 & 0xff)];
                    int u0 = Math.Min(Math.Min(us[0], us[1]), Math.Min(us[2], us[3])), u1 = Math.Max(Math.Max(us[0], us[1]), Math.Max(us[2], us[3]));
                    int v0 = Math.Min(Math.Min(vs[0], vs[1]), Math.Min(vs[2], vs[3])), v1 = Math.Max(Math.Max(vs[0], vs[1]), Math.Max(vs[2], vs[3]));
                    int width = Math.Min(u1 - u0 + 1, 256 - u0), height = Math.Min(v1 - v0 + 1, 256 - v0);
                    int perWord = (page >> 7 & 3) switch { 0 => 4, 1 => 2, _ => 1 };
                    if ((page & 15) * 64 + (u0 + width - 1) / perWord >= 1024 && width > 1) width--;
                    int blend = page >> 5 & 3;
                    bool split = semi && blend != 0;
                    string texId = split ? Sprite(page, 0, clut, u0, v0, width, height, true) : Texture(page, clut, u0, v0, width, height, semi && blend == 0);
                    var tints = new Vector4[4];
                    for (int i = 0; i < 4; i++)
                    {
                        var tint = raw ? white : Shade(shaded ? w[at + i * 3] : w[at]);
                        if (semi && blend == 3) tint = new Vector4(tint.X * .25f, tint.Y * .25f, tint.Z * .25f, tint.W);
                        if (semi && (blend == 1 || blend == 3)) tint = new Vector4(tint.X, tint.Y, tint.Z, Math.Clamp(MathF.Max(tint.X, MathF.Max(tint.Y, tint.Z)), 0f, 1f));
                        tints[i] = tint;
                    }
                    var corners = new[] { P(Xy(0)), P(Xy(1)), P(Xy(2)), P(Xy(3)) };
                    var uv = new Vector2[4];
                    for (int i = 0; i < 4; i++) uv[i] = new((us[i] - u0) / (float)width, (vs[i] - v0) / (float)height);
                    if (split && (blend == 2 || tints[0].W > 0.5f)) layer.Quad(Sprite(page, 0, clut, u0, v0, width, height, false), corners, uv, raw ? tints : Unblended(tints, blend));
                    layer.Quad(texId, corners, uv, tints, semi ? Blend(blend) : OverlayBlend.Normal);
                    at += shaded ? 12 : 9;
                }
                else if (code is >= 0x20 and <= 0x23)
                {
                    var colour = Flat(w[at], (code & 2) != 0, mode);
                    layer.Quad(null, [P(at + 1), P(at + 2), P(at + 3), P(at + 3)], zeroUv, [colour, colour, colour, colour], (code & 2) != 0 ? Blend(mode >> 5 & 3) : OverlayBlend.Normal);
                    at += 4;
                }
                else if (code is >= 0x28 and <= 0x2b)
                {
                    var colour = Flat(w[at], (code & 2) != 0, mode);
                    layer.Quad(null, [P(at + 1), P(at + 2), P(at + 3), P(at + 4)], zeroUv, [colour, colour, colour, colour], (code & 2) != 0 ? Blend(mode >> 5 & 3) : OverlayBlend.Normal);
                    at += 5;
                }
                else if (code is >= 0x30 and <= 0x33)
                {
                    bool semi = (code & 2) != 0;
                    var c2 = Flat(w[at + 4], semi, mode);
                    layer.Quad(null, [P(at + 1), P(at + 3), P(at + 5), P(at + 5)], zeroUv, [Flat(w[at], semi, mode), Flat(w[at + 2], semi, mode), c2, c2], semi ? Blend(mode >> 5 & 3) : OverlayBlend.Normal);
                    at += 6;
                }
                else if (code is >= 0x38 and <= 0x3b)
                {
                    bool semi = (code & 2) != 0;
                    layer.Quad(null, [P(at + 1), P(at + 3), P(at + 5), P(at + 7)], zeroUv,
                        [Flat(w[at], semi, mode), Flat(w[at + 2], semi, mode), Flat(w[at + 4], semi, mode), Flat(w[at + 6], semi, mode)],
                        semi ? Blend(mode >> 5 & 3) : OverlayBlend.Normal);
                    at += 8;
                }
                else if (code is >= 0x40 and <= 0x4f)
                {
                    bool semi = (code & 2) != 0, poly = code >= 0x48;
                    var colour = Flat(w[at], semi, mode);
                    int end = poly ? at + 1 : at + 3;
                    if (poly) while (end < w.Length && (w[end] & 0xf000f000) != 0x50005000) end++;
                    var b = semi ? Blend(mode >> 5 & 3) : OverlayBlend.Normal;
                    for (int i = at + 1; i + 1 < end; i++) EmitSegment(layer, P(i), P(i + 1), colour, b, zeroUv);
                    at = poly ? end + 1 : at + 3;
                }
                else if (code is >= 0x64 and <= 0x67 or >= 0x74 and <= 0x77 or >= 0x7c and <= 0x7f)
                {
                    bool semi = (code & 2) != 0, raw = (code & 1) != 0, fixedSize = code >= 0x74;
                    var origin = P(at + 1);
                    int width = fixedSize ? (code >= 0x7c ? 16 : 8) : (int)(w[at + 3] & 0xffff);
                    int height = fixedSize ? width : (int)(w[at + 3] >> 16);
                    int u = (int)(w[at + 2] & 0xff), v = (int)(w[at + 2] >> 8 & 0xff), clut = (int)(w[at + 2] >> 16);
                    if (width > 0 && height > 0)
                    {
                        var tint = raw ? white : Shade(w[at]);
                        int blend = mode >> 5 & 3;
                        var corners = new[] { origin, origin + new Vector2(width, 0), origin + new Vector2(0, height), origin + new Vector2(width, height) };
                        if (!semi) layer.Quad(Sprite(mode, window, clut, u, v, width, height, null), corners, unitUv, [tint, tint, tint, tint]);
                        else
                        {
                            var applied = blend switch { 3 => new Vector4(tint.X * .25f, tint.Y * .25f, tint.Z * .25f, tint.W), 0 => new Vector4(tint.X, tint.Y, tint.Z, .5f), _ => tint };
                            layer.Quad(Sprite(mode, window, clut, u, v, width, height, false), corners, unitUv, [tint, tint, tint, tint]);
                            layer.Quad(Sprite(mode, window, clut, u, v, width, height, true), corners, unitUv, [applied, applied, applied, applied], Blend(blend));
                        }
                    }
                    at += fixedSize ? 3 : 4;
                }
                else if (code is >= 0x60 and <= 0x63)
                {
                    bool semi = (code & 2) != 0;
                    var origin = P(at + 1);
                    int width = (int)(w[at + 2] & 0xffff), height = (int)(w[at + 2] >> 16);
                    var colour = Flat(w[at], semi, mode);
                    if (width > 0 && height > 0)
                        layer.Quad(null, [origin, origin + new Vector2(width, 0), origin + new Vector2(0, height), origin + new Vector2(width, height)], zeroUv, [colour, colour, colour, colour], semi ? Blend(mode >> 5 & 3) : OverlayBlend.Normal);
                    at += 3;
                }
                else throw new InvalidOperationException($"The menu presenter has no drawing for GPU command {code:x2}.");
            }
        }
        _overlay.SetLayer(_layerId, layer);
    }

    public void Clear() => _overlay.ClearLayer(_layerId);

    private static Vector4[] Unblended(Vector4[] tints, int blend)
    {
        if (blend != 3) return tints;
        var opaque = new Vector4[4];
        for (int i = 0; i < 4; i++) opaque[i] = new Vector4(tints[i].X * 4f, tints[i].Y * 4f, tints[i].Z * 4f, tints[i].W);
        return opaque;
    }

    private static void EmitSegment(OverlayLayer layer, Vector2 from, Vector2 to, Vector4 colour, OverlayBlend blend, Vector2[] zeroUv)
    {
        var direction = to - from;
        bool steep = Math.Abs(direction.Y) > Math.Abs(direction.X);
        Vector2 a = from, b = to;
        if (steep ? a.Y > b.Y : a.X > b.X) (a, b) = (b, a);
        var along = steep ? new Vector2(0, 1) : new Vector2(1, 0);
        var across = steep ? new Vector2(1, 0) : new Vector2(0, 1);
        layer.Quad(null, [a, b + along, a + across, b + along + across], zeroUv, [colour, colour, colour, colour], blend);
    }

    internal static int MapMenuButton(string action) => action switch
    {
        "ui_right" => 0, "ui_down" => 1, "ui_left" => 2, "ui_up" => 3, "ui_accept" => 4, "ui_cancel" => 5,
        _ => -1,
    };

    private static OverlayBlend Blend(int rate) => rate switch { 2 => OverlayBlend.Subtract, 1 or 3 => OverlayBlend.Add, _ => OverlayBlend.Normal };
    private static Vector4 Shade(uint word) => new(Math.Min(2f, (word & 0xff) / 128f), Math.Min(2f, (word >> 8 & 0xff) / 128f), Math.Min(2f, (word >> 16 & 0xff) / 128f), 1f);
    private static Vector4 Flat(uint word, bool semi, int mode)
    {
        var c = new Vector4((word & 0xff) / 255f, (word >> 8 & 0xff) / 255f, (word >> 16 & 0xff) / 255f, 1f);
        if (!semi) return c;
        return (mode >> 5 & 3) switch { 0 => new Vector4(c.X, c.Y, c.Z, .5f), 2 => new Vector4(0f, 0f, 0f, MathF.Max(c.X, MathF.Max(c.Y, c.Z))), 3 => new Vector4(c.X * .25f, c.Y * .25f, c.Z * .25f, 1f), _ => c };
    }

    private string Texture(int page, int clut, int u, int v, int width, int height, bool semi)
    {
        string key = $"{_prefix}{page:x4}-{clut:x4}-{u}-{v}-{width}-{height}-{(semi ? 1 : 0)}";
        if (_textures.Contains(key)) return key;
        var vram = Vram ?? throw new InvalidOperationException("The menu presenter has no VRAM.");
        var picture = vram.DecodePage(page & 0x1ff, clut, u, v, width, height, semi);
        int depth = page >> 7 & 3, perWord = depth switch { 0 => 4, 1 => 2, _ => 1 }, pageX = (page & 0xf) * 64, pageY = (page >> 4 & 1) * 256;
        _reads[key] = (new RectI(pageX + u / perWord, pageY + v, (u + width - 1) / perWord - u / perWord + 1, height),
            depth < 2 ? new RectI((clut & 0x3f) * 16, clut >> 6 & 0x3ff, depth == 0 ? 16 : 256, 1) : default);
        _overlay.RegisterAtlas(key, new RasterImage(picture.Width, picture.Height, RasterFormat.Rgba8, picture.Pixels));
        _textures.Add(key);
        return key;
    }

    private string Sprite(int mode, uint window, int clut, int u, int v, int width, int height, bool? stp)
    {
        string key = $"{_prefix}s{mode & 0x1ff:x3}-{window:x5}-{clut:x4}-{u}-{v}-{width}-{height}-{(stp == null ? 2 : stp.Value ? 1 : 0)}";
        if (_textures.Contains(key)) return key;
        var vram = Vram ?? throw new InvalidOperationException("The menu presenter has no VRAM.");
        int maskX = (int)(window & 0x1f) * 8, maskY = (int)(window >> 5 & 0x1f) * 8, offsetX = (int)(window >> 10 & 0x1f) * 8, offsetY = (int)(window >> 15 & 0x1f) * 8;
        int depth = mode >> 7 & 3, perWord = depth switch { 0 => 4, 1 => 2, _ => 1 }, bits = 16 / perWord;
        int pageX = (mode & 0xf) * 64, pageY = (mode >> 4 & 1) * 256 + (mode >> 11 & 1) * 512, clutX = (clut & 0x3f) * 16, clutY = clut >> 6 & 0x1ff;
        var picture = new RgbaImage(width, height);
        for (int j = 0; j < height; j++)
            for (int i = 0; i < width; i++)
            {
                int tu = (u + i) & 0xff, tv = (v + j) & 0xff;
                tu = tu & ~maskX | offsetX & maskX; tv = tv & ~maskY | offsetY & maskY;
                int word = vram[(pageX + tu / perWord) & 0x3ff, (pageY + tv) & 0x1ff];
                int colour = perWord == 1 ? word : vram[(clutX + (word >> tu % perWord * bits & (1 << bits) - 1)) & 0x3ff, clutY];
                if (colour == 0 || stp is { } kept && ((colour & 0x8000) != 0) != kept) continue;
                PsxVram.Color((ushort)colour, picture.Pixels.AsSpan((j * width + i) * 4, 4));
                picture.Pixels[(j * width + i) * 4 + 3] = 255;
            }
        _reads[key] = (pageX + 256 / perWord > PsxVram.Width ? new RectI(0, pageY, PsxVram.Width, 256) : new RectI(pageX, pageY, 256 / perWord, 256), perWord == 1 ? default : new RectI(clutX, clutY, perWord == 4 ? 16 : 256, 1));
        _overlay.RegisterAtlas(key, new RasterImage(picture.Width, picture.Height, RasterFormat.Rgba8, picture.Pixels));
        _textures.Add(key);
        return key;
    }

    public void Invalidate()
    {
        foreach (string copy in _copies) _overlay.UnregisterAtlas(copy);
        _copies.Clear();
        foreach (string key in _textures) _overlay.UnregisterAtlas(key);
        _textures.Clear();
        _reads.Clear();
    }

    public void Invalidate(int x, int y, int width, int height)
    {
        var written = new RectI(x, y, width, height);
        List<string>? stale = null;
        foreach (var (key, (texels, colours)) in _reads)
            if (texels.Intersects(written) || colours.W > 0 && colours.Intersects(written)) (stale ??= new()).Add(key);
        if (stale == null) return;
        foreach (string key in stale) { _overlay.UnregisterAtlas(key); _textures.Remove(key); _reads.Remove(key); }
    }

    public void Dispose()
    {
        Clear();
        Invalidate();
    }
}

/// <summary>Tracks dirty VRAM write rectangles (up to 64 before falling back to full invalidation) and flushes them to a <see cref="PortableMenuFramePresenter"/>.</summary>
internal sealed class VramWriteTracker
{
    private readonly List<(int X, int Y, int W, int H)> _writes = new();
    private bool _overflow;

    public void Record(int x, int y, int width, int height)
    {
        if (_writes.Count < 64) _writes.Add((x, y, width, height));
        else _overflow = true;
    }

    public void Flush(PortableMenuFramePresenter presenter)
    {
        if (_overflow) presenter.Invalidate();
        else foreach (var (x, y, w, h) in _writes) presenter.Invalidate(x, y, w, h);
        _writes.Clear();
        _overflow = false;
    }
}
