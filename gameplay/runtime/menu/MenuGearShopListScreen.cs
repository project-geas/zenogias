// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>One row of the Gear merchant's list as 801d2b74 builds it: the part's kind and id, its price, the widths 80034eac
/// returned for its name and its price, flag 80h (the gold covers the price and 801c527c admits the part on the pilot's Gear:
/// bright) and the count chosen for it (work[450h]+4654h + index).</summary>
public sealed record MenuGearShopRow(int Kind, int Item, int Price, int NameWidth, int PriceWidth, bool Bright, int Chosen);

/// <summary>A pilot the Gear merchant shows (work+30ch, 801c5b64) against the part under the cursor (801d3c78): the pilot's
/// Gear admits the part (801c527c over the part's flags: 469ch + i), the Gear has it on (801d1078: the mark at +2d0h), and
/// for a Gear accessory or weapon the changes of attack and defence 801d3558 computes (each the size and whether it falls).</summary>
public sealed record MenuGearShopPilot(int Character, int Gear, bool Admits, bool Wears, int Attack, bool AttackFalls, int Defence, bool DefenceFalls);

/// <summary>
/// The list behind an option (801d498c(buy, tune): Buy's Parts and Weapons, Tune-up's Armor, Frame and Engine): the eight
/// rows from the list's first (<paramref name="Scroll"/>), the cursor row, the list's count (801d908c[list]), the list
/// cursor's ticks (801c78ec calls), the part under the cursor (kind, id, its description's width), the stored count (801d3a80,
/// Buy) or the Gear's present part (801d2950, Tune-up), the pilots shown, the gold panel's figures (801d06d8: gold, cost, the
/// trade-in for Tune-up, gold left), the label's width (the text item of 801ccee8 mode 1) and the decorations.
/// </summary>
public sealed record MenuGearShopListView(bool Tune, MenuGearShopRow?[] Rows, int Cursor, int Scroll, int Count, int ListTicks, int Kind, int Item,
    int DescriptionWidth, bool StoredShown, int StoredWidth, int PresentWidth, MenuGearShopPilot[] Shown, uint Gold, uint Cost, uint TradeIn, uint Left,
    int LabelWidth, int FirstLabelWidth, MenuGearShopDecorations Decorations);

/// <summary>
/// The Gear merchant's list (801d498c), linked by its frame routine 801cc1c4 through 801cb3d0: the label (801cabe0, the text
/// item of 801ccee8 mode 1), the cursor's draw mode (801c959c, its glyph off), the list cursor (801cb35c over 801c78ec), the
/// list element 801ce32c (the merchant's 801ccff4 with the present part, the trade-in and two lists more), the scroll bar
/// (801c9550 over 801c76a4), the arc dimmed (801cac20; the options hidden), the windows (801ca28c), the decorations
/// (801ce82c) and the merchant's mark. The routines it shares with the merchant are the same code (801d0220 = 801cd5d0,
/// 801c76a4 = 801c6f30, 801c78ec = 801c7178, 801c90e0 = 801c896c, ...), drawn by the merchant's implementation with this
/// program's tables.
/// </summary>
public static class MenuGearShopListScreen
{
    /// <summary>The label texts (801d6a2c: Stored, Equip), rendered by 801cce90(2, ..) with vbase 2.</summary>
    public const uint LabelTexts = 0x801d6a2c;
    public const int Labels = 2, LabelRowBase = 2;
    /// <summary>The pilots' places (801d6c44[i]: portraits at (x, a6h), frames, marks at (x + eh, b4h)).</summary>
    public const uint PilotX = 0x801d6c44;
    /// <summary>801d04e8(tune): four glyphs (bytes 801d6d08 + 4*tune, x words 801d6d14 + 10h*tune, y words 801d6d3c + 10h*tune).</summary>
    public const uint PanelGlyphs = 0x801d6d08, PanelX = 0x801d6d14, PanelY = 0x801d6d3c;
    /// <summary>801d06d8's places: gold (801d6d64, 801d6d68), cost and trade-in (801d6d6c, 801d6d70), gold left (801d6d74, 801d6d78).</summary>
    public const uint GoldPlace = 0x801d6d64, CostPlace = 0x801d6d6c, LeftPlace = 0x801d6d74;
    /// <summary>The list counts (801d908c + 4*list) are made by the program's start; the lists 0..4 are the part kinds.</summary>
    public const int Rows = 8;

