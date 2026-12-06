// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Field;

/// <summary>Where the windows' frame (8008004c) links its GPU packets (AddPrim into the field's window order-table entry)
/// and loads its text strips (LoadImage 80044894).</summary>
public interface IFieldWindowSink
{
    void Link(MenuPacket packet);
    void Upload(int x, int y, int width, int height, ReadOnlySpan<ushort> words);
}

/// <summary>One frame's window packets in link order and the strips loaded, in order; <see cref="Drawn"/> is the GPU's
/// order (the last linked first).</summary>
public sealed class FieldWindowFrame : IFieldWindowSink
{
    public readonly List<MenuPacket> Linked = new();
    public readonly List<(int X, int Y, int Width, int Height, ushort[] Words)> Uploads = new();
    public void Link(MenuPacket packet) => Linked.Add(packet);
    public void Upload(int x, int y, int width, int height, ReadOnlySpan<ushort> words) => Uploads.Add((x, y, width, height, words[..(width * height)].ToArray()));
    public IEnumerable<MenuPacket> Drawn() { for (int index = Linked.Count - 1; index >= 0; index--) yield return Linked[index]; }
    public void Clear() { Linked.Clear(); Uploads.Clear(); }
}

/// <summary>
/// The drawing half of the field's dialogue windows, as the field overlay builds and links it. Every packet is the one retail
/// keeps in its window record (800c26b0 + 0x498*i) and links into the window entry of the field's order table:
/// <list type="bullet">
/// <item>8007decc / 8007ee0c (field entry) set the static words: the frame's eight sprites (SetSprt 80043d14 + SetSemiTrans,
/// colour 0x808080, texel (0x80, 0xc0), CLUT GetClut(0x100, 0xf4), size from the overlay's rectangles 800ade9c, each after a
/// draw mode with page GetTPage(0, 2, 0x280, 0x1f0) and the same rectangle as its texture window); the fill (SetTile
/// 80043d64 + SetSemiTrans, colour 800594d4: (0x88, 0x76, 0x54) from New Game 8001bb74) after a draw mode with that page
/// and no window; the continue marker and the choice cursor (SetSprt, 0x808080, texel (0x80, 0xc0), CLUT GetClut(0x100,
/// 0xf6), 12 x 8 and 8 x 12, pages GetTPage(0, 0, 0x298 / 0x288, 0x1c0), windows from 800adf04 / 800adedc); the portrait
/// (SetPolyFT4, 0x808080, page GetTPage(1, 0, 0x2c0, 0x100) and a draw mode with it and window (0, 0, 255, 255)); the
/// record's separator draw mode (page GetTPage(0, 0, 0x300, 0x100), window (0, 0, 255, 255)).</item>
/// <item>8007f5ac (the opener) sets the portrait picture k (texels 800adf34[k] + 0x40, CLUT GetClut(0, 0xe0 + k)).</item>
/// <item>8008004c each frame: the window animation (800ade98 counts frames, every fourth one 800ade94 steps through five
/// frames); per drawn window the text (80034888: <see cref="TextLines"/>), the separator, the window (8007e1c0:
/// <see cref="Window"/>); at the end the draw mode 800b1df4 (page GetTPage(0, 0, 0x380, 0x100)).</item>
/// </list>
/// Texture windows are SetDrawMode's (800454dc: 80045c10, E2h from the rectangle's x/8, y/8 and -w/8, -h/8 low bytes; no
/// rectangle leaves the word 0).
/// </summary>
public sealed class FieldWindowPackets
{
    public readonly record struct Rectangle(int X, int Y, int Width, int Height);

    /// <summary>800ade9c: the frame pieces' texture windows and sizes (top-left corner, right edge, top-right corner, left
    /// edge, bottom-left corner, top edge, bottom-right corner, bottom edge).</summary>
    public readonly Rectangle[] Pieces = new Rectangle[8];
    /// <summary>800adedc / 800adf04: the choice cursor's and the continue marker's five animation frames.</summary>
    public readonly Rectangle[] Cursor = new Rectangle[5], Marker = new Rectangle[5];
    /// <summary>800adf34: the portrait pictures' texel origins (u, v), six pictures (three slots, two sides).</summary>
    public readonly (int U, int V)[] Portraits = new (int, int)[6];
    /// <summary>800adf54: the text strips' VRAM origins per window (80032f54's a1, a2 at 8007fcc0).</summary>
    public readonly (int X, int Y)[] TextStrips = new (int, int)[4];
    /// <summary>800594d4: the fill colour New Game sets (8001bb74..8001bb90), copied into the fill tiles at field entry.</summary>
    public (int R, int G, int B) FillColour { get; init; } = (0x88, 0x76, 0x54);

