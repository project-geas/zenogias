// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battling;

/// <summary>The opponent-logic globals the two state blocks share, one instance per match.</summary>
public sealed class BattlingComputer
{
    public const int SequenceMoves=14, SequenceLength=3;
    /// <summary>u8 [80099d98]: computer level 0..2, copied into each state block every step (80090e48).</summary>
    public byte Level;
    /// <summary>u8 [80099da2]: practice behaviour 0..13 of player 2 (8008f29c).</summary>
    public byte PracticeBehaviour;
    /// <summary>u8 [80092848]: the practice behaviour the last practice step saw (8008f2a4, 8008f2fc).</summary>
    public byte ShownBehaviour;
    /// <summary>u8 [80099d9e]: player 2 is computer-driven; the practice step sets it every step (8008f2b0) and
    /// behaviour 2 clears it (8008f4a4). The fight update copies it into flag 0x40 of player 2 (80079e84).</summary>
    public byte SecondComputer;
    readonly byte[] _sequences;

    /// <summary>sequences is program table 800925a4: three command bytes per move index 0..13 of the combo table
    /// (0 = no press), read by 8008ffec. It is original data supplied by the installed content.</summary>
    public BattlingComputer(ReadOnlySpan<byte> sequences)
    {
        if (sequences.Length!=SequenceMoves*SequenceLength) throw new ArgumentException("The move sequence table has 14 entries of three commands.",nameof(sequences));
        foreach (byte command in sequences) if (command>BattlingCommand.QuickStep) throw new ArgumentException("A move sequence names an unknown command.",nameof(sequences));
        _sequences=sequences.ToArray();
    }

    internal byte Sequence(int move, int press)=>_sequences[move*SequenceLength+press];
}

/// <summary>One fighter's opponent-logic block of 0x34 bytes (player 1 at 80096f30, player 2 at 80096f64; fighter
/// +0x15fc points at it). Every field names its retail offset and width.</summary>
public sealed class BattlingOpponentState
{
    public const uint TraitShortRecovery=0x100, TraitFireOnDown=0x200, TraitQuickTimers=0x400, TraitNoFireOnDown=0x800, TraitSideA=0x1000, PracticeGuard=0x2000;

    public readonly BattlingComputer Computer;
    /// <summary>+0x00 (pointer): the fighter this block was initialised for (80090d0c); reroll reads its hit count.</summary>
    public BattlingFighter? Fighter;
    /// <summary>+0x04 (s16): state timer.</summary>
    public short Timer;
    /// <summary>+0x06, +0x07 (u8): 0x10 and 0x0a from the init (80090d04, 80090d14); nothing reads them.</summary>
    public byte InitSixteen, InitTen;
    /// <summary>+0x08 (u8): state 0 idle, 1 close range, 2 back off, 3 advance (dispatch 80090e44).</summary>
    public byte State;
    /// <summary>+0x09 (u8): repeat counter.</summary>
    public byte Count;
    /// <summary>+0x0a, +0x0c (s16): move angle and magnitude handed to 8008ee1c.</summary>
    public short Angle, Magnitude;
    /// <summary>+0x0e (u8): boost held while non-zero (80090ecc).</summary>
    public byte Hold;
    /// <summary>+0x0f (u8): computer level of this step.</summary>
    public byte Level;
    /// <summary>+0x10, +0x14, +0x18, +0x1c (u32): rule record bytes 6..9 (80090c88); byte 9 is also the damage
    /// byte of combo state 0.</summary>
    public int WeightA, WeightB, WeightC, WeightD;
    /// <summary>+0x20 (u32): phase of the idle state.</summary>
    public int Phase;
    /// <summary>+0x24 (u32): 0x1000 minus the shot heat (80090d30).</summary>
    public int GaugeLimit;
    /// <summary>+0x28 (u32): back-off distance limit.</summary>
    public int FarDistance;
    /// <summary>+0x2c (u32): bits 0..7 a random byte, 0x100..0x1000 random traits, 0x2000 the practice guard toggle,
    /// bits 16..23 the dodge counter (byte +0x2e).</summary>
    public uint Flags;
    /// <summary>+0x30 (s16): the fighter's hit count at the last reroll.</summary>
    public short HitSnap;

    public BattlingOpponentState(BattlingComputer computer)=>Computer=computer??throw new ArgumentNullException(nameof(computer));

