// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Combat;

namespace Xeno.Combat;

public sealed partial class XenogearsCombatRules
{
    private CommandResult ExecuteItem(XenoWorld world,in CombatCommand command,CommandExecutor<XenoWorld,CombatCommand> executor)
    {
        var battle=world.Battle!;var items=battle.Items;
        if (command.Operation==CombatOperation.BuildItemInventory)
        {
            Array.Clear(items.Order);items.Count=0;
            if (world.Inventory.Categories.Length==0) return CommandResult.Success;
            var inventory=world.Inventory.Categories[0];
            for (int index=0;index<inventory.Length;index++)
            {
                ref var stock=ref inventory[index];if (stock.Item<=0) continue;
                if (stock.Quantity==0) { stock=default;continue; }
                if (stock.Quantity>99) stock.Quantity=99;
                if (stock.Item<=48 && items.Count<48) items.Order[items.Count++]=stock.Item;
            }
            return CommandResult.Success;
        }
        if (command.Operation==CombatOperation.ItemTransaction)
        {
            int batchMask=command.Mask;
            if ((batchMask&~0x7ff)!=0 || command.Variable is <1 or >47 || world.Inventory.Quantity(command.Variable)<=0) return new(false,"The selected consumable is unavailable.");
            for (int slot=0;slot<11;slot++) if ((batchMask&(1<<slot))!=0 && !battle[slot].Filled) return new(false,"The item target has retired.");
            // Validate the load-bound definition and duration context before any mutation.
            int batchFlags=command.Item.Flags;
            if (!command.Item.Supported) return new(false,"Unsupported original consumable effect.");
            if (command.Attacker==null || !command.Attacker.Filled || !ReferenceEquals(battle[command.Attacker.Slot],command.Attacker)) return new(false,"Invalid item caster.");
            if ((batchFlags&0xc000)==0 && (batchFlags&0xe00)!=0 && (command.ModifierTarget==null || !command.ModifierTarget.Filled || !ReferenceEquals(battle[command.ModifierTarget.Slot],command.ModifierTarget))) return new(false,"Invalid item duration context.");
            items.Item=command.Variable;
            Array.Clear(battle.HpChanged);
            foreach (ref var packet in battle.Damage.AsSpan()) { packet.Type=-1;packet.Amount=0; }
            for (int slot=0;slot<11;slot++) if ((batchMask&(1<<slot))!=0)
            {
                var result=executor.ExecuteChild(world,command with { Operation=CombatOperation.ItemEffect,Target=battle[slot] });if (!result.Succeeded) return result;
            }
            items.EffectId=(items.ResultMask&0x8000)!=0?0xc2:command.Item.Effect;
            items.ConsumeRequested=checked(items.ConsumeRequested+1);
            var consumed=executor.ExecuteChild(world,new CombatCommand(CombatOperation.ConsumeItem));if (!consumed.Succeeded) return consumed;
            if (items.ConsumeFailed) return new(false,"The item inventory changed during its synchronous command.");
            battle.HealBaseStats=true;
            try { return executor.ExecuteChild(world,new CombatCommand(CombatOperation.ApplyDamage)); }
            finally { battle.HealBaseStats=false; }
        }
        if (command.Operation==CombatOperation.ConsumeItem)
        {
            if (items.ConsumeRequested==items.ConsumeCompleted) return CommandResult.Success;
            if (items.ConsumeRequested!=items.ConsumeCompleted+1) return new(false,"Invalid item consumption receipt.");
            items.ConsumeFailed=false;
            if ((items.ResultMask&0x8000)==0)
            {
                int item=items.Item,index=-1;
                if (world.Inventory.Categories.Length>0) for (int slot=0;slot<world.Inventory.Categories[0].Length;slot++) if (world.Inventory.Categories[0][slot].Item==item) { index=slot;break; }
                if (item<=0 || index<0 || world.Inventory.Categories[0][index].Quantity<=0) items.ConsumeFailed=true;
                else
                {
                    ref var stock=ref world.Inventory.Categories[0][index];stock.Quantity--;
                    if (stock.Quantity==0)
                    {
                        stock=default;
                        for (int slot=0;slot<items.Order.Length;slot++) if (items.Order[slot]==item) { items.Order[slot]=0;if (items.Count>0) items.Count--;break; }
                    }
                }
            }
            items.ConsumeCompleted=items.ConsumeRequested;return CommandResult.Success;
        }
        var caster=command.Attacker;
        if (caster==null || !ReferenceEquals(battle[caster.Slot],caster) || command.Operation==CombatOperation.ItemEffect && !caster.Filled) return new(false,"Invalid item caster.");
        var definition=command.Item;
        if (command.Operation==CombatOperation.SelectAbilityTargets)
        {
            int descriptor=command.Mask;
            // Scope nibble 0 (one), 1 (all) or 2 (the cursor target's row, 80084d28); 80085084 does nothing for any other.
            if ((descriptor&~0xf003)!=0 || (descriptor&3)==3 || caster.Slot>=3) return new(false,"Unsupported original ability target descriptor.");
            var selection=battle.AbilityTargets;Array.Fill(selection.Order,-1);selection.Count=selection.CandidateCount=selection.Mask=0;selection.Default=-1;
            bool revival=(descriptor&0x8000)!=0,opponents=(descriptor&0x1000)!=0,both=(descriptor&0x2000)!=0;
            for (int ordinal=0;ordinal<11;ordinal++)
            {
                int slot=revival?ordinal:opponents?(ordinal<8?ordinal+3:ordinal-8):ordinal;
                if (!both && (opponents?slot<3:slot>=3)) continue;
                var candidate=battle[slot];if (!selection.Candidate(candidate,revival)) continue;
                selection.CandidateCount++;
                if (revival && ((candidate.Mounted?candidate.Character.Gear.Status7c:candidate.Character.Status7c)&0x8000)==0) continue;
                selection.Order[selection.Count++]=slot;selection.Mask|=1<<slot;if (revival) selection.Default=slot;
            }
            if (!revival) selection.Default=selection.Order[0];
            if (!revival && (descriptor&0x4000)!=0) { Array.Fill(selection.Order,-1);selection.Count=0;selection.Default=caster.Slot;selection.Mask=1<<caster.Slot; }
            return CommandResult.Success;
        }
        var recipient=command.Target;
        if (recipient==null || !ReferenceEquals(battle[recipient.Slot],recipient) || !recipient.Filled) return new(false,"Invalid item recipient.");
        int flags=definition.Flags,factor=definition.Factor,mask=definition.StatusMask;
        if (!definition.Supported) return new(false,"Unsupported original consumable effect.");
        if ((flags&0xc000)==0 && (flags&0xe00)!=0 && (command.ModifierTarget==null || !ReferenceEquals(battle[command.ModifierTarget.Slot],command.ModifierTarget) || !command.ModifierTarget.Filled)) return new(false,"Invalid item duration context.");
        var actor=recipient.Character;ref var damage=ref battle.Damage[recipient.Slot];
        if ((flags&0xc000)!=0)
        {
            if ((flags&0x8000)!=0) { damage.Type=(actor.Status36&0x8000)!=0?0:2;damage.Amount=factor*50*((actor.Status86&0x80)!=0?2:1); }
            if ((flags&0x4000)!=0) { damage.Type=3;damage.Amount=factor*10; }
            return CommandResult.Success;
        }
        if ((actor.EntityFlags&0x80)!=0) { items.ResultMask|=0x8000;items.Message=0x30;return CommandResult.Success; }
        if ((flags&0x2000)!=0) actor.Status7c&=0x8000;
        if ((flags&0x1000)!=0) { actor.Status80=0;actor.CommandsEnabled&=0xffdf; }
        if ((flags&0x100)!=0)
        {
            // 80098f54..80098f64: an ether item on a command-loadout-2 recipient calls 8009ac48(slot, 0).
            if (actor.CommandLoadout==2) RestoreDescriptors(battle,recipient);
            actor.Status7c=actor.Status80=actor.Status84=actor.Status88=actor.Status8c=0;
            actor.Hp=unchecked((ushort)(unchecked((int)actor.CombatMaxHp*factor)/10));items.ResultMask|=1<<recipient.Slot;
            // Retail 800722cc..800722e0: a revived combatant (800d2c9e) clears its dead ready mark (-1/0xff) and reloads readiness from ReadinessSaved.
            recipient.ReadinessReady=0;recipient.Readiness=recipient.ReadinessSaved;
        }
        for (int lane=0;lane<3;lane++)
        {
            int flag=lane==0?0x800:lane==1?0x400:0x200,group=lane==0?5:lane==1?7:9;
            if ((flags&flag)==0) continue;
            if (lane==0) actor.Status84|=mask;else if (lane==1) actor.Status88|=mask;else actor.Status8c|=mask;
            int families=lane==2?2:1;
            for (int family=0;family<families;family++)
            {
                if (lane==2)
                {
                    int bits=family==0?0xf000:0xf00;
                    if ((mask&bits)==0 || (actor.Status8e&bits)!=0) continue;
                    actor.Status8c=(actor.Status8c&(65535^bits))|mask;
                }
                var timed=executor.ExecuteChild(world,new CombatCommand(CombatOperation.StatusDuration,caster,recipient,Group:group,Mask:mask,Duration:5,ModifierTarget:command.ModifierTarget));
                if (!timed.Succeeded) return timed;
                int message=(group,mask) switch { (5,0x8000)=>14,(5,0x4000)=>15,(5,0x2000)=>16,(5,0x1000)=>17,(5,0x800)=>18,(5,0x1800)=>19,(7,0x8000)=>21,(7,0x4000)=>22,(7,0x1000)=>24,(7,2 or 8)=>25,(7,1 or 4)=>26,(9,0x8000)=>27,(9,0x4000)=>28,(9,0x2000)=>29,(9,0x1000)=>30,(9,0x400)=>31,(9,0x800)=>32,(9,0x100)=>33,(9,0x200)=>34,_=>-1 };
                if (message>=0) items.Message=message;
            }
        }
        if ((flags&0x20)!=0) actor.Status7e|=0x3f7c;
        if ((flags&0x10)!=0) actor.Status7e|=0xfffe;
        if ((flags&8)!=0)
        {
            switch (factor) { case 0:actor.Status84=0;break;case 1:actor.Status86=0;break;case 2:actor.Status88=0;break;case 3:actor.Status8a=0;break;case 4:actor.Status8c=0;break;case 5:actor.Status8e=0;break; }
            if (factor is 0 or 2 or 4) items.Message=0x35+factor/2;
        }
        return CommandResult.Success;
    }
}
