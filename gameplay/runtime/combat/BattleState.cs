// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using Wol.Engine.Party;
using Wol.Engine.Combat;

namespace Xeno.Combat;

/// <summary>Placement belongs to an encounter. A party slot resolves the authoritative active roster.</summary>
public sealed class BattleParticipant
{
    private readonly Roster<int, CharacterState>? _roster;
    private readonly int _slot;
    private CharacterState? _character;
    public int Slot => _slot;
    public CharacterState Character => _character ?? throw new InvalidOperationException("An empty encounter slot has no character.");
    public bool Filled => _character != null;
    /// <summary>Retail placement byte 800c3eb7 + slot*0x1c. Any non-zero value removes the participant from
    /// targeting (8007a628, 8007a744), survivor counts (8007d610), the living-side mask (800725cc, 80072714) and
    /// drawing (800a93f8). Only bit 0x80 marks the reserve body that enemy command 56 (8007d3d0) may reveal and
    /// condition 9B (8007ef60) reports; enemy command 63 stores other values.</summary>
    public byte HiddenState;
    public bool Hidden { get=>HiddenState!=0; set=>HiddenState=value?(byte)0x80:(byte)0; }
    public bool Reserve=>(HiddenState&0x80)!=0;
    public bool SourceMirror;
    private bool _mounted;
    /// <summary>The body this fighter stands in for the encounter (retail entity byte 800c3eb8 + slot*0x1c). The loader
    /// copies it once: battle slot n takes the mount byte of party slot n (801e40e0), which is another member's byte
    /// when a masked or unavailable member stands in an earlier slot. Enemies take their formation's Gear bit.</summary>
    public bool Mounted => Filled && _mounted;
    /// <summary>Change the encounter body alone. Boarding during a battle goes through <see cref="BattleState.SetMounted"/>.</summary>
    public void SetBody(bool mounted) { if (!Filled) throw new InvalidOperationException("An empty encounter slot has no body."); _mounted=mounted; }
    public long Hp => Mounted ? Character.Gear.Hp : Character.Hp;
    public long MaxHp => Mounted ? Character.Gear.MaxHp : Character.CombatMaxHp;
    public int Status7c => Mounted ? Character.Gear.Status7c : Character.Status7c;
    public int Row, Member,FootRow,CurrentTarget = -1;
    /// <summary>[800c3eac] + slot*40h + 1ch..3ah: the slot's command table, sixteen halfwords, entry i the constant 800c3234[i]
    /// = 8000h &gt;&gt; i masked by the entity's +7ah, here as one mask (entry i nonzero = bit 8000h &gt;&gt; i set: the command is
    /// refused). Every command phase builds it (<see cref="XenogearsCombatRules.CommandTable"/>, 800802f8..800804e8); the
    /// command ring, the attack inputs and the command handlers read it (80081200.., 80086514.., 8008d828).</summary>
    public int CommandTable;
    /// <summary>Entry 7 (+2ah) of <see cref="CommandTable"/>, the Gear command's halfword. The loader (801e51e8) copies it
    /// from +7ah and sets it to 100h when the slot has no Gear (entity +a0h = ffh) or the formation has flag 40h
    /// (801e5220..801e528c); every command phase copies it again (80080160 -> 800802f8); the automatic turn (80080c94) reads
    /// it as it stands (8009bb80). Nonzero: the Gear cannot be called.
    /// Every writer stores 0 or the constant 100h; the readers test it against 0, so any nonzero value sets the entry.</summary>
    public int GearCommandHalfword { get => CommandTable & 0x100; set => CommandTable = value != 0 ? CommandTable | 0x100 : CommandTable & ~0x100; }
    /// <summary>Retail side byte 800c3eba + slot*0x1c: 1 when the current target's home x (+0e) is below the participant's own
    /// (80085310); the turn routine sets it with the target (800721ac) and the sprites face by it (800baeb8: heading 800h).</summary>
    public bool Side;
    public int SourceScale=8192;
    public string ActorId { get; }
    /// <summary>The enemy type (0..7 of the set). The loader derives from it the four program words 800d3400 + e*64
    /// (801e4970..801e49d4), the name byte 800c3e3d + slot (type + 1, 801e4398) and the drawing; CopyEnemy (80078e24)
    /// takes the source's words and name byte, so the copy takes the source's type.</summary>
    public int EnemyType = -1;
    /// <summary>Retail program flags 800c3d18 / 800c3d19 + (slot - 3)*4: the type has a reaction / end-of-turn program
    /// (offset not ffffh, 801e4994 / 801e49c0). The reaction (80079b38) and the end-of-turn pass (80079c9c) test them;
    /// CopyEnemy copies them.</summary>
    public bool ReactionProgram, EndTurnProgram;
    /// <summary>Descriptor words (record +0) of the slot's on-foot records (800c34b0 + 1058h + slot*690h + record*28h), loaded
    /// from its abilities' records: the technique selection reads them (80083f70), and 8009ab38 / 8009ac48 rewrite them
    /// (<see cref="XenogearsCombatRules.SpreadDescriptors"/>). Encounter-local.</summary>
    public readonly int[] RecordDescriptors=new int[38];
    /// <summary>The same words of the slot's Gear records (800c34b0 + 2228h + slot*690h + record*28h).</summary>
    public readonly int[] GearRecordDescriptors=new int[42];
    public int Readiness, ReadinessSaved, ReadinessHalf, ReadinessReady;
    /// <summary>Retail entity+148h/149h/54h: a party Gear's attack level, its learned ceiling and Hyper gauge. They exist only for this encounter.</summary>
    public int AttackLevel, MaxAttackLevel, HyperGauge;
    /// <summary>Retail entity+162h: the command turns left at attack level 4 (set to 3 by 8009e3c8 and 8009c0e0, 3 or 6 by
    /// the level-3 roll 8009a6cc; 8009a63c counts it down). It exists only for this encounter.</summary>
    public int Mode4Turns;
    /// <summary>Retail Gear byte +99h in the encounter record: the percentage of armour removed by Gear status group 0bh.</summary>
    public int GearDefenceLoss;
    private Vector3 _position;
    public Func<Vector3>? ReadPosition;
    public Action<Vector3>? WritePosition;
    public Vector3 Position
    {
        get=>ReadPosition is { } read?read():_position;
        set { if (WritePosition is { } write) write(value);else _position=value; }
    }
    public Vector3 Home;
    public bool RewardExcluded, RewardVisualExcluded;
    public uint ExpReward, GoldReward, PhysicalExpWeight, EtherExpWeight;
    public EnemyDrop PrimaryDrop, SecondaryDrop;

