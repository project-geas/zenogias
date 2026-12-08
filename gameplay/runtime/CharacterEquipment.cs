// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

/// <summary>One original character weapon record: +0 wearer mask, +6 class, +8/+0xa/+0xb copied to the wearer, +0xc power.</summary>
public readonly record struct CharacterWeapon(string Name,int Mask,int Class,int Trait0,int Trait2,int Trait3,int Power,string Description);
/// <summary>One original accessory record: +0 wearer mask, +8 armour, +9 effect type, +0xa value, +0xc amount, +0xd stat selection, +0xe exclusive group.</summary>
public readonly record struct CharacterAccessory(string Name,int Mask,int Armour,int Effect,int Value,int Amount,int Select,int Group,string Description);
/// <summary>The seven values the Status and Equip screens show (801e3a80), in their row order.</summary>
public readonly record struct CharacterDisplayStats(int Attack,int Hit,int Defence,int Evade,int Ether,int EtherDefence,int Agility);

/// <summary>The character weapon and accessory tables of the menu program and the two routines that read them.</summary>
public sealed class CharacterEquipmentCatalog
{
    public CharacterWeapon[] Weapons { get; }
    public CharacterAccessory[] Accessories { get; }
    /// <summary>The menu program's routines the disc holds.</summary>
    public Xeno.Disc.MenuProgramVariants Program { get; }
    public CharacterEquipmentCatalog(JsonElement weapons,JsonElement accessories,Xeno.Disc.MenuProgramVariants? program=null)
    {
        Program=program??Xeno.Disc.MenuProgramVariants.Retail;
        Weapons=new CharacterWeapon[weapons.GetArrayLength()];Accessories=new CharacterAccessory[accessories.GetArrayLength()];
        if(Weapons.Length!=100 || Accessories.Length!=200)throw new ArgumentException("The original character equipment tables hold 100 weapons and 200 accessories.");
        int index=0;
        foreach(var item in weapons.EnumerateArray())
            Weapons[index++]=new(item.GetProperty("Name").GetString()!,item.GetProperty("Mask").GetInt32(),item.GetProperty("Class").GetInt32(),item.GetProperty("Trait0").GetInt32(),item.GetProperty("Trait2").GetInt32(),item.GetProperty("Trait3").GetInt32(),item.GetProperty("Power").GetInt32(),Description(item));
        index=0;
        foreach(var item in accessories.EnumerateArray())
            Accessories[index++]=new(item.GetProperty("Name").GetString()!,item.GetProperty("Mask").GetInt32(),item.GetProperty("Armour").GetInt32(),item.GetProperty("Effect").GetInt32(),item.GetProperty("Value").GetInt32(),item.GetProperty("Amount").GetInt32(),item.GetProperty("Select").GetInt32(),item.GetProperty("Group").GetInt32(),Description(item));
    }

    /// <summary>The three description lines 801dff5c draws; a catalogue installed before the Equip screen has none.</summary>
    private static string Description(JsonElement item) => item.TryGetProperty("Description",out var text)?text.GetString()!:"";

