// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Xeno.Disc;

/// <summary>
/// The battle program's (0038) rewritten routines. A community patch (Perfect Works Build's rebalanced-gameplay and bug-fix
/// patches) replaces routines of the battle overlay with its own code; the battle rules port both versions and run the one
/// the installed disc holds. Each site is identified by the SHA-256 of its words (words that belong to an independent
/// option, such as a damage cap, zeroed): the retail hash selects the retail routine, the patch's hash its routine, and any
/// other words refuse the battle, so an unported rewrite is never approximated. The Japanese overlay is retail.
/// </summary>
public sealed record BattleProgramVariants
{
    public static readonly BattleProgramVariants Retail = new();

    /// <summary>8009c3f8..8009c40c: after a type-0 Gear result, the record's status rider (flag 4000h, 8009dbfc(0)) is
    /// tested before the weapon's (flag 800h, 8009dbfc(1)); retail tests the weapon's first.</summary>
    public bool GearRecordRiderFirst { get; init; }

    /// <summary>8009d978..8009d9cc: a Gear's Ether offence amplifier (+9eh) is halved under ETH Down (+7ch bit 100h) and
    /// raised to at least 4; retail uses 4 under ETH Down or for a zero amplifier.</summary>
    public bool GearEtherAmplifierHalvedWhenDown { get; init; }

    /// <summary>8009cbc4..8009d354 (the Gear result kind 0 routine, damage cap word 8009d310 excluded): the rebalanced
    /// routine reads the Gears' +80h alone for the power modifiers (lowering a tenth by bits 10h / 20h), adds the record's
    /// power and subtracts an eighth of the offence in the damage formula, and doubles a failed cast's amount.</summary>
    public bool GearPhysicalRebalanced { get; init; }

    /// <summary>8009dae0: the recipient Gear's +80h|+82h bit that raises its Ether defence by half (retail 20h).</summary>
    public int GearEtherDefenceBoost { get; init; } = 0x20;

    /// <summary>80094eec..80095690 (the on-foot result kind 0 routine, damage cap word 8009564c excluded): the rebalanced
    /// routine's defence tenth bits 200h / 100h, quarters by +80h 4000h / 8000h, record flag 8 (pierce), the offence * 4 less a
    /// quarter plus power formula for physical and ether records alike, and a failed cast doubled.</summary>
    public bool FootPhysicalRebalanced { get; init; }

    /// <summary>80097348..800973d0 with its cave 8009b3c0: the rebalanced power mode 2 twentieth (80096fbc).</summary>
    public bool OffencePowerModeTwoRebalanced { get; init; }

    /// <summary>80097660..80097730 (80097610's defence terms) with the caves 80083154 and 80095c2c.</summary>
    public FootDefenceRule FootDefence { get; init; }

    public static BattleProgramVariants Read(BattleOverlayTables overlay)
    {
        if (overlay.IsJapanese) return Retail;
        return new()
        {
            GearRecordRiderFirst = Site(overlay, [],
                new("62faca8ad08dbb07210c212fac0f8498554e62df9f8693f55aaf2de2a64f5095", 0x8009c3f8, 0x8009c410),
                new("e1d74e0a8e1bc855a383ae26fe62e933d484de02701315d3e560c6f59e09118f", 0x8009c3f8, 0x8009c410)) == 1,
            GearEtherAmplifierHalvedWhenDown = Site(overlay, [],
                new("6dc4adf824bf81761bfa759820c3c2900c5d73a32cca9a36918e5beca010ede4", 0x8009d978, 0x8009d9d0),
                new("da20bd3d5373405b5b46c7ff31ab945b29c543c4fc1ed319501fbafce147c0df", 0x8009d978, 0x8009d9d0)) == 1,
            GearPhysicalRebalanced = Site(overlay, [0x8009d310],
                new("7dde0d7606da7aab390eb83e3710508409c9ce1cc17aabc8db13820f970c0586", 0x8009cbc4, 0x8009d354),
                new("105d92d66540cefef4074a90a981c13f8591f24ac84d8b22dce5673b26504859", 0x8009cbc4, 0x8009d354)) == 1,
            GearEtherDefenceBoost = Site(overlay, [],
                new("ecedbc54b6b2a24bb2fd4185c854c8a4ae6987eff7c91925312df10e0b1b1d6e", 0x8009dae0, 0x8009dae4),
                new("6c48cfc1d30320c5954e107cd3bd5ba345778fb9410dba136b5546eef1542f1a", 0x8009dae0, 0x8009dae4)) == 1 ? 0x80 : 0x20,
            FootPhysicalRebalanced = Site(overlay, [0x8009564c],
                new("c0677640f502c7a587d5b85458e9e4d4bb5b60afc721d72023a4be63ee2ce86e", 0x80094eec, 0x80095690),
                new("36b1ef14d4f1415f4710dd0b632cbfa4af846d4a3a524266274c6fb97216005b", 0x80094eec, 0x80095690)) == 1,
            OffencePowerModeTwoRebalanced = Site(overlay, [],
                new("2f9867a9294693589f865852ce690ce0df6aa45159b55c6cf42c5f54e9c52fc5", 0x80097348, 0x800973d0),
                new("6362a17f840fd036942aa691f6ee8170d731e31d6b6644a654eaffa435a36548", 0x80097348, 0x800973d0, 0x8009b3c0, 0x8009b3dc)) == 1,
            FootDefence = (FootDefenceRule)Site(overlay, [],
                new("d3a06e39f162b16b6506221a3ba4c07aa51a387ff737dad3e2ec807768c5ea30", 0x80097660, 0x80097730),
                new("1d5992f64b0dc6a6d159e783e3ec38e9fee10e628ac025fa790069572f63ffaf", 0x80097660, 0x80097730),
                new("e35702589400c3893cf2875cbfeb338903bef945701aa298153ab767724fe07a", 0x80097660, 0x80097730, 0x80083154, 0x8008317c, 0x80095c2c, 0x80095cb4)),
        };
    }

    /// <summary>One version of a site: the SHA-256 of the words of its ranges (start / end pairs: the routine and the
    /// patch's caves it jumps to).</summary>
    private sealed record Routine(string Hash, params uint[] Ranges);

    /// <summary>The index of the routine whose words the overlay holds; any other words are an unported rewrite.</summary>
    private static int Site(BattleOverlayTables overlay, uint[] excluded, params Routine[] routines)
    {
        for (int index = 0; index < routines.Length; index++)
        {
            var ranges = routines[index].Ranges;
            var words = new List<byte>();
            for (int range = 0; range < ranges.Length; range += 2)
            {
                uint start = ranges[range], end = ranges[range + 1];
                var span = overlay.Bytes(start, (int)(end - start)).ToArray();
                foreach (uint address in excluded) if (address >= start && address < end) span.AsSpan((int)(address - start), 4).Clear();
                words.AddRange(span);
            }
            if (Convert.ToHexStringLower(SHA256.HashData(words.ToArray())) == routines[index].Hash) return index;
        }
        throw new InvalidDataException($"The battle program at {routines[0].Ranges[0]:x8} holds a rewrite the battle rules do not port.");
    }
}

/// <summary>80097610's defence byte rule: retail (+84h|+86h bit 100h raises it by half), the bug-fix patch's Def Up (bit
/// 4000h, 80097718), or the rebalanced factor (80095c2c) and the Gear armour halving (80083154).</summary>
public enum FootDefenceRule { Retail, DefenceUpFixed, Rebalanced }
