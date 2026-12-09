// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

public readonly record struct GearFrame(string Name,string Description,uint Flags,int Price,uint MaxHp,int Weight,int Agility,int Attribute9d,int Attribute9e,int Attribute9f);
public readonly record struct GearEngine(string Name,string Description,uint Flags,int Price,int MaxFuel,int Output,int Scale,int Response);
public readonly record struct GearArmour(string Name,string Description,uint Flags,int Price,int Defence,int EtherDefence);
/// <summary>A Gear accessory row (28 bytes). <c>Defence</c> / <c>EtherDefence</c> are the bytes +0dh / +0eh retail reads;
/// <c>DefenceWord</c> / <c>EtherDefenceWord</c> the halfwords +0ch / +0eh the Perfect Works main menu reads.</summary>
public readonly record struct GearAccessory(string Name,string Description,uint Flags,int Price,int Weight,int Defence,int EtherDefence,int Fire,int Water,int Wind,int Earth,int Power,int Effect,int EffectValue,int Accuracy,int Duration,int EtherAmp=0,int Group=0,int DefenceWord=0,int EtherDefenceWord=0);
public readonly record struct GearWeapon(string Name,string Description,uint Flags,int Price,uint Compatibility,int PowerTrait,int Accuracy,int StatusChance,int StatusMask,int Class=0);
public readonly record struct GearEquipmentDefault(int Frame,int Engine,int PrimaryWeapon,int SecondaryWeapon,int TertiaryWeapon,int Armour,int[] Accessories,int Weapon,int WeightCapacity,int SecondGun=0,int Attribute74=0);

/// <summary>Immutable disc definitions. Recalculation edits the pilot's authoritative Gear in place.</summary>
public sealed partial class GearEquipmentCatalog
{
    private readonly GearFrame[] _frames;
    public ReadOnlySpan<GearFrame> Frames => _frames;
    private readonly GearEngine[] _engines;
    public ReadOnlySpan<GearEngine> Engines => _engines;
    private readonly GearArmour[] _armour;
    public ReadOnlySpan<GearArmour> Armour => _armour;
    private readonly GearAccessory[] _accessories;
    public ReadOnlySpan<GearAccessory> Accessories => _accessories;
    private readonly GearWeapon[] _weapons;
    public ReadOnlySpan<GearWeapon> Weapons => _weapons;
    private readonly GearEquipmentDefault[] _defaults;
    public ReadOnlySpan<GearEquipmentDefault> Defaults => _defaults;
    private readonly string[] _pilotNames;
    public string PilotName(int id) => _pilotNames[id];
    /// <summary>The menu programs' routines the disc holds.</summary>
    public Xeno.Disc.MenuProgramVariants Program { get; }
    public GearEquipmentCatalog(JsonElement source,Xeno.Disc.MenuProgramVariants? program=null)
    {
        Program=program??Xeno.Disc.MenuProgramVariants.Retail;
        if(source.GetProperty("Schema").GetInt32()!=1)throw new ArgumentException("Unsupported Gear equipment schema.");
        _frames=source.GetProperty("Frames").Deserialize<GearFrame[]>()!;
        _engines=source.GetProperty("Engines").Deserialize<GearEngine[]>()!;
        _armour=source.GetProperty("Armour").Deserialize<GearArmour[]>()!;
        _accessories=source.GetProperty("Accessories").Deserialize<GearAccessory[]>()!;
        _weapons=source.GetProperty("Weapons").Deserialize<GearWeapon[]>()!;
        _pilotNames=source.GetProperty("PilotNames").Deserialize<string[]>()!;
        _defaults=source.GetProperty("Defaults").Deserialize<GearEquipmentDefault[]>()!;
        // The programs index these tables by id and never read their length; a patch may append rows (Perfect Works Build
        // ends the weapon table with a 101st).
        if(Frames.Length<180 || Engines.Length<150 || Armour.Length<150 || Accessories.Length<150 || Weapons.Length<100 || _defaults.Length!=20)throw new ArgumentException("Truncated original Gear equipment tables.");
        GearKernelRecords.Register(Array.ConvertAll(_defaults,static row=>row.Attribute74),Array.ConvertAll(_defaults,static row=>row.SecondGun));
    }

