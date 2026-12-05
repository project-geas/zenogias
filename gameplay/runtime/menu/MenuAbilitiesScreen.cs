// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>One row of 801dc3d8's list: its value (the ether's cost; the EP for rows 12 and 13), whether it is drawn bright
/// (flag 80h), and the widths 80034eac returned for the name (+7eh) and the value (+77eh).</summary>
public readonly record struct MenuAbilityRow(int Value, bool Enabled, int NameWidth, int ValueWidth);

/// <summary>
/// The Abilities entry's state as its drawing reads it (801ddf24 in mode 0): the party slot and character, the cell under the
/// cursor and the list cursor's ticks, the fourteen rows of 801dc3d8 (twelve ether cells, null where unlearned; row 12 the EP,
/// row 13 the maximum), the description lines' widths (+f7eh, +ffeh) and the placed label rows with their widths.
/// </summary>
public sealed record MenuAbilitiesView(int Slot, int Character, int Cell, int CursorTicks, int MainCursor, int ListedMembers,
    MenuAbilityRow?[] Rows, (int First, int Second)? Description, IReadOnlyList<MenuAbilityLabel> Labels, int Kind = 0);

/// <summary>A label strip of work+10e0h placed by 801e8070 mode 2: row (text 801ea548[row]) at (801e9ee8[row],
/// 801e9f28[place]).</summary>
public readonly record struct MenuAbilityLabel(int Row, int Place, int Width);

/// <summary>
/// The Abilities entry's drawing (801de29c -> 801ddf24), linked as the mode-0 frame list 801d1b20 links it: the placed label
/// strips (801d0ed4, rows in order), the cursor's draw mode alone (801ce338), the list cursor (801d1aac, mode 2), the rows and
/// the description (801d1640), the L1/R1 markers (801d14b0, index 2), the four windows (801d0c78), the dimmed arc (801cec40)
/// and the backdrop (801d1258).
/// </summary>
public static class MenuAbilitiesScreen
{
    private const int Entry = MenuMainScreen.ElementEntry;
    public const int Rows = 14, Cells = 12;

    /// <summary>The Abilities entry; opened from Status's options (<paramref name="fromStatus"/>), Status's three options stay
    /// linked after the dimmed arc with the cursor's orb on Abilities (801e8b4c's row of the main cursor, option 1).</summary>
    /// <summary>
    /// The Abilities entry's opening frame by frame (801ddf24 from the top level's Confirm), <paramref name="frame"/> 0 the
    /// first (the top level, the arc dimmed, the markers through the far matrix); then the screen built with 801d1e80 and
    /// 801d29a8(0, 0): the panels slide out while the screen matrix zooms in, its windows (+714h) and pieces through it; a
    /// frame without panels or the gold window (801d2cb4); a frame (801de0ec) with the play-time window still linked; then
    /// the loop (801ddf9c) through the matrix until the zoom has finished.
    /// </summary>
    public static bool Entering(MenuProgram program, MainMenuView main, MenuAbilitiesView view, int frame, MenuOrderTable table, MenuScreenMatrix? start = null)
    {
        const int Build = 1;
        int top = Build + MenuEntry.SlideOutFrames(main);
        var matrix = MenuEntry.Matrix(frame, Build, start);
        bool built = frame >= Build;
        Frame(program, view, table, false, matrix, new(built, built, built, frame <= top + 1 ? main.PlayTicks : null), frame < top ? new MenuEntry.Top(main, Math.Max(0, frame - Build), true, true) : null);
        return frame > top + 1 && matrix.Settled;
    }

    /// <summary>
    /// Abilities closing frame by frame (Cancel in its loop: 801d1eb0, 801d29a8(1, ..)): the labels and the list cursor gone,
    /// the rows and windows through the matrix zooming out while the panels slide back in; the slide's last frame with the
    /// gold and play-time windows; a frame (801dc320) with the markers alone; then the top level (true: <paramref name="top"/>
    /// draws it).
    /// </summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuAbilitiesView view, int frame, MenuOrderTable table, Action<MenuOrderTable> top)
    {
        int end = MenuEntry.CloseFrames(main);
        if (frame > end) { top(table); return true; }
        var shown = MenuEntry.Closing(main, Math.Min(frame, end - 1))!.Value;
        bool rows = frame < end;
        Frame(program, view, table, false, MenuEntry.Closing(frame), new(false, false, rows, frame == end - 1 || frame == end ? main.PlayTicks : null), shown);
        return false;
    }

