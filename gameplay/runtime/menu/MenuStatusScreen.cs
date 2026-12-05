// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The Status screen's figures for one member (page 0 of 801d2ec0): the record's fields, the displayed values of 801e3a80
/// (<see cref="CharacterEquipmentCatalog.Display"/>), the weight of 801d78b8 (<see cref="CharacterEquipmentCatalog.Weight"/>)
/// and the pixel widths 80034eac returned for the equipment names (+7eh of each row's record).
/// </summary>
public sealed record MenuStatusView(int Slot, int Character, int GearId, MenuMember Member, uint Exp, CharacterDisplayStats Shown,
    (int Whole, int Tenth) Weight, int[] EquipmentWidths, int[] LabelWidths, int MainCursor, int Cursor, int ListedMembers, uint PlayTicks);

/// <summary>
/// The Status entry's drawing (801e2be4 with page 801d2ec0(slot, 0)), linked as the mode-0 frame list 801d1b20 links it:
/// the label strips (801d0e38), the cursor (801ce338), the page (801ce660), the stat block (801ceb5c), the equipment names
/// (801cebb4), the play time (801ce464), the L1/R1 markers (801d14b0), the play-time window (801d0c78), the dimmed arc
/// (801cec40), the option list (801cf308) and the backdrop (801d1258). The page's packets are projected from their vertices
/// (801ce198, RotTransPers4 with the identity of a settled frame), so the places are the builders' (x, y).
/// </summary>
public static class MenuStatusScreen
{
    private const int Entry = MenuMainScreen.ElementEntry;

