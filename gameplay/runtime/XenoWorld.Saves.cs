// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

public sealed partial class XenoWorld
{
    /// <summary>Serialize the actual campaign on the game thread. No save DTO or world snapshot is constructed.</summary>
    public void WriteSave(Utf8JsonWriter writer)
    {
        if (Battle!=null) throw new InvalidOperationException("A campaign save requires a retired encounter.");
        writer.WriteStartObject(); writer.WriteNumber("gold",Gold); writer.WriteNumber("random_seed",RandomSeed); writer.WriteNumber("party_frame_mask",PartyFrameMask);
        writer.WriteStartArray("variables"); foreach (ushort word in Variables.Words) writer.WriteNumberValue(word); writer.WriteEndArray();
        writer.WriteStartArray("geometry");
        writer.WriteNumberValue(GeometryRegisters.At21A0); writer.WriteNumberValue(GeometryRegisters.At21A4); writer.WriteNumberValue(GeometryRegisters.At21A2);
        writer.WriteNumberValue(GeometryRegisters.At21A6); writer.WriteNumberValue(GeometryRegisters.At21AA); writer.WriteNumberValue(GeometryRegisters.At21A8); writer.WriteEndArray();
        writer.WritePropertyName("world_map"); WorldMap.WriteSave(writer);
        writer.WriteNumber("record_overwrites",RecordOverwrites); writer.WriteBoolean("advanced_deathblows",AdvancedDeathblows); WriteMenuState(writer);
        writer.WritePropertyName("resume"); Resume.WriteSave(writer);
        writer.WriteStartArray("ammunition_counters"); foreach (int counter in AmmunitionCounters) writer.WriteNumberValue(counter); writer.WriteEndArray();
        writer.WriteStartArray("active"); foreach (var member in Roster.Active) writer.WriteNumberValue(member.Id); writer.WriteEndArray();
        // The field guest holds a slot and a recruited bit but no character record.
        writer.WriteStartObject("guest"); writer.WriteBoolean("recruited",GuestRecruited); writer.WriteNumber("slot",GuestSlot); writer.WriteEndObject();
        writer.WriteStartArray("characters"); foreach (var member in Roster.Active) member.WriteSave(writer); foreach (var member in Roster.Inactive) member.WriteSave(writer); writer.WriteEndArray();
        writer.WritePropertyName("names"); Names.WriteSave(writer);
        writer.WritePropertyName("inventory"); Inventory.WriteSave(writer); writer.WriteEndObject();
    }
    public static XenoWorld ReadSave(JsonElement source)
    {
        var world=new XenoWorld { Gold=source.GetProperty("gold").GetUInt32(),RandomSeed=source.GetProperty("random_seed").GetUInt32(),GeometryRegisters=FieldGeometryRegisters.Load(source.GetProperty("geometry")) };
        if(source.TryGetProperty("party_frame_mask",out var frameMask))world.PartyFrameMask=frameMask.GetUInt32();
        if(source.TryGetProperty("world_map",out var worldMap))
        {
            if(source.TryGetProperty("script_registers",out _) || source.TryGetProperty("marker_registers",out _))throw new ArgumentException("A save names its world-map travel state twice.");
            world.WorldMap.ReadSave(worldMap);
        }
        else
        {
            if(source.TryGetProperty("script_registers",out var registers))world.WorldMap.ReadLegacyScriptRegisters(registers);
            if(source.TryGetProperty("marker_registers",out var markers))world.WorldMap.ReadLegacyMarkerRegisters(markers);
        }
        if(source.TryGetProperty("record_overwrites",out var overwrites))
        {
            world.RecordOverwrites=overwrites.GetUInt16();
            if((world.RecordOverwrites&~0x3000)!=0)throw new ArgumentException("A save has unknown character record overwrite flags.");
        }
        // A save written before the counters were typed keeps the New Game value: nothing could have changed them.
        if(source.TryGetProperty("ammunition_counters",out var counters))
        {
            if(counters.GetArrayLength()!=world.AmmunitionCounters.Length)throw new ArgumentException("A save has the wrong ammunition counter count.");
            int counter=0;foreach(var value in counters.EnumerateArray()){int amount=value.GetInt32();if(amount is <0 or >255)throw new ArgumentException("A save has an invalid ammunition counter.");world.AmmunitionCounters[counter++]=amount;}
        }
        if(source.TryGetProperty("advanced_deathblows",out var deathblows))world.AdvancedDeathblows=deathblows.GetBoolean();
        world.ReadMenuState(source);
        // A campaign written before the resume words were typed has none.
        if(source.TryGetProperty("resume",out var resume))world.Resume.ReadSave(resume);
        if(source.TryGetProperty("names",out var names))world.Names.ReadSave(names);
        var variables=source.GetProperty("variables");
        if (variables.GetArrayLength()!=world.Variables.Words.Length) throw new ArgumentException("A save has the wrong campaign word count.");
        int address=0; foreach (var word in variables.EnumerateArray()) { world.Variables.Write(address,word.GetUInt16()); address+=2; }
        var characters=source.GetProperty("characters");
        if (characters.GetArrayLength()!=11) throw new ArgumentException("A Xenogears save requires eleven unique character records.");
        foreach (var character in characters.EnumerateArray()) world.Roster.AddInactive(CharacterState.ReadSave(character));
        // Each character's saved Gear becomes (or joins) the campaign's record of that Gear; a record naming none of the 20
        // (none, -1) stays the character's own.
        for (int id=0;id<11;id++) if (world.Roster.TryGet(id,out var member) && (uint)member.Gear.Id<(uint)world.Gears.Length) world.AssignGear(member,member.Gear.Id);
        var active=source.GetProperty("active");
        if (active.GetArrayLength() is <1 or >3) throw new ArgumentException("The saved active party has an invalid size.");
        Span<int> membership=stackalloc int[3]; int count=0; foreach (var member in active.EnumerateArray()) membership[count++]=member.GetInt32();
        world.Roster.SetActive(membership[..count]);
        if (source.TryGetProperty("guest",out var guest)) world.RestoreGuest(guest.GetProperty("recruited").GetBoolean(),guest.GetProperty("slot").GetInt32());
        world.Inventory.ReadSave(source.GetProperty("inventory")); return world;
    }
}