    internal BattleParticipant(Roster<int, CharacterState> roster, int slot,CharacterState? character,bool mounted)
    {
        _roster = roster; _slot = slot;ActorId=slot.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _character=character;_mounted=mounted;if(character!=null)character.BeginEncounter(foldCombatBonuses: slot < 3);
    }
    internal BattleParticipant(int slot) { _slot = slot;ActorId=slot.ToString(System.Globalization.CultureInfo.InvariantCulture); }
    public void BindParty(int character)
    {
        if (_roster == null) throw new InvalidOperationException("An enemy slot cannot bind a party member.");
        var record = _roster.Get(character);
        var active = _roster.Active;
        for (int index = 0; index < active.Count; index++)
            if (ReferenceEquals(active[index], record)) { _character = record; _mounted = record.Mounted; record.BeginEncounter(foldCombatBonuses: true); return; }
        throw new InvalidOperationException("An encounter cannot use an inactive party member.");
    }
    /// <summary>A guest Gear of formation flag 10h: an encounter-local record in a party slot that no roster owns
    /// (loader 801e5488..801e5590, 8009b098). It acts as a party fighter and is discarded with the encounter.</summary>
    public bool Guest { get; private set; }
    internal void SetGuest(CharacterState guest)
    {
        ArgumentNullException.ThrowIfNull(guest);
        if (_roster != null || _character != null || _slot >= 3) throw new InvalidOperationException("A guest Gear needs an empty party slot outside the roster.");
        // 801e4120: every entity of a guest-Gear formation is mounted.
        _character = guest; _mounted = true; Guest = true; guest.BeginEncounter(foldCombatBonuses: true);
    }
    public void SetEnemy(CharacterState enemy)
    {
        ArgumentNullException.ThrowIfNull(enemy);
        if (_roster != null || _character != null) throw new InvalidOperationException("This slot already has an owner.");
        _character = enemy; _mounted = enemy.Mounted; enemy.BeginEncounter();
    }
    public int ScaleFrameBound(int sourceHeader)
    {
        if((uint)sourceHeader>255)throw new ArgumentOutOfRangeException(nameof(sourceHeader),"An original drawing bound is one unsigned byte.");
        return unchecked((ushort)(unchecked(sourceHeader*SourceScale)/4096));
    }
}

public struct DamagePacket
{
    public int Type;
    public long Amount;
    /// <summary>The record's running total (+24h + 2 * slot) and its kind (+3ch + slot) as 80085454 left them at the action's
    /// commit; the "total damage" display shows the last displayed slot's (800bd1fc -> 800c3d38 / 800d3630).</summary>
    public int Total, TotalKind;
}

