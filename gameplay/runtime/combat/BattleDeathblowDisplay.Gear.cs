// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Combat;

/// <summary>
/// The Gear Deathblow input display: 80086f98(code, slot), run by the Gear attack page's handler after each strength input
/// (80083edc; at Gear level 4 also 80083d50 with code ffh), builds it and sets work2 + a8h; 80074eec links it with the third
/// pool (the fuel costs, [800d2db4] + 5c80h counted at +5d82h).
/// <list type="bullet">
/// <item>Nothing is built (the chain +2dch = 800c34cc[code]) when the slot's target's entity +15ah lacks 80h below level 4,
/// nor (+2dch = code) when the level is 0 or not above the code and no input was made yet (+2e7h).</item>
/// <item>Otherwise the code is appended to the turn's codes (+2cch, +2d6h); after an earlier input (+2e4h raised by
/// 80083e54) the chain index is code + (first code + 1) * 3, else (code + 1) * 3 (level 4: ffh -> 0ch, else code + 0ch).
/// Each code's icon (0 5eh, 1 5fh, 2 5dh) at (80h + 10h * i, d0h).</item>
/// <item>The chain's row (800c34cc) learned (80089c6c over the pilot's Gear word 8006ecf8 + 20h * character): before a
/// second input, with command 0 enabled (+1ch), glyph 8 after the icons and the row's name; after one, the name alone; the
/// display then ends with +2dch = that row and returns 0 (the input chain closes, 80083ef0).</item>
/// <item>Otherwise (+2dch = code) the rows (code + 1) * 3 + 1 and + 2 (level 4: 0dh, 0eh) when learned with commands 1
/// (+1eh) / 2 (+20h) enabled: glyph 9 at 84h + 10h * n, glyph 7 at 88h + 10h * n, a line up each, with their names.</item>
/// <item>80086c88(slot, line, column, row, buffer): the name (800339c8: system text bank 28 + the Gear (entity +a0h), entry
/// 800c34cc[row]) rendered as the on-foot labels are, its sprite at (((column + 1) * 10h + 86h + 4 * line) &amp; fffeh, (c8h -
/// 10h * line) &amp; fff8h); the row's fuel (800d2c0c + 2 * row) as 8008aaa0's last four digits (leading zeros blank): each
/// digit's image (800c3e5c[d]: system text bank 18 entry d rendered 6 words wide, 801e5e78) loaded at (3deh + 8 * line +
/// 2 * k, 0, 6, dh), the fuel sprite (CLUT 800595d4) at (((column + 1) * 10h + eah + 4 * line) &amp; fffeh, the name's y),
/// texels (78h + 20h * line &amp; f8h, 0), 8 * k wide.</item>
/// </list>
/// </summary>
public sealed partial class BattleDeathblowDisplay
{
    private readonly List<MenuPacket> _fuel = new(8);
    /// <summary>+2cch / +2d6h for the Gear turn (appended only by a display that builds), +2e4h as 80083ef0 leaves it.</summary>
    private readonly byte[] _gearCodes = new byte[DeathblowDisplayTables.Width];
    private int _gearCount, _gearTriggered;
    private ushort[][]? _digits;

    /// <summary>80085e78 / 800801f4 at the Gear turn's start: no codes, +2e4h clear.</summary>
    public void BeginGearTurn() { _gearCount = 0; _gearTriggered = 0; }

    /// <summary>80083e44..80083f04 around 80086f98 for one strength input; returns the display's result (0: the chain closes).</summary>
    /// <param name="code">The input's code (strength - 1).</param>
    /// <param name="step">+2e7h: the inputs made before this one.</param>
    /// <param name="level">800d2c34: the Gear's attack level latched at the turn's start.</param>
    /// <param name="marked">The slot's target's entity +15ah has 80h.</param>
    /// <param name="gear">The Gear (entity +a0h), its names' text bank 28 + gear.</param>
    /// <param name="learned">The pilot's Gear Deathblow word (8006ecf8 + 20h * character).</param>
    /// <param name="disabled">Whether command k is disabled ([800c3eac] + 40h * slot + 1ch + 2k).</param>
    /// <param name="fuel">800d2c0c + 2 * row: a Gear attack record's fuel.</param>
    public int GearInput(int code, int step, int level, bool marked, int gear, int learned, Func<int, bool> disabled, Func<int, int> fuel)
    {
        if (_gearCount != 0) _gearTriggered++;
        int result = GearDisplay(code & 0xff, step, level, marked, gear, learned, disabled, fuel);
        _gearTriggered = result == 0 ? 1 : 0;
        return result;
    }