public sealed partial class CharacterState
{
    public void WriteSave(Utf8JsonWriter writer)
    {
        if (InEncounter) throw new InvalidOperationException("A character save requires persistent status.");
        writer.WriteStartObject(); writer.WriteNumber("Id",Id);
        writer.WriteNumber(nameof(Hp),Hp);
        writer.WriteNumber(nameof(MaxHp),MaxHp);
        writer.WriteNumber(nameof(Ep),Ep);
        writer.WriteNumber(nameof(MaxEp),MaxEp);
        writer.WriteNumber(nameof(Attack),Attack);
        writer.WriteNumber(nameof(Defence),Defence);
        writer.WriteNumber(nameof(Armour),Armour);
        writer.WriteNumber(nameof(Hit),Hit);
        writer.WriteNumber(nameof(Evade),Evade);
        writer.WriteNumber(nameof(SpecialAccuracy),SpecialAccuracy);
        writer.WriteNumber(nameof(Agility),Agility);
        writer.WriteNumber(nameof(Ether),Ether);
        writer.WriteNumber(nameof(EtherDefence),EtherDefence);
        writer.WriteNumber(nameof(WeaponId),WeaponId);
        writer.WriteNumber(nameof(PowerTrait0),PowerTrait0);writer.WriteNumber(nameof(PowerTrait1),PowerTrait1);writer.WriteNumber(nameof(PowerTrait2),PowerTrait2);writer.WriteNumber(nameof(PowerTrait3),PowerTrait3);
        writer.WriteNumber(nameof(WeightBase),WeightBase);
        writer.WriteNumber(nameof(WeightExtra),WeightExtra);
        writer.WriteNumber(nameof(AttackBonus),AttackBonus);
        writer.WriteNumber(nameof(DriveAttack),DriveAttack);
        writer.WriteNumber(nameof(DriveDefence),DriveDefence);
        writer.WriteNumber(nameof(DriveEther),DriveEther);
        writer.WriteNumber(nameof(DriveEtherDefence),DriveEtherDefence);
        writer.WriteNumber(nameof(DriveAgility),DriveAgility);
        writer.WriteNumber(nameof(DefenceBonus),DefenceBonus);
        writer.WriteNumber(nameof(AgilityBonus),AgilityBonus);
        writer.WriteNumber(nameof(EtherBonus),EtherBonus);
        writer.WriteNumber(nameof(EtherDefenceBonus),EtherDefenceBonus);
        writer.WriteNumber(nameof(HitBonus),HitBonus);
        writer.WriteNumber(nameof(EvadeBonus),EvadeBonus);
        writer.WriteNumber(nameof(Bonus30),Bonus30);
        writer.WriteNumber(nameof(Bonus31),Bonus31);
        writer.WriteNumber(nameof(WeaponTrait0),WeaponTrait0);
        writer.WriteNumber(nameof(WeaponTrait2),WeaponTrait2);
        writer.WriteNumber(nameof(WeaponTrait3),WeaponTrait3);
        writer.WriteNumber(nameof(SecondWeaponTrait0),SecondWeaponTrait0);
        writer.WriteNumber(nameof(SecondWeaponTrait2),SecondWeaponTrait2);
        writer.WriteNumber(nameof(SecondWeaponTrait3),SecondWeaponTrait3);
        writer.WriteNumber(nameof(WeightTenths),WeightTenths);
        writer.WriteStartArray(nameof(Ammunition));foreach(int ammunition in Ammunition)writer.WriteNumberValue(ammunition);writer.WriteEndArray();
        writer.WriteStartArray(nameof(ExtraGuns));foreach(int gun in ExtraGuns)writer.WriteNumberValue(gun);writer.WriteEndArray();
        writer.WriteNumber(nameof(Ammunition4),Ammunition4);
        writer.WriteNumber(nameof(Level),Level);
        writer.WriteNumber(nameof(EtherLevel),EtherLevel);
        writer.WriteNumber(nameof(Abilities0),Abilities0);
        writer.WriteNumber(nameof(Abilities1),Abilities1);
        writer.WriteNumber(nameof(Abilities2),Abilities2);
        writer.WriteNumber(nameof(Abilities3),Abilities3);
        writer.WriteNumber(nameof(GearCommandFlags),GearCommandFlags);
        writer.WriteNumber(nameof(PhysicalExpRemaining),PhysicalExpRemaining);
        writer.WriteNumber(nameof(EtherExpRemaining),EtherExpRemaining);
        writer.WriteNumber(nameof(EntityFlags),EntityFlags);
        writer.WriteNumber(nameof(CommandLoadout),CommandLoadout);
        writer.WriteNumber(nameof(CommandsDefault),CommandsDefault);
        writer.WriteNumber(nameof(KillTracker),KillTracker);
        writer.WriteNumber(nameof(StopTicks),StopTicks);
        writer.WriteNumber(nameof(ApPerTurn),ApPerTurn);
        writer.WriteNumber(nameof(ApStock),ApStock);
        writer.WriteNumber(nameof(LearningRate),LearningRate);
        writer.WriteNumber(nameof(LearningModifier),LearningModifier);
        writer.WriteNumber(nameof(PhysicalExp),PhysicalExp);
        writer.WriteNumber(nameof(EtherExp),EtherExp);
        writer.WriteNumber(nameof(Status32),Status32);
        writer.WriteNumber(nameof(Status34),Status34);
        writer.WriteNumber(nameof(Status36),Status36);
        writer.WriteNumber(nameof(Status38),Status38);
        writer.WriteNumber(nameof(Status7c),Status7c);
        writer.WriteNumber(nameof(Status7e),Status7e);
        writer.WriteNumber(nameof(Status80),Status80);
        writer.WriteNumber(nameof(Status82),Status82);
        writer.WriteNumber(nameof(Status84),Status84);
        writer.WriteNumber(nameof(Status86),Status86);
        writer.WriteNumber(nameof(Status88),Status88);
        writer.WriteNumber(nameof(Status8a),Status8a);
        writer.WriteNumber(nameof(Status8c),Status8c);
        writer.WriteNumber(nameof(Status8e),Status8e);
        writer.WriteNumber(nameof(CommandsEnabled),CommandsEnabled);
        writer.WriteBoolean(nameof(Mounted),Mounted);
        writer.WriteBoolean(nameof(Available),Available);
        writer.WriteBoolean(nameof(PartyLocked),PartyLocked);
        writer.WriteStartArray(nameof(Accessories)); foreach (int value in Accessories) writer.WriteNumberValue(value); writer.WriteEndArray();
        writer.WriteStartArray(nameof(Proficiency)); foreach (int value in Proficiency) writer.WriteNumberValue(value); writer.WriteEndArray();
        writer.WriteStartArray(nameof(StatusTimers)); foreach (int value in StatusTimers) writer.WriteNumberValue(value); writer.WriteEndArray();
        writer.WritePropertyName(nameof(Gear)); Gear.WriteSave(writer); writer.WriteEndObject();
    }
    /// <summary>A save written before the menu's equipment bytes were typed holds none; the next recalculation rebuilds them.</summary>
    private static int Optional(JsonElement source,string name) => source.TryGetProperty(name,out var value)?value.GetInt32():0;
    public static CharacterState ReadSave(JsonElement source)
    {
        int id=source.GetProperty("Id").GetInt32(); if ((uint)id>=11) throw new ArgumentException("The saved character has an invalid source identity.");
        var character=new CharacterState(id)
        {
            Hp=source.GetProperty(nameof(Hp)).GetInt64(),
            MaxHp=source.GetProperty(nameof(MaxHp)).GetInt64(),
            Ep=source.GetProperty(nameof(Ep)).GetInt64(),
            MaxEp=source.GetProperty(nameof(MaxEp)).GetInt64(),
            Attack=source.GetProperty(nameof(Attack)).GetInt32(),
            Defence=source.GetProperty(nameof(Defence)).GetInt32(),
            Armour=source.GetProperty(nameof(Armour)).GetInt32(),
            Hit=source.GetProperty(nameof(Hit)).GetInt32(),
            Evade=source.GetProperty(nameof(Evade)).GetInt32(),
            SpecialAccuracy=source.GetProperty(nameof(SpecialAccuracy)).GetInt32(),
            Agility=source.GetProperty(nameof(Agility)).GetInt32(),
            Ether=source.GetProperty(nameof(Ether)).GetInt32(),
            EtherDefence=source.GetProperty(nameof(EtherDefence)).GetInt32(),
            WeaponId=source.GetProperty(nameof(WeaponId)).GetInt32(),
            PowerTrait0=source.GetProperty(nameof(PowerTrait0)).GetInt32(),PowerTrait1=source.GetProperty(nameof(PowerTrait1)).GetInt32(),PowerTrait2=source.GetProperty(nameof(PowerTrait2)).GetInt32(),PowerTrait3=source.GetProperty(nameof(PowerTrait3)).GetInt32(),
            WeightBase=source.GetProperty(nameof(WeightBase)).GetInt32(),
            WeightExtra=source.GetProperty(nameof(WeightExtra)).GetInt32(),
            AttackBonus=Optional(source,nameof(AttackBonus)),
            DriveAttack=Optional(source,nameof(DriveAttack)),
            DriveDefence=Optional(source,nameof(DriveDefence)),
            DriveEther=Optional(source,nameof(DriveEther)),
            DriveEtherDefence=Optional(source,nameof(DriveEtherDefence)),
            DriveAgility=Optional(source,nameof(DriveAgility)),
            DefenceBonus=Optional(source,nameof(DefenceBonus)),
            AgilityBonus=Optional(source,nameof(AgilityBonus)),
            EtherBonus=Optional(source,nameof(EtherBonus)),
            EtherDefenceBonus=Optional(source,nameof(EtherDefenceBonus)),
            HitBonus=Optional(source,nameof(HitBonus)),
            EvadeBonus=Optional(source,nameof(EvadeBonus)),
            Bonus30=Optional(source,nameof(Bonus30)),
            Bonus31=Optional(source,nameof(Bonus31)),
            WeaponTrait0=Optional(source,nameof(WeaponTrait0)),
            WeaponTrait2=Optional(source,nameof(WeaponTrait2)),
            WeaponTrait3=Optional(source,nameof(WeaponTrait3)),
            SecondWeaponTrait0=Optional(source,nameof(SecondWeaponTrait0)),
            SecondWeaponTrait2=Optional(source,nameof(SecondWeaponTrait2)),
            SecondWeaponTrait3=Optional(source,nameof(SecondWeaponTrait3)),
            WeightTenths=Optional(source,nameof(WeightTenths)),
            Level=source.GetProperty(nameof(Level)).GetInt32(),
            EtherLevel=source.GetProperty(nameof(EtherLevel)).GetInt32(),
            Abilities0=source.GetProperty(nameof(Abilities0)).GetInt32(),
            Abilities1=source.GetProperty(nameof(Abilities1)).GetInt32(),
            Abilities2=source.GetProperty(nameof(Abilities2)).GetInt32(),
            Abilities3=source.GetProperty(nameof(Abilities3)).GetInt32(),
            GearCommandFlags=source.TryGetProperty(nameof(GearCommandFlags),out var gearCommandFlags)?gearCommandFlags.GetInt32():0,
            PhysicalExpRemaining=source.GetProperty(nameof(PhysicalExpRemaining)).GetInt32(),
            EtherExpRemaining=source.GetProperty(nameof(EtherExpRemaining)).GetInt32(),
            EntityFlags=source.GetProperty(nameof(EntityFlags)).GetInt32(),
            CommandLoadout=source.GetProperty(nameof(CommandLoadout)).GetInt32(),
            CommandsDefault=source.GetProperty(nameof(CommandsDefault)).GetInt32(),
            KillTracker=source.GetProperty(nameof(KillTracker)).GetInt32(),
            StopTicks=source.GetProperty(nameof(StopTicks)).GetInt32(),
            ApPerTurn=source.GetProperty(nameof(ApPerTurn)).GetInt32(),
            ApStock=source.GetProperty(nameof(ApStock)).GetInt32(),
            LearningRate=source.GetProperty(nameof(LearningRate)).GetInt32(),
            LearningModifier=source.GetProperty(nameof(LearningModifier)).GetInt32(),
            PhysicalExp=source.GetProperty(nameof(PhysicalExp)).GetUInt32(),
            EtherExp=source.GetProperty(nameof(EtherExp)).GetUInt32(),
            Status32=source.GetProperty(nameof(Status32)).GetInt32(),
            Status34=source.GetProperty(nameof(Status34)).GetInt32(),
            Status36=source.GetProperty(nameof(Status36)).GetInt32(),
            Status38=source.GetProperty(nameof(Status38)).GetInt32(),
            Status7c=source.GetProperty(nameof(Status7c)).GetInt32(),
            Status7e=source.GetProperty(nameof(Status7e)).GetInt32(),
            Status80=source.GetProperty(nameof(Status80)).GetInt32(),
            Status82=source.GetProperty(nameof(Status82)).GetInt32(),
            Status84=source.GetProperty(nameof(Status84)).GetInt32(),
            Status86=source.GetProperty(nameof(Status86)).GetInt32(),
            Status88=source.GetProperty(nameof(Status88)).GetInt32(),
            Status8a=source.GetProperty(nameof(Status8a)).GetInt32(),
            Status8c=source.GetProperty(nameof(Status8c)).GetInt32(),
            Status8e=source.GetProperty(nameof(Status8e)).GetInt32(),
            CommandsEnabled=source.GetProperty(nameof(CommandsEnabled)).GetInt32(),
            Mounted=source.GetProperty(nameof(Mounted)).GetBoolean(),
            Available=source.GetProperty(nameof(Available)).GetBoolean(),
        };
        if(source.TryGetProperty(nameof(PartyLocked),out var partyLocked))character.PartyLocked=partyLocked.GetBoolean();
        if(source.TryGetProperty(nameof(Ammunition4),out var ammunition4))character.Ammunition4=ammunition4.GetInt32();
        if (character.Hp<0 || character.MaxHp<0 || character.Hp>character.MaxHp || character.Ep<0 || character.MaxEp<0 || character.Ep>character.MaxEp) throw new ArgumentException("The saved character has invalid HP or EP.");
        var accessories=source.GetProperty(nameof(Accessories));
        if (accessories.GetArrayLength()!=3) throw new ArgumentException("The saved Accessories bank has the wrong source size.");
        for (int index=0;index<3;index++) character.Accessories[index]=accessories[index].GetInt32();
        var proficiency=source.GetProperty(nameof(Proficiency));
        if (proficiency.GetArrayLength()!=7) throw new ArgumentException("The saved Proficiency bank has the wrong source size.");
        for (int index=0;index<7;index++) character.Proficiency[index]=proficiency[index].GetInt32();
        var statustimers=source.GetProperty(nameof(StatusTimers));
        if (statustimers.GetArrayLength()!=13) throw new ArgumentException("The saved StatusTimers bank has the wrong source size.");
        for (int index=0;index<13;index++) character.StatusTimers[index]=statustimers[index].GetInt32();
        if(source.TryGetProperty(nameof(Ammunition),out var ammunition))
        {
            if(ammunition.GetArrayLength()!=character.Ammunition.Length)throw new ArgumentException("The saved ammunition rows have an invalid shape.");
            for(int row=0;row<character.Ammunition.Length;row++)character.Ammunition[row]=ammunition[row].GetInt32();
        }
        if(source.TryGetProperty(nameof(ExtraGuns),out var guns))
        {
            if(guns.GetArrayLength()!=character.ExtraGuns.Length)throw new ArgumentException("The saved extra guns have an invalid shape.");
            for(int gun=0;gun<character.ExtraGuns.Length;gun++)character.ExtraGuns[gun]=guns[gun].GetInt32();
        }
        character.Gear.ReadSave(source.GetProperty(nameof(Gear))); return character;
    }
}

