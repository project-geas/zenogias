// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>One drawn row of the Items list (801da5bc): the slot's item, its quantity, whether 801da7c0 found it usable, and
/// the widths 80034eac returned for the name and the quantity (records +7eh, +87eh).</summary>
public readonly record struct MenuItemRow(int Item, int Quantity, bool Usable, int NameWidth, int QuantityWidth);

/// <summary>The description of the cell under the cursor (801da9a8): its row, the description's width (+117eh) and the target
/// label rows of 801dad70 (-1 none: the record's +6 has neither field nor battle use).</summary>
public readonly record struct MenuItemDescription(int Cell, int Width, int TargetRow, int RangeRow, int TargetWidth, int RangeWidth);

/// <summary>The Items entry's state as its drawing reads it (801dbe54): the list cursor cell (0..15) and scroll row, the scroll
/// limit of 801dbdb4, the list cursor's animation ticks (calls of 801db0a8 since the entry opened), the main cursor and the
/// play-time counter; the sixteen rows of the window (null where the slot is empty) and the description.</summary>
public sealed record MenuItemsView(int Cursor, int Scroll, int Limit, int CursorTicks, int MainCursor, uint PlayTicks,
    MenuItemRow?[] Rows, MenuItemDescription? Description);

/// <summary>
/// The Items entry's drawing (801dbe54), linked as the mode-0 frame list 801d1b20 links it: the target labels (801d11f0), the
/// cursor's draw mode alone (801ce338), the play time (801ce464), the list cursor (801d1aac), the rows and the description
/// (801d14fc), the scrollbar (801d1464), the play-time window and the list and description windows (801d0c78), the dimmed arc
/// (801cec40) and the backdrop (801d1258).
/// </summary>
public static class MenuItemsScreen
{
    private const int Entry = MenuMainScreen.ElementEntry;
    /// <summary>801da4d4: the eight label texts (bytes at 801ea548) rendered by 801e8018 into work+10e0h, vbase 4.</summary>
    public const uint LabelTexts = 0x801ea548;
    public const int Labels = 8;

    /// <summary>
    /// The Items entry's opening frame by frame (801dbe54 from the top level's Confirm), <paramref name="frame"/> 0 the first
    /// (the top level, the arc dimmed); then the screen built with 801d1e80 and 801d29a8(0, 0): the panels slide out while
    /// the screen matrix zooms in, its windows (+714h) and pieces through it; a frame without panels or the gold window
    /// (801d2cb4); then Items' loop (801dbec4), drawn through the matrix until the zoom has finished.
    /// </summary>
    public static bool Entering(MenuProgram program, MainMenuView main, MenuItemsView view, int frame, MenuOrderTable table, MenuScreenMatrix? start = null)
    {
        const int Build = 1;
        int top = Build + MenuEntry.SlideOutFrames(main);
        var matrix = MenuEntry.Matrix(frame, Build, start);
        bool built = frame >= Build;
        Frame(program, view, table, built ? matrix : null, built, frame < top ? new MenuEntry.Top(main, Math.Max(0, frame - Build), true, true) : null, true);
        return frame > top && matrix.Settled;
    }

    /// <summary>
    /// Items closing frame by frame (Cancel in its loop: 801d1eb0, 801d29a8(1, ..)): the list cursor gone, the screen through
    /// the matrix zooming out while the panels slide back in; the slide's last frame with the gold window; then the top level
    /// (true: <paramref name="top"/> draws it).
    /// </summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuItemsView view, int frame, MenuOrderTable table, Action<MenuOrderTable> top)
    {
        if (MenuEntry.Closing(main, frame) is not { } shown) { top(table); return true; }
        Frame(program, view, table, MenuEntry.Closing(frame), true, shown, false);
        return false;
    }

    public static void Draw(MenuProgram program, MenuItemsView view, MenuOrderTable table) => Frame(program, view, table, null, true, null, true);

