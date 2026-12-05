// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;
namespace Xeno.Tests.Domain;

/// <summary>
/// The turn kinds played through a whole encounter (the --encounters fixture's mixed battle): Citan on foot with entity
/// +80h bit 2000h plays automatic turns (80080c94) the player never commands, each one input to a random combatant and
/// home again (80080b64); Fei in Weltall, named as the next actor (800d2dc0) while +80h bit 1000h is set, has her turns
/// skipped (800720f8). 8005941c counts the automatic turns that did not fall back to the guard and no skipped turn.
/// </summary>
internal static class TurnKindEncounterContracts
{
    public static void Run(JsonElement fixture,Xeno.Disc.XenoDisc disc)
    {
        if(!fixture.TryGetProperty("mixed_encounter",out var reference))return;
        var world=new XenoWorld();var characters=fixture.GetProperty("mixed_characters");
        var fei=CharacterState.ReadDisc(0,characters.GetProperty("0"));fei.Mounted=true;fei.Gear.Id=0;
        var citan=CharacterState.ReadDisc(2,characters.GetProperty("2"));citan.Gear.Id=3;
        world.Roster.AddInactive(fei);world.Roster.AddInactive(citan);world.Roster.SetActive(new[]{0,2});foreach(var fielded in world.Roster.Active)fielded.Available=true;
        foreach(var member in world.Roster.Active){member.Hp=member.MaxHp=9999;member.Gear.Hp=member.Gear.MaxHp=99999;}
        var encounter=DiscEncounterFixture.Load(world,disc,reference,new(new XenogearsCombatRules()),out var document);using var owned=document;var state=encounter.State;
        // No Gear call and no Ether: the automatic turn either attacks or (never for Citan's loadout 2) guards.
        citan.CommandsEnabled|=0x120;fei.Status80|=0x1000;
        long turn=-1;int automatic=0,skipped=0,counted=0,attacks=0,returns=0,allies=0,forced=0;bool previousAutomatic=false;long playback=0;
        // The AP display: 80080c94 draws neither the AP window (80085d34, from the approach 80087a38) nor the gauge (8007fbe0, only
        // the command phase's loop 800806e8) and leaves the AP bytes (+2d4h/+2d5h) and the stock (800d32a0, 80080a0c) alone.
        int stock=citan.ApStock,remaining=state.RemainingAp=0x5a;
        for(int tick=0;tick<40000 && state.Cycle.Stage!=TurnStage.Finished;tick++)
        {
            citan.Status80|=0x2000;fei.Status80|=0x1000;
            if(state.Cycle.Stage==TurnStage.Time && forced<3 && state.Timing.ForcedActor==0){fei.Status80|=0x1000;state.Timing.ForcedActor=1;forced++;}
            if(encounter.PlayerCanAct)throw new Exception($"The player was offered slot {state.Cycle.Slot}'s turn of kind {state.Cycle.Kind}.");
            var advanced=encounter.AdvanceTick();if(!advanced.Succeeded)throw new Exception(advanced.Error);
            if(state.Cycle.Requested!=turn && state.Cycle.Requested>0)
            {
                if(previousAutomatic && !state.Controls.Automatic.Guarded)counted++;
                turn=state.Cycle.Requested;previousAutomatic=false;
                if(state.Cycle.Slot==1){if(state.Cycle.Kind!=TurnKind.Automatic)throw new Exception("Citan's turn was not automatic.");automatic++;previousAutomatic=true;}
                if(state.Cycle.Slot==0){if(state.Cycle.Kind!=TurnKind.Skipped)throw new Exception("Fei's forced turn was not skipped.");skipped++;}
            }
            var drawing=state.Queue.Playback;
            if(drawing.AwaitingPlayback)
            {
                if(drawing.Requested==playback)throw new Exception("A drawing receipt was reused.");playback=drawing.Requested;
                if(state.Queue.Actor!.Slot==1)
                {
                    if(drawing.Current.Kind==BattleActionKind.Attack){attacks++;if(drawing.Current.Target<3)allies++;}
                    if(drawing.Current.Kind==BattleActionKind.Return)returns++;
                }
                if(state.Queue.Actor.Slot==0)throw new Exception("A skipped turn played an action.");
                if(!encounter.CompletePlayback(drawing.Requested))throw new Exception("The queue rejected its own receipt.");
            }
            if(automatic>=6 && skipped>=3 && state.Queue.Requested==state.Queue.Completed && state.Cycle.Completed==state.Cycle.Requested && state.Cycle.Slot!=1)break;
        }
        if(previousAutomatic && state.Cycle.Completed==state.Cycle.Requested && !state.Controls.Automatic.Guarded)counted++;
        if(automatic<3 || skipped<3 || attacks==0 || returns==0)throw new Exception($"Too few turn kinds were played: automatic={automatic} skipped={skipped} attacks={attacks} returns={returns}.");
        if(citan.ApStock!=stock || state.RemainingAp!=remaining)throw new Exception($"An automatic turn changed the AP stock ({stock} -> {citan.ApStock}) or the turn's AP ({remaining} -> {state.RemainingAp}).");
        if(world.BattleCounter!=counted)throw new Exception($"8005941c is {world.BattleCounter}; {counted} automatic turns played and {skipped} were skipped.");
        world.EndBattle();
        int boarded=GearCall(fixture,disc,characters);
        string followed=FollowUpTurns(disc,characters);
        Console.WriteLine($"XENO_TURN_KIND_ENCOUNTER_PASS gear_call_turn={boarded} automatic_turns={automatic} skipped_turns={skipped} attacks={attacks} ally_targets={allies} returns={returns} battle_counter={counted} player_offered=0 ap_untouched=1 player_gear_page_call=1 follow_up={followed}");
    }