    public static void Draw(MenuProgram program, MenuStatusView view, MenuOrderTable table)
    {
        LabelStrips(program, view.LabelWidths, table.AddElement);
        MenuMainScreen.Cursor(program, view.Cursor + 7, table.AddElement);
        Page(program, view, table.AddElement);
        MenuStatBlock.Draw(program, 0x98, 0x26, 0, view.Shown, view.Shown, table.AddElement);
        EquipmentNames(program, view, 0xd0, 0, 5, table.AddElement);
        MenuMainScreen.PlayTime(program, view.PlayTicks, table.AddElement);
        MenuMarkers.Draw(program, 0, view.ListedMembers, table.AddElement);
        MenuWindows.Link(program, table, [new MenuWindow(1, 0xcc, 0xc6, 0x50, 0x10)]);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        MenuArcs.Options(program, 0, view.MainCursor, view.Cursor, 3, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    /// <summary>
    /// The Status entry's opening frame by frame (801e2be4 from the top level's Confirm), <paramref name="frame"/> 0 the
    /// first: the strips (801e2ae0: 801d249c(1)) and the markers (801d3488) through the far screen matrix, the arc dimmed, the
    /// top level still shown (frame 0, 801e2c88); the page (801d2ec0: a frame at 801d2f04), the stat block (a frame at
    /// 801d2f20); then 801d1e80 and 801d29a8(0, 0): the equipment names with the panels' slide-out while the screen matrix
    /// zooms in; a frame without panels or the gold window (801d2cb4); the options' unfold 801e86c8(0) (the shared
    /// <see cref="MenuArcs.OptionsUnfold"/>, four frames an option); then the loop (<see cref="Draw"/>). Returns false while
    /// the opening lasts.
    /// </summary>
    /// <summary>
    /// The frame an option of Status opens on (Equip 801e0f78 / Abilities 801ddf24 from Status's loop, Confirm on its row):
    /// Status's page, stat block, names, strips and cursor unlinked and the option's screen not yet built: the cursor's draw
    /// mode, the play time, the markers at the option's place, the play-time window, the dimmed arc, Status's options while the option keeps them
    /// (<paramref name="options"/>: Abilities' 801ddf24 links them as Status left them, Equip's screen has none), the backdrop.
    /// The next frame is the option's loop (the screen matrix is the loop's settled one: no zoom, no slide).
    /// </summary>
    /// <param name="markers">The markers' place (801ea16c index) the option's set-up moved them to.</param>
    public static void OptionOpening(MenuProgram program, MenuStatusView view, bool options, int markers, MenuOrderTable table)
    {
        table.AddElement(MenuPacket.DrawMode(5, false, false, 0));
        MenuMainScreen.PlayTime(program, view.PlayTicks, table.AddElement);
        MenuMarkers.Draw(program, markers, view.ListedMembers, table.AddElement);
        MenuWindows.Link(program, table, [MenuMainScreen.Windows[1]]);
        MenuArcs.Dimmed(program, view.MainCursor, table.AddElement);
        if (options) MenuArcs.Options(program, 0, view.MainCursor, view.Cursor, 3, table.AddElement);
        MenuMainScreen.Backdrop(table);
    }

    public static bool Entering(MenuProgram program, MainMenuView main, MenuStatusView view, int frame, MenuOrderTable table, MenuScreenMatrix? start = null) => MenuEntry.PageOpening(program, main, Pieces(program, view), frame, table, start);

    /// <summary>The entry closing frame by frame (<see cref="MenuEntry.PageClosing"/>); true once <paramref name="top"/> has
    /// drawn the top level.</summary>
    public static bool Closing(MenuProgram program, MainMenuView main, MenuStatusView view, int frame, MenuOrderTable table, Action<MenuOrderTable> top) =>
        MenuEntry.PageClosing(program, main, Pieces(program, view), frame, table, top);

    private static MenuEntry.PagePieces Pieces(MenuProgram program, MenuStatusView view) => new(add => LabelStrips(program, view.LabelWidths, add), 0, add => Page(program, view, add),
            add => MenuStatBlock.Draw(program, 0x98, 0x26, 0, view.Shown, view.Shown, add), add => EquipmentNames(program, view, 0xd0, 0, 5, add),
            add => MenuMarkers.Draw(program, 0, view.ListedMembers, add), view.PlayTicks, view.MainCursor, 3, add => MenuArcs.Options(program, 0, view.MainCursor, view.Cursor, 3, add), t => Draw(program, view, t));

    /// <summary>
    /// 801d249c(1): menu text 12h, 11h, 10h, 13h, 14h, 15h (table 801ea534) rendered by 801e7e68 into the strip records
    /// work+ae0h + 80h*i (two texts per 1ch x dh upload at (140h + ((i/2)&amp;1)*20h, ((i+4)/4)*dh), the even one in the low
    /// pixel bits and the odd one in the high, 80034eac); the last three (Weapon, Accessories, Gear) placed at
    /// (801e9e4c[i], 801e9e58[i]) and linked by 801d0e38. Each is 801e7c50's raw-off POLY_FT4 (80h) on texture page 5,
    /// texels ((i/2&amp;1)*80h, ((i+4)/4)*dh), the text's width, CLUT of the text's parity.
    /// </summary>
    public static void LabelStrips(MenuProgram program, int[] widths, Action<MenuPacket> add)
    {
        for (int i = 0; i < 3; i++)
        {
            int record = 3 + i;
            add(Strip(record, 4, widths[i], program.Word(0x801e9e4c + (uint)i * 4), program.Word(0x801e9e58 + (uint)i * 4)));
        }
    }

    /// <summary>801e7c50(record, row, vbase, 0) placed by 801c851c at (x, y): texture page 5 (GetTPage(0,0,140h,0)), texels
    /// (((row/2)&amp;1)*80h, ((row+vbase)/4)*dh), the row's width by dh, CLUT 800595d4 for an even row, 80059414 for an odd one.</summary>
    public static MenuPacket Strip(int row, int vbase, int width, int x, int y)
    {
        int u = (row >> 1 & 1) << 7, v = (row + vbase) / 4 * 13;
        return MenuPacket.TexturedQuad([(x, y), (x + width, y), (x, y + 13), (x + width, y + 13)], [(u, v), (u + width, v), (u, v + 13), (u + width, v + 13)],
            MenuPacket.Clut((row & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x140, 0), 0x808080, semi: false, raw: false);
    }

    /// <summary>
    /// 801ce660's page in its link order: the portrait (801d5ed4: glyph 14bh + slot at (18h, eh)), the name (801e920c over
    /// the party name strip: texels (801ea578[slot]*4, 801ea5c4[slot]), 48h x dh, placed at (801e9d38, 801e9d3c)), the label
    /// list (801d6194: glyphs 801ea39c[i], at (801e9b60[i], 801e9c20[i]), 24 entries, ffffh none), HP and maximum (801d6338),
    /// EP and maximum (801d680c), the level (801d6cf4), the experience and the experience to the next level (801d7154,
    /// 801d74ec) and the weight (801d7884), through the one page drawing <see cref="MenuCharacterPage"/> (page 0; the boarding
    /// icons 801d7cfc are page 1's only).
    /// </summary>
    public static void Page(MenuProgram program, MenuStatusView view, Action<MenuPacket> add)
    {
        var m = view.Member;
        MenuCharacterPage.Draw(program, 0, view.Slot, view.Character, view.GearId, false,
            new((uint)m.Hp, (uint)m.MaxHp, (uint)m.Ep, (uint)m.MaxEp, m.Level, view.Exp, m.ExpToNext, (uint)view.Weight.Whole, view.Weight.Tenth), add);
    }

    /// <summary>
    /// 801d8ea4(slot, screen, 0, 0) linked by 801cebb4: rows 0 weapon (record +6ah, names 80033848), 1..3 accessories
    /// (+74h.., names 800337e8), 4 the Gear (on the Status screen only). Rows 0..3 are text strips (801e7c50 with vbase ch;
    /// the pair of rows 2k, 2k+1 is one 28h x dh upload at (140h + ((k&amp;1)*20h), 27h + (row/4)*dh)) at (x, 801e9d88[row +
    /// first]) as wide as the name. Row 4 samples the Gear's name in the party name strip (texture page 6, texels
    /// (801ea584[slot]*4, 801ea5d0[slot]), 60h wide, CLUT of the Gear's parity +bh).
    /// </summary>
    public static void EquipmentNames(MenuProgram program, MenuStatusView view, int x, int first, int rows, Action<MenuPacket> add)
    {
        for (int row = 0; row < rows; row++)
        {
            int y = program.Word(0x801e9d88 + (uint)(row + first) * 4);
            if (row == 4)
            {
                int u = program.Word(0x801ea584 + (uint)view.Slot * 4) << 2 & 0xfc, v = program.Byte(0x801ea5d0 + (uint)view.Slot * 4);
                add(MenuPacket.TexturedQuad([(x, y), (x + 0x60, y), (x, y + 13), (x + 0x60, y + 13)], [(u, v), (u + 0x60, v), (u, v + 13), (u + 0x60, v + 13)],
                    MenuPacket.Clut((view.GearId + 0xb & 1) * 16, 0x1d1), MenuPacket.Page(0, 0, 0x180, 0), 0x808080, semi: false, raw: false));
                continue;
            }
            add(Strip(row, 0xc, view.EquipmentWidths[row], x, y));
        }
    }

    /// <summary>The Status view of the first listed member (801e2c34) from the one roster record, after the screen's
    /// recalculation (<see cref="StatusScreenState"/>), with the text widths the font gives the names.</summary>
    public static MenuStatusView View(XenoDisc disc, StatusScreenState status, int mainCursor, int listed, uint playTicks)
    {
        var record = status.Character; var text = MenuText.For(disc);
        int[] widths = [text.Weapon(record.WeaponId), text.Accessory(record.Accessories[0]), text.Accessory(record.Accessories[1]), text.Accessory(record.Accessories[2])];
        int[] labels = [text.Menu(0x13), text.Menu(0x14), text.Menu(0x15)];
        return new(status.Member, record.Id, record.Gear.Id, MenuViews.Member(record), record.PhysicalExp, status.Shown, CharacterEquipmentCatalog.Weight(record, MenuProgram.IsMetric(disc)),
            widths, labels, mainCursor, status.Cursor, listed, playTicks);
    }
}

/// <summary>The menu's texts as 80034eac measures them (its return value: the advances of the drawn characters).</summary>
public sealed class MenuText
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<XenoDisc, MenuText> Cache = new();
    private readonly XenoFont _font; private readonly byte[] _menu, _weapons, _accessories, _gearWeapons, _gearAccessories, _items, _itemText, _ethers, _etherText; private readonly XenoDisc _disc;
    private readonly XenoNameCodes _codes; private readonly byte[] _itemRecords; private readonly byte[][] _techniques;
    private readonly byte[] _shopWeaponText, _shopAccessoryText, _shopItemText, _weaponRecords, _accessoryRecords;
    private readonly byte[][] _gearPartNames, _gearPartText, _equipText;
    private MenuText(XenoDisc disc)
    {
        _disc = disc; _font = XenoFont.Load(disc);
        _menu = XenoDisc.Unpack(ResourceContainer.Split(disc.DirectoryFile(XenoDisc.KernelDirectory, -1))[3]);
        var system = ResourceContainer.Split(XenoDisc.Unpack(disc.DirectoryFile(1, 5)));
        _weapons = system[23]; _accessories = system[17]; _gearAccessories = system[50]; _gearWeapons = system[51]; _items = system[22];
        // 801c72bc(0): kernel directory file 0's member 14 (+3ch) is the item descriptions (work[42ch]+1180h).
        var tables = ResourceContainer.Split(disc.DirectoryFile(XenoDisc.KernelDirectory, 0));
        _itemText = XenoDisc.Unpack(tables[14]);
        // 801c72bc(2): member 15 (+40h) the ether descriptions (work[430h]+1080h); names system text 20 (80033908).
        _etherText = XenoDisc.Unpack(tables[15]); _ethers = system[20];
        // 801c72bc(0): member 0 the item records (+4 the target word); 801c72bc(2): members 3 + character the technique blocks.
        _itemRecords = XenoDisc.Unpack(tables[0]);
        _techniques = new byte[11][]; for (int character = 0; character < 11; character++) _techniques[character] = XenoDisc.Unpack(tables[3 + character]);
        _codes = new XenoNameCodes(system[27], _font.Lead);
        // 801c690c..801c6974 (the merchant): members 39, 40 and 41 (+a0h, +a4h, +a8h) are the weapon, accessory and item
        // descriptions of its Buy list (work[450h]+4634h, +4638h, +4630h).
        // 801c68a0..801c68e4: members 1 and 2 (+8, +ch) the weapon and accessory records ([work+330h]+0, +4), 16 bytes each.
        _weaponRecords = XenoDisc.Unpack(tables[1]); _accessoryRecords = XenoDisc.Unpack(tables[2]);
        // 801c76fc..801c7788 (the Equip entry): members 52..55 (+d4h..+e0h) the character weapon, character accessory, Gear
        // weapon and Gear accessory descriptions (work[434h]+a00h..+a0ch), three lines per id (80033728(table, id*3 + line)).
        _equipText = [XenoDisc.Unpack(tables[52]), XenoDisc.Unpack(tables[53]), XenoDisc.Unpack(tables[54]), XenoDisc.Unpack(tables[55])];
        _shopWeaponText = XenoDisc.Unpack(tables[39]); _shopAccessoryText = XenoDisc.Unpack(tables[40]); _shopItemText = XenoDisc.Unpack(tables[41]);
        // The Gear merchant (801c6b80..801c6c9c): members 44, 45, 46 (+b4h, +b8h, +bch) the armour, frame and engine names
        // (work[450h]+4648h, +464ch, +4650h), members 47, 48, 49, 50, 51 (+c0h..+d0h) the armour, frame, engine, Gear weapon and
        // Gear accessory descriptions (+463ch, +4640h, +4644h, +4634h, +4638h); the accessory and weapon names are system texts
        // 50 and 51 (80033a2c, 80033a5c).
        _gearPartNames = [XenoDisc.Unpack(tables[44]), XenoDisc.Unpack(tables[45]), XenoDisc.Unpack(tables[46]), _gearAccessories, _gearWeapons];
        _gearPartText = [XenoDisc.Unpack(tables[47]), XenoDisc.Unpack(tables[48]), XenoDisc.Unpack(tables[49]), XenoDisc.Unpack(tables[51]), XenoDisc.Unpack(tables[50])];
    }
    /// <summary>A Gear part's name by kind (0 armour, 1 frame, 2 engine: 80033728 over work[450h]+4648h / +464ch / +4650h;
    /// 3 accessory 80033a2c, 4 weapon 80033a5c).</summary>
    public byte[]? GearPartName(int kind, int id) => BattleInterfaceSource.Entry(_gearPartNames[kind], id);
    /// <summary>801dff5c: line <paramref name="line"/> (0..2) of an Equip description, by table (0 character weapon, 1 character
    /// accessory, 2 Gear weapon, 3 Gear accessory: work[434h]+a00h + 4*table).</summary>
    public byte[]? EquipDescription(int table, int id, int line) => BattleInterfaceSource.Entry(_equipText[table], id * 3 + line);
    /// <summary>A Gear part's description by kind (801d3c78: 80033728 over work[450h]+463ch, +4640h, +4644h, +4638h, +4634h).</summary>
    public byte[]? GearPartDescription(int kind, int id) => BattleInterfaceSource.Entry(_gearPartText[kind], id);
    /// <summary>A character weapon's 16-byte record ([work+330h]+0): +0 the class mask, +6 the type, +ch the power.</summary>
    public ReadOnlySpan<byte> WeaponRecord(int id) => _weaponRecords.AsSpan(id * 16, 16);
    /// <summary>The records the kernel tables hold (16 bytes each): character weapons, accessories.</summary>
    public int WeaponRecords => _weaponRecords.Length / 16;
    public int AccessoryRecords => _accessoryRecords.Length / 16;
    /// <summary>A character accessory's 16-byte record ([work+330h]+4): +0 the class mask, +8 the defence, +eh the group.</summary>
    public ReadOnlySpan<byte> AccessoryRecord(int id) => _accessoryRecords.AsSpan(id * 16, 16);
    /// <summary>80033728 over the merchant's description tables: category 0 items, 1 weapons, 2 accessories.</summary>
    public byte[]? ShopDescription(int category, int id) => BattleInterfaceSource.Entry(category switch { 0 => _shopItemText, 1 => _shopWeaponText, 2 => _shopAccessoryText, _ => throw new ArgumentOutOfRangeException(nameof(category)) }, id);
    public static MenuText For(XenoDisc disc) => Cache.GetValue(disc, static d => new MenuText(d));
    public int Width(byte[]? encoded) => encoded is { Length: > 0 } bytes ? LabelRaster.Render(_font, bytes, _disc)?.Width ?? 0 : 0;
    /// <summary>80033818: an item's name (system text 22).</summary>
    public byte[]? ItemName(int id) => BattleInterfaceSource.Entry(_items, id);
    /// <summary>80033728(work[42ch]+1180h, item): an item's description.</summary>
    public byte[]? ItemDescription(int id) => BattleInterfaceSource.Entry(_itemText, id);
    /// <summary>Item record +4 (16 bytes each): the word 801dad70 reads for the target labels.</summary>
    public int ItemTarget(int id) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(_itemRecords.AsSpan(id * 16 + 4));
    /// <summary>Ether row +0 (technique block +370h + cell*28h): the word 801dd424 reads for the target labels.</summary>
    public int EtherTarget(int character, int cell) => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(_techniques[character].AsSpan(0x370 + cell * 0x28));
    /// <summary>80033908(character*16 + cell): an ether's name.</summary>
    public byte[]? EtherName(int character, int cell) => BattleInterfaceSource.Entry(_ethers, character * 16 + cell);
    /// <summary>80033728(work[430h]+1080h, index): an ether description line ((character*16 + cell)*2 and + 1).</summary>
    public byte[]? EtherDescription(int index) => BattleInterfaceSource.Entry(_etherText, index);
    /// <summary>
    /// 801da6b0..801da70c: a quantity as two font codes, the tens 10h + q/10 (c3h, a blank, for none) and the units 10h + q%10,
    /// turned into bytes by 80033b34.
    /// </summary>
    public byte[] Quantity(int quantity)
    {
        // 801dc9c0..801dca90 builds an ability's cost and the EP the same way (two digits, a leading zero blank).
        int tens = quantity / 10 % 256;
        Span<byte> codes = stackalloc byte[XenoNameCodes.SlotBytes]; codes.Clear();
        codes[0] = (byte)(tens == 0 ? 0xc3 : 0x10 + tens); codes[2] = (byte)(quantity - quantity / 10 * 10 + 0x10);
        return Bytes(codes);
    }
    /// <summary>
    /// 801cdfa0..801ce054 (the merchant's rows): a price as five font codes, the ten-thousands to the tens each 10h + digit
    /// once a digit was not zero (c3h, a blank, before), the units 10h + price % 10, turned into bytes by 80033b34.
    /// </summary>
    public byte[] Price(int price)
    {
        Span<byte> codes = stackalloc byte[XenoNameCodes.SlotBytes]; codes.Clear();
        bool started = false; int at = 0;
        foreach (int unit in (ReadOnlySpan<int>)[10000, 1000, 100, 10])
        {
            int digit = price / unit;
            if (digit != 0 || started) { codes[at] = (byte)(digit + 0x10); started = true; price -= digit * unit; }
            else codes[at] = 0xc3;
            at += 2;
        }
        codes[at] = (byte)(price % 10 + 0x10);
        return Bytes(codes);
    }
    private byte[] Bytes(ReadOnlySpan<byte> codes)
    {
        var bytes = new byte[XenoNameCodes.SlotBytes]; _codes.ToBytes(codes, bytes);
        int end = Array.IndexOf(bytes, (byte)0); return bytes[..(end < 0 ? bytes.Length : end)];
    }
    /// <summary>80033848: a character weapon's name (system text 23).</summary>
    public byte[]? WeaponName(int id) => BattleInterfaceSource.Entry(_weapons, id);
    /// <summary>800337e8: a character accessory's name (system text 17).</summary>
    public byte[]? AccessoryName(int id) => BattleInterfaceSource.Entry(_accessories, id);
    /// <summary>80033728: menu text <paramref name="id"/> (menu bundle part 3).</summary>
    public int Menu(int id) => Width(BattleInterfaceSource.Entry(_menu, id));
    /// <summary>80033848: a character weapon's name.</summary>
    public int Weapon(int id) => Width(BattleInterfaceSource.Entry(_weapons, id));
    /// <summary>800337e8: a character accessory's name.</summary>
    public int Accessory(int id) => Width(BattleInterfaceSource.Entry(_accessories, id));
    /// <summary>80033a5c: a Gear weapon's name (system text 51).</summary>
    public int GearWeapon(int id) => Width(BattleInterfaceSource.Entry(_gearWeapons, id));
    /// <summary>80033a2c: a Gear accessory's name (system text 50).</summary>
    public int GearAccessory(int id) => Width(BattleInterfaceSource.Entry(_gearAccessories, id));
}

/// <summary>
/// The stat block of 801d8de4(slot, screen, compare, page): its labels (801d7f50) and values with bars (801d8644), linked by
/// 801ceb5c (all label packets, then per row its bar and digits).
/// </summary>
public static class MenuStatBlock
{
    /// <summary>
    /// Labels: glyph 801ea45c[page*7 + row] at (x + 801e9d40[row], y + 801e9d5c[row]), odd rows raw-off at 40h (801d8064..).
    /// Rows (801d8644 over the values A and B, both T+b8h unless an Equip list is open, then A the snapshot's work[360h]+280h):
    /// the bar (801d827c colour 0: ffh, 80h, 80h on top fading to black, a POLY_G4 at (x + 801e9d78, y + 801e9d7c + 8*row),
    /// 6 high, A*100/max*64/100 wide (801d84b4; max of both value sets, 801d85dc)) and A's digits 5..8 of 801c80b8 by
    /// position at (x + 801e9d80 + 8*i, y + 801e9d84 + 8*row), odd rows raw-off at 40h (801d83ac). With the compare flag
    /// (work[35ch]+32f2h, <paramref name="compared"/>) each row also links, first, the change bar (+2228h: colour 2, ffh 0 0, for
    /// B &gt;= A, at the bar's end; colour 3, 0 0 ffh, for a fall, ending at the bar's end; |B-A|*100/max*64/100 wide) and,
    /// when B differs, the sign (glyph e3h or e5h at x + 801e9d80 + 20h) and |B-A|'s digits 6..8 left-aligned from + 28h
    /// (+1770h), shaded 80h, 40h, 40h for a rise, 40h, 40h, 80h for a fall (801d83ac modes 0 and 1).
    /// </summary>
    public static void Draw(MenuProgram program, int x, int y, int page, CharacterDisplayStats shown, CharacterDisplayStats compare, Action<MenuPacket> add, bool compared = false) =>
        Draw(program, x, y, page, [shown.Attack, shown.Hit, shown.Defence, shown.Evade, shown.Ether, shown.EtherDefence, shown.Agility],
            [compare.Attack, compare.Hit, compare.Defence, compare.Evade, compare.Ether, compare.EtherDefence, compare.Agility], add, compared);

    /// <summary>The block over the page's rows of values (page 0 the seven character values, page 1 the Gear's six: attack,
    /// defence, ether defence, response, agility, ether amplification): <paramref name="values"/> A, <paramref name="other"/> B.</summary>
    public static void Draw(MenuProgram program, int x, int y, int page, int[] values, int[] other, Action<MenuPacket> add, bool compared = false)
    {
        int rows = 7 - page;
        for (int row = 0; row < rows; row++)
        {
            int glyph = program.Word(0x801ea45c + (uint)(page * 7 + row) * 4);
            var packets = new System.Collections.Generic.List<MenuPacket>();
            program.Glyphs.Emit(packets.Add, glyph, x + program.Word(0x801e9d40 + (uint)row * 4), y + program.Word(0x801e9d5c + (uint)row * 4));
            foreach (var packet in packets) add(row % 2 == 1 ? Dim(packet) : packet);
        }
        int max = 0;
        foreach (var v in values) max = Math.Max(max, (ushort)v);
        foreach (var v in other) max = Math.Max(max, (ushort)v);
        Span<int> digits = stackalloc int[MainMenuPanel.NumberDigits];
        int digitX = x + program.Word(0x801e9d80), digitY = y + program.Word(0x801e9d84);
        for (int row = 0; row < rows; row++)
        {
            int width = Width(values[row], max);
            int bx = x + program.Word(0x801e9d78), by = y + program.Word(0x801e9d7c) + 8 * row;
            if (compared)
            {
                int change = other[row] - values[row], amount = Math.Abs(change), changeWidth = Width(amount, max);
                int at = change >= 0 ? bx + width : bx + width - changeWidth;
                add(MenuPacket.ShadedQuad([(at, by), (at + changeWidth, by), (at, by + 6), (at + changeWidth, by + 6)], [change >= 0 ? 0x0000ff : 0xff0000, change >= 0 ? 0x0000ff : 0xff0000, 0, 0], semi: false));
                if (change != 0)
                {
                    uint shade = change > 0 ? 0x404080u : 0x804040u;
                    var glyphs = new System.Collections.Generic.List<MenuPacket>();
                    program.Glyphs.Emit(glyphs.Add, change > 0 ? 0xe3 : 0xe5, digitX + 0x20, digitY + 8 * row);
                    MainMenuPanel.Number((uint)amount, digits);
                    int place = 0x28;
                    for (int i = 6; i < 9; i++)
                    {
                        if (digits[i] == MainMenuPanel.Blank) continue;
                        program.Glyphs.Emit(glyphs.Add, digits[i], digitX + place, digitY + 8 * row); place += 8;
                    }
                    foreach (var packet in glyphs) add(Shade(packet, shade));
                }
            }
            add(MenuPacket.ShadedQuad([(bx, by), (bx + width, by), (bx, by + 6), (bx + width, by + 6)], [0x8080ff, 0x8080ff, 0, 0], semi: false));
            MainMenuPanel.Number((uint)values[row], digits);
            for (int i = 0; i < 4; i++)
            {
                if (digits[5 + i] == MainMenuPanel.Blank) continue;
                var packets = new System.Collections.Generic.List<MenuPacket>();
                program.Glyphs.Emit(packets.Add, digits[5 + i], digitX + 8 * i, digitY + 8 * row);
                foreach (var packet in packets) add(row % 2 == 1 ? Dim(packet) : packet);
            }
        }
    }

    /// <summary>801d84b4: a value's bar width, value*100/max*64/100.</summary>
    private static int Width(int value, int max) => max <= 0 ? 0 : value * 100 / max * 64 / 100;

    /// <summary>SetShadeTex(off) with a colour (801d83ac).</summary>
    private static MenuPacket Shade(MenuPacket packet, uint colour)
    {
        var words = (uint[])packet.Words.Clone();
        words[0] = (words[0] & 0xfe000000) | colour;
        return new MenuPacket(words);
    }

    /// <summary>SetShadeTex(off) with colour 40h (801d8090.., 801d83ac mode 2).</summary>
    public static MenuPacket Dim(MenuPacket packet)
    {
        var words = (uint[])packet.Words.Clone();
        words[0] = (words[0] & 0xfe000000) | 0x404040;
        return new MenuPacket(words);
    }
}

/// <summary>The L1/R1 markers of 801d3488(index, gear): glyphs 164h and 165h at (801ea164[i], 801ea16c[index]), built
/// unless a single member is listed (work+32bh, +33bh for the Gear screens); linked by 801d14b0.</summary>
public static class MenuMarkers
{
    public static void Draw(MenuProgram program, int index, int listed, Action<MenuPacket> add)
    {
        if (listed == 1) return;
        for (int i = 0; i < 2; i++) program.Glyphs.Emit(add, 0x164 + i, program.Word(0x801ea164 + (uint)i * 4), program.Word(0x801ea16c + (uint)index * 4));
    }
}

/// <summary>The arc of the main entries and the option lists that open beside it.</summary>
public static class MenuArcs
{
    /// <summary>
    /// 801cec40 once an entry is open: the arc (801e8978(7, cursor, 801ea19c)) with every packet semi-transparent, raw-off
    /// at 20h (801ceca8) and additive (texture page blend 1).
    /// </summary>
    public static void Dimmed(MenuProgram program, int cursor, Action<MenuPacket> add) => MenuMainScreen.Arc(program, cursor, packet => add(Faded(packet, 0x20)));

    /// <summary>
    /// The arc link's undim (the Gear merchant's 801cac20 = 801cec40, when [work+350h]+1192h drops back to 0): the dimmed
    /// packets edited in place, semi-transparency and raw off cleared (SetSemiTrans 0, SetShadeTex 0) at colour 80h; the
    /// texture page keeps the blend bit the dim set. They stay so until the arc is built again (the cursor moves).
    /// </summary>
    public static MenuPacket Undimmed(MenuPacket packet)
    {
        var words = (uint[])Faded(packet, 0x80).Words.Clone();
        words[0] &= ~0x03000000u;
        return new MenuPacket(words);
    }

    public static MenuPacket Faded(MenuPacket packet, int level)
    {
        var words = (uint[])packet.Words.Clone();
        words[0] = (words[0] & 0xfc000000) | 0x02000000 | (uint)(level * 0x010101);
        words[4] |= 1u << 21;
        return new MenuPacket(words);
    }

    /// <summary>
    /// 801e8b4c(variant): the open entry's options, row variant + main cursor of 801ea1ec (four (orb, label) pairs, ffffh
    /// absent; work+33ah of them), each drawn at (a0h, 96h): the orb (+dh for the option cursor work+338h) and the label;
    /// linked by 801cf308 labels first, then orbs. The merchant's copy (801cc278 builds, 801cc720 moves the cursor, 801cab0c =
    /// 801cf308 links) reads its rows at <paramref name="table"/> 801d1f6c.
    /// </summary>
    /// <summary>
    /// The options' unfold (the Gear merchant's 801cd56c, the merchant's 801cc278): round k = 1, 2, ... builds the orbs of
    /// options 0..k-1 (two frames), then their labels (two frames), each at (a0h, 96h), linked as the settled options; the
    /// round meeting an absent option shows no frame, so <paramref name="count"/> options (at most four) unfold over
    /// <see cref="OptionFrames"/> frames after the frame that dimmed the arc (<paramref name="frame"/> 0, no option yet).
    /// </summary>
    public static void OptionsUnfold(MenuProgram program, uint row, int frame, Action<MenuPacket> add)
    {
        if (frame <= 0) return;
        int round = (frame - 1) / 4 + 1, labels = (frame - 1) % 4 >= 2 ? round : round - 1;
        for (int i = 0; i < labels; i++) program.Glyphs.Emit(add, program.Word(row + (uint)i * 8 + 4), 0xa0, 0x96);
        for (int i = 0; i < round; i++) program.Glyphs.Emit(add, program.Word(row + (uint)i * 8), 0xa0, 0x96);
    }

    /// <summary>The frames an options' unfold shows for <paramref name="count"/> options (four a round).</summary>
    public static int OptionFrames(int count) => 4 * Math.Min(count, 4);

    public static void Options(MenuProgram program, int variant, int mainCursor, int cursor, int count, Action<MenuPacket> add, uint table = 0x801ea1ec)
    {
        uint row = table + (uint)((variant + mainCursor) * 32);
        for (int i = 0; i < count; i++) program.Glyphs.Emit(add, program.Word(row + (uint)i * 8 + 4), 0xa0, 0x96);
        for (int i = 0; i < count; i++) program.Glyphs.Emit(add, program.Word(row + (uint)i * 8) + (i == cursor ? 0xd : 0), 0xa0, 0x96);
    }
}
