// SPDX-License-Identifier: AGPL-3.0-only
using F=Xeno.Battling.BattlingFighterFlags;
using M=Xeno.Battling.BattlingFighterMarks;

namespace Xeno.Battling;

/// <summary>The locomotion and resource half of the Battling fighter tick, one method per retail routine, ported
/// integer for integer. Products are the low 32 bits as the retail multiplies leave them, divisions truncate
/// toward zero and shifts are arithmetic. Sound, effect and rumble calls are recorded on the match state as
/// presentation events instead of being carried out. Checked against the retail routines by
/// tests/validate_battling_fighter.py.</summary>
public static class BattlingFighterRules
{
    const F Surface1=(F)0x20000000, Surface3=(F)0x60000000;

    static void Sound(BattlingMatchState match, int number)=>match.Record(BattlingPresentationKind.Sound,BattlingPresentationEvent.NoFighter,BattlingAnchor.None,number,0);
    static void GearSound(BattlingMatchState match, BattlingFighter fighter, int gearEvent, BattlingAnchor anchor, int flag)=>match.Record(BattlingPresentationKind.GearSound,fighter.Index,anchor,gearEvent,flag);
    static void StopGearSound(BattlingMatchState match, BattlingFighter fighter, int gearEvent)=>match.Record(BattlingPresentationKind.StopGearSound,fighter.Index,BattlingAnchor.None,gearEvent,0);
    static void Effect(BattlingMatchState match, BattlingFighter fighter, BattlingAnchor anchor, int effect)=>match.Record(BattlingPresentationKind.Effect,fighter.Index,anchor,effect,0);
    static void Rumble(BattlingMatchState match, BattlingFighter fighter, int strength)=>match.Record(BattlingPresentationKind.Rumble,fighter.Index,BattlingAnchor.None,strength,0);

    // Damage of the move that enters a combo state: rule record byte 9 + state times the power percentage over 100.
    // The rebalanced program takes the byte as it is (800765b8, 80077c44): rule +0 is the speed factor there.
    static int MoveDamage(BattlingGearRules gear, int state, BattlingMatchState match)=>match.Tables.Rebalanced?gear.MoveDamage[state]:unchecked(gear.MoveDamage[state]*gear.PowerPercent)/100;

    /// <summary>800764cc: start of a fighter's tick. Ground speed and the pending reaction are zeroed; the boost
    /// and guard requests are dropped unless the program runs the tutorial (state 7); the skid flag is dropped;
    /// the animation speed is the base times the motion speed over 256; and while a combo is in progress its
    /// name and damage go to the player's read-out. (Retail also parks the text cursor through 8007e894, which
    /// is the view's.)</summary>
    public static void Reset(BattlingFighter fighter, BattlingMatchState match)
    {
        fighter.GroundSpeed=0; fighter.PendingReaction=0;
        if (match.ProgramState!=7) fighter.Flags&=~(F.BoostRequested|F.GuardRequested);
        fighter.Flags&=~F.Skid;
        fighter.AnimationSpeed=(short)(unchecked(fighter.BaseAnimationSpeed*match.MotionSpeed)>>8);
        if (fighter.ComboState==0) return;
        ref BattlingComboReadout readout=ref match.Readouts[(fighter.Flags&F.PlayerTwo)!=0?1:0];
        readout.ComboState=fighter.ComboState; readout.Damage=(byte)MoveDamage(fighter.Gear,fighter.ComboState,match);
    }

    /// <summary>800767c8: asks for a quick step. Needs the fighters within 0x200 on X and Z, no step in
    /// progress, a fresh push into the sector (latch clear), both fighters on the ground, and not surface
    /// class 1 unless the Gear has class bit 2. Empties the queue and queues command 5.</summary>
    public static void QuickStep(BattlingFighter fighter, BattlingMatchState match)
    {
        if (match.DistanceXZ>0x200 || fighter.Action==BattlingAction.QuickStep) return;
        if ((fighter.Flags&F.StepLatch)!=0 || (fighter.Flags&F.OnGround)==0 || (fighter.Opponent.Flags&F.OnGround)==0) return;
        if ((fighter.Flags&F.SurfaceMask)==Surface1 && (fighter.Gear.ClassBits&2)==0) return;
        fighter.ClearQueue(); fighter.Push(BattlingCommand.QuickStep);
    }

    // 80076c00..80076d4c: a held direction raises its ramp to at most 0x100, otherwise it falls to at least 0.
    static void DigitalRamp(ref int ramp, bool raise, int rise, int fall)
    {
        if (raise) { ramp=unchecked(ramp+rise); if (ramp>0x100) ramp=0x100; }
        else { ramp=unchecked(ramp-fall); if (ramp<0) ramp=0; }
    }

    // 80076d90..80076ecc: the pushed side rises to at most the axis deflection, the other falls.
    static void AnalogRamp(ref int ramp, bool raise, int deflection, int rise, int fall)
    {
        if (raise) { ramp=unchecked(ramp+rise); if (deflection<ramp) ramp=deflection; }
        else { ramp=unchecked(ramp-fall); if (ramp<0) ramp=0; }
    }

