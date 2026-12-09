// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battling;

/// <summary>Fighter flag word +0xd0 (u32), retail bit values.</summary>
[Flags]
public enum BattlingFighterFlags : uint
{
    None=0,
    /// <summary>The attack or shot in progress keeps aiming at the opponent (80077c1c, 80077d08; read 80078350).</summary>
    Reaim=0x1,
    /// <summary>Guard asked for this tick, by the button (80076adc) or the opponent logic.</summary>
    GuardRequested=0x2,
    /// <summary>Guarding this tick (80077e6c; cleared every tick at 80077dd4).</summary>
    Guarding=0x4,
    /// <summary>Three-bit count of consecutive guard ticks (80077e78).</summary>
    GuardCountMask=0x38,
    /// <summary>Driven by the opponent logic; the input routine leaves the record alone (80076984).</summary>
    Computer=0x40,
    /// <summary>The stick ramps may not rise and fall at two thirds (80076af4, 8007838c).</summary>
    StickHeld=0x100,
    /// <summary>Asks a held animation to move on (800772f4, 800774bc).</summary>
    LeaveAnimation=0x400,
    /// <summary>The animation reached its end (set by the animation clock).</summary>
    AnimationFinished=0x800,
    /// <summary>Asks the animation clock to restart the animation.</summary>
    AnimationRestart=0x1000,
    /// <summary>Boost asked for this tick (80076aa8).</summary>
    BoostRequested=0x8000,
    /// <summary>Boost state of the previous tick (80079654).</summary>
    BoostedBefore=0x10000,
    /// <summary>Camera side the control angle was last taken for (800769e8).</summary>
    ControlSide=0x20000,
    /// <summary>Standing on the terrain (80078dc0).</summary>
    OnGround=0x40000,
    /// <summary>Skidding out of a quick step (80077a88).</summary>
    Skid=0x80000,
    /// <summary>Which flinch animation the last hit used (80077824..800778c0).</summary>
    FlinchMask=0x700000,
    FlinchHigh=0x100000,
    FlinchLow=0x200000,
    /// <summary>What 80077108 leaves in the flinch field when the hit stun has run out.</summary>
    FlinchRest=0x300000,
    /// <summary>Knocked out (80077560).</summary>
    KnockedOut=0x800000,
    /// <summary>The stick was already in the quick-step sector on the previous tick (80076f84).</summary>
    StepLatch=0x1000000,
    /// <summary>The next animation starts with a blend of one frame (80078188).</summary>
    ShortBlend=0x2000000,
    /// <summary>A hit volume event is open.</summary>
    VolumeOpen=0x4000000,
    /// <summary>This record is player 2 (80084ccc).</summary>
    PlayerTwo=0x8000000,
    /// <summary>A looping animation chained to its successor.</summary>
    AnimationChained=0x10000000,
    /// <summary>Surface class of the terrain cell under the fighter, bits 29..30 (80078d58).</summary>
    SurfaceMask=0x60000000,
}

/// <summary>Fighter flag word +0xd4 (u32), retail bit values.</summary>
[Flags]
public enum BattlingFighterMarks : uint
{
    None=0,
    /// <summary>Trail state of this tick (bits 0..1) and of the previous one (bits 2..3).</summary>
    TrailMask=0x3,
    PreviousTrailMask=0xc,
    /// <summary>A knocked-down fighter has touched the ground since it fell (80078e0c; cleared 8007767c).</summary>
    TouchedDown=0x10,
    /// <summary>The last hit was guarded.</summary>
    GuardedHit=0x20,
    /// <summary>A boost was refused for lack of HP; boosting stays off until the request is seen clear (800780d8, 8007802c).</summary>
    BoostRefused=0x40,
}

/// <summary>Locomotion byte +0xc4: bit 0 moving, bit 1 airborne; 4 knocked down, 5 knocked out.</summary>
public static class BattlingLocomotion
{
    public const byte Moving=1, Airborne=2, Down=4, KnockedOut=5;
}

/// <summary>Action byte +0xc5.</summary>
public static class BattlingAction
{
    public const byte Free=0, Attacking=2, QuickStep=4;
}

/// <summary>Command bytes of the queue +0x9a0 (jump table 8006fd20). An empty queue pops 0.</summary>
public static class BattlingCommand
{
    public const byte None=0, AttackA=1, AttackB=2, Shot=3, Jump=4, QuickStep=5;
}

/// <summary>Animation ids the rules set (fighter +0x4c). Attack n of the combo table is 0x12 + n.</summary>
public static class BattlingAnimation
{
    public const byte Stand=0, Move=1, Air=2, ShotGround=3, ShotAir=4, FlinchLow=5, FlinchHigh=6, FlinchRepeat=7, KnockDown=8, Lying=9, GetUp=0xc, KnockOut=0xd,
        QuickStep=0xf, Guard=0x11, FirstAttack=0x12, Restart=0xff;
}

