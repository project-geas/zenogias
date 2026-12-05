// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wol.Engine.Flow;
using Xeno.Disc;

namespace Xeno;

/// <summary>
/// The one campaign as the retail save record (names in font codes): the card file's content (<see cref="XenoMemoryCard"/>).
/// Field offsets are New Game's (<see cref="XenoNewGame"/>: character records +0x26c, Gear records +0x978, abilities
/// +0x16c0, gold +0x1924, party +0x1d30..+0x1d36, the slots' in-Gear bytes +0x22b1..+0x22b3, banks, ammunition +0x22b8, locks +0x2318); values are read and written
/// through the campaign's own field bindings (<see cref="CharacterState.BindDiscFields"/>), so each field has one meaning.
/// Also: names +20*n, variables 0..0x3ff at +0x1930, the world-map words +0x1820..+0x182a, +0x1836 and +0x182c..+0x1856, the record-overwrite and
/// deathblow bits of +0x22b6, the resume words +0x231a..+0x2322 and the enemy-AI words at +0x2324 (written by the card
/// save itself, 801cba4c). Not in the record (so not saved, as in retail): the random seed, the overlay's FE0C words, the
/// picture slots, in-battle state.
/// </summary>
public static class XenoSaveRecord
{
    public const int Size = XenoMemoryCard.RecordSize, Variables = 0x1930, VariableBytes = 0x400, Flags22b6 = 0x22b6, Resume = 0x231a, MountedBytes = 0x22b1;

    private sealed class Fields : FlowStateSchema<CharacterState, int>
    {
        public static readonly Fields Character = new();
        private Fields()
        {
            var names = new JsonObject();
            foreach (var (name, _, _) in XenoNewGame.CharacterFields) names[name] = 0;
            foreach (var (name, _, _) in XenoNewGame.GearFields) names[name] = 0;
            foreach (string name in new[] { "ap_per_turn", "gear_command_flags", "abilities_0", "abilities_1", "abilities_2", "abilities_3" }) names[name] = 0;
            using var document = JsonDocument.Parse(names.ToJsonString());
            CharacterState.BindDiscFields(this, "", document.RootElement, static member => member);
        }
        public Func<CharacterState, long> Read(string name) { using var path = JsonDocument.Parse("[\"" + name + "\"]"); return IntegerPath(path.RootElement); }
    }

    /// <summary>One record field into <paramref name="holder"/> through the same binding the save writes it from.</summary>
    internal static void LoadField(CharacterState holder, string name, long value)
    {
        using var number = JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Fields.Character.LoadValue(holder, name, number.RootElement);
    }

