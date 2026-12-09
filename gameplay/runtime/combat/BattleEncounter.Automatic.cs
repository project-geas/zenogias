// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Combat;

namespace Xeno.Combat;

public sealed partial class BattleEncounter
{
    /// <summary>
    /// 80080c94, the turn the game plays for a party member (entity +80h bit 2000h). The rules choose the command and the
    /// target (<see cref="CombatOperation.ChooseAutomaticCommand"/>); a guard has already closed the phase. An attack is one
    /// input of the chosen strength (80080e60 -> 80087af0(slot, strength + 1)): on foot the chain's first row with its
    /// move into the target's row (80087edc; not for character 4, <see cref="JoinsTargetRow"/>), mounted the move to the target's Gear row (800881b8) and the basic record of that strength with no fuel spent; then the fighter returns home
    /// (80080b64). An Ether (80081004) costs its record's EP or falls back to the guard, then 8008add0 casts it at the
    /// target, or at the last ability selection's whole mask (800c3d64) when its descriptor targets a group.
    /// </summary>
    private CommandResult AutomaticTurn()
    {
        var cycle=State.Cycle;var controls=State.Controls;var actor=State[cycle.Slot];
        controls.TurnSeen=cycle.Requested;controls.Ready=false;
        var chosen=Commands.ExecuteImmediate(World,new CombatCommand(CombatOperation.ChooseAutomaticCommand,actor));if (!chosen.Succeeded) return chosen;
        var choice=controls.Automatic;if (choice.Guarded) return CommandResult.Success;
        // 80081098: command 4 calls the Gear (800826cc), which closes the phase (800810ac).
        if (choice.Kind==4) return CallGear(actor);
        int target=choice.Target;var queue=State.Queue;
        if ((uint)target>=BattleState.SlotCount) return new(false,"80080c94: the automatic command has no target.");
        if (choice.Kind==2)
        {
            if (_techniques[actor.Slot][0][choice.Ability] is not { } technique)
                return new(false,$"80081004: character {actor.Character.Id}'s Ether {choice.Ability} (record {22+choice.Ability}) has no decoded attack record.");
            var paid=Commands.ExecuteImmediate(World,new CombatCommand(CombatOperation.PayAutomaticEther,actor,Power:technique.Cost));if (!paid.Succeeded) return paid;
            if (choice.Guarded) return CommandResult.Success;
            int mask=State.AbilityTargets.Scope(State,actor.RecordDescriptors[technique.Record],target);
            if (technique.PrepareAnimation>=0) State.PlayerPlan.Add(new(BattleActionKind.CastPrepare,Animation:technique.PrepareAnimation));
            State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:technique.Record,Animation:technique.Animation,TargetMask:mask));
            queue.ExpectedActor=actor;queue.ExpectedProgram=BattleProgram.PlayerTechnique;queue.Requested=checked(queue.Requested+1);return CommandResult.Success;
        }
        if (choice.Kind!=1) return new(false,$"80080e2c: automatic command {choice.Kind} has no handler.");
        ref readonly var input=ref _playerAttacks[actor.Slot,actor.Mounted?1:0,0,choice.Ability];
        // 80080f6c..80080f8c: the chain starts at row 0 on foot (80087bf0 takes chain 800c34b4 + strength).
        if (!actor.Mounted) State.Chain=input.NextChain;
        State.FormationCommitted=false;State.PlayerHitMask=1<<target;   // 80080e64 clears 800c3e18; 80087af0 sets it
        if (actor.Mounted) FirstGearInput(actor,target);
        else { if (JoinsTargetRow(actor)) State.PlayerPlan.Add(new(BattleActionKind.Relocate,TargetMask:1<<target)); State.FormationCommitted=true; }
        State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:input.DamageRecord,Animation:actor.Mounted?GearAnimation(actor,input.DamageRecord,input.Animation,target):input.Animation,TargetMask:1<<target));
        queue.ExpectedActor=actor;queue.ExpectedProgram=BattleProgram.PlayerAttack;queue.Requested=checked(queue.Requested+1);return CommandResult.Success;
    }
}