public sealed partial class GearState
{
    public void WriteSave(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber(nameof(Id),Id);
        writer.WriteNumber(nameof(FrameId),FrameId);
        writer.WriteNumber(nameof(EngineId),EngineId);
        writer.WriteNumber(nameof(PrimaryWeaponId),PrimaryWeaponId);
        writer.WriteNumber(nameof(SecondaryWeaponId),SecondaryWeaponId);
        writer.WriteNumber(nameof(TertiaryWeaponId),TertiaryWeaponId);
        writer.WriteNumber(nameof(ArmourId),ArmourId);
        writer.WriteNumber(nameof(WeaponId),WeaponId);
        writer.WriteNumber(nameof(EngineScale),EngineScale);
        writer.WriteNumber(nameof(EngineResponse),EngineResponse);
        writer.WriteNumber(nameof(ArmourBonus),ArmourBonus);
        writer.WriteNumber(nameof(EtherDefenceBonus),EtherDefenceBonus);
        writer.WriteNumber(nameof(AccessoryWeight),AccessoryWeight);
        writer.WriteNumber(nameof(AbilityFlags),AbilityFlags);
        writer.WriteNumber(nameof(WeightPenalty),WeightPenalty);
        writer.WriteNumber(nameof(AccuracyBonus),AccuracyBonus);
        writer.WriteNumber(nameof(PowerBonus),PowerBonus);
        writer.WriteNumber(nameof(Attribute4e),Attribute4e);
        writer.WriteNumber(nameof(SpecialOptions),SpecialOptions);
        writer.WriteNumber(nameof(ElementFire),ElementFire);
        writer.WriteNumber(nameof(ElementWater),ElementWater);
        writer.WriteNumber(nameof(ElementWind),ElementWind);
        writer.WriteNumber(nameof(ElementEarth),ElementEarth);
        writer.WriteNumber(nameof(Attribute54),Attribute54);
        writer.WriteNumber(nameof(Attribute55),Attribute55);
        writer.WriteNumber(nameof(Attribute56),Attribute56);
        writer.WriteNumber(nameof(Attribute57),Attribute57);
        writer.WriteNumber(nameof(WeaponFlags0),WeaponFlags0);
        writer.WriteNumber(nameof(WeaponFlags1),WeaponFlags1);
        writer.WriteNumber(nameof(WeaponFlags2),WeaponFlags2);
        writer.WriteNumber(nameof(WeaponFlags3),WeaponFlags3);
        writer.WriteNumber(nameof(Weight),Weight);
        writer.WriteNumber(nameof(AilmentMask),AilmentMask);
        writer.WriteNumber(nameof(EtherDefence),EtherDefence);
        writer.WriteNumber(nameof(WeightCapacity),WeightCapacity);
        writer.WriteNumber(nameof(Status7e),Status7e);
        writer.WriteNumber(nameof(FrameAttribute9c),FrameAttribute9c);
        writer.WriteNumber(nameof(FrameAttribute9d),FrameAttribute9d);
        writer.WriteNumber(nameof(FrameAttribute9e),FrameAttribute9e);
        writer.WriteNumber(nameof(FrameAttribute9f),FrameAttribute9f);
        writer.WriteNumber(nameof(WeaponStatusMask0),WeaponStatusMask0);
        writer.WriteNumber(nameof(WeaponAccuracy0),WeaponAccuracy0);
        writer.WriteNumber(nameof(WeaponStatusChance0),WeaponStatusChance0);
        writer.WriteNumber(nameof(WeaponStatusMask1),WeaponStatusMask1);
        writer.WriteNumber(nameof(WeaponAccuracy1),WeaponAccuracy1);
        writer.WriteNumber(nameof(WeaponStatusChance1),WeaponStatusChance1);
        writer.WriteNumber(nameof(WeaponStatusMask2),WeaponStatusMask2);
        writer.WriteNumber(nameof(WeaponAccuracy2),WeaponAccuracy2);
        writer.WriteNumber(nameof(WeaponStatusChance2),WeaponStatusChance2);
        writer.WriteNumber(nameof(SecondGunId),SavedSecondGunId);
        writer.WriteNumber(nameof(Attribute74),SavedAttribute74);
        writer.WriteStartArray(nameof(Accessories));foreach(int value in Accessories)writer.WriteNumberValue(value);writer.WriteEndArray();
        writer.WriteStartArray(nameof(StatusDurations));foreach(int value in StatusDurations)writer.WriteNumberValue(value);writer.WriteEndArray();

        writer.WriteNumber(nameof(Hp),Hp);
        writer.WriteNumber(nameof(MaxHp),MaxHp);
        writer.WriteNumber(nameof(Fuel),Fuel);
        writer.WriteNumber(nameof(MaxFuel),MaxFuel);
        writer.WriteNumber(nameof(Status7c),Status7c);
        writer.WriteNumber(nameof(Agility),Agility);
        writer.WriteNumber(nameof(EngineOutput),EngineOutput);
        writer.WriteNumber(nameof(PowerScale),PowerScale);
        writer.WriteNumber(nameof(Armour),Armour);
        writer.WriteNumber(nameof(PowerTrait0),PowerTrait0);
        writer.WriteNumber(nameof(PowerTrait1),PowerTrait1);
        writer.WriteNumber(nameof(PowerTrait2),PowerTrait2);
        writer.WriteNumber(nameof(Status80),Status80);
        writer.WriteNumber(nameof(Status82),Status82);
        writer.WriteNumber(nameof(Status84),Status84);
        writer.WriteNumber(nameof(Status86),Status86);
        writer.WriteEndObject();
    }
    public void ReadSave(JsonElement source)
    {
        Id=source.GetProperty(nameof(Id)).GetInt32();
        FrameId=source.TryGetProperty(nameof(FrameId),out var valueFrameId)?valueFrameId.GetInt32():-1;
        EngineId=source.TryGetProperty(nameof(EngineId),out var valueEngineId)?valueEngineId.GetInt32():0;
        PrimaryWeaponId=source.TryGetProperty(nameof(PrimaryWeaponId),out var valuePrimaryWeaponId)?valuePrimaryWeaponId.GetInt32():0;
        SecondaryWeaponId=source.TryGetProperty(nameof(SecondaryWeaponId),out var valueSecondaryWeaponId)?valueSecondaryWeaponId.GetInt32():0;
        TertiaryWeaponId=source.TryGetProperty(nameof(TertiaryWeaponId),out var valueTertiaryWeaponId)?valueTertiaryWeaponId.GetInt32():0;
        ArmourId=source.TryGetProperty(nameof(ArmourId),out var valueArmourId)?valueArmourId.GetInt32():0;
        WeaponId=source.TryGetProperty(nameof(WeaponId),out var valueWeaponId)?valueWeaponId.GetInt32():0;
        EngineScale=source.TryGetProperty(nameof(EngineScale),out var valueEngineScale)?valueEngineScale.GetInt32():0;
        EngineResponse=source.TryGetProperty(nameof(EngineResponse),out var valueEngineResponse)?valueEngineResponse.GetInt32():0;
        ArmourBonus=source.TryGetProperty(nameof(ArmourBonus),out var valueArmourBonus)?valueArmourBonus.GetInt32():0;
        EtherDefenceBonus=source.TryGetProperty(nameof(EtherDefenceBonus),out var valueEtherDefenceBonus)?valueEtherDefenceBonus.GetInt32():0;
        AccessoryWeight=source.TryGetProperty(nameof(AccessoryWeight),out var valueAccessoryWeight)?valueAccessoryWeight.GetInt32():0;
        AbilityFlags=source.TryGetProperty(nameof(AbilityFlags),out var valueAbilityFlags)?valueAbilityFlags.GetInt32():0;
        WeightPenalty=source.TryGetProperty(nameof(WeightPenalty),out var valueWeightPenalty)?valueWeightPenalty.GetInt32():0;
        AccuracyBonus=source.TryGetProperty(nameof(AccuracyBonus),out var valueAccuracyBonus)?valueAccuracyBonus.GetInt32():0;
        PowerBonus=source.TryGetProperty(nameof(PowerBonus),out var valuePowerBonus)?valuePowerBonus.GetInt32():0;
        Attribute4e=source.TryGetProperty(nameof(Attribute4e),out var valueAttribute4e)?valueAttribute4e.GetInt32():0;
        SpecialOptions=source.TryGetProperty(nameof(SpecialOptions),out var valueSpecialOptions)?valueSpecialOptions.GetInt32():0;
        ElementFire=source.TryGetProperty(nameof(ElementFire),out var valueElementFire)?valueElementFire.GetInt32():0;
        ElementWater=source.TryGetProperty(nameof(ElementWater),out var valueElementWater)?valueElementWater.GetInt32():0;
        ElementWind=source.TryGetProperty(nameof(ElementWind),out var valueElementWind)?valueElementWind.GetInt32():0;
        ElementEarth=source.TryGetProperty(nameof(ElementEarth),out var valueElementEarth)?valueElementEarth.GetInt32():0;
        Attribute54=source.TryGetProperty(nameof(Attribute54),out var valueAttribute54)?valueAttribute54.GetInt32():0;
        Attribute55=source.TryGetProperty(nameof(Attribute55),out var valueAttribute55)?valueAttribute55.GetInt32():0;
        Attribute56=source.TryGetProperty(nameof(Attribute56),out var valueAttribute56)?valueAttribute56.GetInt32():0;
        Attribute57=source.TryGetProperty(nameof(Attribute57),out var valueAttribute57)?valueAttribute57.GetInt32():0;
        WeaponFlags0=source.TryGetProperty(nameof(WeaponFlags0),out var valueWeaponFlags0)?valueWeaponFlags0.GetInt32():0;
        WeaponFlags1=source.TryGetProperty(nameof(WeaponFlags1),out var valueWeaponFlags1)?valueWeaponFlags1.GetInt32():0;
        WeaponFlags2=source.TryGetProperty(nameof(WeaponFlags2),out var valueWeaponFlags2)?valueWeaponFlags2.GetInt32():0;
        WeaponFlags3=source.TryGetProperty(nameof(WeaponFlags3),out var valueWeaponFlags3)?valueWeaponFlags3.GetInt32():0;
        Weight=source.TryGetProperty(nameof(Weight),out var valueWeight)?valueWeight.GetInt32():0;
        AilmentMask=source.TryGetProperty(nameof(AilmentMask),out var valueAilmentMask)?valueAilmentMask.GetInt32():0;
        EtherDefence=source.TryGetProperty(nameof(EtherDefence),out var valueEtherDefence)?valueEtherDefence.GetInt32():0;
        WeightCapacity=source.TryGetProperty(nameof(WeightCapacity),out var valueWeightCapacity)?valueWeightCapacity.GetInt32():0;
        Status7e=source.TryGetProperty(nameof(Status7e),out var valueStatus7e)?valueStatus7e.GetInt32():0;
        FrameAttribute9c=source.TryGetProperty(nameof(FrameAttribute9c),out var valueFrameAttribute9c)?valueFrameAttribute9c.GetInt32():0;
        FrameAttribute9d=source.TryGetProperty(nameof(FrameAttribute9d),out var valueFrameAttribute9d)?valueFrameAttribute9d.GetInt32():0;
        FrameAttribute9e=source.TryGetProperty(nameof(FrameAttribute9e),out var valueFrameAttribute9e)?valueFrameAttribute9e.GetInt32():0;
        FrameAttribute9f=source.TryGetProperty(nameof(FrameAttribute9f),out var valueFrameAttribute9f)?valueFrameAttribute9f.GetInt32():0;
        WeaponStatusMask0=source.TryGetProperty(nameof(WeaponStatusMask0),out var valueWeaponStatusMask0)?valueWeaponStatusMask0.GetInt32():0;
        WeaponAccuracy0=source.TryGetProperty(nameof(WeaponAccuracy0),out var valueWeaponAccuracy0)?valueWeaponAccuracy0.GetInt32():0;
        WeaponStatusChance0=source.TryGetProperty(nameof(WeaponStatusChance0),out var valueWeaponStatusChance0)?valueWeaponStatusChance0.GetInt32():0;
        WeaponStatusMask1=source.TryGetProperty(nameof(WeaponStatusMask1),out var valueWeaponStatusMask1)?valueWeaponStatusMask1.GetInt32():0;
        WeaponAccuracy1=source.TryGetProperty(nameof(WeaponAccuracy1),out var valueWeaponAccuracy1)?valueWeaponAccuracy1.GetInt32():0;
        WeaponStatusChance1=source.TryGetProperty(nameof(WeaponStatusChance1),out var valueWeaponStatusChance1)?valueWeaponStatusChance1.GetInt32():0;
        WeaponStatusMask2=source.TryGetProperty(nameof(WeaponStatusMask2),out var valueWeaponStatusMask2)?valueWeaponStatusMask2.GetInt32():0;
        WeaponAccuracy2=source.TryGetProperty(nameof(WeaponAccuracy2),out var valueWeaponAccuracy2)?valueWeaponAccuracy2.GetInt32():0;
        WeaponStatusChance2=source.TryGetProperty(nameof(WeaponStatusChance2),out var valueWeaponStatusChance2)?valueWeaponStatusChance2.GetInt32():0;
        SecondGunId=source.TryGetProperty(nameof(SecondGunId),out var valueSecondGunId)?valueSecondGunId.GetInt32():-1;
        Attribute74=source.TryGetProperty(nameof(Attribute74),out var valueAttribute74)?valueAttribute74.GetInt32():-1;
        if(source.TryGetProperty(nameof(Accessories),out var valueAccessories)) { if(valueAccessories.GetArrayLength()!=3)throw new ArgumentException("Invalid saved Gear accessory count.");for(int slot=0;slot<3;slot++)Accessories[slot]=valueAccessories[slot].GetInt32(); }
        if(source.TryGetProperty(nameof(StatusDurations),out var valueStatusDurations)) { if(valueStatusDurations.GetArrayLength()!=16)throw new ArgumentException("Invalid saved Gear status_duration count.");for(int slot=0;slot<16;slot++)StatusDurations[slot]=valueStatusDurations[slot].GetInt32(); }

        Hp=source.GetProperty(nameof(Hp)).GetInt64();
        MaxHp=source.GetProperty(nameof(MaxHp)).GetInt64();
        Fuel=source.GetProperty(nameof(Fuel)).GetInt64();
        MaxFuel=source.GetProperty(nameof(MaxFuel)).GetInt64();
        Status7c=source.GetProperty(nameof(Status7c)).GetInt32();
        Agility=source.GetProperty(nameof(Agility)).GetInt32();
        EngineOutput=source.TryGetProperty(nameof(EngineOutput),out var engine_output)?engine_output.GetInt32():0;
        PowerScale=source.TryGetProperty(nameof(PowerScale),out var power_scale)?power_scale.GetInt32():0;
        Armour=source.TryGetProperty(nameof(Armour),out var armour)?armour.GetInt32():0;
        PowerTrait0=source.TryGetProperty(nameof(PowerTrait0),out var power_trait0)?power_trait0.GetInt32():0;
        PowerTrait1=source.TryGetProperty(nameof(PowerTrait1),out var power_trait1)?power_trait1.GetInt32():0;
        PowerTrait2=source.TryGetProperty(nameof(PowerTrait2),out var power_trait2)?power_trait2.GetInt32():0;
        Status80=source.TryGetProperty(nameof(Status80),out var status80)?status80.GetInt32():0;
        Status82=source.TryGetProperty(nameof(Status82),out var status82)?status82.GetInt32():0;
        Status84=source.TryGetProperty(nameof(Status84),out var status84)?status84.GetInt32():0;
        Status86=source.TryGetProperty(nameof(Status86),out var status86)?status86.GetInt32():0;
        // Retail leaves HP (and fuel) above the maximum: New Game's Gear record 14 holds HP 99999 (kernel directory 16 file 1
        // +0x978 + 14 * 0xa4 + 0x60), and the card load 801e4d10 sets MaxHP from the frame (801e41c0: 20000) and then stores
        // the card's HP back (801e4ebc..801e4ef4), so a loaded campaign holds 99999 of 20000 (record 9: 14800 of 14000).
        // A save of that campaign must read back; only negatives are refused.
        if (Hp<0 || MaxHp<0 || Fuel<0 || MaxFuel<0) throw new ArgumentException("The saved Gear has invalid resources.");
    }
}