    /// <summary>80076884: one pad poll of a fighter that the opponent logic does not drive.
    /// <para>Control side: when the camera side differs from the latched one, the control angle becomes the base
    /// (side 0) or its negative, and base facing and turn offset both gain 0x800.</para>
    /// <para>Buttons (pressed edge unless noted): 0x10 queues attack A, 0x20 attack B (both count a press), 0x08
    /// a shot (counted), 0x80 empties the queue and queues a jump; 0x40 held asks for boost and its edge empties
    /// the queue; 0x04 held asks for guard, empties the queue, holds the stick and quadruples the ramp fall,
    /// otherwise the guard count is cleared.</para>
    /// <para>Stick: the axis bytes are the pad's on an analog pad and kernel tables 8005020c / 8005021c of the
    /// d-pad nibble otherwise; deflection = (byte - 0x80) * 2. The ramp rise is halved on surface class 3
    /// without Gear class bit 4 and on class 1 with it; with the stick held the ramps cannot rise and the fall
    /// is two thirds. With a d-pad bit held the four ramps follow the bits, otherwise the deflections. The
    /// magnitude is SquareRoot0 of the squared ramp differences, at most 0x100 and 0 below 0x30; the move
    /// direction is ratan2(right - left, up - down) plus the control angle, or 0 without magnitude.</para>
    /// <para>Quick step: the raw stick angle ratan2(y, x) plus the control angle (0 when no d-pad bit is held
    /// and the deflection is shorter than 0x30) lying in 0x201..0x5ff runs 800767c8 and sets the latch;
    /// outside it the latch clears.</para>
    /// The tail 80076f98..80077000 only sets the skid flag when it is already set and is left out.</summary>
    public static void Input(BattlingFighter fighter, BattlingMatchState match, in BattlingPad pad)
    {
        BattlingFighterTables tables=match.Tables;
        int held=pad.Held, pressed=pad.Pressed;
        int axisX=pad.Analog?pad.AxisX:tables.DigitalX(pad.Held), axisY=pad.Analog?pad.AxisY:tables.DigitalY(pad.Held);
        if ((fighter.Flags&F.Computer)!=0) return;
        if (match.CameraSide!=((fighter.Flags&F.ControlSide)!=0?1:0))
        {
            fighter.ControlAngle=match.CameraSide!=0?(short)-fighter.ControlAngleBase:fighter.ControlAngleBase;
            fighter.Flags=(match.CameraSide&1)!=0?fighter.Flags|F.ControlSide:fighter.Flags&~F.ControlSide;
            fighter.BaseFacing=unchecked(fighter.BaseFacing+0x800); fighter.TurnOffset=unchecked(fighter.TurnOffset+0x800);
        }
        if ((pressed&BattlingPad.AttackA)!=0) { fighter.Push(BattlingCommand.AttackA); fighter.AttackPresses=unchecked(fighter.AttackPresses+1); }
        if ((pressed&BattlingPad.AttackB)!=0) { fighter.Push(BattlingCommand.AttackB); fighter.AttackPresses=unchecked(fighter.AttackPresses+1); }
        if ((pressed&BattlingPad.Shot)!=0) { fighter.Push(BattlingCommand.Shot); fighter.ShotsFired=unchecked(fighter.ShotsFired+1); }
        if ((pressed&BattlingPad.Jump)!=0) { fighter.ClearQueue(); fighter.Push(BattlingCommand.Jump); }
        if ((held&BattlingPad.Boost)!=0) fighter.Flags|=F.BoostRequested;
        // The rebalanced 80076ab0 empties the queue on a fresh guard as on a fresh boost, and not every tick guard is held.
        bool rebalanced=match.Tables.Rebalanced;
        if ((pressed&(rebalanced?BattlingPad.Boost|BattlingPad.Guard:BattlingPad.Boost))!=0) fighter.ClearQueue();
        int fall=fighter.RampFall;
        if ((held&BattlingPad.Guard)!=0)
        {
            fighter.Flags|=F.GuardRequested|F.StickHeld;
            if (!rebalanced) fighter.ClearQueue();
            fall=unchecked(fall<<2);
        }
        else fighter.Flags&=~F.GuardCountMask;
        F surface=fighter.Flags&F.SurfaceMask;
        bool heavy=(fighter.Gear.ClassBits&4)!=0;
        int rise=surface==Surface3 && !heavy || surface==Surface1 && heavy?fighter.RampRise/2:fighter.RampRise;
        bool mayRise=(fighter.Flags&F.StickHeld)==0;
        if (!mayRise) fall=unchecked(fall<<1)/3;
        int y=(axisY-0x80)<<1, x=(axisX-0x80)<<1;
        int stick=tables.Arctangent.Atan2(y,x)+fighter.ControlAngle;
        if ((held&BattlingPad.Directions)!=0)
        {
            DigitalRamp(ref fighter.RampUp,(held&BattlingPad.Up)!=0 && mayRise,rise,fall);
            DigitalRamp(ref fighter.RampDown,(held&BattlingPad.Down)!=0 && mayRise,rise,fall);
            DigitalRamp(ref fighter.RampLeft,(held&BattlingPad.Left)!=0 && mayRise,rise,fall);
            DigitalRamp(ref fighter.RampRight,(held&BattlingPad.Right)!=0 && mayRise,rise,fall);
        }
        else
        {
            if (BattlingMath.SquareRoot0(y*y+x*x)<0x30) stick=0;
            AnalogRamp(ref fighter.RampUp,y<0 && mayRise,-y,rise,fall);
            AnalogRamp(ref fighter.RampDown,y>0 && mayRise,y,rise,fall);
            AnalogRamp(ref fighter.RampLeft,x<0 && mayRise,-x,rise,fall);
            AnalogRamp(ref fighter.RampRight,x>0 && mayRise,x,rise,fall);
        }
        int forward=unchecked(fighter.RampUp-fighter.RampDown), sideways=unchecked(fighter.RampRight-fighter.RampLeft);
        int direction=tables.Arctangent.Atan2(sideways,forward);
        int magnitude=BattlingMath.SquareRoot0(unchecked(forward*forward+sideways*sideways));
        if (magnitude>0x100) magnitude=0x100;
        if (magnitude<0x30) magnitude=0;
        fighter.StickMagnitude=magnitude;
        fighter.MoveDirection=magnitude!=0?direction+fighter.ControlAngle:0;
        if ((uint)((stick&0xfff)-0x201)<0x3ff) { QuickStep(fighter,match); fighter.Flags|=F.StepLatch; }
        else fighter.Flags&=~F.StepLatch;
    }

    /// <summary>80073e2c(fighter, cost, kind): pays heat. Free in game kinds 4 and 6. Otherwise the heat rises
    /// by the cost in 16 bits; up to 0x1000 that is all. Beyond it the overflow over 20 is overheat damage: if
    /// it is less than the HP, the heat stays at 0x1000, the damage is owed (+0xba) and added to the shot
    /// (kind 1) or boost (kind 2) total; otherwise the cost is taken back, nothing is owed, sound 0x2e plays
    /// (not in program state 4) and the payment is refused.</summary>
    /// <summary>The rebalanced 80073e78: the overflow times 60000000h, the high word over 8 less the low word's sign
    /// (3x/64 rounded down, plus 1 when bit 2 of 3x is set).</summary>
    static int RebalancedOverheat(int overflow)
    {
        long product=(long)overflow*0x60000000;
        return ((int)(product>>32)>>3)-((int)product>>31);
    }

    public static bool PayHeat(BattlingFighter fighter, BattlingMatchState match, int cost, int kind)
    {
        if (match.GameKind==4 || match.GameKind==6) return true;
        int raised=unchecked((ushort)fighter.Heat+cost);
        fighter.Heat=(short)raised;
        if (fighter.Heat<=0x1000) return true;
        int damage=match.Tables.Rebalanced?RebalancedOverheat(fighter.Heat-0x1000):(fighter.Heat-0x1000)/20;
        if (damage>=fighter.Hp)
        {
            fighter.Heat=(short)unchecked(raised-cost); fighter.OverheatDamage=0;
            if (match.ProgramState!=4) Sound(match,0x2e);
            return false;
        }
        fighter.Heat=0x1000; fighter.OverheatDamage=(short)damage;
        if (kind==1) fighter.ShotOverheatDamage=unchecked(fighter.ShotOverheatDamage+damage);
        else if (kind==2) fighter.BoostOverheatDamage=unchecked(fighter.BoostOverheatDamage+damage);
        return true;
    }

