// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Xeno.Menu;

/// <summary>
/// A window as its call site hands it to 801d397c(slot, x, y, w, h, opening, screenMatrix, entry, ornament): one of the
/// seven window slots (work[364h + 4*slot] its packet buffer), the rectangle of its fill, the order-table entry it is linked
/// to (+718h), +714h (set: drawn through the screen's matrix of 801d1d40 instead of its own) and +71dh, the ornament of
/// 801d3c4c. An opening window (the sixth argument) grows through 801d3b00 to the same rectangle.
/// </summary>
public readonly record struct MenuWindow(int Slot, int X, int Y, int Width, int Height, bool ScreenMatrix = false, int Entry = 4, bool Ornament = false);

/// <summary>
/// The menu program's window, built once per rectangle by 801d4d1c and linked every frame by 801d0c78. The builder keeps
/// screen-space vertex quads (801c851c: x - a0h, y - 70h, z 0, as SVECTORs) for each piece and the packets they are
/// projected into:
/// <list type="bullet">
/// <item>801d3db0: corner glyphs fdh, ffh, 102h, 104h (8002675c at the origin, the glyph's texels), each over a 16 x 16
/// quad around a corner: (x-8, y+8, 16, -16), (x+w+8, y+8, -16, -16), (x-8, y+h-8, 16, 16), (x+w+8, y+h-8, -16, 16).</item>
/// <item>801d3ff8 / 801d433c: top and bottom edges, two quads of half = (w-16)/2 each from x+8 (y-8 and y+h-8, 16 high),
/// texels (0,84h)-(7,94h) and (8,84h)-(fh,94h).</item>
/// <item>801d4688 / 801d49d0: left and right edges, two quads of half = (h-16)/2 each from y+8 (x-8 and x+w-8, 16 wide),
/// texels (10h,84h)-(20h,8bh) and (10h,8ch)-(20h,93h).</item>
/// <item>The edges' page and CLUT come from the first quad of glyphs feh, 103h, 100h, 101h (801c6e68 through 80026338 into
/// work+46ch..4c8h; 801e53cc builds the packets), the corners and edges are made semi-transparent and shaded at 80h by
/// 801e91c4.</item>
/// <item>801d3c4c (the ornament): glyph 105h at (x, y), 105h again mirrored vertically at (x, y+h-8) through 800263e4, and
/// 106h at (x, y+8), over (x, y, 8, 8), (x, y+h, 8, -8) and (x, y+8, 8, h-8).</item>
/// <item>The fill (801c851c over the rectangle): a semi-transparent POLY_G4 of 68h grey (801e53cc), then its draw mode
/// (SetDrawMode at +4f8h: texture page GetTPage(0, 0, work+47ch, work+480h), texture window (0,0,100h,100h)).</item>
/// </list>
/// 801d0c78 links the windows of slots 0..6 whose [work+33ch]+20h+slot is set: corners, the ornament (when +71dh), the
/// edges (top, bottom, left, right), the fill, the draw mode, each projected by RotTransPers4 (801d0954). A window
/// without +714h is projected through an identity rotation and translation (0, 0, 200h) of its own (801d0cd8..801d0d1c),
/// one with +714h through the screen's matrix (801d1d40: RotMatrix of work+1d8h, translation work+1e0h), which is the same
/// identity at z 200h once the screen's zoom (work+329h) has finished. With SetGeomOffset(160, 112) and SetGeomScreen(512)
/// (8001be14) the projection is then exactly (160 + vx, 112 + vy). A window opened with the opening flag grows through
/// 801d3b00 (<see cref="Grown"/>); one with +714h follows the screen's zoom (<see cref="Link(MenuProgram, MenuOrderTable,
/// IEnumerable{MenuWindow}, MenuScreenMatrix?)"/>).
/// </summary>
public static class MenuWindows
{
    public const int Slots = 7;
    private const int Grey = 0x686868, Shade = 0x808080;

    /// <summary>801d0c78: every open window in slot order, each into its own entry.</summary>
    public static void Link(MenuProgram program, MenuOrderTable table, IEnumerable<MenuWindow> windows) => Link(program, table, windows, null);

    /// <summary>801d0c78 with the screen's matrix (801d1d40) as this frame left it: the windows with +714h projected through
    /// it (<see cref="MenuScreenMatrix.Project"/>), the others at their places.</summary>
    public static void Link(MenuProgram program, MenuOrderTable table, IEnumerable<MenuWindow> windows, MenuScreenMatrix? matrix)
    {
        var open = new MenuWindow?[Slots];
        foreach (var window in windows)
        {
            if ((uint)window.Slot >= Slots) throw new ArgumentOutOfRangeException(nameof(windows), $"Window slot {window.Slot} is not one of the seven.");
            if (open[window.Slot] != null) throw new InvalidDataException($"Window slot {window.Slot} is open twice.");
            open[window.Slot] = window;
        }
        foreach (var window in open)
            if (window is { } shown)
            {
                Action<MenuPacket> add = packet => table.Add(shown.Entry, packet);
                Draw(program, shown, shown.ScreenMatrix && matrix != null ? matrix.Through(add) : add);
            }
    }

