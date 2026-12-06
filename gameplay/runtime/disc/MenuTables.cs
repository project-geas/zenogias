// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Xeno.Disc;

/// <summary>
/// The menu, shop and name-entry tables read from the disc at load time, in the shape the typed owners
/// (<c>MainMenuCatalog</c>, <c>ShopCatalog</c>, <c>GearEquipmentCatalog</c>, <c>GearMerchantCatalog</c>, <c>NameEntryState</c>)
/// take. One decoder per table; text through the one text decoder (<see cref="XenoText"/>), names through
/// <see cref="XenoNames"/>. Sources (directory 16 = the kernel directory):
/// <list type="bullet">
/// <item>16/0: the menu table container (801c72bc): member 0 item records, 1/2 weapon/accessory records, 3+c technique
/// blocks, 14/15 item/ether descriptions, 16..19/42 Gear parts, 20/21 Gear ether/option texts, 22+g Gear blocks, 39..41 shop
/// descriptions, 43 deathblow requirements, 44..51 Gear part names/descriptions, 52/53 equipment descriptions.</item>
/// <item>16/-1: the menu bundle (part 3 menu text, 5 name-entry slot table, 6 merchant stock, 7 Gear merchant stock).</item>
/// <item>16/1: the kernel (name slots, Gear defaults at 0x978, ammunition counters at 0x22b8).</item>
/// <item>16/3: the main-menu program (base 801c5000), 16/8: the Gear shop program; 1/5: the system name banks;
/// 12/1 part 2: the combat item records; 18/0 part 0: the Result program's deathblow requirements.</item>
/// </list>
/// </summary>
public sealed class MenuTables
{
    public const long Base = 0x801c5000;
    public const int Items = 150, Weapons = 100, Accessories = 200, EtherCells = 12, Deathblows = 13, GearBlocks = 17, Merchants = 40, GearMerchants = 30;
    private readonly byte[] _overlay, _kernel, _bundle, _tableContainer;
    private readonly byte[][] _tables, _system, _bundleParts;
    private readonly XenoDisc _disc;
    private readonly int _wideLead, _dataDelta;

    public MenuTables(XenoDisc disc)
    {
        _disc = disc;
        _overlay = disc.DirectoryFile(XenoDisc.KernelDirectory, 3);
        _kernel = disc.DirectoryFile(XenoDisc.KernelDirectory, 1); GearKernelRecords.Register(_kernel);
        _bundle = disc.DirectoryFile(XenoDisc.KernelDirectory, -1);
        _bundleParts = ResourceContainer.Split(_bundle);
        _tableContainer = disc.DirectoryFile(XenoDisc.KernelDirectory, 0);
        _tables = ResourceContainer.Split(_tableContainer);
        _system = ResourceContainer.Split(XenoDisc.Unpack(disc.DirectoryFile(1, 5)));
        _wideLead = XenoFont.Load(disc).Lead;
        _dataDelta = disc.IsJapanese ? -0x1b8 : 0;
    }

    private byte[] Table(int member) => XenoDisc.Unpack(_tables[member]);
    private List<TextMessage> Messages(byte[] block) => XenoText.Messages(block, wideLead: _wideLead);
    private static string Line(List<TextMessage> text, int index) => index < text.Count ? text[index].Text.Trim() : "";
    private static ushort U16(byte[] data, int at) => XenoBinary.U16(data, at);
    private static uint U32(byte[] data, int at) => XenoBinary.U32(data, at);
    private int OverlayOffset(long address) => (int)(address - Base) + (address >= 0x801e9000 ? _dataDelta : 0);
    private uint Overlay32(long address) => U32(_overlay, OverlayOffset(address));
    private ushort Overlay16(long address) => U16(_overlay, OverlayOffset(address));
    private static InvalidDataException Unverified(string what) => new($"Unverified original {what}.");

    /// <summary>The kernel's 31 name slots (0..10 characters, 11..30 Gears).</summary>
    public string[] Names => XenoNames.Decode(_kernel);
    /// <summary>The menu program's text (kernel directory file -1, member 3), one plain string per row.</summary>
    public string[] MenuText() => Messages(XenoDisc.Unpack(_bundleParts[3])).Select(m => m.Text).ToArray();

