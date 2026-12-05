// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>One stock row of the merchant's Buy list as 801cdd14 builds it: the encoded item (category * 100h + id), its
/// price, the widths 80034eac returned for its name and its price, whether the gold covers the price (flag 80h: bright) and the count
/// chosen for it (work[450h]+4654h + index).</summary>
public sealed record MenuShopRow(int Item, int Price, int NameWidth, int PriceWidth, bool Affordable, int Chosen);

/// <summary>
/// The Buy list (801cf780) of an open merchant: the eight rows from the list's first (<paramref name="Scroll"/>), the cursor
/// row, the stock count ([801d1f50]), the list cursor's ticks (calls of 801c7178 up to the drawn frame), the item under the
/// cursor with its description width and the count stored in its bank (801ce91c), the characters shown (work+30ch), the
/// gold panel's three figures (801cd8d0: gold, cost, gold left) and the width of the window's label (801d1fd4[0]).
/// </summary>
public sealed record MenuShopBuyView(MenuShopRow?[] Rows, int Cursor, int Scroll, int Count, int ListTicks, int Item, int DescriptionWidth,
    int Stored, int StoredWidth, MenuShopWearer[] Shown, uint Gold, uint Cost, uint Left, int LabelWidth);

/// <summary>A character the merchant shows (work+30ch) against the item under the cursor (801ceb3c): its class admits the item
/// (work[450h]+469ch: the frame pair), it wears it (801cdba0: the mark at +2d0h), and the changes of attack and defence
/// 801ce480 computes (each the size of the change and whether it falls).</summary>
public sealed record MenuShopWearer(int Character, bool Admits, bool Wears, int Attack, bool AttackFalls, int Defence, bool DefenceFalls);

/// <summary>
/// The merchant's Buy list (menu mode 4, kernel directory 16 file 7), linked by its frame routine 801cb014 as 801cabf4 links
/// it: the window label (801ca404, the text item of 801cbcf0 mode 1), the cursor's draw mode (801c8e28: its glyph is off),
/// the list cursor (801cab80 over 801c7178), the list element 801ccff4, the scroll bar (801c8ddc over 801c6f30), the dimmed
/// arc (801ca444), the windows (801c9ab4: slots 2, 3 and 5 of 801cf9b8..801cfa18) and the backdrop (801ca388).
/// </summary>
public static class MenuShopBuyScreen
{
    /// <summary>The Buy screen's text items (801cf93c: 801cbc88(1, 2, work+6e0h, 801d1fd4)), rendered by 801c5cbc with vbase 2.</summary>
    public const uint LabelTexts = 0x801d1fd4;
    public const int Labels = 2, LabelRowBase = 2;
    /// <summary>801cd6f8's four glyphs (bytes 801d2210, x words 801d2218, y words 801d2230): the count bar and the two
    /// labels under the portraits, and the cost's sign.</summary>
    public const uint PanelGlyphs = 0x801d2210, PanelX = 0x801d2218, PanelY = 0x801d2230;
    /// <summary>801cd5d0: the portraits' x (801d21cc + 4 * shown index) and y a6h.</summary>
    public const uint PortraitX = 0x801d21cc;
    /// <summary>801cd8d0's three figures: (x, y) words at 801d2248 (gold), 801d2250 (cost), 801d2258 (gold left).</summary>
    public const uint GoldPlace = 0x801d2248, CostPlace = 0x801d2250, LeftPlace = 0x801d2258;
    /// <summary>The stock count word 801c6f30 reads for the scroll bar.</summary>
    public const uint StockCount = 0x801d1f50;
    public const int Rows = 8, RowHeight = 0xd, ListTop = 0x32;

