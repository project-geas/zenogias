// SPDX-License-Identifier: AGPL-3.0-only
using System;
using F=Xeno.Battling.BattlingFighterFlags;
using M=Xeno.Battling.BattlingFighterMarks;

namespace Xeno.Battling;

/// <summary>One pad sample the kernel queue hands the fight update (80035cdc): the held and pressed-edge words of
/// both ports. The vblank interrupt queues one sample a vertical blank, so a 30 Hz tick normally sees two.</summary>
public struct BattlingPadSample
{
    public BattlingPad First, Second;
}

/// <summary>The stages of the fight update 80079df0, in retail order.</summary>
public enum BattlingStage
{
    ProjectilesFirst, ProjectilesSecond, Reset, HitsFirst, HitsSecond, Input, Opponents, Pending, Round, TimersFirst, TimersSecond,
    CommandsFirst, CommandsSecond, VelocityFirst, VelocitySecond, GroundSecond, GroundFirst, Push, Model, AnimationFirst, AnimationSecond, Replay,
    BodyFirst, BodySecond, EventsFirst, EventsSecond,
}

/// <summary>
/// The Battling match owner: both fighter records, their models, the match globals and the round state, updated in
/// place at the program's fixed 30 Hz. A frame is the main loop's: the frame counter 800928e8 counts, the fight update
/// 80079df0 runs, then (program state 1) the fight camera 800796b8, then the draw's hierarchy traversal 8008a7e0 of
/// both models.
/// </summary>
public sealed partial class BattlingMatch
{
    public readonly BattlingContent Content;
    public readonly BattlingMatchState State;
    public readonly BattlingFighter First, Second;
    public readonly BattlingCamera Camera=new();
    /// <summary>Round-state globals: [8009263c] countdown, [80092638] round decided, [80092640] ticks since,
    /// [80092890] outcome (0 player 1 won, 1 player 2 won, 2 draw), [8009294c] round ticks, [80092918] draws,
    /// [80092944] match clock, [80092950] rounds started.</summary>
    public int Countdown, Decided, DecidedTicks, Outcome, RoundTicks, Draws, MatchClock, RoundNumber;
    /// <summary>s16 [8009881e] and [80097102]: round wins of player 1 and 2.</summary>
    public short FirstWins, SecondWins;
    /// <summary>u8 [80050622]: the result byte field fe c0 reads (80075060).</summary>
    public byte Result;
    /// <summary>u8 [800928fc]: set when player 1 lost to a human second player (80075400).</summary>
    public byte HumanWinner;
    /// <summary>u8 [80099d9d], [80099d9e]: the fighters driven by the computer opponent; u8 [80099d9f] the round wins
    /// that decide the bout; u8 [80099d98] the computer level.</summary>
    public byte FirstComputer, Rounds, Level;
    /// <summary>u8 [80099d9e]: player 2 computer-driven. One byte: the practice step (8008f280) and the computer opponent's
    /// globals (BattlingComputer) write the same word the fight update copies into player 2's flags.</summary>
    public byte SecondComputer { get=>Computer.SecondComputer; set=>Computer.SecondComputer=value; }
    /// <summary>Program state [80092794]: 1 fight, 2 between rounds, 3 leave, 6 result table.</summary>
    public int Program=1;
    /// <summary>The computer opponent's shared globals and the two blocks (80096f30, 80096f64).</summary>
    public readonly BattlingComputer Computer;
    public readonly BattlingOpponentState[] Opponents;
    /// <summary>The stack word the camera's wall routine reads unwritten (see BattlingTerrain.WallSlide). The fight update
    /// and the camera run from the same frame (80085bd0), so the word is the last write at that depth during the update:
    /// the plane store of player 1's ground query (80078d20 -> 80082488), or later the save of the event walker's frame
    /// register in 800740e4 (800740f8) when a hit record ran. State.StaleWord keeps it; the lockstep oracle checks it
    /// every frame (presentation stubbed). UpdateCamera takes it unless a test sets UseRecordFrame false.</summary>
    public int CameraStaleY;
    /// <summary>The event sequence 80072170 the fight update runs after the push (8007a184) while the event runs; the
    /// mode owner binds its script machine here.</summary>
    public Action? Sequence;
    /// <summary>The pause test 80079f50..8007a044 the input stage runs before each pad sample's input, with that sample's
    /// pressed words of both ports; the mode owner binds its menu (80080c48) here.</summary>
    public Action<ushort,ushort>? PauseTest;
    public bool UseRecordFrame=true;