    /// <summary>The loop's frame (<see cref="Draw"/>); while the entry opens or closes, through the screen matrix, before the
    /// build (<paramref name="built"/> false) only the top level's, with the top level's panels and gold.</summary>
    private static void Frame(MenuProgram program, MenuItemsView view, MenuOrderTable table, MenuScreenMatrix? matrix, bool built, MenuEntry.Top? top, bool listCursor)
    {
        if (view.Description is { TargetRow: >= 0 } labels)
        {
            // 801d11f0 links the placed label slots in row order: the target (0..2) before the range (3..6).
            table.AddElement(Label(program, labels.TargetRow, labels.TargetWidth));
            table.AddElement(Label(program, labels.RangeRow, labels.RangeWidth));
        }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        var through = matrix?.Through(table.AddElement) ?? table.AddElement;
        if (top is { } shown) MenuEntry.Panels(program, shown, table.AddElement);
        MenuEntry.Money(program, top, table.AddElement);
        MenuMainScreen.PlayTime(program, view.PlayTicks, table.AddElement);
        var windows = new System.Collections.Generic.List<MenuWindow>(top is { Gold: true } ? [MenuMainScreen.Windows[0]] : []);
        if (built)
        {
            if (listCursor) ListCursor(program, view.Cursor, view.CursorTicks, through);
            Rows(view, through);
            // 801dbed4..801dbf18: 801d3344(ch, 12h + scroll*step/100, height), the height and step of 801dbdb4 (801ea724 /
            // 801ea72c): 74h and 0 below sixteen occupied slots, else 4ah and 1068h / limit.
            int height = view.Limit == 0 ? 0x74 : 0x4a, step = view.Limit == 0 ? 0 : 0x1068 / view.Limit;
            MenuEquipScreen.Bar(program, 0xc, 0x12 + view.Scroll * step / 100, height, through);
            windows.AddRange(Windows);
        }
        else windows.Add(MenuMainScreen.Windows[1]);
        MenuWindows.Link(program, table, windows, matrix);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// 801d14fc (work[33ch]+48h set by 801da5bc): per shown cell (+1184h + i) its name record (+80h*i) and quantity record
    /// (+800h + 80h*i); then, with the description shown (+1194h), the copied name (+1000h), quantity (+1080h) and the
    /// description (+1100h).
    /// </summary>
    public static void Rows(MenuItemsView view, Action<MenuPacket> add)
    {
        for (int cell = 0; cell < view.Rows.Length; cell++)
        {
            if (view.Rows[cell] is not { } row) continue;
            add(Name(cell, row)); add(Quantity(cell, row));
        }
        if (view.Description is not { } description || view.Rows[description.Cell] is not { } shown) return;
        // 801daae0..801dbb8: the cell's records copied (8003f99c), placed at (10h, 93h) and (78h, 93h) (7ch for a one-digit
        // quantity, width 10h), colour 80h and semi-transparency off (80043bfc(.., 0)); the description at (1ch, a1h).
        add(Full(Strip(description.Cell, 1, shown.Usable, shown.NameWidth, 0x10, 0x93)));
        add(Full(Strip(description.Cell, 2, shown.Usable, shown.QuantityWidth, 0x78 | (shown.QuantityWidth == 0x10 ? 4 : 0), 0x93)));
        add(Description(description.Width));
    }

    /// <summary>801da84c..801da8b8: the name strip at (((cell&amp;1)*88h + 28h) &amp; ~7, (cell/2)*10h | eh).</summary>
    private static MenuPacket Name(int cell, MenuItemRow row) =>
        Strip(cell, 1, row.Usable, row.NameWidth, ((cell & 1) * 0x88 + 0x28) & ~7, (cell >> 1) * 0x10 | 0xe);

    /// <summary>The quantity strip at (((cell&amp;1)*88h + 90h) &amp; ~7, (cell/2)*10h | eh).</summary>
    private static MenuPacket Quantity(int cell, MenuItemRow row) =>
        Strip(cell, 2, row.Usable, row.QuantityWidth, ((cell & 1) * 0x88 + 0x90) & ~7, (cell >> 1) * 0x10 | 0xe);

    /// <summary>
    /// 801e7c50(record, cell, 80h, flags | plane) with a non-zero mode: texture page GetTPage(0, 0, 180h, 80h), texels
    /// ((cell&amp;1)*60h, (cell/2)*dh + 80h), the CLUT of plane - 1 (1 the name, 2 the quantity); without flag 80h (not usable)
    /// SetSemiTrans(1), colour 20h and blend 1 (the page | 20h). Placed by 801c851c at (x, y), the text's width by dh.
    /// </summary>
    public static MenuPacket Strip(int cell, int plane, bool usable, int width, int x, int y)
    {
        int u = (cell & 1) * 0x60, v = (cell >> 1) * 0xd + 0x80, level = usable ? 0x80 : 0x20;
        return MenuPacket.TexturedQuad([(x, y), (x + width, y), (x, y + 13), (x + width, y + 13)], [(u, v), (u + width, v), (u, v + 13), (u + width, v + 13)],
            MenuPacket.Clut((plane - 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x180, 0x80) | (usable ? 0 : 0x20), level * 0x010101, semi: !usable, raw: false);
    }

    /// <summary>Colour 80h and semi-transparency off on a copied strip (801dabc4..801dad1c); its page is kept.</summary>
    public static MenuPacket Full(MenuPacket packet)
    {
        var words = (uint[])packet.Words.Clone();
        words[0] = (words[0] & 0xfd000000) | 0x808080;
        return new MenuPacket(words);
    }

    /// <summary>
    /// 801daa94: 801e7c50(+1100h, row, 0, 0) (page 5, the CLUT of the row's parity, colour 80h) set by 801e920c to texels
    /// (0, 4eh) .. +width, dh, and placed by 801c851c at (x, y): (1ch, a1h) for the item's one line; the Abilities entry's two
    /// lines (801dd094..801dd1b0: rows 0 and 1) at (1ch, 9eh) and (1ch, aeh).
    /// </summary>
    public static MenuPacket Description(int width, int x = 0x1c, int y = 0xa1, int row = 0) =>
        MenuPacket.TexturedQuad([(x, y), (x + width, y), (x, y + 13), (x + width, y + 13)], [(0, 0x4e), (width, 0x4e), (0, 0x4e + 13), (width, 0x4e + 13)],
            MenuPacket.Clut((row & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false);

    /// <summary>
    /// 801e8070(8, work+10e0h, .., row, 0, mode 1): label <paramref name="row"/>'s strip (801e7c50 vbase 4) at (801e9ec4[row],
    /// 801e9ee4), colour 80h with semi-transparency off (801dae20..801daf60).
    /// </summary>
    public static MenuPacket Label(MenuProgram program, int row, int width) =>
        MenuStatusScreen.Strip(row, 4, width, program.UHalf(0x801e9ec4 + (uint)row * 4), program.UHalf(0x801e9ee4));

    /// <summary>The play-time window and 801dbf50..801dbf9c's two (screen matrix, entry 4): slot 3 (ch, ah, 124h, 84h) with the
    /// ornament, slot 4 (8, 8fh, 130h, 22h).</summary>
    public static readonly MenuWindow[] Windows =
    [
        new(1, 0xcc, 0xc6, 0x50, 0x10),
        new(3, 0xc, 0xa, 0x124, 0x84, ScreenMatrix: true, Ornament: true),
        new(4, 8, 0x8f, 0x130, 0x22, ScreenMatrix: true),
    ];

    /// <summary>
    /// 801db0a8(cell, scroll, mode, 0): its record (work[444h]) counts calls at +74h; every sixth the phase +70h steps down,
    /// wrapping from -1 to 4, starting at 4. Glyph 15bh + phase at (1ch + (cell&amp;1)*88h, 11h + (cell/2)*10h) in mode 0 (Items),
    /// (18h + (cell&amp;1)*88h, 14h + (cell/2)*10h) in mode 2 (the Abilities entry, 801db1f0).
    /// </summary>
    public static void ListCursor(MenuProgram program, int cell, int ticks, Action<MenuPacket> add, int mode = 0)
    {
        int phase = ((4 - ticks / 6) % 5 + 5) % 5;
        if (mode == 2) program.Glyphs.Emit(add, 0x15b + phase, 0x18 + (cell & 1) * 0x88, 0x14 + (cell >> 1) * 0x10);
        else program.Glyphs.Emit(add, 0x15b + phase, 0x1c + (cell & 1) * 0x88, 0x11 + (cell >> 1) * 0x10);
    }

    /// <summary>
    /// The view of an open Items screen: the rows 801da5bc draws for the window's sixteen slots (an item with a quantity;
    /// quantities above 99 shown as 99), and the description 801da9a8 draws for the cell under the cursor when it holds an
    /// item. Target labels (801dad70): record +6 &amp; c0h; the target row 2 for +4 &amp; 4000h, else 1 without +4 &amp; 1000h,
    /// else 0; the range row (+4 &amp; 3) + 3.
    /// </summary>
    public static MenuItemsView View(XenoDisc disc, MenuProgram program, ItemsScreenState items, int mainCursor, int cursorTicks, uint playTicks)
    {
        var text = MenuText.For(disc); var rows = new MenuItemRow?[ItemsScreenState.Visible];
        for (int cell = 0; cell < rows.Length; cell++)
        {
            int index = items.Scroll * 2 + cell; if (index >= FieldItemRules.Items) break;
            var stack = items.Stack(index); if (stack.Item == 0 || stack.Quantity == 0) continue;
            int quantity = Math.Min(stack.Quantity, 99);
            rows[cell] = new(stack.Item, quantity, items.Usable(index), text.Width(text.ItemName(stack.Item)), text.Width(text.Quantity(quantity)));
        }
        MenuItemDescription? description = null;
        if (rows[items.Cursor] is { } shown)
        {
            var item = items.Item(items.Index); int target = -1, range = -1, flags = text.ItemTarget(shown.Item);
            if ((item.Availability & 0xc0) != 0)
            {
                target = (flags & 0x4000) != 0 ? 2 : (flags & 0x1000) == 0 ? 1 : 0;
                range = (flags & 3) + 3;
            }
            description = new(items.Cursor, text.Width(text.ItemDescription(shown.Item)), target, range,
                target < 0 ? 0 : text.Menu(program.Byte(LabelTexts + (uint)target)), range < 0 ? 0 : text.Menu(program.Byte(LabelTexts + (uint)range)));
        }
        return new(items.Cursor, items.Scroll, items.Limit, cursorTicks, mainCursor, playTicks, rows, description);
    }

    /// <summary>The label texts of the Items entry (801ea548, eight bytes).</summary>
    public static int[] LabelTextIds(MenuProgram program) => program.ByteArray(LabelTexts, Labels);
}
