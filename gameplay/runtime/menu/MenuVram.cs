// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The VRAM the menu program draws from, filled the way it fills it: the menu bundle's images and palette (801c65f4 -> 8002dd20,
/// the container of 33 image TIMs then the palette TIM), the text palette (801c6e0c -> 80033698(0, 1d1h): the executable's 32
/// colours at 80050190, CLUTs GetClut(0,1d1h) for even and GetClut(10h,1d1h) for odd characters), the listed members' portraits
/// (801c65f4: bundle part 4, one 8-bit TIM of b20h bytes per character, loaded at the page and CLUT of glyph 14bh + slot) and
/// their name strips (801e8da8). One <see cref="PsxVram"/>; the presenter decodes the packets' texels from it.
/// </summary>
public sealed class MenuVram
{
    public PsxVram Vram { get; } = new();
    private readonly MenuProgram _program;
    private readonly XenoFont _font;
    private readonly XenoDisc? _disc;

    public MenuVram(MenuProgram program, XenoFont font, XenoDisc? disc = null)
    {
        _program = program; _font = font; _disc = disc;
        var images = ResourceContainer.Split(XenoDisc.Unpack(program.Bundle[1]));
        if (images.Length != 33) throw new InvalidDataException($"The menu image bundle holds {images.Length} TIMs, not 33.");
        foreach (var tim in images) Vram.Upload(PsxTim.Read(tim));
        // 80033698(0, 1d1h): LoadImage of the 32 halfwords at 80050190.
        var palette = new ushort[32];
        for (int i = 0; i < 32; i++) palette[i] = (ushort)program.UHalf(0x80050190 + (uint)i * 2);
        Vram.Write(0, 0x1d1, 32, 1, palette);
    }

    /// <summary>801c65f4 (801c6904..801c69c4): the portrait TIM of <paramref name="character"/> (bundle part 4, b20h bytes each)
    /// with its pixels at glyph 14bh+slot's texels (in its 64-word page) and its CLUT at that glyph's CLUT.</summary>
    public void Portrait(int slot, int character)
    {
        var portraits = XenoDisc.Unpack(_program.Bundle[4]);
        var tim = PsxTim.Read(portraits, character * 0xb20);
        var piece = _program.Glyphs[0x14b + slot][0];
        int perWord = piece.Depth switch { 0 => 4, 1 => 2, _ => 1 };
        Vram.Upload(tim, ((piece.PageX & ~0x3f) + piece.U / perWord, (piece.PageY & ~0xff) + piece.V), (piece.ClutX, piece.ClutY));
    }

    /// <summary>
    /// 801e8da8(character, strip*2): the names of the pair (character &amp; ~1, character | 1) as one text pair (<see cref="TextPair"/>),
    /// 28h x dh words at (180h + 801ea578[strip], 801ea5c4[strip]); strips 0..2 hold the slots' members, 3..5 their Gears (<see cref="PartyStrips"/>).
    /// </summary>
    public void NameStrip(int strip, int character, Func<int, string> name) =>
        NamePair(character, 0x180 + _program.UHalf(0x801ea578 + (uint)strip * 4), _program.UHalf(0x801ea5c4 + (uint)strip * 4), name);

    /// <summary>The names of the pair (character &amp; ~1, character | 1) as one 28h x dh text pair at (x, y).</summary>
    public void NamePair(int character, int x, int y, Func<int, string> name)
    {
        byte[] Encoded(int id) => XenoText.Encode(name(id))[..^1];
        TextPair(Encoded(character & ~1), Encoded(character | 1), x, y, 0x28);
    }

    /// <summary>801cf38c(gear + bh): the Gear merchant's name strip, the Gear's name (name slot gear + bh) rendered by 80034eac
    /// into plane 0 and loaded at (180h, 48h), 28h x dh words.</summary>
    public void GearShopName(string name) =>
        TextPair(XenoText.Encode(name)[..^1], null, MenuGearShopScreen.NameX, MenuGearShopScreen.NameY, MenuGearShopScreen.NameWords);