/// <summary>One 4-byte record of a Gear's combo table (Gear file word +0x18, fighter +0x80).</summary>
public struct BattlingComboEntry
{
    /// <summary>+0: attack animation minus 0x12; 0 = the Gear lacks this move.</summary>
    public byte Attack;
    /// <summary>+1: the move lunges (80077c10).</summary>
    public byte Lunge;
    /// <summary>+2 and +3: trail flag and class byte, not read by the locomotion rules.</summary>
    public byte Trail, Class;
}

/// <summary>The per-Gear data the fighter rules read through the record's pointers: the 0x20-byte rule record
/// (fighter +0x1600), the parameter block header (+0x8fc), the combo table (+0x80) and the two bytes the setup
/// derives from the Gear id (+0x909, +0x90a).</summary>
public sealed class BattlingGearRules
{
    public const int ComboStates=15;
    /// <summary>Fighter +0x909: the Gear id. Gear 0x29 never shoots (80077cb4).</summary>
    public byte Id;
    /// <summary>Fighter +0x90a: class bits the setup switch 80084d6c derives from the Gear id. Bit 2: may quick
    /// step and keeps its boost on surface class 1; bit 4: full stick rise on class 3, half on class 1, and
    /// cools by 8 while moving on class 3.</summary>
    public byte ClassBits;
    /// <summary>Rule record s16 +0: percentage applied to every move's damage.</summary>
    public short PowerPercent;
    /// <summary>Rule record u8 +9 + combo state: damage of the move that enters that state.</summary>
    public readonly byte[] MoveDamage=new byte[ComboStates];
    /// <summary>Rule record u8 +0x18: ether shot power; 0 = cannot shoot.</summary>
    public byte ShotPower;
    /// <summary>Rule record u16 +2 (rebalanced program only, 80078f78): the Gear's HP.</summary>
    public ushort Hp;
    /// <summary>Rule record u8 +0x1b..+0x1f (rebalanced program only, 80077c50 and 80077918): boost heat per tick, ramp
    /// rise, ramp fall, shot heat in eighths, and the stagger load at which this Gear's hits knock down.</summary>
    public byte BoostHeat, RampRise, RampFall, ShotHeatEighths, KnockDownLoad;
    /// <summary>Rule record u8 +6..+8: three of the four weights the opponent logic copies into its state block at
    /// 80090c88 (0x80 in every retail record); the fourth is byte +9, MoveDamage[0].</summary>
    public readonly byte[] ComputerWeights=new byte[3];
    /// <summary>Parameter block u8 +3: body radius of the fighter push.</summary>
    public byte BodyRadius;
    /// <summary>The combo table, indexed by combo state.</summary>
    public readonly BattlingComboEntry[] Combos=new BattlingComboEntry[ComboStates];
}

/// <summary>One of the 16 melee volumes at fighter +0x104 (0x54 bytes each), written by 80073cec from the hit
/// records of the animation events and tested by the hit resolution 80075b50 of the opponent. The fourth word of
/// each segment point (+0x0c, +0x1c, +0x2c, +0x3c) is a stack word the point reader never writes; nothing reads it
/// and it is not kept.</summary>
public struct BattlingMeleeVolume
{
    /// <summary>+0x00 the current segment start, +0x10 the previous one, +0x20 the current end, +0x30 the previous one.</summary>
    public BattlingVector Start, PreviousStart, End, PreviousEnd;
    /// <summary>+0x40 (s16): the sound 80075b50 plays for an unguarded hit. No routine writes it; it stays 0.</summary>
    public short Sound;
    /// <summary>+0x43: the record's first bone.</summary>
    public byte Bone;
    /// <summary>+0x44 bit 0: fresh (no previous segment yet, not tested); bit 1: a single point.</summary>
    public byte Shape;
    /// <summary>+0x45: 0 free, 1 live, 2 extended this tick (80073ca4 turns 2 into 1 and anything else into 0).</summary>
    public byte State;
    /// <summary>+0x46: the record's kind byte (the reaction of a hit); +0x47: the damage of the attack.</summary>
    public byte Kind, Damage;
    /// <summary>+0x48: the low byte of the frame counter 800928e8 when it was last written.</summary>
    public byte Parity;
    /// <summary>+0x4c: the owner tag 8007cd14 made of the record's first point.</summary>
    public int Owner;
    /// <summary>+0x50 (pointer into the combo table): the combo entry of the move; -1 the rest entry.</summary>
    public sbyte ComboEntry;
}