    /// <summary>80077038: timers, cooling, HP and the knock-out, once per tick.
    /// <para>The bar flash falls by 0x10. A knocked-out fighter stops there. The stagger counter is capped at
    /// 20 and counts down, and at 0 the restart request is dropped; stagger load, attack lock and down timer
    /// count down; the hit stun counts down and at 0 clears the chain count and rests the flinch field. A
    /// running step timer forces the quick-step action and counts down; without it a quick-step action ends.</para>
    /// <para>Cooling of a non-zero heat, floor 0: 8 standing; moving 4, on surface class 1 6, on class 3 2 (8
    /// with Gear class bit 4).</para>
    /// <para>Locomotion: a downed fighter gets up when the down timer is 0; any other loses the airborne bit
    /// within 0x30 of the ground height and takes the moving bit from the stick magnitude. A finished held
    /// animation is asked to move on: lying (9) once the down timer is 0, quick step (0xf) once the action is
    /// no longer the step, air (2) while the airborne bit is set.</para>
    /// <para>HP falls by the owed overheat damage (which also runs the 20-tick alarm, sound 0x2d) and by the
    /// damage taken, both then cleared; in a scripted bout player 2 is held at 80/256 of its maximum; the floor
    /// is 0. A changed HP recomputes the bar ((HP * 128 + max - 1) / max, 1 shown as 2) and flashes it. A
    /// maximum of 0 has no rule.</para>
    /// <para>Knock-out at HP 0 outside game kinds 4 and 6: animation 0xd, locomotion 5, 0x50 upward, an impulse
    /// of sine and cosine of the bearing over 512 away from the opponent, rumble 0x14.</para></summary>
    public static void Timers(BattlingFighter fighter, BattlingMatchState match)
    {
        if (fighter.HpBarFlash!=0) fighter.HpBarFlash-=0x10;
        if (fighter.Locomotion==BattlingLocomotion.KnockedOut) return;
        if (match.Tables.Rebalanced)
        {
            // The rebalanced 8007706c..800770d4 (80076418): the load drains by 2 only while the counter is 0; the counter
            // counts down from at most 15 while guarding and 20 otherwise. Its clamp also stores the value at +0xc8 of
            // the register $s2 holds, the program's 8002c59c object and not a fighter; nothing here models it.
            if (fighter.StaggerLoad!=0 && fighter.Stagger==0) fighter.StaggerLoad=(short)System.Math.Max(fighter.StaggerLoad-2,0);
            if (fighter.Stagger!=0)
            {
                bool guarding=(fighter.Flags&F.Guarding)!=0;
                fighter.Stagger=fighter.Stagger<(guarding?0x10:0x15)?fighter.Stagger-1:(guarding?0xe:0x13);
            }
            else fighter.Flags&=~F.AnimationRestart;
        }
        else
        {
            if (fighter.Stagger>20) fighter.Stagger=20;
            if (fighter.Stagger!=0) fighter.Stagger--; else fighter.Flags&=~F.AnimationRestart;
            if (fighter.StaggerLoad!=0) fighter.StaggerLoad--;
        }
        if (fighter.ComboLock!=0) fighter.ComboLock--;
        if (fighter.HitStun!=0) fighter.HitStun--;
        else { fighter.ChainHits=0; fighter.Flags=fighter.Flags&~F.FlinchMask|F.FlinchRest; }
        if (fighter.StepTimer!=0) { fighter.Action=BattlingAction.QuickStep; fighter.StepTimer--; }
        else if (fighter.Action==BattlingAction.QuickStep) fighter.Action=BattlingAction.Free;
        if (fighter.DownTimer!=0) fighter.DownTimer--;
        if (fighter.Heat!=0)
        {
            int cooling=8;
            F surface=fighter.Flags&F.SurfaceMask;
            if (match.Tables.Rebalanced)
            {
                // The rebalanced 80077174..800771d8: 6 moving and 8 standing, one more on class 3, one less on class 1
                // without Gear class bit 4.
                cooling=(fighter.Locomotion&BattlingLocomotion.Moving)!=0?6:8;
                if (surface==Surface3) cooling++;
                else if (surface==Surface1 && (fighter.Gear.ClassBits&4)==0) cooling--;
            }
            else if ((fighter.Locomotion&BattlingLocomotion.Moving)!=0)
                cooling=surface==Surface3?((fighter.Gear.ClassBits&4)!=0?8:2):surface==Surface1?6:4;
            fighter.Heat=(short)(fighter.Heat-cooling);
            if (fighter.Heat<0) fighter.Heat=0;
        }
        if (fighter.Locomotion==BattlingLocomotion.Down)
        {
            if (fighter.DownTimer==0) { fighter.Locomotion=0; fighter.Action=BattlingAction.Free; }
        }
        else
        {
            if (unchecked(fighter.GroundHeight-0x30)<fighter.Position.Y) fighter.Locomotion&=0xfd;
            if (fighter.StickMagnitude!=0) fighter.Locomotion|=BattlingLocomotion.Moving; else fighter.Locomotion&=0xfe;
        }
        if ((fighter.Flags&F.AnimationFinished)!=0)
        {
            bool leave=fighter.HeldAnimation switch
            {
                BattlingAnimation.Lying=>fighter.DownTimer==0,
                BattlingAnimation.QuickStep=>fighter.Action!=BattlingAction.QuickStep,
                BattlingAnimation.Air=>(fighter.Locomotion&BattlingLocomotion.Airborne)!=0,
                _=>false,
            };
            if (leave) fighter.Flags|=F.LeaveAnimation;
        }
        bool overheated=fighter.OverheatDamage!=0;
        fighter.Hp=(short)(fighter.Hp-fighter.OverheatDamage);
        fighter.Hp=(short)(fighter.Hp-fighter.DamageTaken);
        if (overheated)
        {
            if (fighter.OverheatAlarm==0)
            {
                if (match.ProgramState!=4) Sound(match,0x2d);
                fighter.OverheatAlarm=20;
            }
            fighter.OverheatAlarm--;
        }
        else fighter.OverheatAlarm=0;
        if (match.HpFloor!=0 && !BattlingRules.HpAbove(fighter.Hp,fighter.MaxHp,0x50) && (fighter.Flags&F.PlayerTwo)!=0) fighter.Hp=(short)(fighter.MaxHp*0x50/256);
        if (fighter.Hp<0) fighter.Hp=0;
        if (fighter.ShownHp!=fighter.Hp)
        {
            byte bar=(byte)(((fighter.Hp<<7)+fighter.MaxHp-1)/fighter.MaxHp);
            fighter.ShownHp=fighter.Hp;
            fighter.PreviousHpBar=fighter.HpBar;
            fighter.HpBar=bar==1?(byte)2:bar;
            fighter.HpBarFlash=0xf0;
        }
        fighter.OverheatDamage=0; fighter.DamageTaken=0;
        if (match.GameKind==4 || fighter.Hp!=0 || match.GameKind==6 || (fighter.Flags&F.KnockedOut)!=0) return;
        fighter.Animation=BattlingAnimation.KnockOut; fighter.StartedAnimation=BattlingAnimation.Restart;
        fighter.Locomotion=BattlingLocomotion.KnockedOut; fighter.Action=BattlingAction.Free;
        fighter.Flags|=F.AnimationRestart|F.LeaveAnimation;
        fighter.Velocity.Y=unchecked(fighter.Velocity.Y-0x50);
        int pushX=BattlingMath.Sin(match.Bearing)>>9, pushZ=BattlingMath.Cos(match.Bearing)>>9;
        if ((fighter.Flags&F.PlayerTwo)!=0) { fighter.Impulse.X=unchecked(fighter.Impulse.X-pushX); fighter.Impulse.Z=unchecked(fighter.Impulse.Z-pushZ); }
        else { fighter.Impulse.X=unchecked(fighter.Impulse.X+pushX); fighter.Impulse.Z=unchecked(fighter.Impulse.Z+pushZ); }
        fighter.Flags|=F.KnockedOut;
        Rumble(match,fighter,0x14);
        fighter.PendingReaction=0;
    }