    /// <summary>
    /// The Gear call in a whole encounter (the same formation): Citan on foot with Gear 3, automatic, Ether disabled (+7ah bit
    /// 20h) and Fei asleep (+80h 1000h). Each automatic turn rolls the Gear 10% of the time (8009bb80: +2ah of the slot and
    /// +7ah bit 100h clear); the call (800826cc, no drawing headless) mounts him on a party Gear row, writes the field mount
    /// byte of his party slot and closes the turn. His later automatic turns attack from the Gear. Returns the automatic
    /// turn that called the Gear.
    /// </summary>
    private static (XenoWorld World, CharacterState Fei, CharacterState Citan, BattleEncounter Encounter, JsonDocument Document) BeginMixedEncounter(JsonElement fixture, Xeno.Disc.XenoDisc disc, JsonElement characters)
    {
        var world=new XenoWorld();
        var fei=CharacterState.ReadDisc(0,characters.GetProperty("0"));fei.Mounted=true;fei.Gear.Id=0;
        var citan=CharacterState.ReadDisc(2,characters.GetProperty("2"));citan.Gear.Id=3;citan.Mounted=false;
        world.Roster.AddInactive(fei);world.Roster.AddInactive(citan);world.Roster.SetActive(new[]{0,2});foreach(var fielded in world.Roster.Active)fielded.Available=true;
        foreach(var member in world.Roster.Active){member.Hp=member.MaxHp=9999;member.Gear.Hp=member.Gear.MaxHp=99999;}
        var encounter=DiscEncounterFixture.Load(world,disc,fixture.GetProperty("mixed_encounter"),new(new XenogearsCombatRules()),out var document);
        return (world,fei,citan,encounter,document);
    }

    private static int GearCall(JsonElement fixture,Xeno.Disc.XenoDisc disc,JsonElement characters)
    {
        var (world,fei,citan,encounter,document)=BeginMixedEncounter(fixture,disc,characters);using var owned=document;var state=encounter.State;
        citan.CommandsEnabled|=0x20;
        if(state[1].Mounted || state[1].GearCommandHalfword!=0)throw new Exception("Citan does not start on foot with the Gear command allowed.");
        int turns=0,calledAt=-1,gearAttacks=0;long turn=-1;
        for(int tick=0;tick<200000 && state.Cycle.Stage!=TurnStage.Finished;tick++)
        {
            citan.Status80|=0x2000;fei.Status80|=0x1000;
            if(encounter.PlayerCanAct)throw new Exception("The player was offered a turn.");
            var advanced=encounter.AdvanceTick();if(!advanced.Succeeded)throw new Exception(advanced.Error);
            if(state.Cycle.Requested!=turn && state.Cycle.Slot==1){turn=state.Cycle.Requested;turns++;}
            if(calledAt<0 && state[1].Mounted)
            {
                calledAt=turns;
                if(!citan.Mounted || (citan.EntityFlags&0x80)==0 || state.Formations[state[1].Row+16].Count!=1 || state.Cycle.Completed!=state.Cycle.Requested || (citan.Status80&~0x2000)!=0)
                    throw new Exception($"The Gear call left Citan half boarded: field byte {citan.Mounted}, +15a {citan.EntityFlags:x}, Gear row {state[1].Row} count {state.Formations[state[1].Row+16].Count}, +80 {citan.Status80:x}.");
            }
            var drawing=state.Queue.Playback;
            if(drawing.AwaitingPlayback)
            {
                if(calledAt>=0 && state.Queue.Actor!.Slot==1 && drawing.Current.Kind==BattleActionKind.Attack)gearAttacks++;
                if(!encounter.CompletePlayback(drawing.Requested))throw new Exception("The queue rejected its own receipt.");
            }
            if(gearAttacks>=2 && state.Queue.Requested==state.Queue.Completed)break;
        }
        if(calledAt<0 || gearAttacks<2)throw new Exception($"No Gear call in {turns} automatic turns (or too few Gear attacks after it: {gearAttacks}).");
        world.EndBattle();
        PlayerGearCall(fixture,disc,characters);
        return calledAt;
    }

