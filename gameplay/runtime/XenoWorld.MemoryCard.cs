// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;

namespace Xeno;

/// <summary>
/// The retail memory-card save file: the one save boundary. File / Save (801cbd90) writes one 0x2000-byte block named
/// "bu00:BASLUS-00664" + ('0' + slot) (801cc200..801cc264; written as bu00:__tmp_file, then renamed, 801cc4f8): a 0x100-byte
/// header and 0x1f00 data bytes; the load (801cb304, 801cb294 -> 801e4d10) reads them back. Layout traced and checked under
/// unicorn by tests/validate_memory_card_save.py (its cases feed the domain contract MemoryCardContracts).
/// <list type="bullet">
/// <item>Header: "SC", 0x11 (icon), 1 block (801c66fc); +4 the Shift-JIS title "ＸＥＮＯＧＥＡＲＳ／Ｎｏ．" (801c50e0), +0x1e the slot
/// number + 1 as two full-width digits, +0x22 a full-width space, +0x24 the 30-byte location line of variable 0 (kernel file
/// 16/11, 801c64e4); +0x60 the icon CLUT and +0x80 its 16x16 4-bit pixels (menu bundle member 0, a TIM).</item>
/// <item>Data (801cba4c, 801e4a28): +0 play time (80059488); +4.. the menu's party summary (HP, max HP, EP and max EP low
/// bytes, levels, ids); +0x23 the slot; +0x24 record +0..+0x978 (31 name slots in font codes, 11 character records); +0x99c
/// the 20 Gear records, 0x3c bytes each (+0..0x28, +0x5c, +0x60, +0x38, +0x99, +0x74, +0x75); +0xe4c record +0x1648..+0x2358
/// verbatim; +0x1eff the low byte of the sum of bytes 0..0x1efe (checked by 801cb6f0 on load).</item>
/// <item>Before packing 801cba4c writes the enemy-AI shared words 8005a3a0[0..15] to record +0x2324 and disc - 1 to +0x19d4
/// (variable 0xa4).</item>
/// </list>
/// Here the record's names are always in font-code form (the kernel image's form, the card's form).
/// </summary>
public static partial class XenoMemoryCard
{
    public const int FileSize = 0x2000, HeaderSize = 0x100, DataSize = 0x1f00, RecordSize = 0x2358, Slots = 15;
    public const int NamesAndCharacters = 0x978, GearRecords = 0x978, GearRecordSize = 0xa4, Gears = 20, GearCardSize = 0x3c, Verbatim = 0x1648;
    public const int EnemyWords = 0x2324, EnemyWordCount = 16, DiscWord = 0x19d4;
    private const int CardRecord = 0x24, CardGears = 0x99c, CardVerbatim = 0xe4c, Sum = 0x1eff;
    public const string FilePrefix = "BASLUS-00664", JapanFilePrefix = "BISLPS-01160";
    private static readonly byte[] Title = [0x82, 0x77, 0x82, 0x64, 0x82, 0x6d, 0x82, 0x6e, 0x82, 0x66, 0x82, 0x64, 0x82, 0x60, 0x82, 0x71, 0x82, 0x72, 0x81, 0x5e, 0x82, 0x6d, 0x82, 0x8f, 0x81, 0x44];

    /// <summary>The card file name of <paramref name="slot"/> (port 1).</summary>
    public static string FileName(int slot) => FileName(slot, Disc.XenoDiscRegion.NorthAmerica);

    /// <summary>The card file name of <paramref name="slot"/> for <paramref name="region"/> (port 1).</summary>
    public static string FileName(int slot, Disc.XenoDiscRegion region) =>
        "bu00:" + (region == Disc.XenoDiscRegion.Japan ? JapanFilePrefix : FilePrefix) + (char)('0' + slot);

    /// <summary>One Gear record's card bytes from the record (801e4a28).</summary>
    private static void PackGear(ReadOnlySpan<byte> gear, Span<byte> card)
    {
        gear[..0x28].CopyTo(card); gear.Slice(0x5c, 4).CopyTo(card[0x28..]); gear.Slice(0x60, 4).CopyTo(card[0x2c..]);
        gear.Slice(0x38, 2).CopyTo(card[0x34..]); card[0x38] = gear[0x99]; card[0x39] = gear[0x74]; card[0x3a] = gear[0x75];
    }

