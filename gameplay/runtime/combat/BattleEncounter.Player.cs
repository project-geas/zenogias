// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Combat;

namespace Xeno.Combat;

public sealed partial class BattleEncounter
{
    public bool PlayerCanAct=>ReferenceEquals(World.Battle,State) && State.Script is not {CombatActive:false} && State.Phase==BattlePhase.Player && State.Cycle.Stage==TurnStage.Active && State.Cycle.Kind==TurnKind.Command && State.Cycle.Slot is >=0 and <3 && State.Cycle.Requested!=State.Cycle.Completed && State.Queue.Requested==State.Queue.Completed && _boardingSlot<0;

    /// <summary>800c3d14, the mask 800bcd98 last set: the target-selection slots that carry a marker (800bd098) and draw
    /// with the pulsing back colour (800a9e84). The command phase's choices set it (80080674, 800818f4, 80084bdc ...); it is
    /// 0 outside a party command phase (800720f0 sets 0 when the phase returns; 8008adf4, 8008b92c, 8008c52c, 800819dc).</summary>
    public int MarkerMask=>PlayerCanAct?State.Controls.TargetMask&0xffff:0;
    /// <summary>Use the player target policy, distinct from enemy script target selection.</summary>
    public bool IsPlayerTarget(int target)
    {
        if (!PlayerCanAct || target is <3 or >10) return false;
        var actor=State[State.Cycle.Slot];var enemy=State[target];
        return actor.Filled && actor.Hp>0 && (actor.Status7c&0xc002)==0 && enemy.Filled && !enemy.Hidden && enemy.Hp>0 && (enemy.Status7c&0xc001)==0 && (actor.Mounted || enemy.Mounted || (uint)actor.Row<8 && (uint)enemy.Row<8 && State.AccessibleRows[actor.Row,enemy.Row]);
    }
    public bool Approach(int target)
    {
        if (!IsPlayerTarget(target) || State.FormationCommitted || State.RemainingAp<=0 || (State[State.Cycle.Slot].CommandTable&0x40)!=0) return false;
        State.Controls.Menu=State[State.Cycle.Slot].Mounted?0x19:5;State.SelectedTarget=target;
        // 8008189c (80081b58 / 80083948 before the first input): 800bc404(80089c08(+2e8h)), the target alone.
        State.Controls.CameraActor=-1;State.Controls.CameraTarget=target;State.PlayerPlan.Add(new(BattleActionKind.Approach,TargetMask:1<<target));
        var queue=State.Queue;queue.ExpectedActor=State[State.Cycle.Slot];queue.ExpectedProgram=BattleProgram.PlayerApproach;queue.Requested=checked(queue.Requested+1);return true;
    }
    /// <summary>80087af0..80087b9c: the command phase's first input (800c3e18 clear) moves an on-foot fighter into its target's
    /// row (80087edc), except character 4 (800d2d24[slot] == 4), whose 800c3e18 is set all the same; a mounted one moves to
    /// its target's Gear row (800881b8, <see cref="FirstGearInput"/>). The rule reads the battle's character byte, for the
    /// player's command phase and the automatic turn (80080e64 clears 800c3e18) alike.</summary>
    private static bool JoinsTargetRow(BattleParticipant actor)=>FirstInputMove(false,actor.Mounted,actor.Character.Id)==FirstMove.Row;
    public enum FirstMove { None, Row, GearRow }
    /// <summary>80087af0..80087ba4: what the input does to the formation: nothing once 800c3e18 is set; mounted (800d32a1)
    /// 800881b8; on foot 80087edc unless the character byte (800d2d24) is 4. 800c3e18 is set in every case.</summary>
    public static FirstMove FirstInputMove(bool committed,bool mounted,int character)=>committed?FirstMove.None:mounted?FirstMove.GearRow:character!=4?FirstMove.Row:FirstMove.None;
    /// <summary>80078bec..80078c38, the plan's approach / relocate (80078b34): nothing when the context's delay byte (800d2e60) is
    /// 1; else the actor's mounted byte (800d32a1) alone picks 800881b8 or 80087edc (the target's body is not read).</summary>
    public static FirstMove ApproachMove(int delay,bool mounted)=>delay==1?FirstMove.None:mounted?FirstMove.GearRow:FirstMove.Row;
    /// <summary>80087b80..80087ba4: the first input of a mounted fighter (800c3e18 clear) calls 800881b8(slot, the slot's
    /// target +3ch) (<see cref="BattleState.MoveGearRow"/>) and sets 800c3e18.</summary>
    private void FirstGearInput(BattleParticipant actor,int target)
    {
        if(FirstInputMove(State.FormationCommitted,actor.Mounted,actor.Character.Id)!=FirstMove.GearRow)return;
        var moved=State.MoveGearRow(actor.Slot,target);if(!moved.Succeeded)throw new InvalidOperationException(moved.Error);
        State.FormationCommitted=true;
    }
    public bool Attack(int cost,int target)
    {
        if(cost is <1 or >3 || !PlayerCanAct || !IsPlayerTarget(target) || (uint)State.Chain>=8 || State.FormationCommitted && State.SelectedTarget!=target) return false;
        var actor=State[State.Cycle.Slot];
        if(actor.Mounted && _gearAttacks[actor.Slot]!=null)return GearAttack(actor,cost,target);
        ref readonly var input=ref _playerAttacks[actor.Slot,actor.Mounted?1:0,State.Chain,cost-1];
        int points=input.ActionPoints<0?actor.Character.ApPerTurn:input.ActionPoints;
        if(points<=0 || State.RemainingAp<points || actor.Character.Gear.Fuel<input.Fuel || (actor.CommandTable&(0x8000>>(cost-1)))!=0)return false;
        int row=FootDeathblowRow(actor,cost);
        if(row>=0 && (row>=7 || _footDeathblows[actor.Slot] is not { } deathblows || !deathblows[row].Installed))return false;
        if(!actor.Mounted && State.InputCount>=State.InputCodes.Length)throw new InvalidOperationException("The turn's on-foot input codes exceed their original seven bytes.");
        if(row>=0)State.DeathblowsTriggered++;
        actor.Character.Gear.Fuel-=input.Fuel;State.Chain=row>=0?8+row:input.NextChain;State.RemainingAp=(State.RemainingAp-points)&255;
        // 800861d0 appends every accepted on-foot input's code after the trigger test.
        if(!actor.Mounted)State.InputCodes[State.InputCount++]=FootDeathblowPatterns.InputCode(cost);
        State.SelectedTarget=target;actor.CurrentTarget=target;State.PlayerHitMask=1<<target;State.Controls.TargetMask=0;
        // 800819a4 (the first input) / each input: 800bc404(actor | target) (80081a3c).
        State.Controls.CameraActor=actor.Slot;State.Controls.CameraTarget=target;
        if(!actor.Mounted && !State.FormationCommitted) {if(JoinsTargetRow(actor))State.PlayerPlan.Add(new(BattleActionKind.Relocate,TargetMask:1<<target));State.FormationCommitted=true;}
        if(row>=0)State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:_footDeathblows[actor.Slot]![row].DamageRecord,Animation:_footDeathblows[actor.Slot]![row].Animation,TargetMask:1<<target));
        else State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:input.DamageRecord,Animation:input.Animation,TargetMask:1<<target));
        var queue=State.Queue;queue.ExpectedActor=State[State.Cycle.Slot];queue.ExpectedProgram=BattleProgram.PlayerAttack;queue.Requested=checked(queue.Requested+1);return true;
    }
    /// <summary>
    /// The on-foot Deathblow row an input would trigger now, or -1. Retail 80081e14: only an X input (kind 4) is tested,
    /// with the turn's earlier codes (80085eb4) and at least three AP left (80081e3c); the row's learned bit is ability
    /// word 0 of the character (8006ecf4+id*20h).
    /// </summary>
    public int FootDeathblowRow(BattleParticipant actor,int cost)
    {
        if(actor.Mounted || cost!=3 || _footPatterns==null || State.RemainingAp<3)return -1;
        return _footPatterns.Row(State.InputCodes.AsSpan(0,State.InputCount),actor.Character.Abilities0);
    }
    /// <summary>The on-foot Deathblow inputs (one table for all, 800c3160 / 800c31ac).</summary>
    public FootDeathblowPatterns? FootPatterns=>_footPatterns;
    /// <summary>Whether the slot's on-foot Deathblow row has a drawing (its attack record is installed).</summary>
    public bool FootDeathblowInstalled(int slot,int row)=>(uint)slot<3 && (uint)row<7 && _footDeathblows[slot] is { } table && table[row].Installed;
    /// <summary>The current on-foot actor's installed source rows and native banked-AP costs (record byte 17h).</summary>
    public ReadOnlySpan<BattleFootDeathblow> FootDeathblows=>State.Cycle.Slot is >=0 and <3 && !State[State.Cycle.Slot].Mounted && _footDeathblows[State.Cycle.Slot] is { } table?table:[];
    /// <summary>The Gear attack table the current mounted player uses, or empty.</summary>
    public ReadOnlySpan<BattleGearAttack> GearAttacks=>State.Cycle.Slot is >=0 and <3 && State[State.Cycle.Slot].Mounted && _gearAttacks[State.Cycle.Slot] is { } table?table:ReadOnlySpan<BattleGearAttack>.Empty;
    /// <summary>The record a strength input would queue now: a basic attack, or the opened tier's Deathblow. -1 when retail ignores the input.</summary>
    public int GearRecord(int cost)
    {
        if(cost is <1 or >3 || State.Cycle.Slot is <0 or >2)return -1;
        var actor=State[State.Cycle.Slot];if(!actor.Mounted || _gearAttacks[actor.Slot] is not { } table)return -1;
        if((actor.CommandTable&(0x8000>>(cost-1)))!=0)return -1;
        if(State.GearStep==0)return cost-1;
        int record=3+State.GearTier*3+cost-1;
        // Retail 80086b88: the Deathblow's learned bit (table 800c34cc is the identity for records 0..14).
        if(State.GearTier<0 || (actor.Character.Abilities2&(0x8000>>record))==0 || !table[record].Installed)return -1;
        return record;
    }
    /// <summary>
    /// Retail 80083948. The first strength input queues a basic attack; when the level latched at
    /// turn start reaches that strength, the matching Deathblow tier opens (80086f98) and a second
    /// input queues record 3+3*tier+input. Each record spends its own fuel word.
    /// </summary>
    private bool GearAttack(BattleParticipant actor,int cost,int target)
    {
        var table=_gearAttacks[actor.Slot]!;int record=GearRecord(cost);if(record<0 || State.GearStep!=0 && target!=State.SelectedTarget)return false;
        ref readonly var attack=ref table[record];var gear=actor.Character.Gear;
        if(gear.Fuel<attack.Fuel)return false;
        gear.Fuel-=attack.Fuel;
        bool continues=false;
        if(State.GearStep==0)
        {
            int level=State.GearTurnLevel,learned=actor.Character.Abilities2,disabled=actor.CommandTable;
            if(level is >=1 and <=3 && level>=cost)
            {
                State.GearTier=cost-1;int first=3+State.GearTier*3;
                // 800872e4..80087720: the tier's first learned record keeps the list open by itself;
                // the other two also need their strength command enabled.
                continues=(learned&(0x8000>>first))!=0 || (learned&(0x8000>>(first+1)))!=0 && (disabled&0x4000)==0 || (learned&(0x8000>>(first+2)))!=0 && (disabled&0x2000)==0;
            }
        }
        if((uint)State.GearStep<(uint)State.GearInputs.Length)State.GearInputs[State.GearStep]=(byte)(cost-1);
        State.GearStep++;State.RemainingAp=continues?actor.Character.ApPerTurn:0;
        State.SelectedTarget=target;actor.CurrentTarget=target;State.PlayerHitMask=1<<target;State.Controls.TargetMask=0;
        // 8008afa0: 800bc404(800d2c94 | actor), the hit target and the actor.
        State.Controls.CameraActor=actor.Slot;State.Controls.CameraTarget=target;
        FirstGearInput(actor,target);   // 80083f00 -> 80087af0
        State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:attack.DamageRecord,Animation:GearAnimation(actor,attack.DamageRecord,attack.Animation,target),TargetMask:1<<target));
        var queue=State.Queue;queue.ExpectedActor=actor;queue.ExpectedProgram=BattleProgram.PlayerAttack;queue.Requested=checked(queue.Requested+1);return true;
    }
    /// <summary>
    /// The action kind (the Gear animation 800b9f04 plays) of a mounted party attack: the calculation stores the evaluated
    /// record's halfword +2 in 800d2c98 (8009c418..8009c428), which 80087af0 writes as the record's kind (80087e24); against
    /// a recipient on foot (entity +15ah bit 80h clear) 8009ca90 has moved the basic records 0..2 to 15..17 and the mode-4
    /// records 12..14 to the same three, so their animation is that record's. Deathblow records 3..11 keep their own.
    /// </summary>
    private int GearAnimation(BattleParticipant actor,int record,int animation,int target)
    {
        if(!actor.Mounted || (uint)actor.Slot>=3 || State[target].Mounted || record is not (<3 or >=12 and <15) || record<0)return animation;
        var animations=_gearFootAnimations[actor.Slot]??throw new InvalidOperationException($"Slot {actor.Slot}: Gear record {record} against a recipient on foot needs records 15..17 (8009ca90), which the Gear bank does not hold.");
        return animations[record<3?record:record-12];
    }
    public bool Defend()
    {
        if (!PlayerCanAct || State.FormationCommitted) return false;
        var actor=State[State.Cycle.Slot];if (!actor.Filled || actor.Hp<=0 || (actor.Status7c&0x8000)!=0) return false;
        if(actor.Mounted)
        {
            if(State.GearStep!=0)return false;
            // Retail Charge (80082d84): the same guard flag as Defend, then fuel += 30 (or Gear byte 57h
            // times the first record's fuel; 10 in the patched programs, 8009a384), +20 per attack level (8009a370..8009a3e0),
            // capped at the tank.
            var gear=actor.Character.Gear;int amount=gear.Attribute57!=0?(gear.Attribute57&255)*(State.Program.ChargeFuelTen?10:_gearAttacks[actor.Slot] is { } table?table[0].Fuel:0):30;
            amount&=0xffff;if(actor.AttackLevel is >=1 and <=3)amount=(amount+actor.AttackLevel*20)&0xffff;
            gear.Fuel=Math.Min(gear.MaxFuel,(gear.Fuel+amount)&0xffff);
        }
        // The rebalanced Defend (80081538 -> 8009b3ac) first sets +2e3, so the turn's remaining AP is banked at its end
        // as a Combo's is (800809c4); the Gear ring's Charge (80082d84) does not.
        else if(State.Program.DefendBanksAp)State.FormationCommitted=true;
        // 8008154c / 80082e20: after the guard 8009aa44 the command phase no longer counts (+2ea = 0).
        XenogearsCombatRules.Guard(State,actor);State.Controls.CommandCounts=false;State.Cycle.Completed=State.Cycle.Requested;return true;
    }
    /// <summary>
    /// Retail 800830dc (menu 15h). A running Booster stops: Gear status 80h bit 8000h and the pilot's status 84h
    /// bit 8000h clear. Otherwise the Gear sheds condition 20h (and the pilot's 1000h) and both bits are set. The
    /// pilot bit is the scheduler's double step; the Gear bit costs a fiftieth of the tank after each of its turns
    /// (8009aeb4). Either way the handler closes the command phase (state +2deh). The rebalanced program (800830fc..800831c0)
    /// keeps the Booster in Gear +82h bit 8000h alone, where equipment can also set it (the Auto Booster); the scheduler
    /// and the fuel cost read it there.
    /// </summary>
    public bool Booster()
    {
        if(!PlayerCanAct || State.Controls.Menu!=0x15)return false;
        var actor=State[State.Cycle.Slot];if(!actor.Filled || !actor.Mounted || actor.Hp<=0)return false;
        var pilot=actor.Character;var gear=pilot.Gear;
        if(State.Program.BoosterCommandStatus82)
        {
            if((gear.Status82&0x8000)!=0)gear.Status82&=0x7fff;
            else{gear.Status7c&=0xffdf;pilot.Status7c&=0xefff;gear.Status82|=0x8000;}
        }
        else if((gear.Status80&0x8000)!=0){gear.Status80&=0x7fff;pilot.Status84&=0x7fff;}
        else{gear.Status7c&=0xffdf;pilot.Status7c&=0xefff;gear.Status80|=0x8000;pilot.Status84|=0x8000;}
        State.Cycle.Completed=State.Cycle.Requested;return true;
    }
    public bool EndAttack()
    {
        if (!PlayerCanAct || State.RemainingAp<=0) return false;
        // Retail 80083a00: cancelling after a Gear's first input closes the turn without a Deathblow.
        if(!(State.FormationCommitted || State.Cycle.Slot is >=0 and <3 && State[State.Cycle.Slot].Mounted && State.GearStep!=0))return false;
        var actor=State[State.Cycle.Slot];if (!actor.Filled || actor.Hp<=0) return false;
        State.PlayerPlan.Add(new BattleAction(BattleActionKind.Return) { Home=actor.Home });
        var queue=State.Queue;queue.ExpectedActor=actor;queue.ExpectedProgram=BattleProgram.PlayerReturn;queue.Requested=checked(queue.Requested+1);return true;
    }
}
