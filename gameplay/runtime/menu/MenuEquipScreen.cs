// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The Equip screen's state as its drawing reads it (801e05d0 with the member's character record): the member slot, the
/// page (0 character equipment, 1 a gunner's ammunition), the row and scroll of the list, the candidate count of 801de5cc,
/// (Count: 801de5cc's result, the scroll limit), the shown and snapshot stats of 801e3a80, the equipment-name widths (80034eac) and the label-strip widths; the open
/// list (sp+60h), its cursor and the list cursor's calls (801db0a8), the compare flag (work[35ch]+32f2h), the candidate
/// rows 801de5cc rendered (the window's eight, null for id 0) and the widths of 801dff5c's three description lines (null:
/// nothing described).
/// </summary>
public sealed record MenuEquipView(MenuStatusView Status, int Page, int Row, int Top, int Count, CharacterDisplayStats Before, int[] StripWidths,
    bool ListOpen = false, int Cursor = 0, int ListTicks = 0, bool Compared = false, MenuEquipRow?[]? Rows = null, int[]? Description = null,
    bool ListAccessory = false, int Described = 0, int DescribedTable = 0);

/// <summary>A candidate row of the Equip list: its id, stack quantity and the widths of its name and quantity texts.</summary>
public sealed record MenuEquipRow(int Item, int Quantity, int NameWidth, int QuantityWidth);

/// <summary>
/// The Equip entry's drawing (801e0f78 -> 801e05d0), linked as the mode-0 frame list 801d1b20 links it: the label strips
/// (801d11f0 -> 801d0f54), the list cursor (801ce3c8), the cursor's draw mode alone (801ce338 with work[33ch]+4 clear), the
/// stat block (801ceb5c), the equipment names (801cebb4), the member's name (801d17c4), the scrollbar (801d1464), the L1/R1
/// markers (801d14b0), the four windows (801d0c78), the dimmed arc (801cec40) and the backdrop (801d1258). Every packet is
/// projected from its vertices with the identity of a settled frame, so the places are the builders' (x, y).
/// </summary>
public static class MenuEquipScreen
{
    private const int Entry = MenuMainScreen.ElementEntry;

    /// <summary>
    /// The Equip entry's opening frame by frame (801e0f78 from the top level's Confirm), <paramref name="frame"/> 0 the first:
    /// the top level with the markers (801d3488) through the far screen matrix; then the screen built (801e05d0) with 801d1e80
    /// and 801d29a8(0, 0): the panels slide out while the screen matrix zooms in, its windows (+714h) and pieces drawn
    /// through it; a frame without panels or the gold window (801d2cb4); Equip's loop (801e0b14) while the zoom finishes,
    /// the play-time window still linked; then the loop (<see cref="Draw"/>).
    /// </summary>
    public static bool Entering(MenuProgram program, MainMenuView main, MenuEquipView view, int frame, MenuOrderTable table, MenuScreenMatrix? start = null)
    {
        const int Build = 1;
        int top = Build + MenuEntry.SlideOutFrames(main);
        if (frame > top && MenuEntry.Matrix(frame - 1, Build, start).Settled) { Draw(program, view, table); return true; }
        bool built = frame >= Build;
        Frame(program, view, table, MenuEntry.Matrix(frame, Build, start), new(built, built, built, view.Status.PlayTicks),
            frame < top ? new MenuEntry.Top(main, Math.Max(0, frame - Build), true, true) : null);
        return false;
    }

    /// <summary>
    /// Equip closing frame by frame (Cancel in its loop: 801d1eb0, 801d29a8(1, ..)): the list cursor gone, the screen through
    /// the matrix zooming out while the panels slide back in; the slide's last frame with the top level's windows and play
    /// time; a frame (801de3ac) without the rows, the member's name and Equip's windows; a frame (801de434) with the markers
    /// alone; then the top level (true: <paramref name="top"/> draws it).
    /// </summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuEquipView view, int frame, MenuOrderTable table, Action<MenuOrderTable> top)
    {
        int end = MenuEntry.CloseFrames(main);
        if (frame > end + 1) { top(table); return true; }
        var shown = MenuEntry.Closing(main, Math.Min(frame, end - 1))!.Value;
        bool settled = frame >= end - 1;
        Frame(program, view, table, MenuEntry.Closing(frame), new(frame <= end, frame < end, true, settled ? main.PlayTicks : null), shown);
        return false;
    }

    /// <summary>What a frame of the screen shows: the strips, stat block, names and scroll bar; the rows, member name,
    /// description and Equip's windows; the top level's play time and its window (null: not linked).</summary>
    private readonly record struct Shown(bool Page, bool Rows, bool Built, uint? Clock);

