// SPDX-License-Identifier: AGPL-3.0-only
using System;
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

    public static BattleProgramVariants Read(BattleOverlayTables overlay)
    {
        if (overlay.IsJapanese) return Retail;
        return new()
        {
            GearRecordRiderFirst = Site(overlay, 0x8009c3f8, 0x8009c410,
                "62faca8ad08dbb07210c212fac0f8498554e62df9f8693f55aaf2de2a64f5095", "e1d74e0a8e1bc855a383ae26fe62e933d484de02701315d3e560c6f59e09118f"),
            GearEtherAmplifierHalvedWhenDown = Site(overlay, 0x8009d978, 0x8009d9d0,
                "6dc4adf824bf81761bfa759820c3c2900c5d73a32cca9a36918e5beca010ede4", "da20bd3d5373405b5b46c7ff31ab945b29c543c4fc1ed319501fbafce147c0df"),
            GearPhysicalRebalanced = Site(overlay, 0x8009cbc4, 0x8009d354,
                "7dde0d7606da7aab390eb83e3710508409c9ce1cc17aabc8db13820f970c0586", "105d92d66540cefef4074a90a981c13f8591f24ac84d8b22dce5673b26504859", 0x8009d310),
            GearEtherDefenceBoost = Site(overlay, 0x8009dae0, 0x8009dae4,
                "ecedbc54b6b2a24bb2fd4185c854c8a4ae6987eff7c91925312df10e0b1b1d6e", "6c48cfc1d30320c5954e107cd3bd5ba345778fb9410dba136b5546eef1542f1a") ? 0x80 : 0x20,
        };
    }

    /// <summary>True for the patch's routine, false for retail's; any other words are an unported rewrite.</summary>
    private static bool Site(BattleOverlayTables overlay, uint start, uint end, string retail, string patched, params uint[] excluded)
    {
        var words = overlay.Bytes(start, (int)(end - start)).ToArray();
        foreach (uint address in excluded) words.AsSpan((int)(address - start), 4).Clear();
        string hash = Convert.ToHexStringLower(SHA256.HashData(words));
        if (hash == retail) return false;
        if (hash == patched) return true;
        throw new InvalidDataException($"The battle program at {start:x8}..{end:x8} holds a rewrite the battle rules do not port.");
    }
}