    public void InitializeEquipment(GearState gear)
    {
        // Saves made before Gear equipment was playable have no part identities.
        // Their resources stay live; recover only the unmodified original equipment.
        if(gear.FrameId>=0)return;
        if((uint)gear.Id>=_defaults.Length)throw new ArgumentException("The pilot has no original Gear assignment.");
        var source=_defaults[gear.Id];gear.FrameId=source.Frame;gear.EngineId=source.Engine;gear.ArmourId=source.Armour;
        gear.WeaponId=source.Weapon;gear.PrimaryWeaponId=source.PrimaryWeapon;gear.SecondaryWeaponId=source.SecondaryWeapon;gear.TertiaryWeaponId=source.TertiaryWeapon;
        gear.WeightCapacity=source.WeightCapacity;for(int slot=0;slot<3;slot++)gear.Accessories[slot]=source.Accessories[slot];
    }
    /// <summary>
    /// The Gear shop's recalculation 801d6150 (frame 801d61b8, engine 801d62a4, armour 801d6250, accessories 801d6334, weapons
    /// 801d6738). Its accessory routine zeroes the Ether amplifier +54h (801d6428) and never adds the accessories' byte +1bh
    /// (only the main menu's 801e44d8 does, <see cref="RecalculateMenu"/>), so every caller must be one of retail's: the list
    /// entry 801d4a4c, the Tune-up return 801d5800 and the part preview 801d3870 / 801d3a0c.
    /// </summary>
    public void Recalculate(CharacterState pilot)
    {
        var gear=pilot.Gear;InitializeEquipment(gear);
        var frame=Frames[gear.FrameId];gear.MaxHp=frame.MaxHp;gear.Weight=frame.Weight;gear.Agility=frame.Agility;
        gear.FrameAttribute9d=frame.Attribute9d;gear.FrameAttribute9e=frame.Attribute9e;gear.FrameAttribute9f=frame.Attribute9f;
        gear.Hp=Math.Min(gear.Hp,gear.MaxHp);
        var engine=Engines[gear.EngineId];gear.MaxFuel=engine.MaxFuel;gear.EngineOutput=engine.Output;gear.EngineScale=engine.Scale;
        gear.EngineResponse=gear.PowerScale=engine.Response;gear.Fuel=Math.Min(gear.Fuel,gear.MaxFuel);
        var armour=Armour[gear.ArmourId];gear.Armour=armour.Defence;gear.EtherDefence=armour.EtherDefence;
        ApplyAccessories(gear,pilot,abilitiesMask:0xdb7f,includeEtherAmp:false,clearCommandOnlyIfHeld:false,menu:false);
        ApplyWeapons(gear);
    }