    public const int FramePage = 0x5a, MarkerPage = 0x1a, CursorPage = 0x1a, PortraitPage = 0x9b, SeparatorPage = 0x1c, EndPage = 0x1e;
    public const int FrameClut = 0xf4 << 6 | 0x100 >> 4, MarkerClut = 0xf6 << 6 | 0x100 >> 4;
    /// <summary>80033698(0x100, 0xf0) at field load (800775a4): the text palette at (256, 240), CLUTs for even and odd strip lines.</summary>
    public const int PaletteX = 0x100, PaletteY = 0xf0;
    public const ushort TextClutEven = PaletteY << 6 | PaletteX >> 4, TextClutOdd = PaletteY << 6 | (PaletteX + 0x10) >> 4;

    public FieldWindowPackets(byte[] overlay)
    {
        Rectangle Read(uint address)
        {
            int at = Xeno.Disc.FieldVram.OverlayOffset(overlay, address);
            if (at < 0 || at + 8 > overlay.Length) throw new InvalidDataException($"Field overlay too short for the window rectangle at {address:x8}.");
            short S(int offset) => BinaryPrimitives.ReadInt16LittleEndian(overlay.AsSpan(at + offset));
            return new(S(0), S(2), S(4), S(6));
        }
        for (int i = 0; i < 8; i++) Pieces[i] = Read(0x800ade9cu + (uint)i * 8);
        for (int i = 0; i < 5; i++) { Cursor[i] = Read(0x800adedcu + (uint)i * 8); Marker[i] = Read(0x800adf04u + (uint)i * 8); }
        for (int i = 0; i < 6; i++) { int at = Xeno.Disc.FieldVram.OverlayOffset(overlay, 0x800adf34u) + i * 4; Portraits[i] = (overlay[at], overlay[at + 2]); }
        for (int i = 0; i < 4; i++) { int at = Xeno.Disc.FieldVram.OverlayOffset(overlay, 0x800adf54u) + i * 4; TextStrips[i] = (BinaryPrimitives.ReadUInt16LittleEndian(overlay.AsSpan(at)), BinaryPrimitives.ReadUInt16LittleEndian(overlay.AsSpan(at + 2))); }
    }

    /// <summary>80033698(0x100, 0xf0): LoadImage of the executable's 32 text colours (80050190) at (256, 240).</summary>
    public static void UploadTextPalette(Xeno.Disc.PsxVram vram, byte[] executable) => UploadTextPalette(vram, executable, PaletteX, PaletteY);

    /// <summary>80033698(x, y): LoadImage of the executable's 32 text colours (80050190) at (x, y).</summary>
    public static void UploadTextPalette(Xeno.Disc.PsxVram vram, byte[] executable, int x, int y)
    {
        int offset = Xeno.Disc.XenoExecutable.FileOffset(executable, 0x80050190u);
        var palette = new ushort[32];
        for (int i = 0; i < 32; i++) palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(executable.AsSpan(offset + i * 2));
        vram.Write(x, y, 32, 1, palette);
    }

    /// <summary>80045c10 (SetDrawMode's texture window): E2h from the rectangle, 0 without one.</summary>
    public static uint TextureWindow(Rectangle? window) => window is not { } r ? 0u
        : 0xe2000000u | (uint)((r.X & 0xff) >> 3) << 10 | (uint)((r.Y & 0xff) >> 3) << 15 | (uint)((-r.Width & 0xff) >> 3) | (uint)((-r.Height & 0xff) >> 3) << 5;
    /// <summary>800454dc(dr, 0, 0, page, window): E1h with the page (no dither, no drawing to the shown area) and the window word.</summary>
    public static MenuPacket Mode(int page, Rectangle? window) => new([0xe1000000u | (uint)page & 0x9ff, TextureWindow(window)]);
    private static readonly Rectangle Whole = new(0, 0, 0xff, 0xff);

