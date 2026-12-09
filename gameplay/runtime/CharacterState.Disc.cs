// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;
using Wol.Engine.Flow;

namespace Xeno;

public sealed partial class CharacterState
{
    /// <summary>Bind original character operands once to their authoritative record.</summary>
    internal static void BindDiscFields<TWorld,TCommand>(FlowStateSchema<TWorld,TCommand> schema,string prefix,JsonElement fields,Func<TWorld,CharacterState> resolve)
        where TWorld:class where TCommand:struct
    {
        foreach (var stat in fields.EnumerateObject())
                    switch (stat.Name)
                    {
                        case "party_locked": schema.Boolean(prefix+stat.Name,world=>resolve(world).PartyLocked,(world,value)=>resolve(world).PartyLocked=value);break;
                        case "gear_command_flags": schema.Integer(prefix+stat.Name,world=>resolve(world).GearCommandFlags,(world,value)=>resolve(world).GearCommandFlags=checked((int)value));break;
                        case "gear_frame_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.FrameId,(world,value)=>resolve(world).Gear.FrameId=checked((int)value));break;
                        case "gear_engine_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EngineId,(world,value)=>resolve(world).Gear.EngineId=checked((int)value));break;
                        case "gear_primary_weapon_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PrimaryWeaponId,(world,value)=>resolve(world).Gear.PrimaryWeaponId=checked((int)value));break;
                        case "gear_secondary_weapon_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.SecondaryWeaponId,(world,value)=>resolve(world).Gear.SecondaryWeaponId=checked((int)value));break;
                        case "gear_tertiary_weapon_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.TertiaryWeaponId,(world,value)=>resolve(world).Gear.TertiaryWeaponId=checked((int)value));break;
                        case "gear_second_gun_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.SecondGunId,(world,value)=>resolve(world).Gear.SecondGunId=checked((int)value));break;
                        case "gear_attribute74": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute74,(world,value)=>resolve(world).Gear.Attribute74=checked((int)value));break;
                        case "gear_armour_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ArmourId,(world,value)=>resolve(world).Gear.ArmourId=checked((int)value));break;
                        case "gear_weapon_id": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponId,(world,value)=>resolve(world).Gear.WeaponId=checked((int)value));break;
                        case "gear_engine_scale": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EngineScale,(world,value)=>resolve(world).Gear.EngineScale=checked((int)value));break;
                        case "gear_engine_response": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EngineResponse,(world,value)=>resolve(world).Gear.EngineResponse=checked((int)value));break;
                        case "gear_armour_bonus": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ArmourBonus,(world,value)=>resolve(world).Gear.ArmourBonus=checked((int)value));break;
                        case "gear_ether_defence_bonus": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EtherDefenceBonus,(world,value)=>resolve(world).Gear.EtherDefenceBonus=checked((int)value));break;
                        case "gear_accessory_weight": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.AccessoryWeight,(world,value)=>resolve(world).Gear.AccessoryWeight=checked((int)value));break;
                        case "gear_ability_flags": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.AbilityFlags,(world,value)=>resolve(world).Gear.AbilityFlags=checked((int)value));break;
                        case "gear_weight_penalty": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeightPenalty,(world,value)=>resolve(world).Gear.WeightPenalty=checked((int)value));break;
                        case "gear_accuracy_bonus": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.AccuracyBonus,(world,value)=>resolve(world).Gear.AccuracyBonus=checked((int)value));break;
                        case "gear_power_bonus": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PowerBonus,(world,value)=>resolve(world).Gear.PowerBonus=checked((int)value));break;
                        case "gear_attribute4e": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute4e,(world,value)=>resolve(world).Gear.Attribute4e=checked((int)value));break;
                        case "gear_special_options": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.SpecialOptions,(world,value)=>resolve(world).Gear.SpecialOptions=checked((int)value));break;
                        case "gear_element_fire": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ElementFire,(world,value)=>resolve(world).Gear.ElementFire=checked((int)value));break;
                        case "gear_element_water": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ElementWater,(world,value)=>resolve(world).Gear.ElementWater=checked((int)value));break;
                        case "gear_element_wind": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ElementWind,(world,value)=>resolve(world).Gear.ElementWind=checked((int)value));break;
                        case "gear_element_earth": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.ElementEarth,(world,value)=>resolve(world).Gear.ElementEarth=checked((int)value));break;
                        case "gear_attribute54": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute54,(world,value)=>resolve(world).Gear.Attribute54=checked((int)value));break;
                        case "gear_attribute55": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute55,(world,value)=>resolve(world).Gear.Attribute55=checked((int)value));break;
                        case "gear_attribute56": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute56,(world,value)=>resolve(world).Gear.Attribute56=checked((int)value));break;
                        case "gear_attribute57": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Attribute57,(world,value)=>resolve(world).Gear.Attribute57=checked((int)value));break;
                        case "gear_weapon_flags0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponFlags0,(world,value)=>resolve(world).Gear.WeaponFlags0=checked((int)value));break;
                        case "gear_weapon_flags1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponFlags1,(world,value)=>resolve(world).Gear.WeaponFlags1=checked((int)value));break;
                        case "gear_weapon_flags2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponFlags2,(world,value)=>resolve(world).Gear.WeaponFlags2=checked((int)value));break;
                        case "gear_weapon_flags3": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponFlags3,(world,value)=>resolve(world).Gear.WeaponFlags3=checked((int)value));break;
                        case "gear_weight": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Weight,(world,value)=>resolve(world).Gear.Weight=checked((int)value));break;
                        case "gear_ailment_mask": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.AilmentMask,(world,value)=>resolve(world).Gear.AilmentMask=checked((int)value));break;
                        case "gear_ether_defence": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EtherDefence,(world,value)=>resolve(world).Gear.EtherDefence=checked((int)value));break;
                        case "gear_weight_capacity": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeightCapacity,(world,value)=>resolve(world).Gear.WeightCapacity=checked((int)value));break;
                        case "gear_status7e": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status7e,(world,value)=>resolve(world).Gear.Status7e=checked((int)value));break;
                        case "gear_frame_attribute9c": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.FrameAttribute9c,(world,value)=>resolve(world).Gear.FrameAttribute9c=checked((int)value));break;
                        case "gear_frame_attribute9d": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.FrameAttribute9d,(world,value)=>resolve(world).Gear.FrameAttribute9d=checked((int)value));break;
                        case "gear_frame_attribute9e": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.FrameAttribute9e,(world,value)=>resolve(world).Gear.FrameAttribute9e=checked((int)value));break;
                        case "gear_frame_attribute9f": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.FrameAttribute9f,(world,value)=>resolve(world).Gear.FrameAttribute9f=checked((int)value));break;
                        case "gear_weapon_status_mask0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusMask0,(world,value)=>resolve(world).Gear.WeaponStatusMask0=checked((int)value));break;
                        case "gear_weapon_accuracy0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponAccuracy0,(world,value)=>resolve(world).Gear.WeaponAccuracy0=checked((int)value));break;
                        case "gear_weapon_status_chance0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusChance0,(world,value)=>resolve(world).Gear.WeaponStatusChance0=checked((int)value));break;
                        case "gear_weapon_status_mask1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusMask1,(world,value)=>resolve(world).Gear.WeaponStatusMask1=checked((int)value));break;
                        case "gear_weapon_accuracy1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponAccuracy1,(world,value)=>resolve(world).Gear.WeaponAccuracy1=checked((int)value));break;
                        case "gear_weapon_status_chance1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusChance1,(world,value)=>resolve(world).Gear.WeaponStatusChance1=checked((int)value));break;
                        case "gear_weapon_status_mask2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusMask2,(world,value)=>resolve(world).Gear.WeaponStatusMask2=checked((int)value));break;
                        case "gear_weapon_accuracy2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponAccuracy2,(world,value)=>resolve(world).Gear.WeaponAccuracy2=checked((int)value));break;
                        case "gear_weapon_status_chance2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.WeaponStatusChance2,(world,value)=>resolve(world).Gear.WeaponStatusChance2=checked((int)value));break;
                        case "gear_accessory_0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Accessories[0],(world,value)=>resolve(world).Gear.Accessories[0]=checked((int)value));break;
                        case "gear_accessory_1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Accessories[1],(world,value)=>resolve(world).Gear.Accessories[1]=checked((int)value));break;
                        case "gear_accessory_2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Accessories[2],(world,value)=>resolve(world).Gear.Accessories[2]=checked((int)value));break;
                        case "gear_status_duration_0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[0],(world,value)=>resolve(world).Gear.StatusDurations[0]=checked((int)value));break;
                        case "gear_status_duration_1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[1],(world,value)=>resolve(world).Gear.StatusDurations[1]=checked((int)value));break;
                        case "gear_status_duration_2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[2],(world,value)=>resolve(world).Gear.StatusDurations[2]=checked((int)value));break;
                        case "gear_status_duration_3": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[3],(world,value)=>resolve(world).Gear.StatusDurations[3]=checked((int)value));break;
                        case "gear_status_duration_4": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[4],(world,value)=>resolve(world).Gear.StatusDurations[4]=checked((int)value));break;
                        case "gear_status_duration_5": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[5],(world,value)=>resolve(world).Gear.StatusDurations[5]=checked((int)value));break;
                        case "gear_status_duration_6": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[6],(world,value)=>resolve(world).Gear.StatusDurations[6]=checked((int)value));break;
                        case "gear_status_duration_7": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[7],(world,value)=>resolve(world).Gear.StatusDurations[7]=checked((int)value));break;
                        case "gear_status_duration_8": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[8],(world,value)=>resolve(world).Gear.StatusDurations[8]=checked((int)value));break;
                        case "gear_status_duration_9": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[9],(world,value)=>resolve(world).Gear.StatusDurations[9]=checked((int)value));break;
                        case "gear_status_duration_10": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[10],(world,value)=>resolve(world).Gear.StatusDurations[10]=checked((int)value));break;
                        case "gear_status_duration_11": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[11],(world,value)=>resolve(world).Gear.StatusDurations[11]=checked((int)value));break;
                        case "gear_status_duration_12": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[12],(world,value)=>resolve(world).Gear.StatusDurations[12]=checked((int)value));break;
                        case "gear_status_duration_13": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[13],(world,value)=>resolve(world).Gear.StatusDurations[13]=checked((int)value));break;
                        case "gear_status_duration_14": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[14],(world,value)=>resolve(world).Gear.StatusDurations[14]=checked((int)value));break;
                        case "gear_status_duration_15": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.StatusDurations[15],(world,value)=>resolve(world).Gear.StatusDurations[15]=checked((int)value));break;
                        case "gear_hp": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Hp,(world,value)=>resolve(world).Gear.Hp=value);break;
                        case "gear_max_hp": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.MaxHp,(world,value)=>resolve(world).Gear.MaxHp=value);break;
                        case "gear_fuel": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Fuel,(world,value)=>resolve(world).Gear.Fuel=value);break;
                        case "gear_max_fuel": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.MaxFuel,(world,value)=>resolve(world).Gear.MaxFuel=value);break;
                        case "gear_status7c": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status7c,(world,value)=>resolve(world).Gear.Status7c=checked((int)value));break;
                        case "gear_agility": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Agility,(world,value)=>resolve(world).Gear.Agility=checked((int)value));break;
                        case "gear_engine_output": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.EngineOutput,(world,value)=>resolve(world).Gear.EngineOutput=checked((int)value));break;
                        case "gear_power_scale": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PowerScale,(world,value)=>resolve(world).Gear.PowerScale=checked((int)value));break;
                        case "gear_armour": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Armour,(world,value)=>resolve(world).Gear.Armour=checked((int)value));break;
                        case "gear_power_trait0": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PowerTrait0,(world,value)=>resolve(world).Gear.PowerTrait0=checked((int)value));break;
                        case "gear_power_trait1": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PowerTrait1,(world,value)=>resolve(world).Gear.PowerTrait1=checked((int)value));break;
                        case "gear_power_trait2": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.PowerTrait2,(world,value)=>resolve(world).Gear.PowerTrait2=checked((int)value));break;
                        case "gear_status80": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status80,(world,value)=>resolve(world).Gear.Status80=checked((int)value));break;
                        case "gear_status82": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status82,(world,value)=>resolve(world).Gear.Status82=checked((int)value));break;
                        case "gear_status84": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status84,(world,value)=>resolve(world).Gear.Status84=checked((int)value));break;
                        case "gear_status86": schema.Integer(prefix+stat.Name,world=>resolve(world).Gear.Status86,(world,value)=>resolve(world).Gear.Status86=checked((int)value));break;
                        case "hp": schema.Integer(prefix + stat.Name, world => resolve(world).Hp, (world, value) => resolve(world).Hp = value); break;
                        case "max_hp": schema.Integer(prefix + stat.Name, world => resolve(world).MaxHp, (world, value) => resolve(world).MaxHp = value); break;
                        case "ep": schema.Integer(prefix + stat.Name, world => resolve(world).Ep, (world, value) => resolve(world).Ep = value); break;
                        case "max_ep": schema.Integer(prefix + stat.Name, world => resolve(world).MaxEp, (world, value) => resolve(world).MaxEp = value); break;
                        case "weight_base": schema.Integer(prefix + stat.Name, world => resolve(world).WeightBase, (world, value) => resolve(world).WeightBase = checked((int)value)); break;
                        case "drive_attack": schema.Integer(prefix + stat.Name, world => resolve(world).DriveAttack, (world, value) => resolve(world).DriveAttack = checked((int)value)); break;
                        case "drive_defence": schema.Integer(prefix + stat.Name, world => resolve(world).DriveDefence, (world, value) => resolve(world).DriveDefence = checked((int)value)); break;
                        case "drive_ether": schema.Integer(prefix + stat.Name, world => resolve(world).DriveEther, (world, value) => resolve(world).DriveEther = checked((int)value)); break;
                        case "drive_ether_defence": schema.Integer(prefix + stat.Name, world => resolve(world).DriveEtherDefence, (world, value) => resolve(world).DriveEtherDefence = checked((int)value)); break;
                        case "drive_agility": schema.Integer(prefix + stat.Name, world => resolve(world).DriveAgility, (world, value) => resolve(world).DriveAgility = checked((int)value)); break;
                        case "attack_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).AttackBonus, (world, value) => resolve(world).AttackBonus = checked((int)value)); break;
                        case "defence_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).DefenceBonus, (world, value) => resolve(world).DefenceBonus = checked((int)value)); break;
                        case "agility_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).AgilityBonus, (world, value) => resolve(world).AgilityBonus = checked((int)value)); break;
                        case "ether_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).EtherBonus, (world, value) => resolve(world).EtherBonus = checked((int)value)); break;
                        case "ether_defence_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).EtherDefenceBonus, (world, value) => resolve(world).EtherDefenceBonus = checked((int)value)); break;
                        case "hit_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).HitBonus, (world, value) => resolve(world).HitBonus = checked((int)value)); break;
                        case "evade_bonus": schema.Integer(prefix + stat.Name, world => resolve(world).EvadeBonus, (world, value) => resolve(world).EvadeBonus = checked((int)value)); break;
                        case "bonus30": schema.Integer(prefix + stat.Name, world => resolve(world).Bonus30, (world, value) => resolve(world).Bonus30 = checked((int)value)); break;
                        case "bonus31": schema.Integer(prefix + stat.Name, world => resolve(world).Bonus31, (world, value) => resolve(world).Bonus31 = checked((int)value)); break;
                        case "weapon_trait0": schema.Integer(prefix + stat.Name, world => resolve(world).WeaponTrait0, (world, value) => resolve(world).WeaponTrait0 = checked((int)value)); break;
                        case "weapon_trait2": schema.Integer(prefix + stat.Name, world => resolve(world).WeaponTrait2, (world, value) => resolve(world).WeaponTrait2 = checked((int)value)); break;
                        case "weapon_trait3": schema.Integer(prefix + stat.Name, world => resolve(world).WeaponTrait3, (world, value) => resolve(world).WeaponTrait3 = checked((int)value)); break;
                        case "second_weapon_trait0": schema.Integer(prefix + stat.Name, world => resolve(world).SecondWeaponTrait0, (world, value) => resolve(world).SecondWeaponTrait0 = checked((int)value)); break;
                        case "second_weapon_trait2": schema.Integer(prefix + stat.Name, world => resolve(world).SecondWeaponTrait2, (world, value) => resolve(world).SecondWeaponTrait2 = checked((int)value)); break;
                        case "second_weapon_trait3": schema.Integer(prefix + stat.Name, world => resolve(world).SecondWeaponTrait3, (world, value) => resolve(world).SecondWeaponTrait3 = checked((int)value)); break;
                        case "weight_tenths": schema.Integer(prefix + stat.Name, world => resolve(world).WeightTenths, (world, value) => resolve(world).WeightTenths = checked((int)value)); break;
                        case "ammunition_0": schema.Integer(prefix + stat.Name, world => resolve(world).Ammunition[0], (world, value) => resolve(world).Ammunition[0] = checked((int)value)); break;
                        case "ammunition_1": schema.Integer(prefix + stat.Name, world => resolve(world).Ammunition[1], (world, value) => resolve(world).Ammunition[1] = checked((int)value)); break;
                        case "ammunition_2": schema.Integer(prefix + stat.Name, world => resolve(world).Ammunition[2], (world, value) => resolve(world).Ammunition[2] = checked((int)value)); break;
                        case "ammunition_3": schema.Integer(prefix + stat.Name, world => resolve(world).Ammunition[3], (world, value) => resolve(world).Ammunition[3] = checked((int)value)); break;
                        case "ammunition_4": schema.Integer(prefix + stat.Name, world => resolve(world).Ammunition4, (world, value) => resolve(world).Ammunition4 = checked((int)value)); break;
                        case "extra_gun_0": schema.Integer(prefix + stat.Name, world => resolve(world).ExtraGuns[0], (world, value) => resolve(world).ExtraGuns[0] = checked((int)value)); break;
                        case "extra_gun_1": schema.Integer(prefix + stat.Name, world => resolve(world).ExtraGuns[1], (world, value) => resolve(world).ExtraGuns[1] = checked((int)value)); break;
                        case "extra_gun_2": schema.Integer(prefix + stat.Name, world => resolve(world).ExtraGuns[2], (world, value) => resolve(world).ExtraGuns[2] = checked((int)value)); break;
                        case "extra_gun_3": schema.Integer(prefix + stat.Name, world => resolve(world).ExtraGuns[3], (world, value) => resolve(world).ExtraGuns[3] = checked((int)value)); break;
                        case "weight_extra": schema.Integer(prefix + stat.Name, world => resolve(world).WeightExtra, (world, value) => resolve(world).WeightExtra = checked((int)value)); break;
                        case "attack": schema.Integer(prefix + stat.Name, world => resolve(world).Attack, (world, value) => resolve(world).Attack = checked((int)value)); break;
                        case "defence": schema.Integer(prefix + stat.Name, world => resolve(world).Defence, (world, value) => resolve(world).Defence = checked((int)value)); break;
                        case "armour": schema.Integer(prefix + stat.Name, world => resolve(world).Armour, (world, value) => resolve(world).Armour = checked((int)value)); break;
                        case "hit": schema.Integer(prefix + stat.Name, world => resolve(world).Hit, (world, value) => resolve(world).Hit = checked((int)value)); break;
                        case "evade": schema.Integer(prefix + stat.Name, world => resolve(world).Evade, (world, value) => resolve(world).Evade = checked((int)value)); break;
                        case "special_accuracy": schema.Integer(prefix + stat.Name, world => resolve(world).SpecialAccuracy, (world, value) => resolve(world).SpecialAccuracy = checked((int)value)); break;
                        case "agility": schema.Integer(prefix + stat.Name, world => resolve(world).Agility, (world, value) => resolve(world).Agility = checked((int)value)); break;
                        case "ether": schema.Integer(prefix + stat.Name, world => resolve(world).Ether, (world, value) => resolve(world).Ether = checked((int)value)); break;
                        case "ether_defence": schema.Integer(prefix + stat.Name, world => resolve(world).EtherDefence, (world, value) => resolve(world).EtherDefence = checked((int)value)); break;
                        case "weapon_id": schema.Integer(prefix + stat.Name, world => resolve(world).WeaponId, (world, value) => resolve(world).WeaponId = checked((int)value)); break;
                        case "power_trait0": schema.Integer(prefix+stat.Name,world=>resolve(world).PowerTrait0,(world,value)=>resolve(world).PowerTrait0=checked((int)value));break;
                        case "power_trait1": schema.Integer(prefix+stat.Name,world=>resolve(world).PowerTrait1,(world,value)=>resolve(world).PowerTrait1=checked((int)value));break;
                        case "power_trait2": schema.Integer(prefix+stat.Name,world=>resolve(world).PowerTrait2,(world,value)=>resolve(world).PowerTrait2=checked((int)value));break;
                        case "power_trait3": schema.Integer(prefix+stat.Name,world=>resolve(world).PowerTrait3,(world,value)=>resolve(world).PowerTrait3=checked((int)value));break;
                        case "level": schema.Integer(prefix + stat.Name, world => resolve(world).Level, (world, value) => resolve(world).Level = checked((int)value)); break;
                        case "ether_level": schema.Integer(prefix + stat.Name, world => resolve(world).EtherLevel, (world, value) => resolve(world).EtherLevel = checked((int)value)); break;
                        case "physical_exp": schema.Integer(prefix + stat.Name, world => resolve(world).PhysicalExp, (world, value) => resolve(world).PhysicalExp = checked((uint)value)); break;
                        case "ether_exp": schema.Integer(prefix + stat.Name, world => resolve(world).EtherExp, (world, value) => resolve(world).EtherExp = checked((uint)value)); break;
                        case "physical_exp_remaining": schema.Integer(prefix + stat.Name, world => resolve(world).PhysicalExpRemaining, (world, value) => resolve(world).PhysicalExpRemaining = checked((int)value)); break;
                        case "ether_exp_remaining": schema.Integer(prefix + stat.Name, world => resolve(world).EtherExpRemaining, (world, value) => resolve(world).EtherExpRemaining = checked((int)value)); break;
                        case "ap_per_turn": schema.Integer(prefix + stat.Name, world => resolve(world).ApPerTurn, (world, value) => resolve(world).ApPerTurn = checked((int)value)); break;
                        case "learning_rate": schema.Integer(prefix + stat.Name, world => resolve(world).LearningRate, (world, value) => resolve(world).LearningRate = checked((int)value)); break;
                        case "learning_modifier": schema.Integer(prefix + stat.Name, world => resolve(world).LearningModifier, (world, value) => resolve(world).LearningModifier = checked((int)value)); break;
                        case "command_loadout": schema.Integer(prefix + stat.Name, world => resolve(world).CommandLoadout, (world, value) => resolve(world).CommandLoadout = checked((int)value)); break;
                        case "kill_tracker": schema.Integer(prefix + stat.Name, world => resolve(world).KillTracker, (world, value) => resolve(world).KillTracker = checked((int)value)); break;
                        case "commands_enabled": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).CommandsEnabled), (world, value) => resolve(world).CommandsEnabled = unchecked((int)value)); break;
                        case "abilities_0": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Abilities0), (world, value) => resolve(world).Abilities0 = unchecked((int)value)); break;
                        case "abilities_1": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Abilities1), (world, value) => resolve(world).Abilities1 = unchecked((int)value)); break;
                        case "abilities_2": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Abilities2), (world, value) => resolve(world).Abilities2 = unchecked((int)value)); break;
                        case "abilities_3": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Abilities3), (world, value) => resolve(world).Abilities3 = unchecked((int)value)); break;
                        case "status32": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status32), (world, value) => resolve(world).Status32 = unchecked((int)value)); break;
                        case "status34": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status34), (world, value) => resolve(world).Status34 = unchecked((int)value)); break;
                        case "status36": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status36), (world, value) => resolve(world).Status36 = unchecked((int)value)); break;
                        case "status38": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status38), (world, value) => resolve(world).Status38 = unchecked((int)value)); break;
                        case "status7c": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status7c), (world, value) => resolve(world).Status7c = unchecked((int)value)); break;
                        case "status7e": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status7e), (world, value) => resolve(world).Status7e = unchecked((int)value)); break;
                        case "status80": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status80), (world, value) => resolve(world).Status80 = unchecked((int)value)); break;
                        case "status82": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status82), (world, value) => resolve(world).Status82 = unchecked((int)value)); break;
                        case "status84": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status84), (world, value) => resolve(world).Status84 = unchecked((int)value)); break;
                        case "status86": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status86), (world, value) => resolve(world).Status86 = unchecked((int)value)); break;
                        case "status88": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status88), (world, value) => resolve(world).Status88 = unchecked((int)value)); break;
                        case "status8a": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status8a), (world, value) => resolve(world).Status8a = unchecked((int)value)); break;
                        case "status8c": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status8c), (world, value) => resolve(world).Status8c = unchecked((int)value)); break;
                        case "status8e": schema.Integer(prefix + stat.Name, world => unchecked((uint)resolve(world).Status8e), (world, value) => resolve(world).Status8e = unchecked((int)value)); break;
                        case "accessory_0": schema.Integer(prefix + stat.Name, world => resolve(world).Accessories[0], (world, value) => resolve(world).Accessories[0] = checked((int)value)); break;
                        case "accessory_1": schema.Integer(prefix + stat.Name, world => resolve(world).Accessories[1], (world, value) => resolve(world).Accessories[1] = checked((int)value)); break;
                        case "accessory_2": schema.Integer(prefix + stat.Name, world => resolve(world).Accessories[2], (world, value) => resolve(world).Accessories[2] = checked((int)value)); break;
                        case "proficiency_0": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[0], (world, value) => resolve(world).Proficiency[0] = checked((int)value)); break;
                        case "proficiency_1": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[1], (world, value) => resolve(world).Proficiency[1] = checked((int)value)); break;
                        case "proficiency_2": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[2], (world, value) => resolve(world).Proficiency[2] = checked((int)value)); break;
                        case "proficiency_3": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[3], (world, value) => resolve(world).Proficiency[3] = checked((int)value)); break;
                        case "proficiency_4": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[4], (world, value) => resolve(world).Proficiency[4] = checked((int)value)); break;
                        case "proficiency_5": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[5], (world, value) => resolve(world).Proficiency[5] = checked((int)value)); break;
                        case "proficiency_6": schema.Integer(prefix + stat.Name, world => resolve(world).Proficiency[6], (world, value) => resolve(world).Proficiency[6] = checked((int)value)); break;
                        default: throw new ArgumentException("Unbound imported character field: " + stat.Name);
                    }
    }

    /// <summary>Import a newly created local enemy. This never enters or modifies the campaign roster.</summary>
    internal static CharacterState ReadDisc(int identity,JsonElement fields)
    {
        var record=new CharacterState(identity);
        record.LoadDiscFields(fields);
        return record;
    }
    internal void LoadDiscFields(JsonElement fields)
    {
        var schema=new FlowStateSchema<CharacterState,int>();
        BindDiscFields(schema,"",fields,static actor=>actor);
        foreach (var stat in fields.EnumerateObject()) schema.LoadValue(this,stat.Name,stat.Value);
    }
    /// <summary>One guest Gear of formation flag 10h: the loader copies the live record of the guest character
    /// (801e54f0..801e5518, 0xa4 bytes of 8006d8a0 + character*0xa4), then the record of Gear <paramref name="gear"/>
    /// (801e554c..801e5590), whose original disc fields <paramref name="gearRecord"/> carries. The copy is
    /// encounter-local: the roster record is not changed and nothing is merged back.</summary>
    internal static CharacterState EscortGuest(CharacterState live,int gear,JsonElement gearRecord)
    {
        var buffer=new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer=new Utf8JsonWriter(buffer)) live.WriteSave(writer);
        using var copy=JsonDocument.Parse(buffer.WrittenMemory);
        var guest=ReadSave(copy.RootElement);
        foreach (var stat in gearRecord.EnumerateObject()) if (!stat.Name.StartsWith("gear_",StringComparison.Ordinal)) throw new ArgumentException("A guest Gear record carries only Gear fields.");
        guest.LoadDiscFields(gearRecord);guest.Gear.Id=gear;guest.Mounted=true;
        return guest;
    }
}