/// <summary>One of the 8 projectiles at fighter +0x64c (0x44 bytes each): spawn 80073424, update 80073644. The fourth
/// position words (+0x0c, +0x1c) copy a stack word of the spawn and are never read.</summary>
public struct BattlingProjectile
{
    /// <summary>+0x00 position, +0x10 position at the start of the update.</summary>
    public BattlingVector Position, Previous;
    /// <summary>+0x20 velocity (s16 x 3), +0x28 unit direction (s16 x 3, 4096 = 1) and +0x2e the high half of the
    /// word 8004901c stores with its Z (the sign of Z).</summary>
    public BattlingDirection Velocity, Direction;
    public short DirectionPad;
    /// <summary>+0x30 active, +0x31 speed, +0x32 behaviour, +0x33 mode.</summary>
    public byte Active, Speed, Behaviour, Mode;
    /// <summary>+0x34: distance to the opponent's body centre at the last update.</summary>
    public int Distance;
    /// <summary>+0x38: the tag the trail effects key on; a stack word of the spawn's caller, read only by the
    /// presentation call 8007c880. Not kept.</summary>
    public int Owner;
    /// <summary>+0x3c power, +0x3e homing weight (4096 = 1), +0x40 life.</summary>
    public short Power, Homing, Life;
}

/// <summary>One Battling fighter: the retail record of 0x171c bytes (player 1 at 8009872c, player 2 at 80097010)
/// as typed state. Every field names its retail offset and width. The record is mutated in place by
/// BattlingFighterRules on the game thread; nothing copies it.</summary>
public sealed class BattlingFighter
{
    public const int QueueLength=32, VolumeCount=16, ProjectileCount=8;

    /// <summary>Which record this is: 0 for 8009872c, 1 for 80097010. Presentation events name the fighter by
    /// it; the rules themselves test the PlayerTwo flag as retail does.</summary>
    public readonly byte Index;
    /// <summary>+0xd8 (pointer): the other fighter; the match setup links the two records.</summary>
    public BattlingFighter Opponent=null!;
    /// <summary>+0x80, +0x8fc, +0x1600 (pointers), +0x909, +0x90a: the Gear's rule data.</summary>
    public readonly BattlingGearRules Gear;

