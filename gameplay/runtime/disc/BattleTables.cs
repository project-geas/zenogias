// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;

namespace Xeno.Disc;

/// <summary>
/// The battle bank (directory 12 file 1): a container whose parts the loader copies for every battle. Part 2 is the
/// 48-entry consumable table (16 bytes each), part 3 the common enemy attack records, part 4 + character the on-foot
/// attack records of each of the eleven characters (0x5f0 bytes) and part 16 + Gear the Gear attack records (0x690
/// bytes); 801e54e0..801e55f8 copies a fighter's two banks with no test of which character it is. Every part is LZSS.
/// </summary>
public sealed class BattleBank
{
    public const int Directory = 12, File = 1, ItemCount = 48, ItemSize = 16;
    private readonly byte[][] _parts;
    private readonly byte[]?[] _unpacked;
    public BattleBank(XenoDisc disc)
    {
        _parts = ResourceContainer.Split(disc.DirectoryFile(Directory, File));
        _unpacked = new byte[]?[_parts.Length];
    }
    private byte[] Part(int index)
    {
        if ((uint)index >= _parts.Length || _parts[index].Length == 0) throw new InvalidDataException($"Battle bank part {index} is absent ({_parts.Length} parts).");
        return _unpacked[index] ??= XenoDisc.Unpack(_parts[index]);
    }
    public byte[] Items => Part(2);
    public byte[] CommonAttacks => Part(3);
    public byte[] CharacterAttacks(int character) => (uint)character < 11 ? Part(4 + character) : throw new ArgumentOutOfRangeException(nameof(character));
    public byte[] GearAttacks(int gear) => gear >= 0 ? Part(16 + gear) : throw new ArgumentOutOfRangeException(nameof(gear));
}

/// <summary>
/// Tables of the battle overlay (directory 1 file 14, LZSS, loaded at 8006faf0). Each is read at its retail address.
/// </summary>
public sealed class BattleOverlayTables
{
    public const int Directory = 1, File = 14;
    /// <summary>The party characters (800d2d24 holds 0..10).</summary>
    public const int PartyCharacters = 11;
    public const uint Base = 0x8006faf0, JapanBase = 0x8006f180;
    public byte[] Image { get; }
    public bool IsJapanese { get; }
    public uint RuntimeBase => IsJapanese ? JapanBase : Base;
    public BattleOverlayTables(XenoDisc disc) { Image = XenoDisc.Unpack(disc.DirectoryFile(Directory, File)); IsJapanese = disc.IsJapanese; }
    private int At(uint address)
    {
        long offset;
        if (!IsJapanese) offset = address - Base;
        else if (address >= 0x800c34b4u) offset = address - Base + 0xa8;
        else if (address >= 0x800c3468u && address < 0x800c3488u) offset = (0x800c3234u - Base) + 0xf0 + (address - 0x800c3468u);
        else if (address >= 0x800c2000u) offset = address - Base + 0xf0;
        else if (address >= 0x80070280u && address < 0x80070320u) offset = address - Base - 0x40;
        else offset = address - Base;
        return offset >= 0 && offset < Image.Length ? (int)offset : throw new InvalidDataException($"Address {address:x8} is outside the battle overlay.");
    }
    private int AtPointer(uint pointer) => pointer >= RuntimeBase && pointer - RuntimeBase < Image.Length ? (int)(pointer - RuntimeBase) : throw new InvalidDataException($"Pointer {pointer:x8} is outside the battle overlay.");
    public uint Word(uint address) => BinaryPrimitives.ReadUInt32LittleEndian(Image.AsSpan(At(address)));
    public short Half(uint address) => BinaryPrimitives.ReadInt16LittleEndian(Image.AsSpan(At(address)));
    public ReadOnlySpan<byte> Bytes(uint address, int count) => Image.AsSpan(At(address), count);
    public uint PointerWord(uint pointer) => BinaryPrimitives.ReadUInt32LittleEndian(Image.AsSpan(AtPointer(pointer)));
    public short PointerHalf(uint pointer) => BinaryPrimitives.ReadInt16LittleEndian(Image.AsSpan(AtPointer(pointer)));
    public ReadOnlySpan<byte> PointerBytes(uint pointer, int count) => Image.AsSpan(AtPointer(pointer), count);

    /// <summary>8009564c: foot/general damage cap (<c>ori $s0, $zero, 9999</c> = 3410270f in retail; 0 when uncapped).</summary>
    public int FootDamageCap => IsJapanese ? 9999 : ReadDamageCap(0x8009564c);
    /// <summary>8009d310: Gear damage cap (<c>ori $s0, $zero, 9999</c> = 3410270f in retail; 0 when uncapped).</summary>
    public int GearDamageCap => IsJapanese ? 9999 : ReadDamageCap(0x8009d310);
    /// <summary>800c13c0: battle screen flash timer load (92040003 in retail; low half zeroed when battle flashes are disabled).</summary>
    public bool BattleFlashesDisabled => !IsJapanese && (Word(0x800c13c0) & 0xffff) == 0;

