// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno;

/// <summary>Shared little-endian binary read/write and hex-dump helpers for PS1 disc and runtime records.</summary>
internal static class XenoBinary
{
    public static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    public static short S16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data[at..]);
    public static uint U32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
    public static int S32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

    public static ushort U16OrZero(ReadOnlySpan<byte> data, int at) =>
        at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) : (ushort)0;

    public static short S16OrZero(ReadOnlySpan<byte> data, int at) => unchecked((short)U16OrZero(data, at));

    public static uint U32OrZero(ReadOnlySpan<byte> data, int at) =>
        at >= 0 && at + 4 <= data.Length ? BinaryPrimitives.ReadUInt32LittleEndian(data[at..]) : 0u;

    public static void Set8(Span<byte> data, int at, int value) => data[at] = unchecked((byte)value);
    public static void Set16(Span<byte> data, int at, int value) => BinaryPrimitives.WriteInt16LittleEndian(data[at..], unchecked((short)value));
    public static void Set32(Span<byte> data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data[at..], value);
    public static void Set32(Span<byte> data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data[at..], value);

    /// <summary>Formats up to <paramref name="count"/> bytes from <paramref name="code"/> starting at <paramref name="pc"/> as lowercase hex.</summary>
    public static string HexBytes(ReadOnlySpan<byte> code, int pc, int count) =>
        pc < 0 || pc >= code.Length || count <= 0 ? "" : Convert.ToHexStringLower(code.Slice(pc, Math.Min(count, code.Length - pc)));
}