    /// <summary>80077584(fighter, angle, shift, lift): knock-back. The impulse gains sine and cosine of the
    /// angle shifted right; the vertical velocity loses the lift unless it is already below -0x8b, and is then
    /// floored at -0x82.</summary>
    public static void Knock(BattlingFighter fighter, int angle, int shift, int lift)
    {
        fighter.Impulse.X=unchecked(fighter.Impulse.X+(BattlingMath.Sin(angle)>>shift));
        fighter.Impulse.Z=unchecked(fighter.Impulse.Z+(BattlingMath.Cos(angle)>>shift));
        if (fighter.Velocity.Y>=-0x8b) fighter.Velocity.Y=unchecked(fighter.Velocity.Y-lift);
        if (fighter.Velocity.Y<-0x82) fighter.Velocity.Y=-0x82;
    }

    /// <summary>8007762c(fighter, angle, shift, lift): knock-down. Animation 8, 60 ticks down, stagger counter
    /// and load 0x28, locomotion 4, action free, the touched-down mark and the leave request cleared, then the
    /// knock-back. The rebalanced program clears the load instead (80077650).</summary>
    public static void KnockDown(BattlingFighter fighter, int angle, int shift, int lift, bool rebalanced=false)
    {
        fighter.Animation=BattlingAnimation.KnockDown; fighter.StartedAnimation=BattlingAnimation.Restart;
        fighter.DownTimer=0x3c; fighter.StaggerLoad=rebalanced?(short)0:(short)0x28; fighter.Stagger=0x28;
        fighter.Locomotion=BattlingLocomotion.Down; fighter.Action=BattlingAction.Free;
        fighter.Flags=(fighter.Flags|F.AnimationRestart)&~F.LeaveAnimation;
        fighter.Marks&=~M.TouchedDown;
        Knock(fighter,angle,shift,lift);
    }

    // The flinch animations 80077824..800778c4: a repeat of the same height plays 7 and rests the field.
    static void Flinch(BattlingFighter fighter, F height, byte animation)
    {
        bool repeat=(fighter.Flags&F.FlinchMask)==height;
        fighter.Animation=repeat?BattlingAnimation.FlinchRepeat:animation; fighter.StartedAnimation=BattlingAnimation.Restart;
        fighter.Flags=(fighter.Flags|F.AnimationRestart)&~F.FlinchMask;
        if (!repeat) fighter.Flags|=height;
    }

    /// <summary>80077770: reaction to the hit pending in +0x100 (kind + 1). The chain count rises.
    /// <para>While the down timer runs, a lying fighter (animation 9) only gets up (0xc, rumble 4); any other
    /// goes on to the knock-back below without a flinch. A guarding fighter only rumbles (2). Otherwise it
    /// flinches: a hit above the lower third of the body axis (hit Y less than top Y + 2 * (bottom Y - top Y)
    /// / 3) plays 6, a lower one 5, and a repeat of the same height 7.</para>
    /// <para>The push angle is ratan2 of the fighter minus the hit position, turned by 0x800 when the fighter
    /// is nearer to the opponent than the hit position is. Kind 2: animation 6, knock-back shift 12 lift 0x64.
    /// Kind 3: knock-down shift 11 lift 0x80. Any other: with a stagger load of 0x26 or four chained hits a
    /// knock-down shift 10 lift 0xa0 (rumble 0xf, stagger counter and load cleared), else a knock-back shift
    /// 10 with lift 0 for kind 1 and 0x1e otherwise. Rumble 4 unless stated.</para></summary>
    public static void HitReaction(BattlingFighter fighter, BattlingMatchState match)
    {
        int strength=4;
        fighter.ChainHits++;
        if (fighter.DownTimer!=0)
        {
            if (fighter.Animation==BattlingAnimation.Lying)
            {
                fighter.Animation=BattlingAnimation.GetUp; fighter.StartedAnimation=BattlingAnimation.Restart;
                fighter.Flags|=F.AnimationRestart;
                Rumble(match,fighter,strength);
                return;
            }
        }
        else
        {
            if ((fighter.Flags&F.Guarding)!=0) { Rumble(match,fighter,2); return; }
            int third=unchecked(unchecked(fighter.BodyBottom.Y-fighter.BodyTop.Y<<1)/3+fighter.BodyTop.Y);
            if (fighter.HitPosition.Y<third) Flinch(fighter,F.FlinchHigh,BattlingAnimation.FlinchHigh);
            else Flinch(fighter,F.FlinchLow,BattlingAnimation.FlinchLow);
        }
        int angle=match.Tables.Arctangent.Atan2(unchecked(fighter.Position.X-fighter.HitPosition.X),unchecked(fighter.Position.Z-fighter.HitPosition.Z));
        BattlingFighter opponent=fighter.Opponent;
        if (BattlingMath.DistanceXZ(in fighter.Position,in opponent.Position)<BattlingMath.DistanceXZ(in fighter.HitPosition,in opponent.Position)) angle+=0x800;
        int kind=unchecked(fighter.PendingReaction-1)&7;
        if (match.Tables.Rebalanced) { strength=RebalancedReaction(fighter,kind,angle); Rumble(match,fighter,strength); return; }
        if (kind==2)
        {
            fighter.Animation=BattlingAnimation.FlinchHigh; fighter.StartedAnimation=BattlingAnimation.Restart;
            fighter.Flags|=F.AnimationRestart;
            Knock(fighter,angle,12,0x64);
        }
        else if (kind==3) KnockDown(fighter,angle,11,0x80);
        else if (fighter.StaggerLoad>=0x26 || fighter.ChainHits>=4)
        {
            KnockDown(fighter,angle,10,0xa0);
            strength=0xf;
            fighter.Stagger=0; fighter.StaggerLoad=0;
        }
        else Knock(fighter,angle,10,kind==1?0:0x1e);
        Rumble(match,fighter,strength);
    }