    /// <summary>+0x00, +0x04, +0x08 (s32): position; 0x100 per terrain cell, Y down.</summary>
    public BattlingVector Position;
    /// <summary>+0x0c (s32): fourth word of the position, copied with it (800781b8).</summary>
    public int PositionW;
    /// <summary>+0x10, +0x14, +0x18 (s32): velocity per tick.</summary>
    public BattlingVector Velocity;
    /// <summary>+0x20, +0x24, +0x28 (s32): knock-back impulse added to the velocity every tick.</summary>
    public BattlingVector Impulse;
    /// <summary>+0x30, +0x34, +0x38 (s32): attack lunge vector.</summary>
    public BattlingVector Lunge;
    /// <summary>+0x40 (s32): ground speed of this tick.</summary>
    public int GroundSpeed;
    /// <summary>+0x44 (s32): lunge speed; +0x40 per lunging move, times 160/256 per grounded tick.</summary>
    public int LungeSpeed;
    /// <summary>+0x48 (s32): stick magnitude 0..0x100, 0 below 0x30.</summary>
    public int StickMagnitude;
    /// <summary>+0x4c (u8): animation id.</summary>
    public byte Animation;
    /// <summary>+0x4e (u8): animation last started; 0xff forces a restart.</summary>
    public byte StartedAnimation;
    /// <summary>+0x4f (u8): animation rate in 1/16 frame per tick.</summary>
    public byte AnimationRate;
    /// <summary>+0x50 (s16): last animation frame whose events ran, -1 none.</summary>
    public short EventFrame;
    /// <summary>+0x52 (u8): extra animation rate while walking.</summary>
    public byte WalkRate;
    /// <summary>+0x54 (s32): facing angle used for drawing and hits.</summary>
    public int Facing;
    /// <summary>+0x58 (s32): requested move direction, world angle.</summary>
    public int MoveDirection;
    /// <summary>+0x6c, +0x70, +0x74 (s32): position at the start of the tick; +0x78 its fourth word.</summary>
    public BattlingVector PreviousPosition;
    public int PreviousPositionW;
    /// <summary>+0x84 (pointer into the combo table): combo state of the move in progress; -1 is the program's
    /// rest entry 8009264c the setup stores (800790e4).</summary>
    public sbyte ComboEntry=-1;
    /// <summary>+0x88, +0x8c, +0x90, +0x94 (s32): stick ramps left, up, right, down, 0..0x100.</summary>
    public int RampLeft, RampUp, RampRight, RampDown;
    /// <summary>+0x98, +0x9c (s32): ramp rise and fall per tick, both 0x10 (80078f60); the rebalanced program stores rule
    /// bytes +0x1c / +0x1d in their low bytes (80077c60), and nothing else writes the words.</summary>
    public int RampRise, RampFall;
    /// <summary>+0xa0 (s16, rebalanced program only): rule record +0, the factor of the boosted ground speed (80078004).</summary>
    public short SpeedFactor;
    /// <summary>+0xac (rebalanced program only): rule byte +0x1b, the heat a boosted tick pays (80078098). The program
    /// stores the byte and reads the word; nothing writes the upper bytes.</summary>
    public int BoostHeat;
    /// <summary>+0xec (u8, rebalanced program only): set by a melee hit (80076190), read and cleared by the next
    /// reaction (800779c0). The round reset leaves it.</summary>
    public byte MeleeHit;
    /// <summary>+0xb0 (s32): terrain height under the fighter.</summary>
    public int GroundHeight;
    /// <summary>+0xb4 (s16): HP.</summary>
    public short Hp;
    /// <summary>+0xb6 (s16): heat gauge 0..0x1000.</summary>
    public short Heat;
    /// <summary>+0xb8 (s16): HP the bar was last computed for.</summary>
    public short ShownHp;
    /// <summary>+0xba (s16): overheat damage to apply on the next timer step.</summary>
    public short OverheatDamage;
    /// <summary>+0xbc (s16): maximum HP.</summary>
    public short MaxHp;
    /// <summary>+0xbe (s16): heat cost of an ether shot (0x480).</summary>
    public short ShotHeat;
    /// <summary>+0xc0, +0xc1, +0xc2 (u8): HP bar value, its previous value, bar flash.</summary>
    public byte HpBar, PreviousHpBar, HpBarFlash;
    /// <summary>+0xc3 (u8): quick-step ticks left.</summary>
    public byte StepTimer;
    /// <summary>+0xc4 (u8): locomotion state.</summary>
    public byte Locomotion;
    /// <summary>+0xc5 (u8): action state.</summary>
    public byte Action;
    /// <summary>+0xc6 (u8): locomotion state of the previous tick.</summary>
    public byte PreviousLocomotion;
    /// <summary>+0xc8 (s16): hit-stun ticks left.</summary>
    public short HitStun;
    /// <summary>+0xca (s16): knock-down ticks left.</summary>
    public short DownTimer;
    /// <summary>+0xcc, +0xce (s16): control angle base and the control angle in use.</summary>
    public short ControlAngleBase, ControlAngle;
    /// <summary>+0xd0 (u32).</summary>
    public BattlingFighterFlags Flags;
    /// <summary>+0xd4 (u32).</summary>
    public BattlingFighterMarks Marks;
    /// <summary>+0xe8 (s32): stagger counter; non-zero blocks commands.</summary>
    public int Stagger;
    /// <summary>+0xf0 (s16): hits taken in the current hit-stun chain.</summary>
    public short ChainHits;
    /// <summary>+0xfc (s32): turn offset added to the base facing.</summary>
    public int TurnOffset;
    /// <summary>+0x100 (s32): pending hit reaction, reaction kind + 1; 0 none.</summary>
    public int PendingReaction;
    /// <summary>+0x104: melee volumes.</summary>
    public readonly BattlingMeleeVolume[] Volumes=new BattlingMeleeVolume[VolumeCount];
    /// <summary>+0x644 (s32): damage of the attack in progress.</summary>
    public int AttackDamage;
    /// <summary>+0x648 (s32): base facing, turned toward the opponent.</summary>
    public int BaseFacing;
    /// <summary>+0x64c: projectiles.</summary>
    public readonly BattlingProjectile[] Projectiles=new BattlingProjectile[ProjectileCount];
    /// <summary>+0x8f4 (s32), +0x8f8 (pointer): distance and slot of the own projectile closest to the opponent; -1 none.</summary>
    public int NearestShotDistance;
    public sbyte NearestShot=-1;
    /// <summary>+0x90b (u8): surface effect timer, 15 on surface class 3.</summary>
    public byte SurfaceTimer;
    /// <summary>+0x90c (s16): facing latched for an attack.</summary>
    public short AttackFacing;
    /// <summary>+0x90e (u8): the animation id while its type is 2 (held), else 0.</summary>
    public byte HeldAnimation;
    /// <summary>+0x910 (u8): overheat alarm ticks.</summary>
    public byte OverheatAlarm;
    /// <summary>+0x914 (s16): attack lock-out ticks after an unavailable move.</summary>
    public short ComboLock;
    /// <summary>+0x916 (s16): stagger accumulator.</summary>
    public short StaggerLoad;
    /// <summary>+0x918 (u8): hit flash.</summary>
    public byte HitFlash;
    /// <summary>+0x91c (s32 x 3): where the last hit landed (80075e8c, 800762ac); its fourth word is a stack word.</summary>
    public BattlingVector LastHit;
    /// <summary>+0x92c (s32 x 3, fourth word +0x938): body axis bottom point.</summary>
    public BattlingVector BodyBottom;
    public int BodyBottomW;
    /// <summary>+0x93c (s32 x 3, fourth word +0x948): body axis top point.</summary>
    public BattlingVector BodyTop;
    public int BodyTopW;
    /// <summary>+0x94c (s32 x 3): body centre.</summary>
    public BattlingVector BodyCentre;
    /// <summary>+0x95c (s32 x 3, fourth word +0x968): top point at the start of the tick.</summary>
    public BattlingVector PreviousBodyTop;
    public int PreviousBodyTopW;
    /// <summary>+0x96c, +0x96e (s16): Y of the second and of the first top joint at the last body update (8007941c).</summary>
    public short SecondJointY, FirstJointY;
    /// <summary>+0x970 (s32): damage received this tick.</summary>
    public int DamageTaken;
    /// <summary>+0x974 (s32 x 3): position of the volume or projectile that hit.</summary>
    public BattlingVector HitPosition;
    /// <summary>+0x998, +0x99a, +0x99c, +0x99e (s16): animation frame, frames advanced this tick, blend counter, clock in 1/16 frames.</summary>
    public short AnimationFrame, FramesAdvanced, Blend, AnimationClock;
    /// <summary>+0x9a0 (u8 x 32): command ring.</summary>
    public readonly byte[] Queue=new byte[QueueLength];
    /// <summary>+0x9c0, +0x9c1, +0x9c2 (u8): write index, read index (both free running, used modulo 32), pending count.</summary>
    public byte QueueWrite, QueueRead, QueueCount;
    /// <summary>+0x9cc (256 x 12 bytes): the replay ring, one record a live tick; +0x15cc / +0x15d0 the record the tick
    /// writes and reads (cur) and the one after it (next; the same record outside the replay).</summary>
    public readonly BattlingReplayRecord[] Ring=new BattlingReplayRecord[256];
    public int Current, Next;
    public ref BattlingReplayRecord CurrentRecord=>ref Ring[Current];
    public ref BattlingReplayRecord NextRecord=>ref Ring[Next];
    /// <summary>+0x9c3 (u8): combo state 0..14.</summary>
    public byte ComboState;
    /// <summary>+0x15f0 (s16): move speed.</summary>
    public short MoveSpeed;
    /// <summary>+0x15f2 (s16): animation speed of this tick, base times motion speed over 256.</summary>
    public short AnimationSpeed;
    /// <summary>+0x15f4 (s16): animation speed base.</summary>
    public short BaseAnimationSpeed;
    /// <summary>+0x1654, +0x1658 (s32): HP lost to overheating by ether shots (kind 1) and by boosting (kind 2).</summary>
    public int ShotOverheatDamage, BoostOverheatDamage;
    /// <summary>+0x165c, +0x1660 (s32): ether shots fired and attack presses.</summary>
    public int ShotsFired, AttackPresses;
    /// <summary>+0x1668 (s16): hits taken.</summary>
    public short HitsTaken;