    public static void Draw(MenuProgram program, MenuAbilitiesView view, MenuOrderTable table, bool fromStatus = false) => Frame(program, view, table, fromStatus, null, new(true, true, true, null), null);

    /// <summary>What a frame of the screen shows: the label strips, the list cursor, the rows with their windows, and the
    /// top level's play time and its window (null: not linked).</summary>
    private readonly record struct Shown(bool Labels, bool ListCursor, bool Rows, uint? Clock);

    /// <summary>The loop's frame (<see cref="Draw"/>); while the entry opens or closes, through the screen matrix, with the
    /// top level's panels and gold.</summary>
    private static void Frame(MenuProgram program, MenuAbilitiesView view, MenuOrderTable table, bool fromStatus, MenuScreenMatrix? matrix, Shown parts, MenuEntry.Top? top)
    {
        var through = matrix?.Through(table.AddElement) ?? table.AddElement;
        if (parts.Labels) foreach (var label in view.Labels) through(Label(program, label));
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (top is { } shown) MenuEntry.Panels(program, shown, table.AddElement);
        MenuEntry.Money(program, top, table.AddElement);
        if (parts.Clock is { } ticks) MenuMainScreen.PlayTime(program, ticks, table.AddElement);
        if (parts.ListCursor) MenuItemsScreen.ListCursor(program, view.Cell, view.CursorTicks, through, mode: 2);
        if (parts.Rows) RowsAndDescription(program, view, through);
        MenuMarkers.Draw(program, 2, view.ListedMembers, through);
        var windows = new System.Collections.Generic.List<MenuWindow>();
        if (top is { Gold: true }) windows.Add(MenuMainScreen.Windows[0]);
        if (parts.Clock != null) windows.Add(MenuMainScreen.Windows[1]);
        if (parts.Rows) windows.AddRange(Windows(program, view.Kind));
        MenuWindows.Link(program, table, windows, matrix);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        if (fromStatus) MenuArcs.Options(program, 0, view.MainCursor, (int)StatusOption.Abilities, StatusScreenState.Options, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// 801d1640 (work[33ch]+4ah): per row with its flag (+1084h + row) the name record (+80h*row; rows 12 and 13 have none) and
    /// the value record (+700h + 80h*row); with the description shown (+1092h) the copied name (+e00h) and the two lines
    /// (+f00h, +f80h); then the member's name (+1000h).
    /// </summary>
    private static void RowsAndDescription(MenuProgram program, MenuAbilitiesView view, Action<MenuPacket> add)
    {
        for (int row = 0; row < Rows; row++)
        {
            if (view.Rows[row] is not { } shown) continue;
            if (row < Cells) add(MenuItemsScreen.Strip(row, 1, shown.Enabled, shown.NameWidth, ((row & 1) * 0x88 + 0x24) & ~3, ((row >> 1) * 0x10 + 0x12) & ~1));
            add(MenuItemsScreen.Strip(row, 2, shown.Enabled, shown.ValueWidth, program.Word(0x801e9ddc + (uint)row * 4), program.Word(0x801e9e14 + (uint)row * 4)));
        }
        if (view.Description is { } lines && view.Rows[view.Cell] is { } cell)
        {
            // 801dd1bc..801dd2b0: the cell's name record copied to +e00h, placed at (12h, 8eh), colour 80h, semi-transparency off.
            add(MenuItemsScreen.Full(MenuItemsScreen.Strip(view.Cell, 1, cell.Enabled, cell.NameWidth, 0x12, 0x8e)));
            add(MenuItemsScreen.Description(lines.First, 0x1c, 0x9e, 0));
            add(MenuItemsScreen.Description(lines.Second, 0x1c, 0xae, 1));
        }
        // 801dce0c: 801d36e0(+1000h, slot, 0, 1).
        MenuEquipScreen.MemberName(program, view.Slot, view.Character, 1, add);
    }

    /// <summary>801e8070 mode 2: the label's strip (801e7c50 vbase 4) at (801e9ee8[row], 801e9f28[place]).</summary>
    public static MenuPacket Label(MenuProgram program, MenuAbilityLabel label) =>
        MenuStatusScreen.Strip(label.Row, 4, label.Width, program.UHalf(0x801e9ee8 + (uint)label.Row * 4), program.UHalf(0x801e9f28 + (uint)label.Place * 4));

    /// <summary>
    /// 801ddff0..801de0bc: 801d397c with no opening, the screen's matrix, entry 4: slot 6 (10h, ah, 801e9788[kind], 70h), slot 5
    /// (ch, 86h, ach, 38h), slot 4 (801e9794[kind], a6h, 801e97a0[kind], 18h), slot 3 (c8h, 86h, 50h, 18h).
    /// </summary>
    public static IEnumerable<MenuWindow> Windows(MenuProgram program, int kind) =>
    [
        new MenuWindow(3, 0xc8, 0x86, 0x50, 0x18, ScreenMatrix: true),
        new MenuWindow(4, program.UHalf(0x801e9794 + (uint)kind * 4), 0xa6, program.UHalf(0x801e97a0 + (uint)kind * 4), 0x18, ScreenMatrix: true),
        new MenuWindow(5, 0xc, 0x86, 0xac, 0x38, ScreenMatrix: true),
        new MenuWindow(6, 0x10, 0xa, program.UHalf(0x801e9788 + (uint)kind * 4), 0x70, ScreenMatrix: true),
    ];

    /// <summary>
    /// The view of a character's list (mode 0) after the first frame: 801dc3d8's rows (a cell is listed when its bit is in the
    /// learned mask, record +2 through 801c8640; bright when 801dc3d8's flag has 80h), rows 12 and 13 the EP and its maximum,
    /// always bright; 801dce60's description of the cell when listed (lines (character*16 + cell)*2 and + 1) and its target
    /// labels (row 2 for +370h &amp; 4000h, else 1 without &amp; 1000h, else 0; the range row (&amp; 3) + 3; place 0); the EP labels,
    /// rows 6 and 7 at place 1 (801dcd64..801dcdf0; set again by 801dd558).
    /// </summary>
    public static MenuAbilitiesView View(XenoDisc disc, MenuProgram program, AbilitiesScreenState screen, int mainCursor, int listed, int cursorTicks)
    {
        var text = MenuText.For(disc); var member = screen.Character; int character = member.Id;
        var rows = new MenuAbilityRow?[Rows];
        for (int cell = 0; cell < Cells; cell++)
        {
            int flag = screen.Flag(cell); if (flag == 0) continue;
            var ether = screen.Ether(cell);
            rows[cell] = new(ether.Cost, (flag & AbilityRules.Enabled) != 0, text.Width(text.EtherName(character, cell)), text.Width(text.Quantity(ether.Cost)));
        }
        rows[12] = new((int)member.Ep, true, 0, text.Width(text.Quantity((int)member.Ep)));
        rows[13] = new((int)member.MaxEp, true, 0, text.Width(text.Quantity((int)member.MaxEp)));
        int LabelWidth(int row) => text.Menu(program.Byte(MenuItemsScreen.LabelTexts + (uint)row));
        var placed = new SortedDictionary<int, MenuAbilityLabel> { [6] = new(6, 1, LabelWidth(6)), [7] = new(7, 1, LabelWidth(7)) };
        (int, int)? description = null;
        if (rows[screen.Cursor] != null)
        {
            int line = (character * 16 + screen.Cursor) * 2;
            description = (text.Width(text.EtherDescription(line)), text.Width(text.EtherDescription(line + 1)));
            int flags = text.EtherTarget(character, screen.Cursor);
            int target = (flags & 0x4000) != 0 ? 2 : (flags & 0x1000) == 0 ? 1 : 0, range = (flags & 3) + 3;
            placed[target] = new(target, 0, LabelWidth(target)); placed[range] = new(range, 0, LabelWidth(range));
        }
        return new(screen.Member, character, screen.Cursor, cursorTicks, mainCursor, listed, rows, description, [.. placed.Values]);
    }
}
