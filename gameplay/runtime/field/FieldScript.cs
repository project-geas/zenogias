// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;

namespace Xeno.Field;

/// <summary>
/// The script section of a field archive (section 5, unpacked at 800710a4). Layout as the field loader and the
/// interpreter read it:
/// <list type="bullet">
/// <item>+0x00: 32 u32 words, one bit per variable word: bit (offset&gt;&gt;1) set = the variable reads unsigned
/// (800a3018: word [file + (offset&gt;&gt;6)*4], bit (offset&gt;&gt;1)&amp;31).</item>
/// <item>+0x80: u32 actor count (stored at 800adbfc, 800710c4).</item>
/// <item>+0x84: per actor 32 u16 entry points (64 bytes), relative to the code start (800a3090).</item>
/// <item>+0x84 + 64*count: the code; script PCs (entity +0xcc) are offsets into it (800adc00, 800710d8).</item>
/// </list>
/// </summary>
public sealed class FieldScript
{
    public const int SignednessBytes = 0x80, ActorCountOffset = 0x80, EntryTable = 0x84, SlotsPerActor = 32;
    private readonly byte[] _file;

    public FieldScript(byte[] file)
    {
        if (file.Length < EntryTable) throw new InvalidDataException($"Field script is {file.Length} bytes; the header needs 0x{EntryTable:x}.");
        _file = file;
        long count = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(ActorCountOffset));
        if (count > 0x400 || EntryTable + count * 64 > file.Length) throw new InvalidDataException($"Field script actor count {count} does not fit {file.Length} bytes.");
        ActorCount = (int)count;
        CodeStart = EntryTable + ActorCount * 64;
        Code = file.AsMemory(CodeStart);
    }

    public int ActorCount { get; }
    /// <summary>Byte offset of the code in the script file.</summary>
    public int CodeStart { get; }
    /// <summary>The code; PCs index into it.</summary>
    public ReadOnlyMemory<byte> Code { get; }
    public ReadOnlySpan<byte> File => _file;

    /// <summary>Entry point of script <paramref name="slot"/> (0..31) of <paramref name="actor"/> (800a3090: [file + 0x84 + (actor*32+slot)*2]).</summary>
    public int Entry(int actor, int slot)
    {
        if ((uint)actor >= (uint)ActorCount) throw new ArgumentOutOfRangeException(nameof(actor), $"Actor {actor} of {ActorCount}.");
        if ((uint)slot >= SlotsPerActor) throw new ArgumentOutOfRangeException(nameof(slot));
        return BinaryPrimitives.ReadUInt16LittleEndian(_file.AsSpan(EntryTable + (actor * SlotsPerActor + slot) * 2));
    }

    /// <summary>Whether variable byte offset <paramref name="variable"/> reads unsigned (800a3018).</summary>
    public bool IsUnsigned(int variable)
    {
        // 800a3018 indexes the bitmap at the script's start ([800adbf8]) with any 16-bit offset: past the bank's 0x80 bytes
        // of bits it reads the script's following bytes, as the machine does.
        if ((uint)variable > 0xffff) throw new ArgumentOutOfRangeException(nameof(variable), $"Variable 0x{variable:x} is not a 16-bit offset.");
        int word = variable >> 6, bit = (variable >> 1) & 0x1f;
        if (word * 4 + 4 > _file.Length) throw new ArgumentOutOfRangeException(nameof(variable), $"Variable 0x{variable:x}'s signedness bit lies past the script.");
        return (BinaryPrimitives.ReadUInt32LittleEndian(_file.AsSpan(word * 4)) & (1u << bit)) != 0;
    }
}
