// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using Xeno.Disc;

namespace Xeno.Menu;

/// <summary>
/// The menu program's data as the disc holds it: the overlay (kernel directory 16 file 3, loaded at 801c5000; files 2599 and
/// 2603 are byte-identical copies for menu modes 2 and 6), the menu bundle's glyph table (kernel directory 16 file -1 part
/// 2, [work+2dch] after 801c65f4) and the boot executable (its data: the text palette 80050190, the name CLUTs). Tables
/// are read at their retail addresses, so every position, glyph list and colour the drawing uses comes from these bytes.
/// </summary>
public sealed class MenuProgram
{
    public const uint Base = 0x801c5000;
    public byte[] Overlay { get; }
    public byte[] Executable { get; }
    public uint ExecutableLoad { get; }
    public GlyphTable Glyphs { get; }
    /// <summary>The menu bundle's parts, still packed (0 palette TIM, 1 image TIMs, 2 glyph table, 3 menu text, 5 portraits).</summary>
    public byte[][] Bundle { get; }

    public MenuProgram(byte[] overlay, byte[] executable, byte[][] bundle)
    {
        if (overlay.Length is not (153864 or 53860 or 26012 or 82080)) throw new InvalidDataException($"The menu program is {overlay.Length} bytes, not the main menu's 153864, the merchant's 53860, the party order's 26012 or the Gear merchant's 82080 of the US disc 1.");
        Overlay = overlay; Executable = executable; Bundle = bundle;
        ExecutableLoad = BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan(24));
        Glyphs = new GlyphTable(XenoDisc.Unpack(bundle[2]));
    }

    public static MenuProgram Load(XenoDisc disc) => Load(disc, 3);
    /// <summary>A program of the menu directory at 801c5000: file 3 the main menu (modes 0, 2 and 6 use its copies), file 4
    /// the party order (mode 1, entry 801cb0a8), file 7 the merchant (mode 4, entry 801ccd28), file 8 the Gear merchant (mode 5,
    /// entry 801ce024).</summary>
    public static MenuProgram Load(XenoDisc disc, int file) =>
        new(disc.DirectoryFile(XenoDisc.KernelDirectory, file), disc.Executable(), ResourceContainer.Split(disc.DirectoryFile(XenoDisc.KernelDirectory, -1)));

    private ReadOnlySpan<byte> At(uint address, int size)
    {
        if (address >= Base && address + size <= Base + Overlay.Length) return Overlay.AsSpan((int)(address - Base), size);
        long at = 2048L + address - ExecutableLoad;
        if (address >= ExecutableLoad && at + size <= Executable.Length) return Executable.AsSpan((int)at, size);
        throw new InvalidDataException($"{address:x8} is neither in the menu program nor in the executable's image.");
    }
    public int Word(uint address) => BinaryPrimitives.ReadInt32LittleEndian(At(address, 4));
    public int Half(uint address) => BinaryPrimitives.ReadInt16LittleEndian(At(address, 2));
    public int UHalf(uint address) => BinaryPrimitives.ReadUInt16LittleEndian(At(address, 2));
    public int Byte(uint address) => At(address, 1)[0];
    public int[] ByteArray(uint address, int count)
    {
        var bytes = At(address, count);
        var ids = new int[count];
        for (int i = 0; i < count; i++) ids[i] = bytes[i];
        return ids;
    }
    public ReadOnlySpan<byte> Bytes(uint address, int size) => At(address, size);

    /// <summary>801d7950 in the main menu overlay (2597): retail masks the kg-to-lbs product (3084ffff); metric patches NOP it (0).</summary>
    public bool MetricWeights => Overlay.Length >= 0x12954 && Word(0x801d7950) == 0;

    /// <summary>True when the disc's main menu overlay (directory 16 file 3) has the metric weight patch at 801d7950.</summary>
    public static bool IsMetric(XenoDisc disc)
    {
        var overlay = disc.DirectoryFile(XenoDisc.KernelDirectory, 3);
        return overlay.Length >= 0x12954 && BinaryPrimitives.ReadInt32LittleEndian(overlay.AsSpan(0x12950)) == 0;
    }
}