    /// <summary>The rebalanced 80077918..800779fc: the attacker's rule byte +0x1f is the stagger load that knocks down
    /// (the load must stay below it). Kind 3, or kind 2 at the load: knock-down 11 lift 0x80. Kind 2: animation 6,
    /// knock-back 12 lift 0x64. Others: at the load, or four chained hits (five after a melee hit, whose mark this
    /// clears), knock-down 10 lift 0xa0 with rumble 0xf, the chain count's and the counter's low bytes cleared; else a
    /// knock-back 10 with lift 0 for kind 1 and 0x1e otherwise. Returns the rumble.</summary>
    static int RebalancedReaction(BattlingFighter fighter, int kind, int angle)
    {
        bool below=fighter.StaggerLoad<fighter.Opponent.Gear.KnockDownLoad;
        if (kind==3 || kind==2 && !below) { KnockDown(fighter,angle,11,0x80,true); return 4; }
        if (kind==2)
        {
            fighter.Animation=BattlingAnimation.FlinchHigh; fighter.StartedAnimation=BattlingAnimation.Restart;
            fighter.Flags|=F.AnimationRestart;
            Knock(fighter,angle,12,0x64);
            return 4;
        }
        if (below)
        {
            int limit=fighter.MeleeHit!=0?5:4; fighter.MeleeHit=0;
            if ((fighter.ChainHits&0xff)<limit) { Knock(fighter,angle,10,kind==1?0:0x1e); return 4; }
        }
        KnockDown(fighter,angle,10,0xa0,true);
        fighter.ChainHits=(short)(fighter.ChainHits&~0xff); fighter.Stagger&=~0xff;
        return 0xf;
    }

    // The lunge of an attack and the skid of a quick step, shared by the standing and moving states.
    static void ActionMotion(BattlingFighter fighter, bool lunge)
    {
        if (fighter.Action==BattlingAction.Attacking) { if (lunge) fighter.LungeSpeed=unchecked(fighter.LungeSpeed+0x40); }
        else if (fighter.Action==BattlingAction.QuickStep) fighter.Flags|=F.Skid;
    }

