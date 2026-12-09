// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Combat;

namespace Xeno.Combat;

/// <summary>
/// Retail US Gear calculation driver (8009c198). 80094230 routes every mounted
/// attacker here; its kind table at 800c34dc is separate from the on-foot one.
/// </summary>
public sealed partial class XenogearsCombatRules
{
    // Retail 80097d5c folds a party Gear's part bonuses into its encounter record
    // (70+=40, 72+=42, 9c+=4c, 9f+=4d, 9e+=54, 98+=4e-4a, 3f=74+56). Enemy records are used as stored.
    // +3f is replaced, not added to: 80098460..800984ac store +74 (the Gear's own power attribute, which no routine
    // writes) plus +56, so the value a recalculation left in +3f (801d6150: the engine's byte 14) never reaches a party Gear's offence.
    /// <summary>Whether the setup fold of +70h / +72h / +98h stands: party slots only, and not for command loadout 7, whose
    /// Gear 800986d8..800987b8 rebuilds after the fold (<see cref="RebuildLoadoutSevenGear"/>).</summary>
    internal static bool FoldsGearParts(BattleParticipant actor)=>actor.Slot<3 && actor.Character.CommandLoadout!=7;
    internal static int GearArmour(BattleParticipant actor)=>FoldsGearParts(actor)?unchecked((ushort)(actor.Character.Gear.Armour+actor.Character.Gear.ArmourBonus)):actor.Character.Gear.Armour;
    internal static int GearEtherDefence(BattleParticipant actor)=>FoldsGearParts(actor)?unchecked((ushort)(actor.Character.Gear.EtherDefence+actor.Character.Gear.EtherDefenceBonus)):actor.Character.Gear.EtherDefence;
    private static int GearAttribute74(GearState gear)=>gear.Attribute74>=0?gear.Attribute74:throw new InvalidOperationException($"Gear {gear.Id} has no +74 power attribute: its save predates the field and no kernel block has been read (GearKernelRecords).");
    internal static int GearPowerScale(BattleParticipant actor)=>actor.Slot<3?unchecked((byte)(GearAttribute74(actor.Character.Gear)+actor.Character.Gear.Attribute56)):actor.Character.Gear.PowerScale;
    /// <summary>800982bc..800982d0: Gear +98 gains +4e less the weight penalty +4a; 80098af8 reads it for the reload roll.
    /// The battle start 8009892c then caps a party Gear's folded +98 at 16 (80098a04..80098a24).</summary>
    internal static int GearAgility(BattleParticipant actor)=>FoldsGearParts(actor)?Math.Min(16,(int)unchecked((byte)(actor.Character.Gear.Agility+actor.Character.Gear.Attribute4e-actor.Character.Gear.WeightPenalty))):actor.Character.Gear.Agility;

    /// <summary>
    /// Retail 8009892c (80071308, once the opening event has returned), after the per-slot pass the encounter's party loop
    /// holds (+7ah into 800c3aa4, the Gear +98h cap of <see cref="GearAgility"/>; the subtrahends 800d2d10 are battle BSS
    /// nothing writes): character 8's record +5ah becomes 7 and, when its Gear command word (+16dah) has 2000h, its second
    /// ability word (+16c2h) gains 800h. While story progress (variable 0, 8006ef64) is below bbh the campaign's Gear records
    /// are put back: +74h of Gears 0 and 1 (Weltall) becomes 10 (the rebalanced program 16, 80098a88), of 11, 12 9, of 13 8,
    /// of 14, 15 12; Gear 13's +2 58h, Gear 7's +3 0, Gear 15's +8 28h.
    /// </summary>
    internal static void BattleStartRecords(XenoWorld world,BattleState battle)
    {
        if(world.Roster.TryGet(8,out var maria))
        {
            maria.Agility=7;
            if((maria.GearCommandFlags&0x2000)!=0)maria.Abilities1|=0x800;
        }
        if(world.Variables.Read(0,false)>=0xbb)return;
        int weltall=battle.Program.WeltallPowerRebalanced?0x10:0xa;
        GearRecordByte(world,0,0x74,weltall);GearRecordByte(world,1,0x74,weltall);
        GearRecordByte(world,11,0x74,9);GearRecordByte(world,12,0x74,9);GearRecordByte(world,13,0x74,8);
        GearRecordByte(world,14,0x74,0xc);GearRecordByte(world,15,0x74,0xc);
        GearRecordByte(world,13,0x2,0x58);GearRecordByte(world,7,0x3,0);GearRecordByte(world,15,0x8,0x28);
    }