    private int ReadDamageCap(uint address)
    {
        uint word = Word(address);
        if (word == 0) return int.MaxValue;
        return (word >> 16) == 0x3410 ? (int)(word & 0xffff) : 9999;
    }

    /// <summary>The spline weights 800c0d18 reads (pointer 800c3a68 -> 800c37e8): five kinds of eight steps of four s32
    /// weights (4096 = 1; each row sums to 16384).</summary>
    public int[] SplineWeights()
    {
        uint table = Word(0x800c3a68); var weights = new int[5 * 8 * 4];
        for (int i = 0; i < weights.Length; i++) weights[i] = (int)PointerWord(table + (uint)i * 4);
        return weights;
    }

    /// <summary>The 8-by-3 basic-attack chain at 800c34b4: entry step*3+input is the next chain row, one-based record.</summary>
    public byte[] BasicChain() => Bytes(0x800c34b4, 24).ToArray();

    /// <summary>The first twelve cells 801e5014 writes into a party slot's 28-cell glyph mapping ([800c3eac] + 40h * slot),
    /// padded with ffh: cells 0..7 the eight-byte template of the slot's loadout (pointer table 800c20f0[entity +56h]),
    /// cells 8..11 the first four bytes of template 16 (800c2130), or of template 18 (800c2138) when the slot's character
    /// (800d2d24) is 7 (801e510c), cells 12..15 of template 17 (800c2134).</summary>
    public int[] Mapping(int loadout, int character)
    {
        if ((uint)loadout >= 16) throw new ArgumentOutOfRangeException(nameof(loadout), $"Command loadout {loadout} has no template (800c20f0 holds sixteen loadouts).");
        byte[] Template(int index) => PointerBytes(Word(0x800c20f0 + (uint)index * 4), 8).ToArray();
        var row = new int[28]; Array.Fill(row, 255);
        var own = Template(loadout); var tail = Template(character == 7 ? 18 : 16); var last = Template(17);
        for (int entry = 0; entry < 8; entry++) row[entry] = own[entry];
        for (int entry = 0; entry < 4; entry++) { row[8 + entry] = tail[entry]; row[12 + entry] = last[entry]; }
        return row;
    }

    /// <summary>The sixteen loadouts' mappings (<see cref="Mapping"/>) for the party character <paramref name="character"/>.</summary>
    public int[][] Loadouts(int character)
    {
        var loadouts = new int[16][];
        for (int index = 0; index < 16; index++) loadouts[index] = Mapping(index, character);
        return loadouts;
    }

    /// <summary>
    /// On-foot Deathblow input patterns (80085eb4 compares the turn's input codes with the thirteen seven-byte patterns of
    /// 800c3160) and the deathblow row each selects: byte i of the loadout table 800c31ac[+56h] (jump tables 80070280 and
    /// 800702b8 dispatch ladders 80085f6c / 80086464 in order). Every loadout names the same row table.
    /// </summary>
    public (int[][] Patterns, int[] Rows) DeathblowPatterns()
    {
        (uint Table, uint Ladder)[] jumps = IsJapanese
            ? [(0x80070280u, 0x80085284u), (0x800702b8u, 0x80085778u)]
            : [(0x80070280u, 0x80085f6cu), (0x800702b8u, 0x80086464u)];
        foreach (var (table, ladder) in jumps)
            for (uint index = 0; index < 13; index++) if (Word(table + 4 * index) != ladder + 4 * index) throw new InvalidDataException("Unverified deathblow pattern dispatch.");
        var patterns = new int[13][];
        for (uint index = 0; index < 13; index++)
        {
            var pattern = PointerBytes(Word(0x800c3160 + 4 * index), 7); int length = pattern.IndexOf((byte)255); if (length < 0) length = 7;
            if (length is < 1 or > 4) throw new InvalidDataException("Unverified deathblow input pattern.");
            for (int code = 0; code < 7; code++) if (code < length ? pattern[code] is not (0 or 2 or 3) : pattern[code] != 255) throw new InvalidDataException("Unverified deathblow input pattern.");
            patterns[index] = Array.ConvertAll(pattern.ToArray(), static value => (int)value);
        }
        uint rowsAddress = Word(0x800c31ac);
        for (uint loadout = 1; loadout < 12; loadout++) if (Word(0x800c31ac + 4 * loadout) != rowsAddress) throw new InvalidDataException("Command loadouts select different deathblow rows.");
        var rows = Array.ConvertAll(PointerBytes(rowsAddress, 13).ToArray(), static value => (int)value);
        var sorted = (int[])rows.Clone(); Array.Sort(sorted); for (int index = 0; index < 13; index++) if (sorted[index] != index) throw new InvalidDataException("Unverified deathblow row table.");
        return (patterns, rows);
    }