    /// <summary>80077a9c: commands and state, once per tick.
    /// <para>A knocked-out fighter does nothing; a pending hit runs the reaction 80077770 and nothing else; a
    /// staggered fighter only has its queue emptied. Otherwise the re-aim flag clears, a running attack lock
    /// empties the queue, and a finished animation frees any action but the quick step.</para>
    /// <para>A free fighter that is not down pops one command. None (an empty queue): the queue is emptied,
    /// which resets the combo state. Attack A / B (not while locked): the combo state follows the tree; in the
    /// air nothing more happens; a move the Gear has starts animation 0x12 + n with the re-aim flag, action
    /// attacking, its damage from the rule record, and a lunge if the entry says so; a move it lacks locks
    /// attacks for 15 ticks and empties the queue. Shot (not while locked, with shot power, never Gear 0x29):
    /// animation 3, or 4 in the air, action attacking, re-aim, and the same lunge. Jump: ends the routine while
    /// the down timer runs; on the ground effect 9 at the body top, 0x8c upward, airborne, Gear sound 0xa
    /// stopped and started. Quick step: animation 0xf, Gear sound 0xe, 6 ticks, action quick step.</para>
    /// <para>Then the walk rate and the guarding flag clear and the locomotion state decides. Standing: no
    /// move direction; free and guard asked: animation 0x11 and the guard count steps 0, 1, 2, the guarding
    /// flag being set from the tick it is found at 2; free otherwise: animation 0. Moving: walk rate =
    /// magnitude * animation speed / 4096; free: animation 1; on surface class 1 without Gear class bit 2 the
    /// boost request is dropped. Both: a lunging attack adds 0x40 lunge speed, a quick step sets the skid flag,
    /// and the turn offset steps toward the move direction by 0x100 (8008b650). Airborne: free plays animation
    /// 2, and without the moving bit magnitude, lunge speed and direction are zeroed. Down: no magnitude.</para>
    /// <para>Ground speed = magnitude * move speed * animation speed >> 16. Without a boost request the
    /// refused mark clears. With one, a free fighter not refused, faster than 0x30 and not airborne pays 0x20
    /// heat (kind 2): paid doubles ground speed and walk rate, refused drops the request and sets the mark;
    /// either way a camera divisor above 1 becomes 1. The request is dropped at the end when standing or
    /// refused.</para></summary>
    public static void Commands(BattlingFighter fighter, BattlingMatchState match)
    {
        if (fighter.Locomotion==BattlingLocomotion.KnockedOut) return;
        if (fighter.PendingReaction!=0) { HitReaction(fighter,match); return; }
        if (fighter.Stagger!=0) { fighter.ClearQueue(); return; }
        bool lunge=false;
        fighter.Flags&=~F.Reaim;
        if (fighter.ComboLock!=0) fighter.ClearQueue();
        if ((fighter.Flags&F.AnimationFinished)!=0 && fighter.Action!=BattlingAction.QuickStep) fighter.Action=BattlingAction.Free;
        if (fighter.Action==BattlingAction.Free && fighter.Locomotion!=BattlingLocomotion.Down)
        {
            BattlingGearRules gear=fighter.Gear;
            byte command=fighter.Pop();
            switch (command)
            {
                case BattlingCommand.None:
                    fighter.ClearQueue();
                    break;
                case BattlingCommand.AttackA:
                case BattlingCommand.AttackB:
                    if (fighter.ComboLock!=0) break;
                    byte state=match.Tables.NextCombo(fighter.ComboState,command==BattlingCommand.AttackA);
                    fighter.ComboState=state;
                    if ((fighter.Locomotion&BattlingLocomotion.Airborne)!=0) break;
                    ref readonly BattlingComboEntry entry=ref gear.Combos[state];
                    // The rebalanced 80077c78 leaves no lock-out after a move the Gear lacks.
                    if (entry.Attack==0) { fighter.ComboLock=match.Tables.Rebalanced?(short)0:(short)15; fighter.ClearQueue(); break; }
                    fighter.Animation=(byte)(entry.Attack+BattlingAnimation.FirstAttack); fighter.StartedAnimation=BattlingAnimation.Restart;
                    fighter.Flags|=F.AnimationRestart|F.Reaim;
                    if (entry.Lunge!=0) lunge=true;
                    fighter.Action=BattlingAction.Attacking;
                    fighter.ComboEntry=(sbyte)state;
                    fighter.AttackDamage=MoveDamage(gear,state,match);
                    break;
                case BattlingCommand.Shot:
                    if (fighter.ComboLock!=0 || gear.ShotPower==0 || gear.Id==0x29) break;
                    fighter.Animation=(fighter.Locomotion&BattlingLocomotion.Airborne)!=0?BattlingAnimation.ShotAir:BattlingAnimation.ShotGround;
                    fighter.StartedAnimation=BattlingAnimation.Restart;
                    fighter.Flags|=F.AnimationRestart|F.Reaim;
                    lunge=true;
                    fighter.Action=BattlingAction.Attacking;
                    break;
                case BattlingCommand.Jump:
                    if (fighter.DownTimer!=0) return;
                    if ((fighter.Locomotion&BattlingLocomotion.Airborne)!=0) break;
                    Effect(match,fighter,BattlingAnchor.BodyTop,9);
                    fighter.Velocity.Y=unchecked(fighter.Velocity.Y-0x8c);
                    fighter.Locomotion|=BattlingLocomotion.Airborne;
                    StopGearSound(match,fighter,0xa);
                    GearSound(match,fighter,0xa,BattlingAnchor.BodyTop,2);
                    break;
                case BattlingCommand.QuickStep:
                    fighter.Animation=BattlingAnimation.QuickStep; fighter.StartedAnimation=BattlingAnimation.Restart;
                    fighter.Flags|=F.AnimationRestart;
                    GearSound(match,fighter,0xe,BattlingAnchor.Position,2);
                    fighter.StepTimer=6;
                    fighter.Action=BattlingAction.QuickStep;
                    break;
            }
        }
        fighter.WalkRate=0;
        fighter.Flags&=~F.Guarding;
        switch (fighter.Locomotion)
        {
            case 0:
                fighter.MoveDirection=0;
                if (fighter.Action==BattlingAction.Free)
                {
                    if ((fighter.Flags&F.GuardRequested)!=0)
                    {
                        fighter.Animation=BattlingAnimation.Guard;
                        uint count=(uint)fighter.Flags>>3&7;
                        if (count==2) fighter.Flags|=F.Guarding;
                        else fighter.Flags=fighter.Flags&~F.GuardCountMask|(F)((count+1&7)<<3);
                    }
                    else fighter.Animation=BattlingAnimation.Stand;
                }
                else ActionMotion(fighter,lunge);
                fighter.TurnOffset=BattlingMath.Approach(fighter.TurnOffset,fighter.MoveDirection,0x100,ref match.Random);
                break;
            case 1:
                fighter.WalkRate=(byte)(unchecked(fighter.StickMagnitude*fighter.AnimationSpeed)/4096);
                if (fighter.Action==BattlingAction.Free) fighter.Animation=BattlingAnimation.Move;
                else ActionMotion(fighter,lunge);
                fighter.TurnOffset=BattlingMath.Approach(fighter.TurnOffset,fighter.MoveDirection,0x100,ref match.Random);
                if ((fighter.Flags&F.SurfaceMask)==Surface1 && (fighter.Gear.ClassBits&2)==0) fighter.Flags&=~F.BoostRequested;
                break;
            case 2:
                fighter.StickMagnitude=0; fighter.LungeSpeed=0; fighter.MoveDirection=0;
                if (fighter.Action==BattlingAction.Free) fighter.Animation=BattlingAnimation.Air;
                break;
            case 3:
                if (fighter.Action==BattlingAction.Free) fighter.Animation=BattlingAnimation.Air;
                break;
            case 4:
                fighter.StickMagnitude=0;
                break;
        }
        // The rebalanced 80078004 scales by the Gear's speed factor (rule +0) in place of the tick's animation speed.
        int scale=match.Tables.Rebalanced?fighter.SpeedFactor:fighter.AnimationSpeed;
        fighter.GroundSpeed=unchecked(unchecked(fighter.StickMagnitude*fighter.MoveSpeed)*scale)>>16;
        if ((fighter.Flags&F.BoostRequested)==0) fighter.Marks&=~M.BoostRefused;
        else if (fighter.Action==BattlingAction.Free && (fighter.Marks&M.BoostRefused)==0 && fighter.GroundSpeed>0x30 && fighter.Locomotion!=2 && fighter.Locomotion!=3)
        {
            if (PayHeat(fighter,match,match.Tables.Rebalanced?fighter.BoostHeat:0x20,2)) { fighter.GroundSpeed=unchecked(fighter.GroundSpeed<<1); fighter.WalkRate=(byte)(fighter.WalkRate<<1); }
            else { fighter.Flags&=~F.BoostRequested; fighter.Marks|=M.BoostRefused; }
            if (match.CameraDivisor>=2) match.CameraDivisor=1;
        }
        if (fighter.Locomotion==0 || (fighter.Marks&M.BoostRefused)!=0) fighter.Flags&=~F.BoostRequested;
    }

    // 80078220..80078244: with a turn offset the base facing snaps to the bearing, else it steps toward it.
    static void FaceOpponent(BattlingFighter fighter, BattlingMatchState match, int bearing)
    {
        fighter.BaseFacing=fighter.TurnOffset!=0?bearing:BattlingMath.Approach(fighter.BaseFacing,bearing,0x100,ref match.Random);
    }

