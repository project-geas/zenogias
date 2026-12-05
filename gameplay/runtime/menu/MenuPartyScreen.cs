// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Menu;

/// <summary>What the party order program (menu mode 1) shows: the party slots ([work+33ch]+30h, null: ffh), the reserve list
/// from its first shown row (work+1e14h, null: ffh, six rows) and the small cursor's place (801ca810's index).</summary>
public sealed record MenuPartyView(MenuMember?[] Party, MenuMember?[] Reserve, int Cursor, int? Picked = null);

/// <summary>
/// The party order program (menu mode 1: kernel directory 16 file 4 at 801c5000, entry 801cb0a8), drawn as its frame routine
/// 801c94a0 links 801c9210's elements: the window opening (801c790c = the main menu's 801d3b00), the small cursors
/// (801c7a58), 801c846c, the member blocks (801c83d0: the six reserve blocks work+1df0h.., then the three party blocks
/// work+1e08h.. through 801c80bc), the windows (801c9098 = 801d0c78) and the backdrop (801c8040 = 801d1258). Every element is
/// built at its settled place.
/// </summary>
public static class MenuPartyScreen
{
    /// <summary>801ca690's places: the party blocks (x words 801cb22c, y words 801cb2b8, 38h apart) and the reserve blocks
    /// (801cb1e8, 801cb274, 20h apart); per block 17 places: labels 0..8, the portrait 9, level 10, ether level 11 (built,
    /// never linked), HP 12, maximum HP 13, EP 14, maximum EP 15, the name 16.</summary>
    public const uint PartyX = 0x801cb22c, PartyY = 0x801cb2b8, ReserveX = 0x801cb1e8, ReserveY = 0x801cb274;
    public const int PartyStride = 0x38, ReserveStride = 0x20, ReserveRows = 6;
    /// <summary>801c9a08's nine label glyphs (words, ffffh none) and the name strips' texels per character pair (u words
    /// 801cb344 * 4, v bytes 801cb390, rendered by 801c95a0 at (180h + u, v)).</summary>
    public const uint Labels = 0x801cb3dc, NameU = 0x801cb344, NameV = 0x801cb390;
    /// <summary>801ca810's small cursor places (x words 801cb1a0, y words 801cb1c4).</summary>
    public const uint CursorX = 0x801cb1a0, CursorY = 0x801cb1c4;
    /// <summary>801cad7c: 801c7788(2, 78h, 6, b8h, c8h, 1, 0, 4, 0), the program's one window (opening).</summary>
    public static readonly MenuWindow Window = new(2, 0x78, 6, 0xb8, 0xc8);