    /// <summary>The text draw modes (80032f54: +0x30 GetTPage(0, 0, x, y), +0x3c the page 0x40 words right; no window).</summary>
    public static MenuPacket TextMode(int vramX, int vramY) => Mode(MenuPacket.Page(0, 0, vramX, vramY), null);

    /// <summary>
    /// 80034888's links before its character step: from the top line (+0x16) on, the second sprite (+0x14, x + 0x100) of every
    /// line wider than 0x40 columns ((columns - 0x40) * 4 wide), the second page's draw mode (+0x3c), then the first sprite of
    /// every written line (columns * 4, at most 0x100). Each sprite: y + 14 * row, 13 high, texel ((x &amp; 0x3f) * 4, the
    /// strip's V), the strip's CLUT, raw except the highlighted row (+0x6e), the line colour of 80034800.
    /// </summary>
    public static void TextLines(FieldTextWindow text, IFieldWindowSink sink)
    {
        if (text.Slots.Length < text.Lines) throw new InvalidOperationException("The text window's line records are not set up (80032f54).");
        int colour = text.LineColour is { } c ? c.R | c.G << 8 | c.B << 16 : 0, u = (text.VramX & 0x3f) * 4;
        for (int pass = 0; pass < 2; pass++)
        {
            int line = text.Top;
            for (int row = 0; row < text.Lines; row++, line++)
            {
                if (line >= text.Lines) line = 0;
                int columns = text.LineColumns[line]; var slot = text.Slots[line];
                bool raw = text.Highlight != row;
                if (pass == 0 && columns > 0x40)
                    sink.Link(Sprite(colour, false, raw, text.X + 0x100, text.Y + 14 * row, u, slot.V, slot.Clut, (columns - 0x40) * 4, 13));
                if (pass == 1 && columns != 0)
                    sink.Link(Sprite(colour, false, raw, text.X, text.Y + 14 * row, u, slot.V, slot.Clut, columns > 0x40 ? 0x100 : columns * 4, 13));
            }
            if (pass == 0) sink.Link(TextMode(text.VramX + 0x40, text.Row));
        }
    }

    /// <summary>SPRT (code 64h | 2 semi-transparent | 1 raw).</summary>
    public static MenuPacket Sprite(int rgb, bool semi, bool raw, int x, int y, int u, int v, int clut, int width, int height) =>
        new([(uint)(0x64 | (semi ? 2 : 0) | (raw ? 1 : 0)) << 24 | (uint)rgb & 0xffffff, (uint)(ushort)x | (uint)(ushort)y << 16,
            (uint)(byte)u | (uint)(byte)v << 8 | (uint)(ushort)clut << 16, (uint)(ushort)width | (uint)(ushort)height << 16]);
    /// <summary>TILE (code 60h | 2 semi-transparent).</summary>
    public static MenuPacket Tile(int rgb, bool semi, int x, int y, int width, int height) =>
        new([(uint)(0x60 | (semi ? 2 : 0)) << 24 | (uint)rgb & 0xffffff, (uint)(ushort)x | (uint)(ushort)y << 16, (uint)(ushort)width | (uint)(ushort)height << 16]);

    /// <summary>The window animation of 8008004c's start: 800ade98 + 1; on a multiple of four 800ade94 + 1, back to 0 at 5.</summary>
    public static void Animate(FieldDialogueWindows windows)
    {
        windows.AnimationTicks++;
        if ((windows.AnimationTicks & 3) == 0) windows.AnimationFrame++;
        if (windows.AnimationFrame >= 5) windows.AnimationFrame = 0;
    }

    /// <summary>The record's separator draw mode (800c2698 + 0x498*i + 12*buffer), linked between the text and the window.</summary>
    public static MenuPacket Separator() => Mode(SeparatorPage, Whole);
    /// <summary>800b1df4 + 0xc0 * [800adb08]: linked after every window.</summary>
    public static MenuPacket End() => Mode(EndPage, Whole);

