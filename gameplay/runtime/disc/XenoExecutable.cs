// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno.Disc;

/// <summary>
/// Maps retail US boot-executable addresses (<c>SLUS_006.64</c> / <c>SLUS_006.69</c>) to the matching addresses in
/// the Japanese boot executable (<c>SLPS_011.60</c> / <c>SLPS_011.61</c>). Every executable read in the runtime goes
/// through this table so US and Japanese discs share one code path.
/// </summary>
public static class XenoExecutable
{
    public static bool IsJapanese(ReadOnlySpan<byte> executable) =>
        XenoDiscImage.RegionOfExecutable(executable) == XenoDiscRegion.Japan;

    /// <summary>Translates a US executable RAM address to the active executable's RAM address.</summary>
    public static uint Address(ReadOnlySpan<byte> executable, uint usAddress)
    {
        if (!IsJapanese(executable)) return usAddress;
        return usAddress switch
        {
            >= 0x80050238u => usAddress - 0x960u, // ButtonMap (80050238), SineTable (800523f0), ArctanOctant (80057030)
            >= 0x8004f000u => usAddress - 0x95cu, // EntrySoundTable (8004f388), ColourMatrix (8004fd80), LightMatrix (8004fda0), PacketBounds (800500f8), TextPalette (80050190), FallbackGlyph (800501d0)
            >= 0x80037b88u => usAddress - 0x158u, // Sound driver (80037b88..8004e000), ModuleTable (8004eaa0)
            0x8001c76cu => 0x8001c5f8u,           // TargetMarker (file offset 0xcf6c -> 0xcdf8)
            _ => usAddress,
        };
    }

    /// <summary>File offset of a US executable RAM address inside <paramref name="executable"/> (including the 2048-byte PS-X EXE header).</summary>
    public static int FileOffset(ReadOnlySpan<byte> executable, uint usAddress)
    {
        uint load = BinaryPrimitives.ReadUInt32LittleEndian(executable.Slice(24, 4));
        return checked((int)(2048L + Address(executable, usAddress) - load));
    }
}
