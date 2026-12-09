// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;

namespace Xeno.Tests.Domain;

internal static class XenoDomainContracts
{
    public static void Main(string[] args)
    {
        if(args.FirstOrDefault(a=>a.StartsWith("--pw-check=",StringComparison.Ordinal)) is {} pwSpec) { PerfectWorksContracts.RunDiscCheck(pwSpec[11..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--pw-discs=",StringComparison.Ordinal)) is {} pwDiscs) { PerfectWorksContracts.RunInstalledCheck(pwDiscs[11..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--jp-check=",StringComparison.Ordinal)) is {} jpSpec) { JapaneseDiscContracts.RunDiscCheck(jpSpec[11..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--battle-driver-lifecycle=",StringComparison.Ordinal)) is {} driverImage) { KernelTaskCountContracts.RunDriver(driverImage[26..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--gear-tactics-policy=")) is {} tacticsImage) { GearPlayerPolicyContracts.RunTactics(tacticsImage[22..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--gear-charge-policy=")) is {} chargeImage) { GearPlayerPolicyContracts.RunCharge(chargeImage[21..],args.Contains("--expect-charge-cycle")); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--gear-shop-recalculation=")) is {} shopImage)
        { GearShopRecalculationContracts.Run(shopImage[26..],args.Single(a=>a.StartsWith("--gear-shop-derived-native="))[27..]); return; }
        if(args.FirstOrDefault(a=>a.StartsWith("--field-rig-no-write=")) is {} rigArgument)
        { using var rigDisc = new Xeno.Disc.XenoDisc(new Xeno.Disc.XenoDiscImage(rigArgument[21..])); FieldRigNoWriteContracts.Run(rigDisc,args.Single(a=>a.StartsWith("--rig-native="))[13..],args.FirstOrDefault(a=>a.StartsWith("--rig-stopped="))?[14..]); return; }
        string[] journals = args.Where(static item => item.StartsWith("--validate-input-journal=", StringComparison.Ordinal)).ToArray();
        if (journals.Length > 0)
        {
            try
            {
                foreach (string argument in journals)
                {
                    string path = argument[25..];
                    RouteBattlePlayer.InputJournal.ValidateFile(path);
                    Console.WriteLine("INPUT_JOURNAL_VALIDATED " + path);
                }
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                Console.Error.WriteLine("INPUT_JOURNAL_INVALID " + error.Message);
                Environment.ExitCode = 2;
            }
            return;
        }
        if(args.Contains("--sprite-sheet-wrap")){SpriteSheetWrapContracts.Run(args.FirstOrDefault(a=>a.StartsWith("--sprite-sheet-bank="))?[20..]);foreach(string file in args.Where(a=>a.StartsWith("--sprite-sheet-native=")))SpriteSheetWrapContracts.Native(file[22..]);return;}
        foreach(string arg in args.Where(static a=>a.StartsWith("--status-ether-cases="))) StatusEtherContracts.Run(arg[21..]);
        if(args.Contains("--foot-status-policy"))FootStatusPolicyContracts.Run(args.FirstOrDefault(static a=>a.StartsWith("--disc-image="))?[13..]??throw new ArgumentException("--foot-status-policy needs --disc-image"));
        if(args.Contains("--foot-guard-policy"))FootGuardPolicyContracts.Run(args.FirstOrDefault(static a=>a.StartsWith("--disc-image="))?[13..]??throw new ArgumentException("--foot-guard-policy needs --disc-image"));
        if(args.Contains("--foot-stat-admission"))FootStatAdmissionContracts.Run();
        if(args.Contains("--foot-input-edge"))FootInputEdgeContracts.Run(args.FirstOrDefault(static a=>a.StartsWith("--disc-image="))?[13..]??throw new ArgumentException("--foot-input-edge needs --disc-image"));
        if(args.Contains("--foot-resource-admission"))FootResourceAdmissionContracts.Run();
        foreach(string arg in args.Where(static a=>a.StartsWith("--ramsus-damage-export=")))
            RamsusDamageParity.Export(arg[23..],args.First(a=>a.StartsWith("--damage-card="))[14..],args.First(a=>a.StartsWith("--disc-image="))[13..]);
        if(args.Any(static a=>a.StartsWith("--progression-export="))){ProgressionData.Run(args);return;}
        if(args.Contains("--new-game-records")){LevelGrowthCases.NewGame(args.First(a=>a.StartsWith("--disc-image="))[13..]);return;}
        foreach(string arg in args.Where(static a=>a.StartsWith("--level-growth-cases=")))
            {LevelGrowthCases.Run(arg[21..],args.First(a=>a.StartsWith("--disc-image="))[13..],args.First(a=>a.StartsWith("--damage-card="))[14..]);return;}
        foreach(string arg in args.Where(static a=>a.StartsWith("--foot-damage-export=")))
            FootDamageParity.Export(arg[21..],args.First(a=>a.StartsWith("--damage-card="))[14..],args.First(a=>a.StartsWith("--disc-image="))[13..],args.First(a=>a.StartsWith("--damage-battle="))[16..],
                args.FirstOrDefault(a=>a.StartsWith("--damage-party="))?[15..]??"",args.FirstOrDefault(a=>a.StartsWith("--damage-enemy-records="))?[23..]??"");
        FootDamageComparisonContracts.Run();
        GearComponentEtherContracts.Run();
        EtherRecordContracts.Run();
        PerfectWorksMenuContracts.Run();
        GearEtherRepairContracts.Run();
        LoadoutSevenGearContracts.Run();
        KernelTaskCountContracts.Run();
        PlaybackRecordOwnerContracts.Run();
        FieldVariableAliasContracts.Run();
        FieldCallStackContracts.Run();
        FieldSpriteHoldContracts.Run();
        PerfectWorksContracts.Run();
        JapaneseDiscContracts.Run();
        const string gearMetadata = "--gear-result-metadata=";
        foreach (var argument in args.Where(static value => value.StartsWith(gearMetadata, StringComparison.Ordinal))) GearActionResultContracts.NativeMetadata(argument[gearMetadata.Length..]);
        const string gearActionResult = "--gear-action-result=";
        foreach (var argument in args.Where(static value => value.StartsWith(gearActionResult, StringComparison.Ordinal))) GearActionResultContracts.Run(argument[gearActionResult.Length..]);
        const string spriteHoldNative = "--field-sprite-hold-native=";
        foreach (var argument in args.Where(static value => value.StartsWith(spriteHoldNative, StringComparison.Ordinal))) FieldSpriteHoldContracts.Native(argument[spriteHoldNative.Length..]);
        const string callStackNative = "--field-call-stack-native=";
        foreach (string argument in args.Where(static item => item.StartsWith(callStackNative, StringComparison.Ordinal)))
            FieldCallStackContracts.Native(argument[callStackNative.Length..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--field-call-stack-native needs --disc-image=PATH."));
        foreach (string argument in args.Where(static item => item.StartsWith("--field-entrance-rows=", StringComparison.Ordinal)))
            FieldEntranceSourceContracts.Run(argument[22..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--field-entrance-rows needs --disc-image=PATH."));
        if (args.Contains("--surface-observer")) SurfaceObservationContracts.Run();
        FieldPartySpriteBankContracts.Run();
        if (args.Contains("--ability-party-contracts")) AbilityPartyContracts.Run(args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--ability-party-contracts needs --disc-image=PATH."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-bridge=", StringComparison.Ordinal)))
            WorldMapBridgeContracts.Run(argument[18..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--worldmap-bridge needs --disc-image=PATH."));
        if (args.Contains("--field-interaction")) FieldInteractionContracts.Run();
        foreach (string argument in args.Where(static item => item.StartsWith("--field-menu-ownership=", StringComparison.Ordinal)))
            FieldMenuOwnershipContracts.Run(argument[23..]);
        if (args.Contains("--field-box-talk")) FieldBoxTalkContracts.Run();
        if (args.Contains("--field-round-talk")) FieldRoundTalkContracts.Run(args.FirstOrDefault(a => a.StartsWith("--disc-image="))?[13..] ?? throw new ArgumentException("--field-round-talk needs --disc-image=PATH."));
        if (args.Contains("--worldmap-exit-admission")) WorldMapExitAdmissionContracts.Run(args.FirstOrDefault(a=>a.StartsWith("--disc-image="))?[13..] ?? throw new ArgumentException("--worldmap-exit-admission needs --disc-image=PATH."));
        if (args.Contains("--worldmap-heading")) WorldMapHeadingContracts.Run(args.FirstOrDefault(a=>a.StartsWith("--disc-image="))?[13..] ?? throw new ArgumentException("--worldmap-heading needs --disc-image=PATH."));
        if (args.Contains("--field-actor-avoidance")) FieldActorAvoidanceContracts.Run();
        if (args.Contains("--field-trigger-navigation")) FieldTriggerNavigationContracts.Run(args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..]);
        if (args.Contains("--field-crossing-admission")) FieldCrossingAdmissionContracts.Run(args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..]);
        if (args.Contains("--input-journal-contracts")) InputJournalContracts.Run();
        if (args.Contains("--battle-end-animation-contracts")) BattleEndAnimationContracts.Run(args.FirstOrDefault(static item=>item.StartsWith("--disc-image=",StringComparison.Ordinal))?[13..]??throw new ArgumentException("--battle-end-animation-contracts needs --disc-image=PATH."));
        if (args.Contains("--shop-medicine-player")) ShopPlayerContracts.Run(args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--shop-medicine-player needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--resident-pictures=", StringComparison.Ordinal)))
            ResidentPicturesContracts.Run(argument[20..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--resident-pictures needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--status-cases=", StringComparison.Ordinal))) StatusContracts.Run(argument[15..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-result-cases=", StringComparison.Ordinal))) BattlingContracts.Run(argument[24..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-math-cases=", StringComparison.Ordinal))) BattlingMathContracts.Run(argument[22..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-camera-cases=", StringComparison.Ordinal))) BattlingCameraContracts.Run(argument[24..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-fighter-cases=", StringComparison.Ordinal))) BattlingFighterContracts.Run(argument[25..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-opponent-cases=", StringComparison.Ordinal))) BattlingOpponentContracts.Run(argument[26..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-table-cases=", StringComparison.Ordinal)))
            BattlingTableContracts.Run(argument[23..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-table-cases needs --discs=<disc copy root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-menu-cases=", StringComparison.Ordinal)))
            BattlingMenuContracts.Run(argument[22..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-menu-cases needs --discs=<disc copy root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-script-cases=", StringComparison.Ordinal)))
            BattlingScriptContracts.Run(argument[24..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-script-cases needs --discs=<disc copy root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-draw-cases=", StringComparison.Ordinal)))
            BattlingDrawContracts.Run(argument[22..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-draw-cases needs --discs=<disc copy root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-flow=", StringComparison.Ordinal)))
            BattlingDrawContracts.Flow(argument[16..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-flow needs --discs=<disc copy root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battling-match-cases=", StringComparison.Ordinal)))
            BattlingMatchContracts.Run(argument[23..],args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault()??throw new ArgumentException("--battling-match-cases needs --discs=<disc copy root>: the Battling program is read from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--navigation-cases=", StringComparison.Ordinal))) NavigationContracts.Run(argument[19..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-menu=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[19..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, menu: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-items=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[20..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, items: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--ability-gear=", StringComparison.Ordinal)))
            AbilityGearContracts.Run(argument[15..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin");
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-drawn=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[20..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true);
        DiscBattleContracts.Trace = args.Contains("--battle-trace") || args.Contains("--battle-trace-steps");
        Xeno.Tests.BattleTrace.Steps = args.Contains("--battle-trace-steps");
        DiscBattleContracts.World = args.Where(static item => item.StartsWith("--battle-world=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault();
        foreach (string argument in args.Where(static item => item.StartsWith("--entry-capture-case=", StringComparison.Ordinal)))
            EntryCaptureContracts.Run(argument[21..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin");
        if (args.LastOrDefault(static item => item.StartsWith("--battle-entry=", StringComparison.Ordinal)) is { } entryMode) DiscBattleContracts.Entry = BattleEntryRegisters.Mode(int.Parse(entryMode[15..], System.Globalization.CultureInfo.InvariantCulture));
        // The route battle player's policy switches (--gear-tactics, --gear-heal-share, ...) and a frame budget for long fights.
        foreach (string argument in args) Xeno.Tests.RouteBattlePlayer.Option(argument);
        if (args.FirstOrDefault(static item => item.StartsWith("--disc-battle-dialogue-frames=", StringComparison.Ordinal)) is { } dialogueFrames) DiscBattleContracts.DialogueFrames = int.Parse(dialogueFrames[30..], System.Globalization.CultureInfo.InvariantCulture);
        if (args.FirstOrDefault(static item => item.StartsWith("--disc-battle-frames=", StringComparison.Ordinal)) is { } frames) DiscBattleContracts.Frames = int.Parse(frames[21..], System.Globalization.CultureInfo.InvariantCulture);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-ether=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[20..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, fight: true, ether: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-player=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[21..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, player: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--turn-end-popup=", StringComparison.Ordinal)))
            TurnEndPopupContracts.Run(argument[17..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin");
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-gear=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[19..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, gear: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle-fight=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[20..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin", drawn: true, fight: true);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-battle=", StringComparison.Ordinal)))
            DiscBattleContracts.Run(argument[14..], args.Where(static item => item.StartsWith("--battle-image=", StringComparison.Ordinal)).Select(static item => item[15..]).LastOrDefault() ?? "/home/virant/dev/wol/xeno/disc1.bin");
        MenuCatalogSource.Image = args.Where(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal)).Select(static item => item[13..]).LastOrDefault();
        if(args.Contains("--foot-ap-admission"))FootApAdmissionContracts.Run();
        foreach(string argument in args.Where(static item=>item.StartsWith("--foot-combo-input=",StringComparison.Ordinal)))
            FootComboInputContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-combo-input needs --disc-image=<disc1.bin>."),argument[19..]);
        if (args.Contains("--foot-combo-policy")) FootComboPolicyContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-combo-policy needs --disc-image=<disc1.bin>."));
        if (args.Contains("--foot-item-input")) FootItemInputContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-item-input needs --disc-image=<disc1.bin>."));
        if (args.Contains("--foot-revival-policy")) FootRevivalPolicyContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-revival-policy needs --disc-image=<disc1.bin>."));
        if (args.Contains("--foot-healing-policy")) FootHealingPolicyContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-healing-policy needs --disc-image=<disc1.bin>."));
        if (args.Contains("--foot-ether-policy")) FootEtherPolicyContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--foot-ether-policy needs --disc-image=<disc1.bin>."));
        if (args.Contains("--gear-player-policy")) GearPlayerPolicyContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--gear-player-policy needs --disc-image=<disc1.bin>."));
        if (args.Contains("--gear-service-player")) GearShopPlayerContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--gear-service-player needs --disc-image=<disc1.bin>."));
        if (args.Contains("--gear-shop-amplifier")) GearShopAmplifierContracts.Run(MenuCatalogSource.Image ?? throw new ArgumentException("--gear-shop-amplifier needs --disc-image=<disc1.bin>."));
        if (args.Contains("--shop-sale-player")) ShopPlayerContracts.RunSales(MenuCatalogSource.Image ?? throw new ArgumentException("--shop-sale-player needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--dump-menu-catalog=", StringComparison.Ordinal))) { MenuCatalogSource.Dump(argument[20..]); return; }
        string? discs = args.Where(static item => item.StartsWith("--discs=", StringComparison.Ordinal)).Select(static item => item[8..]).LastOrDefault();
        string? worldMapImage = args.Where(static item => item.StartsWith("--worldmap-image=", StringComparison.Ordinal)).Select(static item => item[17..]).LastOrDefault();
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-menus=", StringComparison.Ordinal))) DiscMenuContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--merchant-stock=", StringComparison.Ordinal))) MerchantStockDump.Run(args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--merchant-stock needs --disc-image=<disc1.bin>."), argument[17..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--disc-boundary-cases=", StringComparison.Ordinal))) DiscBoundaryContracts.Run(argument[22..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--disc-boundary-cases needs --disc-image=<disc.bin>."));
        // --save-record=SAVE.json:OUT (for the menu oracles): a route save earned by play as the save block the retail menu
        // programs read (8006d634, New Game's image with every typed field written over it).
        foreach (string argument in args.Where(static item => item.StartsWith("--save-record=", StringComparison.Ordinal))) MenuDrawContracts.SaveRecord(argument[14..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? "/home/virant/dev/wol/xeno/disc1.bin");
        foreach (string argument in args.Where(static item => item.StartsWith("--newgame-out=", StringComparison.Ordinal))) NewGameContracts.Run(argument[14..], worldMapImage == null ? discs : null, worldMapImage);
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-export=", StringComparison.Ordinal))) WorldMapDiscContracts.Run(argument[18..], worldMapImage == null ? discs : null, worldMapImage, args.Where(static item => item.StartsWith("--worldmap-disc=", StringComparison.Ordinal)).Select(static item => int.Parse(item[16..])).LastOrDefault(1));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-clouds=", StringComparison.Ordinal))) WorldMapCloudsContracts.Run(argument[18..], discs ?? throw new ArgumentException("--worldmap-clouds needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-sky=", StringComparison.Ordinal))) WorldMapSkyContracts.Run(argument[15..], discs ?? throw new ArgumentException("--worldmap-clouds needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-sea=", StringComparison.Ordinal))) WorldMapSeaContracts.Run(argument[15..], discs ?? throw new ArgumentException("--worldmap-sea needs --discs=<installed disc root>: the map is decoded from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-cutscene-setups=", StringComparison.Ordinal))) WorldMapCutsceneContracts.SetUps(argument[27..], discs ?? throw new ArgumentException("--worldmap-cutscene-setups needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-playable-effects=", StringComparison.Ordinal))) WorldMapCutsceneContracts.Playable(argument[28..], discs ?? throw new ArgumentException("--worldmap-playable-effects needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-surface=", StringComparison.Ordinal))) WorldMapCutsceneContracts.Surface(argument[19..], discs ?? throw new ArgumentException("--worldmap-surface needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-trees=", StringComparison.Ordinal))) WorldMapTreesContracts.Run(argument[17..], discs ?? throw new ArgumentException("--worldmap-trees needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-terrain=", StringComparison.Ordinal))) WorldMapTerrainContracts.Run(argument[19..], discs ?? throw new ArgumentException("--worldmap-trees needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-sea-objects=", StringComparison.Ordinal))) WorldMapSeaObjectsContracts.Run(argument[23..], discs ?? throw new ArgumentException("--worldmap-sea-objects needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-fader=", StringComparison.Ordinal))) WorldMapFaderContracts.Run(argument[17..], discs ?? throw new ArgumentException("--worldmap-fader needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-shadows=", StringComparison.Ordinal))) WorldMapShadowsContracts.Run(argument[19..], discs ?? throw new ArgumentException("--worldmap-shadows needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-cutscenes=", StringComparison.Ordinal))) WorldMapCutsceneContracts.Run(argument[21..], discs ?? throw new ArgumentException("--worldmap-cutscenes needs --discs=<installed disc root>: the program is read from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-gears=", StringComparison.Ordinal))) WorldMapGearContracts.Run(argument[17..], discs ?? throw new ArgumentException("--worldmap-gears needs --discs=<installed disc root>: the map is decoded from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--map-menu-cases=", StringComparison.Ordinal))) WorldMapMenuContracts.Run(argument[17..], discs ?? throw new ArgumentException("--map-menu-cases needs --discs=<installed disc root>: the map is decoded from the disc files."));
        if (args.Contains("--worldmap-cylinder-reach")) WorldMapCylinderReachContracts.Run(discs ?? throw new ArgumentException("--worldmap-cylinder-reach needs --discs=<installed disc root>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-landmark-cull=", StringComparison.Ordinal))) WorldMapLandmarkCullContracts.Run(argument[25..], discs ?? throw new ArgumentException("--worldmap-landmark-cull needs --discs=<installed disc root>: the map is decoded from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-ship-sequences=", StringComparison.Ordinal))) WorldMapShipSequenceContracts.Run(argument[26..], discs ?? throw new ArgumentException("--worldmap-ship-sequences needs --discs=<installed disc root>: the map is decoded from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--worldmap-control-cases=", StringComparison.Ordinal))) WorldMapControlContracts.Run(argument[25..], discs ?? throw new ArgumentException("--worldmap-control-cases needs --discs=<installed disc root>: the map is decoded from the disc files."));
        foreach (string argument in args.Where(static item => item.StartsWith("--damage-application-cases=", StringComparison.Ordinal))) DamageContracts.Run(argument[27..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--entry-cases=", StringComparison.Ordinal))) EntryContracts.Run(argument[14..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--item-menu-cases=", StringComparison.Ordinal))) ItemMenuContracts.Run(argument[18..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--shop-cases=", StringComparison.Ordinal))) ShopSourceContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--turn-cases=", StringComparison.Ordinal))) TurnSourceContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--reaction-encounter=", StringComparison.Ordinal))) ReactionContracts.RunEncounter(argument[21..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--reaction-ends-encounter=", StringComparison.Ordinal))) ReactionContracts.RunEndingEncounter(argument[26..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--encounters=", StringComparison.Ordinal))) EncounterContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--escape-cases=", StringComparison.Ordinal))) EscapeContracts.Run(argument[15..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--damage-cases=", StringComparison.Ordinal))) { using var cases=JsonDocument.Parse(File.ReadAllText(argument[15..]));Xeno.Tests.DamageDisplayContracts.Run(cases.RootElement); }
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-cases=", StringComparison.Ordinal))) MenuContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-combat-cases=", StringComparison.Ordinal))) GearCombatContracts.Run(argument[20..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--foot-deathblow-cases=", StringComparison.Ordinal))) FootDeathblowContracts.Run(argument[23..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-simulation=", StringComparison.Ordinal))) GearCombatContracts.Simulate(argument[18..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-hud-cases=", StringComparison.Ordinal))) GearCombatContracts.RunHud(argument[17..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-fuel-line-cases=", StringComparison.Ordinal))) GearFuelLineContracts.Run(argument[23..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-special-option-cases=", StringComparison.Ordinal))) GearSpecialOptionContracts.Run(argument[28..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--party-window-cases=", StringComparison.Ordinal))) PartyWindowContracts.Run(argument[21..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-command-panel-cases=", StringComparison.Ordinal))) GearCommandPanelContracts.Run(argument[27..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-decoration-isolation=", StringComparison.Ordinal))) GearDecorationIsolationContracts.Run(argument[28..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--main-menu-cases=", StringComparison.Ordinal))) MainMenuContracts.Run(argument[18..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--main-menu-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--field-item-cases=", StringComparison.Ordinal))) FieldItemContracts.Run(argument[19..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--character-equipment-cases=", StringComparison.Ordinal))) CharacterEquipmentContracts.Run(argument[28..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-equip-cases=", StringComparison.Ordinal))) EquipContracts.Run(argument[19..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-ability-cases=", StringComparison.Ordinal))) AbilityMenuContracts.Run(argument[21..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-gear-cases=", StringComparison.Ordinal))) GearMenuContracts.Run(argument[18..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-panel-cases=", StringComparison.Ordinal))) MainMenuPanelContracts.Run(argument[19..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-file-cases=", StringComparison.Ordinal))) MainMenuFileContracts.Run(argument[18..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--debug-item-cases=", StringComparison.Ordinal))) DebugItemContracts.Run(argument[19..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--card-cases=", StringComparison.Ordinal))) MemoryCardContracts.Run(argument[13..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--card-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--battle-counter-cases=", StringComparison.Ordinal))) BattleCounterContracts.Run(argument[23..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--turn-kind-cases=", StringComparison.Ordinal))) TurnKindContracts.Run(argument[18..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--record-save-cases=", StringComparison.Ordinal))) RecordSaveContracts.Run(argument[20..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--record-save-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--shop-retail-cases=", StringComparison.Ordinal))) ShopRetailContracts.Run(argument[20..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--shop-retail-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--menu-draw-cases=", StringComparison.Ordinal))) MenuDrawContracts.Run(argument[18..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--menu-draw-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--gear-shop-retail-cases=", StringComparison.Ordinal))) GearShopRetailContracts.Run(argument[25..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..] ?? throw new ArgumentException("--gear-shop-retail-cases needs --disc-image=<disc1.bin>."));
        foreach (string argument in args.Where(static item => item.StartsWith("--item-cases=", StringComparison.Ordinal))) ItemContracts.Run(argument[13..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--marker-cases=", StringComparison.Ordinal))) TargetMarkerContracts.Run(argument[15..]);
        foreach (string argument in args.Where(static item => item.StartsWith("--dialogue-number-cases=", StringComparison.Ordinal))) Xeno.Tests.DialogueNumberContracts.Run(argument[24..]);
        foreach(string argument in args.Where(static item=>item.StartsWith("--field-sprite-page-native=",StringComparison.Ordinal)))
            FieldSpritePageContracts.Native(MenuCatalogSource.Image ?? throw new ArgumentException("--field-sprite-page-native needs --disc-image=<disc1.bin>."),argument[27..]);
        FieldSpritePageContracts.Run();
        WorldMapTravelContracts.Run();
        StatusRecordContracts.Run();
        Xeno.Tests.TextReplacementContracts.Run();
        foreach (string argument in args.Where(static item => item.StartsWith("--text-pack=", StringComparison.Ordinal))) Xeno.Tests.TextPackContracts.Run(argument[12..], args.FirstOrDefault(static item => item.StartsWith("--disc-image=", StringComparison.Ordinal))?[13..], args.FirstOrDefault(static item => item.StartsWith("--disc2-image=", StringComparison.Ordinal))?[14..]);
        ShopContracts.Run();
        var variables = new ScriptVariables(); variables.Write(0, 65535); variables.Write(2046, 0x8000);
        if (variables.Read(0, false) != 65535 || variables.Read(0, true) != -1 || variables.Read(2046, true) != -32768) throw new Exception("Script word reads lost their original signedness.");
        bool unalignedRejected = false; try { variables.Write(1, 7); } catch (ArgumentOutOfRangeException) { unalignedRejected = true; }
        if (!unalignedRejected || variables.Read(0, false) != 65535) throw new Exception("Unaligned script storage changed a source word.");
        long variableBytes = 0;
        for (int stage = 0; stage < 2; stage++)
        {
            variables.Write(1024, 64);
            long variableAllocated = GC.GetAllocatedBytesForCurrentThread();
            for (int index = 0; index < 10000; index++) variables.Write(1024, variables.Read(1024, false) + 1);
            variableBytes = GC.GetAllocatedBytesForCurrentThread() - variableAllocated;
        }
        if (variableBytes != 0 || variables.Read(1024, false) != 10064) throw new Exception($"Source script variables allocate or interpret a property path: {variableBytes} bytes, value={variables.Read(1024, false)}.");
        Console.WriteLine("XENO_TYPED_VARIABLES_PASS bytes=2048 runtime_bytes=0 signed_unsigned_views=1 unaligned_rejected=1");

        BattleContracts.Run();
        ReactionContracts.Run();
        BattleClosingContracts.Run();
        BattleChainContracts.Run();
        EscortContracts.Run();
        EnemyDecisionContracts.RunState();
        var world = new XenoWorld(); var fei = new CharacterState(0) { Hp = 100, MaxHp = 100 };
        world.Roster.AddInactive(fei); world.Roster.AddInactive(new(2)); world.Roster.SetActive(new[] { 0 });foreach(var fielded in world.Roster.Active)fielded.Available=true;
        var battle = world.BeginBattle(); battle[3].SetEnemy(new(20) { Hp = 40, MaxHp = 100 });
        var executor = new CommandExecutor<XenoWorld, CombatCommand>(new XenogearsCombatRules());
        var apply = new CombatCommand(CombatOperation.ApplyDamage);
        battle.Damage[0] = new() { Type = 0, Amount = 3 };
        if (!executor.ExecuteImmediate(world, apply).Succeeded || fei.Hp != 97 || !ReferenceEquals(world.Roster.Active[0], battle[0].Character)) throw new Exception("Battle has a second character database.");
        for (int i = 0; i < 32; i++) executor.ExecuteImmediate(world, apply);
        fei.Hp = 1000000; fei.Status7c = 0;
        // Measured twice, the second pass decides (as the idle-controller check above): the first pass may be where the runtime
        // tiers up the CoreLib methods the path calls (call-counting threshold after its 100 ms delay, whose timing depends on
        // what ran before, e.g. --disc-battle-drawn), runtime work that is not the damage application's.
        long bytes = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 10000; i++) { fei.Hp = 100; fei.Status7c = 0; executor.ExecuteImmediate(world, apply); }
            bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (bytes != 0 && pass == 0) Console.WriteLine($"XENO_DAMAGE_ALLOCATION_FIRST_PASS bytes={bytes}");
        }
        if (bytes != 0) throw new Exception("Damage application allocates: " + bytes);
        var oldTarget = battle[3]; world.EndBattle(); var nextBattle = world.BeginBattle();
        var stale = new CombatCommand(CombatOperation.Physical, nextBattle[0], oldTarget, Power: 5);
        if (executor.ExecuteImmediate(world, stale).Succeeded) throw new Exception("An old encounter actor was accepted.");
        world.EndBattle();
        if (!ReferenceEquals(world.Roster.Get(0), fei)) throw new Exception("Encounter exit replaced the campaign record.");
        Console.WriteLine($"XENO_TYPED_STATE_PASS damage_bytes={bytes} canonical_roster=1 stale_encounter_rejected=1");

        foreach (string file in args)
        {
            if(file=="--battle-end-animation-contracts")continue;
            if(file.StartsWith("--gear-equipment=",StringComparison.Ordinal)) { GearEquipmentContracts.Run(file[17..]);continue; }
            // Every other option was served above; a bare path is a readiness, result or damage fixture.
            if(file.StartsWith("--",StringComparison.Ordinal))continue;
            if(file.StartsWith("--dialogue-number-cases=",StringComparison.Ordinal) || file.StartsWith("--worldmap-control-cases=",StringComparison.Ordinal) || file.StartsWith("--worldmap-gears=",StringComparison.Ordinal) || file.StartsWith("--worldmap-playable-effects=",StringComparison.Ordinal) || file.StartsWith("--worldmap-cutscenes=",StringComparison.Ordinal) || file.StartsWith("--worldmap-surface=",StringComparison.Ordinal) || file.StartsWith("--worldmap-cutscene-setups=",StringComparison.Ordinal) || file.StartsWith("--worldmap-sea=",StringComparison.Ordinal) || file.StartsWith("--worldmap-sea-objects=",StringComparison.Ordinal) || file.StartsWith("--worldmap-shadows=",StringComparison.Ordinal) || file.StartsWith("--worldmap-fader=",StringComparison.Ordinal) || file.StartsWith("--worldmap-clouds=",StringComparison.Ordinal) || file.StartsWith("--worldmap-trees=",StringComparison.Ordinal) || file.StartsWith("--worldmap-terrain=",StringComparison.Ordinal) || file.StartsWith("--worldmap-landmark-cull=",StringComparison.Ordinal) || file.StartsWith("--worldmap-sky=",StringComparison.Ordinal) || file.StartsWith("--discs=",StringComparison.Ordinal) || file.StartsWith("--worldmap-export=",StringComparison.Ordinal) || file.StartsWith("--worldmap-image=",StringComparison.Ordinal) || file.StartsWith("--worldmap-disc=",StringComparison.Ordinal) || file.StartsWith("--newgame-out=",StringComparison.Ordinal) || file.StartsWith("--disc-menus=",StringComparison.Ordinal) || file.StartsWith("--shop-retail-cases=",StringComparison.Ordinal) || file.StartsWith("--card-cases=",StringComparison.Ordinal) || file.StartsWith("--record-save-cases=",StringComparison.Ordinal) || file.StartsWith("--battle-counter-cases=",StringComparison.Ordinal) || file.StartsWith("--turn-kind-cases=",StringComparison.Ordinal) || file.StartsWith("--gear-shop-retail-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-draw-cases=",StringComparison.Ordinal) || file.StartsWith("--disc-image=",StringComparison.Ordinal) || file.StartsWith("--save-record=",StringComparison.Ordinal))continue;
            if(file.StartsWith("--gear-decoration-isolation=",StringComparison.Ordinal) || file.StartsWith("--map-menu-cases=",StringComparison.Ordinal))continue;
            if(file.StartsWith("--disc-battle=",StringComparison.Ordinal) || file.StartsWith("--disc-battle-fight=",StringComparison.Ordinal) || file.StartsWith("--disc-battle-gear=",StringComparison.Ordinal) || file.StartsWith("--turn-end-popup=",StringComparison.Ordinal) || file.StartsWith("--disc-battle-player=",StringComparison.Ordinal) || file.StartsWith("--disc-battle-ether=",StringComparison.Ordinal) || file.StartsWith("--battle-world=",StringComparison.Ordinal) || file.StartsWith("--disc-battle-drawn=",StringComparison.Ordinal) || file.StartsWith("--battle-image=",StringComparison.Ordinal) || file.StartsWith("--ability-gear=",StringComparison.Ordinal))continue;
            if(file.StartsWith("--reaction-encounter=",StringComparison.Ordinal) || file.StartsWith("--reaction-ends-encounter=",StringComparison.Ordinal))continue;
            if(file.StartsWith("--main-menu-cases=",StringComparison.Ordinal) || file.StartsWith("--field-item-cases=",StringComparison.Ordinal) || file.StartsWith("--character-equipment-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-equip-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-ability-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-gear-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-panel-cases=",StringComparison.Ordinal) || file.StartsWith("--menu-file-cases=",StringComparison.Ordinal) || file.StartsWith("--debug-item-cases=",StringComparison.Ordinal))continue;
            if (file.StartsWith("--battling-result-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-math-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-fighter-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-camera-cases=", StringComparison.Ordinal) || file.StartsWith("--turn-cases=", StringComparison.Ordinal) || file.StartsWith("--shop-cases=", StringComparison.Ordinal) || file.StartsWith("--angle-cases=", StringComparison.Ordinal) || file.StartsWith("--angle-step-cases=", StringComparison.Ordinal) || file.StartsWith("--item-menu-cases=", StringComparison.Ordinal) || file.StartsWith("--entry-cases=", StringComparison.Ordinal) || file.StartsWith("--damage-application-cases=", StringComparison.Ordinal) || file.StartsWith("--navigation-cases=", StringComparison.Ordinal) || file.StartsWith("--status-cases=", StringComparison.Ordinal) || file.StartsWith("--marker-cases=", StringComparison.Ordinal) || file.StartsWith("--item-cases=", StringComparison.Ordinal) || file.StartsWith("--menu-cases=", StringComparison.Ordinal) || file.StartsWith("--gear-combat-cases=", StringComparison.Ordinal) || file.StartsWith("--gear-simulation=", StringComparison.Ordinal) || file.StartsWith("--gear-hud-cases=", StringComparison.Ordinal) || file.StartsWith("--damage-cases=", StringComparison.Ordinal) || file.StartsWith("--escape-cases=", StringComparison.Ordinal) || file.StartsWith("--encounters=", StringComparison.Ordinal) || file.StartsWith("--enemy-cases=", StringComparison.Ordinal) || file.StartsWith("--gear-fuel-line-cases=", StringComparison.Ordinal) || file.StartsWith("--gear-special-option-cases=", StringComparison.Ordinal) || file.StartsWith("--party-window-cases=", StringComparison.Ordinal) || file.StartsWith("--gear-command-panel-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-match-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-draw-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-flow=", StringComparison.Ordinal) || file.StartsWith("--battling-script-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-table-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-menu-cases=", StringComparison.Ordinal) || file.StartsWith("--battling-opponent-cases=", StringComparison.Ordinal)) continue;
            if (Path.GetFileName(file).StartsWith("readiness", StringComparison.Ordinal)) { ReadinessContracts.Run(file); continue; }
            if (Path.GetFileName(file).StartsWith("result", StringComparison.Ordinal)) { RewardContracts.Run(file); continue; }
            using var fixture = JsonDocument.Parse(File.ReadAllText(file)); int cases = 0, assertions = 0; long physicalBytes=0;
            foreach (var test in fixture.RootElement.GetProperty("cases").EnumerateArray())
            {
                var input = test.GetProperty("world"); var sourceBattle = input.GetProperty("battle");
                var state = new XenoWorld { RandomSeed = input.GetProperty("random_seed").GetUInt32() };
                var encounter = state.BeginBattle();
                foreach (var entry in input.GetProperty("battle_slots").EnumerateObject())
                {
                    int slot = int.Parse(entry.Name); if (slot >= BattleState.SlotCount) continue;
                    var actor = new CharacterState(slot); var source = entry.Value;
                    // This is a test-fixture import boundary. Reflection never participates in game execution.
                    foreach (var field in source.EnumerateObject())
                    {
                        string name = string.Concat(field.Name.Split('_').Select(static word => char.ToUpperInvariant(word[0]) + word[1..]));
                        if (field.Name=="status_timers") { foreach (var timer in field.Value.EnumerateObject()) actor.StatusTimers[int.Parse(timer.Name)]=timer.Value.GetInt32(); continue; }
                        if (typeof(CharacterState).GetField(name) is { } target)
                            target.SetValue(actor, target.FieldType == typeof(long) ? (object)field.Value.GetInt64() : target.FieldType == typeof(uint) ? (object)field.Value.GetUInt32() : target.FieldType == typeof(bool) ? (object)field.Value.GetBoolean() : field.Value.GetInt32());
                        else if (typeof(CharacterState).GetProperty(name) is { CanWrite: true } property && property.PropertyType == typeof(int))
                            property.SetValue(actor, field.Value.GetInt32());
                    }
                    foreach(var gearField in source.EnumerateObject())
                    {
                        if(!gearField.Name.StartsWith("gear_",StringComparison.Ordinal))continue;
                        if(gearField.Name.StartsWith("gear_accessory_",StringComparison.Ordinal) && int.TryParse(gearField.Name[15..],out int gearAccessory)){actor.Gear.Accessories[gearAccessory]=gearField.Value.GetInt32();continue;}
                        if(gearField.Name.StartsWith("gear_status_duration_",StringComparison.Ordinal)){actor.Gear.StatusDurations[int.Parse(gearField.Name[21..])]=gearField.Value.GetInt32();continue;}
                        string gearName=string.Concat(gearField.Name[5..].Split('_').Select(static word=>char.ToUpperInvariant(word[0])+word[1..]));
                        if(typeof(GearState).GetField(gearName) is { FieldType: var type } gearMember && type==typeof(int)) gearMember.SetValue(actor.Gear,gearField.Value.GetInt32());
                        else if(typeof(GearState).GetProperty(gearName) is {CanWrite:true,PropertyType:var propertyType} gearProperty && propertyType==typeof(int))gearProperty.SetValue(actor.Gear,gearField.Value.GetInt32());
                    }
                    actor.Gear.Hp = source.GetProperty("gear_hp").GetInt64(); actor.Gear.MaxHp = source.GetProperty("gear_max_hp").GetInt64();
                    actor.Gear.Status7c = source.GetProperty("gear_status7c").GetInt32(); actor.Gear.Fuel = source.GetProperty("fuel").GetInt64(); actor.Gear.MaxFuel = source.GetProperty("max_fuel").GetInt64();
                    if (slot < 3) state.Roster.AddInactive(actor); else if (source.GetProperty("filled").GetBoolean()) encounter[slot].SetEnemy(actor);
                    encounter[slot].Hidden = source.GetProperty("hidden").GetBoolean();
                    if (source.TryGetProperty("gear_defence_loss", out var defenceLoss)) encounter[slot].GearDefenceLoss = defenceLoss.GetInt32();
                    encounter[slot].Row = source.GetProperty("row").GetInt32(); encounter[slot].Member = source.GetProperty("member").GetInt32();
                    var packet = sourceBattle.GetProperty("damage").GetProperty(entry.Name);
                    encounter.Damage[slot] = new() { Type = packet.GetProperty("type").GetInt32(), Amount = packet.GetProperty("amount").GetInt64() };
                }
                state.Roster.SetActive(new[] { 0, 1, 2 });foreach(var fielded in state.Roster.Active)fielded.Available=true;
                for (int slot = 0; slot < 3; slot++) encounter[slot].BindParty(slot);
                foreach (var row in input.GetProperty("battle_formations").EnumerateObject())
                    encounter.Formations[int.Parse(row.Name)] = new() { Count = row.Value.GetProperty("count").GetInt32(), MemberMask = row.Value.GetProperty("member_mask").GetInt32() };
                encounter.HealBaseStats = sourceBattle.GetProperty("heal_base_stats").GetBoolean();
                int attacker = sourceBattle.GetProperty("attack_actor").GetInt32(), targetSlot = sourceBattle.GetProperty("attack_target").GetInt32(), attackId = sourceBattle.GetProperty("attack_id").GetInt32();
                var catalog = fixture.RootElement.GetProperty("catalogs").GetProperty(test.GetProperty("catalog_id").GetString()!);
                bool physical = false, post = false;
                foreach (var flow in catalog.EnumerateArray())
                {
                    var id = flow.GetProperty("id").GetString();
                    string identity = $"battle.rules.physical.{attacker}.{targetSlot}.{attackId}";
                    int character = input.GetProperty("battle_slots").GetProperty(attacker.ToString()).TryGetProperty("character", out var characterId) ? characterId.GetInt32() : attacker;
                    if (id != identity && id != identity + ".character." + character) continue;
                    if (encounter[attacker].Character.CommandLoadout is 4 or 7) break;
                    var parameters = flow.GetProperty("parameters");
                    var command = new CombatCommand(parameters.TryGetProperty("operation",out var operation)?Enum.Parse<CombatOperation>(operation.GetString()!):CombatOperation.Physical, encounter[attacker], encounter[targetSlot], Accuracy:parameters.TryGetProperty("accuracy",out var accuracy)?accuracy.GetInt32():0, AccuracyMode:parameters.TryGetProperty("accuracy_mode",out var accuracyMode)?accuracyMode.GetInt32():0,StatSelector:parameters.TryGetProperty("stat_selector",out var statSelector)?statSelector.GetInt32():0, Power: parameters.GetProperty("power").GetInt32(), HitModifier: parameters.GetProperty("hit_modifier").GetInt32(), Party: parameters.GetProperty("party").GetBoolean(),AttackFlags:parameters.TryGetProperty("attack_flags",out var flags)?flags.GetInt32():0,PowerComponents:parameters.TryGetProperty("power_components",out var components)?components.GetInt32():0,PowerMode:parameters.TryGetProperty("power_mode",out var powerMode)?powerMode.GetInt32():0,DefenceMode:parameters.TryGetProperty("defence_mode",out var defenceMode)?defenceMode.GetInt32():0,Element:parameters.TryGetProperty("element",out var element)?element.GetInt32():0,Group:parameters.TryGetProperty("group",out var statusGroup)?statusGroup.GetInt32():0,Mask:parameters.TryGetProperty("resist_mask",out var resistMask)?resistMask.GetInt32():parameters.TryGetProperty("mask",out var statusMask)?statusMask.GetInt32():0);
                    long beforePhysical=GC.GetAllocatedBytesForCurrentThread();
                    var result = executor.ExecuteImmediate(state, command);physicalBytes+=GC.GetAllocatedBytesForCurrentThread()-beforePhysical; if (!result.Succeeded) throw new Exception(result.Error);
                    physical = true; break;
                }
                if (physical)
                {
                    foreach (var flow in catalog.EnumerateArray())
                    {
                        if (flow.GetProperty("id").GetString() != $"battle.rules.post.{attacker}.{targetSlot}.{attackId}") continue;
                        var parameters = flow.GetProperty("parameters");
                        var command = new CombatCommand(CombatOperation.PostAttack, encounter[attacker], encounter[targetSlot], Party: parameters.GetProperty("party").GetBoolean(), Distinct: parameters.GetProperty("distinct").GetBoolean(), AttackFlags: parameters.TryGetProperty("attack_flags", out var postFlags) ? postFlags.GetInt32() & 0x800 : 0, Group: parameters.TryGetProperty("group", out var postGroup) ? postGroup.GetInt32() : 0, Mask: parameters.TryGetProperty("mask", out var postMask) ? postMask.GetInt32() : 0);
                        var result = executor.ExecuteImmediate(state, command); if (!result.Succeeded) throw new Exception(result.Error);
                        post = true; break;
                    }
                    if (!executor.ExecuteImmediate(state, apply).Succeeded) throw new Exception("Damage application failed.");
                }
                foreach (var expected in test.GetProperty("expected").EnumerateArray())
                {
                    var path = expected.GetProperty("path"); string section = path[0].GetString()!; long actual;
                    if (section == "random_seed") actual = state.RandomSeed;
                    else if (section == "battle_slots")
                    {
                        var participant = encounter[int.Parse(path[1].GetString()!)];
                        if (path[2].GetString() == "gear_defence_loss") actual = participant.GearDefenceLoss;
                        else if (!participant.Filled) actual = input.GetProperty("battle_slots").GetProperty(path[1].GetString()!).GetProperty(path[2].GetString()!).GetInt64();
                        else
                        {
                            var actor = participant.Character;
                            actual = path[2].GetString() switch { "max_hp"=>actor.MaxHp,"gear_max_hp"=>actor.Gear.MaxHp,"gear_hp"=>actor.Gear.Hp, "hp" => actor.Hp, "status7c" => actor.Status7c, "status80" => actor.Status80,"status84"=>actor.Status84,"status88"=>actor.Status88,"status8c"=>actor.Status8c, "commands_enabled" => actor.CommandsEnabled, "kill_tracker" => actor.KillTracker,"gear_status7c"=>actor.Gear.Status7c,"gear_status80"=>actor.Gear.Status80,"gear_status82"=>actor.Gear.Status82,"gear_status84"=>actor.Gear.Status84,"gear_status86"=>actor.Gear.Status86,"stop_ticks"=>actor.StopTicks,"fuel"=>actor.Gear.Fuel,"status_timers"=>actor.StatusTimers[int.Parse(path[3].GetString()!)], _ => throw new Exception("Unhandled arithmetic assertion.") };
                        }
                    }
                    else if (section == "battle" && path[1].GetString() == "damage")
                    {
                        var packet = encounter.Damage[int.Parse(path[2].GetString()!)]; actual = path[3].GetString() == "type" ? packet.Type : packet.Amount;
                    }
                    else if(section=="battle" && path[1].GetString()=="recovery_mask")actual=encounter.RecoveryMask;
                    else continue; // Event lifecycle is verified by the shared scheduler contracts.
                    long value = expected.GetProperty("value").GetInt64();
                    if (actual != value) throw new Exception($"{test.GetProperty("name").GetString()} {path}: expected {value}, actual {actual}, physical={physical}, post={post}.");
                    assertions++;
                }
                cases++;
            }
            if(physicalBytes!=0)throw new Exception("Physical command allocated "+physicalBytes+" bytes.");
            Console.WriteLine($"XENO_TYPED_PHYSICAL_PASS cases={cases} assertions={assertions} runtime_bytes={physicalBytes} fixture={Path.GetFileName(file)}");
        }
    }
}

internal sealed class FieldLogicPresentation : Wol.Engine.Flow.IFlowPresentation<int>
{
    public void Present(in Wol.Engine.Flow.PresentationReceipt receipt, in int command) => throw new Exception("A pure original script unexpectedly presented a command.");
    public void Cancel(in Wol.Engine.Flow.PresentationReceipt receipt) => throw new Exception("A pure original script unexpectedly retained a presentation receipt.");
}