public struct FormationRow
{
    public int Count, MemberMask;
}

public sealed class StatusExpiration
{
    public BattleParticipant? Target;
    public int ExpiredMask;
    public long Requested, Completed;
}

/// <summary>The turn routine's end poses (80072238 -> 800bfe48, after the turn's status 80071a38): the battle loop waits while
/// the sprites take the poses their status names. Requested only when a presenter (the action playback) draws them.</summary>
/// <summary>
/// The condition message after a turn (80071964 then 80071ae0, from the enemy turn's end 80071e04 and the party member's
/// 80072100), while the message byte 800d2caf is set and none of the turn's hit slots (800d2c94) was defeated (800c48e8):
/// the text [800d39f0] entry (the interface container's part 37) rendered into label 7 (odd plane of the pair 6 / 7), three
/// frames; label 7 and window 4 shown (80079e18(7)) for 3bh frames or until a pad input (800d3014 other than 8); hidden
/// (80079e4c(7)) and one frame more.
/// </summary>
public sealed class BattleMessage
{
    public enum Step : byte { None, Rendering, Shown, Closing, Done }
    public Step Stage;
    public int Frames, Text;
    /// <summary>Counts each message rendered (for the presentation).</summary>
    public long Rendered;
    /// <summary>A button was newly pressed this battle frame (the pad decoder's input code 800d3014 other than 8).</summary>
    public bool Pressed;

    /// <summary>One battle frame of the message after a turn; true once it is over (or there is none).</summary>
    public bool Advance(int message, bool defeatedHit)
    {
        switch (Stage)
        {
            case Step.None:
                if (message == 0 || defeatedHit) { Stage = Step.Done; return true; }
                Text = message; Rendered++; Stage = Step.Rendering; Frames = 3; return false;
            case Step.Rendering:
                if (--Frames > 0) return false;
                Stage = Step.Shown; Frames = 0x3b; return false;
            case Step.Shown:
            {
                bool pressed = Pressed; Pressed = false;
                if (!pressed && --Frames > 0) return false;
                Stage = Step.Closing; return false;
            }
            case Step.Closing:
                Stage = Step.Done; return true;
            default: return true;
        }
    }
}

public sealed class TurnEndPoses
{
    public bool Presented;
    public long Requested, Completed;
    /// <summary>The slot whose turn-end results (80085b58) the popup 800be538 shows before the end poses, or -1.</summary>
    public int ResultSlot = -1;
    /// <summary>The results 800be538 is handed (a1..a3): HP, EP and fuel amounts; zero ones have no number.</summary>
    public int ResultHp, ResultEp, ResultFuel;
}

public sealed class BattleTiming
{
    public BattleParticipant? ReloadTarget;
    public bool Enabled;
    public long Requested, Completed, SelectRequested, SelectCompleted, InitializeRequested, InitializeCompleted;
    public int[] Order { get; } = new int[BattleState.SlotCount];
    public int Cursor, ActiveSlot = -1, ReloadValue, ReloadCompletedSlot = -1;
    /// <summary>Retail 800d2dc0: slot + 1 of the combatant an enemy decision (8007e8e0) named to act next; zero when none.</summary>
    public int ForcedActor;
}