    /// <summary>The command phase's Gear page: the player turns the ring (one direction per press) until page 0ah and confirms
    /// (circle); the same call boards Citan and closes his turn.</summary>
    private static void PlayerGearCall(JsonElement fixture,Xeno.Disc.XenoDisc disc,JsonElement characters)
    {
        var (world,fei,citan,encounter,document)=BeginMixedEncounter(fixture,disc,characters);using var owned=document;var state=encounter.State;
        int presses=0;var seen=new System.Collections.Generic.HashSet<int>();
        for(int tick=0;tick<100000 && !state[1].Mounted;tick++)
        {
            fei.Status80|=0x1000;
            if(encounter.PlayerCanAct && state.Cycle.Slot==1 && tick%2==0)
            {
                seen.Add(state.Controls.Menu);
                int press=state.Controls.GearCommand?0x20:0x1000;presses++;
                if(presses>8)throw new Exception($"The ring never reached the Gear page (pages {string.Join(',',seen)}).");
                encounter.SetButtons(press);
            }
            else encounter.SetButtons(0);
            var advanced=encounter.AdvanceTick();if(!advanced.Succeeded)throw new Exception(advanced.Error);
            if(state.Queue.Playback.AwaitingPlayback && !encounter.CompletePlayback(state.Queue.Playback.Requested))throw new Exception("The queue rejected its own receipt.");
        }
        if(!state[1].Mounted || !citan.Mounted || state.Cycle.Completed!=state.Cycle.Requested)throw new Exception("The Gear page's confirm did not board Citan.");
        world.EndBattle();
    }

    /// <summary>
    /// The follow-up pass in a whole encounter (field 15 formation 0, one enemy in slot 3, three party members playing automatic
    /// turns). No enemy program on the discs writes context type 5 (tests/battlevm contexts scan), so the enemy runs a program
    /// made for the contract: 01 06 08 00, 01 07 00 00, 01 00 05 00, fd (row 0: word +6 = 8, type 5). Its played plan sets
    /// 800d39e0 = 8; the next main-loop pass (800723e0 -> 80072324) clears 100h bytes at its caller's s2, the field main
    /// loop's -1: the battle refuses there (retail wipes the kernel's exception vector), with slot 3 not revived and no
    /// follow-up turn played.
    /// </summary>
    private static string FollowUpTurns(Xeno.Disc.XenoDisc disc,JsonElement characters)
    {
        var world=new XenoWorld();
        var fei=CharacterState.ReadDisc(0,characters.GetProperty("0"));var elly=CharacterState.ReadDisc(1,characters.GetProperty("2"));var citan=CharacterState.ReadDisc(2,characters.GetProperty("2"));
        foreach(var member in new[]{fei,elly,citan}){member.Mounted=false;member.Gear.Id=-1;world.Roster.AddInactive(member);}
        world.Roster.SetActive(new[]{0,1,2});foreach(var fielded in world.Roster.Active){fielded.Available=true;fielded.Hp=fielded.MaxHp=9999;fielded.CommandLoadout=8;fielded.CommandsEnabled|=0x20;}
        byte[] file=new byte[0x30];
        for(int type=0;type<8;type++){file[type*2]=0x10;}
        file[0x10]=8;file[0x11]=0;for(int program=1;program<4;program++){file[0x10+program*2]=0xff;file[0x11+program*2]=0xff;}
        byte[] code=[0x01,0x06,0x08,0x00, 0x01,0x07,0x00,0x00, 0x01,0x00,0x05,0x00, 0xfd,0,0,0];code.CopyTo(file,0x18);
        var encounters=Xeno.Disc.FieldArchive.Load(disc,15).Encounters;
        using var document=Xeno.Disc.BattleEncounterSource.Build(disc,15,encounters,0,BattleEncounter.LiveFighters(world,false));
        var encounter=new BattleEncounter(world,document.RootElement,new(new XenogearsCombatRules()),new EnemyAiScript(file));var state=encounter.State;
        state[3].Character.Hp=state[3].Character.MaxHp=60000;
        bool following=false;string? refused=null;
        for(int tick=0;tick<60000 && state.Cycle.Stage!=TurnStage.Finished;tick++)
        {
            foreach(var member in world.Roster.Active)member.Status80|=0x2000;
            var advanced=encounter.AdvanceTick();
            if(!advanced.Succeeded){refused=advanced.Error;break;}
            if(state.Decisions.FollowUpMask!=0 && !following){following=true;if(state.Decisions.FollowUpMask!=8)throw new Exception("800d39e0 is not the row's word.");}
            if(state.Queue.Playback.AwaitingPlayback && !encounter.CompletePlayback(state.Queue.Playback.Requested))throw new Exception("The queue rejected its own receipt.");
        }
        if(!following || refused==null || !refused.StartsWith("80072324:",StringComparison.Ordinal) || state.Cycle.Stage!=TurnStage.FollowUp || state[3].Character.Hp!=60000)
            throw new Exception($"Follow-up pass ({state.Cycle.Stage} {state.Phase} turn {state.Cycle.Requested}): mask {following}, refusal {refused}, slot 3 HP {state[3].Character.Hp}.");
        world.EndBattle();
        return "refused";
    }
}
