// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Combat;

namespace Xeno.Combat;

public sealed partial class BattleEncounter
{
    public bool OpenItems()
    {
        if (!PlayerCanAct || !State.Controls.ItemsEnabled || !State.Controls.Ready || !State.Controls.ItemCommand || State.Selection.Stage!=BattleSelectionStage.Idle || (State[State.Cycle.Slot].CommandTable&0x10)!=0) return false;
        var result=Commands.ExecuteImmediate(World,new CombatCommand(CombatOperation.BuildItemInventory));if (!result.Succeeded) throw new InvalidOperationException(result.Error);
        var selection=State.Selection;selection.Kind=BattleSelectionKind.Items;selection.Stage=BattleSelectionStage.List;selection.Cursor=selection.Scroll=selection.Counter=0;selection.Pointer=4;selection.Target=-1;selection.Revision++;
        State.Controls.Ready=false;return true;
    }
    /// <summary>The consumable's definition (item 1..47; 0 and out of range: none).</summary>
    public BattleItem ItemDefinition(int item)=>(uint)item<48?_items[item]:default;
    public ReadOnlySpan<BattleTechnique?> Techniques => State.Cycle.Slot is >=0 and <3?TechniquesFor(State[State.Cycle.Slot]):[];
    /// <summary>Installed command metadata for an actual own-party body, without changing current command ownership.</summary>
    public ReadOnlySpan<BattleTechnique?> TechniquesFor(BattleParticipant actor) => ReferenceEquals(World.Battle,State) && actor.Slot is >=0 and <3 &&
        ReferenceEquals(State[actor.Slot],actor) && actor.Filled?_techniques[actor.Slot][actor.Mounted?1:0]:[];
    /// <summary>The descriptor the selection takes: the record's word in the slot's block (8009ab38 / 8009ac48 rewrite it).</summary>
    public static int TechniqueDescriptor(BattleParticipant actor,BattleTechnique technique)=>(actor.Mounted?actor.GearRecordDescriptors:actor.RecordDescriptors)[technique.Record];
    public bool TechniqueAvailable(int ability)
    {
        if((uint)ability>=16 || Techniques.Length!=16 || Techniques[ability] is not { } technique)return false;
        var actor=State[State.Cycle.Slot];int learned=actor.Mounted?actor.Character.Abilities3:actor.Character.Abilities1;
        return (learned&(0x8000>>ability))!=0 && actor.Character.Ep>=technique.Cost;
    }
    /// <summary>Whether the installed record uses the supported Ether HP-damage calculation. This reads command
    /// metadata only; targeting and committing the ability still belong to the normal list input path.</summary>
    public bool TechniqueDealsEtherDamage(int ability) => TechniqueOperation(ability, damage: true);
    /// <summary>Whether the installed record restores HP, rather than merely allowing a party target.</summary>
    public bool TechniqueRestoresHp(int ability) => TechniqueOperation(ability, damage: false);
    public bool TechniqueRestoresHp(BattleParticipant actor,int ability) => TechniqueOperation(actor,ability,damage:false);
    /// <summary>Whether the current mounted actor's installed Gear Ether record restores Gear HP (8009e2ec Gear repair or
    /// 8009e278 Fix Frame HP). A pilot's healing Ether cast from a Gear is one of these; an on-foot Healing record gives a
    /// mounted target nothing. Command metadata only.</summary>
    public bool TechniqueRepairsGear(int ability) => State.Cycle.Slot is >=0 and <3 && State[State.Cycle.Slot].Mounted && TechniqueOperation(State[State.Cycle.Slot],ability,damage:false,repair:true);
    /// <summary>Supported original Ether status metadata that lowers normal physical accuracy (no target-state reads).</summary>
    public bool TechniqueLowersPhysicalAccuracy(int ability) => TechniqueOperation(ability, damage: false, accuracy: true);
    private bool TechniqueOperation(int ability, bool damage, bool accuracy=false)
    {
        return State.Cycle.Slot is >=0 and <3 && TechniqueOperation(State[State.Cycle.Slot],ability,damage,accuracy);
    }
    private bool TechniqueOperation(BattleParticipant actor,int ability,bool damage,bool accuracy=false,bool repair=false)
    {
        var techniques=TechniquesFor(actor);
        if ((uint)ability >= techniques.Length || techniques[ability] is not { } technique) return false;
        AttackProfile? profile = null;
        foreach (var candidate in _calculate[actor.Slot].Profiles ?? [])
            if (candidate.Character == -1) { profile = candidate; break; }
            else if (candidate.Character == actor.Character.Id && candidate.Gear == (actor.Mounted ? actor.Character.Gear.Id : -1)) profile = candidate;
        if (profile == null || (uint)technique.Record >= profile.Records.Length || profile.Records[technique.Record] is not { } targets) return false;
        foreach (var commands in targets)
            if (commands != null)
                foreach (var step in commands)
                {
                    var command = step.Command;
                    if (repair) { if (command.Operation is CombatOperation.GearRepair or CombatOperation.GearFrameRepair or CombatOperation.GearEtherRepair) return true; continue; }
                    if (!damage && !accuracy && command.Operation == CombatOperation.Healing) return true;
                    if (accuracy && command.Operation == CombatOperation.Status && (command.AttackFlags & 0x100) != 0 && command.Group == 0 && command.Mask == 0x400) return true;
                    if (damage && command.Operation == CombatOperation.Physical && (command.AttackFlags & 0x100) != 0 &&
                        command.PowerMode == 1 && command.DefenceMode == 1) return true;
                }
        return false;
    }
    /// <summary>Metadata of an actually presented action record; this reads no recipient status or enemy AI.</summary>
    public bool RecordRemovesPhysicalAccuracy(BattleParticipant actor,int record)
    {
        if(!ReferenceEquals(State[actor.Slot],actor))return false;
        AttackProfile? profile=null;
        foreach(var candidate in _calculate[actor.Slot].Profiles??[])
            if(candidate.Character==-1){profile=candidate;break;}
            else if(candidate.Character==actor.Character.Id && candidate.Gear==(actor.Mounted?actor.Character.Gear.Id:-1))profile=candidate;
        if(profile==null || (uint)record>=profile.Records.Length || profile.Records[record] is not { } targets)return false;
        foreach(var commands in targets)if(commands!=null)foreach(var step in commands)
            if(step.Command.Operation==CombatOperation.ClearStatus && (step.Command.Mask&0x80)!=0)return true;
        return false;
    }
    public bool OpenTechniques()
    {
        if(!PlayerCanAct || !State.Controls.Ready || !State.Controls.TechniqueCommand || State.Selection.Stage!=BattleSelectionStage.Idle || (State[State.Cycle.Slot].CommandTable&0x20)!=0)return false;
        var selection=State.Selection;selection.Kind=BattleSelectionKind.Techniques;selection.Stage=BattleSelectionStage.List;selection.Cursor=selection.Scroll=selection.Counter=0;selection.Pointer=4;selection.Target=-1;selection.Revision++;State.Controls.Ready=false;return true;
    }
    private bool SetSelectionButtons(int pressed)
    {
        var items=State.Items;var selection=State.Selection;var controls=State.Controls;int actor=State.Cycle.Slot;
        int direction=(pressed&0x2000)!=0?0:(pressed&0x4000)!=0?1:(pressed&0x8000)!=0?2:(pressed&0x1000)!=0?3:-1;
        bool cancel=(pressed&0x40)!=0 && (pressed&0xf020)==0,confirm=(pressed&0x20)!=0 && (pressed&0xf000)==0;
        if(selection.Kind==BattleSelectionKind.Combo)return ComboSelectionButtons(direction,confirm,cancel,(pressed&0x90)!=0 && (pressed&0x60)==0);
        if (selection.Stage==BattleSelectionStage.List)
        {
            if(selection.Kind==BattleSelectionKind.SpecialOptions)return SpecialOptionListButtons(direction,confirm,cancel);
            int index=selection.Scroll*2+selection.Cursor;bool techniques=selection.Kind==BattleSelectionKind.Techniques;int count=techniques?16:48,cells=techniques?12:16;
            if (direction>=0)
            {
                int delta=direction switch { 0 when index<count-1=>1,1 when index<count-2=>2,2 when index>0=>-1,3 when index>=2=>-2,_=>0 };
                if (delta==0) return false;
                selection.Cursor+=delta;
                if (selection.Cursor>=cells) { selection.Cursor-=2;selection.Scroll++; } else if (selection.Cursor<0) { selection.Cursor+=2;selection.Scroll--; }
                selection.Revision++;return true;
            }
            if (cancel) { selection.Stage=BattleSelectionStage.Idle;controls.Ready=true;selection.Revision++;return true; }
            if (!confirm) return false;
            if(techniques)
            {
                if(!TechniqueAvailable(index))return false;
                selection.Technique=index;selection.Descriptor=TechniqueDescriptor(State[State.Cycle.Slot],Techniques[index]!.Value);
            }
            else
            {
                items.Item=items.Order[index];if(items.Item is <1 or >47 || !items.Presentable[items.Item])return false;
                selection.Descriptor=_items[items.Item].Descriptor;
            }
            var result=Commands.ExecuteImmediate(World,new CombatCommand(CombatOperation.SelectAbilityTargets,State[actor],Mask:selection.Descriptor));if (!result.Succeeded) throw new InvalidOperationException(result.Error);
            selection.Target=State.AbilityTargets.Default;
            if (selection.Target<0) return false;
            selection.Stage=BattleSelectionStage.Targeting;selection.Revision++;
        }
        else
        {
            if (cancel)
            {
                selection.Stage=BattleSelectionStage.List;selection.Revision++;
                controls.CameraActor=actor;controls.CameraTarget=State[actor].CurrentTarget;
                if ((uint)controls.CameraTarget<11) controls.TargetMask=1<<controls.CameraTarget;
                return true;
            }
            if (direction>=0)
            {
                var navigation=State.Navigation;navigation.Order=State.AbilityTargets.Order;navigation.Current=selection.Target;navigation.Direction=direction;navigation.Requested=checked(navigation.Requested+1);
                var result=Commands.ExecuteImmediate(World,new CombatCommand(CombatOperation.NavigateTarget));if (!result.Succeeded) throw new InvalidOperationException(result.Error);
                if ((State.AbilityTargets.Mask&(1<<navigation.Selected))!=0) selection.Target=navigation.Selected;
            }
            else if (confirm)
            {
                int mask=State.AbilityTargets.Scope(State,selection.Descriptor,selection.Target);
                if(mask==0 || (mask&State.AbilityTargets.Mask)!=mask)return false;
                if(selection.Kind==BattleSelectionKind.SpecialOptions)return CommitSpecialOption(mask);
                if(selection.Kind==BattleSelectionKind.Techniques)
                {
                    if(!TechniqueAvailable(selection.Technique))return false;
                    var technique=Techniques[selection.Technique]!.Value;
                    State[actor].Character.Ep-=technique.Cost;State.RemainingAp=0;
                    if(technique.PrepareAnimation>=0)State.PlayerPlan.Add(new(BattleActionKind.CastPrepare,Animation:technique.PrepareAnimation));
                    State.PlayerPlan.Add(new(BattleActionKind.Attack,DamageRecord:technique.Record,Animation:technique.Animation,TargetMask:mask));
                }
                else
                {
                    var definition=_items[items.Item];if(!definition.Supported || World.Inventory.Quantity(items.Item)<=0)return false;
                    items.ResultMask=items.Message=0;
                    State.PlayerPlan.Add(new BattleAction(BattleActionKind.Item,Argument:items.Item,TargetMask:mask){Target=selection.Target,Item=definition,Animation=definition.Effect});
                }
                selection.CommittedMask=mask;selection.Stage=BattleSelectionStage.Committed;selection.Revision++;controls.TargetMask=0;
                var queue=State.Queue;queue.ExpectedActor=State[actor];queue.ExpectedProgram=selection.Kind==BattleSelectionKind.Techniques?BattleProgram.PlayerTechnique:BattleProgram.PlayerItem;queue.Requested=checked(queue.Requested+1);return true;
            }
            else return false;
        }
        controls.CameraActor=-1;controls.CameraTarget=selection.Target;controls.TargetMask=State.AbilityTargets.Scope(State,selection.Descriptor,selection.Target);
        return true;
    }
}