public sealed class BattleState
{
    public const int SlotCount = 11;
    public int DrawingRecipient=-1;
    /// <summary>Retail 800c4928: a Combo is being played. Set only by the Combo command handler 8008c4a8 (8008c570) and
    /// cleared at the end of the command phase (80080ac0); the battle effect programs branch on it (f8 kind 8).</summary>
    public bool Combo;
    public BattleComboSelection ComboSelection { get; }=new();
    /// <summary>Retail 800d39e4: the ability effect resource a queued context 13 loaded (800b9eac..800b9f00 stores entry
    /// +172h &amp; 1ffh) and Gear OP73 (800ade38) plays. Battle-wide, kept until the next preparation; -1 before any.</summary>
    public int PreparedAbility=-1;
    /// <summary>Retail battle message byte 800d2caf (calculation block 800c34b0 + 5fc7h): the condition notice that the
    /// status handlers (80097964, 8009b684) leave for the message window (drawn by 80071964). Zero when none.</summary>
    public int ConditionMessage;
    /// <summary>Retail 800d2dc4: the cast roll 80096824 failed for the current evaluation (cleared by 80094318 on foot and
    /// 8009c258 for a Gear); the physical handlers then divide an ether record's amount by three (800955f4, 8009d2b4).</summary>
    public bool EtherCastFailed;
    /// <summary>Damage caps from the battle overlay (8009564c foot, 8009d310 Gear; retail 9999, int.MaxValue when uncapped).</summary>
    public int FootDamageCap = 9999, GearDamageCap = 9999;
    /// <summary>The battle program's rewritten sites the installed disc holds (retail unless a patch rewrote them).</summary>
    public Xeno.Disc.BattleProgramVariants Program = Xeno.Disc.BattleProgramVariants.Retail;
    /// <summary>800c2048 (Perfect Works builds): the byte enemy AI command 01 last stored (<see cref="Xeno.Disc.BattleProgramVariants.AiCameraSkipOperand"/>);
    /// Gear opcode 3f clears it and opcode 68 skips the camera tracks while it is set.</summary>
    public int CameraSkip;
    /// <summary>800d2500 + 10h * row + 0ch: the byte past the 48 consumables in battle bank part 2 (row = ammunition - 32h),
    /// which the patched on-foot driver reads as an ammunition's element. Empty where the source carries none.</summary>
    public int[] AmmunitionElements = [];
    public int CurrentDrawingRecipient=>DrawingRecipient<0?Queue.Playback.Current.Target:DrawingRecipient;
    public int NextDrawingRecipient
    {
        get
        {
            int current=CurrentDrawingRecipient,mask=Queue.Playback.Current.TargetMask;
            for(int slot=current+1;slot<SlotCount;slot++)if((mask&(1<<slot))!=0)return slot;
            return -1;
        }
    }
    private readonly BattleParticipant[] _participants = new BattleParticipant[SlotCount];
    public DamagePacket[] Damage { get; } = new DamagePacket[SlotCount];
    public bool[] HpChanged { get; } = new bool[SlotCount];
    public FormationRow[] Formations { get; } = new FormationRow[32];
    public StatusExpiration StatusExpiration { get; } = new();
    public BattleTiming Timing { get; } = new();
    public TurnEndPoses TurnEnd { get; } = new();
    public BattleMessage Message { get; } = new();
    public BattleControls Controls { get; } = new();
    public BattleItems Items { get; } = new();
    public BattleSelection Selection { get; } = new();
    public AbilityTargets AbilityTargets { get; }
    public BattleDamageDisplays Displays { get; } = new();
    public EnemyDecisions Decisions { get; } = new();
    /// <summary>The action records 800c3fe8 (battle BSS) as the record builders leave them.</summary>
    public BattleActionRecords Records { get; } = new();
    /// <summary>The placement tail before the action records. With the native playback index zero,
    /// 800c4000 + (index - 1) * 48h + target aliases these bytes, rather than an action result.</summary>
    public int PlacementTailByte(uint address, string reader)
    {
        long relative = (long)address - 0x800c3eb0;
        if (relative < 0 || relative >= SlotCount * 0x1c)
            throw new InvalidOperationException($"{reader} reads {address:x8}, outside the combatant placements.");
        int slot = (int)(relative / 0x1c), offset = (int)(relative % 0x1c);
        // The module clear and 801e4160 leave these reserved bytes zero (until a store below). Placement changes own the
        // home halfwords; read the current participant instead of keeping a second copy of that table.
        if (offset is 0xc or 0xd or >= 0x14 and <= 0x19) return _placementReserved[slot * 0x1c + offset];
        var home = _participants[slot].Home;
        float coordinate = offset switch
        {
            0xe or 0xf => home.X,
            0x10 or 0x11 => home.Z,
            0x12 or 0x13 => -home.Y,
            _ => throw new InvalidOperationException($"{reader} reads unmodelled combatant placement {slot} +{offset:x2}.")
        };
        int word = unchecked((ushort)(int)Math.Round(coordinate * 64));
        return (word >> ((offset & 1) * 8)) & 0xff;
    }
    /// <summary>The reserved placement bytes (+0c/+0d, +14..+19 of each 1ch record), zero from the module clear.</summary>
    private readonly byte[] _placementReserved = new byte[SlotCount * 0x1c];
    /// <summary>A halfword store into the combatant placements 800c3eb0 + slot*1ch (800bd2c0 with 800c360c = 0: the hit cue's
    /// amount clear lands 48h before record 0). A home halfword is the participant's home (+0e x, +10 z, +12 -y, the
    /// coordinate * 64); a reserved halfword is kept; any other placement field is not modelled and throws.</summary>
    public void StorePlacementTailHalfword(uint address, int value, string writer)
    {
        long relative = (long)address - 0x800c3eb0;
        if (relative < 0 || relative + 2 > SlotCount * 0x1c || (relative & 1) != 0)
            throw new InvalidOperationException($"{writer} stores {address:x8}, outside the combatant placements.");
        int slot = (int)(relative / 0x1c), offset = (int)(relative % 0x1c);
        float coordinate = (short)value / 64f;
        switch (offset)
        {
            case 0xc or >= 0x14 and <= 0x18:
                _placementReserved[slot * 0x1c + offset] = (byte)value; _placementReserved[slot * 0x1c + offset + 1] = (byte)(value >> 8); return;
            case 0xe: _participants[slot].Home.X = coordinate; return;
            case 0x10: _participants[slot].Home.Z = coordinate; return;
            case 0x12: _participants[slot].Home.Y = -coordinate; return;
            default: throw new InvalidOperationException($"{writer} stores {address:x8}: unmodelled combatant placement {slot} +{offset:x2}.");
        }
    }
    public BattleCinematicState? Script;
    public bool[,] PlayerForms { get; }=new bool[3,2];
    public TargetNavigation Navigation { get; } = new();
    public TargetPriority Priority { get; } = new();
    /// <summary>[origin][target] for the eight rows the arena configuration holds: config +140h + (origin*8 + target)*8 is zero.</summary>
    public bool[,] AccessibleRows { get; } = new bool[8, 8];
    public int SentinelRow;
    public BattlePhase Phase;
    public TurnCycle Cycle { get; set; } = new();
    public BattleActionQueue Queue { get; } = new();
    public System.Collections.Generic.List<BattleAction> PlayerPlan = new(32);
    public Vector3[][] RowPositions { get; set; } = [];
    public Vector3[,] GearPositions { get; } = new Vector3[8,2];
    public BattleWaypoint[][][] Routes { get; set; } = [];
    public int RemainingAp, Chain, PlayerHitMask, SelectedTarget = -1;
    /// <summary>Retail [800c3eac]+2cch/+2d6h: this turn's on-foot input codes (0 = X, 2 = 1-AP, 3 = 2-AP input), cleared at turn start (80085e78).</summary>
    public readonly byte[] InputCodes = new byte[FootDeathblowPatterns.Width];
    public int InputCount;
    /// <summary>Retail [800c3eac]+2e4h: on-foot Deathblows triggered this turn (80081e14 raises it when an X input completes a
    /// learned pattern with three AP left; 800801f4 clears it as the turn begins). The input display (800861d0) reads it.</summary>
    public int DeathblowsTriggered;
    /// <summary>Retail Gear attack input: completed inputs this turn ([800c3eac]+2e7h), the opened Deathblow tier (+2cch, -1 when closed) and the level latched at turn start (800d2c34).</summary>
    public int GearStep, GearTier = -1, GearTurnLevel;
    /// <summary>The code (strength - 1) of each Gear input this turn, by +2e7h at the input (80083ed0: the code 80086f98 takes).</summary>
    public readonly byte[] GearInputs = new byte[8];
    public bool FormationCommitted;
    public int EscapeRoll;
    public bool EscapeSucceeded;
    /// <summary>The slot whose Gear cockpit a battle event opened (event op 42 -> 8007ff14(0): the turn setup's latch
    /// 8009a2d4, the panel 80089af8 and fuel line 800898f0, work2 +adh / +c7h = 1), -1 when none; op 43 -> 800800e8 clears
    /// +adh / +c7h / +a8h again.</summary>
    public int EventCockpit = -1;
    public BattleRewards Rewards { get; set; } = new();
    public bool HealBaseStats;
    public int DamageResultMask,RecoveryMask;
    /// <summary>
    /// Retail 800d2ca4..a8: bytes 20h..23h of the last evaluated attack record (byte 22h takes the attacker's
    /// element when its low six bits are clear) and the record index (800d2caa). Written once per attack
    /// evaluation by 80099fb0 (on foot) or 8009c9c4 (Gear); item evaluation leaves it stale.
    /// </summary>
    public AttackInput LastAttack;
    /// <summary>
    /// Byte 27h (signed) of the 240 attack records the loader copies for the party (801e54e0..801e5600): from
    /// [800c34b0] + 1058h the three slots' on-foot banks (5f0h bytes, 38 records each, the character's bank), then from
    /// + 2228h their Gear banks (690h bytes, 42 records each, the entity's Gear byte, ff reading Gear 0's bank). An empty
    /// slot (character 7fh) is skipped and keeps the battle BSS's zero. From + 35d8h follow the 200 records of the common
    /// attack bank (801e561c..801e5640: battle bank part 3, 1f40h bytes), the bank an enemy's records index (800942a8). The
    /// reload 80098af8 subtracts the byte of record <see cref="AttackInput.Record"/> (800d2caa) of the slot's bank from the
    /// agility; a record past the slot's bank reads on in this contiguous copy (an enemy's record index left in 800d2caa
    /// reaches the common bank). <see cref="UnknownDelay"/>: the copy's byte lies past the unpacked bank (a 690h-byte copy
    /// of a shorter Gear bank).
    /// </summary>
    public short[] RecordDelays { get; } = new short[RecordDelayCount];
    public const short UnknownDelay = short.MinValue;
    public const int FootRecords = Xeno.Disc.BattleRecordDelayLayout.FootRecords, GearRecords = Xeno.Disc.BattleRecordDelayLayout.GearRecords,
        CommonRecords = Xeno.Disc.BattleRecordDelayLayout.CommonRecords, PartyRecordDelays = Xeno.Disc.BattleRecordDelayLayout.PartyRecordDelays,
        RecordDelayCount = Xeno.Disc.BattleRecordDelayLayout.RecordDelayCount;
    /// <summary>Retail 800c48e8: cleared when an evaluation starts (80085ccc, 80085c48), set by the commit 80085618.</summary>
    public int DefeatedMask;
    public BattleParticipant this[int slot] => _participants[slot];

