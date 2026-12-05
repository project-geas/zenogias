// SPDX-License-Identifier: AGPL-3.0-only
using System;
using F=Xeno.Battling.BattlingFighterFlags;

namespace Xeno.Battling;

/// <summary>
/// The knock-out replay (program state 4, 8007a344) and the victory text (state 8, 8007ae10). Every live tick records each
/// fighter into its 256-record ring (fighter +0x9cc, index u8 800928c0, never reset): the ring advances at the top of the
/// fight update (80079e28..80079e80), the animation clock (80074ba4) writes position, facing, animation and the pose step,
/// 80079d08 the boost, skid and guard bits, the shot event (800740e4) whether an ether shot spawned. After a knock-out
/// the replay plays the ring back from the round's first record, one record a frame, with the orbit camera (80083310);
/// circle or the ring's end goes on to the victory text, which goes on to the between-rounds state (2).
/// </summary>
public sealed partial class BattlingMatch
{
    /// <summary>u8 [800928c0]: the ring index.</summary>
    public byte RingIndex;
    /// <summary>[800928ac]: the replay's and the victory text's frame timer.</summary>
    public int ReplayTimer;
    /// <summary>[800927ac], [800927b0]: the orbit's angle base and its speed a frame.</summary>
    public int OrbitBase, OrbitSpeed;
    /// <summary>80092a34 / 80092a44 the fighters' positions, 80092a54 / 80092a64 their body tops at the replay's start
    /// (8007a21c), their Y words 0x100.</summary>
    public BattlingVector FirstSnapshot, SecondSnapshot, FirstTopSnapshot, SecondTopSnapshot;
    /// <summary>[80092668], [8009266c], [80092670], [80092674]: the victory camera's angle, reference lift, eye lift and
    /// distance (8007a768).</summary>
    public int VictoryAngle, VictoryReferenceLift, VictoryCameraLift, VictoryDistance;
    /// <summary>[8009293c... 80092904]-free: the GTE projection distance the main loop sets for the state (0xc0 fight, 0x800
    /// replay, 0x200 victory text).</summary>
    public int ProjectionDistance=0xc0;

    /// <summary>8007bacc's line hand-over (8007bb44..8007bb6c): the lines queued since become the draw's; then, with the tether
    /// 80092884, the rubber band 8007d65c(P1 +0x94c, P2 +0x94c, 0x13).</summary>
    void EffectsStep()
    {
        State.DrawnLines.Clear(); State.DrawnLines.AddRange(State.Lines); State.Lines.Clear();
        if (State.Tether!=0) RubberBand(First.BodyCentre,Second.BodyCentre);
    }

    /// <summary>
    /// 8007d334(from, to, 2): three strands of seven lines from one body centre to the other, each joint the straight
    /// division (a seventh of the difference, truncated, 8007d3bc..8007d42c) moved by rand % 64 - 0x20 on each axis
    /// (8007d274), the last line ending at the other centre; the lines alternate red (0xff, 0, 0) and white. The
    /// jitter draws are served from the cosmetic stream, as the port keeps presentation draws apart from the rules.
    /// </summary>
    void RubberBand(BattlingVector from, BattlingVector to)
    {
        var step=new BattlingVector((to.X-from.X)/7,(to.Y-from.Y)/7,(to.Z-from.Z)/7);
        ref var random=ref State.CosmeticRandom;
        for (int strand=0;strand<3;strand++)
        {
            var point=from; var previous=from;
            for (int segment=0;segment<7;segment++)
            {
                point.X+=step.X; point.Y+=step.Y; point.Z+=step.Z;
                var jittered=new BattlingVector(point.X+random.Next()%64-0x20,point.Y+random.Next()%64-0x20,point.Z+random.Next()%64-0x20);
                bool white=(segment&1)!=0;
                if (State.Lines.Count<100) State.Lines.Add(new(previous,segment==6?to:jittered,0xff,(byte)(white?0xff:0),(byte)(white?0xff:0)));
                previous=jittered;
            }
        }
    }

