// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>One row of a command-ring layout (800c2f4c[layout]: glyph, x, y, flags halfwords, ended by ffffh). A glyph of
/// 4000h and above names a cell of the slot's glyph mapping ([800c3eac] + 40h * slot + (glyph &amp; ffh)).</summary>
public readonly record struct CommandRingRow(int Glyph, int X, int Y, int Flags);

/// <summary>
/// The tables the command ring and the AP dividers are built from, read at their battle-overlay addresses: the nineteen
/// layouts (pointer table 800c2f4c), the page entries (pointer table 800c3000 -> 800c2f98: two pool bytes, two layout
/// bytes, ffh ends), the command masks 800c3234 (the disabled flag of command k is entity +7ah &amp; mask[k], 801e5014) and
/// the divider heights 800c3202 (six bytes per turn AP).
/// </summary>
public sealed class CommandRingTables
{
    public const int Layouts = 19, Pages = 26, Masks = 16;
    public CommandRingRow[][] Rows { get; }
    public byte[][] Entries { get; }
    public int[] CommandMasks { get; }
    public byte[] Dividers { get; }

    private CommandRingTables(CommandRingRow[][] rows, byte[][] entries, int[] masks, byte[] dividers) { Rows = rows; Entries = entries; CommandMasks = masks; Dividers = dividers; }

    public static CommandRingTables Read(BattleOverlayTables overlay)
    {
        var rows = new CommandRingRow[Layouts][];
        for (int layout = 0; layout < Layouts; layout++)
        {
            uint pointer = overlay.Word(0x800c2f4c + (uint)layout * 4); var list = new List<CommandRingRow>();
            for (int row = 0; ; row++)
            {
                if (row == 128) throw new InvalidDataException($"Command ring layout {layout} at {pointer:x8} is unterminated.");
                uint at = pointer + (uint)row * 8; int glyph = (ushort)overlay.PointerHalf(at);
                if (glyph == 0xffff) break;
                list.Add(new(glyph, overlay.PointerHalf(at + 2), overlay.PointerHalf(at + 4), (ushort)overlay.PointerHalf(at + 6)));
            }
            rows[layout] = list.ToArray();
        }
        var entries = new byte[Pages][];
        for (int page = 0; page < Pages; page++) entries[page] = overlay.PointerBytes(overlay.Word(0x800c3000 + (uint)page * 4), 4).ToArray();
        var masks = new int[Masks];
        for (int k = 0; k < Masks; k++) masks[k] = (ushort)overlay.Half(0x800c3234 + (uint)k * 2);
        return new(rows, entries, masks, overlay.Bytes(0x800c3202, 0x30).ToArray());
    }
}

/// <summary>What the command area shows for the slot taking its turn (the turn state [800c3eac]).</summary>
/// <param name="Page">The command page +2ddh (1..0ah on foot, 10h..19h in a Gear, 5 / 19h the attack pages).</param>
/// <param name="Mapping">The slot's 28-cell glyph mapping ([800c3eac] + 40h * slot).</param>
/// <param name="Enabled">The slot's command table (800802c0: entity +7ah by the masks 800c3234, plus the character rules); a set bit disables the command whose mask has it.</param>
/// <param name="Fading">The ring fades out (page 64h / 65h after the first attack input on an attack page, +2e0h = 1).</param>
/// <param name="Ap">The AP left this turn (+2d4h).</param>
/// <param name="TurnAp">The turn's AP (+2d5h, 800d32a4 + 8 * slot).</param>
/// <param name="Counter">The AP counter is linked (work2 + afh: set by the on-foot attack page's handler 80081b58 at
/// 80081dc4 each time it runs, so from the frame after the page opened; cleared on cancel 80081c48 and when the command
/// phase ends 8008098c).</param>
/// <param name="Ring">The ring is linked (work2 + cbh; cleared while a list is open, 8008bed8, when only the AP dividers of
/// work2 + 97h stay).</param>
public readonly record struct BattleCommandArea(int Page, int[] Mapping, int Enabled, bool Fading, int Ap, int TurnAp, bool Counter = false, bool Ring = true);

/// <summary>
/// The command ring as the battle overlay builds and draws it:
/// <list type="bullet">
/// <item>8008d598(slot, page, fade), run by the player's turn 80080160 whenever the page +2ddh differs from the page built
/// last (+2e2h, ffh at the turn's start): both pools (work + 641ch + fa0h * pool, counts work2 + d0h / d4h) are emptied and
/// for each of the page entry's two (pool, layout) pairs the layout's rows are emitted through 80076a10 (8002675c, full
/// size): a mapped glyph (4000h and above) is the mapping cell, skipped when ffh. The shade s = (flags &amp; ffh) / 2, or for
/// flags 2000h and above 10h when the command (flags &amp; fh) is disabled, else (flags &amp; f0h) / 2. A shade s: the quads
/// are semi-transparent (80043bfc), texture shading on (80043c24 0), colour s, ABR bit 20h (additive); no shade: colour 80h
/// and the glyph stays raw and opaque.</item>
/// <item>8008d328, the fade (8008d598 with +2e0h set, every frame of page 64h / 65h since its handler resets +2e2h): every
/// quad of both pools semi-transparent, shaded, ABR 20h, and its colour, when not 0, less 10h * +2e0h.</item>
/// <item>80073e88 links pool 0 then pool 1 while work2 + cbh is set (from the first build until the command phase ends,
/// 80080970).</item>
/// <item>8007fbe0(+2d5h, +2d4h), every frame of an on-foot command phase: line i (i &lt; turn AP - 1) of the twelve LINE_F2
/// at work + 908h (white, 801e5ca0) from (ch, 5eh + 800c3202[6 * turn AP + i]) to (12h, the same y); the count linked by
/// 80073b64 (work2 + 97h) is the AP left, one less while no AP is spent.</item>
/// </list>
/// </summary>
public sealed class BattleCommandRing
{
    private readonly GlyphTable _glyphs;
    private readonly CommandRingTables _tables;
    private readonly List<MenuPacket>[] _pools = [new(64), new(64)];
    private readonly List<MenuPacket> _scratch = new(16);
    private int _built = 0xff;
    private bool _shown;