    /// <summary>Change a party participant's body without replacing its roster record or resources. Boarding is the battle
    /// command 800826cc: <see cref="PlaceGear"/> (80088490), the drawing (800baf48), <see cref="Boarded"/>, and the field
    /// mount byte of the party slot holding the character (80082788..80082808).</summary>
    public CommandResult SetMounted(int slot,bool mounted)
    {
        if((uint)slot>=3 || !_participants[slot].Filled)return new(false,"No active party participant owns the form change.");
        var actor=_participants[slot];if(actor.Mounted==mounted)return CommandResult.Success;
        if(!PlayerForms[slot,mounted?1:0] || mounted && actor.Character.Gear.Id<0)return new(false,"The participant has no installed attack profile for that body.");
        if(Queue.Requested!=Queue.Completed || Queue.Playback.AwaitingPlayback || PlayerPlan.Count!=0)return new(false,"A body change must wait for the current action to retire.");
        if(mounted)
        {
            var placed=PlaceGear(slot);if(!placed.Succeeded)return placed;
            Boarded(slot);actor.Character.Mounted=true;actor.Position=actor.Home;return CommandResult.Success;
        }
        int row=actor.FootRow,member=0;
        if((uint)row>=4)return new(false,"The participant has no on-foot row.");
        while(member<3 && (Formations[row].MemberMask&(1<<member))!=0)member++;
        if(member==3)return new(false,"No on-foot formation position is available.");
        ref var previous=ref Formations[actor.Row+16];
        if(previous.Count<=0 || (previous.MemberMask&(1<<actor.Member))==0)return new(false,"The participant has no current formation membership.");
        var home=RowPositions[row][member];
        previous.Count--;previous.MemberMask&=~(1<<actor.Member);
        ref var destination=ref Formations[row];destination.Count++;destination.MemberMask|=1<<member;
        actor.SetBody(false);actor.Character.Mounted=false;actor.Row=row;actor.Member=member;actor.Home=home;actor.Position=home;return CommandResult.Success;
    }

