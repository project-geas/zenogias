// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>
/// The tables 800861d0 reads, at their battle-overlay addresses: the thirteen seven-byte input patterns (pointer table
/// 800c3160), each command loadout's Deathblow row table (pointer table 800c31ac: bytes 0..12 the patterns' rows, 13..19
/// the rows two inputs on, 20..22 three inputs on), the learned-bit masks 800c3468 (80089c6c) and the second level's
/// dispatch (jump table 800702f0 into the ladder 80086728..80086740: entry p adds one per step to the end, a target past
/// the ladder shows nothing).
/// </summary>
public sealed class DeathblowDisplayTables
{
    public const int Patterns = 13, Width = 7, RowBytes = 23, Loadouts = 12;
    public byte[][] Codes { get; }
    public byte[][] Rows { get; }
    public int[] Masks { get; }
    /// <summary>Per pattern, the second level's step count s1 (row byte 13h - s1), or -1.</summary>
    public int[] Second { get; }
    /// <summary>800c34cc: a Gear's Deathblow row by chain index ((tier + 1) * 3 + input, 0ch.. for level 4).</summary>
    public byte[] GearRows { get; }

    private DeathblowDisplayTables(byte[][] codes, byte[][] rows, int[] masks, int[] second, byte[] gearRows) { Codes = codes; Rows = rows; Masks = masks; Second = second; GearRows = gearRows; }

    public static DeathblowDisplayTables Read(BattleOverlayTables overlay)
    {
        var codes = new byte[Patterns][];
        for (uint i = 0; i < Patterns; i++) codes[i] = overlay.PointerBytes(overlay.Word(0x800c3160 + 4 * i), Width).ToArray();
        var rows = new byte[Loadouts][];
        for (uint i = 0; i < Loadouts; i++) rows[i] = overlay.PointerBytes(overlay.Word(0x800c31ac + 4 * i), RowBytes).ToArray();
        var masks = new int[16];
        for (uint i = 0; i < 16; i++) masks[i] = (ushort)overlay.Half(0x800c3468 + 2 * i);
        // 800866fc: s3 < 9 dispatches through 800702f0; the ladder 80086728.. adds one per instruction up to 80086740.
        uint ladderStart = overlay.IsJapanese ? 0x80085a34u : 0x80086728u;
        uint ladderEnd = overlay.IsJapanese ? 0x80085a4cu : 0x80086740u;
        uint ladderSkip = overlay.IsJapanese ? 0x80085c04u : 0x800868fcu;
        var second = new int[Patterns];
        for (uint p = 0; p < Patterns; p++)
        {
            if (p >= 9) { second[p] = -1; continue; }
            uint target = overlay.Word(0x800702f0 + 4 * p);
            second[p] = target >= ladderStart && target <= ladderEnd && (target & 3) == 0 ? (int)((ladderEnd - target) / 4) : -1;
            if (second[p] < 0 && target != ladderSkip) throw new InvalidDataException($"Unverified Deathblow display dispatch {target:x8} for pattern {p}.");
        }
        return new(codes, rows, masks, second, overlay.Bytes(0x800c34cc, 16).ToArray());
    }
}