    /// <summary>
    /// Buy's entry frame by frame (801cf8xx from the options' Confirm), <paramref name="frame"/> 0 the first: the arc dimmed
    /// alone; then the windows (801c896c slots 2, 3, 5) and the list built with the zoom started (801cb340, the merchant's
    /// 801d1e80): 801cd5d0's eleven frames add the portraits (frame k: the listed characters below k), 801cd6f8 the panel's glyphs and the
    /// marks (neither through the matrix),
    /// the zoom's loop (801cfa44..801cfa68, the screen matrix of <see cref="MenuScreenMatrix"/>, the merchant's 801caed4)
    /// until it has finished; then 801cd8d0 the label and the gold panel, the loop. Returns false while the entry lasts.
    /// </summary>
    public static bool Entering(MenuProgram program, MenuShopBuyView view, int frame, MenuOrderTable table)
    {
        const int Portraits = 11, Build = 1;
        var matrix = MenuEntry.Matrix(frame, Build);
        if (frame >= EntryFrames) { Draw(program, view, table); return true; }
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        if (frame >= Build)
        {
            var through = matrix.Through(table.AddElement);
            ListCursor(program, view.Cursor, 0, through);
            List(program, view, through, portraitsBelow: Math.Min(frame, Portraits), panel: frame > Portraits, gold: false, portraits: table.AddElement);
            ScrollBar(program, view.Count, view.Scroll, through);
        }
        MenuMainScreen.Arc(program, MenuShopScreen.Buy, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, MenuShopScreen.ArcTable);
        if (frame >= Build) MenuWindows.Link(program, table, Windows, matrix);
        MenuMainScreen.Backdrop(table);
        return false;
    }

    /// <summary>The frames of Buy's entry before its loop's first (801cf884, where the list cursor 801c7178 starts counting).</summary>
    public static int EntryFrames
    {
        get { int frame = 13; while (!MenuEntry.Matrix(frame - 1, 1).Settled) frame++; return frame; }
    }