    public BattlingMatch(BattlingContent content, BattlingTerrain terrain, int firstGear, int secondGear, uint seed)
    {
        Content=content??throw new ArgumentNullException(nameof(content));
        if ((uint)firstGear>=(uint)content.Gears.Length || (uint)secondGear>=(uint)content.Gears.Length) throw new ArgumentOutOfRangeException(nameof(firstGear));
        State=new BattlingMatchState(content.Tables,terrain) { Random=new BattlingRandom(seed),MotionSpeed=0x100,GameKind=1,ProgramState=1,AnimationTypes=(BattlingAnimationType[])content.AnimationTypes.Clone() };
        First=Setup(0,content.Gears[firstGear]); Second=Setup(1,content.Gears[secondGear]);
        First.Opponent=Second; Second.Opponent=First;
        Computer=new BattlingComputer(content.ComputerSequences);
        Opponents=[new BattlingOpponentState(Computer),new BattlingOpponentState(Computer)];
    }

    /// <summary>80084c88(record, Gear file, player): the record links its Gear data and model; player 2 is flagged
    /// (80084ccc). The rest of the record is the round reset's.</summary>
    static BattlingFighter Setup(byte index, BattlingGearData gear)
    {
        var fighter=new BattlingFighter(index,gear.Rules) { Body=new BattlingBody(gear) };
        if (index==1) fighter.Flags|=F.PlayerTwo;
        return fighter;
    }

    /// <summary>
    /// 80078f00: the round reset of one record: position, velocity and impulse zero, the root scale from the
    /// parameter block, ramps 0x10/0x10, HP 300 of 300, shot heat 0x480, bars, timers and counters cleared, the 8
    /// projectiles and 16 volumes freed, the queue cleared, animation 0 forced to restart with a short blend, the
    /// control angle = base + 0x800, move and animation speeds from the parameter block, the rest combo entry (its
    /// trail byte 1) and the read-out reset. Fields with no reader in the program (+0xa8, +0xf4, +0x15d8..,
    /// +0x15f6, +0x15f8, the shadow primitives of 80087ab0) are not kept; the computer opponent's block is reset by
    /// its owner.
    /// </summary>
    public void ResetFighter(BattlingFighter fighter)
    {
        var gear=fighter.Body.Gear;
        fighter.Position=default; fighter.Velocity=default; fighter.Impulse=default;
        fighter.Body.ResetScale();
        if (State.Tables.Rebalanced)
        {
            // The rebalanced 80078f5c..80078fc8: 80077c50 loads the ramps, speed factor and boost heat from the rule
            // record, HP is its +2 and the shot heat its +0x1e times 8; the bar halfword store leaves the previous value 0.
            var rules=fighter.Gear;
            fighter.RampRise=rules.RampRise; fighter.RampFall=rules.RampFall; fighter.SpeedFactor=rules.PowerPercent; fighter.BoostHeat=rules.BoostHeat;
            fighter.Hp=fighter.ShownHp=fighter.MaxHp=(short)rules.Hp; fighter.ShotHeat=(short)(rules.ShotHeatEighths<<3);
        }
        else
        {
            fighter.RampRise=0x10; fighter.RampFall=0x10;
            fighter.Hp=300; fighter.ShownHp=300; fighter.MaxHp=300; fighter.ShotHeat=0x480;
        }
        fighter.HpBarFlash=0xf0;
        fighter.Facing=0; fighter.Locomotion=0; fighter.Action=0; fighter.Heat=0; fighter.OverheatDamage=0; fighter.OverheatAlarm=0;
        fighter.HpBar=0x7f; fighter.PreviousHpBar=State.Tables.Rebalanced?(byte)0:(byte)0x7f; fighter.DamageTaken=0; fighter.ComboState=0; fighter.Stagger=0; fighter.StaggerLoad=0;
        fighter.HitStun=0; fighter.DownTimer=0;
        for (int index=0;index<BattlingFighter.ProjectileCount;index++) { fighter.Projectiles[index].Active=0; fighter.Projectiles[index].Life=0; }
        for (int index=0;index<BattlingFighter.VolumeCount;index++) fighter.Volumes[index].State=0;
        fighter.ClearQueue();
        fighter.StartedAnimation=0xff; fighter.Animation=0; fighter.StepTimer=0;
        fighter.Flags=fighter.Flags&~F.AnimationRestart|F.ShortBlend|F.ControlSide;
        fighter.ControlAngle=(short)(fighter.ControlAngleBase+0x800);
        fighter.Marks&=~(M.PreviousTrailMask|M.TrailMask);
        fighter.Flags&=~F.KnockedOut;
        fighter.MoveSpeed=gear.MoveSpeed;
        fighter.ShotOverheatDamage=0; fighter.BoostOverheatDamage=0; fighter.ShotsFired=0; fighter.AttackPresses=0; fighter.SurfaceTimer=0;
        fighter.Flags&=~(F.Guarding|F.GuardRequested|F.GuardCountMask);
        fighter.BaseAnimationSpeed=gear.AnimationSpeed; fighter.AnimationSpeed=gear.AnimationSpeed;
        fighter.Marks&=~M.TouchedDown;
        fighter.ComboEntry=-1; State.RestTrail=1;
        int player=(fighter.Flags&F.PlayerTwo)!=0?1:0;
        ref var readout=ref State.Readouts[player];
        readout.ComboState=BattlingComboReadout.Rest; readout.StartedName=BattlingComboReadout.Cleared; readout.Damage=0; readout.StartClock=0; readout.LastClock=0;
        Computer.Level=Level;
        BattlingOpponent.Init(fighter,Opponents[player],State);
        fighter.ComboLock=0; fighter.HitsTaken=0;
        fighter.Marks&=~M.BoostRefused;
    }

