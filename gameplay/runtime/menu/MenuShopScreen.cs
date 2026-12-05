// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The merchant program's drawing (menu mode 4: kernel directory 16 file 7 at 801c5000, entry 801ccd28), through the same
/// packets as the main menu. Its frame routine 801cb014 links the elements of 801cabf4 into entry 4 in this order: 801c8af0,
/// 801c9c2c, 801ca404 (text items), 801c8e28 (cursor), 801cab80, 801ccff4, 801c8ddc, 801ca444 (arc), 801cab0c, 801c9ab4;
/// then 801ca388 links the backdrop into entry 8. The merchant's routines that the main menu also has are byte-for-byte the
/// same code at other addresses (arc build 801cc5a0 = 801e8978, arc link 801ca444 = 801cec40, cursor build 801c6050 =
/// 801d1ee0, backdrop 801ca388 = 801d1258), so they are drawn by the one implementation with the merchant's tables.
/// </summary>
public static class MenuShopScreen
{
    /// <summary>The first screen's arc (801d1f54: Buy, Sell, Exit as (orb, label) pairs) and cursor places (801d2194 x,
    /// 801d21b0 y).</summary>
    public const uint ArcTable = 0x801d1f54, CursorX = 0x801d2194, CursorY = 0x801d21b0;
    /// <summary>The first screen's text items (801cca0c: 801cbc88(1, 4, work+6e0h, 801d1fcc)): four menu texts, the item x
    /// offsets at 801d1fd8 (one halfword per four bytes).</summary>
    public const uint ItemTexts = 0x801d1fcc, ItemOffsets = 0x801d1fd8;
    public const int Items = 4, ItemRowBase = 2;
    /// <summary>The first screen's entries (work+336h): 0 Exit, 1 Sell, 2 Buy.</summary>
    public const int Buy = 2;