    private static void Put(Span<byte> record, int at, char encoding, long value)
    {
        switch (encoding)
        {
            case 'B': record[at] = unchecked((byte)value); break;
            case 'H': BinaryPrimitives.WriteUInt16LittleEndian(record[at..], unchecked((ushort)value)); break;
            case 'I': case 'i': BinaryPrimitives.WriteUInt32LittleEndian(record[at..], unchecked((uint)value)); break;
            default: throw new ArgumentOutOfRangeException(nameof(encoding));
        }
    }
    private static ushort U16(ReadOnlySpan<byte> record, int at) => BinaryPrimitives.ReadUInt16LittleEndian(record[at..]);
    private static void W16(Span<byte> record, int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(record[at..], unchecked((ushort)value));

    private static void WriteGear(Span<byte> record, CharacterState holder, int id)
    {
        int at = XenoNewGame.GearRecords + id * XenoNewGame.RecordSize;
        foreach (var (name, offset, encoding) in XenoNewGame.GearFields) Put(record, at + offset, encoding, Fields.Character.Read(name)(holder));
    }

    /// <summary>The campaign as its save record: <see cref="XenoWorld.RecordCarried"/> with every typed field written over it.</summary>
    public static byte[] Write(XenoWorld world)
    {
        if (world.Battle != null) throw new InvalidOperationException("A campaign save requires a retired encounter.");
        var record = (world.RecordCarried ?? throw new InvalidOperationException("The campaign has no save record to write over (New Game's image).")).AsSpan(0, Size).ToArray();
        // Names: an entered name in font codes; an installed one keeps the record's.
        for (int slot = 0; slot < XenoNames.Slots; slot++) if (world.Names.Entered(slot) is { } name) EncodeName(name, record.AsSpan(slot * XenoNames.SlotBytes, XenoNames.SlotBytes));
        int available = U16(record, 0x1d30) & ~0xfff, locked = U16(record, 0x2318) & ~0x7ff;
        for (int id = 0; id < XenoNewGame.Characters; id++)
        {
            var member = world.Roster.Get(id); int at = XenoNewGame.CharacterRecords + id * XenoNewGame.RecordSize, abilities = XenoNewGame.AbilityRecords + id * 0x20;
            foreach (var (name, offset, encoding) in XenoNewGame.CharacterFields) Put(record, at + offset, encoding, Fields.Character.Read(name)(member));
            record[at + 0xa0] = member.Gear.Id < 0 ? (byte)0xff : (byte)member.Gear.Id;
            for (int word = 0; word < 4; word++) W16(record, abilities + word * 2, (int)Fields.Character.Read($"abilities_{word}")(member));
            record[abilities + 0x17] = (byte)Fields.Character.Read("ap_per_turn")(member);
            W16(record, abilities + 0x1a, (int)Fields.Character.Read("gear_command_flags")(member));
            if (member.Available) available |= 1 << id;
            if (member.PartyLocked) locked |= 1 << id;
            if ((uint)member.Gear.Id < (uint)world.Gears.Length) WriteGear(record, member, member.Gear.Id);
        }
        // Gear records no character holds (the table's spare records), written from the same record fields.
        for (int id = 0; id < world.Gears.Length; id++)
            if (world.GearRecordLoaded(id) && !world.GearHeld(id)) { var holder = new CharacterState(-1); holder.BindGear(world.Gears[id]); WriteGear(record, holder, id); }
        if (world.GuestRecruited) available |= 1 << XenoWorld.FieldGuest;
        W16(record, 0x1d30, available); W16(record, 0x2318, locked); W16(record, 0x1d32, (int)world.PartyFrameMask);
        Span<byte> party = [0xff, 0xff, 0xff]; int guest = world.GuestSlot, index = 0;
        for (int slot = 0; slot < 3; slot++)
            if (slot == guest) party[slot] = XenoWorld.FieldGuest; else if (index < world.Roster.Active.Count) party[slot] = (byte)world.Roster.Active[index++].Id;
        party.CopyTo(record.AsSpan(0x1d34));
        // +0x22b1 + slot: the slot's in-Gear byte (fe 41 / fe 42, the Gear entry's boarding 801e27f0; the battle reads it, 801e40d4).
        for (int slot = 0; slot < 3; slot++) record[MountedBytes + slot] = party[slot] < XenoNewGame.Characters ? world.Roster.Get(party[slot]).Mounted ? (byte)1 : (byte)0 : party[slot] is 0xff or XenoWorld.FieldGuest ? (byte)world.WorldMap.VacantInGear[slot] : (byte)0;
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(0x1924), world.Gold);
        for (int address = 0; address < VariableBytes; address += 2) W16(record, Variables + address, world.Variables.Read(address, false));
        foreach (var (category, ids, quantities, count) in XenoNewGame.InventoryBanks)
        {
            var bank = world.Inventory.Categories[category];
            if (bank.Length != count) throw new InvalidOperationException($"Inventory bank {category} holds {bank.Length} slots, the record {count}.");
            for (int slot = 0; slot < count; slot++)
            {
                if (bank[slot].Item != 0 && bank[slot].Quantity > 0) { record[ids + slot] = (byte)bank[slot].Item; record[quantities + slot] = (byte)bank[slot].Quantity; }
                else if (record[ids + slot] is not (0 or 255) && record[quantities + slot] > 0) { record[ids + slot] = 0; record[quantities + slot] = 0; }
            }
        }
        for (int counter = 0; counter < XenoNewGame.AmmunitionCount; counter++) record[XenoNewGame.AmmunitionCounters + counter] = (byte)world.AmmunitionCounters[counter];
        W16(record, Flags22b6, (U16(record, Flags22b6) & ~0x7000) | world.RecordOverwrites & 0x3000 | (world.AdvancedDeathblows ? 0x4000 : 0));
        var map = world.WorldMap;
        // +0x1820..+0x182a: the saved place and Gear headings; +0x1836: the map menu's resume mark (800758c0 sets it, the
        // menu return 80075d20 clears it), so a save made from the map's menu resumes at the saved place (800733d8).
        for (int word = 0; word < map.Saved.Length; word++) W16(record, 0x1820 + word * 2, map.Saved[word]);
        W16(record, 0x1836, map.Resume);
        // +0x183c..+0x1840: the in-Gear bytes before the map's last L2+R2 (80071594).
        for (int word = 0; word < map.GearCopy.Length; word++) W16(record, 0x183c + word * 2, map.GearCopy[word]);
        ReadOnlySpan<ushort> travel = [map.YggdrasilX, map.YggdrasilY, map.YggdrasilZ, map.YggdrasilHeading, map.Flags];
        for (int word = 0; word < travel.Length; word++) W16(record, 0x182c + word * 2, travel[word]);
        ReadOnlySpan<ushort> markers = [map.Minimap, map.ThamesX, map.ThamesZ, map.ThamesRoute, map.ThamesPlaced, map.DriftLowX, map.DriftX, map.DriftLowZ, map.DriftZ, map.DriftPlaced, map.DriftScriptMark];
        for (int word = 0; word < markers.Length; word++) W16(record, 0x1842 + word * 2, markers[word]);
        var resume = world.Resume;
        if (resume.Field >= 0) W16(record, Resume, resume.Field);
        W16(record, Resume + 2, resume.Camera); W16(record, Resume + 4, resume.Position);
        if (resume.Entry >= 0) W16(record, Resume + 6, resume.Entry);
        W16(record, Resume + 8, resume.Music);
        return record;
    }