    /// <summary>
    /// The frames a sub-screen's list takes to open (Confirm on Buy's or Tune-up's list option: 801d5a60 -> 801cfc60, then
    /// 801d498c): 801cfc60 starts the decorations and shows frames (801cfe88) until the first blip is steady (+1ed9h = 2), then
    /// (801cfed8) until the box is (+1edbh = 2); 801d498c builds the list and shows one frame of its own (801d4bc8); the
    /// list's loop follows. The decorations' opening stages draw no random value, so the count is fixed by their tables.
    /// </summary>
    public static int EntryFrames(MenuProgram program, int entry)
    {
        var decorations = new MenuGearShopDecorations(); decorations.Start(); int frames = 0;
        while (decorations.Blips[0] != 2 && frames < 1000) { decorations.Tick(program, entry, static (_, hi) => hi); frames++; }
        while (decorations.Box != 2 && frames < 1000) { decorations.Tick(program, entry, static (_, hi) => hi); frames++; }
        if (frames >= 1000) throw new InvalidOperationException("The Gear merchant's decorations never open.");
        return frames + 1;
    }

    /// <summary>
    /// A sub-screen's list opening frame by frame (<see cref="EntryFrames"/>), <paramref name="frame"/> 0 the first: the
    /// options, text item and panel gone, the cursor's draw mode, the L1 / R1 marks, the arc dimmed, the decorations as they
    /// open and the merchant's mark; 801d4bc8's frame without the marks; then the list (<see cref="Draw"/>, its view made when shown).
    /// </summary>
    public static bool Entering(MenuProgram program, XenoFont font, MenuGearShopView main, MenuGearShopDecorations decorations, Func<MenuGearShopListView> list, int frame, MenuOrderTable table, int entry) =>
        Entering(program, main, decorations, portraits => Draw(program, list(), table, portraits), frame, table, entry);

    /// <summary>A sub-screen's entry (<see cref="EntryFrames"/>, then <see cref="PortraitFrames"/>) with its own screen:
    /// <paramref name="draw"/>(portraitsBelow) draws it (int.MaxValue once 801d0220 is done).</summary>
    public static bool Entering(MenuProgram program, MenuGearShopView main, MenuGearShopDecorations decorations, Action<int> draw, int frame, MenuOrderTable table, int entry)
    {
        int frames = EntryFrames(program, entry);
        if (frame >= frames + PortraitFrames) { draw(int.MaxValue); return true; }
        if (frame >= frames) { draw(frame - frames + 1); return false; }
        Between(program, main, decorations, frame < frames - 1, table);
        return false;
    }

    /// <summary>The frames from a Cancel leaving the list to the options' loop reading the pad again.</summary>
    public const int LeavingFrames = 2;

    /// <summary>
    /// The list left (Cancel: 801d498c returns, 801d5b78): <paramref name="frame"/> 0 is 801d5b80's frame, 1 801d5b90's, then the
    /// options' loop (801d58e4) while the decorations retract. Returns true once the loop's own frames show.
    /// </summary>
    /// <param name="listed">The sub-screen was a list (801d498c's exit 801d0ec8 cleared [33ch]+3, +4, +ah: the options and the
    /// cursor's glyph are gone until 801d5ba8); Sell and Fuel keep them.</param>
    public static bool Leaving(MenuProgram program, XenoFont font, MenuGearShopView main, MenuGearShopDecorations decorations, int frame, bool marks, MenuOrderTable table, bool listed = true)
    {
        MenuGearShopScreen.Main(program, font, main, table, decorations, frame <= LeavingFrames ? (listed ? frame : LeavingFrames) : null, marks);
        return frame > LeavingFrames;
    }

