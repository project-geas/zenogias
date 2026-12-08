// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;

namespace Xeno.Tests.Domain;

internal static class ItemContracts
{
    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));int count=0,assertions=0;long bytes=0;
        var executor=new CommandExecutor<XenoWorld,CombatCommand>(new XenogearsCombatRules());
        foreach (var test in fixture.RootElement.GetProperty("cases").EnumerateArray())
        {
            string name=test.GetProperty("name").GetString()!,kind=test.GetProperty("kind").GetString()!;
            var world=new XenoWorld();world.Inventory.Categories=[new ItemStack[150]];
            if(kind=="inventory")
            {
                var input=test.GetProperty("world");var slots=input.GetProperty("inventory_slots").GetProperty("0");
                for(int index=0;index<slots.GetArrayLength();index++)
                {
                    int item=slots[index].GetInt32();if(item<=0)continue;
                    world.Inventory.Categories[0][index]=new() { Item=item,Quantity=input.GetProperty("inventory").GetProperty(item.ToString()).GetInt32() };
                }
                var battle=world.BeginBattle();var command=new CombatCommand(CombatOperation.BuildItemInventory);
                long before=GC.GetAllocatedBytesForCurrentThread();var built=executor.ExecuteImmediate(world,command);bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
                if(!built.Succeeded)throw new Exception(name+": "+built.Error);
                foreach(var expectation in test.GetProperty("expected").EnumerateArray())
                {
                    var path=expectation.GetProperty("path");int actual=path[0].GetString() switch
                    {
                        "inventory"=>world.Inventory.Quantity(int.Parse(path[1].GetString()!)),
                        "inventory_slots"=>world.Inventory.Slot(int.Parse(path[1].GetString()!),int.Parse(path[2].GetString()!)),
                        "battle"=>path[3].GetString() switch { "order"=>battle.Items.Order[int.Parse(path[4].GetString()!)],"count"=>battle.Items.Count,_=>throw new Exception("Unknown original inventory assertion.") },
                        _=>throw new Exception("Unknown original inventory assertion.")
                    };
                    if(actual!=expectation.GetProperty("value").GetInt32())throw new Exception($"{name} {path}: expected {expectation.GetProperty("value")}, actual {actual}.");assertions++;
                }
                count++;continue;
            }
            if (kind=="candidate")
            {
                var battle=world.BeginBattle();int slot=test.GetProperty("slot").GetInt32();
                if (test.GetProperty("occupied").GetBoolean())
                {
                    var actor=new CharacterState(slot) { Mounted=test.GetProperty("mounted").GetBoolean() };int mask=test.GetProperty("mask").GetInt32();
                    if (actor.Mounted) actor.Gear.Status7c=mask;else actor.Status7c=mask;
                    if (slot<3) { world.Roster.AddInactive(actor);world.Roster.SetActive(new[]{slot});foreach(var fielded in world.Roster.Active)fielded.Available=true;battle[slot].BindParty(slot); } else battle[slot].SetEnemy(actor);
                }
                battle[slot].Hidden=test.GetProperty("hidden").GetBoolean();
                long before=GC.GetAllocatedBytesForCurrentThread();bool accepted=battle.AbilityTargets.Candidate(battle[slot],test.GetProperty("revival").GetBoolean());bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
                if (accepted!=test.GetProperty("accepted").GetBoolean()) throw new Exception("Native candidate differs from original: "+name);
                count++;assertions++;continue;
            }
            if (kind=="targets")
            {
                var battle=world.BeginBattle();var slots=test.GetProperty("slots");
                for (int slot=0;slot<11;slot++)
                {
                    var input=slots[slot];battle[slot].Hidden=input.GetProperty("hidden").GetBoolean();
                    if (!input.GetProperty("filled").GetBoolean()) continue;
                    var actor=new CharacterState(slot) { Mounted=input.GetProperty("mounted").GetBoolean(),Status7c=input.GetProperty("status7c").GetInt32() };actor.Gear.Status7c=input.GetProperty("gear_status7c").GetInt32();
                    if (slot<3) { world.Roster.AddInactive(actor);world.Roster.Activate(slot);foreach(var fielded in world.Roster.Active)fielded.Available=true;battle[slot].BindParty(slot); } else battle[slot].SetEnemy(actor);
                }
                var command=new CombatCommand(CombatOperation.SelectAbilityTargets,battle[test.GetProperty("caster").GetInt32()],Mask:test.GetProperty("descriptor").GetInt32());
                long before=GC.GetAllocatedBytesForCurrentThread();var selected=executor.ExecuteImmediate(world,command);bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
                if (!selected.Succeeded) throw new Exception(name+": "+selected.Error);
                var targets=battle.AbilityTargets;
                foreach (var expectation in test.GetProperty("expected").EnumerateArray())
                {
                    var path=expectation.GetProperty("path");long actual=path[2].GetString() switch {
                        "default"=>targets.Default,"mask"=>targets.Mask,"candidate_count"=>targets.CandidateCount,"count"=>targets.Count,"order"=>targets.Order[int.Parse(path[3].GetString()!)],_=>throw new Exception("Unknown ability target assertion.") };
                    if (actual!=expectation.GetProperty("value").GetInt64()) throw new Exception($"{name} {path}: expected {expectation.GetProperty("value")}, actual {actual}.");assertions++;
                }
                count++;continue;
            }
            var source=test.GetProperty("world");
            if (source.TryGetProperty("inventory_slots",out var inventory))
            {
                var bank=inventory.GetProperty("0");for (int index=0;index<bank.GetArrayLength();index++)
                {
                    int item=bank[index].GetInt32();if (item<=0) continue;
                    world.Inventory.Categories[0][index]=new() { Item=item,Quantity=source.GetProperty("inventory").GetProperty(item.ToString()).GetInt32() };
                }
            }
            if (kind is "effect" or "transaction") foreach (var entry in source.GetProperty("battle_slots").EnumerateObject())
            {
                int slot=int.Parse(entry.Name);if (slot>=3) continue;world.Roster.AddInactive(new(slot));
            }
            if (kind is "effect" or "transaction") world.Roster.SetActive(new[]{0,1,2});foreach(var fielded in world.Roster.Active)fielded.Available=true;
            var state=world.BeginBattle();
            if (kind is "effect" or "transaction") foreach (var entry in source.GetProperty("battle_slots").EnumerateObject())
            {
                int slot=int.Parse(entry.Name);if (slot>=3) state[slot].SetEnemy(new(slot));state[slot].Row=entry.Value.GetProperty("row").GetInt32();state[slot].Member=entry.Value.GetProperty("member").GetInt32();var actor=state[slot].Character;
                foreach (var property in entry.Value.EnumerateObject())
                {
                    if (property.Name is "filled" or "hidden" or "row" or "member") continue;
                    if (property.Name=="status_timers") { foreach (var timer in property.Value.EnumerateObject()) actor.StatusTimers[int.Parse(timer.Name)]=timer.Value.GetInt32();continue; }
                    object target=actor;string raw=property.Name;
                    if (raw is "fuel" or "max_fuel") target=actor.Gear;
                    if (raw.StartsWith("gear_",StringComparison.Ordinal)) { target=actor.Gear;raw=raw[5..]; }
                    string field=string.Concat(raw.Split('_').Select(static word=>char.ToUpperInvariant(word[0])+word[1..]));
                    if (target.GetType().GetField(field) is { } member) member.SetValue(target,member.FieldType==typeof(bool)?(object)property.Value.GetBoolean():member.FieldType==typeof(long)?(object)property.Value.GetInt64():member.FieldType==typeof(uint)?(object)property.Value.GetUInt32():property.Value.GetInt32());
                    else if (target.GetType().GetProperty(field) is { CanWrite:true } value) value.SetValue(target,property.Value.GetInt32());
                    else throw new Exception("Unbound native item fixture field: "+property.Name);
                }
            }
            // The fixture's mounted flag is the encounter body (retail entity byte), written above on the record.
            for(int body=0;body<BattleState.SlotCount;body++)if(state[body].Filled)state[body].SetBody(state[body].Character.Mounted);
            var itemInput=source.GetProperty("battle").GetProperty("items");state.Items.Item=itemInput.GetProperty("item").GetInt32();state.Items.ResultMask=itemInput.GetProperty("result_mask").GetInt32();
            if (source.TryGetProperty("battle_formations",out var formations)) foreach (var entry in formations.EnumerateObject()) state.Formations[int.Parse(entry.Name)]=new() { Count=entry.Value.GetProperty("count").GetInt32(),MemberMask=entry.Value.GetProperty("member_mask").GetInt32() };
            CommandResult result;
            if (kind=="effect")
            {
                state.Items.Message=itemInput.GetProperty("message").GetInt32();int target=test.GetProperty("target").GetInt32();
                foreach (var value in source.GetProperty("battle").GetProperty("ability_targets").GetProperty(target.ToString()).EnumerateObject()) state[target].RecordDescriptors[int.Parse(value.Name)]=value.Value.GetInt32();
                var raw=test.GetProperty("record");int descriptor=raw[4].GetInt32()|(raw[5].GetInt32()<<8),flags=raw[10].GetInt32()|(raw[11].GetInt32()<<8),mask=raw[12].GetInt32()|(raw[13].GetInt32()<<8);
                var command=new CombatCommand(CombatOperation.ItemEffect,state[0],state[target],ModifierTarget:state[3],Item:new(descriptor,raw[8].GetInt32(),flags,mask,0));bool apply=test.GetProperty("apply").GetBoolean();
                long before=GC.GetAllocatedBytesForCurrentThread();result=executor.ExecuteImmediate(world,command);
                if (result.Succeeded && apply) { state.HealBaseStats=true;result=executor.ExecuteImmediate(world,new CombatCommand(CombatOperation.ApplyDamage)); }
                bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
            }
            else if (kind=="transaction")
            {
                state.Items.Message=itemInput.GetProperty("message").GetInt32();
                foreach (var actor in source.GetProperty("battle").GetProperty("ability_targets").EnumerateObject()) foreach (var mode in actor.Value.EnumerateObject()) state[int.Parse(actor.Name)].RecordDescriptors[int.Parse(mode.Name)]=mode.Value.GetInt32();
                var itemView=itemInput.GetProperty("inventory");state.Items.Count=itemView.GetProperty("count").GetInt32();var order=itemView.GetProperty("order");for (int index=0;index<48;index++) state.Items.Order[index]=order[index].GetInt32();
                var raw=test.GetProperty("record");var definition=new BattleItem(raw[4].GetInt32()|(raw[5].GetInt32()<<8),raw[8].GetInt32(),raw[10].GetInt32()|(raw[11].GetInt32()<<8),raw[12].GetInt32()|(raw[13].GetInt32()<<8),raw[14].GetInt32()|(raw[15].GetInt32()<<8));
                var command=new CombatCommand(CombatOperation.ItemTransaction,state[4],state[3],Mask:test.GetProperty("mask").GetInt32(),Variable:state.Items.Item,ModifierTarget:state[3],Item:definition);
                int repeats=test.GetProperty("repeats").GetInt32();result=CommandResult.Success;
                long before=GC.GetAllocatedBytesForCurrentThread();
                for (int repeat=0;repeat<repeats;repeat++) { result=executor.ExecuteImmediate(world,command);if (!result.Succeeded) break; }
                bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
            }
            else
            {
                state.Items.ConsumeRequested=1;
                long before=GC.GetAllocatedBytesForCurrentThread();
                result=itemInput.GetProperty("requested").GetInt64()==itemInput.GetProperty("completed").GetInt64()?executor.ExecuteImmediate(world,new CombatCommand(CombatOperation.ConsumeItem)):CommandResult.Success;
                bytes+=GC.GetAllocatedBytesForCurrentThread()-before;
            }
            if (!result.Succeeded) throw new Exception(name+": "+result.Error);
            foreach (var expectation in test.GetProperty("expected").EnumerateArray())
            {
                var path=expectation.GetProperty("path");var expected=expectation.GetProperty("value");object actual;
                string section=path[0].GetString()!;
                if (section=="battle_formations") actual=path[2].GetString()=="count"?state.Formations[int.Parse(path[1].GetString()!)].Count:state.Formations[int.Parse(path[1].GetString()!)].MemberMask;
                else if (section=="inventory") actual=world.Inventory.Quantity(int.Parse(path[1].GetString()!));
                else if (section=="inventory_slots")
                {
                    if (path.GetArrayLength()==3)
                    {
                        if (world.Inventory.Slot(int.Parse(path[1].GetString()!),int.Parse(path[2].GetString()!))!=expected.GetInt32()) throw new Exception(name+": original consumption changed ordered membership.");assertions++;continue;
                    }
                    for (int index=0;index<expected.GetArrayLength();index++) if (world.Inventory.Slot(0,index)!=expected[index].GetInt32()) throw new Exception(name+": original consumption changed ordered membership.");
                    assertions++;continue;
                }
                else if (section=="battle")
                {
                    string area=path[1].GetString()!;
                    actual=area switch {
                        "damage"=>path[3].GetString()=="type"?state.Damage[int.Parse(path[2].GetString()!)].Type:state.Damage[int.Parse(path[2].GetString()!)].Amount,
                        "damage_result_mask"=>state.DamageResultMask,
                        "heal_base_stats"=>state.HealBaseStats,
                        "hp_changed"=>state.HpChanged[int.Parse(path[2].GetString()!)],
                        "items"=>path[2].GetString() switch { "inventory"=>path[3].GetString()=="order"?state.Items.Order[int.Parse(path[4].GetString()!)]:state.Items.Count,"batch"=>state.Items.EffectId, "message"=>state.Items.Message,"result_mask"=>state.Items.ResultMask,"consume_completed"=>state.Items.ConsumeCompleted,"consume_failed"=>state.Items.ConsumeFailed,_=>throw new Exception("Unknown item assertion.") },
                        "ability_targets"=>path.GetArrayLength()==4?state[int.Parse(path[2].GetString()!)].RecordDescriptors[int.Parse(path[3].GetString()!)]:state[int.Parse(path[2].GetString()!)].RecordDescriptors,
                        _=>throw new Exception("Unknown battle item assertion.") };
                }
                else
                {
                    var actor=state[int.Parse(path[1].GetString()!)].Character;string raw=path[2].GetString()!;
                    if (raw=="status_timers") actual=actor.StatusTimers[int.Parse(path[3].GetString()!)];
                    else
                    {
                        object target=actor;if (raw is "fuel" or "max_fuel") target=actor.Gear;
                    if (raw.StartsWith("gear_",StringComparison.Ordinal)) { target=actor.Gear;raw=raw[5..]; }
                        string field=string.Concat(raw.Split('_').Select(static word=>char.ToUpperInvariant(word[0])+word[1..]));
                        actual=target.GetType().GetField(field)?.GetValue(target)??target.GetType().GetProperty(field)!.GetValue(target)!;
                    }
                }
                bool matches;
                if (actual is int[] modes) { matches=true;foreach (var entry in expected.EnumerateObject()) if (modes[int.Parse(entry.Name)]!=entry.Value.GetInt32()) matches=false; }
                else matches=expected.ValueKind is JsonValueKind.True or JsonValueKind.False?Convert.ToBoolean(actual)==expected.GetBoolean():Convert.ToInt64(actual)==expected.GetInt64();
                if (!matches) throw new Exception($"{name} {path}: expected {expected}, actual {actual}.");assertions++;
            }
            count++;
        }
        if (bytes!=0) throw new Exception("Native item calculations allocated managed memory: "+bytes);
        Console.WriteLine($"XENO_NATIVE_ITEMS_PASS cases={count} assertions={assertions} original_candidate=1 recovery=1 revive=1 timed_buffs=1 original_consumption=1 canonical_records=1 runtime_bytes={bytes}");
    }
}