    public static void Draw(MenuProgram program, MenuPartyView view, MenuOrderTable table)
    {
        // 801c7a58 over its cursor records (work[428h]+140h + i): record 0 the cursor (801ca810: glyph 108h at half scale at
        // its place), record 1 the picked entry's mark, shown once an entry is picked (801cae88), at the picked place.
        table.AddElement(MenuFileScreen.SmallCursor(program, view.Cursor, CursorX, CursorY));
        if (view.Picked is { } picked) table.AddElement(MenuFileScreen.SmallCursor(program, picked, CursorX, CursorY));
        // 801c83d0: the reserve blocks, then the party blocks.
        for (int row = 0; row < ReserveRows; row++) if (row < view.Reserve.Length && view.Reserve[row] is { } member) Block(program, ReserveX, ReserveY, ReserveStride, row, member, table.AddElement);
        for (int slot = 0; slot < 3; slot++) if (view.Party[slot] is { } member) Block(program, PartyX, PartyY, PartyStride, slot, member, table.AddElement);
        MenuWindows.Link(program, table, [Window]);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// 801ca5c0(block, character, index, xs, ys, stride) built by 801c9a08, 801c9f80 and 801ca24c, linked by 801c80bc in this
    /// order: the portrait (+460h: glyph 14eh + character at place 9), the name (+4b0h: a 48h x dh POLY_FT4 at place 16,
    /// texels (801cb344[character/2]*4, 801cb390[character/2]) of page 6, the character's parity CLUT), the labels (+0),
    /// the level (+500h: digits 6..8 by position at place 10), HP (+6e0h: digits 6..8 by position, place 12), maximum HP
    /// (+870h: digits 6..8 as drawn, place 13), EP (+a00h: digits 7, 8 by position, place 14), maximum EP (+af0h: digits 7, 8
    /// as drawn, place 15). Every place's y is moved by stride * index.
    /// </summary>
    public static void Block(MenuProgram program, uint xs, uint ys, int stride, int index, MenuMember member, Action<MenuPacket> add)
    {
        int X(int place) => program.Word(xs + (uint)place * 4);
        int Y(int place) => program.Word(ys + (uint)place * 4) + stride * index;
        program.Glyphs.Emit(add, 0x14e + member.Character, X(9), Y(9));
        int pair = member.Character / 2;
        add(MenuMainScreen.NameQuad(X(16), Y(16), program.Word(NameU + (uint)pair * 4) << 2 & 0xff, program.Byte(NameV + (uint)pair * 4), member.Character));
        for (int i = 0; i < 9; i++)
        {
            int glyph = program.Word(Labels + (uint)i * 4); if (glyph == 0xffff) continue;
            program.Glyphs.Emit(add, glyph, X(i), Y(i));
        }
        Figure(program, (uint)member.Level, 6, 3, X(10), Y(10), byPosition: true, add);
        Figure(program, (uint)member.Hp, 6, 3, X(12), Y(12), byPosition: true, add);
        Figure(program, (uint)member.MaxHp, 6, 3, X(13), Y(13), byPosition: false, add);
        Figure(program, (uint)member.Ep, 7, 2, X(14), Y(14), byPosition: true, add);
        Figure(program, (uint)member.MaxEp, 7, 2, X(15), Y(15), byPosition: false, add);
    }

    /// <summary>The digits of 801c969c (= 801c80b8) from <paramref name="first"/>, the non-blank ones as glyph = digit at
    /// x + 8 per position (or per digit drawn).</summary>
    private static void Figure(MenuProgram program, uint value, int first, int count, int x, int y, bool byPosition, Action<MenuPacket> add) =>
        MenuCharacterPage.Figure(program, value, first, count, x, y, byPosition, add);

    /// <summary>A cursor place: the party slots 0..2, the reserve rows from 3 (801ca810's index, (side ? 3 : 0) + row).</summary>
    public static int Place(PartySide side, int row) => (side == PartySide.Reserve ? 3 : 0) + row;

    /// <summary>The program's view of an open organisation: its party, its reserve from <paramref name="first"/>, the cursor
    /// and the picked entry's mark.</summary>
    public static MenuPartyView View(XenoWorld world, PartyOrganizationState state, int first) =>
        View(world, state.Party, state.Reserve, first, Place(state.Side, state.Row - (state.Side == PartySide.Reserve ? first : 0))) with
        { Picked = state.Picked ? Place(state.PickedSide, state.PickedRow - (state.PickedSide == PartySide.Reserve ? first : 0)) : null };

    /// <summary>The program's view of the campaign: the party slots and the reserve (work+1e14h, filled by 801c991c from the
    /// recruited characters outside the party) from <paramref name="first"/>.</summary>
    public static MenuPartyView View(XenoWorld world, ReadOnlySpan<int> party, ReadOnlySpan<int> reserve, int first, int cursor)
    {
        MenuMember? Member(int id) => id >= 0 && world.Roster.TryGet(id, out var record) ? MenuViews.Member(record) : null;
        var slots = new MenuMember?[3]; for (int slot = 0; slot < 3; slot++) slots[slot] = Member(party[slot]);
        var rows = new MenuMember?[ReserveRows]; for (int row = 0; row < ReserveRows; row++) rows[row] = first + row < reserve.Length ? Member(reserve[first + row]) : null;
        return new(slots, rows, cursor);
    }
}