    private int GearDisplay(int code, int step, int level, bool marked, int gear, int learned, Func<int, bool> disabled, Func<int, int> fuel)
    {
        var rows = _tables.GearRows;
        int chain = (code + 1) * 3;
        if (!marked && level != 4) { Chain = rows[code]; return 1; }
        if ((level == 0 || level - 1 < code) && step == 0) { Chain = code; return 1; }
        _strips = [new ushort[StripWords * Rows], new ushort[StripWords * Rows], new ushort[StripWords * Rows]];
        if (_gearCount >= _gearCodes.Length) throw new InvalidDataException("80086f98: more Gear inputs than the seven code bytes.");
        _gearCodes[_gearCount++] = (byte)code;
        if (_gearTriggered != 0) chain = code + (_gearCodes[0] + 1) * 3;
        _icons.Clear(); _labels.Clear(); _fuel.Clear();
        int line = 0, column = 0, glyph = 0;
        for (; column < _gearCount; column++)
        {
            int c = _gearCodes[column]; if (c == 0xff) continue;
            glyph = c switch { 0 => 0x5e, 1 => 0x5f, 2 => 0x5d, _ => glyph };
            Icon(glyph, 0x80 + 0x10 * column, 0xd0 - 0x10 * line);
        }
        if (level == 4) chain = code == 0xff ? 0xc : code + 0xc;
        bool Learned(int index) => rows[index] < 16 && (learned & _tables.Masks[rows[index]]) != 0;
        int shown = 0;
        if (Learned(chain))
        {
            if (_gearTriggered == 0)
            {
                shown = 1;
                if (!disabled(0)) { Icon(8, 0x80 + 0x10 * column, 0xd0 - 0x10 * line); line = GearLabel(gear, line, column - 1, chain, fuel); }
            }
            else { line = GearLabel(gear, line, column - 1, chain, fuel); shown = 1; }
        }
        if (_gearTriggered != 0 && shown != 0)
        {
            if (_gearCodes[0] == 0xff) chain = code + 0xc;
            Chain = rows[chain]; Shown = true; return 0;
        }
        Chain = code;
        int second = level == 4 ? 0xd : (code + 1) * 3 + 1;
        if (Learned(second) && !disabled(1))
        {
            shown = 1; Icon(9, 0x84 + 0x10 * column, 0xd0 - 0x10 * line);
            line = GearLabel(gear, line, column, second, fuel);
        }
        int third = level == 4 ? 0xe : (code + 1) * 3 + 2;
        if (Learned(third) && !disabled(2))
        {
            shown = 1; Icon(7, 0x88 + 0x10 * column, 0xd0 - 0x10 * line);
            GearLabel(gear, line, column, third, fuel);
        }
        Shown = true; return shown;
    }

    /// <summary>80086c88: the row's name and its fuel as line <paramref name="line"/>; returns line + 1.</summary>
    private int GearLabel(int gear, int line, int column, int chain, Func<int, int> fuel)
    {
        int row = _tables.GearRows[chain];
        var text = _name(28 + gear, row) ?? throw new InvalidDataException($"Gear {gear} has no Deathblow name {row} (800339c8).");
        int width = RenderStrip(line, text);
        int x = ((column + 1) * 0x10 + 0x86 + 4 * line) & 0xfffe, y = (0xc8 - 0x10 * line) & 0xfff8;
        int u = 0x78 * (line / 2) & 0xf8, w = width & 0xff;
        _labels.Add(Sprite(x, y, u, StripY, w, (line & 1) != 0 ? BattleHudLabels.OddClut : BattleHudLabels.EvenClut));
        // 8008aaa0: the last four of nine digits, leading zeros blank (the ones always drawn); 800769e8 per digit.
        _digits ??= Digits();
        int value = fuel(row) & 0xffff, drawn = 0;
        Span<int> digits = stackalloc int[9];
        for (int i = 8, v = value; i >= 0; i--, v /= 10) digits[i] = v % 10;
        bool started = false;
        for (int i = 0; i < 9; i++) { if (digits[i] != 0 || i == 8) started = true; if (!started) digits[i] = 0xff; }
        for (int i = 5; i < 9; i++)
        {
            if (digits[i] == 0xff) continue;
            _vram.Write(0x3de + 8 * line + 2 * drawn, 0, DigitWords, Rows, _digits[digits[i]]);
            drawn++;
        }
        int fx = ((column + 1) * 0x10 + 0xea + 4 * line) & 0xfffe, fu = (0x78 + 0x20 * line) & 0xf8;
        _fuel.Add(Sprite(fx, y, fu, 0, drawn * 8 & 0xff, BattleHudLabels.EvenClut));
        return line + 1;
    }

    private const int DigitWords = 6;

    /// <summary>801e5e78: the ten digit images, system text bank 18 entry d rendered by 80034eac into a 6-word buffer (plane 0).</summary>
    private ushort[][] Digits()
    {
        var images = new ushort[10][];
        for (int d = 0; d < 10; d++)
        {
            images[d] = new ushort[DigitWords * Rows];
            var text = _name(18, d) ?? throw new InvalidDataException($"System text bank 18 has no digit {d} (800338d8).");
            LabelRaster.Render(_font, text, _disc, images[d], DigitWords, 0, DigitWords * 4 - 12);
        }
        return images;
    }

    /// <summary>80076d58 / 80076c78: a raw, opaque POLY_FT4 of the label page (GetTPage(0, 0, 3c0h, 0)), 13 rows high.</summary>
    private static MenuPacket Sprite(int x, int y, int u, int v, int w, int clut) =>
        MenuPacket.TexturedQuad([((short)x, y), ((short)(x + w), y), ((short)x, y + Rows), ((short)(x + w), y + Rows)],
            [(u, v), (u + w, v), (u, v + Rows), (u + w, v + Rows)], clut, MenuPacket.Page(0, 0, StripX, 0), 0x808080, semi: false, raw: true);
}
