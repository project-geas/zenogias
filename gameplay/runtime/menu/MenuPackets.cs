// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Xeno.Menu;

/// <summary>
/// One GPU packet as the menu program (kernel directory 16 file 3, base 801c5000) leaves it for DrawOTag: the words after
/// the order-table tag. The menu builds every packet with the executable's packet helpers (SetPolyFT4 80043cb0, SetSemiTrans
/// 80043bfc, SetShadeTex 80043c24, GetTPage 80043a1c, GetClut 80043a58) and links it with AddPrim (80043b48); this is that
/// packet, word for word, so the drawn list can be compared with the retail one.
/// </summary>
public sealed class MenuPacket
{
    public uint[] Words { get; }
    public MenuPacket(uint[] words) { if (words.Length == 0) throw new ArgumentException("An empty GPU packet."); Words = words; }
    public byte Code => (byte)(Words[0] >> 24);

    /// <summary>GetTPage (80043a1c): colour depth, blend rate, page origin.</summary>
    public static int Page(int depth, int blend, int x, int y) => (y & 0x200) << 2 | (x & 0x3ff) >> 6 | (y & 0x100) >> 4 | (blend & 3) << 5 | (depth & 3) << 7;
    /// <summary>GetClut (80043a58).</summary>
    public static int Clut(int x, int y) => y << 6 | x >> 4 & 0x3f;
    private static uint Point(int x, int y) => PsxMath.PackPoint(x, y);
    private static uint Texel(int u, int v, int high) => (uint)(byte)u | (uint)(byte)v << 8 | (uint)(ushort)high << 16;

