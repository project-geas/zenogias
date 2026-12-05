// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The figures a character page shows: page 0 the character record (HP +4ch/+4eh, EP +50h/+52h, the weight of 801d78b8 with
/// its tenth), page 1 the character's Gear record (HP +60h/+64h, fuel +38h/+3ah, weight +68h); both pages show the
/// character's level (+62h), experience (+3ch) and experience to the next level (+44h).
/// </summary>
public readonly record struct MenuPageValues(uint Hp, uint MaxHp, uint Ep, uint MaxEp, int Level, uint Exp, uint ExpToNext, uint Weight, int Tenth);

/// <summary>
/// The character page 801d7c3c(slot, page) (Status page 0, Gear page 1), in the order 801ce660 links its buffers: the portrait
/// (801d5ed4), the name strip, on page 1 the boarding icons (801d7cfc), the label list (801d6194), HP and maximum (801d6338),
/// EP or fuel and maximum (801d680c), the level (801d6cf4), the experience (801d7154), the experience to the next level
/// (801d74ec) and the weight (801d7884). Page 1 shifts every column 18h left (page*18h, the sll-by-3 of page*3 in each
/// routine) and draws the Gear's wider figures; every place is read from the tables at the cited addresses.
/// </summary>
public static class MenuCharacterPage
{
    public static void Draw(MenuProgram program, int page, int slot, int character, int gear, bool mounted, MenuPageValues v, Action<MenuPacket> add)
    {
        int shift = page * 0x18;
        // 801d5ed4: glyph 14bh + slot at (18h - page*18h, eh); the name strip (801e920c) of strip page*3 + slot, 48h + page*18h
        // wide, at (801e9d38 - page*18h, 801e9d3c), CLUT of the character's parity (page 0) or of the Gear's name (gear + bh).
        program.Glyphs.Emit(add, 0x14b + slot, 0x18 - shift, 0xe);
        int strip = page * 3 + slot, width = 0x48 + shift;
        int u = program.Word(0x801ea578 + (uint)strip * 4) << 2 & 0xfc, sv = program.Byte(0x801ea5c4 + (uint)strip * 4);
        int nx = program.UHalf(0x801e9d38) - shift, ny = program.UHalf(0x801e9d3c);
        add(MenuPacket.TexturedQuad([(nx, ny), (nx + width, ny), (nx, ny + 0xd), (nx + width, ny + 0xd)], [(u, sv), (u + width, sv), (u, sv + 0xd), (u + width, sv + 0xd)],
            MenuPacket.Clut(((page == 0 ? character : gear + 0xb) & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x180, 0), 0x808080, semi: false, raw: false));
        if (page != 0) BoardingIcons(program, mounted, add);
        // 801d6194: 24 entries of 801ea39c from page*24 (ffffh none), at (801e9b60[i], 801e9c20[i]).
        for (int i = 0; i < 24; i++)
        {
            uint at = (uint)(page * 24 + i) * 4;
            int glyph = program.Word(0x801ea39c + at);
            if (glyph == 0xffff) continue;
            program.Glyphs.Emit(add, glyph, program.Word(0x801e9b60 + at), program.Word(0x801e9c20 + at));
        }
        int X(uint table) => program.Word(table) - shift;
        int Y(uint table) => program.Word(table + 4);
        if (page == 0)
        {
            Figure(program, v.Hp, 6, 3, X(0x801e9cf0), Y(0x801e9cf0), true, add);
            Figure(program, v.MaxHp, 6, 3, X(0x801e9cf8), Y(0x801e9cf8), false, add);
            Figure(program, v.Ep, 7, 2, X(0x801e9d00), Y(0x801e9d00), true, add);
            Figure(program, v.MaxEp, 7, 2, X(0x801e9d08), Y(0x801e9d08), false, add);
        }
        else
        {
            // 801d63bc..801d6428 / 801d65f8..801d6670: five digits from 4; the current at x + 8, the maximum at x - 20h, y + 8.
            Figure(program, v.Hp, 4, 5, X(0x801e9cf0) + 8, Y(0x801e9cf0), true, add);
            Figure(program, v.MaxHp, 4, 5, X(0x801e9cf8) - 0x20, Y(0x801e9cf8) + 8, false, add);
            // 801d68a4..801d690c / 801d6b44..801d6b60: four digits from 5; the current at y + 8, the maximum at x - 20h, y + 10h.
            Figure(program, v.Ep, 5, 4, X(0x801e9d00), Y(0x801e9d00) + 8, true, add);
            Figure(program, v.MaxEp, 5, 4, X(0x801e9d08) - 0x20, Y(0x801e9d08) + 0x10, false, add);
        }
        Figure(program, (uint)v.Level, 6, 3, X(0x801e9ce0), Y(0x801e9ce0), true, add);
        Figure(program, v.Exp, 1, 8, X(0x801e9d10), Y(0x801e9d10), true, add);
        Figure(program, v.ExpToNext, 2, 7, X(0x801e9d20), Y(0x801e9d20), true, add);
        if (page == 0)
        {
            // 801d7884: the whole pounds' last three digits, then the tenth at x + 20h.
            Figure(program, v.Weight, 6, 3, X(0x801e9d30), Y(0x801e9d30), true, add);
            program.Glyphs.Emit(add, v.Tenth, program.Word(0x801e9d30) + 0x20, Y(0x801e9d30));
        }
        else Figure(program, v.Weight, 4, 5, X(0x801e9d30) + 8, Y(0x801e9d30) + 8, true, add);   // 801d79d8..801d7a14
    }

    /// <summary>The page's figure draw: digits <paramref name="first"/>.. of 801c80b8, non-blank ones as glyph = digit at
    /// (x + 8 per position, or per digit drawn for the maxima, y).</summary>
    public static void Figure(MenuProgram program, uint value, int first, int count, int x, int y, bool byPosition, Action<MenuPacket> add)
    {
        Span<int> digits = stackalloc int[MainMenuPanel.NumberDigits]; MainMenuPanel.Number(value, digits);
        int drawn = 0;
        for (int i = 0; i < count; i++)
        {
            int digit = digits[first + i]; if (digit == MainMenuPanel.Blank) continue;
            program.Glyphs.Emit(add, digit, x + 8 * (byPosition ? i : drawn), y);
            drawn++;
        }
    }

    /// <summary>
    /// 801d7cfc(slot, page, mounted): glyphs 801e977c[i] (on foot, in the Gear) at (78h + 20h*i, 5ah); the one the member is
    /// not in (on foot when mounted) dimmed by 801e91c4 (semi-transparent, raw off, colour 20h, texture page blend 1).
    /// </summary>
    public static void BoardingIcons(MenuProgram program, bool mounted, Action<MenuPacket> add)
    {
        int dimmed = mounted ? 0 : 1;
        for (int i = 0; i < 2; i++)
        {
            var built = new List<MenuPacket>();
            program.Glyphs.Emit(built.Add, program.Word(0x801e977c + (uint)i * 4), 0x78 + 0x20 * i, 0x5a);
            foreach (var packet in built) add(i == dimmed ? MenuArcs.Faded(packet, 0x20) : packet);
        }
    }
}

/// <summary>The Gear entry's state as its drawing reads it (801e23cc): the member slot on show, its character and Gear, the
/// Gear page's values (801e3c2c), the option cursor (work+338h), the listed Gear members (work+33bh), the label widths.</summary>
public sealed record MenuGearView(int Slot, int Character, int Gear, bool Mounted, MenuPageValues Values, int[] Stats, int[] EquipmentWidths, int[] LabelWidths,
    int MainCursor, int Cursor, int GearMembers, uint PlayTicks);

/// <summary>
/// The Gear entry's drawing (801e23cc -> 801d2ec0(slot, 1)), linked as the mode-0 frame list 801d1b20 links it: the label strips
/// (801d10dc), the cursor (801ce338, index option + 7), the page (801ce660), the stat block (801ceb5c, page 1: six rows),
/// the Gear's parts (801cebb4), the play time (801ce464), the L1/R1 markers (801d14b0), the play-time window (801d0c78), the
/// dimmed arc (801cec40), the Gear options (801cf308, row 2 of 801ea1ec) and the backdrop (801d1258).
/// </summary>
public static class MenuGearScreen
{
    private const int Entry = MenuMainScreen.ElementEntry;