    /// <summary>The party order program's start (801c99d4..801c99ec: 801c95a0(2k, 2k) for k 0..5): every character pair's
    /// names at (180h + 801cb344[k], 801cb390[k]).</summary>
    public void PartyOrderNames(Func<int, string> name)
    {
        for (int pair = 0; pair < 6; pair++)
            NamePair(pair * 2, 0x180 + _program.UHalf(MenuPartyScreen.NameU + (uint)pair * 4), _program.Byte(MenuPartyScreen.NameV + (uint)pair * 4), name);
    }

    /// <summary>801d2dd0..801d2e7c (the party init): per listed slot the member's name strip (801e8da8(character, slot*2)) and
    /// its Gear's name strip (801e8da8(gear + bh, slot*2 + 6), the name slots after the characters; a member without a Gear,
    /// record +a0h = ffh, gets a blank strip there).</summary>
    public void PartyStrips(int slot, int character, int gear, Func<int, string> name)
    {
        NameStrip(slot, character, name);
        if (gear >= 0) NameStrip(slot + 3, gear + 0xb, name);
        else TextPair(null, null, 0x180 + _program.UHalf(0x801ea578 + (uint)(slot + 3) * 4), _program.UHalf(0x801ea5c4 + (uint)(slot + 3) * 4), 0x28);
    }

    /// <summary>
    /// 801e7e68(records, texts, vbase, count): the menu texts <paramref name="texts"/> (menu bundle part 3 through 80033728), each
    /// pair (i, i+1) one text pair of 1ch x dh words at (140h + ((i/2)&amp;1)*20h, ((i+vbase)/4)*dh).
    /// </summary>
    public void MenuTexts(ReadOnlySpan<int> texts, int vbase)
    {
        for (int i = 0; i < texts.Length; i += 2)
            TextPair(MenuString(texts[i]), i + 1 < texts.Length ? MenuString(texts[i + 1]) : null, 0x140 + (i / 2 & 1) * 0x20, (i + vbase) / 4 * 0xd, 0x1c);
    }

    /// <summary>Status (801e2be4) for a member: its labels (801d249c(1) -> 801e7e68 over the texts at 801ea534, vbase 4) and
    /// the member's equipment rows (801d8ea4).</summary>
    public void StatusPage(int weapon, ReadOnlySpan<int> accessories)
    {
        Span<int> texts = stackalloc int[6]; for (int i = 0; i < 6; i++) texts[i] = _program.Byte(0x801ea534 + (uint)i);
        MenuTexts(texts, 4); EquipmentRows(weapon, accessories);
    }

    /// <summary>
    /// The Gear entry (801e23cc) for a member's Gear: its labels (801e2324 -> 801e8018(6, ..., 801ea568 + 6 when mounted) ->
    /// the pair uploads of 801e7e68, vbase 4) and the Gear's parts (801d8ea4 page 1: the weapon +ch and second gun +fh as one
    /// pair at (140h, 27h), accessories +9/+ah at (160h, 27h), +bh alone at (140h, 34h); names 80033a5c / 80033a2c, system
    /// texts 51 / 50).
    /// </summary>
    public void GearPage(bool mounted, int weapon, int secondGun, ReadOnlySpan<int> accessories)
    {
        Span<int> texts = stackalloc int[6]; for (int i = 0; i < 6; i++) texts[i] = _program.Byte(0x801ea568 + (uint)((mounted ? 6 : 0) + i));
        MenuTexts(texts, 4);
        var system = ResourceContainer.Split(XenoDisc.Unpack(_disc!.DirectoryFile(1, 5)));
        byte[]? Weapon(int id) => BattleInterfaceSource.Entry(system[51], id);
        byte[]? Accessory(int id) => BattleInterfaceSource.Entry(system[50], id);
        TextPair(Weapon(weapon), Weapon(secondGun), 0x140, 0x27, 0x28);
        TextPair(Accessory(accessories[0]), Accessory(accessories[1]), 0x160, 0x27, 0x28);
        TextPair(Accessory(accessories[2]), null, 0x140, 0x27 + 0xd, 0x28);
    }