    // 801c531c dispatches the confirmed cursor through the ten words at the program's start (seven entries, then the
    // save-point mode's three); 801c55a0 draws the entries from the (orb, label) glyph pairs at 801ea19c.
    private static readonly uint[] Dispatch = [0x801c5448, 0x801c53b8, 0x801c53d0, 0x801c53e0, 0x801c5400, 0x801c5410, 0x801c5430, 0x801c5380, 0x801c5390, 0x801c5440];
    private static readonly (string Id, string Label, int Orb, int Glyph)[] Entries =
        [("exit", "Exit", 265, 305), ("file", "File", 266, 304), ("gear", "Gear", 267, 303), ("abilities", "Abilities", 268, 302), ("items", "Items", 269, 301), ("equip", "Equip", 270, 300), ("status", "Status", 271, 299)];

    /// <summary>The main menu's catalogue (program 16/3 entered at 801c62a8) in <c>MainMenuCatalog</c>'s shape.</summary>
    public JsonElement MainMenu() => JsonSerializer.SerializeToElement(MainMenuNode());

    public JsonObject MainMenuNode()
    {
        uint dispatchShift = _disc.IsJapanese ? 0x1cu : 0u;
        for (int index = 0; index < Dispatch.Length; index++) if (U32(_overlay, index * 4) != Dispatch[index] - dispatchShift) throw Unverified("main-menu dispatch");
        for (int index = 0; index < Entries.Length; index++)
            if (Overlay32(0x801ea19c + index * 8) != Entries[index].Orb || Overlay32(0x801ea19c + index * 8 + 4) != Entries[index].Glyph) throw Unverified("main-menu entries");
        // 801e86c8 draws an entry's options from row (main cursor) of 801ea1ec: four (orb, label) pairs, 0xffff ends the row.
        uint[] Row(int row) => Enumerable.Range(0, 8).Select(i => Overlay32(0x801ea1ec + row * 32 + i * 4)).ToArray();
        if (!Row(6).SequenceEqual(new uint[] { 272, 308, 273, 307, 274, 306, 0xffff, 0xffff })) throw Unverified("Status options");
        if (!Row(2).SequenceEqual(new uint[] { 272, 318, 273, 317, 274, 316, 275, 319 }) || !Row(1).SequenceEqual(new uint[] { 272, 298, 273, 297, 274, 295, 0xffff, 0xffff })) throw Unverified("Gear or File options");
        var names = Names[..11];
        if (names.Any(string.IsNullOrEmpty)) throw new InvalidDataException("An original character has no name.");
        // 801c72bc(0): member 0 = the 150 sixteen-byte item records, member 14 their descriptions; names from system bank 22.
        var records = Table(0); var itemNames = Messages(_system[22]); var itemText = Messages(Table(14));
        if (records.Length < Items * 16 || itemNames.Count < Items || itemText.Count < Items) throw new InvalidDataException("Truncated original item tables.");
        var items = new JsonArray();
        for (int item = 0; item < Items; item++)
        {
            int at = item * 16;
            items.Add(new JsonObject
            {
                ["Name"] = itemNames[item].Text.Trim('\n'), ["Description"] = itemText[item].Text.Trim('\n').Replace('\n', ' '),
                ["Availability"] = records[at + 6], ["Party"] = (U16(records, at + 4) & 1) != 0, ["Factor"] = records[at + 8], ["Flags"] = U16(records, at + 10), ["Mask"] = U16(records, at + 12)
            });
        }
        // 801c7490..7518: members 1 and 2, the character weapon and accessory records the recalculation 801e36d4 reads;
        // 801c76fc..7740: members 52 and 53, their description lines (id*3..id*3+2, 801dff5c).
        var weapons = Table(1); var accessories = Table(2); var weaponNames = Messages(_system[23]); var accessoryNames = Messages(_system[17]);
        if (weapons.Length < Weapons * 16 || accessories.Length < Accessories * 16 || weaponNames.Count < Weapons || accessoryNames.Count < 150) throw new InvalidDataException("Truncated original equipment tables.");
        var weaponText = Messages(Table(52)); var accessoryText = Messages(Table(53));
        if (weaponText.Count != Weapons * 3 || accessoryText.Count != 450) throw Unverified("equipment descriptions");
        static string Described(List<TextMessage> text, int item) => item * 3 + 2 < text.Count ? string.Join(' ', Enumerable.Range(0, 3).Select(row => text[item * 3 + row].Text.Trim('\n')).Where(line => line.Length != 0)) : "";
        var weaponRows = new JsonArray();
        for (int item = 0; item < Weapons; item++)
        {
            int at = item * 16;
            weaponRows.Add(new JsonObject { ["Name"] = weaponNames[item].Text.Trim('\n'), ["Description"] = Described(weaponText, item), ["Mask"] = U16(weapons, at), ["Class"] = weapons[at + 6], ["Trait0"] = U16(weapons, at + 8), ["Trait2"] = weapons[at + 10], ["Trait3"] = weapons[at + 11], ["Power"] = weapons[at + 12] });
        }
        var accessoryRows = new JsonArray();
        for (int item = 0; item < Accessories; item++)
        {
            int at = item * 16;
            if (accessories[at + 9] > 10) throw Unverified("accessory effect type");
            accessoryRows.Add(new JsonObject
            {
                ["Name"] = item < accessoryNames.Count ? accessoryNames[item].Text.Trim('\n') : "", ["Description"] = Described(accessoryText, item), ["Mask"] = U16(accessories, at), ["Armour"] = accessories[at + 8],
                ["Effect"] = accessories[at + 9], ["Value"] = U16(accessories, at + 10), ["Amount"] = accessories[at + 12], ["Select"] = accessories[at + 13], ["Group"] = U16(accessories, at + 14),
            });
        }
        // Equip (801e05d0): the wearer test 801c865c masks with 1 << id (801e96a8); row-mode inputs 801c515c; loaded
        // ammunition counters start at 100 in the kernel.
        for (int character = 0; character < 16; character++) if (Overlay16(0x801e96a8 + character * 2) != 1 << character) throw Unverified("wearer masks");
        if (!_disc.IsJapanese)
        {
            uint[] equipInputs = [0x801e0c5c, 0x801e0c9c, 0x801e0c5c, 0x801e0cd4, 0x801e0c04, 0x801e0bfc, 0x801e0f24, 0x801e0f24, 0x801e0f24, 0x801e0d08, 0x801e0d2c];
            for (int index = 0; index < equipInputs.Length; index++) if (Overlay32(0x801c515c + index * 4) != equipInputs[index]) throw Unverified("Equip inputs");
        }
        if (_kernel.Length < 0x22b8 + 96 || _kernel.AsSpan(0x22b8, 96).IndexOfAnyExcept((byte)100) >= 0) throw Unverified("initial ammunition counters");
        // Abilities (801ddf24 mode 0) and the deathblow list (801e20c8): members 3+id technique blocks (22 attack rows of
        // 0x28, ether rows at +0x370), 15 ether descriptions ((id*16+cell)*2 and +1), 43 deathblow requirements; ether
        // names system bank 20 (id*16+cell), deathblow names system bank id.
        for (int index = 0; index < 16; index++) if (Overlay16(0x801e96c8 + index * 2) != 0x8000 >> index) throw Unverified("ability masks");
        if (!_disc.IsJapanese)
        {
            uint[] abilityInputs = [0x801de1a0, 0x801de1ec, 0x801de1c8, 0x801de204, 0x801de154, 0x801de198, 0x801de238, 0x801de238, 0x801de238, 0x801de218, 0x801de224];
            for (int index = 0; index < abilityInputs.Length; index++) if (Overlay32(0x801c512c + index * 4) != abilityInputs[index]) throw Unverified("Abilities inputs");
        }
        // 801dc3d8: a cell is enabled only when 801e97f0[id] has its bit: the ethers that work outside battle.
        var usable = Enumerable.Range(0, 11).Select(c => (int)Overlay16(0x801e97f0 + c * 2)).ToArray();
        if (!usable.SequenceEqual(new[] { 2, 0, 1, 0, 6, 0, 0, 1, 0, 1, 0 })) throw Unverified("field-usable ethers");
        var etherNames = Messages(_system[20]); var etherText = Messages(Table(15)); var requirements = Table(43);
        if (etherNames.Count < 11 * 16 || etherText.Count < 11 * 32 || requirements.Length < 11 * 0x110) throw new InvalidDataException("Truncated original ability tables.");
        if (!requirements.AsSpan().SequenceEqual(XenoDisc.Unpack(ResourceContainer.Split(_disc.DirectoryFile(18, 0))[0]))) throw new InvalidDataException("The menu and Result deathblow requirement tables differ.");
        var ethers = new JsonArray(); var deathblows = new JsonArray(); var etherRows = new (bool Party, string Name)[11][];
        for (int character = 0; character < 11; character++)
        {
            var block = Table(3 + character); var deathblowNames = Messages(_system[character]);
            if (block.Length < 0x370 + 16 * 0x28) throw new InvalidDataException("Truncated original technique block.");
            // Ether row +0 bit 0 targets the party, +0x13 is the EP cost; 801e35bc heals by byte +0x11 of attack row (cell).
            var cells = new JsonArray(); etherRows[character] = new (bool, string)[EtherCells];
            for (int cell = 0; cell < EtherCells; cell++)
            {
                string name = Line(etherNames, character * 16 + cell); bool party = (U16(block, 0x370 + cell * 0x28) & 1) != 0; etherRows[character][cell] = (party, name);
                cells.Add(new JsonObject
                {
                    ["Name"] = name, ["Description"] = string.Join(' ', Enumerable.Range(0, 2).Select(row => Line(etherText, (character * 16 + cell) * 2 + row)).Where(text => text.Length != 0)),
                    ["Cost"] = block[0x370 + cell * 0x28 + 0x13], ["Party"] = party, ["Power"] = block[cell * 0x28 + 0x11]
                });
            }
            ethers.Add(cells);
            // 801e1ac8: row i < 7 shows byte +0x17 of attack row 7+i as its AP; requirement k of row i is the u16 at
            // id*0x110 + i*14 + k*2 (801e1418).
            var requirementRows = new JsonArray();
            for (int row = 0; row < Deathblows; row++) requirementRows.Add(new JsonArray(Enumerable.Range(0, 7).Select(k => (JsonNode)JsonValue.Create(U16(requirements, character * 0x110 + row * 14 + k * 2))).ToArray()));
            deathblows.Add(new JsonObject
            {
                ["Names"] = new JsonArray(Enumerable.Range(0, Deathblows).Select(row => (JsonNode)JsonValue.Create(row < deathblowNames.Count ? Line(deathblowNames, row) : "")).ToArray()),
                ["Ap"] = new JsonArray(Enumerable.Range(0, 7).Select(row => (JsonNode)JsonValue.Create((int)block[(row + 7) * 0x28 + 0x17])).ToArray()),
                ["Requirements"] = requirementRows,
            });
        }
        // 801e1544: row i of 801e97ac, five glyph bytes (0xff skipped): 0xf9 Cross, 0xfa Triangle, 0xfb Square.
        var buttons = new JsonArray();
        for (int row = 0; row < Deathblows; row++)
        {
            var glyphs = _overlay.AsSpan(OverlayOffset(0x801e97ac) + row * 5, 5).ToArray().Where(g => g != 0xff).ToArray();
            if (glyphs.Any(g => g is not (0xf9 or 0xfa or 0xfb))) throw Unverified("deathblow button glyphs");
            if (row < 7 && glyphs.Sum(g => g switch { 0xf9 => 3, 0xfa => 1, _ => 2 }) != new[] { 4, 5, 5, 6, 6, 6, 6 }[row]) throw Unverified("deathblow button AP");
            buttons.Add(new JsonArray(glyphs.Select(g => (JsonNode)JsonValue.Create((int)g)).ToArray()));
        }
        var partyEthers = new List<(int, int)>();
        for (int character = 0; character < 11; character++) for (int cell = 0; cell < EtherCells; cell++)
            if ((usable[character] >> cell & 1) != 0) { if (etherRows[character][cell].Party) partyEthers.Add((character, cell)); if (etherRows[character][cell].Name.Length == 0) throw new InvalidDataException("A field-usable ether has no name."); }
        if (!partyEthers.SequenceEqual(new[] { (4, 2) })) throw Unverified("whole-party field ethers");
        var fieldItems = Enumerable.Range(0, Items).Where(i => (records[i * 16 + 6] & 0x80) != 0).ToArray();
        if (!fieldItems.SequenceEqual(new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 33, 34, 46, 49, 50, 51, 52, 53, 54, 55, 56, 57, 58, 59, 63, 64, 65, 72, 73, 74, 75 })) throw Unverified("field-usable items");
        if (!fieldItems.Where(i => (records[i * 16 + 6] & 0x20) != 0).SequenceEqual(new[] { 50 })) throw Unverified("location-gated items");
        if (fieldItems.Any(i => (U16(records, i * 16 + 10) & ~0xc007) != 0)) throw new InvalidDataException("A field-usable item carries an effect the field routine ignores.");