/// <summary>
/// The on-foot Deathblow input display: 800861d0(kind, slot), run by the attack page's handler after every accepted input
/// (80081f80), builds it and sets work2 + a8h; 80074eec links it every frame of HUD mode 1 until the turn ends (800800e8
/// clears +a8h):
/// <list type="bullet">
/// <item>The input codes so far (the new one appended, [800c3eac] + 2cch, count +2d6h); while a Deathblow has triggered this
/// turn (+2e4h) the last one is ffh for the pattern search, which finds the first of the thirteen patterns equal to the
/// seven codes.</item>
/// <item>Each code's icon (0 5dh, 2 5eh, 3 5fh) through 80076a10 at (50h + 10h * i, d0h) into the icon pool
/// ([800d2db4] + 5640h, quads counted at +5d81h).</item>
/// <item>A pattern matched whose row (loadout row byte p) is learned (80089c6c: the character's word 8006ecf4 &amp; 800c3468[row])
/// while the X command is enabled (+20h of the slot's command flags): before a trigger the X icon (glyph 7) after the
/// codes, the row's name (80086028) beside it; after one, the name in the trigger's column; then the chain +2dch = row +
/// 8.</item>
/// <item>Otherwise the rows two inputs on (row byte 13h - s1 of the pattern's ladder step) with the 1-AP and X commands
/// enabled: glyphs 8 and 7 at (54h / 64h + 10h * n, d0h - 10h * line) and the name, and three inputs on (row bytes 14h
/// .. 16h for patterns 0, 1, 3) with the 2-AP and X commands enabled: glyphs 9 and 7 at 58h / 68h.</item>
/// <item>80086028(slot, line, column, row, buffer, offset): the name (80033784: system text [character] entry row)
/// rendered by 80034eac into the line pair's buffer (row words 1bh | 1 + 3, plane line &amp; 1), uploaded to (3c0h + 1eh *
/// (line / 2), 1ah, 1eh, dh); its sprite (80076d58: POLY_FT4, 80h, opaque, raw, CLUT 80059414 / 800595d4 by line parity,
/// page GetTPage(0, 0, 3c0h, 0)) at (((column + offset + 1) * 10h + 50h + 4 * line) &amp; fffch, (c8h - 10h * line) &amp; fff8h),
/// texels (78h * (line / 2) &amp; f8h, 1ah), 13 high, into the label pool (+5550h, counted at +5d80h).</item>
/// </list>
/// The pools hold the buffer index the display was built in (+5d8fh, +5d90h); 80074eec links the label pool, then the
/// icons (800728b8), each in build order.
/// </summary>
public sealed partial class BattleDeathblowDisplay
{
    public const int StripX = 0x3c0, StripY = 0x1a, StripWords = 0x1e, Rows = 0xd;
    private readonly GlyphTable _glyphs;
    private readonly PsxVram _vram;
    private readonly DeathblowDisplayTables _tables;
    private readonly XenoFont _font;
    private readonly XenoDisc? _disc;
    private readonly Func<int, int, byte[]?> _name;
    private readonly List<MenuPacket> _icons = new(64), _labels = new(8);
    private ushort[][] _strips = [];
    /// <summary>work2 + a8h: the display is linked.</summary>
    public bool Shown { get; private set; }
    /// <summary>The chain +2dch the last call set (row + 8), or -1.</summary>
    public int Chain { get; private set; } = -1;

    /// <param name="name">80033784(character, row): the character's Deathblow name (system text [character]).</param>
    public BattleDeathblowDisplay(GlyphTable glyphs, PsxVram vram, DeathblowDisplayTables tables, XenoFont font, Func<int, int, byte[]?> name, XenoDisc? disc = null)
    {
        _glyphs = glyphs; _vram = vram; _tables = tables; _font = font; _name = name; _disc = disc;
    }

    /// <summary>800800e8 (the turn's end): work2 + a8h cleared.</summary>
    public void Clear() { Shown = false; Chain = -1; }

