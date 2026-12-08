// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Party;
using Xeno.Combat;

namespace Xeno;

/// <summary>The campaign owns character records. Encounters refer to these exact records.</summary>
public sealed partial class XenoWorld
{
    public Roster<int, CharacterState> Roster { get; } = new(3, static character => character.Id);
    /// <summary>The save record's 0x200 campaign words ([8005a39c]+0x1930), which the world map, menus and the memory-card
    /// save read and write. A running disc field works on its own bank (800c3a68, FieldVariableBank): field init loads it
    /// from these (80070b94) and the record step copies it back (800a31a8).</summary>
    public ScriptVariables Variables { get; } = new(0,0x400);
    /// <summary>Game clock set by 94/95/96: the executable's mode word (8004f328; 0xff at boot,
    /// bit 0x80 stopped, bit 0x04 counting down) and field-frame counter (8004f318). Neither is saved.</summary>
    public int ClockMode = 0xff, ClockTicks;
    /// <summary>One field frame of 800a325c (FieldInterpreter.StepGameClock) over script variable 10. Returns whether
    /// it wrote the word.</summary>
    public bool StepClock(out int word) => Xeno.Field.FieldInterpreter.StepGameClock(ClockMode, ref ClockTicks, Variables.Read(10, false), out word);
    /// <summary>800594d0, the result byte (a battle's result, the load screen's; 0 when a menu module starts). The field's
    /// record step publishes it as variable 0x46 (800a314c). Not saved: the kernel word starts at 0.</summary>
    public int ResultByte;
    /// <summary>8005941c (u16), the party's counted turns of the current or last battle. Every write on the disc: battle
    /// setup 801e4048 (directory 12 file 2, stage 1 of 801e5840) clears it (BattleEncounter's construction); the battle
    /// overlay adds one when a party member's command phase returns still counting (800720b4..800720d8,
    /// XenogearsCombatRules.CommandPhaseReturned). Its one reader is the field's record step, which publishes it as
    /// variable 0x44 (800a3100), so the save record (+0x1974, card data +0x1178) holds it as of that step. The card load
    /// does not set the kernel word (no other writer), so a loaded save's variable 0x44 lasts until the next record step.</summary>
    public int BattleCounter;
    /// <summary>800c3d64 (u16), the target mask of the last ability selection (80084628..800851e8: the item and technique
    /// selection writes it; the automatic turn's group Ether 8008af10 reads it). It lies in the battle module's BSS
    /// (module 2 of the table 8001808c: code end 800c3a6c, BSS end 800d39f0), which the module switch 80019acc zeroes before it
    /// reads the overlay (80019b5c..80019b64: 80019560 clears code end + 4 .. BSS end when the entry's flag is set): every
    /// battle, from a field or the world map, starts with it 0 (<see cref="BeginBattle"/>). Outside a battle the same RAM is the
    /// field's variable bank (field BSS) or the world map's heap (from 8009d810, its BSS end + 4); neither reaches a battle.</summary>
    public int AbilityTargetMask;
    /// <summary>The play-time bytes 80059484 (hours), 80059420 (minutes), 80059418 (seconds): the vertical-blank step
    /// 80035e44 counts them from its own frame byte 80059370 (60 frames a second) and stops at 100 hours (800501f8 = 1).
    /// They count the same vertical blanks as <see cref="PlayTime"/>, so they are read from it.</summary>
    public (int Hours, int Minutes, int Seconds) PlayClock()
    {
        uint seconds = Math.Min(PlayTime / 60, 100u * 3600);
        return ((int)(seconds / 3600), (int)(seconds / 60 % 60), (int)(seconds % 60));
    }
    /// <summary>The kernel's rotating picture slots (80059194 / 80059196), which every sprite interpreter (field and battle)
    /// takes from and the game keeps for as long as it runs (not saved).</summary>
    public RotatingPictureSlots PictureSlots { get; } = new();
    public uint RandomSeed;
    public uint PartyFrameMask=65535;
    public FieldGeometryRegisters GeometryRegisters;
    public uint Gold;
    public InventoryState Inventory { get; } = new();
    /// <summary>
    /// Save block +0x22b8..0x2317: the loaded-ammunition counters. The Equip screen reads and writes the one of a character
    /// weapon id at +0x2286+id (801df188), so ids 50..99 own the first fifty. The New Game block holds 100 in each.
    /// </summary>
    public int[] AmmunitionCounters { get; } = NewAmmunitionCounters();
    public const int FirstAmmunition=50;
    private static int[] NewAmmunitionCounters() { var counters=new int[96];Array.Fill(counters,100);return counters; }
    public BattleState? Battle { get; private set; }
    /// <summary>The standard entry's piece buffer of the battle being started (800b7424, Encounter and Scripted entries;
    /// null for the other entries): the battle start lays it out before the loader runs, headless or drawn
    /// (<see cref="Xeno.Combat.BattleEntryCapture"/>); the encounter built next takes it (BattleEncounter.FromDisc).</summary>
    public Xeno.Combat.BattleEntryCapture? EntryCapture;