    /// <summary>+0x5c (pointer): the model hierarchy: node words, matrices and the motion in progress.</summary>
    public BattlingBody Body=null!;

    public BattlingFighter(byte index, BattlingGearRules gear)
    {
        if (index>1) throw new ArgumentOutOfRangeException(nameof(index));
        Index=index; Gear=gear ?? throw new ArgumentNullException(nameof(gear));
    }

    /// <summary>8007639c: appends a command; dropped when 32 are pending.</summary>
    public void Push(byte command)
    {
        if (QueueCount>=QueueLength) return;
        Queue[QueueWrite&0x1f]=command;
        QueueWrite++; QueueCount++;
    }

    /// <summary>800763e4: takes the oldest command, or 0 when none is pending.</summary>
    public byte Pop()
    {
        if (QueueCount==0) return BattlingCommand.None;
        byte command=Queue[QueueRead&0x1f];
        QueueRead++; QueueCount--;
        return command;
    }

    /// <summary>80076424: empties the queue and resets the combo state. The ring bytes stay.</summary>
    public void ClearQueue()
    {
        QueueCount=0; QueueWrite=0; QueueRead=0; ComboState=0;
    }
}

/// <summary>What the pad gives the input routine 80076884 for one fighter: the held word (80059570 / 80059574),
/// the pressed-edge word (8005948c / 80059490), whether kernel 80035734 reports an analog pad (3 or 4), and the
/// two analog axis bytes (80059430 / 80059438 for port 0, 80059434 / 8005943c for port 1).</summary>
public struct BattlingPad
{
    public const ushort Guard=0x04, Shot=0x08, AttackA=0x10, AttackB=0x20, Boost=0x40, Jump=0x80, Up=0x1000, Right=0x2000, Down=0x4000, Left=0x8000, Directions=0xf000;
    public ushort Held, Pressed;
    public bool Analog;
    public byte AxisX, AxisY;
}