    /// <summary>POLY_FT4 (code 2ch | 2 semi-transparent | 1 raw texture): corners in the GPU's order (0 top-left, 1 top-right,
    /// 2 bottom-left, 3 bottom-right as drawn when unflipped).</summary>
    public static MenuPacket TexturedQuad(ReadOnlySpan<(int X, int Y)> corners, ReadOnlySpan<(int U, int V)> texels, int clut, int page, int rgb, bool semi, bool raw) =>
        new([(uint)(0x2c | (semi ? 2 : 0) | (raw ? 1 : 0)) << 24 | (uint)rgb & 0xffffff,
            Point(corners[0].X, corners[0].Y), Texel(texels[0].U, texels[0].V, clut),
            Point(corners[1].X, corners[1].Y), Texel(texels[1].U, texels[1].V, page),
            Point(corners[2].X, corners[2].Y), Texel(texels[2].U, texels[2].V, 0),
            Point(corners[3].X, corners[3].Y), Texel(texels[3].U, texels[3].V, 0)]);
    /// <summary>POLY_F4 (code 28h | 2 semi-transparent).</summary>
    public static MenuPacket FlatQuad(ReadOnlySpan<(int X, int Y)> corners, int rgb, bool semi) =>
        new([(uint)(0x28 | (semi ? 2 : 0)) << 24 | (uint)rgb & 0xffffff, Point(corners[0].X, corners[0].Y), Point(corners[1].X, corners[1].Y), Point(corners[2].X, corners[2].Y), Point(corners[3].X, corners[3].Y)]);
    /// <summary>POLY_G4 (code 38h | 2 semi-transparent), one colour per corner.</summary>
    public static MenuPacket ShadedQuad(ReadOnlySpan<(int X, int Y)> corners, ReadOnlySpan<int> rgb, bool semi) =>
        new([(uint)(0x38 | (semi ? 2 : 0)) << 24 | (uint)rgb[0] & 0xffffff, Point(corners[0].X, corners[0].Y), (uint)rgb[1] & 0xffffff, Point(corners[1].X, corners[1].Y),
            (uint)rgb[2] & 0xffffff, Point(corners[2].X, corners[2].Y), (uint)rgb[3] & 0xffffff, Point(corners[3].X, corners[3].Y)]);
    /// <summary>POLY_GT4 (code 3ch | 2 semi-transparent | 1 raw texture): corners in the GPU's order, one colour per corner,
    /// texels as <see cref="TexturedQuad"/>.</summary>
    public static MenuPacket ShadedTexturedQuad(ReadOnlySpan<(int X, int Y)> corners, ReadOnlySpan<(int U, int V)> texels, ReadOnlySpan<int> rgb, int clut, int page, bool semi, bool raw) =>
        new([(uint)(0x3c | (semi ? 2 : 0) | (raw ? 1 : 0)) << 24 | (uint)rgb[0] & 0xffffff, Point(corners[0].X, corners[0].Y), Texel(texels[0].U, texels[0].V, clut),
            (uint)rgb[1] & 0xffffff, Point(corners[1].X, corners[1].Y), Texel(texels[1].U, texels[1].V, page),
            (uint)rgb[2] & 0xffffff, Point(corners[2].X, corners[2].Y), Texel(texels[2].U, texels[2].V, 0),
            (uint)rgb[3] & 0xffffff, Point(corners[3].X, corners[3].Y), Texel(texels[3].U, texels[3].V, 0)]);
    /// <summary>LINE_F2 (code 40h | 2 semi-transparent): one segment.</summary>
    public static MenuPacket Line((int X, int Y) from, (int X, int Y) to, int rgb, bool semi) =>
        new([(uint)(0x40 | (semi ? 2 : 0)) << 24 | (uint)rgb & 0xffffff, Point(from.X, from.Y), Point(to.X, to.Y)]);
    /// <summary>A flat poly-line (code 48h | 2 semi-transparent): its vertices, then the terminator 55555555h.</summary>
    public static MenuPacket PolyLine(ReadOnlySpan<(int X, int Y)> points, int rgb, bool semi)
    {
        var words = new uint[points.Length + 2]; words[0] = (uint)(0x48 | (semi ? 2 : 0)) << 24 | (uint)rgb & 0xffffff;
        for (int i = 0; i < points.Length; i++) words[i + 1] = Point(points[i].X, points[i].Y);
        words[^1] = 0x55555555; return new(words);
    }
    /// <summary>DR_MODE (SetDrawMode): the draw-mode word (E1h: texture page, dither, draw-to-display) and the texture window
    /// (E2h).</summary>
    public static MenuPacket DrawMode(int page, bool dither, bool drawDisplayed, uint window) =>
        new([0xe1000000u | (uint)page & 0x9ff | (dither ? 0x200u : 0) | (drawDisplayed ? 0x400u : 0), 0xe2000000u | window & 0xfffff]);