    /// <summary>80079e28..80079e80: the tick's record is the ring's next one for both fighters (written and read).</summary>
    void AdvanceRing()
    {
        int index=RingIndex;
        First.Current=First.Next=index; Second.Current=Second.Next=index;
        RingIndex=(byte)(index+1);
    }

    /// <summary>80079d08: boost requested (0x2000) and skid (0x4000) into the record's word, guarding into bit 0 of +0xb.</summary>
    static void RecordFlags(BattlingFighter fighter)
    {
        ref var record=ref fighter.CurrentRecord; uint flags=(uint)fighter.Flags;
        record.Word=(ushort)((uint)(record.Word&0x9fff)|(flags>>2)&0x2000|(flags>>5)&0x4000);
        record.Guard=(byte)((flags&4)!=0?1:0);
    }

    /// <summary>80083c0c(state): the program state 80092794 (the state word 80092790 follows at the next loop top); 4 starts
    /// the replay with the round's ticks (8007a21c), 8 the victory text (8007ac3c).</summary>
    public void Request(int state)
    {
        Program=state;
        if (state==4) ReplayStart(RoundTicks);
        else if (state==8) VictoryStart();
    }

    /// <summary>8007a21c(n): back n records (the round's ticks) when the ring holds them all, the timer n - 2; otherwise the
    /// whole ring, timer 0xff. The fighters' positions and body tops are kept for the victory text, Y 0x100.</summary>
    void ReplayStart(int ticks)
    {
        if (ticks<0xff) { ReplayTimer=ticks-2; RingIndex=(byte)(RingIndex-ticks); }
        else ReplayTimer=0xff;
        FirstSnapshot=First.Position; SecondSnapshot=Second.Position; FirstTopSnapshot=First.BodyTop; SecondTopSnapshot=Second.BodyTop;
        FirstSnapshot.Y=SecondSnapshot.Y=FirstTopSnapshot.Y=SecondTopSnapshot.Y=0x100;
    }

    /// <summary>The pad words of the human winner's port (800928fc: 1 port 2).</summary>
    (ushort Pressed, ushort Held) WinnerPad(ReadOnlySpan<BattlingPadSample> samples)
        => HumanWinner==1?(samples[0].Second.Pressed,samples[0].Second.Held):(samples[0].First.Pressed,samples[0].First.Held);

    /// <summary>
    /// One main-loop frame of state 4 (80085c5c): projection distance 0x800, the replay step 8007a344, the orbit camera
    /// (smoothed) unless the step went on to the victory text, the draw's traversal.
    /// </summary>
    public void ReplayFrame(ReadOnlySpan<BattlingPadSample> samples)
    {
        State.FrameCounter++;
        ProjectionDistance=0x800;
        Replay(samples);
        if (Program!=8) Orbit(true);
        Traverse();
    }