    /// <summary>Byte +0x2e: shots dodged since the last counter-fire; only written.</summary>
    public byte Dodges { get=>(byte)(Flags>>16); set=>Flags=Flags&0xff00ffffu|(uint)value<<16; }
}

/// <summary>
/// The computer opponent of the Battling program (8008ee1c..80090f34), ported integer for integer. It runs once per
/// step for a computer-driven fighter and writes the same intent the pad routine writes for a player: stick
/// magnitude +0x48, move direction +0x58, control angle +0xce, boost and guard requests (flags 0x8000, 0x2) and
/// commands in the queue. It draws from the shared kernel generator. All state lives on the fighter, the block and
/// the match; nothing is allocated.
/// </summary>
public static class BattlingOpponent
{
    const BattlingFighterFlags SurfaceMask=BattlingFighterFlags.SurfaceMask, Surface1=(BattlingFighterFlags)0x20000000;
    const int ZoneCentre=0x3f80;

    static BattlingOpponentState Block(BattlingFighter fighter, BattlingOpponentState state)
    {
        if (state.Fighter!=fighter) throw new InvalidOperationException("The opponent block belongs to another fighter.");
        return state;
    }

    /// <summary>80090cc0: the round setup of a block (from the fighter reset 800791c4, for both fighters whether
    /// computer-driven or not).</summary>
    public static void Init(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.Fighter=fighter;
        state.InitSixteen=0x10; state.Timer=0; state.InitTen=0xa; state.Angle=0; state.Magnitude=0; state.State=0; state.Count=0;
        fighter.StickMagnitude=0;
        // The rebalanced 80090d24 / 8008f570 allows half the shot heat less.
        state.GaugeLimit=match.Tables.Rebalanced?0x1000-(fighter.ShotHeat>>1):0x1000-fighter.ShotHeat;
        state.Level=state.Computer.Level;
        var weights=fighter.Gear.ComputerWeights;
        state.WeightA=weights[0]; state.WeightB=weights[1]; state.WeightC=weights[2]; state.WeightD=fighter.Gear.MoveDamage[0];
        switch (match.Random.Next()%3)
        {
            case 0: EnterIdle(fighter,state,match); break;
            case 1: EnterClose(fighter,state,match); break;
            default: EnterBackOff(fighter,state,match); break;
        }
        fighter.ClearQueue();
    }

    /// <summary>80090e10: one step of a computer-driven fighter (flag 0x40); others are left alone.</summary>
    public static void Step(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if ((fighter.Flags&BattlingFighterFlags.Computer)==0) return;
        Block(fighter,state);
        state.Level=state.Computer.Level;
        switch (state.State)
        {
            case 0: Idle(fighter,state,match); break;
            case 1: Close(fighter,state,match); break;
            case 2: BackOff(fighter,state,match); break;
            case 3: Advance(fighter,state,match); break;
        }
        if (state.Hold!=0) fighter.Flags|=BattlingFighterFlags.BoostRequested;
        if ((state.Flags&BattlingOpponentState.PracticeGuard)!=0) fighter.Flags|=BattlingFighterFlags.GuardRequested;
        MoveApply(fighter,state.Angle,state.Magnitude,match);
    }

    /// <summary>8008ee1c(fighter, angle, magnitude): two ramp steps of the stick magnitude toward the magnitude
    /// (rise +0x98, capped at it) or down to 0 (fall +0x9c; with flag 0x100 two thirds of it and never rising), the
    /// move direction turned toward the angle by 0x40 (8008b650), and the control angle 0.</summary>
    public static void MoveApply(BattlingFighter fighter, short angle, short magnitude, BattlingMatchState match)
    {
        int fall=fighter.RampFall, rise=fighter.RampRise; bool rising=true;
        if ((fighter.Flags&BattlingFighterFlags.StickHeld)!=0) { fall=unchecked(2*fall)/3; rising=false; }
        for (int round=0;round<2;round++)
        {
            if (magnitude!=0 && rising)
            {
                fighter.StickMagnitude=unchecked(fighter.StickMagnitude+rise);
                if (magnitude<fighter.StickMagnitude) fighter.StickMagnitude=magnitude;
            }
            else
            {
                fighter.StickMagnitude=unchecked(fighter.StickMagnitude-fall);
                if (fighter.StickMagnitude<0) fighter.StickMagnitude=0;
            }
        }
        fighter.MoveDirection=BattlingMath.Approach(fighter.MoveDirection,angle,0x40,ref match.Random);
        fighter.ControlAngle=0;
    }