    /// <summary>The packet's GPU commands, one canonical line each (the retail oracle prints the same).</summary>
    public IEnumerable<string> Lines()
    {
        int at = 0;
        string P(int i) { uint w = Words[i]; return $"({(short)(w & 0xffff)},{(short)(w >> 16)})"; }
        string T(int i) { uint w = Words[i]; return $"({w & 0xff},{w >> 8 & 0xff})"; }
        while (at < Words.Length)
        {
            uint word = Words[at]; int code = (int)(word >> 24); var line = new StringBuilder(code.ToString("x2", CultureInfo.InvariantCulture));
            int size;
            if (code is >= 0x2c and <= 0x2f) { line.Append($" {word & 0xffffff:x6} {P(at + 1)}{P(at + 3)}{P(at + 5)}{P(at + 7)} {T(at + 2)}{T(at + 4)}{T(at + 6)}{T(at + 8)} clut={Words[at + 2] >> 16:x4} page={Words[at + 4] >> 16 & 0xffff:x4}"); size = 9; }
            else if (code is >= 0x30 and <= 0x33) { line.Append($" {word & 0xffffff:x6},{Words[at + 2] & 0xffffff:x6},{Words[at + 4] & 0xffffff:x6} {P(at + 1)}{P(at + 3)}{P(at + 5)}"); size = 6; }
            else if (code is >= 0x20 and <= 0x23) { line.Append($" {word & 0xffffff:x6} {P(at + 1)}{P(at + 2)}{P(at + 3)}"); size = 4; }
            else if (code is >= 0x28 and <= 0x2b) { line.Append($" {word & 0xffffff:x6} {P(at + 1)}{P(at + 2)}{P(at + 3)}{P(at + 4)}"); size = 5; }
            else if (code is >= 0x38 and <= 0x3b) { line.Append($" {word & 0xffffff:x6},{Words[at + 2] & 0xffffff:x6},{Words[at + 4] & 0xffffff:x6},{Words[at + 6] & 0xffffff:x6} {P(at + 1)}{P(at + 3)}{P(at + 5)}{P(at + 7)}"); size = 8; }
            else if (code is >= 0x3c and <= 0x3f) { line.Append($" {word & 0xffffff:x6},{Words[at + 3] & 0xffffff:x6},{Words[at + 6] & 0xffffff:x6},{Words[at + 9] & 0xffffff:x6} {P(at + 1)}{P(at + 4)}{P(at + 7)}{P(at + 10)} {T(at + 2)}{T(at + 5)}{T(at + 8)}{T(at + 11)} clut={Words[at + 2] >> 16:x4} page={Words[at + 5] >> 16 & 0xffff:x4}"); size = 12; }
            else if (code is >= 0x40 and <= 0x43) { line.Append($" {word & 0xffffff:x6} {P(at + 1)}{P(at + 2)}"); size = 3; }
            else if (code is >= 0x64 and <= 0x67) { line.Append($" {word & 0xffffff:x6} {P(at + 1)} {T(at + 2)} clut={Words[at + 2] >> 16:x4} {P(at + 3)}"); size = 4; }
            else if (code is >= 0x60 and <= 0x63) { line.Append($" {word & 0xffffff:x6} {P(at + 1)} {P(at + 2)}"); size = 3; }
            else if (code is >= 0x48 and <= 0x4b)
            {
                // A flat poly-line: its vertices up to the terminator (5xxx5xxxh).
                int end = at + 1; line.Append($" {word & 0xffffff:x6} ");
                while (end < Words.Length && (Words[end] & 0xf000f000) != 0x50005000) line.Append(P(end++));
                size = end + 1 - at;
            }
            else if (code is 0xe1 or 0xe2 or 0xe3 or 0xe4 or 0xe5 or 0xe6) { line.Append($" {word & 0xffffff:x6}"); size = 1; }
            else if (word == 0) { at++; continue; }
            else throw new InvalidOperationException($"GPU command {code:x2} has no canonical form.");
            yield return line.ToString(); at += size;
        }
    }
}

/// <summary>
/// The menu's order table: 16 entries (ClearOTagR, 80044ad8, over the draw buffer +70h), each primitive linked at the head of
/// its entry by AddPrim, drawn (DrawOTag from entry 15, 80044bd0 at 801c7d4c) entry 15 first and within an entry the
/// last-linked first.
/// </summary>
public sealed class MenuOrderTable
{
    public const int Entries = 16;
    private readonly List<MenuPacket>[] _entries = new List<MenuPacket>[Entries];
    public MenuOrderTable() { for (int i = 0; i < Entries; i++) _entries[i] = new(); }
    public void Clear() { foreach (var entry in _entries) entry.Clear(); }
    /// <summary>AddPrim(ot + entry, packet).</summary>
    public void Add(int entry, MenuPacket packet) => _entries[entry].Add(packet);
    /// <summary>AddPrim(ot + ElementEntry, packet).</summary>
    public void AddElement(MenuPacket packet) => Add(MenuMainScreen.ElementEntry, packet);
    /// <summary>The packets in the order the GPU draws them.</summary>
    public IEnumerable<MenuPacket> Drawn()
    {
        for (int entry = Entries - 1; entry >= 0; entry--)
            for (int index = _entries[entry].Count - 1; index >= 0; index--) yield return _entries[entry][index];
    }
}