    /// <summary>80088490(slot): a boarding party slot takes the Gear row of its row byte (800c3eb4) when that row's count
    /// (800d301c + (row + 10h)*4) is zero, else the first free one of the eight; the row's count and member bytes become 1,
    /// the member byte 800c3eb5 0 and the home (800c3ebe/c0) the row's party Gear spot (arena configuration +100h + row*8).</summary>
    public CommandResult PlaceGear(int slot)
    {
        if((uint)slot>=3 || !_participants[slot].Filled)return new(false,$"80088490: battle slot {slot} holds no party member to board.");
        var actor=_participants[slot];int row=actor.Row;
        if((uint)row>=8 || Formations[row+16].Count!=0)
        {for(row=0;row<8 && Formations[row+16].Count!=0;row++){}if(row==8)return new(false,"80088490: all eight party Gear rows (800d301c + 40h..5ch) are taken.");}
        actor.Row=row;actor.Member=0;
        Formations[row+16].Count=1;Formations[row+16].MemberMask=1;
        actor.Home=GearPositions[row,0];
        return CommandResult.Success;
    }

    /// <summary>80087edc(slot, target), the row move of an on-foot fighter: nothing when both row bytes (800c3eb4) are the same;
    /// the destination is the target's row byte in the rows 800d301c + (row + 8)*4 when an enemy slot moves to a party
    /// target, else in 800d301c + row*4 (an enemy moving to an enemy target included); nothing when that row's count is 4 or
    /// more. Otherwise 800883ac(slot) leaves the current row, the count rises by one, the member byte (800c3eb5) is the first
    /// clear bit of the row's member byte (80089c9c, at most 4), the row byte becomes the target's and the home (800c3ebe/c0)
    /// the row's spot (arena configuration +4 + row*20h + member*4 for the party, +10h for an enemy). The target's row byte
    /// is a Gear row when the target is mounted; the move reads it all the same.</summary>
    public CommandResult MoveRow(int slot,int target)
    {
        if((uint)slot>=SlotCount || (uint)target>=SlotCount)return new(false,$"80087edc: slots {slot} / {target} lie outside the battle.");
        var actor=_participants[slot];int row=_participants[target].Row;
        if(actor.Row==row)return CommandResult.Success;
        int side=slot>=3 && target<3?8:0;
        if((uint)(row+side)>=(uint)Formations.Length)return new(false,$"80087edc: slot {target}'s row byte {row} names no row (800d301c + {row + side:x}h*4).");
        if(Formations[row+side].Count>=4)return CommandResult.Success;
        if((uint)row>=(uint)RowPositions.Length)return new(false,$"80087edc: row {row} has no spots in the arena configuration (+4 + row*20h).");
        if(!LeaveRow(actor,actor.Mounted))return new(false,$"80087edc: slot {slot} has no formation row to leave (800883ac).");
        ref var destination=ref Formations[row+side];
        destination.Count=(destination.Count+1)&0xff;
        int member=0;while(member<4 && (destination.MemberMask&(1<<member))!=0)member++;
        actor.Member=member;actor.Row=row;destination.MemberMask=(destination.MemberMask|(1<<member))&0xff;
        actor.Home=RowPositions[row][member+(slot<3?0:3)];
        return CommandResult.Success;
    }