    /// <summary>Equip (801e0f78 -> 801de2c8(0)): its labels (801e8018(6, ..., 801ea558, the character screen's set) -> the pair
    /// uploads of 801e7e68, vbase 4) and the rows 801d8ea4 names (<see cref="EquipScreenState.Named"/>: page 0 the weapon and
    /// accessories, page 1 the four ammunition rows, weapon names).</summary>
    public void EquipPage(ReadOnlySpan<int> named, int page)
    {
        Span<int> texts = stackalloc int[6]; for (int i = 0; i < 6; i++) texts[i] = _program.Byte(0x801ea558 + (uint)i);
        MenuTexts(texts, 4);
        if (page == 0) { EquipmentRows(named[0], named[1..]); return; }
        var system = ResourceContainer.Split(XenoDisc.Unpack(_disc!.DirectoryFile(1, 5)));
        for (int row = 0; row < 4; row += 2) TextPair(BattleInterfaceSource.Entry(system[23], named[row]), BattleInterfaceSource.Entry(system[23], named[row + 1]), 0x140 + (row / 2 & 1) * 0x20, 0x27 + row / 4 * 0xd, 0x28);
    }

    /// <summary>
    /// The Equip list (801de5cc): each candidate with an id, its name (80033848 / 800337e8) in the low bits and its quantity in
    /// the high bits of one 28h x dh upload at (180h + (i&amp;1)*18h, 80h + (i/2)*dh), in row order; then 801dff5c's three
    /// description lines (80033728 over work[434h]+a00h + 4*table), each alone in the low bits at (180h + ((line+8)&amp;1)*18h,
    /// 80h + ((line+8)/2)*dh).
    /// </summary>
    public void EquipList(MenuEquipView view, MenuText text)
    {
        if (view.Rows != null)
            for (int i = 0; i < view.Rows.Length; i++)
                if (view.Rows[i] is { } row)
                    TextPair(view.ListAccessory ? text.AccessoryName(row.Item) : text.WeaponName(row.Item), text.Quantity(row.Quantity), 0x180 + (i & 1) * 0x18, 0x80 + (i >> 1) * 0xd, 0x28);
        if (view.Described == 0) return;
        for (int line = 0; line < 3; line++)
            TextPair(text.EquipDescription(view.DescribedTable, view.Described, line), null, 0x180 + ((line + 8) & 1) * 0x18, 0x80 + ((line + 8) >> 1) * 0xd, 0x28);
    }

    /// <summary>801d8ea4: the equipment rows of a character page, each pair of rows one text pair of 28h x dh words at
    /// (140h + ((row/2)&amp;1)*20h, 27h + (row/4)*dh): row 0 the weapon (80033848, system text 23), rows 1..3 the accessories
    /// (800337e8, system text 17).</summary>
    public void EquipmentRows(int weapon, ReadOnlySpan<int> accessories)
    {
        var system = ResourceContainer.Split(XenoDisc.Unpack(_disc!.DirectoryFile(1, 5)));
        byte[]?[] rows = [BattleInterfaceSource.Entry(system[23], weapon), BattleInterfaceSource.Entry(system[17], accessories[0]), BattleInterfaceSource.Entry(system[17], accessories[1]), BattleInterfaceSource.Entry(system[17], accessories[2])];
        for (int row = 0; row < 4; row += 2) TextPair(rows[row], rows[row + 1], 0x140 + (row / 2 & 1) * 0x20, 0x27 + row / 4 * 0xd, 0x28);
    }