    /// <summary>The move count the fighter setup stores at +0x911 (80084e3c..80084ea8): move indexes 0..13 whose
    /// rule record damage byte +0xa + index is non-zero and whose combo table entry has a class byte.</summary>
    public static int SpecialCount(BattlingGearRules gear)
    {
        int count=0;
        for (int move=0;move<BattlingComputer.SequenceMoves;move++) if (gear.MoveDamage[move+1]!=0 && gear.Combos[move].Class!=0) count++;
        return count;
    }

    // 8008f7b8: rerolls the traits from the weights, the random byte, and snapshots the hit count.
    static void Reroll(BattlingOpponentState state, BattlingMatchState match)
    {
        uint flags=state.Flags;
        flags=flags&~BattlingOpponentState.TraitFireOnDown|((match.Random.Next()&0xff)<state.WeightA?BattlingOpponentState.TraitFireOnDown:0);
        flags=flags&~BattlingOpponentState.TraitQuickTimers|((match.Random.Next()&0xff)<state.WeightB?BattlingOpponentState.TraitQuickTimers:0);
        flags=flags&~BattlingOpponentState.TraitSideA|((match.Random.Next()&1)!=0?BattlingOpponentState.TraitSideA:0);
        flags=flags&~BattlingOpponentState.TraitNoFireOnDown|((match.Random.Next()&0xff)<state.WeightC?BattlingOpponentState.TraitNoFireOnDown:0);
        bool shortRecovery=false;
        if ((match.Random.Next()&0xff)<state.WeightA) shortRecovery=match.Random.Next()%10<3;
        flags=flags&~BattlingOpponentState.TraitShortRecovery|(shortRecovery?BattlingOpponentState.TraitShortRecovery:0);
        flags=flags&~0xffu|(uint)(match.Random.Next()&0xff);
        state.Flags=flags;
        state.HitSnap=state.Fighter!.HitsTaken;
    }

    // 8008f4f4: maximum HP * fraction / 255 is below the HP.
    static bool HpAbove(BattlingFighter fighter, int fraction)=>unchecked(fighter.MaxHp*fraction)/255<fighter.Hp;

    // 8008f530(fighter, 0): heat below 0x1000 minus the shot heat.
    static bool GaugeOk(BattlingFighter fighter)=>fighter.Heat<0x1000-fighter.ShotHeat;

    // 8008f580: 2 when the heat is at most the limit minus 0x200, 1 when it is within 0x200 below the limit, 0 above it
    // (0x300 in the rebalanced program, 8008f590).
    static int GaugeBand(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        int limit=state.GaugeLimit;
        if (unchecked(limit-(match.Tables.Rebalanced?0x300:0x200))<fighter.Heat) return fighter.Heat<=limit?1:0;
        return 2;
    }

    static int Percent(int weight, int multiplier)=>unchecked(weight*multiplier<<6)>>4;

    // 8008f5b4: whether to fire. Weight A * 20 out of 256 takes the heat and HP checks, otherwise weight D * 20
    // decides; then weight C out of 256 checks the opponent's state, the opponent's HP and the HP lead.
    static bool WantAttack(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        var opponent=fighter.Opponent;
        if ((match.Random.Next()&0xff)<Percent(state.WeightA,5))
        {
            if (!GaugeOk(fighter) && !HpAbove(fighter,0xc0) && !((match.Random.Next()&0xff)<Percent(state.WeightD,3)))
            {
                if (!HpAbove(fighter,0x80)) return false;
                if (!(opponent.Hp<fighter.Hp)) return false;
            }
        }
        else if (!((match.Random.Next()&0xff)<Percent(state.WeightD,5))) return false;
        if (!((match.Random.Next()&0xff)<state.WeightC)) return true;
        if (opponent.Locomotion==BattlingLocomotion.Down) return false;
        // 8008f6d8 calls the HP test with a0 still holding the opponent (loaded at 8008f6c0).
        if (HpAbove(opponent,0x20)) return true;
        return !(opponent.Hp<fighter.Hp);
    }