    /// <summary>On-foot technique resources (800b9978..800b99f4): an action of 16 or more loads resource action-16 plus
    /// the character's base (800c3630); the caster plays pose 28 below the character's threshold (800c3648), else 17.</summary>
    public (int Effect, int Prepare) TechniqueDrawing(int character, int animation)
    {
        if ((uint)character >= 11 || animation is < 16 or >= 256) throw new ArgumentException("An on-foot technique needs an ability animation.");
        int effect = animation - 16 + Half(0x800c3630 + (uint)character * 2), threshold = Half(0x800c3648 + (uint)character * 2);
        if ((uint)effect >= 512) throw new InvalidDataException("Invalid technique ability resource.");
        return (effect, effect < threshold ? 28 : 17);
    }
}

/// <summary>Result progression tables (directory 18, container part 0, LZSS; Result program 801e308c..801e4044):
/// per character a 0x110-byte block (growth bands, AP levels, unlock tables), then 200 experience thresholds at 0xbac.</summary>
public static class BattleResultTables
{
    public const int Directory = 18;
    public static byte[] Load(XenoDisc disc) => XenoDisc.Unpack(ResourceContainer.Split(disc.DirectoryFile(Directory, 0))[0]);

    /// <summary>The unlock routines Result 801e3a18 runs for a character (it tests the fighter's character byte +56h before
    /// each): primary 801e3be0 unless 7..8; secondary 801e3d54 unless 10; derived physical 801e3e14 below 7 or 9; derived
    /// ether 801e3f28 below 8; character 8 runs 801e3ea4 (Gear Deathblow levels); character 7 runs 801e3fb0 (Gear 7).</summary>
    public static void WriteRoutines(Utf8JsonWriter w, int character)
    {
        w.WriteStartObject();
        w.WriteBoolean("primary", character is not (7 or 8)); w.WriteBoolean("secondary", character != 10);
        w.WriteBoolean("derived_physical", character < 7 || character == 9); w.WriteBoolean("derived_ether", character < 8);
        w.WriteBoolean("gear_deathblow_levels", character == 8); w.WriteNumber("scaled_gear", character == 7 ? 7 : -1);
        w.WriteEndObject();
    }

    /// <summary>The <c>BattleRewards.Import</c> source: growth, thresholds, AP levels and every character's unlock tables.</summary>
    public static void Write(Utf8JsonWriter w, byte[] resource)
    {
        if (resource.Length < 0xbac + 200 * 4) throw new InvalidDataException("Truncated Result progression table.");
        (string Name, int Offset)[] stats = [("max_hp", 0xb8), ("attack", 0xbc), ("defence", 0xbe), ("hit", 0xc0), ("evade", 0xc2), ("ether", 0xc4), ("ether_defence", 0xc6), ("max_ep", 0xc8)];
        int U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(resource.AsSpan(at));
        w.WriteStartObject("growth_profiles");
        for (int character = 0; character < 11; character++)
        {
            w.WriteStartObject(character.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var (name, offset) in stats)
            {
                int at = character * 0x110 + offset; bool wide = name == "max_hp";
                w.WriteNumber(name + "_below", wide ? U16(at) : resource[at]); w.WriteNumber(name + "_above", wide ? U16(at + 2) : resource[at + 1]);
            }
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteStartObject("thresholds");
        for (int level = 0; level < 200; level++) w.WriteNumber(level.ToString(System.Globalization.CultureInfo.InvariantCulture), BinaryPrimitives.ReadUInt32LittleEndian(resource.AsSpan(0xbac + level * 4)));
        w.WriteEndObject();
        // 801e403c: three AP thresholds per character, then the fixed ceiling 50.
        w.WriteStartObject("ap_thresholds");
        for (int character = 0; character < 11; character++)
        {
            w.WriteStartArray(character.ToString(System.Globalization.CultureInfo.InvariantCulture));
            for (int offset = 0xcc; offset <= 0xce; offset++) w.WriteNumberValue(resource[character * 0x110 + offset]);
            w.WriteNumberValue(50); w.WriteEndArray();
        }
        w.WriteEndObject();
        w.WriteStartObject("unlock_profiles");
        for (int character = 0; character < 11; character++)
        {
            int baseAt = character * 0x110;
            w.WriteStartObject(character.ToString(System.Globalization.CultureInfo.InvariantCulture));
            w.WriteStartArray("primary");
            for (int candidate = 0; candidate < 13; candidate++) { w.WriteStartArray(); for (int index = 0; index < 7; index++) w.WriteNumberValue(U16(baseAt + candidate * 14 + index * 2)); w.WriteEndArray(); }
            w.WriteEndArray();
            void Bytes(string name, int from, int to) { w.WriteStartArray(name); for (int at = from; at < to; at++) w.WriteNumberValue(resource[baseAt + at]); w.WriteEndArray(); }
            Bytes("levels", 0x100, 0x10d); Bytes("secondary", 0xf0, 0xfc); Bytes("derived_physical", 0xd0, 0xd9); Bytes("derived_ether", 0xe0, 0xed);
            w.WritePropertyName("routines"); WriteRoutines(w, character);
            w.WriteEndObject();
        }
        w.WriteEndObject();
    }
}