    /// <summary>
    /// The Items entry: its labels (801da4d4: 801e8018 over the eight texts at 801ea548, vbase 4), the rows 801da5bc renders for
    /// the occupied cells (the name in the low bits and the quantity in the high bits of one 28h x dh upload at
    /// (180h + (cell&amp;1)*18h, 80h + (cell/2)*dh), in cell order) and the description 801da9a8 renders for the cell under
    /// the cursor (3ch x dh at (140h, 4eh)).
    /// </summary>
    public void ItemsPage(MenuItemsView view, Func<int, byte[]?> name, Func<int, byte[]?> description, Func<int, byte[]> quantity)
    {
        MenuTexts(MenuItemsScreen.LabelTextIds(_program), 4);
        for (int cell = 0; cell < view.Rows.Length; cell++)
            if (view.Rows[cell] is { } row) TextPair(name(row.Item), quantity(row.Quantity), 0x180 + (cell & 1) * 0x18, 0x80 + (cell >> 1) * 0xd, 0x28);
        if (view.Description is { } shown && view.Rows[shown.Cell] is { } item) TextPair(description(item.Item), null, 0x140, 0x4e, 0x3c);
    }

    /// <summary>
    /// The merchant's Buy list (801cf780): its labels (801cbc88(1, 2, ..., 801d1fd4) -> 801c5cbc, vbase 2), the rows 801cdd14
    /// renders (the name in the low bits, the price in the high bits of one 28h x dh upload at (180h + (row&amp;1)*18h,
    /// 80h + (row/2)*dh), in row order), the description of 801ceb3c (3ch x dh at (140h, 4eh)) and the stored count of
    /// 801ce91c in the high bits of row 9's place (198h, b4h).
    /// </summary>
    public void ShopBuyPage(MenuShopBuyView view, MenuText text)
    {
        MenuTexts(MenuShopBuyScreen.LabelTextIds(_program), MenuShopBuyScreen.LabelRowBase);
        for (int row = 0; row < view.Rows.Length; row++)
            if (view.Rows[row] is { } item)
                TextPair(MenuShopBuyScreen.Name(text, item.Item), text.Price(item.Price), 0x180 + (row & 1) * 0x18, 0x80 + (row >> 1) * 0xd, 0x28);
        if (view.Item != 0) TextPair(MenuShopBuyScreen.Description(text, view.Item), null, 0x140, 0x4e, 0x3c);
        TextPair(null, text.Quantity(view.Stored), 0x198, 0xb4, 0x28);
    }

    /// <summary>
    /// The Gear merchant's list (801d498c): its labels (801cce90(2, ..., 801d6a2c), vbase 2), 801d2b74's rows (the name in the
    /// low bits, the price in the high bits of one 28h x dh upload at (180h + (row&amp;1)*18h, 80h + (row/2)*dh)), 801d3c78's
    /// description (3ch x dh at (140h, 4eh)), and at (198h, b4h) the Gear's present part (801d2950, Tune-up, low bits) or the
    /// stored count (801d3a80, Buy, high bits).
    /// </summary>
    public void GearShopListPage(MenuGearShopListView view, GearShopState shop, MenuText text)
    {
        MenuTexts(MenuGearShopListScreen.LabelTextIds(_program), MenuGearShopListScreen.LabelRowBase);
        for (int row = 0; row < view.Rows.Length; row++)
            if (view.Rows[row] is { } item)
                TextPair(text.GearPartName(item.Kind, item.Item), text.Price(item.Price), 0x180 + (row & 1) * 0x18, 0x80 + (row >> 1) * 0xd, 0x28);
        if (view.Item != 0) TextPair(text.GearPartDescription(view.Kind, view.Item), null, 0x140, 0x4e, 0x3c);
        if (view.Tune) TextPair(text.GearPartName(view.Kind, shop.Present((GearPartKind)view.Kind)), null, 0x198, 0xb4, 0x28);
        else TextPair(null, text.Quantity(view.Item == 0 ? 0 : shop.Stored((GearPartKind)view.Kind, view.Item)), 0x198, 0xb4, 0x28);
    }