    /// <summary>One window's packets in 801d09f0's order (corners, ornament, edges), then the fill and draw mode (801d0c1c,
    /// 801d0c54).</summary>
    public static void Draw(MenuProgram program, MenuWindow window, Action<MenuPacket> add)
    {
        int x = window.X, y = window.Y, w = window.Width, h = window.Height;
        // 801d3db0: the corners keep their glyph's texels and take the quad's corners.
        (int Glyph, int X, int Y, int W, int H)[] corners = [(0xfd, x - 8, y + 8, 16, -16), (0xff, x + w + 8, y + 8, -16, -16), (0x102, x - 8, y + h - 8, 16, 16), (0x104, x + w + 8, y + h - 8, -16, 16)];
        foreach (var corner in corners) add(Reshape(GlyphPacket(program, corner.Glyph, 0, 0, mirrorY: false), corner.X, corner.Y, corner.W, corner.H, styled: true));
        if (window.Ornament)
        {
            add(Reshape(GlyphPacket(program, 0x105, x, y, mirrorY: false), x, y, 8, 8, styled: false));
            add(Reshape(GlyphPacket(program, 0x105, x, y + h - 8, mirrorY: true), x, y + h, 8, -8, styled: false));
            add(Reshape(GlyphPacket(program, 0x106, x, y + 8, mirrorY: false), x, y + 8, 8, h - 8, styled: false));
        }
        int across = Half(w), down = Half(h);
        var top = Edge(program, 0xfe); var bottom = Edge(program, 0x103); var left = Edge(program, 0x100); var right = Edge(program, 0x101);
        for (int part = 0; part < 2; part++) add(EdgePacket(top, x + 8 + part * across, y - 8, across, 16, 0, 0x84, 7, 0x94));
        for (int part = 0; part < 2; part++) add(EdgePacket(bottom, x + 8 + part * across, y + h - 8, across, 16, 8, 0x84, 0xf, 0x94));
        for (int part = 0; part < 2; part++) add(EdgePacket(left, x - 8, y + 8 + part * down, 16, down, 0x10, 0x84, 0x20, 0x8b));
        for (int part = 0; part < 2; part++) add(EdgePacket(right, x + w - 8, y + 8 + part * down, 16, down, 0x10, 0x8c, 0x20, 0x93));
        add(MenuPacket.ShadedQuad([(x, y), (x + w, y), (x, y + h), (x + w, y + h)], [Grey, Grey, Grey, Grey], semi: true));
        add(MenuPacket.DrawMode(MenuPacket.Page(0, 0, top.PageX, top.PageY), false, false, 0));
    }

    /// <summary>
    /// A slot flagged for linking (work[33ch]+20h+slot) before 801d397c has built it: 801d0c78 links its packets as the
    /// program's set-up left them (801e53cc: every vertex 0, projected to the screen's centre (a0h, 70h); the edges raw with
    /// texels 0 and colour ffffffh, their pages and CLUTs set; the grey fill; the draw mode) and no corners, into the entry its
    /// record's +718h holds before the build: 0, the last drawn.
    /// </summary>
    public static void Unbuilt(MenuProgram program, MenuOrderTable table, int slot, int entry = 0)
    {
        void Add(MenuPacket packet) => table.Add(entry, packet);
        (int, int)[] centre = [(0xa0, 0x70), (0xa0, 0x70), (0xa0, 0x70), (0xa0, 0x70)];
        (int, int)[] origin = [(0, 0), (0, 0), (0, 0), (0, 0)];
        var top = Edge(program, 0xfe);
        foreach (var source in new[] { top, Edge(program, 0x103), Edge(program, 0x100), Edge(program, 0x101) })
            for (int part = 0; part < 2; part++)
                Add(MenuPacket.TexturedQuad(centre, origin, MenuPacket.Clut(source.ClutX, source.ClutY), MenuPacket.Page(source.Depth, 0, source.PageX, source.PageY), 0xffffff, semi: false, raw: true));
        Add(MenuPacket.ShadedQuad(centre, [Grey, Grey, Grey, Grey], semi: true));
        Add(MenuPacket.DrawMode(MenuPacket.Page(0, 0, top.PageX, top.PageY), false, false, 0));
    }