    // 8008f720: the boost hold of a new state.
    static byte HoldDecision(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match, bool near)
    {
        if (near && (match.Random.Next()&0xff)<state.WeightA && match.DistanceXZ<0x600) return 0;
        if (GaugeBand(fighter,state,match)!=0) return 1;
        return (byte)((match.Random.Next()&0xff)<state.WeightD?1:0);
    }

    // 8008f900: a shot, three times in four not when the opponent stands on surface class 1; jumping first on the
    // tether or on surface class 1, with a quick-step request first on the tether.
    static void FireAttack(BattlingFighter fighter, BattlingMatchState match)
    {
        if ((fighter.Opponent.Flags&SurfaceMask)==Surface1 && (match.Random.Next()&3)!=0) return;
        if (match.Tether!=0) { BattlingFighterRules.QuickStep(fighter,match); fighter.Push(BattlingCommand.Jump); }
        else if ((fighter.Flags&SurfaceMask)==Surface1) fighter.Push(BattlingCommand.Jump);
        fighter.Push(BattlingCommand.Shot);
    }

    // 8008fe80: one to three attack commands (2, 3 and 5 in 10), each A or B.
    static void ComboAttack(BattlingFighter fighter, BattlingMatchState match)
    {
        int roll=match.Random.Next()%10, hits=roll<2?1:2;
        if (roll>=5) hits++;
        while (hits-->0) fighter.Push((byte)((match.Random.Next()&1)+1));
    }

    // A level adds perLevel ticks (20; the rebalanced 8008ffa0 in 8008ff24 takes 10, 8008ffec keeps 20).
    static short Recovery(BattlingOpponentState state, BattlingMatchState match, int perLevel=20)=>(short)unchecked((2-state.Level)*perLevel+match.Random.Next()%20+1);

    // 8008ff24: a burst of attacks, or a shot at a knocked-down opponent.
    static void AttackBurst(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (fighter.Opponent.Locomotion==BattlingLocomotion.Down)
        {
            if ((state.Flags&(BattlingOpponentState.TraitFireOnDown|BattlingOpponentState.TraitNoFireOnDown))==BattlingOpponentState.TraitFireOnDown) { FireAttack(fighter,match); state.Timer=3; }
        }
        else { ComboAttack(fighter,match); state.Timer=Recovery(state,match,match.Tables.Rebalanced?10:20); }
        Reroll(state,match);
    }

    // 8008ffec: queues the command sequence of a random usable move; true when the Gear has none.
    static bool Special(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        int count=SpecialCount(fighter.Gear);
        if (count==0) return true;
        int pick=match.Random.Next()%count;
        var gear=fighter.Gear; var computer=state.Computer;
        for (int move=0;move<BattlingComputer.SequenceMoves;move++)
        {
            if (gear.MoveDamage[move+1]==0 || gear.Combos[move].Class==0) continue;
            if (pick!=0) { pick--; continue; }
            for (int press=0;press<BattlingComputer.SequenceLength;press++) { byte command=computer.Sequence(move,press); if (command!=0) fighter.Push(command); }
            break;
        }
        state.Timer=Recovery(state,match);
        Reroll(state,match);
        return false;
    }

    // 80090258: a shot or a move; true when nothing was queued.
    static bool SpecialOrShot(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (SpecialCount(fighter.Gear)!=0)
        {
            if ((match.Random.Next()&1)==0) return true;
            if ((match.Random.Next()&1)!=0 && WantAttack(fighter,state,match)) { FireAttack(fighter,match); return false; }
            if (match.DistanceXZ<=0x1000) { Special(fighter,state,match); return false; }
            return true;
        }
        if (WantAttack(fighter,state,match)) { FireAttack(fighter,match); return false; }
        return true;
    }

    // 8008fbd8: guard always at level 2 and above, on an odd random byte at level 1, on a random byte divisible by 6
    // at level 0. Guarding empties the queue.
    static void GuardReact(BattlingFighter fighter, BattlingOpponentState state)
    {
        byte random=(byte)state.Flags;
        if (state.Level<2 && (state.Level==0?random%6!=0:(random&1)==0)) return;
        fighter.Flags|=BattlingFighterFlags.GuardRequested;
        fighter.ClearQueue();
    }

    // 8008fc7c.
    static void EnterIdle(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.Phase=0; state.State=0;
        // The rebalanced 8008fca0: 5 a level over 0x19 in place of 30 over 0x5a.
        state.Timer=(short)(match.Tables.Rebalanced?unchecked((2-state.Level)*5+0x19):unchecked((2-state.Level)*30+0x5a));
        Reroll(state,match);
    }