public sealed partial class InventoryState
{
    public void WriteSave(Utf8JsonWriter writer)
    {
        writer.WriteStartArray();
        foreach (var bank in Categories)
        {
            writer.WriteStartArray(); foreach (var slot in bank)
            {
                if (slot.Item==0) writer.WriteNullValue();
                else { writer.WriteStartArray(); writer.WriteNumberValue(slot.Item); writer.WriteNumberValue(slot.Quantity); writer.WriteEndArray(); }
            }
            writer.WriteEndArray();
        }
        writer.WriteEndArray();
    }
    public void ReadSave(JsonElement source)
    {
        ReadOnlySpan<int> capacities=[150,100,200,100,150];
        if (source.GetArrayLength()!=capacities.Length) throw new ArgumentException("The saved inventory has the wrong source category count.");
        var categories=new ItemStack[capacities.Length][]; Span<bool> seen=stackalloc bool[256];
        for (int category=0;category<categories.Length;category++)
        {
            var bank=source[category]; if (bank.GetArrayLength()!=capacities[category]) throw new ArgumentException("The saved inventory has the wrong ordered slot capacity.");
            categories[category]=new ItemStack[bank.GetArrayLength()]; seen.Clear(); int index=0;
            foreach (var entry in bank.EnumerateArray())
            {
                if (entry.ValueKind!=JsonValueKind.Null)
                {
                    if (entry.GetArrayLength()!=2) throw new ArgumentException("The saved item stack has an invalid shape.");
                    int item=entry[0].GetInt32(),quantity=entry[1].GetInt32();
                    if (item is <1 or >255 || quantity is <0 or >99 || seen[item]) throw new ArgumentException("The saved inventory contains an invalid or repeated stack.");
                    seen[item]=true; categories[category][index]=new() { Item=item,Quantity=quantity };
                }
                index++;
            }
        }
        Categories=categories;
    }
}