    /// <summary>
    /// A record (names in font codes) as the one campaign: the campaign loader over its fields, then the words it does not
    /// name. <paramref name="installed"/> are the disc's kernel names (a differing name is an entered one). With
    /// <paramref name="gears"/> the record is a card's restored over <paramref name="restoredOver"/> (the record the load
    /// wrote into, 801cb294), and every one of the 20 Gear records is recalculated as the card load does
    /// (<see cref="GearEquipmentCatalog.RecalculateCardLoad"/>, 801e4d10), its card bytes kept.
    /// </summary>
    public static XenoWorld Read(ReadOnlySpan<byte> record, string[] installed, GearEquipmentCatalog? gears = null, ReadOnlySpan<byte> restoredOver = default)
    {
        if (record.Length < Size) throw new ArgumentException("A save record is 0x2358 bytes.", nameof(record));
        var world = XenoNewGame.Campaign(record);
        world.RecordCarried = record[..Size].ToArray();
        for (int slot = 0; slot < XenoNames.Slots; slot++)
        {
            string name;
            try { name = XenoNames.Name(record.Slice(slot * XenoNames.SlotBytes, XenoNames.SlotBytes)); }
            catch (System.IO.InvalidDataException) { continue; }
            if (name.Length != 0 && name != installed[slot]) world.Names.Enter(slot, name);
        }
        for (int address = 0; address < VariableBytes; address += 2) world.Variables.Write(address, U16(record, Variables + address));
        int flags = U16(record, Flags22b6); world.RecordOverwrites = (ushort)(flags & 0x3000); world.AdvancedDeathblows = (flags & 0x4000) != 0;
        for (int slot = 0; slot < 3; slot++) if (record[0x1d34 + slot] is var id && id < XenoNewGame.Characters) world.Roster.Get(id).Mounted = record[MountedBytes + slot] != 0;
        for (int slot = 0; slot < 3; slot++) world.WorldMap.VacantInGear[slot] = record[0x1d34 + slot] is 0xff or XenoWorld.FieldGuest ? record[MountedBytes + slot] : (ushort)0;
        var map = world.WorldMap;
        for (int word = 0; word < map.Saved.Length; word++) map.Saved[word] = U16(record, 0x1820 + word * 2);
        map.Resume = U16(record, 0x1836);
        for (int word = 0; word < map.GearCopy.Length; word++) map.GearCopy[word] = U16(record, 0x183c + word * 2);
        (map.YggdrasilX, map.YggdrasilY, map.YggdrasilZ, map.YggdrasilHeading, map.Flags) = (U16(record, 0x182c), U16(record, 0x182e), U16(record, 0x1830), U16(record, 0x1832), U16(record, 0x1834));
        (map.Minimap, map.ThamesX, map.ThamesZ, map.ThamesRoute, map.ThamesPlaced) = (U16(record, 0x1842), U16(record, 0x1844), U16(record, 0x1846), U16(record, 0x1848), U16(record, 0x184a));
        (map.DriftLowX, map.DriftX, map.DriftLowZ, map.DriftZ, map.DriftPlaced, map.DriftScriptMark) = (U16(record, 0x184c), U16(record, 0x184e), U16(record, 0x1850), U16(record, 0x1852), U16(record, 0x1854), U16(record, 0x1856));
        var resume = world.Resume;
        resume.Field = U16(record, Resume); resume.Camera = U16(record, Resume + 2); resume.Position = U16(record, Resume + 4); resume.Entry = U16(record, Resume + 6); resume.Music = U16(record, Resume + 8);
        // The card load copies record +0x2324 back to the enemy-AI words (801cb2b8).
        for (int word = 0; word < XenoMemoryCard.EnemyWordCount; word++) world.EnemySharedWords[word] = U16(record, XenoMemoryCard.EnemyWords + word * 2);
        if (gears != null) CardLoadGears(world, gears, restoredOver);
        return world;
    }

