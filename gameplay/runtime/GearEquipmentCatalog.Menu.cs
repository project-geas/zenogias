// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// The main menu's own Gear recalculation (801e3ecc). It is not the Gear shop's (801d6150): frame, engine and armour are
/// not recomputed and HP and fuel are not clamped; the accessory routine (801e433c) adds each accessory's byte +0x1b into
/// Gear +0x54 and masks the pilot word with 0xfb6f instead of 0xdb7f; the weapon routine (801e4754) is the shop's. A Gear
/// below 7 then mirrors its accessories (and for 4 and 5 its guns) into its linked record and runs the same routines on it.
/// </summary>
public sealed partial class GearEquipmentCatalog
{
    /// <summary>801e3ecc jump table 801c522c: the record each Gear below 7 mirrors into.</summary>
    public static ReadOnlySpan<byte> LinkedGears => [1,15,10,11,12,13,14];
    /// <summary>801e9808 (byte-equal to the shop's 801d70f4): the character whose ability record a Gear's routines use.</summary>
    public static ReadOnlySpan<byte> PilotMap => [0,0,1,2,3,4,5,7,8,6,1,9,3,4,5,0,9,15,15,15];
    public const int Gears=20,ChuChu=7,PatchedGear=9,PatchedPilot=10;

    /// <summary>
    /// 801e9808 as the program reads it: 801e3c2c rewrites entry 9 to 10 once character record 10 has been overwritten
    /// (u16 save+0x22b6 bit 0x1000). The rewrite lives in the loaded program, so it holds until the menu closes.
    /// </summary>
    public static int Pilot(int gear,bool patched) => gear==PatchedGear && patched?PatchedPilot:PilotMap[gear];

    /// <summary>Recovers the part identities of a record saved before Gear equipment was playable (+0xf and +0x74 resolve
    /// themselves from the kernel block, <see cref="GearKernelRecords"/>).</summary>
    public void InitializeMenuFields(GearState gear) => InitializeEquipment(gear);

    /// <summary>The record of Gear <paramref name="id"/>: the campaign's one table record (XenoWorld.Gears), which every
    /// character naming it shares; a record nothing has written yet starts with the menu fields initialised.</summary>
    public GearState Record(XenoWorld world,int id) => world.GearRecord(id,InitializeMenuFields);

    /// <summary>801e3ecc(T, gear): the Gear's own accessory and weapon routines, then the mirror into its linked record.</summary>
    public void RecalculateMenu(XenoWorld world,GearState gear,bool patched)
    {
        InitializeMenuFields(gear);
        MenuAccessories(gear,world.Roster.Get(Pilot(gear.Id,patched)));MenuWeapons(gear);
        if((uint)gear.Id>=(uint)LinkedGears.Length)return;
        int id=LinkedGears[gear.Id];var linked=Record(world,id);InitializeMenuFields(linked);
        // 801e3f1c..: the three accessory ids, then 801e433c on the linked record.
        gear.Accessories.CopyTo(linked.Accessories,0);
        MenuAccessories(linked,world.Roster.Get(Pilot(id,patched)));
        if(gear.Id==4){linked.WeaponId=gear.WeaponId;MenuWeapons(linked);}
        else if(gear.Id==5){linked.WeaponId=gear.WeaponId;linked.SecondGunId=gear.SecondGunId;linked.PrimaryWeaponId=gear.PrimaryWeaponId;linked.TertiaryWeaponId=gear.TertiaryWeaponId;MenuWeapons(linked);}
    }

    /// <summary>801e433c: the accessory-derived fields, the weight penalty (801e4928) and the pilot's Special Options bit.</summary>
    private void MenuAccessories(GearState gear,CharacterState pilot) =>
        ApplyAccessories(gear,pilot,abilitiesMask:0xfb6f,includeEtherAmp:true,clearCommandOnlyIfHeld:true,menu:true);

    /// <summary>801e4754 (byte-equal to the shop's 801d6738): the weapon words; Gears 5 and 13 take three of them.</summary>
    private void MenuWeapons(GearState gear) => ApplyWeapons(gear);
}

/// <summary>The Gear page's values (801e3c2c into T+0x9c..0xb6); the screen shows the six rows 801dfe2c copies to T+0xb8.</summary>
public readonly record struct GearDisplayStats(long Hp,long MaxHp,int Defence,int EtherDefence,int Weight,int Fuel,int MaxFuel,int Attack,int Response,int Agility,int EtherAmp);

public static class GearMenuRules
{
    /// <summary>
    /// 801e3c2c(T, gear): with u16 save+0x22b6 bit 0x1000 the program's pilot table maps Gear 9 to character 10 from now on.
    /// Gear 7 is first rebuilt from character 7 (HP x50, attack, defence x12, ether defence x6, agility). Sums are the
    /// original widths: halfwords for defence, ether defence, weight and attack, bytes for response, agility and EthAmp.
    /// </summary>
    public static GearDisplayStats Display(XenoWorld world,GearState gear,ref bool patched)
    {
        if((world.RecordOverwrites&0x1000)!=0)patched=true;
        if(gear.Id==GearEquipmentCatalog.ChuChu)
        {
            var chuchu=world.Roster.Get(GearEquipmentCatalog.ChuChu);
            gear.Hp=chuchu.Hp*50;gear.MaxHp=chuchu.MaxHp*50;gear.EngineOutput=(chuchu.Attack+chuchu.AttackBonus)&0xff;
            gear.Armour=(chuchu.Defence+chuchu.DefenceBonus)*12&0xffff;gear.EtherDefence=(chuchu.EtherDefence+chuchu.EtherDefenceBonus)*6&0xffff;gear.Agility=(chuchu.Agility+chuchu.AgilityBonus)&0xff;
        }
        var pilot=world.Roster.Get(GearEquipmentCatalog.Pilot(gear.Id,patched));
        int basis=gear.Id is 5 or 13?(gear.PowerTrait0+gear.PowerTrait2)*6/10:gear.PowerTrait0;
        return new(gear.Hp,gear.MaxHp,(gear.Armour+gear.ArmourBonus)&0xffff,(pilot.EtherDefence+pilot.EtherDefenceBonus+gear.EtherDefenceBonus+gear.EtherDefence)&0xffff,
            (gear.Weight+gear.AccessoryWeight)&0xffff,(int)gear.Fuel,(int)gear.MaxFuel,(gear.EngineOutput*(gear.Attribute74+gear.Attribute56)+basis)&0xffff,
            (gear.FrameAttribute9f+gear.PowerBonus)&0xff,(gear.Agility-gear.WeightPenalty)&0xff,(gear.FrameAttribute9e+gear.Attribute54)&0xff);
    }
}