    /// <summary>The Gear entry's opening frame by frame (801e23cc: 801e2450's first frame with the markers, the page and stat
    /// block through 801d2ec0, the strips with the parts; <see cref="MenuEntry.PageOpening"/>, four options).</summary>
    public static bool Entering(MenuProgram program, MainMenuView main, MenuGearView view, int frame, MenuOrderTable table, MenuScreenMatrix? start = null) => MenuEntry.PageOpening(program, main, Pieces(program, view), frame, table, start);

    /// <summary>The entry closing frame by frame (<see cref="MenuEntry.PageClosing"/>); true once <paramref name="top"/> has
    /// drawn the top level.</summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuGearView view, int frame, MenuOrderTable table, Action<MenuOrderTable> top) =>
        MenuEntry.PageClosing(program, main, Pieces(program, view), frame, table, top);

    private static MenuEntry.PagePieces Pieces(MenuProgram program, MenuGearView view) => new(add => LabelStrips(program, view.LabelWidths, add), MenuEntry.PageBuild,
            add => MenuCharacterPage.Draw(program, 1, view.Slot, view.Character, view.Gear, view.Mounted, view.Values, add),
            add => MenuStatBlock.Draw(program, 0x98, 0x26, 1, view.Stats, view.Stats, add), add => Parts(program, view.EquipmentWidths, add),
            add => MenuMarkers.Draw(program, 0, view.GearMembers, add), view.PlayTicks, view.MainCursor, 4, add => MenuArcs.Options(program, 0, view.MainCursor, view.Cursor, 4, add), t => Draw(program, view, t), StripsClosing: false);

