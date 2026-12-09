// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Xeno.Menu;

namespace Xeno.Disc;

/// <summary>
/// The menu programs' routines the C# menu rules port, as the installed disc holds them. Perfect Works Build rewrites some
/// of the main menu (kernel directory 16 file 3, 801c5000) and the Gear merchant (file 8). Each site is identified by the
/// SHA-256 of its words; words matching no known routine refuse the menu. The Japanese programs are retail.
/// </summary>
public sealed record MenuProgramVariants
{
    public static readonly MenuProgramVariants Retail = new();

    /// <summary>801e3304..801e346c (801e31c0, item flag 4): each Drive caps its stat as it adds (200, maximum HP 999, the
    /// EP sum 200 then 99) and two more bits add agility (+5ah, 200h, cap 16) and the learning rate (+55h, 100h, cap 12).</summary>
    public bool DriveCaps { get; init; }

    /// <summary>801e3c10..801e3c1c (the Status page 801e3a80): an agility above 20 is shown as 20, not 16.</summary>
    public bool StatusAgilityTwenty { get; init; }

    /// <summary>801e4474 / 801e4488 (the main menu's Gear accessory sum): defence and ether defence are halfwords at part +0ch
    /// and +0eh, not bytes at +0dh and +0eh.</summary>
    public bool GearPartHalfwords { get; init; }

    /// <summary>801c5264..801c526c and 801e4604..801e4670: part effects 6, 7 and 8 share one routine that grants each pilot
    /// ability pair the part's byte +17h selects (bits 1, 2, 4), then falls into effect 9 (+48h, then +56h).</summary>
    public bool PilotAbilityParts { get; init; }

    /// <summary>801d6428 (the Gear merchant's accessory routine): the Ether amplifier +54h is no longer cleared.</summary>
    public bool ShopKeepsEtherAmp { get; init; }

    public static MenuProgramVariants Read(XenoDisc disc)
    {
        if (disc.IsJapanese) return Retail;
        var program = MenuProgram.Load(disc, 3);
        var shop = MenuProgram.Load(disc, 8);
        return new()
        {
            DriveCaps = Site(program, new("9e2c6bda77791bd1a8733d4c9f547ddbbdd9cc12219d3bd6b3c2973cb27461d8", 0x801e3304, 0x801e346c), new("d9fc62deb015bec100bfa2f989142ead50df3e5cc788a18b80726c0654517276", 0x801e3304, 0x801e346c)) == 1,
            StatusAgilityTwenty = Site(program, new("f02b8fd28faf9eee4cc2d4275f7d87fbbd9a472aa78eb89c08dc103ddb4195e8", 0x801e3c10, 0x801e3c1c), new("a5c6e6cf5467355c3139c8df8a2f30b5f57fec4b8cddd6fbfc49b650e1c23b3f", 0x801e3c10, 0x801e3c1c)) == 1,
            GearPartHalfwords = Site(program, new("aabcaedfb2e974263fa361cc0b9a81116dca7919839bfecdd5b4eb335613920c", 0x801e4474, 0x801e4478, 0x801e4488, 0x801e448c), new("2efd5c1893f9adb740fdc58aac23fcb413d00659afb03d61f4cc365f6a4c5b00", 0x801e4474, 0x801e4478, 0x801e4488, 0x801e448c)) == 1,
            PilotAbilityParts = Site(program, new("12db8fcd2c306566eb68864796855e8506591e46e6a425c8ebe88455886434c1", 0x801c5264, 0x801c526c, 0x801e4604, 0x801e4670), new("61a956c533258d461d62a7403b17f14fd1020e599fe5d924d2f156a84151d869", 0x801c5264, 0x801c526c, 0x801e4604, 0x801e4670)) == 1,
            ShopKeepsEtherAmp = Site(shop, new("13161f0da8fcce2377821c08c72502f0c0c14274ff957b0804030b9c7482314f", 0x801d6428, 0x801d642c), new("df3f619804a92fdb4057192dc43dd748ea778adc52bc498ce80524c014b81119", 0x801d6428, 0x801d642c)) == 1,
        };
    }

    private sealed record Routine(string Hash, params uint[] Ranges);

    /// <summary>The index of the routine whose words the program holds; any other words are an unported rewrite.</summary>
    private static int Site(MenuProgram program, params Routine[] routines)
    {
        for (int index = 0; index < routines.Length; index++)
        {
            var ranges = routines[index].Ranges; var words = new List<byte>();
            for (int range = 0; range < ranges.Length; range += 2) words.AddRange(program.Bytes(ranges[range], (int)(ranges[range + 1] - ranges[range])).ToArray());
            if (Convert.ToHexStringLower(SHA256.HashData(words.ToArray())) == routines[index].Hash) return index;
        }
        throw new InvalidDataException($"The menu program at {routines[0].Ranges[0]:x8} holds a rewrite the menu rules do not port.");
    }
}