    /// <summary>The Gear merchant's Sell list (801d2054): 801d18f8's rows (name low bits, count held high bits, at the Buy rows'
    /// places) and 801d1304's name and sale price of the part under the cursor (3ch x dh at (140h, 4eh)).</summary>
    public void GearShopSalePage(GearShopState shop, GearShopSale sale, MenuText text)
    {
        for (int row = 0; row < 8 && sale.Scroll + row < sale.Items.Length; row++)
            TextPair(text.GearPartName(sale.Kind, sale.Items[sale.Scroll + row]), text.Price(sale.Held[sale.Scroll + row]), 0x180 + (row & 1) * 0x18, 0x80 + (row >> 1) * 0xd, 0x28);
        if (sale.CursorItem is int item and not 0) TextPair(text.GearPartName(sale.Kind, item), text.Price((int)shop.SalePrice(sale.Kind, item)), 0x140, 0x4e, 0x3c);
    }

    /// <summary>
    /// The merchant's Sell list (801d0e68): 801d05bc's rows (the name in the low bits, the quantity in the high bits of one
    /// 28h x dh upload at (180h + (row&amp;1)*18h, 80h + (row/2)*dh)) and 801cff58's name and sale price of the item under the
    /// cursor (one 3ch x dh upload at (140h, 4eh)).
    /// </summary>
    public void ShopSellPage(MenuShopSellView view, MenuText text)
    {
        for (int row = 0; row < view.Rows.Length; row++)
            if (view.Rows[row] is { } item)
                TextPair(MenuShopBuyScreen.Name(text, item.Item), text.Price(item.Held), 0x180 + (row & 1) * 0x18, 0x80 + (row >> 1) * 0xd, 0x28);
        if (view.Item != 0) TextPair(MenuShopBuyScreen.Name(text, view.Item), text.Price(view.Price), 0x140, 0x4e, 0x3c);
    }

    /// <summary>
    /// The Abilities entry (mode 0): its labels (801dc28c: 801e8018 over 801ea548, vbase 4), 801dc3d8's rows in order (the name in
    /// the low bits, the value's two digits in the high bits of one 28h x dh upload at (180h + (row&amp;1)*18h, 80h + (row/2)*dh);
    /// rows 12 and 13 render only their value, over what the buffer kept) and 801dce60's two description lines (3ch x dh at
    /// (140h, 4eh)).
    /// </summary>
    public void AbilitiesPage(MenuAbilitiesView view, Func<int, int, byte[]?> name, Func<int, byte[]?> description, Func<int, byte[]> digits)
    {
        MenuTexts(MenuItemsScreen.LabelTextIds(_program), 4);
        byte[]? kept = null;
        for (int row = 0; row < MenuAbilitiesScreen.Rows; row++)
        {
            if (view.Rows[row] is not { } shown) continue;
            if (row < MenuAbilitiesScreen.Cells) kept = name(view.Character, row);
            TextPair(kept, digits(shown.Value), 0x180 + (row & 1) * 0x18, 0x80 + (row >> 1) * 0xd, 0x28);
        }
        if (view.Description != null)
        {
            int line = (view.Character * 16 + view.Cell) * 2;
            TextPair(description(line), description(line + 1), 0x140, 0x4e, 0x3c);
        }
    }