    /// <summary>One byte of a campaign Gear record: a loaded record's typed field, otherwise the carried save record, which
    /// owns the bytes of a record nothing has loaded (+74h also on the record object, which resolves it lazily).</summary>
    private static void GearRecordByte(XenoWorld world,int id,int offset,int value)
    {
        var gear=world.Gears[id];
        switch(offset)
        {
            case 0x74:gear.Attribute74=value;break;
            case 0x2:if(world.GearRecordLoaded(id))gear.FrameId=value;break;
            case 0x3:if(world.GearRecordLoaded(id))gear.EngineId=value;break;
            case 0x8:if(world.GearRecordLoaded(id))gear.ArmourId=value;break;
            default:throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if(!world.GearRecordLoaded(id) && world.RecordCarried is { } carried)carried[XenoMemoryCard.GearRecords+id*XenoMemoryCard.GearRecordSize+offset]=(byte)value;
    }
    internal static int GearAim(BattleParticipant actor)=>unchecked((sbyte)(actor.Slot<3?actor.Character.Gear.FrameAttribute9f+actor.Character.Gear.PowerBonus:actor.Character.Gear.FrameAttribute9f));
    internal static int GearGrazeGuard(BattleParticipant actor)=>actor.Slot<3?unchecked((byte)(actor.Character.Gear.FrameAttribute9c+actor.Character.Gear.AccuracyBonus)):actor.Character.Gear.FrameAttribute9c;
    internal static int GearEtherAmplifier(BattleParticipant actor)=>actor.Slot<3?unchecked((byte)(actor.Character.Gear.FrameAttribute9e+actor.Character.Gear.Attribute54)):actor.Character.Gear.FrameAttribute9e;

    /// <summary>Retail 80096fbc: the attack term shared by the on-foot and Gear result handlers.</summary>
    private static bool Offence(XenoWorld world,BattleState battle,in CombatCommand arguments,BattleParticipant attacker,BattleParticipant target,out int offence,out string? error)
    {
        var a=attacker.Character;var t=target.Character;var gear=a.Gear;error=null;offence=0;bool ether=(arguments.AttackFlags&0x100)!=0;
        int aAccuracy=a.Status84|a.Status86,aPower=a.Status88|a.Status8a,aElement=a.Status8c|a.Status8e;
        int factor=4+((aAccuracy&0x2000)!=0?1:0)-((a.Status7c&0x200)!=0?1:0);
        if(!ether && !attacker.Mounted && (aAccuracy&0x400)!=0)
        {
            int divisor=unchecked((int)a.CombatMaxHp)/10;
            if(divisor==0){error="Integer division by zero.";return false;}
            factor+=10-unchecked((int)a.Hp)/divisor;
        }
        // Mounted power comes from the pilot-owned Gear, without the on-foot attack/desperation multiplier.
        offence=attacker.Mounted
            ?gear.EngineOutput*(GearPowerScale(attacker)+(((gear.Status80|gear.Status82)&0x1000)!=0?2:0))
            :a.CombatAttack*(factor&255)/4;
        // Record flag 20h (800972f4) zeroes this attack term; the power mode then combines only the weapon powers.
        if((arguments.AttackFlags&0x20)!=0)offence=0;
        int components=arguments.PowerComponents,componentPower=0;
        if(components!=0)
        {
            // 80096fbc: bits 08h (on foot) and 18h (mounted) add stack bytes the routine never filled; the sum is used only by
            // power mode 0 (800973cc) and a non-ether mode 2 (800973a0). Mode 1 and an ether mode 2 discard it (80097340, 80097394).
            bool sumUsed=arguments.PowerMode==0 || arguments.PowerMode==2 && !ether;
            if(sumUsed && (components&(attacker.Mounted?0x18:0x08))!=0){error="Unsupported physical power component selector.";return false;}
            if((components&0x80)!=0)componentPower+=attacker.Mounted?gear.PowerTrait0:a.PowerTrait0;
            if((components&0x40)!=0)componentPower+=attacker.Mounted?gear.PowerTrait1:a.PowerTrait1;
            if((components&0x20)!=0)componentPower+=attacker.Mounted?gear.PowerTrait2:a.PowerTrait2;
            if((components&0x10)!=0)componentPower+=a.PowerTrait3;
            if((aElement&1)!=0)componentPower+=componentPower/2;
        }
        if(arguments.PowerMode==1)
        {
            int etherFactor=4+((aPower&0x8000)!=0?1:0)-((a.Status80&0x400)!=0?1:0);
            offence=a.CombatEther;
            if(ether)offence=offence*(etherFactor&255)/4*((aPower&0x2000)!=0?2:1);
            componentPower=0;
        }
        else if(arguments.PowerMode==2)
        {
            // Power mode 2 (80097348..800973c8, record +1ah): an attacker entity (800c3e00) of command loadout 4 (a gun) takes six tenths of its weapon
            // powers (componentPower*6/10, 0x66666667 >> 2 of 6x); an ether record (flag 100h) scales the Ether term
            // (800971a4..80097210: Ether * (4 + 8000h - 400h) / 4, doubled by 2000h) instead of attack plus weapons.
            if(a.CommandLoadout==4)componentPower=(componentPower&0xffff)*6/10;
            if(ether)
            {
                int etherFactor=4+((aPower&0x8000)!=0?1:0)-((a.Status80&0x400)!=0?1:0);
                int product=(a.CombatEther&0xffff)*(etherFactor&255);
                int term=product/4;if((aPower&0x2000)!=0)term=(term&0xffff)<<1;
                // Rebalanced 800973b4..800973c8: the twentieth becomes hi(x * 66670000h) plus the stale a0 (the Ether
                // product, or 66666667h after the command-loadout-4 test) shifted right by 3.
                offence=battle.Program.OffencePowerModeTwoRebalanced
                    ?RebalancedTwentieth((term&0xffff)*arguments.Power,a.CommandLoadout==4?0x66666667:product)
                    :unchecked((ushort)((term&0xffff)*arguments.Power/20));
            }
            else if(battle.Program.OffencePowerModeTwoRebalanced)
            {
                // Rebalanced 8009b3c0: record flag 2000h takes the attacker's Ether byte (+5bh) in place of the weapon powers;
                // the power (+11h) is the stale a0 the twentieth adds.
                int sum=((arguments.AttackFlags&0x2000)!=0?a.CombatEther&0xff:componentPower&0xffff)+(offence&0xffff);
                offence=RebalancedTwentieth(sum*arguments.Power,arguments.Power);
            }
            else offence=unchecked((ushort)(((offence+componentPower)&0xffff)*arguments.Power/20));
        }
        else offence=unchecked((ushort)(arguments.PowerMode==2?(offence+componentPower)*arguments.Power/20:offence+componentPower));
        if(!arguments.Party)return true;
        // Party-only tail (800973d0..800975fc): command loadout 7's party-danger and critical boost (8009b46c), record element
        // bit 20h (or loadout 4) against the target's weakness word, loadout 8's Ether amplifier, loadout 10, element 10h.
        if(a.CommandLoadout==7)offence=DangerCritical(world,battle,a,offence);
        if((arguments.Element&0x20)!=0 || a.CommandLoadout==4)
        {
            if((t.Status38&0x20)!=0)offence=unchecked((ushort)(offence+(offence>>2)));
            if((t.Status38&0x60)==0x60)offence=unchecked((ushort)(offence+(offence>>2)));
        }
        // 800974a4..80097548: an on-foot loadout-8 ether record scales by the Gear's Ether amplifier (entity +142h, Gear +9eh).
        if(a.CommandLoadout==8 && !attacker.Mounted && ether)
        {
            int scaled=(offence&0xffff)*GearEtherAmplifier(attacker);
            offence=unchecked((ushort)((scaled<0?scaled+3:scaled)>>2));
        }
        if(a.CommandLoadout==10)offence=unchecked((ushort)(offence+offence/5));
        if((arguments.Element&0x10)!=0 && (t.Status38&0x10)!=0)
        {
            offence=unchecked((ushort)(offence+(offence>>2)));offence=unchecked((ushort)(offence+(offence>>2)));
        }
        return true;
    }

    /// <summary>8009b46c(&amp;offence): each party slot of command loadout 0 or 3 below half its HP, and again below a quarter
    /// (a mounted slot's Gear HP), adds half the offence; then a roll below 10 (60 with trait +32h 200h) multiplies it by 3/2
    /// (4/2 with trait 400h). The rebalanced program rolls below 25 and 100 (8009b5b0, 8009b604).</summary>
    private static int DangerCritical(XenoWorld world,BattleState battle,CharacterState actor,int offence)
    {
        int count=0;
        for(int slot=0;slot<3;slot++)
        {
            var member=battle[slot];if(!member.Filled)continue;
            if(member.Character.CommandLoadout is not (0 or 3))continue;
            ulong hp=unchecked((ulong)member.Hp),maximum=unchecked((ulong)member.MaxHp);
            if(hp<maximum>>1)count++;
            if(hp<maximum>>2)count++;
        }
        offence&=0xffff;
        if(count!=0)offence=unchecked((ushort)(offence+count*(offence>>1)));
        bool rebalanced=battle.Program.DangerCriticalRebalanced;
        int chance=(actor.Status32&0x200)!=0?(rebalanced?100:60):(rebalanced?25:10),factor=(actor.Status32&0x400)!=0?4:3;
        if(Roll(world)%100<chance)offence=unchecked((ushort)((factor*offence)>>1));
        return offence;
    }

    private static int RebalancedTwentieth(int product,int addend)=>unchecked((ushort)((uint)((int)(((long)product*0x66670000)>>32)+addend)>>3));

    /// <summary>Retail 80097610: the defence term shared by both result handlers.</summary>
    private static int Defence(BattleState battle,in CombatCommand arguments,BattleParticipant target)
    {
        var t=target.Character;bool ether=(arguments.AttackFlags&0x100)!=0;
        var rule=battle.Program.FootDefence;
        int armour=target.Mounted?GearArmour(target):t.Armour;
        // Rebalanced 80083154: a Gear's armour (+70h) loses half under +80h|+82h bit 2000h.
        if(target.Mounted && rule==Xeno.Disc.FootDefenceRule.Rebalanced && ((t.Gear.Status80|t.Gear.Status82)&0x2000)!=0)armour-=armour>>1;
        int defenceByte=t.CombatDefence,accuracy=t.Status84|t.Status86;
        if(!ether && !target.Mounted)
        {
            // Rebalanced 80095c2c: the defence byte * (6 under +84h|+86h bit 4000h, else 4, less 2 under +7ch bit 40h) / 4,
            // before the retail boost.
            if(rule==Xeno.Disc.FootDefenceRule.Rebalanced)defenceByte=(defenceByte&0xffff)*(((accuracy&0x4000)!=0?6:4)-((t.Status7c&0x40)!=0?2:0))/4;
            // 80097698..8009772c: the +84h|+86h boost of the defence byte (bit 100h; the bug-fix patch tests 4000h) applies only to a
            // record without the ether flag.
            if((accuracy&(rule==Xeno.Disc.FootDefenceRule.DefenceUpFixed?0x4000:0x100))!=0)defenceByte=(defenceByte&0xffff)*3/2;
        }
        int defence=target.Mounted?armour:defenceByte+armour;
        // 800976a0..800976c4: +88h|+8ah bit 4000h raises an ether record's Ether defence by half. The rebalanced routine
        // (800976b4, 80095c8c) computes its factor into a register it then discards: the Ether defence is used as read.
        if(arguments.DefenceMode==1)defence=t.CombatEtherDefence*(rule!=Xeno.Disc.FootDefenceRule.Rebalanced && ether && ((t.Status88|t.Status8a)&0x4000)!=0?3:2)/2;
        defence=unchecked((ushort)defence);
        int dead=0;
        for(int slot=0;slot<3;slot++)if(battle[slot].Filled && (battle[slot].Character.Status7c&0x8000)!=0)dead++;
        int traits=t.Status32;
        if(!target.Mounted && dead>0)
        {
            if(!ether && (traits&4)!=0)defence=unchecked((ushort)(defence*(4-dead)/4));
            if(!ether && (traits&2)!=0)defence=unchecked((ushort)(defence*(dead+2)/2));
            if((traits&1)!=0)defence=unchecked((ushort)(defence*(dead+2)/2));
        }
        return defence;
    }

    /// <summary>Retail 80096494: weapon/record element against weakness and resistance, then the trait-10h scalings.</summary>
    private static void ElementModifier(BattleState battle,in CombatCommand arguments,BattleParticipant attacker,BattleParticipant target,ref int offence,ref int defence,ref int hit)
    {
        var a=attacker.Character;var t=target.Character;bool ether=(arguments.AttackFlags&0x100)!=0;
        int attackElements=attacker.Mounted?a.Gear.Status84|a.Gear.Status86:a.Status8c|a.Status8e;
        int targetElements=target.Mounted?t.Gear.Status84|t.Gear.Status86:t.Status8c|t.Status8e;
        int weaponElement=attackElements>>12;
        int element=(arguments.Element&0x3f)!=0?arguments.Element&0x3f:weaponElement,resistance=(targetElements>>8)&15;
        int weak=t.Status38&element&63;int elementFactor=weak!=0?((t.Status38&0x40)!=0?18:15)+((element&weaponElement)!=0?2:0):10;
        if((resistance&element)!=0)
        {
            int reduction=(targetElements&4)!=0?6:3;
            if(ether){elementFactor-=reduction;if((targetElements&8)!=0)hit=4;}
            if((targetElements&2)!=0){elementFactor-=reduction;if((targetElements&8)!=0)hit=4;}
        }
        if(element==2 && (resistance&1)!=0 || element==1 && (resistance&2)!=0 || element==4 && (resistance&8)!=0 || element==8 && (resistance&4)!=0)elementFactor+=3;
        offence=unchecked((ushort)(offence*Math.Max(1,elementFactor)/10));
        // Rebalanced 80095cdc / 80095d14: an elemental attack (record or weapon element) meets a defence factor of 10, raised
        // by 2 under the target's +88h bit 800h (a Gear's +80h bit 100h) and lowered by 2 under 400h (4000h).
        if(battle.Program.ElementDefenceRebalanced && element!=0)
        {
            int status=target.Mounted?t.Gear.Status80:t.Status88,defenceFactor=10;
            if((status&(target.Mounted?0x100:0x800))!=0)defenceFactor+=2;
            if((status&(target.Mounted?0x4000:0x400))!=0)defenceFactor-=2;
            defence=unchecked((ushort)(defence*defenceFactor/10));
        }
        if((a.Status32&16)!=0)offence=unchecked((ushort)(offence+offence/5));
        if((t.Status32&16)!=0)defence=unchecked((ushort)(defence+defence/5));
    }

    private static int Roll(XenoWorld world)
    {
        return world.NextRandom();
    }

    /// <summary>Retail 8009d3a0: 1 hit, 2 graze, 3 miss.</summary>
    private static int GearHit(XenoWorld world,in CombatCommand arguments,BattleParticipant attacker,BattleParticipant target,out string? error)
    {
        error=null;var a=attacker.Character;var t=target.Character;var aGear=a.Gear;var tGear=t.Gear;int flags=arguments.AttackFlags;
        if((flags&0x200)!=0 && (t.Status34&8)!=0)return 3;
        if((flags&0x1000)!=0 || ((t.Status84|t.Status86)&0x100)!=0)return 3;
        if((t.Status7c&0x2000)!=0 || (t.Status80&0x1000)!=0 || (flags&0x8000)!=0)return 1;
        // 8009d474..8009d4ac: 8006f8ea + id is the save's Gear ammunition table (save +22b6h + id; id 0 reads the record
        // flags' low byte, always zero). The Gear's aim +9fh joins the pilot's hit only while the primary weapon's (+4) byte is 0.
        int ammunition=world.AmmunitionByte(0x22b6+aGear.PrimaryWeaponId);
        int hit=a.CombatHit+(ammunition==0?GearAim(attacker):0),evade=t.CombatEvade,targetAim=GearAim(target);
        if(targetAim!=0)evade+=unchecked((int)((uint)(targetAim+(targetAim<0?1:0))>>1));
        // 8009d4e0..8009d550: a command-loadout-4 pilot misses when the record's power component 80h (the primary weapon)
        // has no ammunition, or component 20h (the tertiary weapon, Gear +7).
        if(a.CommandLoadout==4)
        {
            if((arguments.PowerComponents&0x80)!=0 && ammunition==0)return 3;
            if((arguments.PowerComponents&0x20)!=0 && world.AmmunitionByte(0x22b6+aGear.TertiaryWeaponId)==0)return 3;
        }
        if(((aGear.Status80|aGear.Status82)&0x800)!=0){int half=unchecked((short)hit);hit+=(half+(half<0?1:0))>>1;}
        int blind=(aGear.Status7c&0x10)!=0?0x3c:0,exposed=0;
        if(target.Mounted)
        {
            if(((tGear.Status80|tGear.Status82)&0x400)!=0){int half=unchecked((short)evade);evade+=(half+(half<0?1:0))>>1;}
            if((tGear.Status7c&0x10)!=0)exposed=0x1e;
            if((tGear.Status7c&0xc00)!=0)return 1;
        }
        else
        {
            int half=unchecked((short)hit);hit=unchecked((int)((uint)(half+(half<0?1:0))>>1));
            if(((t.Status84|t.Status86)&0x800)!=0){int quick=unchecked((short)evade);evade+=(quick+(quick<0?1:0))>>1;}
        }
        if((t.EntityFlags&1)!=0)return Roll(world)%100<95?2:1;
        int difference=unchecked(hit+arguments.HitModifier-evade),guard=t.Status84|t.Status86;
        if((guard&0x20)!=0)return unchecked((short)(Roll(world)%100-difference))<50?1:3;
        if((guard&0x40)!=0)return unchecked((short)(Roll(world)%100-difference))<50?1:2;
        int threshold=unchecked((short)(exposed+0x55-blind));
        if(unchecked((short)(Roll(world)%100-difference))>=threshold)return 3;
        return unchecked((short)(Roll(world)%100-difference))<threshold?1:2;
    }

    /// <summary>
    /// Retail 8009dbfc for a mounted target: the record selector (group +1dh, mask +1eh, accuracy +1ch, duration = power
    /// +11h) or the attacker's weapon rider. The recipient's Gear record is 800d2dc8 (Gear), its entity 800c3e34 (pilot);
    /// entity +15ch is <see cref="CharacterState.StopTicks"/>, +15dh.. the timers <see cref="CharacterState.StatusTimers"/>.
    /// Nothing happens without the mounted bit (entity +15ah bit 80h) or when the roll rand()%100 exceeds the accuracy;
    /// otherwise the group selects (groups the switch does not name change nothing and still count as applied):
    /// 0 conditions of Gear +7c (refused when Gear +7e holds the mask), 1 Gear +80 (a raise cancels the opposite lowering,
    /// masks 5 / 0ah), 3 Gear +84 against +86, 0ah clears Gear +84 bits, 0bh the armour loss +99h, 0eh clears +80/+84 (mask
    /// 1 also +82/+86), 0fh / 10h clear / set Gear +7c bit 1 with pilot +7c bit 80h. Groups 0ch / 0dh store a damage result
    /// in the recipient's packet (800c34b0 + 5fa0h + slot = 0, + 5f6ch + slot*4 = the unsigned Gear HP +60h / mask, or
    /// Gear HP - 1).
    /// </summary>
    private static bool GearStatus(XenoWorld world,BattleParticipant target,ref DamagePacket packet,int accuracy,int group,int mask,int duration,out string? error)
    {
        error=null;if(!target.Mounted)return false;
        if(unchecked((sbyte)accuracy)<Roll(world)%100)return false;
        var pilot=target.Character;var gear=pilot.Gear;var timers=pilot.StatusTimers;duration&=255;mask&=0xffff;
        // 8009dd14..8009ddd4: cancellations that end the selector.
        if(group==0 && (mask&0x20)!=0 && (gear.Status80&0x8000)!=0){gear.Status80&=0x7fff;pilot.Status84&=0x7fff;return true;}
        if(group==1 && (mask&0xa)!=0 && (gear.Status80&5)!=0){gear.Status80&=0xfffa;return true;}
        if(group==1 && (mask&0xa)==0 && (mask&5)!=0 && (gear.Status80&0xa)!=0){gear.Status80&=0xfff5;return true;}
        switch(group)
        {
            case 0:
                // 8009dde0..8009df28: the record's power is the condition's timer.
                if((gear.Status7e&mask)!=0)return false;
                switch(mask)
                {
                    case 0x400:pilot.StopTicks=duration;gear.Status7c&=0xfbff;pilot.Status7c|=0x2000;break;
                    case 0x1000:gear.Status7c&=0xefff;pilot.Status80|=0x2000;break;
                    case 0x200:timers[0]=duration;break;
                    case 0x100:timers[1]=duration;break;
                    case 0x80:timers[2]=duration;break;
                    case 0x20:timers[3]=duration;pilot.Status7c|=0x1000;break;
                    case 0x10:timers[4]=duration;break;
                }
                gear.Status7c=(gear.Status7c|mask)&0xffff;break;
            case 1:
                // 8009df3c..8009df9c.
                gear.Status80=(gear.Status80|mask)&0xffff;
                if(mask==0x1000)timers[9]=duration;else if(mask==0x40)timers[10]=duration;else if(mask==0x20)timers[11]=duration;
                break;
            case 3:
                // 8009dfb0..8009e03c: the high and the middle nibble each refused while +86 holds that nibble.
                if((mask&0xf000)!=0){if((gear.Status86&0xf000)!=0)return false;gear.Status84=(gear.Status84&0xfff)|mask;timers[6]=duration;}
                if((mask&0xf00)!=0){if((gear.Status86&0xf00)!=0)return false;gear.Status84=(gear.Status84&0xf0ff)|mask;timers[7]=duration;}
                break;
            case 0x0a:gear.Status84&=~mask&0xffff;break;
            case 0x0b:
                // 8009e074..8009e0cc: an unprotected Gear loses that percentage of armour, capped at 99.
                if((gear.Status7e&0x40)==0)target.GearDefenceLoss=Math.Min(99,(target.GearDefenceLoss+mask)&255);
                break;
            case 0x0c:
                // 8009e0e0..8009e130: divu Gear +60h by the mask (a zero mask has no defined quotient; the decoder refuses it).
                if(mask==0){error="Gear status group 0ch divides by a zero mask (8009e110).";return false;}
                packet.Type=0;packet.Amount=unchecked((uint)gear.Hp)/(uint)mask;break;
            case 0x0d:
                // 8009e140..8009e184: Gear +60h - 1, an unsigned word.
                packet.Type=0;packet.Amount=unchecked((uint)gear.Hp-1u);break;
            case 0x0e:
                gear.Status80=0;gear.Status84=0;if(mask==1){gear.Status82=0;gear.Status86=0;}break;
            case 0x0f:gear.Status7c&=0xfffe;pilot.Status7c&=0xff7f;break;
            case 0x10:gear.Status7c|=1;pilot.Status7c|=0x80;break;
        }
        return true;
    }

    private CommandResult ExecuteGearStatus(XenoWorld world,BattleState battle,in CombatCommand arguments)
    {
        var attacker=arguments.Attacker;var target=arguments.Target;
        if(attacker==null || target==null || !ReferenceEquals(battle[attacker.Slot],attacker) || !ReferenceEquals(battle[target.Slot],target) || !attacker.Filled || !target.Filled)return new(false,"Invalid combat participant.");
        foreach(ref var damage in battle.Damage.AsSpan()){damage.Type=-1;damage.Amount=0;}
        // Retail 8009d354: an unapplied status publishes result 6.
        bool applied=GearStatus(world,target,ref battle.Damage[target.Slot],arguments.Accuracy,arguments.Group,arguments.Mask,arguments.Power,out var error);
        if(error!=null)return new(false,error);
        if(!applied)battle.Damage[target.Slot].Type=6;
        return CommandResult.Success;
    }

    /// <summary>
    /// Retail 80085b58, called once at the end of every turn (80072220) unless the survivor check 8007252c just decided
    /// the battle (800c48ea). 8009ada0 builds up to three results for the actor: HP (8: entity +7c bit 800h, a twentieth
    /// of +4e, the maximum HP), EP (9: +80 bit 200h or Gear +7c bit 200h, a twentieth of +52, the maximum EP) and fuel
    /// (10: a fiftieth of the tank for Gear +7c bit 80h, another for Gear +80 bit 8000h, the Booster). Nothing is produced
    /// for a fallen actor (+7c bit 8000h). Each non-zero result in that order is stored for the actor alone (type
    /// 800c4000 + slot, the halfword amount 800c3fe8 + slot*2) and committed by 80085618 (ApplyDamage); 800be538 then
    /// shows them (hit numbers 0, 1 and 10 on the slot's drawing record; the popup keeps the last).
    /// </summary>
    private CommandResult TurnEndStatus(XenoWorld world,BattleState battle,BattleParticipant participant,CommandExecutor<XenoWorld,CombatCommand> executor)
    {
        battle.TurnEnd.ResultSlot=-1;
        if(!participant.Filled)return CommandResult.Success;
        var a=participant.Character;
        if((a.Status7c&0x8000)!=0)return CommandResult.Success;
        for(int side=0;side<2;side++)
        {
            bool alive=false;
            foreach(int candidate in side==0?battle.Cycle.Party:battle.Cycle.Enemies)
                if(battle[candidate].Filled && !battle[candidate].Hidden && battle[candidate].Hp>0 && ((candidate<3 || !battle[candidate].Mounted?battle[candidate].Character.Status7c:battle[candidate].Character.Gear.Status7c)&0xc000)==0){alive=true;break;}
            if(!alive)return CommandResult.Success;
        }
        if(!TurnEndResults(a,out int hp,out int ep,out int fuel,battle.Program.BoosterFuelStatus82,participant.Mounted))return CommandResult.Success;
        for(int result=0;result<3;result++)
        {
            int amount=result==0?hp:result==1?ep:fuel;if(amount==0)continue;
            foreach(ref var damage in battle.Damage.AsSpan()){damage.Type=-1;damage.Amount=0;}
            battle.Damage[participant.Slot].Type=8+result;battle.Damage[participant.Slot].Amount=amount&0xffff;
            battle.Records.TurnEndResult(participant.Slot,8+result,amount&0xffff);
            var applied=Execute(world,new CombatCommand(CombatOperation.ApplyDamage),executor);if(!applied.Succeeded)return applied;
        }
        // 80085c10..80085c1c: 800be538(slot, hp, ep, fuel) shows them; its numbers belong to the slot's drawing record
        // (800ccb3c), so the presenter begins them (BattlePlayback.ShowResults).
        battle.TurnEnd.ResultSlot=participant.Slot;battle.TurnEnd.ResultHp=hp;battle.TurnEnd.ResultEp=ep;battle.TurnEnd.ResultFuel=fuel;
        return CommandResult.Success;
    }

    /// <summary>8009ada0(slot, out): the turn-end amounts of an entity, false for a fallen one (+7c bit 8000h) or one with
    /// none of the conditions (an amount can still be 0). HP: +7c bit 800h, a twentieth of +4e; EP: +80 bit 200h or Gear
    /// +7c bit 200h (+120h), a twentieth of +52; fuel: a fiftieth of the tank (+deh) for Gear +7c bit 80h plus one for
    /// Gear +80 bit 8000h (+124h). The rebalanced program (8009aeb4 -> 8009cbc4) charges the second fiftieth for any bit
    /// of Gear +82h (+126h) on a mounted entity (+15ah bit 80h), then Gear +82h bit 4 makes the whole fuel amount 0, else
    /// bit 1 takes a quarter off it, else bit 2 a half (the generators).</summary>
    public static bool TurnEndResults(CharacterState a,out int hp,out int ep,out int fuel,bool generators=false,bool mounted=false)
    {
        hp=ep=fuel=0;if((a.Status7c&0x8000)!=0)return false;
        var g=a.Gear;bool any=false;int tank=unchecked((ushort)g.MaxFuel);
        if((a.Status7c&0x800)!=0){hp=unchecked((ushort)a.CombatMaxHp)/20;any=true;}
        if((a.Status80&0x200)!=0 || (g.Status7c&0x200)!=0){ep=unchecked((ushort)a.CombatMaxEp)/20;any=true;}
        if((g.Status7c&0x80)!=0){fuel=tank/50;any=true;}
        if(!generators){if((g.Status80&0x8000)!=0){fuel+=tank/50;any=true;}}
        else if(g.Status82!=0 && mounted)
        {
            fuel+=tank/50;any=true;int saver=g.Status82;
            fuel=(saver&4)!=0?0:(saver&1)!=0?fuel-(fuel>>2):(saver&2)!=0?fuel-(fuel>>1):fuel;
        }
        return any;
    }

    /// <summary>Retail 8009e410 (result 0ah) and 8009e48c (result 0bh): power/20 of the recipient Gear's fuel capacity.</summary>
    private CommandResult ExecuteGearFuel(BattleState battle,in CombatCommand arguments)
    {
        var attacker=arguments.Attacker;var target=arguments.Target;
        if(attacker==null || target==null || !ReferenceEquals(battle[attacker.Slot],attacker) || !ReferenceEquals(battle[target.Slot],target) || !attacker.Filled || !target.Filled || arguments.StatSelector is not (10 or 11))return new(false,"Invalid combat participant.");
        foreach(ref var damage in battle.Damage.AsSpan()){damage.Type=-1;damage.Amount=0;}
        ref var packet=ref battle.Damage[target.Slot];packet.Type=arguments.StatSelector;packet.Amount=unchecked((ushort)target.Character.Gear.MaxFuel)*arguments.Power/20;
        return CommandResult.Success;
    }

    /// <summary>
    /// Retail 8009e788 (jump table 800704cc by the evaluated record 800c34b0 + 5fc2h): the ammunition byte (save +22b6h + id)
    /// of the primary weapon (Gear +4) for records 0 and 3..15, of the tertiary weapon (Gear +7) for records 2, 3..14 and 17,
    /// loses one unless it is already zero; records 1, 16 and 18 or above spend nothing.
    /// </summary>
    private static void ConsumeGearAmmunition(XenoWorld world,GearState gear,int record)
    {
        if((uint)record>=18)return;
        if(record is 0 or >=3 and <=15)Spend(gear.PrimaryWeaponId);
        if(record is 2 or 17 or >=3 and <=14)Spend(gear.TertiaryWeaponId);
        void Spend(int id)
        {
            int count=world.AmmunitionByte(0x22b6+id);if(count==0)return;
            world.AmmunitionCounters[0x22b6+id-0x22b8]=count-1;
        }
    }

    /// <summary>Retail 8009cbc4, plus the driver's weapon rider (8009c3e4..8009c414).</summary>
    private CommandResult ExecuteGearPhysical(XenoWorld world,BattleState battle,in CombatCommand arguments,BattleParticipant attacker,BattleParticipant target)
    {
        var a=attacker.Character;var t=target.Character;var aGear=a.Gear;var tGear=t.Gear;int flags=arguments.AttackFlags;bool ether=(flags&0x100)!=0;
        // A Gear's +84h bits 1000h..8000h are its weapon element (80096494 reads them >> 12); the accuracy factor of 80096fbc
        // (+84h bit 2000h) is read from the pilot entity on the on-foot branch only (80097254, skipped when mounted).
        ref var packet=ref battle.Damage[target.Slot];
        int power=arguments.Power,hit=GearHit(world,arguments,attacker,target,out var error);if(error!=null)return new(false,error);
        if(!Offence(world,battle,arguments,attacker,target,out int offence,out error))return new(false,error!);
        offence=unchecked((short)offence);
        if(ether)
        {
            int amplifier=GearEtherAmplifier(attacker);
            if(battle.Program.GearEtherAmplifierHalvedWhenDown){if((aGear.Status7c&0x100)!=0)amplifier>>=1;if(amplifier<4)amplifier=4;}
            else if((aGear.Status7c&0x100)!=0 || amplifier==0)amplifier=4;
            offence=amplifier*unchecked((ushort)offence)/4;
            if(((aGear.Status80|aGear.Status82)&0x40)!=0)offence+=unchecked((ushort)offence)>>1;
        }
        offence=unchecked((ushort)offence);
        int defence=Defence(battle,arguments,target),loss=target.GearDefenceLoss;
        if(ether)
        {
            // 8009da34..8009daf4: only the Gear's own Ether defence loses the armour-loss percentage.
            int gearDefence=GearEtherDefence(target);if(loss!=0 && gearDefence!=0)gearDefence=gearDefence*(100-loss)/100;
            if(target.Mounted)defence+=gearDefence;
            if(((tGear.Status80|tGear.Status82)&battle.Program.GearEtherDefenceBoost)!=0)defence+=unchecked((ushort)defence)>>1;
        }
        else if(loss!=0)defence=unchecked((ushort)defence)*(100-loss)/100;
        defence=unchecked((ushort)defence);
        ElementModifier(battle,arguments,attacker,target,ref offence,ref defence,ref hit);
        bool rebalanced=battle.Program.GearPhysicalRebalanced;
        // Retail: the Gears' +80h|+82h, offence 8 / 2 raise and 4 / 1 lower, defence 4 / 1 raise and 8 / 2 lower. The rebalanced
        // routine (8009cc7c..8009ce00) reads +80h alone and lowers by its own bits: offence 10h, defence 20h for a tenth.
        int aPower=rebalanced?aGear.Status80:aGear.Status80|aGear.Status82,tPower=rebalanced?tGear.Status80:tGear.Status80|tGear.Status82;
        if((aPower&8)!=0)offence=unchecked((ushort)(offence+offence/5));
        if((aPower&2)!=0)offence=unchecked((ushort)(offence+offence/10));
        if((aPower&4)!=0)offence=unchecked((ushort)(offence-offence/5));
        if((aPower&(rebalanced?0x10:1))!=0)offence=unchecked((ushort)(offence-offence/10));
        if((tPower&4)!=0)defence=unchecked((ushort)(defence+defence/5));
        if((tPower&1)!=0)defence=unchecked((ushort)(defence+defence/10));
        if((tPower&8)!=0)defence=unchecked((ushort)(defence-defence/5));
        if((tPower&(rebalanced?0x20:2))!=0)defence=unchecked((ushort)(defence-defence/10));
        if((arguments.Element&0x10)!=0)
        {
            if((t.Status82&0x40)==0)t.Status80=(t.Status80|0x40)&0xffff;
            int recovery=aGear.Status84|aGear.Status86;ref var self=ref battle.Damage[attacker.Slot];
            if((recovery&0x4000)!=0){self.Type=3;self.Amount=unchecked((ushort)(unchecked((ushort)a.CombatMaxEp)/10))*2;}
            if((recovery&0x1000)!=0){self.Type=2;self.Amount=unchecked((uint)aGear.MaxHp)/10*2;}
        }
        if((arguments.Element&0x20)!=0 && (t.Status82&0x80)==0)t.Status80=(t.Status80|0x80)&0xffff;
        if((t.Status80&0x40)!=0){defence=unchecked((ushort)(defence-(defence>>2)));t.Status80&=0xffbf;}
        if((a.Status80&0x80)!=0){offence=unchecked((ushort)(offence-(offence>>2)));a.Status80&=0xff7f;}
        int recordPower=power;
        if((flags&0x400)!=0)power=20;
        int amount=defence!=0?(ether?5:4)*offence-(ether?4:3)*defence:(ether?5:4)*offence;
        // 8009d030..8009d088 (rebalanced): offence * 4 (5) less an eighth of the offence, plus the record's power +11h (read before
        // flag 400h makes it 20), less defence * 3 (4).
        if(rebalanced)amount=(ether?5:4)*offence-(offence>>3)+recordPower-(defence!=0?(ether?4:3)*defence:0);
        if(arguments.PowerMode<2)amount=unchecked(power*amount)/20;
        if(amount<=0)amount=0;
        else if(amount<15)amount+=Roll(world)%3;
        else amount+=Roll(world)%(amount/15+2);
        if(arguments.Mask!=0)
        {
            int index=0;while(index<16 && (arguments.Mask&(0x8000>>index))==0)index++;
            int resistance=tGear.StatusDurations[index&15];
            if(resistance!=0)amount=resistance<20?amount*(20-resistance)/20:0;
        }
        switch(hit)
        {
            case 1:packet.Type=0;break;
            case 2:packet.Type=5;if(amount!=0)amount=amount*(10-Math.Min(9,GearGrazeGuard(target)))/20;break;
            case 3:amount=0;packet.Type=4;break;
            case 4:packet.Type=2;break;
        }
        // 8009d2b4..8009d300: after a failed cast (800d2dc4) an ether record's nonzero amount is divided by three; the rebalanced
        // routine doubles it (8009d2ec..8009d300).
        if(battle.EtherCastFailed && ether && amount!=0)amount=rebalanced?amount*2:amount/3;
        packet.Amount=Math.Clamp(amount,0,battle.GearDamageCap);
        bool weaponRider=(flags&0x800)!=0,recordRider=(flags&0x4000)!=0;
        if(packet.Type==0 && (weaponRider || recordRider))
        {
            // 8009c3f8..8009c410: 8009dbfc(1) the weapon's status, 8009dbfc(0) the record's own accuracy +1ch, group +1dh and
            // mask +1eh with its power +11h the duration; retail tests 800h first, a rewritten program may test 4000h first.
            if(recordRider && (!weaponRider || battle.Program.GearRecordRiderFirst))
                GearStatus(world,target,ref packet,arguments.Accuracy,arguments.Group,arguments.StatusMask,arguments.Power,out error);
            else GearStatus(world,target,ref packet,unchecked((sbyte)aGear.WeaponAccuracy0),aGear.WeaponStatusChance0,aGear.WeaponStatusMask0,5,out error);
            if(error!=null)return new(false,error);
        }
        return CommandResult.Success;
    }

    /// <summary>Retail 8009c6e8..8009c9b0 and 8009cb68, after each Gear result.</summary>
    private static CommandResult GearPostAttack(XenoWorld world,BattleState battle,BattleParticipant attacker,BattleParticipant target)
    {
        var t=target.Character;var tGear=t.Gear;ref var packet=ref battle.Damage[target.Slot];
        if(packet.Type==0 && (t.Status80&0x2000)!=0 && Roll(world)%100<80){t.Status80&=0xdfff;tGear.Status7c&=0xefff;}
        if(packet.Type==10 && (tGear.Status7e&0x80)!=0)packet.Amount=0;
        if(packet.Type==0)
        {
            if((t.Status32&0x80)!=0)
            {
                uint amount=unchecked((uint)packet.Amount);
                packet.Amount=Roll(world)%100<(t.CommandLoadout==0?80:60)?amount>>1:unchecked(amount+(amount>>1));
            }
            if((t.Status32&0x20)!=0){ref var self=ref battle.Damage[attacker.Slot];self.Type=0;self.Amount=packet.Amount;}
        }
        if((t.Status8a&0x200)!=0 && packet.Type==1)packet.Amount=0;
        t.Status84=(tGear.Status80&0x200)!=0?(t.Status84|0x20)&0xffff:t.Status84&0xffdf;
        return CommandResult.Success;
    }

    /// <summary>Retail 80099cf0: a Gear's own timed conditions, checked once before its turn.</summary>
    private static void ExpireGearStatus(CharacterState actor)
    {
        var gear=actor.Gear;var timers=actor.StatusTimers;
        void Tick(int timer,int mask,bool second,bool pilot=false)
        {
            if(((second?gear.Status80:gear.Status7c)&mask)==0)return;
            int remaining=(timers[timer-1]-1)&255;timers[timer-1]=remaining;if(remaining!=0)return;
            if(second)gear.Status80&=0xffff^mask;else gear.Status7c&=0xffff^mask;
            if(pilot)actor.Status7c&=0xefff;
        }
        Tick(1,0x200,false);Tick(2,0x100,false);Tick(3,0x80,false);Tick(4,0x20,false,true);Tick(5,0x10,false);Tick(7,0xf000,false);Tick(8,0xf00,false);
        Tick(10,0x1000,true);Tick(11,0x40,true);Tick(12,0x20,true);
    }

    /// <summary>Retail 8009c4b4 head: the attacking party Gear's attack level and Hyper gauge.</summary>
    internal static void AdvanceAttackLevel(BattleState battle,BattleParticipant attacker,int record)
    {
        if(attacker.Slot>=3)return;
        if(record<3)
        {
            int level=(attacker.AttackLevel+1)&255;
            if(level>attacker.MaxAttackLevel)level=(level-1)&255;
            attacker.AttackLevel=level;
        }
        if(record is >=3 and <12)
        {
            attacker.AttackLevel=(battle.GearTurnLevel+255-(record-3)/3)&255;
            // 8009c610..8009c634: the gauge gains the record index / 3; the rebalanced program gains index * 2.
            attacker.HyperGauge=(attacker.HyperGauge+(battle.Program.HyperGaugeRebalanced?record*2:record/3)+(record switch{5=>1,8=>2,11=>3,_=>0}))&255;
        }
    }
}
