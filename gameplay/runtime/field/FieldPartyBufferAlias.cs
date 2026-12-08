// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno.Field;

/// <summary>
/// Where an unchecked variable access past the 2 KiB bank lands (US executables). 800a3018 and 800a3074 address
/// 800c3a68 + (offset &amp; ~1) for any 16-bit offset, so offsets from 0x800 reach the field heap. Field start allocates
/// from its bottom (800c4278, each block behind an 8-byte header) the common sound bank (80085890: field file 0xa8, its
/// length rounded to words) and then the three party sprite buffers (80077c98: 14000h bytes each). Each buffer holds
/// its member's drawing unpacked (8005a414[slot]). <c>tests/test_field_variable_alias.py</c> checks the layout against
/// the original allocator. An access that lands anywhere else is not modelled.
/// </summary>
public static class FieldPartyBufferAlias
{
    public const uint Bank = 0x800c3a68, FirstBlock = 0x800c4278;
    public const int Header = 8, BufferLength = 0x14000, SoundBankFile = 0xa8;

    /// <summary>The party buffer and byte index the halfword at <paramref name="offset"/> lies in.</summary>
    public static bool Locate(int offset, int soundBankLength, out int slot, out int index)
    {
        uint address = Bank + (uint)(offset & 0xfffe);
        uint start = FirstBlock + (uint)((soundBankLength + 3) & ~3) + Header;
        for (slot = 0; slot < 3; slot++, start += BufferLength + Header)
        {
            if (address >= start && address + 2 <= start + BufferLength) { index = (int)(address - start); return true; }
        }
        slot = index = -1;
        return false;
    }

    /// <summary>800a3018 past the bank: the halfword of the party buffer it lands in. <paramref name="buffer"/> gives a
    /// slot's drawing bytes (null for an empty slot); false where nothing modelled holds the address.</summary>
    public static bool Read(int offset, bool unsigned, int soundBankLength, Func<int, byte[]?> buffer, out int value)
    {
        value = 0;
        if (!Bytes(offset, soundBankLength, buffer, out var data, out int index)) return false;
        ushort word = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(index));
        value = unsigned ? word : (short)word;
        return true;
    }

    /// <summary>800a3074 past the bank: the low 16 bits into the party buffer it lands in.</summary>
    public static bool Write(int offset, int value, int soundBankLength, Func<int, byte[]?> buffer)
    {
        if (!Bytes(offset, soundBankLength, buffer, out var data, out int index)) return false;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(index), (ushort)value);
        return true;
    }

    // Past the drawing's own bytes the buffer keeps what an earlier drawing left: not modelled.
    private static bool Bytes(int offset, int soundBankLength, Func<int, byte[]?> buffer, out byte[] data, out int index)
    {
        data = []; index = -1;
        if (!Locate(offset, soundBankLength, out int slot, out index) || buffer(slot) is not { } bytes || index + 2 > bytes.Length) return false;
        data = bytes;
        return true;
    }
}