    public static void Draw(MenuProgram program, MenuGearView view, MenuOrderTable table)
    {
        LabelStrips(program, view.LabelWidths, table.AddElement);
        MenuMainScreen.Cursor(program, view.Cursor + 7, table.AddElement);
        MenuCharacterPage.Draw(program, 1, view.Slot, view.Character, view.Gear, view.Mounted, view.Values, table.AddElement);
        MenuStatBlock.Draw(program, 0x98, 0x26, 1, view.Stats, view.Stats, table.AddElement);
        Parts(program, view.EquipmentWidths, table.AddElement);
        MenuMainScreen.PlayTime(program, view.PlayTicks, table.AddElement);
        // 801e2300: 801d3488(0, 1), the Gear members' count (work+33bh).
        MenuMarkers.Draw(program, 0, view.GearMembers, table.AddElement);
        MenuWindows.Link(program, table, [new MenuWindow(1, 0xcc, 0xc6, 0x50, 0x10)]);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        MenuArcs.Options(program, 0, view.MainCursor, view.Cursor, 4, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>The six label texts of 801e2324(boarding): bytes 801ea568 + (6 when the member is mounted, the Get off text 79h
    /// in place of Get on 78h).</summary>
    public static int Text(MenuProgram program, bool mounted, int row) => program.Byte(0x801ea568 + (uint)((mounted ? 6 : 0) + row));

    /// <summary>
    /// 801e2488..801e2514: 801e8070 mode 6 places strip records 4 and 5 (Weapon, Accessories) at (801e9f68[row], 801e9f70[row]),
    /// as wide as the text; 801d10dc links them (work[33ch]+54h+i).
    /// </summary>
    public static void LabelStrips(MenuProgram program, int[] widths, Action<MenuPacket> add)
    {
        for (int row = 4; row < 6; row++)
            add(MenuStatusScreen.Strip(row, 4, widths[row], program.UHalf(0x801e9f68 + (uint)row * 4), program.UHalf(0x801e9f70 + (uint)row * 4)));
    }

    /// <summary>
    /// 801d8ea4(slot, 0, 0, 1) linked by 801cebb4: five text-strip rows at (d0h, 801e9d88[row]): the Gear's weapon (+ch, names
    /// 80033a5c), its second gun (+fh) and its three accessories (+9.., names 80033a2c), each 801e7c50's strip with vbase ch.
    /// </summary>
    public static void Parts(MenuProgram program, int[] widths, Action<MenuPacket> add)
    {
        for (int row = 0; row < 5; row++) add(MenuStatusScreen.Strip(row, 0xc, widths[row], 0xd0, program.Word(0x801e9d88 + (uint)row * 4)));
    }

    /// <summary>The Gear view of the member on show, from the one roster record and the Gear page values of the screen state.</summary>
    public static MenuGearView View(XenoDisc disc, MenuProgram program, GearScreenState screen, MainMenuState menu, uint playTicks)
    {
        var record = screen.Character; var gear = screen.Gear; var shown = screen.Shown; var text = MenuText.For(disc);
        var values = new MenuPageValues((uint)shown.Hp, (uint)shown.MaxHp, (uint)shown.Fuel, (uint)shown.MaxFuel, record.Level, record.PhysicalExp,
            unchecked((uint)record.PhysicalExpRemaining), (uint)gear.Weight, 0);
        int[] stats = [shown.Attack, shown.Defence, shown.EtherDefence, shown.Response, shown.Agility, shown.EtherAmp];
        int[] parts = [text.GearWeapon(gear.WeaponId), text.GearWeapon(gear.SecondGunId), text.GearAccessory(gear.Accessories[0]), text.GearAccessory(gear.Accessories[1]), text.GearAccessory(gear.Accessories[2])];
        var labels = new int[6];
        for (int row = 0; row < 6; row++) labels[row] = text.Menu(Text(program, screen.Mounted, row));
        return new(screen.Member, record.Id, gear.Id, screen.Mounted, values, stats, parts, labels, menu.Cursor, screen.Cursor, menu.GearMembers, playTicks);
    }
}