    // 80090174.
    static void EnterClose(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.State=1;
        AttackBurst(fighter,state,match);
        int bursts=state.Level>=2?8:state.Level!=0?6:4;
        state.Count=(byte)(match.Random.Next()%bursts+1);
        state.Magnitude=0; state.Hold=0;
        Reroll(state,match);
    }

    // 80090894 (its second argument is unused).
    static void EnterBackOff(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.State=2;
        if (match.Random.Next()%3==0) BattlingFighterRules.QuickStep(fighter,match);
        int roll=match.Random.Next();
        state.Timer=0;
        state.FarDistance=roll%0x600+0x100;
        state.Count=(byte)(match.Random.Next()%5+3);
        Reroll(state,match);
        state.Hold=HoldDecision(fighter,state,match,false);
        state.Dodges=0;
    }

    // 80090504 (its second argument is unused).
    static void EnterAdvance(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.State=3;
        state.Count=(byte)(match.Random.Next()%4+1);
        state.Timer=0;
        Reroll(state,match);
        state.Hold=HoldDecision(fighter,state,match,true);
        state.Dodges=0;
    }

    /// <summary>8008f9b0: beyond the arena centre on both X and Z, or on surface class 1 (800828c4).</summary>
    public static bool InZone(BattlingFighter fighter, BattlingMatchState match)
    {
        if (unchecked(fighter.Position.X-ZoneCentre)>0 && unchecked(fighter.Position.Z-ZoneCentre)>0) return true;
        return match.Terrain.SurfaceClass(fighter.Position.X,fighter.Position.Z)==1;
    }

    // 8008facc: scripted bout (800928c4) only, player 2 only. In the zone it steers out of it; with the opponent in
    // the zone it boosts away from an incoming shot or stands.
    static bool ZoneOverride(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (match.HpFloor==0 || (fighter.Flags&BattlingFighterFlags.PlayerTwo)==0) return false;
        if (InZone(fighter,match))
        {
            // 8008fa2c.
            int angle=match.Tables.Arctangent.Atan2(unchecked(fighter.Position.X-ZoneCentre),unchecked(fighter.Position.Z-ZoneCentre))&0xfff;
            state.Angle=(short)unchecked((angle<=0x200?0xc00:0x800)-match.Bearing);
            state.Magnitude=0xff;
            return true;
        }
        if (!InZone(fighter.Opponent,match)) return false;
        int distance=fighter.Opponent.NearestShotDistance;
        if (distance<0x800)
        {
            fighter.Flags|=BattlingFighterFlags.BoostRequested; state.Hold=1; state.Magnitude=0xff; state.Angle=0x800; fighter.MoveDirection=0x800;
        }
        else if (distance>0x1000)
        {
            fighter.Flags&=~BattlingFighterFlags.BoostRequested; state.Hold=0; state.Magnitude=0; fighter.MoveDirection=0x800;
        }
        return true;
    }

    // The opponent's shot nearest to this fighter has mode 1 and is within 0x500 (800905e8, 800909bc). Retail reads
    // the mode through the slot pointer +0x8f8 first; that pointer is set in the same step as any distance below
    // 0x10000 (80073780), so a near distance without a slot cannot arise.
    static bool ShotIncoming(BattlingFighter opponent)
    {
        if (opponent.NearestShotDistance>=0x500) return false;
        if (opponent.NearestShot<0) throw new InvalidOperationException("A near shot distance has no shot slot.");
        return opponent.Projectiles[opponent.NearestShot].Mode==1;
    }

    // State 0, 8008fcc8.
    static void Idle(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        state.Magnitude=0; state.Hold=0; state.Angle=0;
        if (ZoneOverride(fighter,state,match)) return;
        var opponent=fighter.Opponent;
        if (match.DistanceXZ<0x200)
        {
            if ((state.Flags&BattlingOpponentState.TraitSideA)!=0) EnterClose(fighter,state,match);
            else if (state.Level!=0) EnterBackOff(fighter,state,match);
            if (opponent.Action==BattlingAction.Attacking) GuardReact(fighter,state);
            if (fighter.HitsTaken+2<state.HitSnap) EnterClose(fighter,state,match);
        }
        if (opponent.NearestShotDistance<0x400) { EnterBackOff(fighter,state,match); state.Hold=1; }
        if (state.Phase==0)
        {
            state.Timer--;
            if (state.Timer<0) state.Phase++;
            if (opponent.Locomotion!=0 || (state.Flags&BattlingOpponentState.TraitSideA)==0) return;
            if (WantAttack(fighter,state,match)) FireAttack(fighter,match);
            EnterAdvance(fighter,state,match);
        }
        else if (state.Phase==1 && GaugeOk(fighter)) EnterAdvance(fighter,state,match);
    }