    public BattleState BeginBattle(bool fieldParty = true)
    {
        if (Battle != null) throw new InvalidOperationException("An encounter is already active.");
        // 80019acc -> 80019560: the battle module's BSS (800c3a70..800d39f0) is zeroed before the overlay runs.
        AbilityTargetMask = 0;
        Battle = new(this, fieldParty); return Battle;
    }

    /// <summary>The fighter in a battle slot. The battle loader (801e53dc) tests each of the three party slots
    /// against the available word and the party frame word (8006f364 &amp; 8006f366 &amp; 7ff, bit test 80089c9c)
    /// and packs the survivors in slot order, so a masked or unavailable member keeps its party slot but does
    /// not fight. An empty slot and the field guest (identity 11) have no bit.</summary>
    public CharacterState? BattlePartyMember(int slot)
    {
        if((uint)slot>=3)throw new ArgumentOutOfRangeException(nameof(slot));
        int member=0;
        for(int source=0;source<3;source++)
            if(PartyRecord(source) is { Available: true } character && (PartyFrameMask&(1u<<character.Id))!=0 && member++==slot)return character;
        return null;
    }

    public void EndBattle()
    {
        if (Battle == null) throw new InvalidOperationException("No encounter is active.");
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
            if (Battle[slot].Filled) Battle[slot].Character.EndEncounter();
        Battle = null;
    }
}

/// <summary>FE0C's six signed halfwords at their verified US overlay addresses. No rendering meaning is inferred.</summary>
public readonly record struct FieldGeometryRegisters(short At21A0, short At21A2, short At21A4, short At21A6, short At21A8, short At21AA)
{
    public static FieldGeometryRegisters Load(System.Text.Json.JsonElement source)
    {
        if (source.ValueKind!=System.Text.Json.JsonValueKind.Array || source.GetArrayLength()!=6) throw new ArgumentException("The source geometry register write requires six halfwords.");
        return new(source[0].GetInt16(),source[2].GetInt16(),source[1].GetInt16(),source[3].GetInt16(),source[5].GetInt16(),source[4].GetInt16());
    }
}