    /// <summary>
    /// 80079b44 and its caller 80085ae8..80085b40: a new round. Control angle bases 0x400 / -0x400, both records
    /// reset, the camera init 800831c8 (three draws of the generator), camera side 1 and -1, the round globals
    /// cleared with the countdown at 0x5a, the result byte cleared, control off, the round counter advanced; then the
    /// start positions (0x3e80, 0, 0x3f80) and (0x4080, 0, 0x3f80). The menu's arena colour cycling (launch byte
    /// non-zero) does not apply to field bouts.
    /// </summary>
    public void StartRound()
    {
        Outcome=2;
        First.ControlAngleBase=0x400; Second.ControlAngleBase=-0x400;
        ResetFighter(First); ResetFighter(Second);
        ref var random=ref State.Random;
        int reach=(random.Next()&0x1fff)+0x800, angle=random.Next()%0x600+0x500;
        Camera.Eye.X=0x4000+(BattlingMath.Sin(angle)*reach>>12); Camera.Eye.Z=0x4000+(BattlingMath.Cos(angle)*reach>>12);
        Camera.Eye.Y=-((random.Next()&0x7ff)+0x400);
        Camera.Divisor=0x40; State.CameraDivisor=0x40;
        State.CameraSide=1; Camera.Mirrored=true; Camera.Side=-1;
        Decided=0; DecidedTicks=0; Outcome=0; Countdown=0x5a; RoundTicks=0; State.HitLightLevel=0;
        Result=0;
        // 80079c10: 800720c4 ends a running event; 80079c2c..80079c44: control off, and the animation type record the event
        // start rewrites (80091144/5) back to type 0 with no next animation.
        State.EventRunning=0; State.ControlEnabled=0;
        State.AnimationTypes[BattlingMatchState.EventAnimation]=new BattlingAnimationType(0,0);
        RoundNumber++;
        First.Position=new(0x3e80,0,0x3f80); Second.Position=new(0x4080,0,0x3f80);
        Program=1; State.ProgramState=1;
    }