    /// <summary>8007a344: one record of the ring for both fighters (cur the frame's, next the one after). On the first frame
    /// of a whole-ring replay the next records restart their animation with one frame at blend 1. "REPLAY" blinks at (0x10,
    /// 0x10) (the frame counter's bit 3; printed by the caller). Projectiles, the per-tick reset and the previous points run
    /// as in a live tick; circle on the winner's pad goes on to the victory text; up and down turn the orbit; the records
    /// place, turn and pose the fighters, the terrain class and the record's flags follow, then body points and hits as
    /// live. The whole-ring replay's first frame starts the orbit (8008369c); at timer 0 the victory text follows.</summary>
    void Replay(ReadOnlySpan<BattlingPadSample> samples)
    {
        int j=RingIndex; RingIndex=(byte)(j+1);
        foreach (var fighter in (ReadOnlySpan<BattlingFighter>)[First,Second]) { fighter.Current=j; fighter.Next=(byte)(j+1); }
        if (ReplayTimer==0xff)
            foreach (var fighter in (ReadOnlySpan<BattlingFighter>)[First,Second])
            {
                ref var next=ref fighter.NextRecord; next.Word|=0x1000; next.Blend=1; next.Frames=1;
            }
        BattlingAttackRules.Projectiles(First,State); BattlingAttackRules.Projectiles(Second,State);
        BattlingFighterRules.Reset(First,State); BattlingFighterRules.Reset(Second,State);
        foreach (var fighter in (ReadOnlySpan<BattlingFighter>)[First,Second])
        {
            fighter.PreviousBodyTop=fighter.BodyTop; fighter.PreviousBodyTopW=fighter.BodyTopW;
            fighter.PreviousPosition=fighter.Position; fighter.PreviousPositionW=fighter.PositionW;
        }
        State.HitLightLevel=0;
        if (State.CameraDivisor>=2) State.CameraDivisor=1;
        var (pressed,held)=WinnerPad(samples);
        if ((pressed&0x20)!=0) Request(8);
        // 800832c0: up / down turn the orbit.
        if ((held&0x8000)!=0) OrbitBase+=0x20;
        if ((held&0x2000)!=0) OrbitBase-=0x20;
        ReadRecord(First); ReadRecord(Second);
        foreach (var fighter in (ReadOnlySpan<BattlingFighter>)[First,Second])
            fighter.Flags=fighter.Flags&~F.SurfaceMask|(F)((uint)State.Terrain.SurfaceClass(fighter.Position.X,fighter.Position.Z)<<29);
        RestoreFlags(First); RestoreFlags(Second);
        BattlingAttackRules.BodyPoints(First,State); BattlingAttackRules.BodyPoints(Second,State);
        BattlingAttackRules.HitResolution(First,State); BattlingAttackRules.HitResolution(Second,State);
        EffectsStep();
        if (ReplayTimer==0xff) OrbitStart();
        if (ReplayTimer==0) Request(8);
        ReplayTimer--;
    }

    /// <summary>80074ab4: position and facing from the frame's record, the animation from the next one; a restart there resets
    /// the parts and rewinds; the events of the frames it advances run (80074678); the pose steps by its frames and blend.</summary>
    void ReadRecord(BattlingFighter fighter)
    {
        ref var current=ref fighter.CurrentRecord; ref var next=ref fighter.NextRecord;
        fighter.Position=new(current.X,current.Y,current.Z);
        fighter.Animation=next.Animation;
        fighter.Facing=(current.Word&0xfff)<<20>>20;
        var body=fighter.Body;
        if ((next.Word&0x1000)!=0) { body.ResetParts(); body.Rewind(next.Animation); }
        BattlingAttackRules.Events(fighter,State,Content,body.Counter,next.Frames);
        if (next.Blend!=0) body.Step(next.Frames,next.Blend);
    }

    /// <summary>80079d6c: guarding, boost requested and skid from the frame's record.</summary>
    static void RestoreFlags(BattlingFighter fighter)
    {
        ref var record=ref fighter.CurrentRecord;
        fighter.Flags=fighter.Flags&~F.Guarding|((record.Guard&1)!=0?F.Guarding:0);
        fighter.Flags=fighter.Flags&~F.BoostRequested|((record.Word&0x2000)!=0?F.BoostRequested:0);
        fighter.Flags=fighter.Flags&~F.Skid|((record.Word&0x4000)!=0?F.Skid:0);
    }

    /// <summary>8008369c: the orbit's base and speed (rand % 12 + 4, its sign by a third draw), then its first, unsmoothed step.</summary>
    void OrbitStart()
    {
        ref var random=ref State.Random;
        OrbitBase=random.Next();
        OrbitSpeed=random.Next()%12+4;
        if ((random.Next()&1)!=0) OrbitSpeed=-OrbitSpeed;
        Orbit(false);
    }