public sealed partial class CharacterState(int id)
{
    public int Id { get; } = id;
    public long Hp, MaxHp, Ep, MaxEp;
    public int Attack, Defence, Armour, Hit, Evade, SpecialAccuracy, Agility, Ether, EtherDefence;
    public int WeaponId, WeightBase, WeightExtra;
    /// <summary>Record bytes +0x28..0x2c, +0x2e..0x31: what the equipped accessories add; rebuilt by the menu's recalculation (801e36d4).</summary>
    public int AttackBonus, DefenceBonus, AgilityBonus, EtherBonus, EtherDefenceBonus, HitBonus, EvadeBonus, Bonus30, Bonus31;
    /// <summary>Record +0x20..0x24: the Perfect Works Drives (attack, defence, ether, ether defence, agility), which its menu
    /// programs write and its battle setup adds (80097f6c..80097ffc, <see cref="FoldDrives"/>). New Game holds zeros.</summary>
    public int DriveAttack, DriveDefence, DriveEther, DriveEtherDefence, DriveAgility;
    /// <summary>This encounter's setup adds the Drives (the rebalanced battle program).</summary>
    internal bool FoldDrives;
    /// <summary>Record +0 (u16), +2, +3 copied from the equipped weapon, and +0x18, +0x1a, +0x1b from the second one (command loadout 4).</summary>
    public int WeaponTrait0, WeaponTrait2, WeaponTrait3, SecondWeaponTrait0, SecondWeaponTrait2, SecondWeaponTrait3;
    /// <summary>Record +0x79: the tenths digit of the body weight (801d78b8).</summary>
    public int WeightTenths;
    /// <summary>Record +0x6f..0x72: the ammunition rows of a gun user.</summary>
    public int[] Ammunition { get; } = new int[4];
    /// <summary>Record +0x73: the byte after the four ammunition rows. The merchant's wearer test 801cdba0 matches an ammunition
    /// id (32h and above) against +0x6f..0x73 of every record; the Equip screen restores it (801df890) and never edits it.</summary>
    public int Ammunition4;
    /// <summary>Record +0x6b..0x6e: a gun user's further guns. The Equip screen pairs ammunition rows 1..3 with the first three (801dea08) and never writes them.</summary>
    public int[] ExtraGuns { get; } = new int[4];
    public int PowerTrait0,PowerTrait1,PowerTrait2,PowerTrait3;
    public bool Mounted, Available, PartyLocked;
    public int[] Accessories { get; } = new int[3];
    public int Level, EtherLevel, Abilities0, Abilities1, Abilities2, Abilities3, GearCommandFlags;
    public uint PhysicalExp, EtherExp;
    public int PhysicalExpRemaining, EtherExpRemaining;
    private StatusValue _status32, _status34, _status36, _status38, _status7c, _status7e, _status80, _status82, _status84, _status86, _status88, _status8a, _status8c, _status8e, _commands;
    public bool InEncounter { get; private set; }
    public int Status32 { get => _status32.Current(InEncounter); set => _status32.Set(value, InEncounter); }
    public int Status34 { get => _status34.Current(InEncounter); set => _status34.Set(value, InEncounter); }
    public int Status36 { get => _status36.Current(InEncounter); set => _status36.Set(value, InEncounter); }
    public int Status38 { get => _status38.Current(InEncounter); set => _status38.Set(value, InEncounter); }
    public int Status7c { get => _status7c.Current(InEncounter); set => _status7c.Set(value, InEncounter); }
    public int Status7e { get => _status7e.Current(InEncounter); set => _status7e.Set(value, InEncounter); }
    public int Status80 { get => _status80.Current(InEncounter); set => _status80.Set(value, InEncounter); }
    public int Status82 { get => _status82.Current(InEncounter); set => _status82.Set(value, InEncounter); }
    public int Status84 { get => _status84.Current(InEncounter); set => _status84.Set(value, InEncounter); }
    public int Status86 { get => _status86.Current(InEncounter); set => _status86.Set(value, InEncounter); }
    public int Status88 { get => _status88.Current(InEncounter); set => _status88.Set(value, InEncounter); }
    public int Status8a { get => _status8a.Current(InEncounter); set => _status8a.Set(value, InEncounter); }
    public int Status8c { get => _status8c.Current(InEncounter); set => _status8c.Set(value, InEncounter); }
    public int Status8e { get => _status8e.Current(InEncounter); set => _status8e.Set(value, InEncounter); }
    public int CommandsEnabled { get => _commands.Current(InEncounter); set => _commands.Set(value, InEncounter); }
    public int EntityFlags, CommandLoadout, CommandsDefault, KillTracker, StopTicks;
    public int ApPerTurn, ApStock, LearningRate, LearningModifier;
    public int[] Proficiency { get; } = new int[7];
    public int[] StatusTimers { get; } = new int[13];
    /// <summary>The character's Gear: record +0xa0 names one of the campaign's 20 Gear records (<see cref="XenoWorld.Gears"/>,
    /// the one owner; <see cref="XenoWorld.AssignGear"/> binds it). A character outside a campaign, or with none (0xff),
    /// holds a record of its own.</summary>
    public GearState Gear { get; private set; } = new();
    internal void BindGear(GearState gear) => Gear = gear;