/// <summary>What the last combo read-out shows for one player (80096fb8 + 20 * player): the combo state whose
/// name pointer [80091198 + state * 4] retail stores at +0, and the damage byte at +4 (8007655c..80076604).</summary>
public struct BattlingComboReadout
{
    /// <summary>Name shown (+0): a combo state 0..14, or Shot (8009112c, the ether shot) or Rest (8006fc74, stored
    /// by the round reset).</summary>
    public byte ComboState, Damage;
    /// <summary>+8: the name the timer started for (same encoding, 0 after the reset); +0xc: the animation clock when
    /// it started; +0x10: the animation clock of the last hit record.</summary>
    public byte StartedName;
    public int StartClock, LastClock;
    public const byte Shot=15, Rest=16, Cleared=17;
}

public enum BattlingPresentationKind : byte
{
    /// <summary>8008eb4c(number): a fixed effect number without a position. No fighter.</summary>
    Sound,
    /// <summary>8008ebd0(fighter, event, position, flag): the Gear's event sound at an anchor.</summary>
    GearSound,
    /// <summary>8008ed6c(fighter, event): stops the looping sounds of a Gear event.</summary>
    StopGearSound,
    /// <summary>8007d190(position, effect): a visual effect at an anchor of a fighter.</summary>
    Effect,
    /// <summary>800776a8(fighter, strength): pad rumble request; the options and the pad decide whether it plays.</summary>
    Rumble,
    /// <summary>8008eb88(fighter, event, anchor, flag): a Gear event sound.</summary>
    GearCue,
    /// <summary>A hidden part of a fighter's model was hidden (Parameter = bone, Flag 1) or shown (Flag 0).</summary>
    Part,
    /// <summary>Announcer text of the round state 800751c8 (Parameter: BattlingAnnouncement).</summary>
    Announce,
    /// <summary>80071f8c(0): the program's music stops (80039c4c) and every effect (80039ff8).</summary>
    StopSounds,
    /// <summary>8008e2b8(handle, volume, mode): the music volume of the self-destruct's fade (Parameter: volume).</summary>
    MusicVolume,
}

/// <summary>Strings the round state 800751c8 prints through 8007ec54.</summary>
public enum BattlingAnnouncement { Round=0, Ready=1, Fight=2, KnockOut=3, Draw=4, Practice=5, Start=6 }

public static class BattlingAnnouncements
{
    /// <summary>The program's strings: ROUND %d (8006fcb4), READY (8006fc8c), FIGHT!! (8006fc64), KNOCK OUT!! (8006fc48),
    /// DRAW GAME (8006fc3c), PRACTICE (8006fca8), START (8006fc6c).</summary>
    public static string Text(BattlingAnnouncement line, int round)=>line switch
    {
        BattlingAnnouncement.Round=>"ROUND "+round.ToString(System.Globalization.CultureInfo.InvariantCulture), BattlingAnnouncement.Ready=>"READY", BattlingAnnouncement.Fight=>"FIGHT!!",
        BattlingAnnouncement.KnockOut=>"KNOCK OUT!!", BattlingAnnouncement.Draw=>"DRAW GAME", BattlingAnnouncement.Practice=>"PRACTICE", _=>"START",
    };
}

/// <summary>The point of a fighter record a presentation call was given.</summary>
public enum BattlingAnchor : byte
{
    None,
    /// <summary>Record +0x00.</summary>
    Position,
    /// <summary>Record +0x93c.</summary>
    BodyTop,
    /// <summary>The point carried in the event (a projectile, a joint or a hit position).</summary>
    Point,
}

/// <summary>One presentation call the rules made, in call order.</summary>
public struct BattlingPresentationEvent
{
    public const byte NoFighter=0xff;
    public BattlingPresentationKind Kind;
    /// <summary>Record index 0 or 1, or NoFighter.</summary>
    public byte Fighter;
    public BattlingAnchor Anchor;
    /// <summary>Sound number, Gear event, effect number or rumble strength.</summary>
    public int Parameter;
    /// <summary>Fourth argument of 8008ebd0; 0 otherwise.</summary>
    public int Flag;
    /// <summary>The position of a Point anchor.</summary>
    public BattlingVector Point;
}

/// <summary>Original tables the fighter rules read, supplied by the installed content.</summary>
public sealed class BattlingFighterTables
{
    public const int DigitalEntries=16, ComboTreeEntries=32;
    /// <summary>Kernel ratan2.</summary>
    public readonly BattlingArctangent Arctangent;
    readonly byte[] _digitalX, _digitalY, _comboTree;

