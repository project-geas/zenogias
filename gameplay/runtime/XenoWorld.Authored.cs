// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;

namespace Xeno;

public sealed partial class XenoWorld
{
    /// <summary>Bits 0x2000 and 0x1000 of [8005a39c]+22b6: field fe d0 (8008764c) sets them when it overwrites
    /// character record 9 or 10. The word's other bits are installed battle rules, not campaign state.</summary>
    public ushort RecordOverwrites;
    /// <summary>Bit 0x4000 of [8005a39c]+22b6, clear in the New Game image and set by field fe d1 (8008754c). The
    /// Result rules read it: AP per turn may pass 6 and the deathblow unlock walk may go past its seventh entry.</summary>
    public bool AdvancedDeathblows;

    /// <summary>Field fe d0: one authored overwrite of a character record by another. The destination keeps its
    /// identity, roster bank and availability; nothing links the two records afterwards.</summary>
    public void OverwriteCharacter(int source,int destination)
    {
        if (Battle!=null) throw new InvalidOperationException("A character record cannot be overwritten during an encounter.");
        if (source==destination) throw new ArgumentException("A character record cannot overwrite itself.");
        Roster.Get(destination).OverwriteFrom(Roster.Get(source));
        if (destination==9) RecordOverwrites|=0x2000; else if (destination==10) RecordOverwrites|=0x1000;
    }
}

public sealed partial class XenoWorld
{
    /// <summary>Field fe e1 (80087580): Gear record <paramref name="destination"/> becomes a byte copy of record
    /// <paramref name="source"/> (0xa4 bytes at +0x978 + 0xa4 * id). The destination keeps its identity (the index, not a
    /// byte of the record); characters that name it see the copied values.</summary>
    public void OverwriteGear(int source,int destination)
    {
        if (Battle!=null) throw new InvalidOperationException("A Gear record cannot be overwritten during an encounter.");
        if ((uint)source>=(uint)Gears.Length || (uint)destination>=(uint)Gears.Length) throw new ArgumentOutOfRangeException(nameof(source),$"fe e1 names Gear records {source} and {destination} of {Gears.Length}.");
        if (source==destination) return;
        var from=GearRecord(source); var to=GearRecord(destination);
        CharacterState.CopyFields(from,to,typeof(GearState),static field=>field.Name is "Id" or "<Id>k__BackingField");
    }
}

public sealed partial class CharacterState
{
    /// <summary>Copy the retail 0xa4-byte character record and 0x20-byte ability record. Retail's record names its
    /// Gear by index; this record owns its Gear, so the Gear record comes with the index. Availability, the party
    /// lock and the mounted body live outside those retail records and stay with the destination.</summary>
    internal void OverwriteFrom(CharacterState source)
    {
        if (InEncounter || source.InEncounter) throw new InvalidOperationException("A character record cannot be overwritten during an encounter.");
        Hp=source.Hp; MaxHp=source.MaxHp; Ep=source.Ep; MaxEp=source.MaxEp;
        Attack=source.Attack; Defence=source.Defence; Armour=source.Armour; Hit=source.Hit; Evade=source.Evade; SpecialAccuracy=source.SpecialAccuracy;
        Agility=source.Agility; Ether=source.Ether; EtherDefence=source.EtherDefence;
        WeaponId=source.WeaponId; WeightBase=source.WeightBase; WeightExtra=source.WeightExtra;
        AttackBonus=source.AttackBonus; DriveAttack=source.DriveAttack; DriveDefence=source.DriveDefence; DriveEther=source.DriveEther; DriveEtherDefence=source.DriveEtherDefence; DriveAgility=source.DriveAgility; DefenceBonus=source.DefenceBonus; AgilityBonus=source.AgilityBonus; EtherBonus=source.EtherBonus; EtherDefenceBonus=source.EtherDefenceBonus; HitBonus=source.HitBonus; EvadeBonus=source.EvadeBonus; Bonus30=source.Bonus30; Bonus31=source.Bonus31;
        WeaponTrait0=source.WeaponTrait0; WeaponTrait2=source.WeaponTrait2; WeaponTrait3=source.WeaponTrait3; SecondWeaponTrait0=source.SecondWeaponTrait0; SecondWeaponTrait2=source.SecondWeaponTrait2; SecondWeaponTrait3=source.SecondWeaponTrait3; WeightTenths=source.WeightTenths; source.Ammunition.CopyTo(Ammunition,0); Ammunition4=source.Ammunition4; source.ExtraGuns.CopyTo(ExtraGuns,0);
        PowerTrait0=source.PowerTrait0; PowerTrait1=source.PowerTrait1; PowerTrait2=source.PowerTrait2; PowerTrait3=source.PowerTrait3;
        Level=source.Level; EtherLevel=source.EtherLevel; Abilities0=source.Abilities0; Abilities1=source.Abilities1; Abilities2=source.Abilities2; Abilities3=source.Abilities3;
        GearCommandFlags=source.GearCommandFlags; PhysicalExp=source.PhysicalExp; EtherExp=source.EtherExp;
        PhysicalExpRemaining=source.PhysicalExpRemaining; EtherExpRemaining=source.EtherExpRemaining;
        Status32=source.Status32; Status34=source.Status34; Status36=source.Status36; Status38=source.Status38;
        Status7c=source.Status7c; Status7e=source.Status7e; Status80=source.Status80; Status82=source.Status82; Status84=source.Status84; Status86=source.Status86;
        Status88=source.Status88; Status8a=source.Status8a; Status8c=source.Status8c; Status8e=source.Status8e; CommandsEnabled=source.CommandsEnabled;
        EntityFlags=source.EntityFlags; CommandLoadout=source.CommandLoadout; CommandsDefault=source.CommandsDefault; KillTracker=source.KillTracker; StopTicks=source.StopTicks;
        ApPerTurn=source.ApPerTurn; ApStock=source.ApStock; LearningRate=source.LearningRate; LearningModifier=source.LearningModifier;
        source.Accessories.CopyTo(Accessories,0); source.Proficiency.CopyTo(Proficiency,0); source.StatusTimers.CopyTo(StatusTimers,0);
        using var buffer=new MemoryStream();
        using (var writer=new Utf8JsonWriter(buffer)) source.Gear.WriteSave(writer);
        using var record=JsonDocument.Parse(buffer.GetBuffer().AsMemory(0,(int)buffer.Length)); Gear.ReadSave(record.RootElement);
    }
}