    /// <summary>An opening or closing frame: the screen through the screen matrix with the top level's panels and gold.</summary>
    private static void Frame(MenuProgram program, MenuEquipView view, MenuOrderTable table, MenuScreenMatrix matrix, Shown parts, MenuEntry.Top? top)
    {
        var through = matrix.Through(table.AddElement);
        var status = view.Status;
        bool page = parts.Page && parts.Built;
        if (page) LabelStrips(program, view, through);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (top is { } shown) MenuEntry.Panels(program, shown, table.AddElement);
        if (page)
        {
            MenuStatBlock.Draw(program, 0x80, 0x90, 0, status.Shown, status.Shown, through);
            MenuStatusScreen.EquipmentNames(program, status, 0x28, view.Page == 0 ? 5 : 9, 4, through);
        }
        MenuEntry.Money(program, top, table.AddElement);
        if (parts.Clock is { } ticks) MenuMainScreen.PlayTime(program, ticks, table.AddElement);
        if (parts.Rows && parts.Built)
        {
            Rows(view, through);
            MemberName(program, status, through);
            Description(view, through);
        }
        if (page) Scrollbar(program, view.Top, view.Count, through);
        MenuMarkers.Draw(program, 1, status.ListedMembers, through);
        var windows = new List<MenuWindow>();
        if (top is { Gold: true }) windows.Add(MenuMainScreen.Windows[0]);
        if (parts.Clock != null) windows.Add(MenuMainScreen.Windows[1]);
        if (parts.Rows && parts.Built) windows.AddRange(Windows(view.Page));
        MenuWindows.Link(program, table, windows, matrix);
        MenuArcs.Dimmed(program, status.MainCursor, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    public static void Draw(MenuProgram program, MenuEquipView view, MenuOrderTable table)
    {
        var status = view.Status;
        LabelStrips(program, view, table.AddElement);
        // 801e0c38: the open list unlinks the row cursor (work[428h]+140h).
        if (!view.ListOpen) ListCursor(program, view.Page, view.Row, table.AddElement);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        // 801e087c: 801d8de4(member, 1, list open, ...) places the block at (80h, 90h) on the Equip screen; with the list open
        // it shows the snapshot's values against the previewed ones.
        if (view.ListOpen) MenuStatBlock.Draw(program, 0x80, 0x90, 0, view.Before, status.Shown, table.AddElement, view.Compared);
        else MenuStatBlock.Draw(program, 0x80, 0x90, 0, status.Shown, status.Shown, table.AddElement);
        // 801e06ac: 801d8ea4(member, page + 1): four rows at x 28h, rows from 801e9d88[5] (page 0) or [9] (page 1).
        MenuStatusScreen.EquipmentNames(program, status, 0x28, view.Page == 0 ? 5 : 9, 4, table.AddElement);
        // 801e0760: 801db0a8(cursor, top, 3, 0) while the list is open: glyph 15bh + phase at (a0h, 14h + dh*cursor).
        if (view.ListOpen) program.Glyphs.Emit(table.AddElement, 0x15b + PsxMath.Mod(4 - view.ListTicks / 6, 5), 0xa0, 0x14 + 0xd * view.Cursor);
        Rows(view, table.AddElement);
        MemberName(program, status, table.AddElement);
        Description(view, table.AddElement);
        Scrollbar(program, view.Top, view.Count, table.AddElement);
        // 801de350: 801d3488(1, member) — index 1 of 801ea16c.
        MenuMarkers.Draw(program, 1, status.ListedMembers, table.AddElement);
        MenuWindows.Link(program, table, Windows(view.Page));
        MenuArcs.Dimmed(program, status.MainCursor, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// 801d17c4's rows (work[434h]+a10h+i): 801de5cc renders each candidate of the window with an id, the name (80033848 /
    /// 800337e8) in the low bits and the quantity (two font codes, c3h for no tens) in the high bits of one 28h x dh upload at
    /// (180h + (i&amp;1)*18h, 80h + (i/2)*dh); 801e7c50(record, i, 80h, 81h / 82h) places them at (a8h, 12h + dh*i) and
    /// (10ch, 12h + dh*i).
    /// </summary>
    public static void Rows(MenuEquipView view, Action<MenuPacket> add)
    {
        if (view.Rows == null) return;
        for (int i = 0; i < view.Rows.Length; i++)
        {
            if (view.Rows[i] is not { } row) continue;
            add(MenuItemsScreen.Strip(i, 1, true, row.NameWidth, 0xa8, 0x12 + 0xd * i));
            add(MenuItemsScreen.Strip(i, 2, true, row.QuantityWidth, 0x10c, 0x12 + 0xd * i));
        }
    }

    /// <summary>
    /// 801dff5c's description (work[434h]+a18h): three lines (80033728(table, id*3 + line)), each rendered into its own 28h x dh
    /// upload at (180h + ((line+8)&amp;1)*18h, 80h + ((line+8)/2)*dh) and placed by 801e7c50(record, line + 8, 80h, 81h) at
    /// (10h, (96h + 10h*line) &amp; ~1); linked by 801d17c4 after the member's name.
    /// </summary>
    public static void Description(MenuEquipView view, Action<MenuPacket> add)
    {
        if (view.Description is not { } widths) return;
        for (int line = 0; line < 3; line++) add(MenuItemsScreen.Strip(line + 8, 1, true, widths[line], 0x10, (0x96 + 0x10 * line) & ~1));
    }

    /// <summary>The description table of an Equip item (801dff5c: 0 weapon, 1 accessory; +2 on a Gear's page).</summary>
    public static int DescriptionTable(bool accessory, bool gear) => (accessory ? 1 : 0) + (gear ? 2 : 0);

    /// <summary>
    /// The four windows 801d397c opens (screen matrix, entry 4): 801de474 slot 4 at (10h, ch, 80h, 5ah) on page 0 (72h on
    /// page 1), and in 801e05d0 slot 2 (94h, ah, 94h, 74h) with the ornament, slot 3 (6ch, 87h, c4h, 48h) and slot 5
    /// (8, 8eh, 60h, 40h).
    /// </summary>
    public static IEnumerable<MenuWindow> Windows(int page) =>
    [
        new MenuWindow(2, 0x94, 0xa, 0x94, 0x74, ScreenMatrix: true, Ornament: true),
        new MenuWindow(3, 0x6c, 0x87, 0xc4, 0x48, ScreenMatrix: true),
        new MenuWindow(4, 0x10, 0xc, 0x80, page == 0 ? 0x5a : 0x72, ScreenMatrix: true),
        new MenuWindow(5, 8, 0x8e, 0x60, 0x40, ScreenMatrix: true),
    ];

    /// <summary>
    /// 801de2c8 renders the screen's six texts (bytes 801ea558, the character screen's set) into the strip records work+14e0h + 80h*i; 801de474
    /// places rows 0..1 (page 0) or 2..5 (page 1) through 801e8070 mode 3: (18h, 801e9f30[row]), as wide as the text, and
    /// 801d0f54 links the placed ones (work[33ch]+40h+i). Each is 801e7c50's strip with vbase 4.
    /// </summary>
    public static void LabelStrips(MenuProgram program, MenuEquipView view, Action<MenuPacket> add)
    {
        int first = view.Page == 0 ? 0 : 2, last = view.Page == 0 ? 2 : 6;
        for (int row = first; row < last; row++)
            add(MenuStatusScreen.Strip(row, 4, view.StripWidths[row], 0x18, program.UHalf(0x801e9f30 + (uint)row * 4)));
    }

    /// <summary>The six texts of the strips (801de2c8(gear): 801ea558 + gear*6; the character screen's are set 0, rendered once
    /// on entry and kept for every member).</summary>
    public static int Text(MenuProgram program, int gear, int row) => program.Byte(0x801ea558 + (uint)(gear * 6 + row));

    /// <summary>
    /// The list cursor: 801de33c's 801d22f4(3) builds glyph 108h at half scale at (0,0) into work[428h]; 801e08d4..801e0a30
    /// puts its corners at x 8ch..9ch, y 801e9dbc[page*4 + row] .. +10h; work[428h]+140h set by 801e0b44 links it.
    /// </summary>
    public static void ListCursor(MenuProgram program, int page, int row, Action<MenuPacket> add)
    {
        var built = new List<MenuPacket>();
        program.Glyphs.Emit(built.Add, 0x108, 0, 0, 0x800);
        int y = program.UHalf(0x801e9dbc + (uint)(page * 4 + row) * 4);
        var words = (uint[])built[0].Words.Clone();
        words[1] = PsxMath.PackPoint(0x8c, y); words[3] = PsxMath.PackPoint(0x9c, y); words[5] = PsxMath.PackPoint(0x8c, y + 0x10); words[7] = PsxMath.PackPoint(0x9c, y + 0x10);
        add(new MenuPacket(words));
    }

    /// <summary>
    /// 801df06c: 801d36e0(work[434h]+800h, member, 0, 0): the member's name from the party name strip (texels
    /// (801ea578[slot]*4, 801ea5c4[slot]), 48h x dh, CLUT of the character's parity) placed by 801c851c at
    /// (801ea17c[0] - 24h, 801ea18c[0]); linked by 801d17c4.
    /// </summary>
    public static void MemberName(MenuProgram program, MenuStatusView status, Action<MenuPacket> add) => MemberName(program, status.Slot, status.Character, 0, add);

    /// <summary>801d36e0(record, slot, 0, place): a character's name strip at (801ea17c[place] - 24h, 801ea18c[place]).</summary>
    public static void MemberName(MenuProgram program, int slot, int character, int place, Action<MenuPacket> add)
    {
        int x = program.Word(0x801ea17c + (uint)place * 4) - 0x24, y = program.UHalf(0x801ea18c + (uint)place * 4);
        add(MenuMainScreen.NameStrip(program, slot, character, x - program.Word(0x801e9b58), y - program.Word(0x801e9b5c)));
    }

    /// <summary>
    /// 801e0740: with 801de5cc's result (the candidates past the window's eight, the scroll limit) 801d3344(94h, 12h +
    /// top*100/limit/2, 32h), or (94h, 12h, 64h) with nothing to scroll: glyph 107h built at the place, its corners stretched
    /// by 801c851c to 8 wide and the given height; linked by 801d1464.
    /// </summary>
    public static void Scrollbar(MenuProgram program, int top, int limit, Action<MenuPacket> add)
    {
        int offset = limit == 0 ? 0 : top * 100 / limit / 2, height = limit == 0 ? 0x64 : 0x32;
        Bar(program, 0x94, 0x12 + offset, height, add);
    }

    /// <summary>801d3344(x, y, height): glyph 107h built at (x, y), its corners stretched by 801c851c to 8 wide and
    /// <paramref name="height"/> high.</summary>
    public static void Bar(MenuProgram program, int x, int y, int height, Action<MenuPacket> add)
    {
        var built = new List<MenuPacket>();
        program.Glyphs.Emit(built.Add, 0x107, x, y);
        var words = (uint[])built[0].Words.Clone();
        words[1] = PsxMath.PackPoint(x, y); words[3] = PsxMath.PackPoint(x + 8, y); words[5] = PsxMath.PackPoint(x, y + height); words[7] = PsxMath.PackPoint(x + 8, y + height);
        add(new MenuPacket(words));
    }

    /// <summary>The Equip view of a screen state after its first frame (the list and the recalculation of 801e06c4 / 801e0788).</summary>
    public static MenuEquipView View(XenoDisc disc, MenuProgram program, EquipScreenState equip, int mainCursor, int listed, int listTicks = 0)
    {
        var record = equip.Character; var text = MenuText.For(disc); var named = equip.Named;
        // 801d8ea4(member, page + 1): the weapon and accessories, or the four ammunition rows (weapon names).
        int[] widths = equip.Page != 0 ? [text.Weapon(named[0]), text.Weapon(named[1]), text.Weapon(named[2]), text.Weapon(named[3])]
            : [text.Weapon(named[0]), text.Accessory(named[1]), text.Accessory(named[2]), text.Accessory(named[3])];
        var strips = new int[6];
        for (int row = 0; row < 6; row++) strips[row] = text.Menu(Text(program, 0, row));
        var status = new MenuStatusView(equip.Member, record.Id, record.Gear.Id, MenuViews.Member(record), record.PhysicalExp, equip.Shown, CharacterEquipmentCatalog.Weight(record, program.MetricWeights),
            widths, [], mainCursor, 0, listed, 0);
        var rows = new MenuEquipRow?[CharacterEquipRules.Visible];
        for (int i = 0; i < rows.Length; i++)
        {
            int index = equip.Top + i, id = index < CharacterEquipRules.Listed ? equip.Candidate(index) : 0; if (id == 0) continue;
            int quantity = equip.Quantity(index);
            rows[i] = new(id, quantity, text.Width(equip.ListAccessory ? text.AccessoryName(id) : text.WeaponName(id)), text.Width(text.Quantity(quantity)));
        }
        int[]? description = null; int table = DescriptionTable(equip.DescribedAccessory, false);
        if (equip.Described != 0)
        {
            description = [text.Width(text.EquipDescription(table, equip.Described, 0)), text.Width(text.EquipDescription(table, equip.Described, 1)), text.Width(text.EquipDescription(table, equip.Described, 2))];
        }
        return new(status, equip.Page, equip.Row, equip.Top, equip.MaxTop, equip.Before, strips, equip.ListOpen, equip.Cursor, listTicks, equip.Compared, rows, description,
            equip.ListAccessory, equip.Described, table);
    }
}