    /// <summary>digitalX and digitalY are kernel tables 8005020c and 8005021c (axis byte for a d-pad nibble, held
    /// word >> 12); comboTree is program table 80091178 (next combo state for attack A at state * 2 and for
    /// attack B at state * 2 + 1).</summary>
    /// <summary>The program's Perfect Works Build rebalance (<see cref="BattlingProgram.Rebalanced"/>).</summary>
    public bool Rebalanced { get; init; }
    public BattlingFighterTables(BattlingArctangent arctangent, ReadOnlySpan<byte> digitalX, ReadOnlySpan<byte> digitalY, ReadOnlySpan<byte> comboTree)
    {
        if (digitalX.Length!=DigitalEntries || digitalY.Length!=DigitalEntries) throw new ArgumentException("The d-pad axis tables have 16 entries each.");
        if (comboTree.Length!=ComboTreeEntries) throw new ArgumentException("The combo tree has 32 entries.",nameof(comboTree));
        foreach (byte state in comboTree) if (state>=BattlingGearRules.ComboStates) throw new ArgumentException("A combo tree entry names a state outside the combo table.",nameof(comboTree));
        Arctangent=arctangent ?? throw new ArgumentNullException(nameof(arctangent));
        _digitalX=digitalX.ToArray(); _digitalY=digitalY.ToArray(); _comboTree=comboTree.ToArray();
    }

    /// <summary>Kernel 80035884 / 800358a0.</summary>
    public byte DigitalX(ushort held)=>_digitalX[held>>12];
    public byte DigitalY(ushort held)=>_digitalY[held>>12];
    /// <summary>80077a38: the state an attack leads to.</summary>
    public byte NextCombo(byte state, bool attackA)=>_comboTree[state*2+(attackA?0:1)];
}

/// <summary>The globals the two fighters share, one instance per match, mutated in place.</summary>
public sealed class BattlingMatchState
{
    public const int EventCapacity=512;

    public readonly BattlingFighterTables Tables;
    public readonly BattlingTerrain Terrain;

    /// <summary>[8009284c] (s32): distance of the fighters on X and Z.</summary>
    public int DistanceXZ;
    /// <summary>[80092850] (s32): distance of the fighters in space.</summary>
    public int Distance;
    /// <summary>[80092934] (s32): ratan2 of player 1 minus player 2 on X and Z; player 2 uses it plus 0x800.</summary>
    public int Bearing;
    /// <summary>[800928c8] (s32): game kind. 4 and 6 make heat free and prevent the knock-out.</summary>
    public int GameKind;
    /// <summary>[80092790] (s32, read through 80083cd8): the program state being run; 4 is the replay (no
    /// sounds, no rumble), 7 the tutorial (requests survive the per-tick reset).</summary>
    public int ProgramState;
    /// <summary>u8 [800928c4]: scripted bout; player 2's HP is held at 80/256 of its maximum (80077368).</summary>
    public byte HpFloor;
    /// <summary>The animation type record the event start rewrites: 80091144 = 80091130 + 2 * 0xa.</summary>
    public const int EventAnimation=0xa;
    /// <summary>The program's animation type table 80091130 as the program holds it: the disc's records, of which the event
    /// start (80075258..80075268) and the round init (80079c38..80079c44) write record 0xa.</summary>
    public BattlingAnimationType[] AnimationTypes=[];
    /// <summary>u8 [8009293c]: the event sequence runs (800720d4 sets it, 800720c4 clears it); the fight camera keeps its
    /// event branch (800796bc) and the update runs the sequence 80072170.</summary>
    public byte EventRunning;
    /// <summary>[80092900] (s32): phase of the event sequence 80072170 (script op 0x18 writes it).</summary>
    public int EventPhase;
    /// <summary>[800929f4 + 0xc + 16 n] (s32): the three countdowns of the sequence's phase 1 (1 at the event start).</summary>
    public readonly int[] EventTimers=new int[3];
    /// <summary>[800925f8] (address), [800925fc] (s32): the script machine's pc and wait counter (80070f80).</summary>
    public uint ScriptPc; public int ScriptWait;
    /// <summary>[800925d4], [800925d8] (s32): the message the script asks for (op 0x12) and the one the window shows.</summary>
    public int Message, MessageShown;
    /// <summary>u8 [80092884]: the fighters are pulled together beyond a distance of 0x280 (800784ec).</summary>
    public byte Tether;
    /// <summary>u8 [800928f4]: camera side the controls are mapped for.</summary>
    public byte CameraSide;
    /// <summary>[8009292c] (s32): motion speed option, 0x100 = 1.</summary>
    public int MotionSpeed;
    /// <summary>u8 [800928d4]: input and opponent logic run.</summary>
    public byte ControlEnabled;
    /// <summary>u8 [8009287c]: divisor of the camera's approach to its goal; the camera sets 0x64 and the
    /// fighter rules lower it to 4 (turning in place), 2 (walking) or 1 (boosting).</summary>
    public byte CameraDivisor;
    /// <summary>Kernel seed [8005a1fc].</summary>
    public BattlingRandom Random;
    /// <summary>The draws retail makes from the same kernel generator for effect colours and positions only. The port
    /// keeps them on their own stream so that presentation cannot change the rules (BATTLING_SPEC 6.3).</summary>
    public BattlingRandom CosmeticRandom=new(1);
    /// <summary>The animation frame of the last hit record the event walker ran (its s5 that 800740e4 saves at the stack word
    /// the camera's wall routine 800828f8 reads without writing). Before any hit record ran retail holds an unknown word;
    /// 0 here.</summary>
    public int RecordFrame;
    /// <summary>The unnormalised plane Y of the last ground query (80078d20) and of the last projectile height query (80073644).</summary>
    public int GroundPlaneY, PreviousGroundPlaneY, ShotPlaneY;
    /// <summary>The stack word the camera's wall routine reads (BattlingMatch.CameraStaleY).</summary>
    public int StaleWord;
    /// <summary>[800928e8]: the main loop's frame counter, one a frame (80088f4c). Volumes keep its low byte.</summary>
    public int FrameCounter;
    /// <summary>u8 [8009264e]: the trail byte of the rest combo entry 8009264c (1 after the round reset 800790f0).</summary>
    public byte RestTrail;
    /// <summary>[80092654], [80092658]: the entry point 80075888 last found (80075a4c stores the circle centre).</summary>
    public int HitX, HitZ;
    /// <summary>[80092a24..80092a2c] and [80092648]: where the last hit flashed and the flash level (0x10 a hit, 4 a
    /// guarded melee hit; 0 from the start of every tick). The hit light 8007334c reads them.</summary>
    public BattlingVector HitLight;
    public int HitLightLevel;
    /// <summary>[80096fb8 + 20 * player], indexed by the PlayerTwo flag.</summary>
    public readonly BattlingComboReadout[] Readouts=new BattlingComboReadout[2];
    /// <summary>The line list 80094818 (100 LINE_F2 of 0x20 bytes, 8007e31c): the lines queued this tick, and those the
    /// effects step 8007bacc handed to the draw (800926b0 -> 800926b4).</summary>
    public readonly System.Collections.Generic.List<BattlingLine> Lines=new(), DrawnLines=new();