    /// <summary>
    /// The card file of <paramref name="record"/> (names in font codes, +0x2324 and +0x19d4 already written by
    /// <see cref="PrepareRecord"/>). <paramref name="party"/> are the menu's three slot ids (0xff empty), <paramref name="location"/>
    /// the 30 location bytes, <paramref name="icon"/> the menu bundle's member-0 TIM.
    /// </summary>
    public static byte[] Pack(ReadOnlySpan<byte> record, uint playTime, int slot, ReadOnlySpan<int> party, ReadOnlySpan<byte> location, ReadOnlySpan<byte> icon)
    {
        if (record.Length < RecordSize) throw new ArgumentException("The save record is 0x2358 bytes.", nameof(record));
        if ((uint)slot >= Slots) throw new ArgumentOutOfRangeException(nameof(slot));
        if (location.Length != 30) throw new ArgumentException("A location line is 30 bytes.", nameof(location));
        var file = new byte[FileSize]; var header = file.AsSpan(0, HeaderSize); var data = file.AsSpan(HeaderSize, DataSize);
        header[0] = (byte)'S'; header[1] = (byte)'C'; header[2] = 0x11; header[3] = 1;
        Title.CopyTo(header[4..]);
        header[0x1e] = 0x82; header[0x1f] = (byte)(0x4f + (slot + 1) / 10); header[0x20] = 0x82; header[0x21] = (byte)(0x4f + (slot + 1) % 10);
        header[0x22] = 0x81; header[0x23] = 0x40; location.CopyTo(header[0x24..]);
        Icon(icon, out var clut, out var pixels); clut.CopyTo(header[0x60..]); pixels.CopyTo(header[0x80..]);
        BinaryPrimitives.WriteUInt32LittleEndian(data, playTime);
        for (int index = 0; index < 3; index++)
        {
            int id = party[index]; data[0x1c + index] = (byte)id; if (id == 0xff) continue;
            var member = record.Slice(0x26c + id * 0xa4, 0xa4);
            member.Slice(0x4c, 2).CopyTo(data[(4 + index * 2)..]); member.Slice(0x4e, 2).CopyTo(data[(0xa + index * 2)..]);
            data[0x10 + index] = member[0x50]; data[0x13 + index] = member[0x52]; data[0x16 + index] = member[0x62]; data[0x19 + index] = member[0x63];
        }
        data[0x23] = (byte)slot;
        record[..NamesAndCharacters].CopyTo(data[CardRecord..]);
        for (int gear = 0; gear < Gears; gear++) PackGear(record.Slice(GearRecords + gear * GearRecordSize, GearRecordSize), data.Slice(CardGears + gear * GearCardSize, GearCardSize));
        record[Verbatim..RecordSize].CopyTo(data[CardVerbatim..]);
        data[Sum] = Checksum(data);
        return file;
    }

    /// <summary>801cba4c's writes into the live record before packing: the enemy-AI words at +0x2324, disc - 1 at +0x19d4.</summary>
    public static void PrepareRecord(Span<byte> record, ReadOnlySpan<ushort> enemyWords, int disc)
    {
        for (int word = 0; word < EnemyWordCount; word++) BinaryPrimitives.WriteUInt16LittleEndian(record[(EnemyWords + word * 2)..], enemyWords[word]);
        BinaryPrimitives.WriteUInt16LittleEndian(record[DiscWord..], (ushort)(disc - 1));
    }

    public static byte Checksum(ReadOnlySpan<byte> data) { int sum = 0; foreach (byte b in data[..Sum]) sum += b; return (byte)sum; }

    /// <summary>
    /// 801cb294 -> 801e4d10: the card's bytes into <paramref name="record"/> (names and character records, the Gear bytes the
    /// card keeps, +0x1648..+0x2358). Retail then recalculates every Gear from its part ids (801e41c0, 801e4258, 801e42ac,
    /// 801e433c) before putting +0x38 / +0x60 / +0x99 / +0x74 / +0x75 back; the typed campaign does that recalculation.
    /// Returns the play time. A wrong sum (801cb71c) refuses the file.
    /// </summary>
    public static uint Unpack(ReadOnlySpan<byte> file, Span<byte> record)
    {
        if (file.Length < FileSize) throw new InvalidDataException("A Xenogears card file is one 0x2000-byte block.");
        if (file[0] != 'S' || file[1] != 'C') throw new InvalidDataException("The card file has no 'SC' header.");
        var data = file.Slice(HeaderSize, DataSize);
        if (Checksum(data) != data[Sum]) throw new InvalidDataException("The card file's sum does not match (801cb71c).");
        data.Slice(CardRecord, NamesAndCharacters).CopyTo(record);
        for (int gear = 0; gear < Gears; gear++)
        {
            var card = data.Slice(CardGears + gear * GearCardSize, GearCardSize); var target = record.Slice(GearRecords + gear * GearRecordSize, GearRecordSize);
            card[..0x28].CopyTo(target); card.Slice(0x28, 4).CopyTo(target[0x5c..]); card.Slice(0x2c, 4).CopyTo(target[0x60..]);
            card.Slice(0x34, 2).CopyTo(target[0x38..]); target[0x99] = card[0x38]; target[0x74] = card[0x39]; target[0x75] = card[0x3a];
        }
        data.Slice(CardVerbatim, RecordSize - Verbatim).CopyTo(record[Verbatim..]);
        return BinaryPrimitives.ReadUInt32LittleEndian(data);
    }