    /// <summary>
    /// 801d3b00, the windows' opening element (one call a frame while [33ch]+27h+slot is set and the record's +11h is clear):
    /// the current width (+8) and height (+ah) each grow by 20h up to the window's (+4, +6), and the window is rebuilt
    /// (801d4d1c) at that size about the rectangle's centre: x + w/2 - current w/2, y + h/2 - current h/2 (halfword shifts).
    /// <paramref name="calls"/>: the element's calls so far (1 on the first frame the window shows).
    /// </summary>
    public static MenuWindow Grown(MenuWindow window, int calls)
    {
        if (calls <= 0) throw new ArgumentOutOfRangeException(nameof(calls), "A growing window shows from the element's first call.");
        int w = Math.Min(window.Width, 0x20 * calls), h = Math.Min(window.Height, 0x20 * calls);
        return window with { X = (ushort)(window.X + (window.Width >> 1) - (w >> 1)), Y = (ushort)(window.Y + (window.Height >> 1) - (h >> 1)), Width = w, Height = h };
    }

    /// <summary>The call of 801d3b00 that finds both axes grown and sets +11h (the window open; 801d2fd8 stops waiting):
    /// the first call k with 20h*k reaching both the width and the height.</summary>
    public static int OpeningCalls(MenuWindow window) => Math.Max((window.Width + 0x1f) / 0x20, (window.Height + 0x1f) / 0x20);

    /// <summary>(n - 16) / 2, rounded toward zero (801d3ff8: srl 31, addu, sra 1).</summary>
    private static int Half(int size) => PsxMath.Half((short)(size - 16));

    /// <summary>80026338: a glyph's first quad as the edge packets use it: depth, CLUT origin, and the page origin with the
    /// texel origin folded in ((tx &amp; ffc0h) + u / (depth ? 4 : 16), (ty &amp; ff00h) + v).</summary>
    private readonly record struct EdgeSource(int Depth, int ClutX, int ClutY, int PageX, int PageY);
    private static EdgeSource Edge(MenuProgram program, int glyph)
    {
        var q = program.Glyphs[glyph][0];
        int u = (short)q.U;
        return new(q.Depth, q.ClutX, q.ClutY, (short)(q.PageX & 0xffc0) + (q.Depth != 0 ? u >> 2 : u >> 4), (short)(q.PageY & 0xff00) + q.V);
    }

    private static MenuPacket EdgePacket(EdgeSource source, int x, int y, int width, int height, int u0, int v0, int u1, int v1) =>
        MenuPacket.TexturedQuad(Corners(x, y, width, height), [(u0, v0), (u1, v0), (u0, v1), (u1, v1)],
            MenuPacket.Clut(source.ClutX, source.ClutY), MenuPacket.Page(source.Depth, 0, source.PageX, source.PageY), Shade, semi: true, raw: false);

    /// <summary>801c851c's vertex quad projected at (160 + vx, 112 + vy): (x, y), (x+w, y), (x, y+h), (x+w, y+h), as halfwords.</summary>
    private static (int X, int Y)[] Corners(int x, int y, int width, int height) =>
        [((short)x, (short)y), ((short)(x + width), (short)y), ((short)x, (short)(y + height)), ((short)(x + width), (short)(y + height))];

    /// <summary>A piece's glyph packet with its corners replaced by the projected quad; 801e91c4 for the frame pieces
    /// (semi-transparent, shaded at 80h).</summary>
    private static MenuPacket Reshape(MenuPacket glyph, int x, int y, int width, int height, bool styled)
    {
        var words = (uint[])glyph.Words.Clone();
        var corners = Corners(x, y, width, height);
        for (int i = 0; i < 4; i++) words[1 + 2 * i] = PsxMath.PackPoint(corners[i].X, corners[i].Y);
        if (styled) words[0] = (uint)(0x2e << 24) | Shade;
        return new MenuPacket(words);
    }

    /// <summary>The one packet of a one-quad glyph: 8002675c, or 800263e4 with its vertical mirror (<see cref="GlyphTable.EmitMirrored"/>).</summary>
    private static MenuPacket GlyphPacket(MenuProgram program, int glyph, int x, int y, bool mirrorY)
    {
        var pieces = program.Glyphs[glyph];
        if (pieces.Length != 1) throw new InvalidDataException($"Window glyph {glyph:#x} has {pieces.Length} quads; the window keeps one packet for it.");
        MenuPacket? packet = null;
        if (!mirrorY) program.Glyphs.Emit(p => packet = p, glyph, x, y); else program.Glyphs.EmitMirrored(p => packet = p, glyph, x, y, 0x1000, false, true);
        return packet!;
    }
}