    /// <summary>Presentation calls of the current tick in call order; the view plays and clears them.</summary>
    public readonly BattlingPresentationEvent[] Events=new BattlingPresentationEvent[EventCapacity];
    public int EventCount;

    public BattlingMatchState(BattlingFighterTables tables, BattlingTerrain terrain)
    {
        Tables=tables ?? throw new ArgumentNullException(nameof(tables));
        Terrain=terrain ?? throw new ArgumentNullException(nameof(terrain));
    }

    public void ClearEvents()=>EventCount=0;

    internal void Record(BattlingPresentationKind kind, byte fighter, BattlingAnchor anchor, int parameter, int flag)
    {
        if (EventCount==EventCapacity) throw new InvalidOperationException("The Battling presentation events of a tick were not taken.");
        ref BattlingPresentationEvent slot=ref Events[EventCount++];
        slot.Kind=kind; slot.Fighter=fighter; slot.Anchor=anchor; slot.Parameter=parameter; slot.Flag=flag; slot.Point=default;
    }

    internal void Record(BattlingPresentationKind kind, byte fighter, in BattlingVector point, int parameter, int flag)
    {
        Record(kind,fighter,BattlingAnchor.Point,parameter,flag); Events[EventCount-1].Point=point;
    }
}

/// <summary>One record of the replay ring (fighter +0x9cc + 12 n).</summary>
public struct BattlingReplayRecord
{
    /// <summary>+0, +2, +4 (s16): the position (80074bec..80074c0c).</summary>
    public short X, Y, Z;
    /// <summary>+6 (u16): bits 0..11 the facing (80074bd4); 0x1000 the animation restarted this tick (80074c3c / 80074d84);
    /// 0x2000 boost requested, 0x4000 skid (80079d08); 0x8000 an ether shot spawned (800740e4's shot event).</summary>
    public ushort Word;
    /// <summary>+8 (u8): the animation id as the clock found it (80074c1c); +9 the frames passed to the pose step and +0xa its
    /// blend (0 when no step ran, 80075028 / 8007502c); +0xb bit 0 guarding (80079d08).</summary>
    public byte Animation, Frames, Blend, Guard;
}

/// <summary>One queued line of 8007e31c: its world end points and colour bytes.</summary>
public readonly record struct BattlingLine(BattlingVector From, BattlingVector To, byte Red, byte Green, byte Blue);