    internal void BeginEncounter(bool foldCombatBonuses = false)
    {
        if (!InEncounter)
        {
            _foldCombatBonuses = foldCombatBonuses;
            if (foldCombatBonuses)
            {
                // Module 2 clears BSS 800c3a70..800d39f0 before every battle. The three party AP banks
                // at 800d32a0 start empty, including mounted and final escort participants.
                ApStock = 0;
                // The original adds the same maximum-based grant to current resources in-place.
                // It is retained on return (clamped to the saved maximum), rather than subtracted.
                Hp = Math.Min(999L, unchecked((ushort)(Hp + unchecked((ushort)MaxHp) * unchecked((byte)Bonus30) / 20)));
                Ep = Math.Min(99L, unchecked((ushort)(Ep + unchecked((ushort)MaxEp) * unchecked((byte)Bonus31) / 20)));
            }
        }
        InEncounter = Gear.InEncounter = true;
    }
    internal void EndEncounter()
    {
        if (InEncounter && _foldCombatBonuses)
        {
            // 8009bef0 / 801e296c retain current resources, bounded by persistent maxima.
            Hp = Math.Min(Hp, MaxHp); Ep = Math.Min(Ep, MaxEp);
        }
        InEncounter = false;Gear.EndEncounter();
        _combatMaxHpDelta = _combatMaxEpDelta = 0;
        _foldCombatBonuses = false; FoldDrives = false;
        _combatAttackDelta = _combatDefenceDelta = _combatAgilityDelta = _combatEtherDelta =
            _combatEtherDefenceDelta = _combatHitDelta = _combatEvadeDelta = 0;
        // Guard lasts until this actor's next turn, or until the encounter retires.
        // It must never protect a party member during the opening of the next battle.
        EntityFlags &= ~1;
        _status32.Retire(); _status34.Retire(); _status36.Retire(); _status38.Retire();
        _status7c.Retire(); _status7e.Retire(); _status80.Retire(); _status82.Retire(); _status84.Retire(); _status86.Retire();
        _status88.Retire(); _status8a.Retire(); _status8c.Retire(); _status8e.Retire(); _commands.Retire();
    }
}

/// <summary>Persistent status plus encounter additions/removals. Entering combat copies no condition state.</summary>
internal struct StatusValue
{
    private int _persistent, _added, _removed;
    public readonly int Current(bool inEncounter) => inEncounter ? (_persistent | _added) & ~_removed : _persistent;
    public void Set(int value, bool inEncounter)
    {
        if (inEncounter) { _added = value & ~_persistent; _removed = _persistent & ~value; }
        else _persistent = value;
    }
    public void Retire() { _added = _removed = 0; }
}