    /// <summary>800861d0 after an input.</summary>
    /// <param name="codes">The turn's input codes, the new one last (0 X, 2 the 1-AP, 3 the 2-AP input).</param>
    /// <param name="triggered">+2e4h: Deathblows triggered this turn (80081e14).</param>
    /// <param name="learned">The character's Deathblow word (8006ecf4 + 20h * character).</param>
    /// <param name="disabled">Whether command k is disabled ([800c3eac] + 40h * slot + 1ch + 2k).</param>
    public void Input(ReadOnlySpan<byte> codes, int triggered, int character, int loadout, int learned, Func<int, bool> disabled)
    {
        if (codes.Length is 0 or > DeathblowDisplayTables.Width) throw new ArgumentException($"800861d0 takes one to seven input codes, not {codes.Length}.");
        if ((uint)loadout >= DeathblowDisplayTables.Loadouts) throw new InvalidDataException($"Command loadout {loadout} has no Deathblow row table (800c31ac).");
        var rows = _tables.Rows[loadout];
        // 800861d0: three label buffers (8008ac00(1eh)) for this call.
        _strips = [new ushort[StripWords * Rows], new ushort[StripWords * Rows], new ushort[StripWords * Rows]];
        Span<byte> search = stackalloc byte[DeathblowDisplayTables.Width]; search.Fill(0xff); codes.CopyTo(search);
        if (triggered != 0) search[codes.Length - 1] = 0xff;
        int pattern = 0;
        for (; pattern < DeathblowDisplayTables.Patterns; pattern++) if (search.SequenceEqual(_tables.Codes[pattern])) break;
        _icons.Clear(); _labels.Clear(); _fuel.Clear();
        int line = 0, column = 0, glyph = 0;
        for (; column < codes.Length; column++)
        {
            glyph = codes[column] switch { 0 => 0x5d, 2 => 0x5e, 3 => 0x5f, _ => glyph };
            Icon(glyph, 0x50 + 0x10 * column, 0xd0 - 0x10 * line);
        }
        bool Learned(int row) => row < 16 && (learned & _tables.Masks[row]) != 0;
        bool named = false;
        if (pattern < DeathblowDisplayTables.Patterns)
        {
            int row = rows[pattern];
            if (Learned(row) && !disabled(2))
            {
                if (triggered == 0) Icon(7, 0x50 + 0x10 * column, 0xd0 - 0x10 * line); else column--;
                line = Label(character, line, column, row, 0); named = true;
            }
        }
        if (triggered != 0 && named) { Chain = rows[pattern] + 8; Shown = true; return; }
        if (pattern < DeathblowDisplayTables.Patterns && _tables.Second[pattern] >= 0)
        {
            int row = rows[0x13 - _tables.Second[pattern]];
            if (Learned(row) && !disabled(0) && !disabled(2))
            {
                Icon(8, 0x54 + 0x10 * column, 0xd0 - 0x10 * line); Icon(7, 0x64 + 0x10 * column, 0xd0 - 0x10 * line);
                line = Label(character, line, column, row, 1);
            }
        }
        // 800868fc..80086940: patterns 0, 1 and 3 have a row three inputs on (row bytes 14h, 15h, 16h).
        int third = pattern switch { 0 => 2, 1 => 1, 3 => 0, _ => -1 };
        if (third >= 0)
        {
            int row = rows[0x16 - third];
            if (Learned(row) && !disabled(1) && !disabled(2))
            {
                Icon(9, 0x58 + 0x10 * column, 0xd0 - 0x10 * line); Icon(7, 0x68 + 0x10 * column, 0xd0 - 0x10 * line);
                Label(character, line, column, row, 1);
            }
        }
        Shown = true;
    }

    private void Icon(int glyph, int x, int y) => _glyphs.Emit(_icons.Add, glyph, (short)x, (short)y);

    private int RenderStrip(int line, byte[] text)
    {
        var strip = _strips[line / 2];
        int width = LabelRaster.Render(_font, text, _disc, strip, StripWords, line & 1, StripWords * 4 - 12);
        _vram.Write(StripX + StripWords * (line / 2), StripY, StripWords, Rows, strip);
        return width;
    }

    /// <summary>80086028: the row's name as line <paramref name="line"/>'s label; returns line + 1.</summary>
    private int Label(int character, int line, int column, int row, int offset)
    {
        var text = _name(character, row) ?? throw new InvalidDataException($"Character {character} has no Deathblow name {row} (80033784).");
        int width = RenderStrip(line, text);
        int x = ((column + offset + 1) * 0x10 + 0x50 + 4 * line) & 0xfffc, y = (0xc8 - 0x10 * line) & 0xfff8;
        int u = 0x78 * (line / 2) & 0xf8, w = width & 0xff;
        _labels.Add(MenuPacket.TexturedQuad([((short)x, y), ((short)(x + w), y), ((short)x, y + Rows), ((short)(x + w), y + Rows)],
            [(u, StripY), (u + w, StripY), (u, StripY + Rows), (u + w, StripY + Rows)], (line & 1) != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut,
            MenuPacket.Page(0, 0, StripX, 0), 0x808080, semi: false, raw: true));
        return line + 1;
    }

    /// <summary>80074eec: the label pool, then the icons, then the Gear's fuel pool, while work2 + a8h.</summary>
    public void Link(MenuOrderTable table, int entry)
    {
        if (!Shown) return;
        foreach (var packet in _labels) table.Add(entry, packet);
        foreach (var packet in _icons) table.Add(entry, packet);
        foreach (var packet in _fuel) table.Add(entry, packet);
    }
}