    /// <summary>
    /// The first screen (Buy / Sell / Exit) with the cursor on entry <paramref name="cursor"/> (work+336h): the cursor's text
    /// item (801ccce4: 801cbcf0(4, items, 801d1fcc, 801d1fd8, ..., cursor, 0, 0)), the cursor (801c8e28), the three-entry arc
    /// (801ca444) and the backdrop (801ca388).
    /// </summary>
    /// <param name="undimmed">The arc as a return from Buy or Sell leaves it (801ca444 undims the dimmed packets in place,
    /// <see cref="MenuArcs.Undimmed"/>) until the cursor moves and the arc is built again.</param>
    public static void Main(MenuProgram program, XenoFont font, int cursor, MenuOrderTable table, bool undimmed = false)
    {
        table.AddElement(TextItem(program, font, cursor, ItemTexts, ItemOffsets, ItemRowBase, program.Word(CursorX + (uint)cursor * 4), program.Word(CursorY + (uint)cursor * 4)));
        MenuMainScreen.Cursor(program, cursor, table.AddElement, CursorX, CursorY);
        MenuMainScreen.Arc(program, cursor, undimmed ? packet => table.AddElement(MenuArcs.Undimmed(packet)) : table.AddElement, 3, ArcTable);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>The merchant's unfold: 801cc024(4, 801d1f54), four steps over the three entries.</summary>
    public const int UnfoldSteps = 4;

    /// <summary>
    /// The merchant's opening, frame by frame: the arc unfold (801cc024 = 801e8474, two frames a step, the cursor's draw mode
    /// alone), one more frame as it left the arc, then the loop (<see cref="Main"/>). Returns false while it lasts.
    /// </summary>
    public static bool Opening(MenuProgram program, XenoFont font, int cursor, int frame, MenuOrderTable table)
    {
        if (frame > UnfoldSteps * 2) { Main(program, font, cursor, table); return true; }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuMainScreen.ArcUnfold(program, Math.Min(frame / 2 + 1, UnfoldSteps), UnfoldSteps, table.AddElement, 3, ArcTable);
        MenuMainScreen.Backdrop(table); return false;
    }

    /// <summary>Sell's categories (801d1ca4): the option rows of 801cc278 (801d1f6c, row variant 0 + the first screen's
    /// cursor), the text items 801d1fd0 placed by 801cbcf0 at the cursor places from index 3 (offsets 801d1fe8).</summary>
    public const uint OptionTable = 0x801d1f6c, CategoryTexts = 0x801d1fd0, CategoryOffsets = 0x801d1fe8;
    public const int Categories = 4, CategoryPlaces = 3, Sell = 1;

    /// <summary>
    /// Sell's categories with the cursor on option <paramref name="cursor"/> (work+338h, 801d1ca4 starts it at 3): the
    /// text item (801cbcf0(4, 4, 801d1fd0, 801d1fe8, ..., cursor, 3, 0)), the cursor (801c8e28 at place cursor + 3), the
    /// first screen's arc dimmed on Sell (801ca444), the four options (801cab0c over 801cc278 / 801cc720) and the backdrop.
    /// </summary>
    /// <param name="item">The cursor's text item is linked: false on the frame Sell's list is left with Cancel (the oracle's
    /// frame after the press shows the categories without it).</param>
    public static void SellCategories(MenuProgram program, XenoFont font, int cursor, MenuOrderTable table, bool item = true)
    {
        int place = cursor + CategoryPlaces;
        if (item) table.AddElement(TextItem(program, font, cursor, CategoryTexts, CategoryOffsets, ItemRowBase, program.Word(CursorX + (uint)place * 4), program.Word(CursorY + (uint)place * 4)));
        MenuMainScreen.Cursor(program, place, table.AddElement, CursorX, CursorY);
        MenuMainScreen.Arc(program, Sell, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, ArcTable);
        MenuArcs.Options(program, 0, Sell, cursor, Categories, table.AddElement, OptionTable);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// Confirm on Sell: a frame with the arc dimmed (the cursor's draw mode alone), then 801cc278's unfold of the categories
    /// (<see cref="MenuArcs.OptionsUnfold"/>), then <see cref="SellCategories"/>. Returns false while it lasts.
    /// </summary>
    public static bool CategoriesOpening(MenuProgram program, XenoFont font, int cursor, int frame, MenuOrderTable table)
    {
        if (frame > MenuArcs.OptionFrames(Categories)) { SellCategories(program, font, cursor, table); return true; }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuMainScreen.Arc(program, Sell, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, ArcTable);
        MenuArcs.OptionsUnfold(program, OptionTable + (uint)(Sell * 32), frame, table.AddElement);
        MenuMainScreen.Backdrop(table); return false;
    }

    /// <summary>Sell's text items' menu texts (801d1fd0 bytes), rendered by 801cbc88 -> 801c5cbc as the first screen's.</summary>
    public static int[] CategoryTextIds(MenuProgram program) => program.ByteArray(CategoryTexts, Categories);

    /// <summary>The text items' menu texts (801d1fcc bytes), as 801c5cbc renders them two to a strip (<see cref="MenuVram.MenuTexts"/>).</summary>
    public static int[] ItemTextIds(MenuProgram program) => program.ByteArray(ItemTexts, Items);

    /// <summary>
    /// One text item's packet: 801c5a7c builds a raw-off POLY_FT4 (colour 80h, page GetTPage(0,0,140h,0)) over the item's
    /// strip half, texels (((i/2)&amp;1)*80h, ((i+row base)/4)*dh) to + (width, dh), CLUT of the item's parity (8005940c odd,
    /// 800595d4 even); the width is what the text renderer 80034eac returns (the text's advance). 801cbcf0 places item
    /// <paramref name="item"/> beside cursor place (x, y): x + 16h + its offset (801d1fd8), y - 22h to y - 15h.
    /// </summary>
    public static MenuPacket TextItem(MenuProgram program, XenoFont font, int item, uint texts, uint offsets, int rowBase, int x, int y)
    {
        var text = BattleInterfaceSource.Entry(XenoDisc.Unpack(program.Bundle[3]), program.Byte(texts + (uint)item)) ?? throw new InvalidOperationException($"Merchant text item {item} has no menu text.");
        LabelRaster.Cells(font, text, null, out int width);
        int u = (item / 2 & 1) * 0x80, v = (item + rowBase) / 4 * 0xd;
        int left = x + 0x16 + program.UHalf(offsets + (uint)item * 4), top = y - 0x22, bottom = y - 0x15;
        return MenuPacket.TexturedQuad([(left, top), (left + width, top), (left, bottom), (left + width, bottom)], [(u, v), (u + width, v), (u, v + 0xd), (u + width, v + 0xd)],
            MenuPacket.Clut((item & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false);
    }
}
