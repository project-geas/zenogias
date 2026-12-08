// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xeno.Disc;

namespace Xeno;

/// <summary>
/// New Game's campaign as the kernel starts it: kernel directory 16 file 1 is the initial game-state image that the
/// New Game path copies to 0x8006d634 (character records at +0x26c = 0x8006d8a0, 0xa4 bytes each; Gear records at
/// +0x978; party slots +0x1d34; available mask +0x1d30; frame mask +0x1d32; gold +0x1924; inventory banks; ammunition
/// counters +0x22b8; party-locked mask +0x2318). Its fields are read into the one campaign state by <see cref="Campaign"/>,
/// each character field through its one meaning (<see cref="CharacterState.LoadDiscFields"/>).
/// </summary>
public static class XenoNewGame
{
    public const int KernelDirectory = 16, StateFile = 1, StateSize = 0x231c;
    internal const int Characters = 11, CharacterRecords = 0x26c, GearRecords = 0x978, RecordSize = 0xa4, AbilityRecords = 0x16c0;
    /// <summary>Inventory banks: category, item ids, quantities, slots.</summary>
    internal static readonly (int Category, int Ids, int Quantities, int Count)[] InventoryBanks = [(0, 0x2026, 0x1f90, 150), (1, 0x1d9c, 0x1d38, 100), (2, 0x1ec8, 0x1e00, 200), (3, 0x2120, 0x20bc, 100), (4, 0x221a, 0x2184, 150)];
    internal const int AmmunitionCounters = 0x22b8, AmmunitionCount = 96;
    internal static readonly (string Name, int Offset, char Encoding)[] CharacterFields =
    [
        ("hp", 0x4c, 'H'),
        ("max_hp", 0x4e, 'H'),
        ("ep", 0x50, 'H'),
        ("max_ep", 0x52, 'H'),
        ("armour", 0x2d, 'B'),
        ("command_loadout", 0x56, 'B'),
        ("weapon_id", 0x6a, 'B'),
        ("accessory_0", 0x74, 'B'),
        ("accessory_1", 0x75, 'B'),
        ("accessory_2", 0x76, 'B'),
        ("power_trait0", 0x4, 'B'),
        ("power_trait1", 0xc, 'B'),
        ("power_trait2", 0x14, 'B'),
        ("power_trait3", 0x1c, 'B'),
        ("attack", 0x58, 'B'),
        ("defence", 0x59, 'B'),
        ("agility", 0x5a, 'B'),
        ("ether", 0x5b, 'B'),
        ("ether_defence", 0x5c, 'B'),
        ("hit", 0x5e, 'B'),
        ("evade", 0x5f, 'B'),
        ("special_accuracy", 0x60, 'B'),
        ("learning_rate", 0x55, 'B'),
        ("learning_modifier", 0xa1, 'B'),
        ("proficiency_0", 0x90, 'H'),
        ("proficiency_1", 0x92, 'H'),
        ("proficiency_2", 0x94, 'H'),
        ("proficiency_3", 0x96, 'H'),
        ("proficiency_4", 0x98, 'H'),
        ("proficiency_5", 0x9a, 'H'),
        ("proficiency_6", 0x9c, 'H'),
        ("physical_exp", 0x3c, 'I'),
        ("ether_exp", 0x40, 'I'),
        ("physical_exp_remaining", 0x44, 'i'),
        ("ether_exp_remaining", 0x48, 'i'),
        ("ether_level", 0x63, 'B'),
        ("level", 0x62, 'B'),
        ("kill_tracker", 0x3a, 'H'),
        ("commands_enabled", 0x7a, 'H'),
        ("weight_base", 0x77, 'B'),
        ("weight_extra", 0x78, 'B'),
        ("attack_bonus", 0x28, 'B'),
        ("drive_attack", 0x20, 'B'),
        ("drive_defence", 0x21, 'B'),
        ("drive_ether", 0x22, 'B'),
        ("drive_ether_defence", 0x23, 'B'),
        ("drive_agility", 0x24, 'B'),
        ("defence_bonus", 0x29, 'B'),
        ("agility_bonus", 0x2a, 'B'),
        ("ether_bonus", 0x2b, 'B'),
        ("ether_defence_bonus", 0x2c, 'B'),
        ("hit_bonus", 0x2e, 'B'),
        ("evade_bonus", 0x2f, 'B'),
        ("bonus30", 0x30, 'B'),
        ("bonus31", 0x31, 'B'),
        ("weapon_trait0", 0x0, 'H'),
        ("weapon_trait2", 0x2, 'B'),
        ("weapon_trait3", 0x3, 'B'),
        ("second_weapon_trait0", 0x18, 'H'),
        ("second_weapon_trait2", 0x1a, 'B'),
        ("second_weapon_trait3", 0x1b, 'B'),
        ("ammunition_0", 0x6f, 'B'),
        ("ammunition_1", 0x70, 'B'),
        ("ammunition_2", 0x71, 'B'),
        ("ammunition_3", 0x72, 'B'),
        ("ammunition_4", 0x73, 'B'),
        ("weight_tenths", 0x79, 'B'),
        ("extra_gun_0", 0x6b, 'B'),
        ("extra_gun_1", 0x6c, 'B'),
        ("extra_gun_2", 0x6d, 'B'),
        ("extra_gun_3", 0x6e, 'B'),
        ("status32", 0x32, 'H'),
        ("status34", 0x34, 'H'),
        ("status36", 0x36, 'H'),
        ("status38", 0x38, 'H'),
        ("status7c", 0x7c, 'H'),
        ("status7e", 0x7e, 'H'),
        ("status80", 0x80, 'H'),
        ("status82", 0x82, 'H'),
        ("status84", 0x84, 'H'),
        ("status86", 0x86, 'H'),
        ("status88", 0x88, 'H'),
        ("status8a", 0x8a, 'H'),
        ("status8c", 0x8c, 'H'),
        ("status8e", 0x8e, 'H')
    ];
    internal static readonly (string Name, int Offset, char Encoding)[] GearFields =
    [
        ("gear_hp", 0x60, 'I'),
        ("gear_max_hp", 0x64, 'I'),
        ("gear_fuel", 0x38, 'H'),
        ("gear_max_fuel", 0x3a, 'H'),
        ("gear_status7c", 0x7c, 'H'),
        ("gear_agility", 0x98, 'B'),
        ("gear_engine_output", 0x3c, 'B'),
        ("gear_power_scale", 0x3f, 'B'),
        ("gear_armour", 0x70, 'H'),
        ("gear_power_trait0", 0x12, 'B'),
        ("gear_power_trait1", 0x1a, 'B'),
        ("gear_power_trait2", 0x22, 'B'),
        ("gear_status80", 0x80, 'H'),
        ("gear_status82", 0x82, 'H'),
        ("gear_status84", 0x84, 'H'),
        ("gear_status86", 0x86, 'H'),
        ("gear_frame_id", 0x2, 'B'),
        ("gear_engine_id", 0x3, 'B'),
        ("gear_primary_weapon_id", 0x4, 'B'),
        ("gear_secondary_weapon_id", 0x5, 'B'),
        ("gear_tertiary_weapon_id", 0x7, 'B'),
        ("gear_armour_id", 0x8, 'B'),
        ("gear_second_gun_id", 0xf, 'B'),
        ("gear_attribute74", 0x74, 'B'),
        ("gear_weapon_id", 0xc, 'B'),
        ("gear_engine_scale", 0x3d, 'B'),
        ("gear_engine_response", 0x3e, 'B'),
        ("gear_armour_bonus", 0x40, 'H'),
        ("gear_ether_defence_bonus", 0x42, 'H'),
        ("gear_accessory_weight", 0x44, 'H'),
        ("gear_ability_flags", 0x48, 'H'),
        ("gear_weight_penalty", 0x4a, 'B'),
        ("gear_accuracy_bonus", 0x4c, 'B'),
        ("gear_power_bonus", 0x4d, 'B'),
        ("gear_attribute4e", 0x4e, 'B'),
        ("gear_special_options", 0x4f, 'B'),
        ("gear_element_fire", 0x50, 'B'),
        ("gear_element_water", 0x51, 'B'),
        ("gear_element_wind", 0x52, 'B'),
        ("gear_element_earth", 0x53, 'B'),
        ("gear_attribute54", 0x54, 'B'),
        ("gear_attribute55", 0x55, 'B'),
        ("gear_attribute56", 0x56, 'B'),
        ("gear_attribute57", 0x57, 'B'),
        ("gear_weapon_flags0", 0x5c, 'B'),
        ("gear_weapon_flags1", 0x5d, 'B'),
        ("gear_weapon_flags2", 0x5e, 'B'),
        ("gear_weapon_flags3", 0x5f, 'B'),
        ("gear_weight", 0x68, 'H'),
        ("gear_ailment_mask", 0x6e, 'H'),
        ("gear_ether_defence", 0x72, 'H'),
        ("gear_weight_capacity", 0x75, 'B'),
        ("gear_status7e", 0x7e, 'H'),
        ("gear_frame_attribute9c", 0x9c, 'B'),
        ("gear_frame_attribute9d", 0x9d, 'B'),
        ("gear_frame_attribute9e", 0x9e, 'B'),
        ("gear_frame_attribute9f", 0x9f, 'B'),
        ("gear_weapon_status_mask0", 0x10, 'H'),
        ("gear_weapon_accuracy0", 0x13, 'B'),
        ("gear_weapon_status_chance0", 0x14, 'B'),
        ("gear_weapon_status_mask1", 0x18, 'H'),
        ("gear_weapon_accuracy1", 0x1b, 'B'),
        ("gear_weapon_status_chance1", 0x1c, 'B'),
        ("gear_weapon_status_mask2", 0x20, 'H'),
        ("gear_weapon_accuracy2", 0x23, 'B'),
        ("gear_weapon_status_chance2", 0x24, 'B'),
        ("gear_accessory_0", 0x9, 'B'),
        ("gear_accessory_1", 0xa, 'B'),
        ("gear_accessory_2", 0xb, 'B'),
        ("gear_status_duration_0", 0x88, 'B'),
        ("gear_status_duration_1", 0x89, 'B'),
        ("gear_status_duration_2", 0x8a, 'B'),
        ("gear_status_duration_3", 0x8b, 'B'),
        ("gear_status_duration_4", 0x8c, 'B'),
        ("gear_status_duration_5", 0x8d, 'B'),
        ("gear_status_duration_6", 0x8e, 'B'),
        ("gear_status_duration_7", 0x8f, 'B'),
        ("gear_status_duration_8", 0x90, 'B'),
        ("gear_status_duration_9", 0x91, 'B'),
        ("gear_status_duration_10", 0x92, 'B'),
        ("gear_status_duration_11", 0x93, 'B'),
        ("gear_status_duration_12", 0x94, 'B'),
        ("gear_status_duration_13", 0x95, 'B'),
        ("gear_status_duration_14", 0x96, 'B'),
        ("gear_status_duration_15", 0x97, 'B')
    ];