    /// <summary>80078194: builds the velocity of the tick.
    /// <para>Position and body top are saved as the previous ones (four words each). The bearing is the match
    /// bearing, plus 0x800 for player 2. Standing, the base facing turns to the bearing and a camera divisor
    /// above 4 becomes 4; moving, it turns only beyond a distance of 0x100 and a divisor above 2 becomes 2.</para>
    /// <para>Quick step: facing and base facing are the bearing, turn offset, ground speed and ramps are
    /// zeroed, and the speed of the tick is -(step timer * 80) / 3. Otherwise facing = base facing + turn
    /// offset and the speed is the ground speed. Attacking: the attack facing is latched to the bearing while
    /// the re-aim flag is set or the fighter is airborne, the facing is the latched one, the stick is held and
    /// the skid flag cleared; otherwise the stick is released.</para>
    /// <para>On the ground X and Z velocity are -(sine, cosine of base facing + turn offset) * speed >> 12; in
    /// the air they are kept and the skid flag clears. Gravity adds 10. A lunge speed, while Y equals the
    /// ground height, decays by 160/256 and adds -(sine, cosine of the bearing) * it >> 12 on X and Z and the
    /// stored lunge Y. With the tether on and the fighters more than 0x280 apart, a 48th of the offset to the
    /// opponent is added. On the ground the impulse X and Z are multiplied by the surface friction over 256
    /// (class 0: 0xff, 2: 0x80, 1 and 3: 0; knocked down: 0xff); the impulse is then added.</para></summary>
    public static void Velocity(BattlingFighter fighter, BattlingMatchState match)
    {
        fighter.PreviousPosition=fighter.Position; fighter.PreviousPositionW=fighter.PositionW;
        fighter.PreviousBodyTop=fighter.BodyTop; fighter.PreviousBodyTopW=fighter.BodyTopW;
        int speed=fighter.GroundSpeed;
        int bearing=(fighter.Flags&F.PlayerTwo)!=0?unchecked(match.Bearing+0x800):match.Bearing;
        if (fighter.Locomotion==0)
        {
            FaceOpponent(fighter,match,bearing);
            if (match.CameraDivisor>=5) match.CameraDivisor=4;
        }
        else if (fighter.Locomotion==1)
        {
            if (match.DistanceXZ>0x100) FaceOpponent(fighter,match,bearing);
            if (match.CameraDivisor>=3) match.CameraDivisor=2;
        }
        if (fighter.Action==BattlingAction.QuickStep)
        {
            speed=-(fighter.StepTimer*80)/3;
            fighter.Facing=bearing; fighter.BaseFacing=bearing;
            fighter.TurnOffset=0; fighter.GroundSpeed=0;
            fighter.RampDown=0; fighter.RampUp=0; fighter.RampLeft=0; fighter.RampRight=0;
        }
        else fighter.Facing=unchecked(fighter.BaseFacing+fighter.TurnOffset);
        if (fighter.Action==BattlingAction.Attacking)
        {
            if ((fighter.Flags&F.Reaim)!=0 || (fighter.Locomotion&BattlingLocomotion.Airborne)!=0) fighter.AttackFacing=(short)bearing;
            fighter.Flags=(fighter.Flags|F.StickHeld)&~F.Skid;
            fighter.Facing=fighter.AttackFacing;
        }
        else fighter.Flags&=~F.StickHeld;
        if ((fighter.Flags&F.OnGround)!=0)
        {
            int heading=unchecked(fighter.BaseFacing+fighter.TurnOffset);
            fighter.Velocity.X=unchecked(-(BattlingMath.Sin(heading)*speed))>>12;
            fighter.Velocity.Z=unchecked(-(BattlingMath.Cos(heading)*speed))>>12;
        }
        else fighter.Flags&=~F.Skid;
        fighter.Velocity.Y=unchecked(fighter.Velocity.Y+10);
        if (fighter.LungeSpeed!=0 && fighter.Position.Y==fighter.GroundHeight)
        {
            fighter.LungeSpeed=unchecked(fighter.LungeSpeed*160)/256;
            fighter.Lunge.X=unchecked(-(BattlingMath.Sin(bearing)*fighter.LungeSpeed))>>12;
            fighter.Lunge.Z=unchecked(-(BattlingMath.Cos(bearing)*fighter.LungeSpeed))>>12;
            fighter.Velocity.X=unchecked(fighter.Velocity.X+fighter.Lunge.X);
            fighter.Velocity.Y=unchecked(fighter.Velocity.Y+fighter.Lunge.Y);
            fighter.Velocity.Z=unchecked(fighter.Velocity.Z+fighter.Lunge.Z);
        }
        if (match.Distance>0x280 && match.Tether!=0)
        {
            BattlingFighter opponent=fighter.Opponent;
            fighter.Velocity.X=unchecked(fighter.Velocity.X+unchecked(opponent.Position.X-fighter.Position.X)/48);
            fighter.Velocity.Y=unchecked(fighter.Velocity.Y+unchecked(opponent.Position.Y-fighter.Position.Y)/48);
            fighter.Velocity.Z=unchecked(fighter.Velocity.Z+unchecked(opponent.Position.Z-fighter.Position.Z)/48);
        }
        if ((fighter.Flags&F.OnGround)!=0)
        {
            int friction=((uint)fighter.Flags>>29&3) switch { 0=>0xff, 2=>0x80, _=>0 };
            if (fighter.Locomotion==BattlingLocomotion.Down) friction=0xff;
            fighter.Impulse.X=unchecked(fighter.Impulse.X*friction)/256;
            fighter.Impulse.Z=unchecked(fighter.Impulse.Z*friction)/256;
        }
        fighter.Velocity.X=unchecked(fighter.Velocity.X+fighter.Impulse.X);
        fighter.Velocity.Y=unchecked(fighter.Velocity.Y+fighter.Impulse.Y);
        fighter.Velocity.Z=unchecked(fighter.Velocity.Z+fighter.Impulse.Z);
    }

    /// <summary>80078d20: ground, arena wall, landing and the move.
    /// <para>The ground height is the terrain height under the position with the class adjustment (80082488
    /// flag 1); the cell's surface class goes to flag bits 29..30 and class 3 sets the surface timer to 15. The
    /// velocity is kept inside the arena circle of radius 0x3e80 (800828f8; the stack word that routine reads
    /// without writing is the height query's plane Y, as retail leaves it).</para>
    /// <para>If position Y plus velocity Y lies below the ground (greater than its height) the fighter is on
    /// the ground: a knocked-down fighter plays Gear sound 0xd and rumble 6 on its first touch, and bounces
    /// with a third of a fall of 0x40 or more, upward; anything else stops falling; Y becomes the ground
    /// height. Then the velocity is added to the position.</para></summary>
    public static void Ground(BattlingFighter fighter, BattlingMatchState match)
    {
        BattlingTerrain terrain=match.Terrain;
        fighter.GroundHeight=terrain.Height(in fighter.Position,true,out int planeY);
        match.PreviousGroundPlaneY=match.GroundPlaneY; match.GroundPlaneY=planeY; match.StaleWord=planeY;
        int surface=terrain.SurfaceClass(fighter.Position.X,fighter.Position.Z);
        fighter.Flags=fighter.Flags&~F.SurfaceMask|(F)((uint)surface<<29);
        if (surface==3) fighter.SurfaceTimer=15;
        BattlingTerrain.WallSlide(in fighter.Position,ref fighter.Velocity,BattlingTerrain.FighterRadius,planeY);
        fighter.Flags&=~F.OnGround;
        if (fighter.GroundHeight<unchecked(fighter.Position.Y+fighter.Velocity.Y))
        {
            fighter.Flags|=F.OnGround;
            if (fighter.Locomotion==BattlingLocomotion.Down)
            {
                if ((fighter.Marks&M.TouchedDown)==0)
                {
                    GearSound(match,fighter,0xd,BattlingAnchor.Position,2);
                    Rumble(match,fighter,6);
                }
                fighter.Marks|=M.TouchedDown;
                fighter.Velocity.Y=fighter.Velocity.Y>=0x40?unchecked(-fighter.Velocity.Y)/3:0;
            }
            else fighter.Velocity.Y=0;
            fighter.Position.Y=fighter.GroundHeight;
        }
        fighter.Position.X=unchecked(fighter.Position.X+fighter.Velocity.X);
        fighter.Position.Y=unchecked(fighter.Position.Y+fighter.Velocity.Y);
        fighter.Position.Z=unchecked(fighter.Position.Z+fighter.Velocity.Z);
    }