    /// <param name="label">The label is linked: false on the frame a Cancel leaves the list (the oracle's frame after the
    /// press shows the list without it; the first screen with its text item follows).</param>
    public static void Draw(MenuProgram program, MenuShopBuyView view, MenuOrderTable table, bool label = true)
    {
        // 801ca404: the label item 0 (801cbcf0 mode 1 at (ech, 7eh) .. + width, 8bh).
        if (label) table.AddElement(Label(view.LabelWidth));
        // 801c8e28: the cursor's draw mode; its glyph is not linked on this screen ([work+33ch]+4 clear).
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        ListCursor(program, view.Cursor, view.ListTicks, table.AddElement);
        List(program, view, table.AddElement);
        // 801c8ddc: the bar 801c6f30(ch, 32h, 3ch, count, first) built.
        ScrollBar(program, view.Count, view.Scroll, table.AddElement);
        MenuMainScreen.Arc(program, MenuShopScreen.Buy, packet => table.AddElement(MenuArcs.Faded(packet, 0x20)), 3, MenuShopScreen.ArcTable);
        MenuWindows.Link(program, table, Windows);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>801cf9b8..801cfa18: 801c896c(slot, x, y, w, h, 0, 1, 4, ornament): the list (slot 2, with the ornament), the
    /// description (slot 3) and the stored count (slot 5), each through the screen's matrix.</summary>
    public static readonly MenuWindow[] Windows =
    [
        new(2, 0xc, 0x2a, 0xc4, 0x74, ScreenMatrix: true, Ornament: true),
        new(3, 0x20, 0xe, 0xfc, 0x14, ScreenMatrix: true),
        new(5, 0xe0, 0x7a, 0x40, 0x24, ScreenMatrix: true),
    ];

    /// <summary>801cbcf0 mode 1 for item 0: its 801c5a7c packet (page 5, texels (0, ((0 + 2)/4)*dh), the even CLUT) at
    /// (ech, 7eh) to (ech + width, 8bh).</summary>
    public static MenuPacket Label(int width) =>
        MenuPacket.TexturedQuad([(0xec, 0x7e), (0xec + width, 0x7e), (0xec, 0x8b), (0xec + width, 0x8b)], [(0, 0), (width, 0), (0, 0xd), (width, 0xd)],
            MenuPacket.Clut(0, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false);

    /// <summary>
    /// 801c7178(row, first, 0, 0): its record (work[444h]) counts calls at +74h; every sixth the phase +70h steps down, wrapping
    /// from -1 to 4. Glyph 15bh + phase built at the origin and moved by 801c6e90 by (1ch, 32h + row*dh).
    /// </summary>
    public static void ListCursor(MenuProgram program, int row, int ticks, Action<MenuPacket> add)
    {
        int phase = ((4 - ticks / 6) % 5 + 5) % 5;
        program.Glyphs.Emit(add, 0x15b + phase, 0x1c, ListTop + row * RowHeight);
    }

    /// <summary>
    /// 801c6f30(ch, 32h, 3ch, count, first): glyph 107h at (ch, 32h) stretched by 801c6e90 to 8 wide; fewer than nine rows
    /// give it 64h high at the top, otherwise 3ch high moved down by ((first*100)/(count-8))*4000/10000.
    /// </summary>
    public static void ScrollBar(MenuProgram program, int count, int first, Action<MenuPacket> add)
    {
        if (count < 9) { MenuEquipScreen.Bar(program, 0xc, ListTop, 0x64, add); return; }
        int offset = first * 100 / (count - 8) * 4000 / 10000;
        MenuEquipScreen.Bar(program, 0xc, ListTop + offset, 0x3c, add);
    }

    /// <summary>
    /// 801ccff4 (while [work+33ch]+5ah): 801cd6f8's glyphs (+5a0h), the portraits of 801cd5d0 (+0), the rows of 801cdd14
    /// (name then price, +3c30h / +4030h + 80h*row), the description (+4430h, while an item is under the cursor), the
    /// stored count (+45b0h), the gold panel's separator (+3bf0h) and figures (+c80h, +f50h, +1ae0h) and the chosen counts
    /// of the rows (+1db0h + 140h*row). The equipment comparison of 801ceb3c (+2d0h labels, +3890h pairs, +27b0h / +3020h
    /// figures) is drawn for character weapons and accessories only, which this view refuses.
    /// </summary>
    /// <param name="portraitsBelow">801cd5d0's unfold: only the shown characters below this id have their portrait.</param>
    /// <param name="panel">801cd6f8 has built the panel's glyphs and the marks.</param>
    /// <param name="gold">801cd8d0 has built the gold panel.</param>
    /// <param name="portraits">Where the portraits, the panel's glyphs and the marks go (801cd5d0 / 801cd6f8 build them at their
    /// places: not through the screen matrix).</param>
    public static void List(MenuProgram program, MenuShopBuyView view, Action<MenuPacket> add, int portraitsBelow = int.MaxValue, bool panel = true, bool gold = true, Action<MenuPacket>? portraits = null)
    {
        Frames(program, view.Shown, add);
        if (panel) { Panel(program, PanelGlyphs, PanelX, PanelY, 4, portraits ?? add); Marks(program, view.Shown, portraits ?? add); }
        Portraits(program, Array.FindAll(view.Shown, w => w.Character < portraitsBelow), portraits ?? add);
        for (int row = 0; row < Rows; row++)
        {
            if (view.Rows[row] is not { } item) continue;
            int y = ListTop + row * RowHeight;
            add(MenuItemsScreen.Strip(row, 1, item.Affordable, item.NameWidth, 0x24, y));
            add(MenuItemsScreen.Strip(row, 2, item.Affordable, item.PriceWidth, 0x8c, y));
        }
        // 801ceb3c: the description (801c5a7c(+4430h, 0, 0, 0), texels (0, 4eh) by 801c5040, placed at (2ch, 12h)).
        if (view.Item != 0) add(MenuItemsScreen.Description(view.DescriptionWidth, 0x2c, 0x12));
        // 801ce91c: the stored count (801c5a7c(+45b0h, 9, 80h, 82h) at (f8h, 8eh)).
        add(MenuItemsScreen.Strip(9, 2, true, view.StoredWidth, 0xf8, 0x8e));
        if (gold) GoldPanel(program, view.Gold, view.Cost, view.Left, add);
        Chosen(program, ChosenGlyph, Array.ConvertAll(view.Rows, static row => row?.Chosen ?? 0), add);
        // 801cf038..801cf21c: per shown character the changes (attack at y beh, +27b0h; defence at c6h, +3020h): the last three
        // of 801c50e8's digits at 49h + 1ah*i + 8*digit, recoloured by 801cd404 (raw off; 80h, 40h, 40h for a rise, 40h, 40h,
        // 80h for a fall).
        for (int i = 0; i < view.Shown.Length; i++)
        {
            var wearer = view.Shown[i]; if (!wearer.Admits) continue;
            Change(program, wearer.Attack, wearer.AttackFalls, 0x49 + 0x1a * i, 0xbe, add);
            Change(program, wearer.Defence, wearer.DefenceFalls, 0x49 + 0x1a * i, 0xc6, add);
        }
    }

    /// <summary>801cdd14's chosen-count glyph (Buy); the Sell rows (801d05bc) draw e5h.</summary>
    public const int ChosenGlyph = 0xf1;

    /// <summary>801c6b90: the frame pair of shown character i (LINE_F3, red 0000ffh): (x, a6h) (x+18h, a6h) (x+18h, bch) and
    /// (x, a6h) (x, bch) (x+18h, bch), x = 801d21cc[i]; linked (+3890h, +3a40h) while its class admits the item (469ch + i).</summary>
    public static void Frames(MenuProgram program, MenuShopWearer[] shown, Action<MenuPacket> add, uint places = PortraitX)
    {
        for (int i = 0; i < shown.Length; i++)
        {
            if (!shown[i].Admits) continue;
            int x = program.Word(places + (uint)i * 4);
            add(MenuPacket.PolyLine([(x, 0xa6), (x + 0x18, 0xa6), (x + 0x18, 0xbc)], 0x0000ff, semi: false));
            add(MenuPacket.PolyLine([(x, 0xa6), (x, 0xbc), (x + 0x18, 0xbc)], 0x0000ff, semi: false));
        }
    }

    /// <summary>The panel's glyphs (+5a0h): <paramref name="count"/> glyphs of the byte table at their x and y words (Buy's
    /// 801cd6f8: four; Sell's 801cd7e4: two).</summary>
    public static void Panel(MenuProgram program, uint glyphs, uint xs, uint ys, int count, Action<MenuPacket> add)
    {
        for (int i = 0; i < count; i++) program.Glyphs.Emit(add, program.Byte(glyphs + (uint)i), program.Word(xs + (uint)i * 4), program.Word(ys + (uint)i * 4));
    }

    /// <summary>801cef40 (and Sell's 801cff58): the wearer's mark, glyph eh at (801d21cc[i] + eh, b4h) (+2d0h).</summary>
    public static void Marks(MenuProgram program, MenuShopWearer[] shown, Action<MenuPacket> add, uint places = PortraitX)
    {
        for (int i = 0; i < shown.Length; i++) if (shown[i].Wears) program.Glyphs.Emit(add, 0xe, program.Word(places + (uint)i * 4) + 0xe, 0xb4);
    }

    /// <summary>801cd5d0 (+0): glyph 14eh + character at (801d21cc[i], a6h).</summary>
    public static void Portraits(MenuProgram program, MenuShopWearer[] shown, Action<MenuPacket> add, uint places = PortraitX)
    {
        for (int i = 0; i < shown.Length; i++) program.Glyphs.Emit(add, 0x14e + shown[i].Character, program.Word(places + (uint)i * 4), 0xa6);
    }

    /// <summary>
    /// The gold panel (while 46b2h): 801c6d90's separator (LINE_F2, white, +3bf0h) from ([801d2250] - 8, [801d2254] + 9) to
    /// ([801d2250] + 4eh, same y), then 801cd8d0's three figures (+c80h, +f50h, +1ae0h) at 801d2248, 801d2250, 801d2258.
    /// </summary>
    public static void GoldPanel(MenuProgram program, uint gold, uint middle, uint result, Action<MenuPacket> add)
    {
        int lineX = program.Word(CostPlace), lineY = program.Word(CostPlace + 4) + 9;
        add(MenuPacket.Line((lineX - 8, lineY), (lineX + 0x4e, lineY), 0xffffff, semi: false));
        MenuMainScreen.Figure(program, gold, 0, 9, 0, 0, GoldPlace, byPosition: true, add);
        MenuMainScreen.Figure(program, middle, 0, 9, 0, 0, CostPlace, byPosition: true, add);
        MenuMainScreen.Figure(program, result, 0, 9, 0, 0, LeftPlace, byPosition: true, add);
    }

    /// <summary>The rows' chosen counts (+1db0h + 140h*row): <paramref name="glyph"/> at (b4h, 36h + row*dh), the tens (when
    /// not 0) at bch, the units at c4h (Buy 801ce22c..801ce3dc, Sell 801d09cc..801d0b74).</summary>
    public static void Chosen(MenuProgram program, int glyph, int[] counts, Action<MenuPacket> add)
    {
        for (int row = 0; row < Rows; row++)
        {
            int count = counts[row]; if (count <= 0) continue;
            int y = 0x36 + row * RowHeight;
            program.Glyphs.Emit(add, glyph, 0xb4, y);
            if (count / 10 % 256 != 0) program.Glyphs.Emit(add, count / 10 % 256, 0xbc, y);
            program.Glyphs.Emit(add, count % 10, 0xc4, y);
        }
    }

    /// <summary>One change figure: the last three digits, recoloured by 801cd404 (the Gear merchant's 801d0054, the same code).</summary>
    public static void Change(MenuProgram program, int value, bool falls, int x, int y, Action<MenuPacket> add)
    {
        if (value == 0) return;
        Span<int> digits = stackalloc int[MainMenuPanel.NumberDigits]; MainMenuPanel.Number((uint)value, digits);
        for (int i = 0; i < 3; i++)
        {
            int digit = digits[6 + i]; if (digit == MainMenuPanel.Blank) continue;
            program.Glyphs.Emit(packet =>
            {
                var words = (uint[])packet.Words.Clone();
                words[0] = (words[0] & 0xfe000000) | (falls ? 0x804040u : 0x404080u);
                add(new MenuPacket(words));
            }, digit, x + 8 * i, y);
        }
    }

    /// <summary>
    /// 801ce480(&amp;changes, &amp;falls, id, kind, character): attack for a character weapon (old: the worn weapon's power +ch plus
    /// record +58h; new: the item's power plus +58h), defence for a character accessory (old: +59h plus the three worn
    /// accessories' defence +8; new: +59h plus each worn one, one of the item's group +eh (not 0) replaced by the item, or,
    /// when none is, the item in place of the last of the weakest). Each change is new - old, or old - new with the fall set.
    /// </summary>
    public static (int Attack, bool AttackFalls, int Defence, bool DefenceFalls) Changes(MenuText text, CharacterState record, int item)
    {
        int id = item & 0xff, oldAttack = 0, newAttack = 0, oldDefence = 0, newDefence = 0;
        if (item >> 8 == 1)
        {
            if (record.Id == CharacterEquipRules.Gunner)
            {
                // 801ce550..801ce640: character 4's attack is the four ammunition rows' power +ch summed; the new sum takes the
                // item's power in place of each row of the item's class (+6) unless that class is 5.
                var bought = text.WeaponRecord(id);
                foreach (int row in record.Ammunition)
                {
                    var held = text.WeaponRecord(row);
                    oldAttack += held[0xc];
                    newAttack += held[6] == bought[6] && held[6] != 5 ? bought[0xc] : held[0xc];
                }
            }
            else
            {
                oldAttack = text.WeaponRecord(record.WeaponId)[0xc] + record.Attack;
                newAttack = text.WeaponRecord(id)[0xc] + record.Attack;
            }
        }
        else if (item >> 8 == 2)
        {
            var bought = text.AccessoryRecord(id);
            int group = bought[0xe] | bought[0xf] << 8;
            oldDefence = newDefence = record.Defence; bool replaced = false;
            foreach (int worn in record.Accessories)
            {
                var slot = text.AccessoryRecord(worn); int slotGroup = slot[0xe] | slot[0xf] << 8;
                oldDefence += slot[8];
                if (slotGroup != 0 && slotGroup == group) { newDefence += bought[8]; replaced = true; }
                else newDefence += slot[8];
            }
            if (!replaced)
            {
                int weakest = 0, least = 0xff;
                for (int i = 0; i < 3; i++) { int defence = text.AccessoryRecord(record.Accessories[i])[8]; if (defence <= least) { least = defence; weakest = i; } }
                newDefence = record.Defence + bought[8];
                for (int i = 0; i < 3; i++) if (i != weakest) newDefence += text.AccessoryRecord(record.Accessories[i])[8];
            }
        }
        return ((short)newAttack < (short)oldAttack ? oldAttack - newAttack : newAttack - oldAttack, (short)newAttack < (short)oldAttack,
            (short)newDefence < (short)oldDefence ? oldDefence - newDefence : newDefence - oldDefence, (short)newDefence < (short)oldDefence);
    }

    /// <summary>The label texts of the Buy screen (801d1fd4, two bytes).</summary>
    public static int[] LabelTextIds(MenuProgram program) => program.ByteArray(LabelTexts, Labels);

    /// <summary>
    /// The view of the one merchant state's Buy page. Rows (801cdd14): stock index first + row; a character weapon (category 1,
    /// merchant kind 0, name 80033848), a character accessory (category 2, kind 1, 800337e8) or an item (category 0, kind 2,
    /// 80033818); the price as five font codes (801cdfa0..801ce054: c3h for leading zeros, 10h + digit) through 80033b34;
    /// bright while the gold (8006ef58) is not below the price. Stored (801ce91c): the item's first slot in its bank.
    /// </summary>
    public static MenuShopBuyView View(XenoDisc disc, MenuProgram program, ShopState shop, int listTicks)
    {
        var world = shop.Campaign ?? throw new InvalidOperationException("The merchant is not open.");
        var text = MenuText.For(disc); var stock = shop.Catalog.Stock; var rows = new MenuShopRow?[Rows];
        uint cost = shop.PurchaseTotal, left = unchecked(world.Gold - cost);
        for (int row = 0; row < Rows; row++)
        {
            int index = shop.Scroll + row; if (index >= stock.Length) break;
            var entry = stock[index];
            rows[row] = new(entry.Item, (int)entry.Price, text.Width(Name(text, entry.Item)), text.Width(text.Price((int)entry.Price)), (long)(int)left >= entry.Price, shop.Basket[index]);
        }
        int cursor = shop.Scroll + shop.Cursor, item = cursor < stock.Length ? stock[cursor].Item : 0;
        int stored = item == 0 ? 0 : world.Inventory.Quantity(item);
        var shown = Wearers(text, world, item, changes: true);
        return new(rows, shop.Cursor, shop.Scroll, stock.Length, listTicks, item, item == 0 ? 0 : text.Width(Description(text, item)),
            stored, text.Width(text.Quantity(stored)), [.. shown], world.Gold, cost, left, text.Menu(program.Byte(LabelTexts)));
    }

    /// <summary>
    /// 801ceb3c (Buy) and 801cff58 (Sell) over the characters of work+30ch (801c58f4: recruited and inside the party frame
    /// mask, bits of 801d21f0): the class mask (record +0 of a weapon or accessory, 0 for an item: 801c50b0 sets 469ch + i)
    /// and the wearers (801cdba0: weapon +6ah, or the accessories +74h..+76h); Buy also computes 801ce480's changes.
    /// </summary>
    public static MenuShopWearer[] Wearers(MenuText text, XenoWorld world, int item, bool changes)
    {
        var shown = new System.Collections.Generic.List<MenuShopWearer>();
        int mask = (item >> 8) switch { 1 => text.WeaponRecord(item & 0xff)[0] | text.WeaponRecord(item & 0xff)[1] << 8, 2 => text.AccessoryRecord(item & 0xff)[0] | text.AccessoryRecord(item & 0xff)[1] << 8, _ => 0 };
        for (int character = 0; character < 11; character++)
        {
            var record = world.Roster.Get(character);
            if (!PartyOrganizationState.Selectable(world, record)) continue;
            bool wears = item >> 8 == 1 ? Wears(record, item & 0xff) : item >> 8 == 2 && Array.IndexOf(record.Accessories, item & 0xff) >= 0;
            bool admits = (mask & 1 << character) != 0;
            var (attack, attackFalls, defence, defenceFalls) = admits && changes ? Changes(text, record, item) : default;
            shown.Add(new(character, admits, wears, attack, attackFalls, defence, defenceFalls));
        }
        return [.. shown];
    }

    /// <summary>801cdba0 for a character weapon, every record alike: an id below 32h against the five bytes +6ah..+6eh (the
    /// weapon and the four further guns), an ammunition id (32h and above) against +6fh..+73h (the four rows and +73h).</summary>
    public static bool Wears(CharacterState record, int id) =>
        id < 0x32 ? record.WeaponId == id || Array.IndexOf(record.ExtraGuns, id) >= 0 : Array.IndexOf(record.Ammunition, id) >= 0 || record.Ammunition4 == id;

    /// <summary>801ceb3c: 80033728 over the description table of the item's kind (work[450h]+4634h weapons, +4638h
    /// accessories, +4630h items).</summary>
    public static byte[]? Description(MenuText text, int item) => text.ShopDescription(item >> 8, item & 0xff);

    /// <summary>The row's name: 80033848 (weapons), 800337e8 (accessories), 80033818 (items).</summary>
    public static byte[]? Name(MenuText text, int item) => (item >> 8) switch
    {
        0 => text.ItemName(item & 0xff),
        1 => text.WeaponName(item & 0xff),
        2 => text.AccessoryName(item & 0xff),
        _ => throw new ArgumentOutOfRangeException(nameof(item)),
    };
}
