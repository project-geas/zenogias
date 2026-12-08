// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Combat;

namespace Xeno.Combat;

public sealed partial class AttackProfile
{
    /// <summary>Load original numeric records directly as WOL commands against actual encounter participants.</summary>
    internal static AttackProfile Import(JsonElement records,BattleParticipant actor,BattleParticipant[] targets,int character=-1,int gear=-1,JsonElement descriptors=default)
    {
        // Bytes 20h..23h per record (retail 80099fb0/8009c9c4 copy them to 800d2ca4..a7); absent records publish zero.
        var published=new uint[records.GetArrayLength()];
        if(descriptors.ValueKind!=JsonValueKind.Undefined)
        {
            if(descriptors.GetArrayLength()!=published.Length)throw new ArgumentException("Original attack descriptors do not match their records.");
            for(int index=0;index<published.Length;index++)
            {
                var entry=descriptors[index];if(entry.ValueKind==JsonValueKind.Null)continue;
                if(entry.GetArrayLength()!=4)throw new ArgumentException("Invalid original attack descriptor.");
                for(int component=0;component<4;component++)published[index]|=(uint)entry[component].GetByte()<<(component*8);
            }
        }
        var attacks=new CommandStep<XenoWorld,CombatCommand>[records.GetArrayLength()][][];
        var etherCastBonuses=new int[attacks.Length];Array.Fill(etherCastBonuses,-1);
        for (int index=0;index<attacks.Length;index++)
        {
            var record=records[index];if (record.ValueKind==JsonValueKind.Null) continue;
            string operation=record.GetProperty("operation").GetString()!;
            // +14h of an ether record the cast roll 80096824 reads (on foot 80094310, a Gear 8009c28c), for any result kind.
            if(record.TryGetProperty("cast_bonus",out var castBonus))etherCastBonuses[index]=castBonus.GetInt32();
            foreach (var field in record.EnumerateObject())
                if (field.Name is not ("operation" or "power") && !(operation=="physical" && field.Name is "hit_modifier" or "attack_flags" or "power_components" or "power_mode" or "defence_mode" or "element" or "resist_mask" or "post_group" or "post_mask" or "rider_accuracy" or "rider_group" or "rider_mask" or "rider_duration") && !(operation is "status" or "gear_status" && field.Name is "accuracy" or "group" or "mask") && !(operation=="status" && field.Name=="duration") && !(operation is "status" or "recovery" && field.Name=="attack_flags") && field.Name!="cast_bonus" && !(operation=="status_clear" && field.Name is "accuracy" or "mask") && !(operation is "drain" or "resource_damage" or "maximum_hp_damage" && field.Name is "accuracy" or "accuracy_mode" or "stat_selector") && !(operation=="gear_fuel" && field.Name=="stat_selector")) throw new ArgumentException("Unbound native attack field: "+field.Name);
            attacks[index]=new CommandStep<XenoWorld,CombatCommand>[BattleState.SlotCount][];
            foreach (var target in targets)
            {
                var command=operation switch
                {
                    "physical"=>new CombatCommand(CombatOperation.Physical,actor,target,Power:record.GetProperty("power").GetInt32(),HitModifier:record.GetProperty("hit_modifier").GetInt32(),Party:actor.Slot<3,AttackFlags:record.TryGetProperty("attack_flags",out var flags)?flags.GetInt32():0,PowerComponents:record.TryGetProperty("power_components",out var components)?components.GetInt32():0,PowerMode:record.TryGetProperty("power_mode",out var powerMode)?powerMode.GetInt32():0,DefenceMode:record.TryGetProperty("defence_mode",out var defenceMode)?defenceMode.GetInt32():0,Element:record.TryGetProperty("element",out var element)?element.GetInt32():0,Mask:record.TryGetProperty("resist_mask",out var resist)?resist.GetInt32():0,Accuracy:record.TryGetProperty("rider_accuracy",out var riderAccuracy)?riderAccuracy.GetInt32():0,Group:record.TryGetProperty("rider_group",out var riderGroup)?riderGroup.GetInt32():0,StatusMask:record.TryGetProperty("rider_mask",out var riderMask)?riderMask.GetInt32():0),
                    "gear_status"=>new CombatCommand(CombatOperation.GearStatus,actor,target,Power:record.GetProperty("power").GetInt32(),Accuracy:record.GetProperty("accuracy").GetInt32(),Group:record.GetProperty("group").GetInt32(),Mask:record.GetProperty("mask").GetInt32()),
                    "status"=>new CombatCommand(CombatOperation.Status,actor,target,Power:record.GetProperty("power").GetInt32(),Accuracy:record.GetProperty("accuracy").GetInt32(),Group:record.GetProperty("group").GetInt32(),Mask:record.GetProperty("mask").GetInt32(),AttackFlags:record.TryGetProperty("attack_flags",out var statusFlags)?statusFlags.GetInt32():0,Duration:record.TryGetProperty("duration",out var statusDuration)?statusDuration.GetInt32():0),
                    "status_clear"=>new CombatCommand(CombatOperation.ClearStatus,actor,target,Accuracy:record.GetProperty("accuracy").GetByte(),Mask:record.GetProperty("mask").GetByte()),
                    "healing"=>new CombatCommand(CombatOperation.Healing,actor,target,Power:record.GetProperty("power").GetInt32()),
                    "recovery"=>new CombatCommand(CombatOperation.Recovery,actor,target,Power:record.GetProperty("power").GetInt32(),AttackFlags:record.TryGetProperty("attack_flags",out var recoveryFlags)?recoveryFlags.GetInt32():0),
                    "gear_fuel"=>new CombatCommand(CombatOperation.GearFuel,actor,target,Power:record.GetProperty("power").GetInt32(),StatSelector:record.GetProperty("stat_selector").GetInt32()),
                    "gear_repair"=>new CombatCommand(CombatOperation.GearRepair,actor,target,Power:record.GetProperty("power").GetInt32()),
                    "gear_frame_repair"=>new CombatCommand(CombatOperation.GearFrameRepair,actor,target),
                    "gear_ether_repair"=>new CombatCommand(CombatOperation.GearEtherRepair,actor,target,Power:record.GetProperty("power").GetInt32()),
                    "gear_defence_restore"=>new CombatCommand(CombatOperation.GearDefenceRestore,actor,target),
                    "gear_status_clear"=>new CombatCommand(CombatOperation.GearStatusClear,actor,target),
                    "gear_mode4"=>new CombatCommand(CombatOperation.GearMode4,actor,target),
                    "resource_damage" or "maximum_hp_damage"=>new CombatCommand(CombatOperation.ResourceDamage,actor,target,Power:record.GetProperty("power").GetInt32(),Accuracy:record.GetProperty("accuracy").GetInt32(),AccuracyMode:record.GetProperty("accuracy_mode").GetInt32(),StatSelector:record.TryGetProperty("stat_selector",out var resourceStat)?resourceStat.GetInt32():6),
                    "drain"=>new CombatCommand(CombatOperation.Drain,actor,target,Power:record.GetProperty("power").GetInt32(),Accuracy:record.GetProperty("accuracy").GetInt32(),AccuracyMode:record.GetProperty("accuracy_mode").GetInt32(),StatSelector:record.GetProperty("stat_selector").GetInt32()),
                    _=>throw new ArgumentException("Unconverted native attack operation.")
                };
                // Physical flag 800h's weapon status runs after the post-hit step with the record's duration selector.
                // On foot, flags 4000h / 4 / 80h run the record's own status step with its accuracy, group, mask and durations.
                // (The decoder emits post_group / rider_duration only for an on-foot record.)
                bool rider=record.TryGetProperty("rider_duration",out var riderDuration);
                int postFlags=operation=="physical" && (rider || record.TryGetProperty("post_group",out _))?command.AttackFlags&0x4884:0;
                int postGroup=record.TryGetProperty("post_group",out var group)?group.GetInt32():rider?record.GetProperty("rider_group").GetInt32():0;
                int postMask=record.TryGetProperty("post_mask",out var mask)?mask.GetInt32():rider?record.GetProperty("rider_mask").GetInt32():0;
                attacks[index][target.Slot]=[new(command),new(new CombatCommand(CombatOperation.PostAttack,actor,target,Power:command.Power,Party:actor.Slot<3,Distinct:actor!=target,AttackFlags:postFlags|command.AttackFlags&0x100,Element:command.Element,Group:postGroup,Mask:postMask,Accuracy:rider?record.GetProperty("rider_accuracy").GetInt32():0,Duration:rider?riderDuration.GetInt32():0))];
            }
        }
        return new() { Character=character,Gear=gear,Records=attacks,Descriptors=published,EtherCastBonuses=etherCastBonuses };
    }
}