    /// <summary>
    /// 801d0220's frames (the loop's first iteration, from 801d4e0c, before 801d04e8 and 801d06d8): eleven, s3 = 1..bh, each
    /// building the portraits (8002675c) of the listed characters below s3 (work+30ch[c] set) and showing a frame (801d0314).
    /// </summary>
    public const int PortraitFrames = 11;

    /// <summary>
    /// The list cursor's ticks (801c78ec calls, 801d4cb8: one per loop iteration) on frame <paramref name="frame"/> of the list's
    /// entry (<see cref="Entering"/>'s count): none before the loop, one from its first iteration through 801d0220's frames and
    /// the frame after them (that iteration's own, 801d4bc0), then one more a frame.
    /// </summary>
    public static int Ticks(MenuProgram program, int entry, int frame)
    {
        int frames = EntryFrames(program, entry);
        return frame < frames ? 0 : Math.Max(1, frame - frames - PortraitFrames + 1);
    }

    private static void Between(MenuProgram program, MenuGearShopView main, MenuGearShopDecorations decorations, bool marks, MenuOrderTable table)
    {
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (marks) for (int i = 0; i < 2; i++) program.Glyphs.Emit(table.AddElement, 0x164 + i, program.Word(MenuGearShopScreen.MarkX + (uint)i * 4), 0x64);
        MenuMainScreen.Arc(program, main.Cursor, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), MenuGearShopScreen.Entries, MenuGearShopScreen.ArcTable);
        decorations.Draw(program, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <param name="portraitsBelow">During 801d0220's frames (<see cref="PortraitFrames"/>): the portraits of the characters below
    /// it only, and neither 801d04e8's glyphs nor 801d06d8's gold panel (built after it).</param>
    public static void Draw(MenuProgram program, MenuGearShopListView view, MenuOrderTable table, int portraitsBelow = int.MaxValue)
    {
        // 801cabe0: the label, item tune (801ccee8 mode 1: item 0 at (ech, 7eh), others at (ceh, 7eh)).
        table.AddElement(Label(view.Tune ? 1 : 0, view.LabelWidth, view.FirstLabelWidth));
        // 801c959c: the cursor's draw mode; its glyph is off ([work+33ch]+4 clear).
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuShopBuyScreen.ListCursor(program, view.Cursor, view.ListTicks, table.AddElement);
        List(program, view, table.AddElement, portraitsBelow);
        MenuShopBuyScreen.ScrollBar(program, view.Count, view.Scroll, table.AddElement);
        MenuMainScreen.Arc(program, view.Tune ? MenuGearShopScreen.TuneUp : MenuGearShopScreen.Buy, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), MenuGearShopScreen.Entries, MenuGearShopScreen.ArcTable);
        MenuWindows.Link(program, table, Windows(view.Tune));
        view.Decorations.Draw(program, table.AddElement);
        // 801c7340: the merchant's mark, glyph 166h at (108h, 18h).
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <summary>801d4cd0..801d4d74: 801c90e0(slot, x, y, w, h, 0, 1, 4, ornament): the list (slot 2, c4h - 14h*tune wide, with
    /// the ornament), the description (slot 3) and the stored count / present part (slot 5: e0h, 40h wide for Buy; c8h, 70h
    /// for Tune-up), each through the screen's matrix.</summary>
    public static MenuWindow[] Windows(bool tune) =>
    [
        new(2, 0xc, 0x2a, 0xc4 - (tune ? 0x14 : 0), 0x74, ScreenMatrix: true, Ornament: true),
        new(3, 0x20, 0xe, 0xfc, 0x14, ScreenMatrix: true),
        new(5, tune ? 0xc8 : 0xe0, 0x7a, tune ? 0x70 : 0x40, 0x24, ScreenMatrix: true),
    ];

    /// <summary>801ccee8 mode 1: the 801c5a7c packet of item <paramref name="item"/> (page 5, texels (0, 0) + its width, the CLUT
    /// of its parity) at (ech, 7eh) for item 0, (ceh, 7eh) otherwise; its right edge is x + the width byte of item 0's record
    /// (+7eh of the first record, 801cd120: <paramref name="edge"/>), whichever item it is.</summary>
    public static MenuPacket Label(int item, int width, int edge)
    {
        int x = item == 0 ? 0xec : 0xce;
        return MenuPacket.TexturedQuad([(x, 0x7e), (x + edge, 0x7e), (x, 0x8b), (x + edge, 0x8b)], [(0, 0), (width, 0), (0, 0xd), (width, 0xd)],
            MenuPacket.Clut((item & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false);
    }

    /// <summary>801cc31c's small cursor places (= the merchant's 801cb13c: x words 801d6a60, y words 801d6a70; Yes 2, No 3).</summary>
    public const uint QuestionCursorX = 0x801d6a60, QuestionCursorY = 0x801d6a70;
    /// <summary>801cc530's window: 801c90e0(4, 42h, 46h, c0h, 40h, 0, 1, 4, 0) (the merchant's is bch wide).</summary>
    public static readonly MenuWindow QuestionWindow = new(4, 0x42, 0x46, 0xc0, 0x40, ScreenMatrix: true);
    /// <summary>801d5398's gold window: 801c90e0(5, a2h, a6h, 60h, 14h, 0, 1, 4, 0).</summary>
    public static readonly MenuWindow FuelWindow = new(5, 0xa2, 0xa6, 0x60, 0x14, ScreenMatrix: true);

    /// <summary>
    /// A question over the list (801ccc18 -> 801cc530, the merchant's 801cb384; the list element hidden: [work+33ch]+5ah clear):
    /// the small cursor (Yes or No), the message's three lines at (50h, 50h), the cursor's draw mode, Buy's total (801d0c20 over
    /// +1220h: the digits of 801c5298 at (6bh + 8*digit, 54h)), the arc dimmed, the window (slot 4: 42h, 46h, c0h, 40h), the
    /// decorations and the merchant's mark.
    /// </summary>
    /// <param name="windowCalls">The question window's opening (801d3b00's calls on slot 4: 0 not yet linked; below
    /// <see cref="MenuWindows.OpeningCalls"/> grown); <paramref name="text"/>: its text shown; <paramref name="cursor"/>: its
    /// loop runs (the small cursor).</param>
    public static void Question(MenuProgram program, XenoFont font, int entry, GearShopQuestion question, MenuGearShopDecorations decorations, MenuOrderTable table, uint? gold = null,
        int windowCalls = int.MaxValue, bool text = true, bool cursor = true)
    {
        // 801cca40 mode 0 (a notice without an answer: b8h, the afh before b2h) unlinks the cursor (work[428h]+142h, +143h).
        if (question.Cursor && cursor) table.AddElement(MenuFileScreen.SmallCursor(program, question.Yes ? 2 : 3, QuestionCursorX, QuestionCursorY));
        if (text) MenuFileScreen.MessageLines(program, font, question.Message, table.AddElement, 0x50, 0x50);
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        // 801d0c20(total, fuel): at (6bh + 8*digit, 54h), Fuel's at (53h + 8*digit, 64h).
        if (question.Total is uint total && text) Figure(program, total, gold == null ? 0x6b : 0x53, gold == null ? 0x54 : 0x64, table.AddElement);
        if (gold is uint money)
        {
            // 801d0d4c (+17c0h while [work+33ch]+64h): the gold's digits at (aah + 8*digit, aeh), then the G (glyph 10h) at (f2h, aeh).
            Figure(program, money, 0xaa, 0xae, table.AddElement);
            program.Glyphs.Emit(table.AddElement, 0x10, 0xf2, 0xae);
        }
        MenuMainScreen.Arc(program, entry, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), MenuGearShopScreen.Entries, MenuGearShopScreen.ArcTable);
        var windows = new System.Collections.Generic.List<MenuWindow>();
        int opened = MenuWindows.OpeningCalls(QuestionWindow);
        if (windowCalls > 0) windows.Add(windowCalls < opened ? MenuWindows.Grown(QuestionWindow, windowCalls) : QuestionWindow);
        if (gold != null) windows.Add(FuelWindow);
        MenuWindows.Link(program, table, windows);
        decorations.Draw(program, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <summary>
    /// Fuel's entry (801d5398 from 801d5a60): 801cfc60's frames while the decorations open (<see cref="EntryFrames"/> less
    /// 801d4bc8's, the marks shown), a frame with the gold window (slot 5) and the gold, then 801ccc18's question: its window
    /// grows (801d3b00) a call a frame, its text's two frames, then its loop (true).
    /// </summary>
    public static bool FuelEntering(MenuProgram program, XenoFont font, MenuGearShopView main, MenuGearShopDecorations decorations, GearShopQuestion question, uint gold, int frame, MenuOrderTable table, int entry)
    {
        int frames = EntryFrames(program, entry) - 1, opened = MenuWindows.OpeningCalls(QuestionWindow);
        if (frame < frames) { Between(program, main, decorations, true, table); return false; }
        int calls = frame - frames;
        if (calls >= opened + 3) { Question(program, font, main.Cursor, question, decorations, table, gold); return true; }
        Question(program, font, main.Cursor, question, decorations, table, gold, windowCalls: calls, text: calls > opened, cursor: false);
        return false;
    }

    /// <summary>The frames Fuel shows after its Yes before returning to the options (801d5398: the question closed, the gold
    /// window with the gold left).</summary>
    public const int PaidFrames = 2;

    /// <summary>One of <see cref="PaidFrames"/>: the cursor's draw mode, the gold (801d0d4c), the arc dimmed, the gold window,
    /// the decorations and the merchant's mark.</summary>
    public static void Paid(MenuProgram program, int entry, MenuGearShopDecorations decorations, uint gold, MenuOrderTable table)
    {
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        Figure(program, gold, 0xaa, 0xae, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x10, 0xf2, 0xae);
        MenuMainScreen.Arc(program, entry, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), MenuGearShopScreen.Entries, MenuGearShopScreen.ArcTable);
        MenuWindows.Link(program, table, [FuelWindow]);
        decorations.Draw(program, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <summary>801d05ec's two glyphs (Sell): bytes 801d6d10, x words 801d6d34, y words 801d6d5c.</summary>
    public const uint SalePanelGlyphs = 0x801d6d10, SalePanelX = 0x801d6d34, SalePanelY = 0x801d6d5c;

    /// <summary>
    /// Sell's list (801d2054), linked as the list: the cursor's draw mode, the list cursor, 801ce32c over Sell's buffers (the
    /// frames of the admitting pilots, 801d05ec's glyphs, the marks, the portraits, 801d18f8's rows: the name plane 1 at (24h,
    /// 32h + row*dh) and the count held plane 2 at (8ch, ..), both bright; 801d1304's name (plane 0 at (2ch, 12h)) and sale price
    /// (plane 1 at (98h, 12h)) of the part under the cursor; the gold panel (gold, sale total, gold after); the chosen counts,
    /// glyph e5h), the scroll bar, the arc dimmed on Sell, the windows (slots 2 and 3), the decorations and the mark.
    /// </summary>
    public static void Sale(MenuProgram program, GearShopState shop, MenuGearShopDecorations decorations, int listTicks, XenoDisc disc, MenuOrderTable table, int portraitsBelow = int.MaxValue)
    {
        bool built = portraitsBelow == int.MaxValue;
        var sale = shop.Sale ?? throw new InvalidOperationException("The Gear merchant shows no sale."); var text = MenuText.For(disc); var world = shop.Campaign!;
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuShopBuyScreen.ListCursor(program, sale.Cursor, listTicks, table.AddElement);
        int item = sale.CursorItem;
        var shown = Array.ConvertAll(Pilots(shop, sale.Kind, item, changes: false), static p => new MenuShopWearer(p.Character, p.Admits, p.Wears, 0, false, 0, false));
        MenuShopBuyScreen.Frames(program, shown, table.AddElement, PilotX);
        if (built) MenuShopBuyScreen.Panel(program, SalePanelGlyphs, SalePanelX, SalePanelY, 2, table.AddElement);
        MenuShopBuyScreen.Marks(program, shown, table.AddElement, PilotX);
        MenuShopBuyScreen.Portraits(program, Array.FindAll(shown, p => p.Character < portraitsBelow), table.AddElement, PilotX);
        var chosen = new int[Rows];
        for (int row = 0; row < Rows; row++)
        {
            int index = sale.Scroll + row; if (index >= sale.Items.Length) break;
            int y = MenuShopBuyScreen.ListTop + row * MenuShopBuyScreen.RowHeight;
            table.AddElement(MenuItemsScreen.Strip(row, 1, true, text.Width(text.GearPartName(sale.Kind, sale.Items[index])), 0x24, y));
            table.AddElement(MenuItemsScreen.Strip(row, 2, true, text.Width(text.Price(sale.Held[index])), 0x8c, y));
            chosen[row] = sale.Chosen[index];
        }
        if (item != 0)
        {
            table.AddElement(MenuItemsScreen.Description(text.Width(text.GearPartName(sale.Kind, item)), 0x2c, 0x12));
            table.AddElement(MenuItemsScreen.Description(text.Width(text.Price((int)shop.SalePrice(sale.Kind, item))), 0x98, 0x12, row: 1));
        }
        if (built) GoldPanel(program, false, world.Gold, sale.Total, 0, sale.After, table.AddElement);
        MenuShopBuyScreen.Chosen(program, MenuShopSellScreen.ChosenGlyph, chosen, table.AddElement);
        MenuShopBuyScreen.ScrollBar(program, sale.Items.Length, sale.Scroll, table.AddElement);
        MenuMainScreen.Arc(program, 1, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), MenuGearShopScreen.Entries, MenuGearShopScreen.ArcTable);
        MenuWindows.Link(program, table, [Windows(false)[0], Windows(false)[1]]);
        decorations.Draw(program, table.AddElement);
        program.Glyphs.Emit(table.AddElement, 0x166, 0x108, 0x18);
    }

    /// <summary>
    /// 801ce32c (while [work+33ch]+5ah), in its link order: the frames of the admitting pilots (+3890h), 801d04e8's glyphs
    /// (+5a0h), the marks (+2d0h), the portraits (+0), the rows (name +3c30h, price +4030h), the present part (+4530h, Tune-up),
    /// the description (+4430h), the stored count (+45b0h, Buy), the gold panel (separator +3bf0h, gold +c80h, cost +f50h, gold
    /// left +1ae0h, the trade-in +14f0h for Tune-up), the chosen counts (+1db0h) and the changes (+27b0h attack, +3020h defence).
    /// </summary>
    public static void List(MenuProgram program, MenuGearShopListView view, Action<MenuPacket> add, int portraitsBelow = int.MaxValue)
    {
        var shown = Array.ConvertAll(view.Shown, static p => new MenuShopWearer(p.Character, p.Admits, p.Wears, p.Attack, p.AttackFalls, p.Defence, p.DefenceFalls));
        bool built = portraitsBelow == int.MaxValue;
        MenuShopBuyScreen.Frames(program, shown, add, PilotX);
        int mode = view.Tune ? 1 : 0;
        if (built) MenuShopBuyScreen.Panel(program, PanelGlyphs + (uint)mode * 4, PanelX + (uint)mode * 0x10, PanelY + (uint)mode * 0x10, 4, add);
        MenuShopBuyScreen.Marks(program, shown, add, PilotX);
        MenuShopBuyScreen.Portraits(program, Array.FindAll(shown, p => p.Character < portraitsBelow), add, PilotX);
        for (int row = 0; row < Rows; row++)
        {
            if (view.Rows[row] is not { } item) continue;
            int y = MenuShopBuyScreen.ListTop + row * MenuShopBuyScreen.RowHeight;
            add(MenuItemsScreen.Strip(row, 1, item.Bright, item.NameWidth, 0x24, y));
            add(MenuItemsScreen.Strip(row, 2, item.Bright, item.PriceWidth, 0x8c, y));
        }
        // 801d2950: the Gear's present part (801c5ca8(+4530h, 9, 80h, 81h) at (d4h, 8eh)).
        if (view.Tune) add(MenuItemsScreen.Strip(9, 1, true, view.PresentWidth, 0xd4, 0x8e));
        // 801d3c78: the description (801c5ca8(+4430h, 0, 0, 0), texels (0, 4eh), placed at (2ch, 12h)) while a part is under the cursor.
        if (view.Item != 0) add(MenuItemsScreen.Description(view.DescriptionWidth, 0x2c, 0x12));
        // 801d3a80: the stored count (801c5ca8(+45b0h, 9, 80h, 82h) at (f8h, 8eh)), for Buy's kinds even on an empty row (the
        // count of id 0, 0).
        if (view.StoredShown) add(MenuItemsScreen.Strip(9, 2, true, view.StoredWidth, 0xf8, 0x8e));
        if (built) GoldPanel(program, view, add);
        MenuShopBuyScreen.Chosen(program, MenuShopBuyScreen.ChosenGlyph, Array.ConvertAll(view.Rows, static row => row?.Chosen ?? 0), add);
        // 801d4294..801d4470: per shown pilot the changes (attack at y beh, +27b0h; defence at c6h, +3020h), the last three of
        // 801c5298's digits at 49h + 1ah*i + 8*digit, recoloured by 801d0054 (= 801cd404).
        for (int i = 0; i < view.Shown.Length; i++)
        {
            var pilot = view.Shown[i]; if (!pilot.Admits || view.Kind < 3) continue;
            MenuShopBuyScreen.Change(program, pilot.Attack, pilot.AttackFalls, 0x49 + 0x1a * i, 0xbe, add);
            MenuShopBuyScreen.Change(program, pilot.Defence, pilot.DefenceFalls, 0x49 + 0x1a * i, 0xc6, add);
        }
    }

    /// <summary>
    /// 801d06d8(gold, cost, left, trade-in, tune): the separator (LINE_F2, white, +3bf0h) from (X - 8 - 10h*tune, Y + 9 - 8*tune)
    /// to (X + 4eh - 10h*tune, same y), X, Y = 801d6d6c / 801d6d70; then the nine digits of 801c5298 for each figure, each drawn
    /// digit at its position (8 apart): gold at (801d6d64 - 10h*tune, 801d6d68 - 10h*tune), cost at (801d6d6c - 10h*tune,
    /// 801d6d70 - 10h*tune), gold left at (801d6d74 - 10h*tune, 801d6d78 - 8*tune), the trade-in (Tune-up) at (801d6d6c - 10h,
    /// 801d6d70 - 8).
    /// </summary>
    public static void GoldPanel(MenuProgram program, MenuGearShopListView view, Action<MenuPacket> add) =>
        GoldPanel(program, view.Tune, view.Gold, view.Cost, view.TradeIn, view.Left, add);

    public static void GoldPanel(MenuProgram program, bool tune, uint gold, uint cost, uint tradeIn, uint left, Action<MenuPacket> add)
    {
        int t = tune ? 1 : 0, x = program.Word(CostPlace), y = program.Word(CostPlace + 4);
        add(MenuPacket.Line((x - 8 - 0x10 * t, y + 9 - 8 * t), (x + 0x4e - 0x10 * t, y + 9 - 8 * t), 0xffffff, semi: false));
        Figure(program, gold, program.Word(GoldPlace) - 0x10 * t, program.Word(GoldPlace + 4) - 0x10 * t, add);
        Figure(program, cost, x - 0x10 * t, y - 0x10 * t, add);
        Figure(program, left, program.Word(LeftPlace) - 0x10 * t, program.Word(LeftPlace + 4) - 8 * t, add);
        if (tune) Figure(program, tradeIn, x - 0x10, y - 8, add);
    }

    private static void Figure(MenuProgram program, uint value, int x, int y, Action<MenuPacket> add) =>
        MenuCharacterPage.Figure(program, value, 0, MainMenuPanel.NumberDigits, x, y, true, add);

    private static int LabelWidth(MenuProgram program, MenuText text, int item) => text.Width(BattleInterfaceSource.Entry(XenoDisc.Unpack(program.Bundle[3]), program.Byte(LabelTexts + (uint)item)));

    /// <summary>The label texts of the list (801d6a2c, two bytes).</summary>
    public static int[] LabelTextIds(MenuProgram program) => program.ByteArray(LabelTexts, Labels);

    /// <summary>
    /// The view of the one Gear merchant state's list. Rows (801d2b74): list index first + row; the name (armour, frame, engine:
    /// 80033728 over the program's name tables; accessories 80033a2c; weapons 80033a5c), the price as five font codes as the
    /// merchant's; bright while the gold (Tune-up: all of it; Buy: what the chosen counts leave) is not below the price and the
    /// part's flags admit the pilot's Gear (accessories and weapons: every Gear, 801d2f8c's -1). The cursor's part (801d3c78):
    /// its description, the pilots' admission (the part's flags, Gear weapons +4: the compatibility), the marks (801d1078) and
    /// the changes (801d3558).
    /// </summary>
    public static MenuGearShopListView View(XenoDisc disc, MenuProgram program, GearShopState shop, MenuGearShopDecorations decorations, int listTicks)
    {
        var world = shop.Campaign ?? throw new InvalidOperationException("The Gear merchant is not open.");
        var list = shop.List ?? throw new InvalidOperationException("The Gear merchant shows no list.");
        var text = MenuText.For(disc); var rows = new MenuGearShopRow?[Rows]; var equipment = shop.Equipment;
        for (int row = 0; row < Rows; row++)
        {
            int index = list.Scroll + row; if (index >= list.Items.Length) break;
            int item = list.Items[index]; if (item == 0) continue;
            int price = shop.Price((GearPartKind)list.Kind, item);
            uint gold = list.Tune ? world.Gold : list.Left;
            bool bright = gold >= (uint)price && (list.Kind >= 3 || shop.Admits((GearPartKind)list.Kind, item, shop.Pilot!.Gear.Id));
            rows[row] = new(list.Kind, item, price, text.Width(text.GearPartName(list.Kind, item)), text.Width(text.Price(price)), bright, list.Chosen[index]);
        }
        int cursorItem = list.CursorItem;
        var shown = Pilots(shop, list.Kind, cursorItem);
        int stored = cursorItem == 0 || list.Kind < 3 ? 0 : shop.Stored((GearPartKind)list.Kind, cursorItem);
        return new(list.Tune, rows, list.Cursor, list.Scroll, list.Items.Length, listTicks, list.Kind, cursorItem,
            cursorItem == 0 ? 0 : text.Width(text.GearPartDescription(list.Kind, cursorItem)), !list.Tune, text.Width(text.Quantity(stored)),
            list.Tune ? text.Width(text.GearPartName(list.Kind, shop.Present((GearPartKind)list.Kind))) : 0,
            shown, world.Gold, list.Cost, list.TradeIn, list.Left, LabelWidth(program, text, list.Tune ? 1 : 0), LabelWidth(program, text, 0), decorations);
    }

    /// <summary>801d3c78's pilots: each listed pilot (work+30ch, character order) with its Gear's admission of the part, its
    /// wearing it and, for Gear accessories and weapons it admits, 801d3558's changes.</summary>
    public static MenuGearShopPilot[] Pilots(GearShopState shop, int kind, int item, bool changes = true)
    {
        var shown = new System.Collections.Generic.List<MenuGearShopPilot>();
        foreach (var pilot in shop.Listed())
        {
            int gear = pilot.Gear.Id;
            bool admits = item != 0 && shop.Admits((GearPartKind)kind, item, gear), wears = item != 0 && shop.Wears((GearPartKind)kind, item, pilot);
            var (attack, attackFalls, defence, defenceFalls) = admits && kind >= 3 && changes ? shop.Changes((GearPartKind)kind, item, pilot) : default;
            shown.Add(new(pilot.Id, gear, admits, wears, attack, attackFalls, defence, defenceFalls));
        }
        return [.. shown];
    }
}
