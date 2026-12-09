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

    /// <summary>800965ec..80096714 with the caves 80095cdc..80095d48 (80096494, the element modifier): the rebalanced
    /// defence factor of an elemental attack.</summary>
    public bool ElementDefenceRebalanced { get; init; }

    /// <summary>8009962c..80099794 (800995a0, the status timer slot of a group and mask): the rebalanced mapping.</summary>
    public bool StatusTimersRebalanced { get; init; }

    /// <summary>80096888 (80096834, the Ether cast roll): the rebalanced branch marks the cast failed when the roll is below
    /// the caster's Ether plus the record's bonus.</summary>
    public bool EtherCastRollInverted { get; init; }

    /// <summary>The on-foot post-hit steps: 8009452c..80094590 (the dispatcher), 800958d8..80095c2c (the status, status-clear
    /// and weapon routines), the cave 80095cb4 and the result-kind table 800c3494..800c34b0. Rebalanced: the weapon status
    /// then, outside a Combo, flag 4000h / 4 / 80h; kind 2 at 800959b0 (flags 480h, duration +12h), kind 5 moved.</summary>
    public bool FootEffectsRebalanced { get; init; }

    /// <summary>8009b46c..8009b680 (command loadout 7's danger and critical boost): rebalanced chances 25 / 100.</summary>
    public bool DangerCriticalRebalanced { get; init; }

    /// <summary>8009b684..8009bac4 with its jump table 80070478: the condition notice of a status (rebalanced: 0/40h, 2/800h).</summary>
    public bool StatusNoticesRebalanced { get; init; }

    /// <summary>8009c610..8009c638 (8009c4b4): the Hyper gauge gain of a Gear attack record (rebalanced: index * 2).</summary>
    public bool HyperGaugeRebalanced { get; init; }

    /// <summary>80098a88 (battle start 8009892c): Weltall's +74h power attribute before progress bbh (rebalanced: 16, not 10).</summary>
    public bool WeltallPowerRebalanced { get; init; }

    /// <summary>8007a854 (enemy AI command 01): the operand byte stored into 800c2048 (0 none, 3 bug-fix, 4 rebalanced).</summary>
    public int AiCameraSkipOperand { get; init; }
    /// <summary>800acbd0..800acbdc and 800adbf4..800adc94: Gear opcodes 3f / 68 clear and honour 800c2048.</summary>
    public bool GearVmCameraSkip { get; init; }

    /// <summary>80081538 (on-foot Defend): the rebalanced program calls 8009b3ac, which sets +2e3h (bank the turn's AP)
    /// before the guard. The bug-fix program holds the cave but still calls 8009aa44.</summary>
    public bool DefendBanksAp { get; init; }

    /// <summary>80075e4c..80075e90 with 8009cc08: the idle gauge's booster colour also reads a mounted Gear's +82h.</summary>
    public bool GaugeReadsGearStatus { get; init; }

    /// <summary>800830fc..800831c4 (Booster command): the rebalanced Booster is Gear +82h bit 8000h alone.</summary>
    public bool BoosterCommandStatus82 { get; init; }
    /// <summary>8009a5f4..8009a638: the empty tank clears, and the panel lamp reads, Gear +82h bit 8000h.</summary>
    public bool BoosterLampStatus82 { get; init; }
    /// <summary>8009aeb4..8009aef0 with 8009cbc4..8009cc08: the turn-end fuel of Gear +82h and the generator bits 1/2/4.</summary>
    public bool BoosterFuelStatus82 { get; init; }
    /// <summary>80071770: the readiness double step reads the entity's Gear +82h in place of +84h.</summary>
    public bool ReadinessBoosterStatus82 { get; init; }

    /// <summary>8009a384 (the Charge amount): Gear +57h times 10 instead of the first record's fuel (both patched programs).</summary>
    public bool ChargeFuelTen { get; init; }

    /// <summary>80094390..800943a8 with 8009b368: Billy's records 4 and 5 take the equipped ammunition's element (both patched programs).</summary>
    public bool AmmunitionElement { get; init; }

    /// <summary>80097f5c..80098044: the party setup adds record +20h..+24h (the Drives) to attack, defence, agility, ether and ether defence.</summary>
    public bool NewDrives { get; init; }

    /// <summary>8009abb0 / 8009ace8 (8009ab38, 8009ac48): the Def Up descriptor rewrite covers command loadout 3's records.</summary>
    public bool DefUpDescriptors { get; init; }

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
            ElementDefenceRebalanced = Site(overlay, [],
                new("f837efffeb11e6c1f7ece02725ae7006e17797acf2a1b754e585b808266b96fc", 0x800965ec, 0x80096714),
                new("108bb908ce77abbf8f20d9fca7083e53af84677fcfee28fde2961e16eb039358", 0x800965ec, 0x80096714, 0x80095cdc, 0x80095d48)) == 1,
            StatusTimersRebalanced = Site(overlay, [],
                new("5ad6b02f7dc89c80458d7a0fe2145cace01434830ad6f0065b6f56fa763a7973", 0x8009962c, 0x80099794),
                new("270e4e3dc709d110742f4c839aa54a64219067e5ffe678ba100d400b099b7274", 0x8009962c, 0x80099794)) == 1,
            EtherCastRollInverted = Site(overlay, [],
                new("7da6741d6494912842016913e312668d88d8ead515f9a26ceb19117ef1944fb1", 0x80096888, 0x8009688c),
                new("64a7a339ccc17728d711fa06e0d553500f217c0c8a36f50f511eac5ad1cc9a68", 0x80096888, 0x8009688c)) == 1,
            FootEffectsRebalanced = Site(overlay, [],
                new("ff113dd50a5a199dbac90d49a1994bddca7b2af863e76ba433b271feb58523cd", 0x8009452c, 0x80094590, 0x800958d8, 0x80095c2c, 0x800c3494, 0x800c34b0),
                new("d622c7e4b5d38d7a0e9e601cc9ab909340cbac8f5cccb7a4fd340a19fdb1f8d4", 0x8009452c, 0x80094590, 0x800958d8, 0x80095c2c, 0x80095cb4, 0x80095cdc, 0x800c3494, 0x800c34b0)) == 1,
            DangerCriticalRebalanced = Site(overlay, [],
                new("55be53bca6f74a9fb713cd7f7be26b5eb7014062a8010060d812a3e142df8a0a", 0x8009b46c, 0x8009b680),
                new("983bce3c16d3bb85cff399470cdf587af49dc172cba2ddfc1dfc3b40044c9174", 0x8009b46c, 0x8009b680)) == 1,
            StatusNoticesRebalanced = Site(overlay, [],
                new("702665f18f899c51a9fd07559e7da466f143aaa086a43727f4f251ea768a0662", 0x8009b684, 0x8009bac4, 0x80070478, 0x800704a0),
                new("312273ebc8deecbcf5b5645aca5e7baedf606fc5010c3cd12afc02cb72939041", 0x8009b684, 0x8009bac4, 0x80070478, 0x800704a0)) == 1,
            HyperGaugeRebalanced = Site(overlay, [],
                new("b0feea01a12c9e79c8efb81695b633de3c8e2fd3ae1112dc2c6af7ba86825ade", 0x8009c610, 0x8009c638),
                new("951790a5d4a9c3dade952480e23ac00ff6077446190749decd357d9eca11ca39", 0x8009c610, 0x8009c638)) == 1,
            WeltallPowerRebalanced = Site(overlay, [],
                new("44389d84c934caf834bfdf4a87705386e7c7d6888f75f63f23996265e9616be4", 0x80098a88, 0x80098a8c),
                new("6d0591bc8703c941d2ec6ca8fa68f459a9cb415ea7f22a6f4ca34ace6deb1d16", 0x80098a88, 0x80098a8c)) == 1,
            AiCameraSkipOperand = Site(overlay, [],
                new("eed86377cf11a7cd5e3b2fb1346e2f343cceff9c6b4ccbb56207397dfc5f0d9a", 0x8007a854, 0x8007a868),
                new("06701a8907bfa44c86153edc25e96480805e29e582003ff4f164466be995d94b", 0x8007a854, 0x8007a868),
                new("a34f4f4b18d2d6c3a7e1500660d9cd77d8ff792bde56900dc07bf61b8d83474c", 0x8007a854, 0x8007a868)) switch { 1 => 3, 2 => 4, _ => 0 },
            GearVmCameraSkip = Site(overlay, [],
                new("e4ac97907d2632191ce27409d32eeafe07c68cc9708ea6599b76766b33619e56", 0x800acbd0, 0x800acbdc, 0x800adbf4, 0x800adc94),
                new("fefa78f847264e0138c87e0afa73adf69d0285886bced70bfc4da7deab9512c1", 0x800acbd0, 0x800acbdc, 0x800adbf4, 0x800adc94)) == 1,
            DefendBanksAp = Site(overlay, [],
                new("3858cc1ea36ee74af84943c11252691bd86c6c787eaec54a222a24c5167b0a1a", 0x80081538, 0x8008153c, 0x8009b3ac, 0x8009b3c0),
                new("af999ebc564aaed361e87dadaeb7e38c73dd06a1175fca7c15821c4dc14bc9dd", 0x80081538, 0x8008153c, 0x8009b3ac, 0x8009b3c0),
                new("f5edaffdf40f04fc6e0e58e9949715b4767927ea7b4bb9376d732ddb8c30aaf9", 0x80081538, 0x8008153c, 0x8009b3ac, 0x8009b3c0)) == 2,
            GaugeReadsGearStatus = Site(overlay, [],
                new("ebff8a859f8a2f55be5ff6bf021e24e19c3130ffaa8e001b2c83215256af1ad3", 0x80075e4c, 0x80075e90, 0x8009cc08, 0x8009cc1c),
                new("3b5c0d0ec7f6ee6d8637a397aa81dc973cb80dd27406edcba705d36b82b73586", 0x80075e4c, 0x80075e90, 0x8009cc08, 0x8009cc1c)) == 1,
            BoosterCommandStatus82 = Site(overlay, [],
                new("9b1edd9a8db7befecb296bb1ad9713633b07fa8ec922c55acc648ebb70b312ae", 0x800830fc, 0x800831c4),
                new("2e882a42316828b46a97dd9d590238211315c246588ac9af0f69a9024a747ae5", 0x800830fc, 0x800831c4)) == 1,
            BoosterLampStatus82 = Site(overlay, [],
                new("9b9f4a95d73e580786b85a7b2bd088bdeca596c5428a85d8c342929a6f5f5977", 0x8009a5f4, 0x8009a638),
                new("dc0b16017a473690fc85f3876db0d4185f47dfef59d961860630b2d6677ed677", 0x8009a5f4, 0x8009a638)) == 1,
            BoosterFuelStatus82 = Site(overlay, [],
                new("1a9b262a8a801074b47c7922ff2fce9312fa44e7694803b10b6b440c05ed8589", 0x8009aeb4, 0x8009aef0, 0x8009cbc4, 0x8009cc08),
                new("7acf3df296f05fa9d85b8d672e699818e951f4f4bad8c9ef71fee5151acf81a1", 0x8009aeb4, 0x8009aef0, 0x8009cbc4, 0x8009cc08)) == 1,
            ReadinessBoosterStatus82 = Site(overlay, [],
                new("f5f3b806f3fe487aa8533ddebe9fd0cb0237e0a8c8793b2a29a6136a27eb9016", 0x80071770, 0x80071774),
                new("ac40109569f707f367fc8bf1e74303faed5b44a6fec5de06741c203d4f48a6af", 0x80071770, 0x80071774)) == 1,
            ChargeFuelTen = Site(overlay, [],
                new("26799813dc39fe7c666a31040da74ceb5d71cdfee02e5ccd6a09d19b73ab4975", 0x8009a384, 0x8009a388),
                new("ca48eefef42bffd26d1bf83db7d3bb3a784bccabd7e848f0e8b79883be5b1a98", 0x8009a384, 0x8009a388)) == 1,
            AmmunitionElement = Site(overlay, [],
                new("5226b404df5bf059f309ae58f86325ef21e24b2ef4d6006660bd1fee1610261f", 0x80094390, 0x800943a8, 0x8009b368, 0x8009b3ac),
                new("b2f5cccdb281b2062a7a47e2d010b7e5b70f6cddf0ef173437ea4966992cff5c", 0x80094390, 0x800943a8, 0x8009b368, 0x8009b3ac)) == 1,
            NewDrives = Site(overlay, [],
                new("4add6f5108df8257ead94fb47fc65a130f9d9a80ebdcd912bea21439e4bb79fb", 0x80097f5c, 0x80098044),
                new("90f2c293f91c40204f64f18de05a5dd9f1e387adf71533de1d1fe3144c19812e", 0x80097f5c, 0x80098044)) == 1,
            DefUpDescriptors = Site(overlay, [],
                new("a4d157d8c943eed59995df932f5d7da69e6e4bc723116bfc6215c41729f9cc6f", 0x8009abb0, 0x8009ac04, 0x8009ace8, 0x8009ad4c),
                new("84898a1585620e89dd4c45f9ba308766533ae86a14f175fa4b727b4f4047ca59", 0x8009abb0, 0x8009ac04, 0x8009ace8, 0x8009ad4c)) == 1,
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