    // State 1, 8009031c.
    static void Close(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (ZoneOverride(fighter,state,match)) return;
        var opponent=fighter.Opponent;
        if (fighter.Action!=BattlingAction.Attacking && opponent.Action==BattlingAction.Attacking) GuardReact(fighter,state);
        if (unchecked((uint)(opponent.NearestShotDistance-0x201))<0x3ff && state.Level!=0) GuardReact(fighter,state);
        state.Timer--;
        if (state.Timer>0) return;
        if (match.DistanceXZ>0x300)
        {
            // Jump table 80070780.
            switch (match.Random.Next()%10)
            {
                case 0: if (!((match.Random.Next()&0xff)<state.WeightB)) EnterBackOff(fighter,state,match); break;
                case 1: EnterIdle(fighter,state,match); break;
                case 2: if (SpecialCount(fighter.Gear)!=0) Special(fighter,state,match); else EnterIdle(fighter,state,match); break;
                case 3: case 4: case 5: if (SpecialOrShot(fighter,state,match)) EnterIdle(fighter,state,match); break;
                default: EnterAdvance(fighter,state,match); break;
            }
        }
        byte count=state.Count; state.Count=(byte)(count-1);
        if (count!=0) AttackBurst(fighter,state,match);
        else { match.Random.Next(); EnterBackOff(fighter,state,match); }
    }

    static void Dodge(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match, bool weighed)
    {
        state.Hold=1;
        state.Angle=(short)((state.Flags&BattlingOpponentState.TraitSideA)!=0?0x400:-0x400);
        if (state.Level>=2 && (!weighed || (match.Random.Next()&0xff)<state.WeightB) && WantAttack(fighter,state,match) && (state.Flags&BattlingOpponentState.TraitSideA)!=0)
        {
            if ((match.Random.Next()&3)==0) fighter.Push(BattlingCommand.Jump);
            FireAttack(fighter,match);
            state.Dodges=0;
        }
        state.Dodges++;
    }

    // State 2, 80090990.
    static void BackOff(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (ZoneOverride(fighter,state,match)) return;
        if (ShotIncoming(fighter.Opponent) && state.Level!=0) Dodge(fighter,state,match,false);
        if (GaugeBand(fighter,state,match)==0) state.Hold=0;
        if (state.FarDistance<match.DistanceXZ || match.Tether!=0 && match.Distance>0x4b0)
        {
            if (match.Tether!=0) fighter.Push(BattlingCommand.Jump);
            Special(fighter,state,match);
            EnterIdle(fighter,state,match);
        }
        if (state.Timer<0 || state.Magnitude==0)
        {
            state.Angle=(short)(match.Random.Next()%0x600+0x500);
            int roll=match.Random.Next();
            state.Timer=(short)(((state.Flags&BattlingOpponentState.TraitQuickTimers)!=0?roll%40:roll%60)+10);
            state.Magnitude=0xff;
            if (state.Count!=0) state.Count--;
            else
            {
                if (WantAttack(fighter,state,match)) { fighter.Push(BattlingCommand.Jump); FireAttack(fighter,match); }
                state.Count=(byte)(match.Random.Next()%5+3);
            }
        }
        state.Timer--;
    }

    // State 3, 80090580.
    static void Advance(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        if (InZone(fighter.Opponent,match) && match.HpFloor!=0 && (fighter.Flags&BattlingFighterFlags.PlayerTwo)!=0) { EnterIdle(fighter,state,match); return; }
        if (ShotIncoming(fighter.Opponent) && state.Level!=0) Dodge(fighter,state,match,true);
        if (match.DistanceXZ<0x180)
        {
            if ((match.Random.Next()&3)==0) fighter.Push(BattlingCommand.Jump);
            EnterClose(fighter,state,match);
        }
        if (GaugeBand(fighter,state,match)==0) state.Hold=0;
        if (state.Timer<0)
        {
            state.Angle=(short)(match.Random.Next()%0x600-0x300);
            int roll=match.Random.Next();
            state.Timer=(short)(((state.Flags&BattlingOpponentState.TraitQuickTimers)!=0?roll%120:roll%100)+10);
            state.Magnitude=0xff;
            if (state.Count!=0) state.Count--;
            else
            {
                if ((match.Random.Next()&3)==0) fighter.Push(BattlingCommand.Jump);
                if (SpecialOrShot(fighter,state,match)) EnterIdle(fighter,state,match);
                state.Count=(byte)(match.Random.Next()%4+1);
            }
        }
        state.Timer--;
    }

