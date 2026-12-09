// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Security.Cryptography;

namespace Xeno.Disc;

/// <summary>
/// The boot executable's routines Xeno ports, as the installed disc holds them. Perfect Works Build's option builds hook the
/// pad driver; its bug-fix build does not. Each site is identified by the SHA-256 of its words, and words matching no
/// known routine refuse the disc. The Japanese executable is retail.
/// </summary>
public sealed record ExecutableVariants
{
    public static readonly ExecutableVariants Retail = new();
    private const uint Base = 0x8000f800;

    /// <summary>800358cc (the pad driver's vertical-blank step, 800358bc) calls 80018d00, which exchanges Circle (20h) with
    /// Cross (40h) and Triangle (10h) with Square (80h) before the word is stored at 80059570 (holding both of a pair leaves
    /// the second partner). Xeno's pad word comes from named actions, so XenoApp.PollPadWord does not apply it.</summary>
    public bool SwappedFaceButtons { get; init; }

    public static ExecutableVariants Read(XenoDisc disc)
    {
        if (disc.IsJapanese) return Retail;
        byte[] executable = disc.Executable();
        byte[] words = [.. Words(executable, 0x800358cc, 0x800358d8), .. Words(executable, 0x80018d00, 0x80018d6c)];
        string hash = Convert.ToHexStringLower(SHA256.HashData(words));
        return hash switch
        {
            "d64222c76af478b2dcf4c81cc2f41eb9aac863f4ff80f65ba5627f79ce1c9655" => Retail,
            "18a7e02fadd2e54bba20d592167ac61bb79a05595eb2bcd6f016007683ccbbeb" => new() { SwappedFaceButtons = true },
            _ => throw new InvalidDataException("The boot executable's pad driver holds a rewrite Xeno does not port."),
        };
    }

    private static ReadOnlySpan<byte> Words(byte[] executable, uint start, uint end)
    {
        if (executable.Length < end - Base) throw new InvalidDataException("The boot executable is truncated.");
        return executable.AsSpan((int)(start - Base), (int)(end - start));
    }
}