    private static long Read(ReadOnlySpan<byte> data, int offset, char encoding) => encoding switch
    {
        'B' => data[offset], 'b' => (sbyte)data[offset],
        'H' => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]), 'h' => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]),
        'I' => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]), 'i' => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]),
        _ => throw new ArgumentOutOfRangeException(nameof(encoding)),
    };

    /// <summary>The initial game-state image of a disc.</summary>
    public static byte[] StateImage(XenoDisc disc)
    {
        var data = disc.DirectoryFile(KernelDirectory, StateFile);
        if (data.Length < StateSize) throw new InvalidDataException($"The initial game state (directory {KernelDirectory} file {StateFile}) is {data.Length} bytes, shorter than 0x{StateSize:x}.");
        GearKernelRecords.Register(data);
        return data;
    }

    /// <summary>The field the field mode starts in at power-on: the image's resume field (+0x231a), which the field mode's
    /// start reads from the save record (80078044..80078084); the kernel image names the title field.</summary>
    public static int InitialField(XenoDisc disc) => BinaryPrimitives.ReadUInt16LittleEndian(StateImage(disc).AsSpan(XenoSaveRecord.Resume)) & 0x3fff;
    /// <summary>The image's +0x2320 word, variable 2 of the field mode's first field (80078084).</summary>
    public static int InitialEntry(XenoDisc disc) => BinaryPrimitives.ReadUInt16LittleEndian(StateImage(disc).AsSpan(XenoSaveRecord.Resume + 6));

    /// <summary>The campaign fields of the image, named as the campaign loader reads them.</summary>
    public static JsonObject World(ReadOnlySpan<byte> data)
    {
        if (data.Length < StateSize) throw new InvalidDataException("Truncated initial game state.");
        var party = new JsonArray();
        for (int slot = 0; slot < 3; slot++)
        {
            int member = data[0x1d34 + slot]; if (member == 255) continue;
            if (member > 10 && member != XenoWorld.FieldGuest) throw new InvalidDataException($"Initial party slot {slot} names character {member}.");
            party.Add(member);
        }
        if (party.Count == 0) throw new InvalidDataException("The initial party is empty.");
        int available = BinaryPrimitives.ReadUInt16LittleEndian(data[0x1d30..]), locked = BinaryPrimitives.ReadUInt16LittleEndian(data[0x2318..]);
        // Bit 11 of the recruited word is the field guest (XenoWorld.FieldGuest): membership, no record; the loader reads it as such.
        var availableParty = new JsonArray(); for (int character = 0; character <= XenoWorld.FieldGuest; character++) if ((available & 1 << character) != 0) availableParty.Add(character);
        var gears = new JsonObject(); var stats = new JsonObject();
        for (int character = 0; character < Characters; character++)
        {
            int record = CharacterRecords + character * RecordSize, gear = (sbyte)data[record + 0xa0];
            if (gear is < -1 or >= 20) throw new InvalidDataException($"Character {character} is assigned Gear {gear}.");
            gears[character.ToString()] = gear;
            var fields = new JsonObject();
            foreach (var (name, offset, encoding) in CharacterFields) fields[name] = Read(data, record + offset, encoding);
            int abilities = AbilityRecords + character * 0x20;
            fields["ap_per_turn"] = data[abilities + 0x17];
            fields["gear_command_flags"] = BinaryPrimitives.ReadUInt16LittleEndian(data[(abilities + 0x1a)..]);
            for (int word = 0; word < 4; word++) fields[$"abilities_{word}"] = BinaryPrimitives.ReadUInt16LittleEndian(data[(abilities + word * 2)..]);
            fields["party_locked"] = (locked & 1 << character) != 0;
            if (gear >= 0) foreach (var (name, offset, encoding) in GearFields) fields[name] = Read(data, GearRecords + gear * RecordSize + offset, encoding);
            stats[character.ToString()] = fields;
        }
        var inventory = new JsonObject(); var slots = new JsonObject();
        foreach (var (category, ids, quantities, count) in InventoryBanks)
        {
            var bank = new JsonArray();
            for (int slot = 0; slot < count; slot++)
            {
                int item = data[ids + slot], quantity = data[quantities + slot];
                if (item is not (0 or 255) && quantity > 0) { inventory[(category * 256 + item).ToString()] = Math.Min(99, quantity); bank.Add(category * 256 + item); }
                else bank.Add(-1);
            }
            slots[category.ToString()] = bank;
        }
        var ammunition = new JsonArray(); for (int counter = 0; counter < AmmunitionCount; counter++) ammunition.Add(data[AmmunitionCounters + counter]);
        return new JsonObject
        {
            ["party"] = party, ["party_frame_mask"] = BinaryPrimitives.ReadUInt16LittleEndian(data[0x1d32..]), ["available_party"] = availableParty,
            ["assigned_gears"] = gears, ["inventory"] = inventory, ["inventory_slots"] = slots, ["gold"] = BinaryPrimitives.ReadUInt32LittleEndian(data[0x1924..]),
            ["ammunition_counters"] = ammunition, ["character_stats"] = stats,
        };
    }

    /// <summary>New Game's campaign from a disc: the image's fields loaded into a fresh XenoWorld by the campaign loader.
    /// Nobody is mounted, script variables start at zero and the random seed at 0.</summary>
    public static XenoWorld Create(XenoDisc disc)
    {
        var image = StateImage(disc); var world = Campaign(image);
        // The image is the campaign's save record: bytes no typed owner holds pass through a save unchanged.
        world.RecordCarried = image.AsSpan(0, XenoMemoryCard.RecordSize).ToArray();
        return world;
    }

    /// <summary>The campaign loader over a record image's fields (shared by New Game and a loaded card file): the roster
    /// records with their disc fields (one meaning each, <see cref="CharacterState.LoadDiscFields"/>), recruitment, Gear
    /// assignments, the ordered party with the field guest's slot, gold and the inventory banks. Nobody is mounted, script
    /// variables start at zero and the random seed at 0.</summary>
    internal static XenoWorld Campaign(ReadOnlySpan<byte> image)
    {
        using var document = JsonDocument.Parse(World(image).ToJsonString()); var fields = document.RootElement; var world = new XenoWorld();
        int counter = 0; foreach (var value in fields.GetProperty("ammunition_counters").EnumerateArray()) world.AmmunitionCounters[counter++] = value.GetInt32();
        world.PartyFrameMask = fields.GetProperty("party_frame_mask").GetUInt32();
        foreach (var stats in fields.GetProperty("character_stats").EnumerateObject())
        {
            var character = new CharacterState(int.Parse(stats.Name, System.Globalization.CultureInfo.InvariantCulture)); world.Roster.AddInactive(character);
            character.LoadDiscFields(stats.Value);
        }
        foreach (var member in fields.GetProperty("available_party").EnumerateArray())
            if (member.GetInt32() == XenoWorld.FieldGuest) world.GuestRecruited = true; else world.Roster.Get(member.GetInt32()).Available = true;
        foreach (var gear in fields.GetProperty("assigned_gears").EnumerateObject()) world.AssignGear(world.Roster.Get(int.Parse(gear.Name, System.Globalization.CultureInfo.InvariantCulture)), gear.Value.GetInt32());
        // The ordered party slots; identity 11 is the field guest's slot, not a roster record.
        Span<int> active = stackalloc int[3]; int count = 0, guest = -1;
        foreach (var member in fields.GetProperty("party").EnumerateArray())
            if (member.GetInt32() != XenoWorld.FieldGuest) active[count++] = member.GetInt32();
            else if (guest >= 0) throw new InvalidDataException("A party cannot contain the field guest twice."); else guest = count;
        world.Roster.SetActive(active[..count]); world.RestoreGuest(world.GuestRecruited, guest);
        world.Gold = fields.GetProperty("gold").GetUInt32();
        var slots = fields.GetProperty("inventory_slots"); var quantities = fields.GetProperty("inventory");
        int categories = 0; foreach (var _ in slots.EnumerateObject()) categories++;
        world.Inventory.Categories = new ItemStack[categories][];
        foreach (var items in slots.EnumerateObject())
        {
            int number = int.Parse(items.Name, System.Globalization.CultureInfo.InvariantCulture); var bank = new ItemStack[items.Value.GetArrayLength()]; world.Inventory.Categories[number] = bank;
            int index = 0;
            foreach (var item in items.Value.EnumerateArray())
            {
                int encoded = item.GetInt32();
                if (encoded != -1) bank[index] = new() { Item = encoded & 255, Quantity = quantities.GetProperty(encoded.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetInt32() };
                index++;
            }
        }
        // The record holds all twenty Gear records (+0x978 + id * 0xa4) whether or not a character's +0xa0 names one; a field
        // that later names one (fe a1, 80088360, writes only +0xa0) gives the character that record. Records no character
        // names are the table's spare records.
        for (int id = 0; id < world.Gears.Length; id++)
        {
            if (world.GearRecordLoaded(id)) continue;
            var holder = new CharacterState(-1); var gear = new GearState { Id = id }; holder.BindGear(gear);
            foreach (var (name, offset, encoding) in GearFields) XenoSaveRecord.LoadField(holder, name, Read(image, GearRecords + id * RecordSize + offset, encoding));
            gear.Id = id; world.RestoreGearRecord(gear);
        }
        return world;
    }
}