    /// <param name="menu">The main menu's routine (801e433c) rather than the Gear merchant's (801d6334).</param>
    private void ApplyAccessories(GearState gear,CharacterState pilot,int abilitiesMask,bool includeEtherAmp,bool clearCommandOnlyIfHeld,bool menu)
    {
        bool halfwords=menu && Program.GearPartHalfwords,pilotParts=menu && Program.PilotAbilityParts;
        gear.ArmourBonus=gear.EtherDefenceBonus=gear.AccessoryWeight=gear.AbilityFlags=0;
        gear.AccuracyBonus=gear.PowerBonus=gear.Attribute4e=gear.SpecialOptions=0;
        gear.AilmentMask=gear.ElementFire=gear.ElementWater=gear.ElementWind=gear.ElementEarth=0;
        // The patched merchant leaves +54h (801d6428), so a part preview keeps the amplifier the main menu summed.
        if(menu || !Program.ShopKeepsEtherAmp)gear.Attribute54=0;
        gear.Attribute55=gear.Attribute56=gear.Attribute57=gear.Status7e=gear.Status82=0;
        Array.Clear(gear.StatusDurations);gear.Status86&=0xf000;pilot.Abilities2&=abilitiesMask;
        foreach(int id in gear.Accessories)
        {
            var part=Accessories[id];
            gear.ArmourBonus=unchecked((ushort)(gear.ArmourBonus+(halfwords?part.DefenceWord:part.Defence)));
            gear.EtherDefenceBonus=unchecked((ushort)(gear.EtherDefenceBonus+(halfwords?part.EtherDefenceWord:part.EtherDefence)));
            gear.AccessoryWeight=unchecked((ushort)(gear.AccessoryWeight+part.Weight));gear.AccuracyBonus=unchecked((byte)(gear.AccuracyBonus+part.Accuracy));gear.PowerBonus=unchecked((byte)(gear.PowerBonus+part.Power));
            if(includeEtherAmp)gear.Attribute54=unchecked((byte)(gear.Attribute54+part.EtherAmp));
            gear.ElementFire=unchecked((byte)(gear.ElementFire+part.Fire));gear.ElementWater=unchecked((byte)(gear.ElementWater+part.Water));
            gear.ElementWind=unchecked((byte)(gear.ElementWind+part.Wind));gear.ElementEarth=unchecked((byte)(gear.ElementEarth+part.Earth));
            switch(part.Effect)
            {
                case 1:gear.Status7e|=part.EffectValue;break;
                case 2:gear.Status82|=part.EffectValue;break;
                case 3:gear.Status86|=part.EffectValue;break;
                case 4:
                    gear.AilmentMask|=part.EffectValue;
                    for(int status=0;status<16;status++)if((part.EffectValue&(0x8000>>status))!=0)gear.StatusDurations[status]=unchecked((byte)(gear.StatusDurations[status]+part.Duration));
                    break;
                case 5:gear.SpecialOptions=unchecked((byte)(gear.SpecialOptions+(byte)part.EffectValue));break;
                case 6 or 7 or 8 when pilotParts:
                    // 801e4604: the part's byte +17h selects the pairs; the routine then runs effect 9's words.
                    int select=part.EffectValue>>8&0xff;
                    if((select&1)!=0 && (pilot.Abilities2&0x1800)==0x1800)pilot.Abilities2|=0x400;
                    if((select&2)!=0 && (pilot.Abilities2&0x300)==0x300)pilot.Abilities2|=0x80;
                    if((select&4)!=0 && (pilot.Abilities2&0x60)==0x60)pilot.Abilities2|=0x10;
                    goto case 9;
                case 6:if((pilot.Abilities2&0x1800)==0x1800)pilot.Abilities2|=0x400;break;
                case 7:if((pilot.Abilities2&0x300)==0x300)pilot.Abilities2|=0x80;break;
                case 8:if((pilot.Abilities2&0x60)==0x60)pilot.Abilities2|=0x10;break;
                case 9:gear.AbilityFlags|=part.EffectValue;goto case 10;
                case 10:gear.Attribute56=unchecked((byte)(gear.Attribute56+(byte)part.EffectValue));break;
                case 11:gear.Attribute57=unchecked((byte)(gear.Attribute57+(byte)part.EffectValue));break;
            }
        }
        gear.WeightPenalty=unchecked((byte)Math.Max(0,(gear.AccessoryWeight/120-gear.WeightCapacity)/2));
        if(gear.SpecialOptions!=0)pilot.GearCommandFlags|=0x8000;
        else if(!clearCommandOnlyIfHeld || pilot.Gear.Id==gear.Id)pilot.GearCommandFlags&=0x7fff;
    }

    private void ApplyWeapons(GearState gear)
    {
        var weapon=Weapons[gear.WeaponId];gear.PowerTrait0=weapon.PowerTrait;gear.WeaponStatusMask0=weapon.StatusMask;gear.WeaponAccuracy0=weapon.Accuracy;gear.WeaponStatusChance0=weapon.StatusChance;
        gear.WeaponFlags0=(byte)weapon.Flags;gear.WeaponFlags1=(byte)(weapon.Flags>>8);gear.WeaponFlags2=(byte)(weapon.Flags>>16);gear.WeaponFlags3=(byte)(weapon.Flags>>24);
        if(weapon.StatusChance==100)gear.Status86=(gear.Status86&0xfff)|weapon.StatusMask;
        if(gear.Id is 5 or 13)
        {
            weapon=Weapons[gear.PrimaryWeaponId];gear.PowerTrait0=weapon.PowerTrait;gear.WeaponStatusMask0=weapon.StatusMask;gear.WeaponAccuracy0=weapon.Accuracy;gear.WeaponStatusChance0=weapon.StatusChance;gear.WeaponFlags1=(byte)(weapon.Flags>>8);
            weapon=Weapons[gear.SecondaryWeaponId];gear.PowerTrait1=weapon.PowerTrait;gear.WeaponStatusMask1=weapon.StatusMask;gear.WeaponAccuracy1=weapon.Accuracy;gear.WeaponStatusChance1=weapon.StatusChance;gear.WeaponFlags2=(byte)(weapon.Flags>>16);
            weapon=Weapons[gear.TertiaryWeaponId];gear.PowerTrait2=weapon.PowerTrait;gear.WeaponStatusMask2=weapon.StatusMask;gear.WeaponAccuracy2=weapon.Accuracy;gear.WeaponStatusChance2=weapon.StatusChance;gear.WeaponFlags3=(byte)(weapon.Flags>>24);
        }
    }
}