    /// <summary>The menu bundle's member-0 TIM (4-bit, CLUT 16x1 at +0x14, pixels 16x16 at +0x40).</summary>
    private static void Icon(ReadOnlySpan<byte> tim, out ReadOnlySpan<byte> clut, out ReadOnlySpan<byte> pixels)
    {
        if (tim.Length < 0xc0 || BinaryPrimitives.ReadUInt32LittleEndian(tim) != 0x10 || BinaryPrimitives.ReadUInt32LittleEndian(tim[4..]) != 8) throw new InvalidDataException("The save icon is not the 4-bit menu-bundle TIM.");
        clut = tim.Slice(0x14, 0x20); pixels = tim.Slice(0x40, 0x80);
    }

    /// <summary>801c64e4..801c65c4: line <paramref name="index"/> of the location list (kernel file 16/11), 30 bytes.</summary>
    public static byte[] Location(ReadOnlySpan<byte> list, int index)
    {
        int at = 0, skip = index;
        while (skip > 0)
        {
            if (at >= list.Length) throw new InvalidDataException($"The location list has no line {index}.");
            byte b = list[at];
            if (b >= 0x80) at += 2; else { if (b == 0x0a) skip--; at++; }
        }
        var line = new byte[30]; list.Slice(at, Math.Min(30, list.Length - at)).CopyTo(line); return line;
    }
}

/// <summary>
/// Name slots in the record's two forms: the font codes the kernel image and the card hold (u16 indices into system text
/// member 27, the first 0x144 entries), and the bytes the running game holds (80033c20 byte -> code, 80033b34 code -> byte).
/// </summary>
public sealed class XenoNameCodes(byte[] table, int lead)
{
    public const int Entries = 0x144, SlotBytes = 20;
    private (byte Lead, byte Trail) Entry(int code) => (table[code * 2], table[code * 2 + 1]);

    /// <summary>80033c20: a byte-form slot to codes (0x8000 ends a name the table cannot hold).</summary>
    public void ToCodes(ReadOnlySpan<byte> bytes, Span<byte> codes)
    {
        codes[..SlotBytes].Clear(); int at = 0, word = 0;
        while (at < SlotBytes && bytes[at] != 0 && word < SlotBytes / 2)
        {
            (byte lead, byte trail) pair = bytes[at] < lead ? ((byte)0, bytes[at]) : (bytes[at], at + 1 < SlotBytes ? bytes[at + 1] : (byte)0);
            at += pair.lead == 0 ? 1 : 2;
            int code = 0; while (code < Entries && Entry(code) != pair) code++;
            if (code == Entries) { BinaryPrimitives.WriteUInt16LittleEndian(codes[(word * 2)..], 0x8000); return; }
            BinaryPrimitives.WriteUInt16LittleEndian(codes[(word * 2)..], (ushort)code); word++;
        }
    }

    /// <summary>80033b34: a code-form slot to bytes, NUL-terminated, the rest zero.</summary>
    public void ToBytes(ReadOnlySpan<byte> codes, Span<byte> bytes)
    {
        bytes[..SlotBytes].Clear(); int at = 0;
        for (int word = 0; word < SlotBytes / 2; word++)
        {
            int code = BinaryPrimitives.ReadUInt16LittleEndian(codes[(word * 2)..]); if (code == 0) break;
            var (l, t) = Entry(code);
            if (l != 0 && at < SlotBytes) bytes[at++] = l;
            if (at < SlotBytes) bytes[at++] = t;
        }
    }

    /// <summary>Encodes a decoded kernel/entered name string into NUL-terminated dialogue font bytes via system[27].</summary>
    public byte[] EncodeDialogueName(string name)
    {
        Span<byte> codes = stackalloc byte[SlotBytes];
        XenoSaveRecord.EncodeName(name, codes);
        var bytes = new byte[SlotBytes + 1];
        ToBytes(codes, bytes);
        return bytes;
    }
}