    /// <summary>800881b8(slot, target), the row move of a mounted fighter: nothing when both row bytes (800c3eb4) are the same;
    /// the destination is the target's row in the party Gear rows (800d301c + (row + 10h)*4), or in the enemy Gear rows
    /// (+ 18h) when an enemy slot moves to a party target; nothing when that row's count is nonzero. Otherwise 800883ac(slot)
    /// leaves the current row, the member byte 800c3eb5 becomes 0 and the row byte the target's, the row's count and member
    /// bytes 1, and the home (800c3ebe/c0) the row's Gear spot of the slot's side (arena configuration +100h + row*8 for the
    /// party, +104h for an enemy).</summary>
    public CommandResult MoveGearRow(int slot,int target)
    {
        if((uint)slot>=SlotCount || (uint)target>=SlotCount)return new(false,$"800881b8: slots {slot} / {target} lie outside the battle.");
        var actor=_participants[slot];int row=_participants[target].Row;
        if(actor.Row==row)return CommandResult.Success;
        int side=target<3 && slot>=3?0x18:0x10;
        if((uint)(row+side)>=(uint)Formations.Length)return new(false,$"800881b8: slot {target}'s row byte {row} names no Gear row (800d301c + {row + side:x}h*4).");
        if(Formations[row+side].Count!=0)return CommandResult.Success;
        if((uint)row>=8)return new(false,$"800881b8: Gear row {row} has no spot in the arena configuration (+100h + row*8).");
        if(!LeaveRow(actor,actor.Mounted))return new(false,$"800881b8: slot {slot} has no formation row to leave (800883ac).");
        actor.Member=0;actor.Row=row;
        Formations[row+side].Count=1;Formations[row+side].MemberMask=1;
        actor.Home=GearPositions[row,slot<3?0:1];
        return CommandResult.Success;
    }

    /// <summary>The end of a boarding, after its drawing (800826cc and battle event 39 801e80f0 alike): entity +15a |= 80h
    /// (no status takes, 800979a4); 800883ac(slot) while the mounted byte 800d32a1 is still 0 leaves the on-foot row at
    /// the row byte <see cref="PlaceGear"/> wrote (count - 1 as a byte, the member bit 800c3eb5 cleared); then the battle
    /// record's mounted byte 800c3eb8 = 1. (800d32a1 = 2 and the party window's selector are read from the body.)</summary>
    public void Boarded(int slot)
    {
        var actor=_participants[slot];
        actor.Character.EntityFlags|=0x80;
        LeaveRow(actor,false);
        actor.SetBody(true);
    }

