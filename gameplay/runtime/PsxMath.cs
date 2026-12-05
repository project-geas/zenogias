// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>Shared PS1 fixed-point, packing, and modular arithmetic helpers used across runtime subsystems.</summary>
internal static class PsxMath
{
    /// <summary>Signed divide-by-4096 truncating toward zero (MIPS sra after negative bias +0xfff).</summary>
    public static int Round12(int product) => (product < 0 ? product + 0xfff : product) >> 12;

    /// <summary>64-bit signed divide-by-4096 truncating toward zero.</summary>
    public static long Round12(long product) => (product < 0 ? product + 0xfff : product) >> 12;

    /// <summary>32-bit fixed-point product scaled by 1/4096 toward zero.</summary>
    public static int Scale12(int value, int scale) => Round12(unchecked(value * scale));

    /// <summary>64-bit fixed-point product scaled by 1/4096 toward zero.</summary>
    public static int Scale12Long(int value, int scale) => (int)Round12((long)value * scale);

    /// <summary>Clamps an integer into the 0..255 byte range.</summary>
    public static byte ClipByte(int value) => (byte)Math.Clamp(value, 0, 255);

    /// <summary>Non-negative Euclidean modulo into [0, size).</summary>
    public static int Mod(int value, int size) => ((value % size) + size) % size;

    /// <summary>16-bit signed square matching PS1 halfword arithmetic.</summary>
    public static int Square16(int value) => unchecked((short)value * (short)value);

    /// <summary>Packs two 16-bit screen coordinates into a PS1 GPU XY word (x low half, y high half).</summary>
    public static uint PackPoint(int x, int y) => (uint)(ushort)x | (uint)(ushort)y << 16;

    /// <summary>Signed divide-by-2 truncating toward zero (MIPS sra after sign-bit bias).</summary>
    public static int Half(int value) => unchecked(value + (int)((uint)value >> 31)) >> 1;
}