        var catalog = new JsonObject
        {
            ["Schema"] = 1, ["Names"] = Strings(names), ["StatusOptions"] = Strings("Equip", "Abilities", "Skills"), ["GearOptions"] = Strings("Equip", "Abilities", "Gear Option", "Get ON - OFF"), ["FileOptions"] = Strings("Delete", "Copy", "Save"),
            ["Items"] = items, ["Weapons"] = weaponRows, ["Accessories"] = accessoryRows, ["Ethers"] = ethers, ["EtherUsable"] = new JsonArray(usable.Select(u => (JsonNode)JsonValue.Create(u)).ToArray()),
            ["Deathblows"] = deathblows, ["DeathblowButtons"] = buttons,
        };
        Gear(catalog);
        catalog["Entries"] = new JsonArray(Entries.Select(e => (JsonNode)new JsonObject { ["Id"] = e.Id, ["Label"] = e.Label, ["Orb"] = e.Orb, ["Glyph"] = e.Glyph }).ToArray());
        catalog["Source"] = new JsonObject { ["directory"] = 16, ["file"] = 3, ["base"] = Base, ["entry"] = 0x801c62a8, ["dispatch"] = 0x801c531c, ["labels"] = 0x801ea19c, ["overlay_sha256"] = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(_overlay)) };
        return catalog;
    }

    private static JsonArray Strings(params string[] values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)).ToArray());

    // 801e3c2c / 801e433c: the pilot table 801e9808 (byte-equal to the Gear shop's 801d70f4); 801e3ecc mirrors Gear g < 7 into
    // the record its jump table 801c522c names (`ori a1, zero, linked` at the call).
    private static readonly byte[] Pilots = [0, 0, 1, 2, 3, 4, 5, 7, 8, 6, 1, 9, 3, 4, 5, 0, 9, 15, 15, 15];
    private static readonly (long Case, long Call, int Linked)[] Links =
        [(0x801e3f1c, 0x801e3f58, 1), (0x801e3f5c, 0x801e3f98, 15), (0x801e3f9c, 0x801e3fd8, 10), (0x801e3fdc, 0x801e4018, 11), (0x801e401c, 0x801e4058, 12), (0x801e4080, 0x801e40bc, 13), (0x801e4114, 0x801e414c, 14)];

    private void Gear(JsonObject catalog)
    {
        if (!_overlay.AsSpan(OverlayOffset(0x801e9808), 20).SequenceEqual(Pilots)) throw Unverified("Gear pilot table");
        int gearShopPilotOffset = _disc.IsJapanese ? 0x120f4 + 0x3c : 0x120f4;
        if (!_disc.DirectoryFile(XenoDisc.KernelDirectory, 8).AsSpan(gearShopPilotOffset, 20).SequenceEqual(Pilots)) throw new InvalidDataException("The menu and shop Gear pilot tables differ.");
        if (!_disc.IsJapanese)
        {
            for (int gear = 0; gear < Links.Length; gear++)
                if (Overlay32(0x801c522c + gear * 4) != Links[gear].Case || Overlay32(Links[gear].Call) != (0x34050000u | (uint)Links[gear].Linked)) throw Unverified("Gear mirror");
        }
        // 801e23cc: the Gear options and the texts 801ea568: Equip, Ability, Ability, Get on / Get off (menu text 0x78/0x79).
        var menuText = Messages(XenoDisc.Unpack(_bundleParts[3]));
        if (!_overlay.AsSpan(OverlayOffset(0x801ea568), 12).SequenceEqual(new byte[] { 0x12, 0x11, 0x77, 0x78, 0x13, 0x14, 0x12, 0x11, 0x77, 0x79, 0x13, 0x14 })) throw Unverified("Gear texts");
        var boarding = new[] { menuText[0x78].Text.Trim(), menuText[0x79].Text.Trim() };
        if (!_disc.IsJapanese ? (boarding[0] != "Get on" || boarding[1] != "Get off") : (boarding[0].Length == 0 || boarding[1].Length == 0)) throw Unverified("Get on / Get off texts");
        catalog["GearEquipment"] = GearEquipmentNode();
        var etherNames = Messages(_system[48]); var optionNames = Messages(_system[52]); var etherText = Messages(Table(20)); var optionText = Messages(Table(21));
        var gearEthers = new JsonArray(); var gearOptions = new JsonArray();
        for (int gear = 0; gear < GearBlocks; gear++)
        {
            var block = Table(22 + gear);
            if (block.Length < 0x5c8 + 4 * 0x28) throw new InvalidDataException("Truncated original Gear block.");
            // 801dc3d8 modes 1 and 2: Gear ether cost +0x13; option row flags +0 (bit 0: every slot) and fuel +0x24.
            gearEthers.Add(new JsonArray(Enumerable.Range(0, EtherCells).Select(cell => (JsonNode)new JsonObject
            {
                ["Name"] = Line(etherNames, gear * 16 + cell), ["Description"] = string.Join(' ', Enumerable.Range(0, 2).Select(row => Line(etherText, (gear * 16 + cell) * 2 + row)).Where(t => t.Length != 0)), ["Cost"] = block[0x348 + cell * 0x28 + 0x13],
            }).ToArray()));
            var options = new JsonArray(Enumerable.Range(0, 4).Select(option => (JsonNode)new JsonObject
            {
                ["Name"] = Line(optionNames, gear * 4 + option), ["Description"] = string.Join(' ', Enumerable.Range(0, 2).Select(row => Line(optionText, gear * 8 + option * 2 + row)).Where(t => t.Length != 0)),
                ["Fuel"] = U16(block, 0x5c8 + option * 0x28 + 0x24), ["Party"] = (U16(block, 0x5c8 + option * 0x28) & 1) != 0,
            }).ToArray());
            // 801e4998 computes the first option's fuel when the block is loaded; the disc leaves it 0.
            string fixName = Line(optionNames, gear * 4);
            if ((!_disc.IsJapanese ? fixName != "Fix Frame HP" : fixName.Length == 0) || U16(block, 0x5c8 + 0x24) != 0 || (U16(block, 0x5c8) & 1) != 0) throw Unverified("Fix Frame HP row");
            gearOptions.Add(options);
        }
        catalog["GearEthers"] = gearEthers; catalog["GearOptionRows"] = gearOptions; catalog["Boarding"] = Strings(boarding);
    }

    /// <summary>The Gear parts (the Gear shop program loads them at 801c6a54) and the kernel's Gear defaults, in
    /// <c>GearEquipmentCatalog</c>'s shape.</summary>
    public JsonElement GearEquipment() => JsonSerializer.SerializeToElement(GearEquipmentNode());

    public JsonObject GearEquipmentNode()
    {
        var catalog = new JsonObject { ["Schema"] = 1 };
        foreach (var (name, member, stride, nameMember, descriptionMember) in new[] { ("Frames", 16, 24, 45, 48), ("Engines", 18, 16, 46, 49), ("Armour", 17, 20, 44, 47), ("Accessories", 19, 28, 50, 51), ("Weapons", 42, 20, 51, 50) })
        {
            var names = Messages(name is "Accessories" or "Weapons" ? _system[nameMember] : Table(nameMember)); var descriptions = Messages(Table(descriptionMember));
            var raw = Table(member); var rows = new JsonArray();
            for (int at = 0; at + stride <= raw.Length; at += stride)
            {
                int index = at / stride;
                int B(int offset) => raw[at + offset]; int H(int offset) => U16(raw, at + offset); uint W(int offset) => U32(raw, at + offset);
                var row = new JsonObject { ["Flags"] = W(0), ["Name"] = index < names.Count ? names[index].Text.Trim() : "", ["Description"] = index < descriptions.Count ? descriptions[index].Text.Trim() : "" };
                switch (name)
                {
                    case "Frames": row["Price"] = H(10); row["MaxHp"] = W(4); row["Weight"] = H(8); row["Agility"] = B(20); row["Attribute9e"] = B(21); row["Attribute9d"] = B(22); row["Attribute9f"] = B(23); break;
                    case "Engines": row["Price"] = H(10); row["MaxFuel"] = H(6); row["Output"] = B(12); row["Scale"] = B(13); row["Response"] = B(14); break;
                    case "Armour": row["Price"] = H(4); row["Defence"] = H(8); row["EtherDefence"] = H(10); break;
                    case "Accessories":
                        row["Price"] = H(4); row["Weight"] = H(6); row["Defence"] = B(13); row["EtherDefence"] = B(14); row["Fire"] = B(16); row["Water"] = B(17); row["Wind"] = B(18); row["Earth"] = B(19); row["Power"] = B(20);
                        row["Effect"] = B(21); row["EffectValue"] = H(22); row["Accuracy"] = B(24); row["Duration"] = B(26); row["EtherAmp"] = B(27); row["Group"] = H(8); break;
                    default: row["Price"] = H(8); row["Compatibility"] = W(4); row["PowerTrait"] = B(14); row["Accuracy"] = B(16); row["StatusChance"] = B(17); row["StatusMask"] = H(18); row["Class"] = B(15); break;
                }
                rows.Add(row);
            }
            catalog[name] = rows;
        }
        catalog["PilotNames"] = Strings(Names[..11]);
        var defaults = new JsonArray();
        for (int at = 0x978; at < 0x978 + 20 * 0xa4; at += 0xa4)
            defaults.Add(new JsonObject
            {
                ["Frame"] = _kernel[at + 2], ["Engine"] = _kernel[at + 3], ["PrimaryWeapon"] = _kernel[at + 4], ["SecondaryWeapon"] = _kernel[at + 5], ["TertiaryWeapon"] = _kernel[at + 7], ["Armour"] = _kernel[at + 8],
                ["Accessories"] = new JsonArray(_kernel[at + 9], _kernel[at + 10], _kernel[at + 11]), ["Weapon"] = _kernel[at + 12], ["WeightCapacity"] = _kernel[at + 0x75], ["SecondGun"] = _kernel[at + 0xf], ["Attribute74"] = _kernel[at + 0x74],
            });
        catalog["Defaults"] = defaults;
        return catalog;
    }

    /// <summary>Merchant <paramref name="merchant"/>'s stock (menu bundle part 6: 40 records of 92 bytes, weapons at +0,
    /// accessories at +30, items at +60, 30 ids each) with record prices, and the sale table (half the record price; items
    /// with record byte 6 bit 0x10 cannot be sold), in <c>ShopCatalog</c>'s shape.</summary>
    public JsonElement Merchant(int merchant) => JsonSerializer.SerializeToElement(MerchantNode(merchant));

    public JsonObject MerchantNode(int merchant)
    {
        if ((uint)merchant >= Merchants) throw new ArgumentOutOfRangeException(nameof(merchant), merchant, "Invalid original merchant stock selector.");
        var stock = XenoDisc.Unpack(_bundleParts[6]);
        var items = XenoDisc.Unpack(ResourceContainer.Split(_disc.DirectoryFile(12, 1), maxCount: 1024)[2]);
        if (merchant * 92 + 90 > stock.Length) throw new InvalidDataException("Truncated original merchant stock record.");
        var weapons = Table(1); var accessories = Table(2);
        var rows = new JsonArray(); var seen = new HashSet<int>();
        foreach (var (category, offset, records, priceOffset, namesMember) in new[] { (1, 0, weapons, 4, 23), (2, 30, accessories, 2, 17), (0, 60, items, 2, 22) })
        {
            int names = XenoText.Count(_system[namesMember]);
            foreach (byte item in stock.AsSpan(merchant * 92 + offset, 30))
            {
                if (item == 0) continue;
                if (item * 16 + 16 > records.Length || item >= names) throw new InvalidDataException("Merchant stock exceeds its original item table.");
                if (!seen.Add(category * 256 + item)) throw new InvalidDataException("A merchant repeats a stock item.");
                rows.Add(new JsonObject { ["item"] = category * 256 + item, ["price"] = U16(records, item * 16 + priceOffset) });
            }
        }
        var sales = new JsonArray();
        for (int item = 1; item < Math.Min(256, items.Length / 16); item++) sales.Add(new JsonObject { ["item"] = item, ["price"] = U16(items, item * 16 + 2) >> 1, ["allowed"] = (items[item * 16 + 6] & 0x10) == 0 });
        foreach (var (bank, records, priceOffset) in new[] { (1, weapons, 4), (2, accessories, 2) })
            for (int item = 1; item < Math.Min(256, records.Length / 16); item++) sales.Add(new JsonObject { ["item"] = bank * 256 + item, ["price"] = U16(records, item * 16 + priceOffset) >> 1, ["allowed"] = true });
        return new JsonObject { ["schema"] = 1, ["merchant"] = merchant, ["stock"] = rows, ["sales"] = sales };
    }

    /// <summary>Gear merchant <paramref name="merchant"/> (menu bundle part 7: 30 records of 100 bytes, 20 ids per list), in
    /// <c>GearMerchantCatalog</c>'s shape. The Gear shop program (kernel directory file 8, 801c6e74) copies the record's lists in
    /// the order +0x14, +0, +0x28, +0x50, +0x3c into its lists 0..4 (work +0x4720.., counts 801d908c..801d909c: the non-zero ids;
    /// the list shows that many bytes, an id 0 among them an empty row); the list
    /// index is the part kind (<c>GearPartKind</c>: armour, frame, engine, accessory, weapon). Merchant 15's weapon list
    /// (+0x3c) repeats its accessory list (+0x50) and names weapon 101 of the 100-row table: no field opens merchant 15
    /// with a literal (Disc 1 fe 5a literals: 0..3, 5..11, 14, 16..19; fields 488 and 723 pass variable 0x16).</summary>
    public JsonElement GearMerchant(int merchant)
    {
        if ((uint)merchant >= GearMerchants) throw new ArgumentOutOfRangeException(nameof(merchant), merchant, "Invalid original Gear merchant selector.");
        var raw = XenoDisc.Unpack(_bundleParts[7]);
        if (merchant * 100 + 100 > raw.Length) throw new InvalidDataException("Truncated original Gear merchant stock.");
        var stock = new JsonArray();
        // Each list's 20 bytes are copied in place and counted by their non-zero ids (801c6ed8..801c6f30): the list shows its
        // first count bytes, so an id 0 inside them is an empty row (and an id past them is not shown).
        foreach (var (kind, offset) in new[] { (0, 20), (1, 0), (2, 40), (3, 80), (4, 60) })
        {
            var list = raw.AsSpan(merchant * 100 + offset, 20); int count = 0;
            foreach (byte item in list) if (item != 0) count++;
            foreach (byte item in list[..count]) stock.Add(new JsonObject { ["Kind"] = kind, ["Item"] = item });
        }
        return JsonSerializer.SerializeToElement(new JsonObject { ["Merchant"] = merchant, ["Stock"] = stock });
    }

    /// <summary>The name-entry program (16/6, 801c559c: nine glyphs for a character, ten for a Gear) for name slots
    /// <paramref name="indices"/>: on exit (801cbbc8) the entered name goes to the three slots menu bundle part 5 lists at
    /// +0x20+3n, in <c>NameEntryState</c>'s shape.</summary>
    public JsonElement NameEntry(IEnumerable<int> indices)
    {
        var table = XenoDisc.Unpack(_bundleParts[5]); var names = Names;
        if (table.Length < 0x20 + XenoNames.Slots * 3) throw new InvalidDataException("Truncated name-entry slot table.");
        var entries = new JsonArray();
        foreach (int index in indices.Distinct().Order())
        {
            if ((uint)index >= XenoNames.Slots) throw new ArgumentOutOfRangeException(nameof(indices), index, "Invalid original name slot.");
            var slots = new List<int>();
            foreach (byte slot in table.AsSpan(0x20 + index * 3, 3))
            {
                if (slot >= XenoNames.Slots) throw new InvalidDataException("The name-entry table selects a slot outside the kernel names.");
                if (!slots.Contains(slot)) slots.Add(slot);
            }
            if (names[index].Length == 0) throw new InvalidDataException("The source edits an unnamed slot.");
            entries.Add(new JsonObject { ["Index"] = index, ["Slots"] = new JsonArray(slots.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()), ["MaxLength"] = index < 11 ? 9 : 10, ["Default"] = names[index] });
        }
        return JsonSerializer.SerializeToElement(new JsonObject { ["Names"] = Strings(names), ["Entries"] = entries });
    }
}