    static int Sign(int value)=>value<0?-1:value>0?1:0;

    /// <summary>80078704(lineStart, lineEnd, fighter, out point): which of the fighter's two body axis points
    /// the push uses, on X and Z. The side of the line is taken for the previous position, the bottom point and
    /// the top point (32-bit products). Result 1: only the bottom lies across the line from the previous
    /// position, and is chosen; 2: only the top, chosen; 0: both across, the bottom if the top is nearer to
    /// lineStart, else the top; 3: neither across, the bottom if it is nearer to lineStart, else the top.
    /// Returns the result and whether the bottom point was chosen.</summary>
    public static int SelectPushPoint(in BattlingVector lineStart, in BattlingVector lineEnd, BattlingFighter fighter, out bool bottom)
    {
        int alongZ=unchecked(lineStart.Z-lineEnd.Z), alongX=unchecked(lineEnd.X-lineStart.X);
        int offset=unchecked(lineStart.X*lineEnd.Z-lineEnd.X*lineStart.Z);
        int previous=Sign(unchecked(alongZ*fighter.PreviousPosition.X+alongX*fighter.PreviousPosition.Z+offset));
        bool bottomAcross=Sign(unchecked(alongZ*fighter.BodyBottom.X+alongX*fighter.BodyBottom.Z+offset))*previous<0;
        bool topAcross=Sign(unchecked(alongZ*fighter.BodyTop.X+alongX*fighter.BodyTop.Z+offset))*previous<0;
        if (bottomAcross!=topAcross) { bottom=bottomAcross; return bottomAcross?1:2; }
        int bottomReach=BattlingMath.DistanceXZ(in fighter.BodyBottom,in lineStart), topReach=BattlingMath.DistanceXZ(in fighter.BodyTop,in lineStart);
        if (bottomAcross) { bottom=topReach<bottomReach; return 0; }
        bottom=bottomReach<topReach;
        return 3;
    }

    /// <summary>80078920(player 1, player 2): pushes overlapping fighters apart, once per tick after both have
    /// moved.
    /// <para>Runs within an X/Z distance of 0x300 when the bodies overlap in height (four strict comparisons
    /// of the bottom and top Y of the two axes, in the retail order). The line is through the midpoint of the
    /// two previous positions, perpendicular to their connection; 80078704 picks one axis point per fighter,
    /// which is carried along by the fighter's move of this tick. If the two points are closer on X and Z than
    /// the sum of the body radii, the depth is that sum plus their distance when player 2's point is nearer to
    /// player 1's previous position than player 1's own point is, else the sum minus the distance.</para>
    /// <para>The push runs along ratan2 of player 1's previous position minus player 2's and is shared by the
    /// X/Z speeds (80088754; one each when both are 0): player 1 moves by (sine, cosine) * (player 2's speed *
    /// depth * 256 / both speeds) >> 20, player 2 by the negative with player 1's speed.</para></summary>
    public static void Push(BattlingFighter first, BattlingFighter second, BattlingMatchState match)
    {
        if (match.DistanceXZ>0x300) return;
        int firstTop=first.BodyTop.Y, firstBottom=first.BodyBottom.Y, secondTop=second.BodyTop.Y, secondBottom=second.BodyBottom.Y;
        if (!(firstTop<secondBottom && secondTop<firstTop)
            && !(secondBottom<firstBottom && firstBottom<secondTop)
            && !(secondTop<firstBottom && firstTop<secondTop)
            && !(firstBottom<secondBottom && secondBottom<firstTop)) return;
        BattlingVector middle=default, across=default;
        middle.X=unchecked(first.PreviousPosition.X+second.PreviousPosition.X)/2;
        middle.Z=unchecked(first.PreviousPosition.Z+second.PreviousPosition.Z)/2;
        across.Z=unchecked(second.PreviousPosition.X-first.PreviousPosition.X+middle.Z);
        across.X=unchecked(first.PreviousPosition.Z-second.PreviousPosition.Z+middle.X);
        SelectPushPoint(in middle,in across,first,out bool firstLow);
        SelectPushPoint(in middle,in across,second,out bool secondLow);
        BattlingVector firstPoint=firstLow?first.BodyBottom:first.BodyTop, secondPoint=secondLow?second.BodyBottom:second.BodyTop;
        firstPoint.X=unchecked(firstPoint.X-first.PreviousPosition.X+first.Position.X); firstPoint.Z=unchecked(firstPoint.Z-first.PreviousPosition.Z+first.Position.Z);
        secondPoint.X=unchecked(secondPoint.X-second.PreviousPosition.X+second.Position.X); secondPoint.Z=unchecked(secondPoint.Z-second.PreviousPosition.Z+second.Position.Z);
        int gap=BattlingMath.DistanceXZ(in firstPoint,in secondPoint), radii=first.Gear.BodyRadius+second.Gear.BodyRadius;
        if (gap>=radii) return;
        int depth=BattlingMath.DistanceXZ(in first.PreviousPosition,in secondPoint)<BattlingMath.DistanceXZ(in first.PreviousPosition,in firstPoint)?gap+radii:radii-gap;
        int angle=match.Tables.Arctangent.Atan2(unchecked(first.PreviousPosition.X-second.PreviousPosition.X),unchecked(first.PreviousPosition.Z-second.PreviousPosition.Z));
        int firstSpeed=BattlingMath.LengthXZ(in first.Velocity), secondSpeed=BattlingMath.LengthXZ(in second.Velocity), both=firstSpeed+secondSpeed;
        if (both==0) { firstSpeed=1; secondSpeed=1; both=2; }
        int firstShare=unchecked(firstSpeed*depth<<8)/both, secondShare=unchecked(secondSpeed*depth<<8)/both;
        int sine=BattlingMath.Sin(angle), cosine=BattlingMath.Cos(angle);
        first.Position.X=unchecked(first.Position.X+(unchecked(sine*secondShare)>>20));
        first.Position.Z=unchecked(first.Position.Z+(unchecked(cosine*secondShare)>>20));
        second.Position.X=unchecked(second.Position.X-(unchecked(sine*firstShare)>>20));
        second.Position.Z=unchecked(second.Position.Z-(unchecked(cosine*firstShare)>>20));
    }
}