    /// <summary>80075060 for the decided round.</summary>
    byte RoundResult(bool firstWon)=>BattlingRules.RoundResult(firstWon,new BattlingRoundTally(First.Hp,First.MaxHp,Second.Hp,Second.MaxHp,First.ShotOverheatDamage,First.BoostOverheatDamage,First.AttackPresses,First.ShotsFired));

    /// <summary>The announcer line the round state printed in the last tick (8007ec54 at cursor (0xa0, 0x64)); null none.</summary>
    public BattlingAnnouncement? Announcement;

    void Announce(BattlingAnnouncement text) { Announcement=text; State.Record(BattlingPresentationKind.Announce,BattlingPresentationEvent.NoFighter,BattlingAnchor.None,(int)text,RoundNumber); }

    /// <summary>
    /// 800751c8: round ticks count; the scripted bout's event may start (StartEvent). Once a
    /// round is decided the announcer holds for 61 ticks and the program moves to the between-rounds state (retail
    /// shows the knock-out replay, state 4, first). Otherwise a knocked-out player 1
    /// with a knocked-out player 2 is a draw, player 1 alone loses (player 2's wins + 1, result 80075060(0)), player 2
    /// alone loses (player 1's wins + 1, result 80075060(1)); control stops. The countdown shows ROUND n, READY,
    /// FIGHT!! and enables control below 0x1e. Last the distance, XZ distance and bearing of the fighters are stored.
    /// </summary>
    public void RoundState()
    {
        RoundTicks++; Announcement=null;
        // 80075200..8007526c: in the scripted bout, once either fighter is at or below 0x60/255 of its HP and neither stands in
        // the zone (8008f9b0), animation type record 80091144 becomes a loop into itself (type 1, next 0xa) and the event starts.
        if ((!BattlingRules.HpAbove(First.Hp,First.MaxHp,0x60) || !BattlingRules.HpAbove(Second.Hp,Second.MaxHp,0x60)) && State.HpFloor!=0
            && !BattlingOpponent.InZone(First,State) && !BattlingOpponent.InZone(Second,State))
        {
            State.AnimationTypes[BattlingMatchState.EventAnimation]=new BattlingAnimationType(1,BattlingMatchState.EventAnimation);
            StartEvent();
        }
        if (Decided!=0)
        {
            int before=DecidedTicks++;
            // 80083c0c(2) after a draw, 80083c0c(4) (the knock-out replay) otherwise.
            if (before>=0x3d) Request(Outcome==2?2:4);
            Announce(Outcome==2?BattlingAnnouncement.Draw:BattlingAnnouncement.KnockOut);
        }
        else if ((First.Flags&F.KnockedOut)!=0)
        {
            if ((Second.Flags&F.KnockedOut)!=0) { Decided=1; State.ControlEnabled=0; Outcome=2; Draws++; }
            else
            {
                State.ControlEnabled=0; SecondWins++; Decided=1; Outcome=1;
                HumanWinner=(Second.Flags&F.Computer)!=0?(byte)0:(byte)1;
                Result=RoundResult(false);
            }
        }
        else if ((Second.Flags&F.KnockedOut)!=0)
        {
            Decided=1; State.ControlEnabled=0; Outcome=0; HumanWinner=0; FirstWins++;
            Result=RoundResult(true);
        }
        if (Countdown!=0)
        {
            if (Countdown<0x1e)
            {
                if (State.ProgramState!=7 && State.GameKind!=4) Announce(BattlingAnnouncement.Fight);
                State.ControlEnabled=1;
            }
            // 80075548..80075688: READY (START in practice), else ROUND n (PRACTICE); the tether lines are not ported.
            else if (Countdown<0x3c) { if (State.ProgramState!=7) Announce(State.GameKind==4?BattlingAnnouncement.Start:BattlingAnnouncement.Ready); }
            else if (State.ProgramState!=7) Announce(State.GameKind==4?BattlingAnnouncement.Practice:BattlingAnnouncement.Round);
            Countdown--;
        }
        State.Distance=BattlingMath.Distance(in First.Position,in Second.Position);
        State.DistanceXZ=BattlingMath.DistanceXZ(in First.Position,in Second.Position);
        State.Bearing=Content.Arctangent.Atan2(unchecked(First.Position.X-Second.Position.X),unchecked(First.Position.Z-Second.Position.Z));
    }