    /// <summary>800883ac(slot): the participant leaves its formation row, 800d301c + (row byte + 8 for an enemy + 10h when
    /// the mounted byte 800d32a1 + slot*8 is set)*4: the count byte is decremented without a guard and the member bit
    /// (800c3eb5, 80089c48) cleared. False when the row lies outside the 32 rows.</summary>
    public bool LeaveRow(BattleParticipant participant,bool mounted)
    {
        int row=participant.Row+(participant.Slot>=3?8:0)+(mounted?16:0);
        if((uint)row>=(uint)Formations.Length || (uint)participant.Member>=16)return false;
        ref var formation=ref Formations[row];
        formation.Count=(formation.Count-1)&0xff;
        formation.MemberMask=formation.MemberMask&~(1<<participant.Member)&0xff;
        return true;
    }

    /// <summary>Formation flag 10h (loader 801e5384..801e54ac) replaces the packed party: battle slot 0 is party slot 0
    /// (8006f368, no available/frame test), slots 1 and 2 are the two guest records, and every slot is mounted
    /// (801e4120).</summary>
    internal void FieldEscort(XenoWorld world,CharacterState first,CharacterState second)
    {
        var leader=world.PartyRecord(0) ?? throw new InvalidOperationException("A guest-Gear formation needs a member in party slot 0.");
        for (int slot=0;slot<3;slot++) if (_participants[slot].Filled) throw new InvalidOperationException("An escort formation must select its final party before admitting fighters.");
        _participants[0]=new(world.Roster,0,leader,true);
        _participants[1]=new(1);_participants[1].SetGuest(first);
        _participants[2]=new(2);_participants[2].SetGuest(second);
    }

    internal BattleState(XenoWorld world, bool fieldParty = true)
    {
        AbilityTargets = new(world);
        for (int slot = 0; slot < SlotCount; slot++)
        {
            _participants[slot] = slot < 3 && fieldParty ? new(world.Roster,slot,world.BattlePartyMember(slot),world.PartyRecord(slot) is { Mounted: true }) : new(slot);
            Damage[slot].Type = -1;
        }
    }
}

public enum CombatOperation : byte { Physical, Healing, ResourceDamage, Drain, Status, PostAttack, ApplyDamage, StatusDuration, ExpireStatus, TickReadiness, SelectReady, ReloadReadiness, InitializeReadiness, BeginDecision, AppendAction, ChooseTarget, ChooseHiddenEnemy, ChooseMatchingLoadout, SelectPartyRow, CountRow, NavigateTarget, PrioritizeTargets, BeginSequence, AdvanceSequence, FinishSequence, CalculatePlan, AdvanceTurn, AwardResults, PublishNotices, CommitRewardGold, RollDrops, DeliverResults, FinalizeResults, ApplyLevels, ApplyApLevels, ApplyUnlocks, AttemptEscape, ItemEffect, ConsumeItem, SelectAbilityTargets, BuildItemInventory, ItemTransaction, Recovery, GearRepair, GearStatus, GearFuel, ReloadAllReadiness, SetHidden, ClearStatus, GearFrameRepair, ChooseAutomaticCommand, PayAutomaticEther, PrepareBoarding, GearDefenceRestore, GearStatusClear, GearMode4, GearEtherRepair }

/// <summary>Concrete, load-bound request parameters; participant references never contain stat copies.</summary>
public readonly record struct CombatCommand(
    CombatOperation Operation,
    BattleParticipant? Attacker = null,
    BattleParticipant? Target = null,
    int Power = 0,
    int HitModifier = 0,
    int AttackFlags = 0,
    int PowerComponents = 0,
    int PowerMode = 0,
    int DefenceMode = 0,
    int Element = 0,
    bool Party = false,
    bool Distinct = false,
    int StatSelector = 0,
    int AccuracyMode = 0,
    int Accuracy = 0,
    int Group = 0,
    int Mask = 0,
    int Duration = 0,
    int StatusMask = 0,
    BattleParticipant? ModifierTarget = null,
    StatusExpiration? Completion = null,
    int Cursor = 0,
    BattleActionKind ActionKind = BattleActionKind.End,
    int Variable = 0,
    int WordVariable = 0,
    TargetRow TargetRow = TargetRow.Any,
    bool Mounted = false,
    bool AllowProtected = false,
    BattleParticipant[]? Targets = null,
    AttackProfile[]? Profiles = null,
    int[]? Categories = null,
    BattleItem Item = default,
    Func<XenoWorld,CommandResult>?[]? Reactions = null);