    /// <summary>80083310(smooth): the reference eases to the winner, moving toward the loser over timer 0xa1..0xb0, 0xa0 up
    /// (by thirds when smoothed); the eye circles it at 0xc00 at angle base + timer * speed, 6 * timer + 0x200 above it, held
    /// inside the 0x3d00 wall and above the terrain.</summary>
    void Orbit(bool smooth)
    {
        var (winner,loser)=Outcome!=0?(Second,First):(First,Second);
        int t=ReplayTimer, k=t>=0xb1?0x100:t<0xa1?0:(t-0xa0)*16;
        var target=new BattlingVector(winner.Position.X+(loser.Position.X-winner.Position.X)*k/256,winner.Position.Y+(loser.Position.Y-winner.Position.Y)*k/256-0xa0,winner.Position.Z+(loser.Position.Z-winner.Position.Z)*k/256);
        var d=new BattlingVector(target.X-Camera.Reference.X,target.Y-Camera.Reference.Y,target.Z-Camera.Reference.Z);
        if (smooth) { d.X/=3; d.Y/=3; d.Z/=3; }
        Camera.Reference.X+=d.X; Camera.Reference.Y+=d.Y; Camera.Reference.Z+=d.Z;
        int a=OrbitBase+t*OrbitSpeed;
        var want=new BattlingVector(Camera.Reference.X+(BattlingMath.Sin(a)*0xc00>>12),Camera.Reference.Y-(6*t+0x200),Camera.Reference.Z+(BattlingMath.Cos(a)*0xc00>>12));
        var step=new BattlingVector(want.X-Camera.Eye.X,0,want.Z-Camera.Eye.Z);
        BattlingTerrain.WallSlide(in Camera.Eye,ref step,0x3d00,State.StaleWord);
        Camera.Eye.X+=step.X; Camera.Eye.Z+=step.Z;
        int ground=State.Terrain.Height(in Camera.Eye,false,out _);
        if (ground<want.Y) want.Y=ground;
        Camera.Eye.Y=want.Y;
    }

    // ---- the victory text (state 8) ----------------------------------------------------------------------------

    /// <summary>8007ac3c: timer 0x96, motion speed 0x100, projection 0x200; the fighters stand where the replay started (Y
    /// 0x100), their previous points the same; the winner's camera (8007a768).</summary>
    void VictoryStart()
    {
        ReplayTimer=0x96; State.MotionSpeed=0x100; ProjectionDistance=0x200;
        First.Position=FirstSnapshot; Second.Position=SecondSnapshot; First.BodyTop=FirstTopSnapshot; Second.BodyTop=SecondTopSnapshot;
        foreach (var fighter in (ReadOnlySpan<BattlingFighter>)[First,Second]) { fighter.PreviousBodyTop=fighter.BodyTop; fighter.PreviousPosition=fighter.Position; }
        var winner=Outcome!=0?Second:First; var gear=winner.Body.Gear;
        // 8007a768: the winner's parameter block's camera words; one draw for the eye's angle.
        VictoryAngle=gear.VictoryAngle; VictoryReferenceLift=gear.VictoryReferenceLift; VictoryCameraLift=gear.VictoryCameraLift; VictoryDistance=gear.VictoryDistance;
        int a=State.Random.Next();
        Camera.Reference=winner.Position;
        Camera.Eye.Y=winner.Position.Y-0x400-VictoryCameraLift;
        Camera.Eye.X=winner.Position.X+(BattlingMath.Sin(a)*4*VictoryDistance>>12); Camera.Eye.Z=winner.Position.Z+(BattlingMath.Cos(a)*4*VictoryDistance>>12);
    }

    /// <summary>The victory text's lines for the game kind (8007ae10: kind 1 a player against the computer, 2 two players, 3
    /// the computer against itself), centred from (0xa0, 0xa0); none for other kinds.</summary>
    public string[] VictoryLines()
    {
        int kind=State.GameKind;
        if (Outcome==0) return kind switch { 1=>["YOU WERE VICTORIOUS"],2=>["1PLAYER VICTORY"],3=>["COM1 VICTORY"],_=>[] };
        if (Outcome==1) return kind switch { 1=>["YOU WERE DEFEATED","     BY "+Second.Body.Gear.Name],2=>["2PLAYER VICTORY"],3=>["COM2 VICTORY"],_=>[] };
        return ["DRAW GAME"];
    }