    /// <summary>
    /// 801e78c8(file) for each listed card file: its header's 16 colours (+60h) to (file*10h, 1c1h + card) and its three
    /// 4 x 16-word frames (+80h, +100h, +180h) to (140h + file*4 - card*40h, 80h + card*10h + frame*20h).
    /// </summary>
    public void CardIcons(MenuFileView view)
    {
        for (int card = 0; card < 2; card++)
            for (int i = 0; i < view.Files[card].Length; i++)
            {
                var header = view.Files[card][i]; int file = card * MenuFileScreen.BlocksPerCard + i;
                if (header.Length < 0x200) throw new InvalidDataException($"Card file {i} of card {card + 1} has {header.Length} bytes, not its 200h-byte header.");
                ushort[] Words(int at, int count) { var words = new ushort[count]; for (int w = 0; w < count; w++) words[w] = (ushort)(header[at + w * 2] | header[at + w * 2 + 1] << 8); return words; }
                Vram.Write(file * 0x10, 0x1c1 + card, 16, 1, Words(0x60, 16));
                for (int frame = 0; frame < 3; frame++) Vram.Write(0x140 + file * 4 - card * 0x40, 0x80 + card * 0x10 + frame * 0x20, 4, 16, Words(0x80 + frame * 0x80, 64));
            }
    }

    /// <summary>
    /// 801d2f4c(message): lines message + 0 and + 1 rendered by 80034eac into one cleared buffer (bits 0-1, 2-3), line 2 into
    /// a second (its upper bits stay clear: the fourth record's buffer is never rendered), uploaded at (140h, 4eh) and
    /// (140h, 5bh), 3ah x dh words each.
    /// </summary>
    public void MessageLines(int message)
    {
        TextPair(MenuString(message), MenuString(message + 1), 0x140, 0x4e, 0x3a);
        TextPair(MenuString(message + 2), null, 0x140, 0x5b, 0x3a);
    }

    /// <summary>The first and last texel columns of a glyph quad that show a colour (CLUT word not 0, the GPU's
    /// transparent), as the quad samples them through its page and CLUT.</summary>
    public (int First, int Last) Ink(GlyphPiece piece)
    {
        int perWord = piece.Depth switch { 0 => 4, 1 => 2, _ => 1 }, bits = 16 / perWord, first = -1, last = -1;
        int pageX = piece.PageX & ~0x3f, pageY = piece.PageY & ~0xff, clutX = piece.ClutX & ~0xf;
        for (int column = 0; column < piece.Width; column++)
            for (int row = 0; row < piece.Height; row++)
            {
                int u = piece.U + column, word = Vram[pageX + u / perWord, pageY + piece.V + row];
                int colour = perWord == 1 ? word : Vram[clutX + (word >> u % perWord * bits & (1 << bits) - 1), piece.ClutY];
                if (colour == 0) continue;
                if (first < 0) first = column; last = column; break;
            }
        if (first < 0) throw new InvalidDataException($"The glyph quad at texels ({piece.U},{piece.V}) shows no colour.");
        return (first, last);
    }

    private byte[]? MenuString(int id) => BattleInterfaceSource.Entry(XenoDisc.Unpack(_program.Bundle[3]), id);

    /// <summary>
    /// Two texts rendered by the executable's text renderer 80034eac into one 4-bit strip of <paramref name="words"/> x dh words:
    /// the first in bits 0-1, the second in bits 2-3 of each texel (ink bit 0, outline bit 1), uploaded at (x, y). The text
    /// CLUTs (GetClut(0,1d1h) / GetClut(10h,1d1h)) show one or the other.
    /// </summary>
    public void TextPair(byte[]? first, byte[]? second, int x, int y, int words)
    {
        const int Rows = 0xd;
        var texels = new ushort[words * Rows];
        for (int plane = 0; plane < 2; plane++)
        {
            if ((plane == 0 ? first : second) is not { Length: > 0 } text) continue;
            var cells = LabelRaster.Cells(_font, text, _disc, out int width);
            for (int row = 0; row < Rows; row++)
                for (int column = 0; column < Math.Min(width, words * 4); column++)
                    texels[row * words + column / 4] |= (ushort)((cells[row, column] & 3) << (plane * 2) << (column % 4 * 4));
        }
        Vram.Write(x, y, words, Rows, texels);
    }
}