    /// <summary>
    /// 8007e1c0's links for a window whose rectangle this frame is <see cref="FieldDialogueWindow.Drawn"/> (x, y, w, h):
    /// <list type="bullet">
    /// <item>the continue marker when it shows (<see cref="FieldDialogueWindow.Marker"/>): sprite, then its draw mode (window
    /// 800adf04[frame]);</item>
    /// <item>without the frameless flag (+0x3f4 0x40) the eight frame pieces, each sprite then its draw mode: corners at
    /// (x-8, y-7), (x+w-8, y-7), (x-8, y+h-9), (x+w-8, y+h-9); edges top (x+8, y-7) and bottom (x+8, y+h-9) w-16 wide, left
    /// (x-8, y+9) and right (x+w-8, y+9) max(h-18, 0) high;</item>
    /// <item>the portrait when +0x47c is 1: at (x+4, y+4), or (x+w-a-4, y+4) on the right (+0x3f4 0x20), a = 0x40 or w-8
    /// when w-4 &lt; 0x40, b likewise from h; 8007e16c: on the left the corners run from x-1 to x-1+a, on the right from
    /// x+a back to x (mirrored); then its draw mode;</item>
    /// <item>the choice cursor while a choice runs on the newest window after its transition: at (x + 0x5a beside a left
    /// portrait, else x + 0x16, y + 8 + 14 * (cursor + first)), sprite then draw mode (window 800adedc[frame]);</item>
    /// <item>without the frameless flag the fill: a tile (x, y+1, w, h-2), then its draw mode.</item>
    /// </list>
    /// </summary>
    public void Window(FieldDialogueWindow window, int frame, IFieldWindowSink sink)
    {
        var (x, y, w, h) = window.Drawn;
        bool framed = (window.Flags & 0x40) == 0, right = (window.Flags & 0x20) != 0;
        if (window.Marker is { } marker)
        {
            sink.Link(Sprite(0x808080, false, false, marker.X, marker.Y, 0x80, 0xc0, MarkerClut, 12, 8));
            sink.Link(Mode(MarkerPage, Marker[frame]));
        }
        if (framed)
        {
            int edge = Math.Max(h - 0x12, 0);
            (int X, int Y, int W, int H)[] at =
            [
                (x - 8, y - 7, Pieces[0].Width, Pieces[0].Height), (x + w - 8, y + 9, Pieces[1].Width, edge),
                (x + w - 8, y - 7, Pieces[2].Width, Pieces[2].Height), (x - 8, y + 9, Pieces[3].Width, edge),
                (x - 8, y + h - 9, Pieces[4].Width, Pieces[4].Height), (x + 8, y - 7, w - 0x10, Pieces[5].Height),
                (x + w - 8, y + h - 9, Pieces[6].Width, Pieces[6].Height), (x + 8, y + h - 9, w - 0x10, Pieces[7].Height),
            ];
            for (int i = 0; i < 8; i++)
            {
                sink.Link(Sprite(0x808080, true, false, at[i].X, at[i].Y, 0x80, 0xc0, FrameClut, at[i].W, at[i].H));
                sink.Link(Mode(FramePage, Pieces[i]));
            }
        }
        if (window.PortraitShown == 1)
        {
            int across = w - 4 < 0x40 ? w - 8 : 0x40, down = h - 4 < 0x40 ? h - 8 : 0x40;
            int left = right ? x + w - across - 4 : x + 4, top = y + 4;
            int x0, x1;
            if (!right) { left -= 1; x0 = left; x1 = left + across; } else { x0 = left + across; x1 = left; }
            var (u, v) = Portraits[window.PortraitPicture];
            sink.Link(MenuPacket.TexturedQuad([(x0, top), (x1, top), (x0, top + down), (x1, top + down)], [(u, v), (u + 0x40, v), (u, v + 0x40), (u + 0x40, v + 0x40)],
                0xe0 + window.PortraitPicture << 6, PortraitPage, 0x808080, semi: false, raw: false));
            sink.Link(Mode(PortraitPage, Whole));
        }
        if (window.Choice == 0 && window.Age == 0 && window.Transition == 0)
        {
            int cx = window.PortraitShown == 1 && !right ? x + 0x5a : x + 0x16, cy = (window.ChoiceCursor + window.ChoiceFirst) * 14 + y + 8;
            sink.Link(Sprite(0x808080, false, false, cx, cy, 0x80, 0xc0, MarkerClut, 8, 12));
            sink.Link(Mode(CursorPage, Cursor[frame]));
        }
        if (framed)
        {
            var (r, g, b) = FillColour;
            sink.Link(Tile(r | g << 8 | b << 16, true, x, y + 1, w, h - 2));
            sink.Link(Mode(FramePage, null));
        }
    }
}