    /// <summary>8008f280: the practice step of player 2 (game kind 4), run instead of the opponent logic. It marks
    /// player 2 computer-driven, resets the stick and guard when the behaviour changed, keeps the guard toggle, and
    /// runs behaviour [80099da2]: 2, 8, 9 and 11..13 every step, the others only when the state timer reaches -1
    /// (jump tables 80070718, 80070748).</summary>
    public static void Practice(BattlingFighter fighter, BattlingOpponentState state, BattlingMatchState match)
    {
        Block(fighter,state);
        var computer=state.Computer; byte behaviour=computer.PracticeBehaviour;
        computer.SecondComputer=1;
        if (computer.ShownBehaviour!=behaviour)
        {
            state.Timer=0; state.Magnitude=0; fighter.StickMagnitude=0;
            fighter.Flags&=~(BattlingFighterFlags.GuardRequested|BattlingFighterFlags.GuardCountMask);
            state.Flags&=~BattlingOpponentState.PracticeGuard;
            computer.ShownBehaviour=behaviour;
            fighter.ControlAngle=(short)(fighter.ControlAngleBase+0x800);
        }
        if ((state.Flags&BattlingOpponentState.PracticeGuard)!=0) fighter.Flags|=BattlingFighterFlags.GuardRequested;
        bool everyStep=behaviour is 2 or 8 or 9 or 11 or 12 or 13;
        if (!everyStep)
        {
            state.Timer--;
            if (state.Timer!=-1) return;
        }
        switch (behaviour)
        {
            case 1:
                // 8008efa8 ON GUARD: toggles the guard.
                state.Flags^=BattlingOpponentState.PracticeGuard;
                if ((state.Flags&BattlingOpponentState.PracticeGuard)!=0) { fighter.Flags|=BattlingFighterFlags.GuardRequested; state.Timer=60; }
                else { fighter.Flags&=~(BattlingFighterFlags.GuardRequested|BattlingFighterFlags.GuardCountMask); state.Timer=30; }
                break;
            case 2: computer.SecondComputer=0; return;
            case 3: case 4: ComboAttack(fighter,match); state.Timer=(short)(behaviour==4?30:10); break;
            case 5: fighter.Push(BattlingCommand.Shot); state.Timer=60; break;
            case 6: fighter.Push(BattlingCommand.Jump); fighter.Push(BattlingCommand.Shot); state.Timer=60; break;
            case 7: fighter.Push(BattlingCommand.Jump); state.Timer=60; break;
            case 8:
                // 8008f17c GIVE CHASE.
                if (match.DistanceXZ<0x100) { state.Timer=1; state.Magnitude=0; }
                else if (--state.Timer==-1)
                {
                    state.Angle=(short)(match.Random.Next()%0x600-0x300);
                    int roll=match.Random.Next(); state.Magnitude=0xff; state.Timer=(short)(roll%120+10);
                }
                break;
            case 9:
                // 8008f094 RUN AWAY.
                if (match.DistanceXZ>0x800) { state.Timer=1; state.Magnitude=0; }
                else if (--state.Timer==-1)
                {
                    state.Angle=(short)(match.Random.Next()%0x600+0x500);
                    int roll=match.Random.Next(); state.Magnitude=0xff; state.Timer=(short)(roll%50+10);
                }
                break;
            case 10: BattlingFighterRules.QuickStep(fighter,match); state.Timer=60; break;
            case 11: case 12: case 13:
                // 8008f260: the level it stores is replaced by the step's own copy of [80099d98].
                state.Level=(byte)(behaviour-11);
                Step(fighter,state,match);
                return;
            default: state.Timer=1; break;
        }
        MoveApply(fighter,state.Angle,state.Magnitude,match);
    }
}