    /// <summary>801e4d10's Gear loop (801e4dfc..801e4f00) over records 0..19 in order, after the character and ability records
    /// were stored (801e4d48..801e4df4) and before the rest of the record (names, +0x1648.., +0x1820.., +0x1920..,
    /// 801e4f08..801e5024). The pilot is 801e9808[id] of the freshly loaded menu program
    /// (<see cref="GearEquipmentCatalog.PilotMap"/>, unpatched). Entry 15 (Gears 17..19) addresses words at +0x18a4 / +0x18ba,
    /// past the ability records, which the later copy of +0x1820.. overwrites with the card's bytes: those routines change
    /// no lasting pilot word.</summary>
    private static void CardLoadGears(XenoWorld world, GearEquipmentCatalog gears, ReadOnlySpan<byte> restoredOver)
    {
        if (restoredOver.Length < Size) throw new ArgumentException("A card load names the record it restored over (801cb294).", nameof(restoredOver));
        for (int id = 0; id < XenoMemoryCard.Gears; id++)
        {
            int before = restoredOver[XenoMemoryCard.GearRecords + id * XenoMemoryCard.GearRecordSize + 0x75], pilot = GearEquipmentCatalog.PilotMap[id];
            gears.RecalculateCardLoad(world, id, pilot < XenoNewGame.Characters ? world.Roster.Get(pilot) : new CharacterState(-1), before);
        }
    }

    /// <summary>A name in font codes (the inverse of <see cref="XenoNames.Name"/>): two bytes per glyph, zero after.</summary>
    public static void EncodeName(string name, Span<byte> slot)
    {
        if (name.Length * 2 > slot.Length) throw new ArgumentException($"The name '{name}' does not fit a 20-byte slot.");
        slot.Clear();
        for (int index = 0; index < name.Length; index++)
        {
            char c = name[index];
            slot[index * 2] = c switch
            {
                >= '0' and <= '9' => (byte)(0x10 + c - '0'), '-' => 0x1a, >= 'A' and <= 'Z' => (byte)(0x20 + c - 'A'),
                '[' => 0x3a, ']' => 0x3b, '=' => 0x3c, >= 'a' and <= 'z' => (byte)(0x3d + c - 'a'), ' ' => 0xc3,
                >= '\ue000' and <= '\ue0ff' => (byte)(c - 0xe000),
                _ => throw new ArgumentException($"The name glyph '{c}' has no font code."),
            };
        }
    }
}