    /// <summary>
    /// 801e36d4: rebuild the record's equipment-derived fields from its accessories and weapon. The original runs it
    /// whenever Status or Equip shows a member, so those screens write the record.
    /// </summary>
    public void Recalculate(CharacterState member)
    {
        if(member.InEncounter)throw new InvalidOperationException("Equipment is recalculated on the persistent record.");
        member.AttackBonus=member.DefenceBonus=member.AgilityBonus=member.EtherBonus=member.EtherDefenceBonus=member.Armour=member.HitBonus=member.EvadeBonus=member.Bonus30=member.Bonus31=member.LearningModifier=0;
        member.Status32=member.Status7e=member.Status82=member.Status86=member.Status8a=member.Status8e=0;
        foreach(int id in member.Accessories)
        {
            var accessory=Accessories[id];
            member.Armour=(member.Armour+accessory.Armour)&0xff;
            switch(accessory.Effect)
            {
                case 1:member.Status7e|=accessory.Value;break;
                case 2:member.Status82|=accessory.Value;break;
                case 3:member.Status86|=accessory.Value;break;
                case 4:member.Status8a|=accessory.Value;break;
                case 5:member.Status32|=accessory.Value;break;
                case 7:member.Status8e|=accessory.Value;break;
                case 8:case 9:member.Bonus30=(member.Bonus30+accessory.Value)&0xff;break;
                case 10:member.LearningModifier=(member.LearningModifier+accessory.Value)&0xff;break;
            }
            int amount=accessory.Amount,select=accessory.Select;
            if((select&0x80)!=0)member.AttackBonus=(member.AttackBonus+amount)&0xff;
            if((select&0x40)!=0)member.DefenceBonus=(member.DefenceBonus+amount)&0xff;
            if((select&0x20)!=0)member.AgilityBonus=(member.AgilityBonus+amount)&0xff;
            if((select&0x10)!=0)member.EtherBonus=(member.EtherBonus+amount)&0xff;
            if((select&0x08)!=0)member.EtherDefenceBonus=(member.EtherDefenceBonus+amount)&0xff;
            if((select&0x04)!=0)member.HitBonus=(member.HitBonus+amount)&0xff;
            if((select&0x02)!=0)member.EvadeBonus=(member.EvadeBonus+amount)&0xff;
            if((select&0x01)!=0)member.Armour=(member.Armour+amount)&0xff;
        }
        var weapon=Weapons[member.WeaponId];
        member.PowerTrait0=weapon.Power;member.WeaponTrait0=weapon.Trait0;member.WeaponTrait2=weapon.Trait2;member.WeaponTrait3=weapon.Trait3;
        if(member.CommandLoadout==4)
        {
            // A gun user's first and fourth ammunition rows replace the gun and fill the second weapon.
            weapon=Weapons[member.Ammunition[0]];
            member.PowerTrait0=weapon.Power;member.WeaponTrait0=weapon.Trait0;member.WeaponTrait2=weapon.Trait2;member.WeaponTrait3=weapon.Trait3;
            weapon=Weapons[member.Ammunition[3]];
            member.PowerTrait3=weapon.Power;member.SecondWeaponTrait0=weapon.Trait0;member.SecondWeaponTrait2=weapon.Trait2;member.SecondWeaponTrait3=weapon.Trait3;
        }
        if(member.WeaponTrait3==100)member.Status8e|=member.WeaponTrait0;
    }

    /// <summary>801e3a80: the displayed values; never written back. Agility above 20 shows 16, as the original does (20 on a
    /// disc whose program caps it there, 801e3c18).</summary>
    public static CharacterDisplayStats Display(CharacterState member,Xeno.Disc.MenuProgramVariants? program=null)
    {
        int shownAgility=program is { StatusAgilityTwenty:true }?20:16;
        int attack=member.CommandLoadout==4?(member.PowerTrait0+member.PowerTrait3)*6/10:member.Attack+member.AttackBonus+member.PowerTrait0;
        int agility=member.Agility+member.AgilityBonus;
        return new(Math.Min(attack,250),Math.Min(member.Hit+member.HitBonus,99),Math.Min(member.Defence+member.DefenceBonus+member.Armour,250),Math.Min(member.Evade+member.EvadeBonus,99),
            Math.Min(member.Ether+member.EtherBonus,250),Math.Min(member.EtherDefence+member.EtherDefenceBonus,250),agility>20?shownAgility:agility);
    }

    /// <summary>801d78b8: the body weight as (whole, tenth), in pounds (retail) or kilograms when the menu overlay's conversion is patched out.</summary>
    public static (int Whole,int Tenth) Weight(CharacterState member,bool metric=false)
    {
        if (metric) return (member.WeightBase+member.WeightExtra,member.WeightTenths);
        int pounds=((member.WeightBase+member.WeightExtra)*10+member.WeightTenths)*22&0xffff;
        return (pounds/100,pounds%100/10);
    }
}