    /// <summary>The program's event script (8009293c's sequence 80072170, run by the script machine 8007107c from 800910c4).</summary>
    public const uint EventScript=0x800910c4;

    /// <summary>
    /// 800720d4: unless an event runs, the script machine is set up on the event script (80070f80: pc 800925f8, wait
    /// counter 800925fc 0, both fighters' stick magnitude +0x48 0 and boost request 0x8000 cleared), the event runs
    /// (8009293c), control stops (800928d4), neither player is computer-driven (80099d9d, 80099d9e), the sequence phase
    /// 80092900 and the message words 800925d4 / 800925d8 are 0, the three sequence timers (800929f4 + 0xc + 16 n) are
    /// 1, and both fighters' stagger counters (+0xe8) are 0. The sequence itself (80072170, with the script machine) is
    /// the mode owner's; it starts on the 'model' stage of the same update (8007a184).
    /// </summary>
    public void StartEvent()
    {
        if (State.EventRunning!=0) return;
        State.ScriptPc=EventScript; State.ScriptWait=0;
        First.StickMagnitude=0; Second.StickMagnitude=0;
        First.Flags&=~F.BoostRequested; Second.Flags&=~F.BoostRequested;
        State.EventRunning=1; State.ControlEnabled=0;
        FirstComputer=0; SecondComputer=0;
        State.EventPhase=0; State.Message=0; State.MessageShown=0;
        State.EventTimers[0]=1; State.EventTimers[1]=1; State.EventTimers[2]=1;
        Second.Stagger=0; First.Stagger=0;
    }

    /// <summary>Runs one stage of 80079df0.</summary>
    public void Run(BattlingStage stage, ReadOnlySpan<BattlingPadSample> samples)
    {
        var match=State;
        switch (stage)
        {
            case BattlingStage.ProjectilesFirst:
                AdvanceRing();
                // 80079e84..80079ec4: the computer flags follow 80099d9d / 80099d9e.
                First.Flags=First.Flags&~F.Computer|((FirstComputer&1)!=0?F.Computer:0);
                Second.Flags=Second.Flags&~F.Computer|((SecondComputer&1)!=0?F.Computer:0);
                BattlingAttackRules.Projectiles(First,match); break;
            case BattlingStage.ProjectilesSecond: BattlingAttackRules.Projectiles(Second,match); break;
            case BattlingStage.Reset: BattlingFighterRules.Reset(First,match); BattlingFighterRules.Reset(Second,match); match.HitLightLevel=0; break;
            case BattlingStage.HitsFirst: BattlingAttackRules.HitResolution(First,match); break;
            case BattlingStage.HitsSecond: BattlingAttackRules.HitResolution(Second,match); break;
            case BattlingStage.Input:
                // 80079f0c..8007a058: one pass of the input routine per queued pad sample while control is on.
                if (match.ControlEnabled==0) break;
                // 80079f50..8007a044: before each sample's input the pause test (the mode owner's menu, 80080c48).
                foreach (var sample in samples) { PauseTest?.Invoke(sample.First.Pressed,sample.Second.Pressed); BattlingFighterRules.Input(First,match,in sample.First); BattlingFighterRules.Input(Second,match,in sample.Second); }
                break;
            case BattlingStage.Opponents:
                if (match.ControlEnabled==0) break;
                if (MatchClock!=0x2bf1f) MatchClock++;
                Computer.Level=Level;
                // 8007a098..8007a0c8: game kind 4 (practice) runs player 2's practice step instead of both opponent steps.
                if (match.GameKind==4) { BattlingOpponent.Practice(Second,Opponents[1],match); break; }
                BattlingOpponent.Step(First,Opponents[0],match);
                BattlingOpponent.Step(Second,Opponents[1],match);
                break;
            case BattlingStage.Pending:
                if (Decided==0) break;
                First.StickMagnitude=0; Second.StickMagnitude=0; First.ClearQueue(); Second.ClearQueue();
                break;
            case BattlingStage.Round: RoundState(); break;
            case BattlingStage.TimersFirst: BattlingFighterRules.Timers(First,match); break;
            case BattlingStage.TimersSecond: BattlingFighterRules.Timers(Second,match); break;
            case BattlingStage.CommandsFirst: BattlingFighterRules.Commands(First,match); break;
            case BattlingStage.CommandsSecond: BattlingFighterRules.Commands(Second,match); break;
            case BattlingStage.VelocityFirst: BattlingFighterRules.Velocity(First,match); break;
            case BattlingStage.VelocitySecond: BattlingFighterRules.Velocity(Second,match); break;
            case BattlingStage.GroundSecond: BattlingFighterRules.Ground(Second,match); break;
            case BattlingStage.GroundFirst: BattlingFighterRules.Ground(First,match); break;
            case BattlingStage.Push: BattlingFighterRules.Push(First,Second,match); break;
            case BattlingStage.Model:
                // 8007a184: the event sequence 80072170 (its script machine and cameras) while 8009293c is set.
                if (match.EventRunning!=0) Sequence?.Invoke();
                break;
            case BattlingStage.AnimationFirst:
                // 80072170 runs the give-up self-destruct only while [80092900] is set; not ported (see GiveUp).
                BattlingAttackRules.AnimationClock(First,Content,match.AnimationTypes); break;
            case BattlingStage.AnimationSecond: BattlingAttackRules.AnimationClock(Second,Content,match.AnimationTypes); break;
            case BattlingStage.Replay: RecordFlags(First); RecordFlags(Second); break;
            case BattlingStage.BodyFirst: BattlingAttackRules.BodyPoints(First,match); break;
            case BattlingStage.BodySecond: BattlingAttackRules.BodyPoints(Second,match); break;
            case BattlingStage.EventsFirst: BattlingAttackRules.Events(First,match,Content,First.AnimationFrame,First.FramesAdvanced); break;
            case BattlingStage.EventsSecond: BattlingAttackRules.Events(Second,match,Content,Second.AnimationFrame,Second.FramesAdvanced); break;
        }
    }