    public BattleCommandRing(GlyphTable glyphs, CommandRingTables tables) { _glyphs = glyphs; _tables = tables; }

    /// <summary>The turn's start (80080160: +2e2h = ffh, the ring not linked until built).</summary>
    public void Reset() { _built = 0xff; _shown = false; _pools[0].Clear(); _pools[1].Clear(); }

    /// <summary>One frame of the turn loop for <paramref name="area"/>: build or fade the ring as 80080160 does.</summary>
    public void Advance(in BattleCommandArea area)
    {
        if (area.Fading) Fade(1);
        else if (area.Page != _built) Build(area.Page, area.Mapping, area.Enabled);
        _built = area.Fading ? 0xff : area.Page;
        _shown = true;
    }

    /// <summary>80073e88 (pools 0 and 1, while work2 + cbh) into <paramref name="table"/>.</summary>
    public void Link(MenuOrderTable table, int entry)
    {
        if (!_shown) return;
        foreach (var pool in _pools) foreach (var packet in pool) table.Add(entry, packet);
    }

    /// <summary>80073b64's first loop: the AP dividers 8007fbe0 left for an on-foot turn.</summary>
    public void LinkDividers(MenuOrderTable table, int entry, int ap, int turnAp)
    {
        int count = ap == turnAp ? ap - 1 : ap;
        int lines = Math.Max(0, turnAp - 1);
        for (int i = 0; i < count; i++)
        {
            // Lines past the ones 8007fbe0 wrote keep 801e5ca0's set-up: white, at (0, 0).
            if (i >= lines) { table.Add(entry, MenuPacket.Line((0, 0), (0, 0), 0xffffff, false)); continue; }
            int at = 6 * turnAp + i;
            if ((uint)at >= (uint)_tables.Dividers.Length) throw new InvalidDataException($"No AP divider height for turn AP {turnAp}.");
            int y = 0x5e + _tables.Dividers[at];
            table.Add(entry, MenuPacket.Line((0xc, y), (0x12, y), 0xffffff, false));
        }
    }

    /// <summary>80073b64 at 80073d48: the AP counter 80085d34 builds when the attack page opens (80087a38) and after each
    /// attack (80081f6c) into work + 9c8h: glyph 0fh + AP left at (2ah, d0h), '/' (19h) at (32h, d0h), 0fh + the turn's AP
    /// at (3ah, d0h), raw and opaque.</summary>
    public void LinkCounter(MenuOrderTable table, int entry, int ap, int turnAp)
    {
        _scratch.Clear();
        _glyphs.Emit(_scratch.Add, ap + 0xf, 0x2a, 0xd0); _glyphs.Emit(_scratch.Add, 0x19, 0x32, 0xd0); _glyphs.Emit(_scratch.Add, turnAp + 0xf, 0x3a, 0xd0);
        foreach (var packet in _scratch) table.Add(entry, packet);
    }

    private void Build(int page, int[] mapping, int enabled)
    {
        if ((uint)page >= (uint)_tables.Entries.Length) throw new InvalidDataException($"Command page {page:#x} has no ring entry.");
        if (mapping.Length != 28) throw new ArgumentException("A command mapping has 28 cells.");
        _pools[0].Clear(); _pools[1].Clear();
        var entry = _tables.Entries[page];
        for (int batch = 0; batch < 2 && entry[batch] != 0xff; batch++)
        {
            var pool = _pools[entry[batch]];
            foreach (var row in _tables.Rows[entry[2 + batch]])
            {
                int glyph = row.Glyph;
                if (glyph >= 0x4000) { glyph = mapping[glyph & 0xff]; if (glyph == 0xff) continue; }
                int shade = (row.Flags & 0xff) >> 1;
                if (row.Flags >= 0x2000) shade = (enabled & _tables.CommandMasks[row.Flags & 0xf]) != 0 ? 0x10 : (row.Flags & 0xf0) >> 1;
                _scratch.Clear(); _glyphs.Emit(_scratch.Add, glyph, row.X, row.Y);
                foreach (var packet in _scratch)
                {
                    var words = (uint[])packet.Words.Clone();
                    if (shade != 0) { words[0] = (words[0] | 0x02000000u) & ~0x01000000u & 0xff000000u | Grey(shade); words[4] |= 0x20u << 16; }
                    else words[0] = words[0] & 0xff000000u | Grey(0x80);
                    pool.Add(new MenuPacket(words));
                }
            }
        }
    }

    private void Fade(int step)
    {
        foreach (var pool in _pools)
            for (int i = 0; i < pool.Count; i++)
            {
                var words = (uint[])pool[i].Words.Clone();
                int red = (int)(words[0] & 0xff);
                uint colour = red != 0 ? Grey((red - 16 * step) & 0xff) : words[0] & 0xffffff;
                words[0] = (words[0] | 0x02000000u) & ~0x01000000u & 0xff000000u | colour; words[4] |= 0x20u << 16;
                pool[i] = new MenuPacket(words);
            }
    }

    private static uint Grey(int value) => (uint)(value | value << 8 | value << 16);
}