    /// <summary>
    /// One main-loop frame of state 8 (80085cac, 8007ae10): on its first frame the effects and help lines end and the sound
    /// manager resets (8007a884, the caller's), animation type 0x10 loops when the winner's parameter word +0x2c is set; the
    /// computer flag off, the per-tick reset; circle or the timer's end goes on to state 2; the winner's camera steps; the
    /// fighters stand (stick off, queue cleared), move, land and are pushed apart, the winner in its victory animation (0x10
    /// from timer 0x78 down, 0 before) and the loser in 9; then their clocks, body points and events.
    /// </summary>
    public void VictoryFrame(ReadOnlySpan<BattlingPadSample> samples)
    {
        State.FrameCounter++;
        ProjectionDistance=0x200;
        var winner=Outcome!=0?Second:First;
        if (ReplayTimer==0x95)
        {
            var loop=winner.Body.Gear.VictoryLoop!=0;
            State.AnimationTypes[0x10]=loop?new BattlingAnimationType(1,0x10):new BattlingAnimationType(2,-1);
            First.Position.Y=Second.Position.Y=0x100; First.PreviousPosition.Y=Second.PreviousPosition.Y=0x100;
        }
        First.Flags&=~F.Computer; Second.Flags&=~F.Computer;
        BattlingFighterRules.Reset(First,State); BattlingFighterRules.Reset(Second,State); State.HitLightLevel=0;
        var (pressed,_)=WinnerPad(samples);
        if ((pressed&0x20)!=0) Request(2);
        if (--ReplayTimer==-1) Request(2);
        VictoryCamera(winner);
        int ground=State.Terrain.Height(in Camera.Eye,false,out _)-VictoryCameraLift;
        if (ground<Camera.Eye.Y) Camera.Eye.Y=ground;
        First.StickMagnitude=0; Second.StickMagnitude=0; First.ClearQueue(); Second.ClearQueue();
        BattlingFighterRules.Reset(First,State); BattlingFighterRules.Reset(Second,State); State.HitLightLevel=0;
        BattlingFighterRules.Velocity(First,State); BattlingFighterRules.Velocity(Second,State);
        BattlingFighterRules.Ground(Second,State); BattlingFighterRules.Ground(First,State);
        BattlingFighterRules.Push(First,Second,State);
        var loser=(First.Flags&F.KnockedOut)!=0?First:Second; var standing=loser==First?Second:First;
        // 8007a6d0 / 8007a730.
        State.MotionSpeed=0x100; standing.AnimationRate=0x10; standing.WalkRate=0; standing.Animation=(byte)(ReplayTimer<0x78?0x10:0); standing.Flags|=F.LeaveAnimation;
        State.MotionSpeed=0x100; loser.AnimationRate=0x10; loser.WalkRate=0; loser.Animation=9; loser.Flags|=(F)0x2000400;
        BattlingAttackRules.AnimationClock(First,Content,State.AnimationTypes); BattlingAttackRules.AnimationClock(Second,Content,State.AnimationTypes);
        BattlingAttackRules.BodyPoints(First,State); BattlingAttackRules.BodyPoints(Second,State);
        BattlingAttackRules.Events(First,State,Content,First.AnimationFrame,First.FramesAdvanced);
        BattlingAttackRules.Events(Second,State,Content,Second.AnimationFrame,Second.FramesAdvanced);
        Traverse();
    }

    /// <summary>8007a958 -> 8007ab08: the reference eases (by 8) to the winner's body centre at its height less the reference
    /// lift; the eye (by 0x10) to the winner's facing plus the angle at the distance, the eye lift up; then while nearer
    /// than 0x200 the eye backs off by 2 on X and Y.</summary>
    void VictoryCamera(BattlingFighter winner)
    {
        BattlingScript.EaseReference(Camera,new(winner.BodyCentre.X,winner.Position.Y-VictoryReferenceLift,winner.BodyCentre.Z),8,0);
        int angle=winner.Facing+VictoryAngle;
        BattlingScript.EaseEye(Camera,new(winner.Position.X+(BattlingMath.Sin(angle)*VictoryDistance>>12),winner.Position.Y-VictoryCameraLift,winner.Position.Z+(BattlingMath.Cos(angle)*VictoryDistance>>12)),0x10,State);
        while (BattlingMath.Distance(in Camera.Eye,in winner.Position)<0x200) { Camera.Eye.Y-=2; Camera.Eye.X-=2; }
    }
}