    /// <summary>80079df0: one fight update (the frame-skip option is off for field bouts).</summary>
    public void Update(ReadOnlySpan<BattlingPadSample> samples)
    {
        for (var stage=BattlingStage.ProjectilesFirst;stage<=BattlingStage.EventsSecond;stage++) Run(stage,samples);
        // 8007a1ac..: the effects step 8007bacc and the rubber band.
        EffectsStep();
    }

    /// <summary>The fight camera 800796b8 over the current positions; its divisor and side are the match globals.</summary>
    public void UpdateCamera()
    {
        // 800796bc: the fight camera stands down while the event sequence runs (its own cameras move the eye).
        if (State.EventRunning!=0) return;
        Camera.Divisor=State.CameraDivisor;
        if (UseRecordFrame) CameraStaleY=State.StaleWord;
        Camera.Update(in First.Position,in Second.Position,State.Terrain,Content.Arctangent,CameraStaleY);
        State.CameraDivisor=Camera.Divisor; State.CameraSide=Camera.Mirrored?(byte)1:(byte)0;
        State.Bearing=Camera.Bearing; State.DistanceXZ=Camera.DistanceXZ;
    }

    /// <summary>The draw's traversal 8008a7e0 of both models (80084324, 8008434c) with the facings 80078e94 copied.</summary>
    public void Traverse()
    {
        First.Body.Traverse(First.Facing); Second.Body.Traverse(Second.Facing);
    }

    /// <summary>One main-loop frame of program state 1 (80085bd0): frame counter, fight update, camera while the
    /// program is still in state 1, traversal.</summary>
    public void Frame(ReadOnlySpan<BattlingPadSample> samples)
    {
        if (Program!=1) throw new InvalidOperationException("The Battling fight frame runs in program state 1 only.");
        State.FrameCounter++; ProjectionDistance=0xc0;
        Update(samples);
        if (Program==1) UpdateCamera();
        Traverse();
    }
}
