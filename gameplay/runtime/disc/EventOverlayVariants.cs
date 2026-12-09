// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;

namespace Xeno.Disc;

/// <summary>
/// The battle event overlay's routines Xeno ports (the last file of directory 32, run at 801e5000), as the installed disc
/// holds them. Perfect Works Build's option builds rewrite the event dialogue's window size (801e6ce8); its bug-fix build
/// does not. The site is identified by the SHA-256 of its words, and words matching no known routine refuse the disc. The
/// Japanese overlay is retail.
/// </summary>
public sealed record EventOverlayVariants
{
    public static readonly EventOverlayVariants Retail = new();
    private const uint Base = 0x801e5000;

    /// <summary>801e6ce8 with the window width counted in text columns: the frame is 4 per column + 18h (801e6d40) and the
    /// text window opens that many columns (801e6fa8), where retail takes 12 per unit and three columns a unit. The line
    /// count is 4 under a portrait and the script's own count otherwise, written back to the style (801e6d90..801e6dac),
    /// where retail caps the frame at 4 lines.</summary>
    public bool ColumnDialogue { get; init; }

    public static EventOverlayVariants Read(XenoDisc disc) => disc.IsJapanese ? Retail : Read(disc.DirectoryFile(32, -1));

    public static EventOverlayVariants Read(byte[] overlay)
    {
        byte[] words = [.. Words(overlay, 0x801e6d38, 0x801e6d44), .. Words(overlay, 0x801e6d90, 0x801e6db0), .. Words(overlay, 0x801e6fa8, 0x801e6fac)];
        return Convert.ToHexStringLower(SHA256.HashData(words)) switch
        {
            "31883e97ae52c0660ad68545c48ec7a3a9fc8d67437cb79970e4548082194470" => Retail,
            "50c64423eb7e454c596be7d1fde93d218678aa12232792c4c5db3b24daf26fa6" => new() { ColumnDialogue = true },
            _ => throw new InvalidDataException("The battle event overlay's dialogue routine holds a rewrite Xeno does not port."),
        };
    }

    private static ReadOnlySpan<byte> Words(byte[] overlay, uint start, uint end)
    {
        if (overlay.Length < end - Base) throw new InvalidDataException("The battle event overlay is truncated.");
        return overlay.AsSpan((int)(start - Base), (int)(end - start));
    }
}