public sealed partial class GearState
{
    public int Id = -1;
    public int FrameId = -1;
    public int EngineId;
    public int PrimaryWeaponId;
    public int SecondaryWeaponId;
    public int TertiaryWeaponId;
    public int ArmourId;
    public int WeaponId;
    public int EngineScale;
    public int EngineResponse;
    public int ArmourBonus;
    public int EtherDefenceBonus;
    public int AccessoryWeight;
    public int AbilityFlags;
    public int WeightPenalty;
    public int AccuracyBonus;
    public int PowerBonus;
    public int Attribute4e;
    public int SpecialOptions;
    public int ElementFire;
    public int ElementWater;
    public int ElementWind;
    public int ElementEarth;
    public int Attribute54;
    public int Attribute55;
    public int Attribute56;
    public int Attribute57;
    public int WeaponFlags0;
    public int WeaponFlags1;
    public int WeaponFlags2;
    public int WeaponFlags3;
    public int Weight;
    public int AilmentMask;
    public int EtherDefence;
    public int WeightCapacity;
    private StatusValue _status7c,_status7e,_status80,_status82,_status84,_status86;
    internal bool InEncounter;
    public int Status7e { get=>_status7e.Current(InEncounter);set=>_status7e.Set(value,InEncounter); }
    /// <summary>Gear byte 9ch: the tenths removed from a grazing Gear hit (retail 8009d21c), before part bonuses.</summary>
    public int FrameAttribute9c;
    public int FrameAttribute9d;
    public int FrameAttribute9e;
    public int FrameAttribute9f;
    public int WeaponStatusMask0;
    public int WeaponAccuracy0;
    public int WeaponStatusChance0;
    public int WeaponStatusMask1;
    public int WeaponAccuracy1;
    public int WeaponStatusChance1;
    public int WeaponStatusMask2;
    public int WeaponAccuracy2;
    public int WeaponStatusChance2;
    public int[] Accessories { get; } = new int[3];
    public int[] StatusDurations { get; } = new int[16];
    /// <summary>Gear +0xf: the second gun of a two-gun Gear (5 and 13). The Gear Equip screen pairs ammunition row 3 with it
    /// (801deb98) and the menu recalculation copies it into the linked record (801e40cc). A record saved before it was typed
    /// reads the kernel block's New Game value (<see cref="GearKernelRecords"/>).</summary>
    public int SecondGunId { get => _secondGunId >= 0 ? _secondGunId : _secondGunId = GearKernelRecords.SecondGun(Id, _secondGunId); set => _secondGunId = value; }
    /// <summary>Gear +0x74: the Gear's own power attribute (801e3c2c: +0x3c * (+0x74 + +0x56); the battle initializer 80098460
    /// makes +3f = +74 + +56). No routine writes it, so a record saved before it was typed reads the kernel block's New Game
    /// value (<see cref="GearKernelRecords"/>).</summary>
    public int Attribute74 { get => _attribute74 >= 0 ? _attribute74 : _attribute74 = GearKernelRecords.Attribute74(Id, _attribute74); set => _attribute74 = value; }
    /// <summary>The saved values (-1: absent from the save).</summary>
    internal int SavedSecondGunId => _secondGunId;
    internal int SavedAttribute74 => _attribute74;
    private int _secondGunId = -1, _attribute74 = -1;

    public long Hp, MaxHp, Fuel, MaxFuel;
    public int Agility;
    public int EngineOutput, PowerScale, Armour, PowerTrait0, PowerTrait1, PowerTrait2;
    public int Status7c { get=>_status7c.Current(InEncounter);set=>_status7c.Set(value,InEncounter); }
    public int Status80 { get=>_status80.Current(InEncounter);set=>_status80.Set(value,InEncounter); }
    public int Status82 { get=>_status82.Current(InEncounter);set=>_status82.Set(value,InEncounter); }
    public int Status84 { get=>_status84.Current(InEncounter);set=>_status84.Set(value,InEncounter); }
    public int Status86 { get=>_status86.Current(InEncounter);set=>_status86.Set(value,InEncounter); }
    internal void EndEncounter()
    {
        InEncounter=false;_status7c.Retire();_status7e.Retire();_status80.Retire();_status82.Retire();_status84.Retire();_status86.Retire();
    }
}

