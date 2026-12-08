// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Combat;
using Xeno.Disc;

namespace Xeno.Combat;

public sealed partial class BattleEncounter
{
    /// <summary>The fighters the battle loader seats from the live campaign: the packed party (801e53dc,
    /// <see cref="XenoWorld.BattlePartyMember"/>), each in the body its party slot's mount byte gives (801e40d4, as
    /// <see cref="BattleState"/> seats them); formation flag 10h seats party slot 0 alone, mounted (801e5384).</summary>
    public static List<BattleFighter> LiveFighters(XenoWorld world,bool escort)
    {
        var fighters=new List<BattleFighter>();
        if (escort)
        {
            var leader=world.PartyRecord(0)??throw new InvalidOperationException("A guest-Gear formation needs a member in party slot 0.");
            fighters.Add(new(leader.Id,leader.Gear.Id,true));return fighters;
        }
        for (int slot=0;slot<3;slot++) if (world.BattlePartyMember(slot) is { } member) fighters.Add(new(member.Id,member.Gear.Id,world.PartyRecord(slot) is { Mounted:true }));
        if (fighters.Count==0) throw new InvalidOperationException("The live party has no fighter for the battle.");
        return fighters;
    }

    /// <summary>An encounter decoded from the disc at load time: formation, enemies, arena layout and every battle table
    /// (<see cref="BattleEncounterSource"/>) with the live campaign's party; enemies decide by running their set's AI
    /// programs (directory 13 file 2s) in <see cref="EnemyAiInterpreter"/>. A formation with an event (flag 0x20) installs
    /// its program from the event bank (<see cref="DiscEvent"/>), run by <see cref="AdvanceEvent"/> once the scene attached it.</summary>
    public static BattleEncounter FromDisc(XenoWorld world,XenoDisc disc,int field,int formation,CommandExecutor<XenoWorld,CombatCommand>? commands=null)=>
        FromDisc(world,disc,field,FieldArchive.Load(disc,field).Encounters,formation,commands);

    /// <summary>The same over the formation buffer 800658dc as its starter filled it (a field's encounter section or a
    /// world-map region's block, <see cref="BattleHandoff.EncounterBlock"/>); <paramref name="field"/> only names the battle.</summary>
    public static BattleEncounter FromDisc(XenoWorld world,XenoDisc disc,int field,byte[] encounters,int formation,CommandExecutor<XenoWorld,CombatCommand>? commands=null)
    {
        var row=BattleArenaSource.Formation(encounters,formation);var source=new BattleFormation(row);
        // The entry's piece buffer the battle start laid out (null: none), which the loader's bank copies read past a short bank.
        var entry=world.EntryCapture;world.EntryCapture=null;
        using var document=BattleEncounterSource.Build(disc,field,encounters,formation,LiveFighters(world,(source.Flags&BattleEncounterSource.EscortFlag)!=0),entry==null?null:entry.Byte);
        var script=new EnemyAiScript(disc.DirectoryFile(BattleSource.EnemyDirectory,source.EnemySet*2));
        var encounter=new BattleEncounter(world,document.RootElement,commands??new(new XenogearsCombatRules()),script);
        var overlay=new BattleOverlayTables(disc);
        encounter.State.FootDamageCap=overlay.FootDamageCap;encounter.State.GearDamageCap=overlay.GearDamageCap;encounter.State.Program=Xeno.Disc.BattleProgramVariants.Read(overlay);
        XenogearsCombatRules.BattleStartRecords(world,encounter.State);
        // 80097f6c..80097ffc: the rebalanced setup adds record +20h..+24h (the Drives) to the party's battle stats.
        // The fold precedes the command-loadout-7 Gear rebuild (800986d8), which the constructor ran: it runs again over the
        // folded stats (it only assigns from the entity).
        if(encounter.State.Program.NewDrives)
            for(int slot=0;slot<3;slot++)
                if(encounter.State[slot].Filled)
                {
                    var member=encounter.State[slot].Character;member.FoldDrives=true;
                    if(member.CommandLoadout==7)XenogearsCombatRules.RebuildLoadoutSevenGear(member);
                }
        if (DiscEvent(disc,source) is { } battleEvent) encounter.InstallEvent(battleEvent.Program,battleEvent.Messages);
        return encounter;
    }
}
