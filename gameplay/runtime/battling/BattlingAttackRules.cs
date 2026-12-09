// SPDX-License-Identifier: AGPL-3.0-only
using System;
using F=Xeno.Battling.BattlingFighterFlags;
using M=Xeno.Battling.BattlingFighterMarks;

namespace Xeno.Battling;

/// <summary>The attack half of the Battling fighter tick, one method per retail routine, ported integer for
/// integer: the animation clock and its events, body points, melee volumes, projectiles and hit resolution.
/// Sounds, effects and the replay ring are presentation; their calls are recorded as events (or, for the replay,
/// dropped). Checked against the retail routines by tests/validate_battling_match.py.</summary>
public static class BattlingAttackRules
{
    static int Player(BattlingFighter fighter)=>(fighter.Flags&F.PlayerTwo)!=0?1:0;
    static int Half(int sum) => PsxMath.Half(sum);

    // ---------------------------------------------------------------- animation clock 80074ba4

    /// <summary>
    /// 80074ba4: per fighter per tick. A new animation (+0x4c differs from +0x4e, or the chained flag 0x10000000 is
    /// set) starts: +0x4e takes it, 0x1000 is set and 0x800 cleared, the blend counter takes the slot's blend frames
    /// unless chained (1 under the short-blend flag, which is cleared), the rate is slot rate * animation speed / 256,
    /// the model parts are reset (80074998), the motion is rewound, the clock and +0x50 restart (0, -1), the chained
    /// flag is cleared and +0x90e notes a held (type 2) animation. Then the clock advances by rate + walk rate; the
    /// frames advanced are the difference of clock >> 4; the frame the events will walk is the motion counter before
    /// stepping; the blend counter drops once per frame (not below 1). The animation type (table 80091130) decides
    /// the stepping: 0 once, then the next animation or 0x1000 cleared; 1 loop (chained on finishing, then the next
    /// animation); 2 hold until 0x400 asks for the next; 3 hold. The replay record writes are not kept.
    /// </summary>
    public static void AnimationClock(BattlingFighter fighter, BattlingContent content)=>AnimationClock(fighter,content,content.AnimationTypes);

    /// <summary>The clock with the program's animation type table as the match holds it (the event start rewrites a record).</summary>
    public static void AnimationClock(BattlingFighter fighter, BattlingContent content, BattlingAnimationType[] types)
    {
        var body=fighter.Body; var gear=body.Gear;
        // 80074bd4..80074c3c: the replay record of the tick: facing (bits 12..15 kept), position, the animation id, restart bit off.
        ref var record=ref fighter.CurrentRecord;
        record.Word=(ushort)(record.Word&0xf000|fighter.Facing&0xfff);
        record.X=(short)fighter.Position.X; record.Y=(short)fighter.Position.Y; record.Z=(short)fighter.Position.Z;
        record.Animation=fighter.Animation; record.Word&=0xefff;
        int stepped=0, blended=0;
        int animation=fighter.Animation;
        if (animation>=types.Length || animation>=BattlingGearData.Slots) throw new InvalidOperationException("A Battling animation id has no type.");
        if (animation!=fighter.StartedAnimation || (fighter.Flags&F.AnimationChained)!=0)
        {
            record.Word|=0x1000;
            fighter.StartedAnimation=(byte)animation;
            fighter.Flags=(fighter.Flags|F.AnimationRestart)&~F.AnimationFinished;
            if ((fighter.Flags&F.AnimationChained)==0) fighter.Blend=gear.Animations[animation].BlendFrames;
            if ((fighter.Flags&F.ShortBlend)!=0) { fighter.Blend=1; fighter.Flags&=~F.ShortBlend; }
            int rate=unchecked(gear.Animations[animation].Rate*fighter.AnimationSpeed);
            fighter.AnimationRate=(byte)((rate<0?rate+0xff:rate)>>8);
            body.ResetParts();
            body.Rewind(animation);
            fighter.AnimationClock=0; fighter.EventFrame=-1;
            fighter.Flags&=~F.AnimationChained;
            fighter.HeldAnimation=types[animation].Type==2?(byte)animation:(byte)0;
        }
        var type=types[animation];
        int old=fighter.AnimationClock, clock=(short)(old+fighter.AnimationRate+fighter.WalkRate);
        fighter.AnimationClock=(short)clock;
        int frames=(clock>>4)-((short)old>>4);
        fighter.FramesAdvanced=(short)frames;
        fighter.AnimationFrame=body.Counter;
        for (int frame=0;frame<frames;frame++)
            if (fighter.Blend!=1) { fighter.Blend--; if (fighter.Blend<=0) fighter.Blend=1; }
        bool StepBody()
        {
            stepped=frames; blended=fighter.Blend; bool finished=body.Step(frames,fighter.Blend);
            fighter.Flags=fighter.Flags&~F.AnimationFinished|(finished?F.AnimationFinished:0);
            return finished;
        }
        switch (type.Type)
        {
            case 0:
                if ((fighter.Flags&F.AnimationFinished)!=0 || !StepBody()) break;
                if (type.Next==-1) fighter.Flags&=~F.AnimationRestart; else fighter.Animation=(byte)type.Next;
                break;
            case 1:
                fighter.Flags&=~F.AnimationRestart;
                if (!StepBody()) break;
                fighter.Flags|=F.AnimationChained;
                if (type.Next!=-1) fighter.Animation=(byte)type.Next;
                break;
            case 2:
                fighter.Flags&=~F.AnimationRestart;
                if ((fighter.Flags&F.AnimationFinished)==0) StepBody();
                if ((fighter.Flags&F.LeaveAnimation)==0) break;
                if (type.Next==-1) fighter.Flags&=~F.AnimationRestart; else fighter.Animation=(byte)type.Next;
                fighter.Flags&=~F.LeaveAnimation;
                break;
            case 3:
                if ((fighter.Flags&F.AnimationFinished)==0) StepBody();
                break;
        }
        // 80075028 / 8007502c: the frames and blend handed to the pose step (0 when none ran).
        record.Frames=(byte)stepped; record.Blend=(byte)blended;
    }

    // ---------------------------------------------------------------- body points 8007920c

    /// <summary>
    /// 8007920c: the body axis from the current matrices. Top = midpoint of the two top joints, bottom = the bottom
    /// joint raised by 0x38, centre = their midpoint. Between them it plays the skid sparks, the surface dust and the
    /// splash cue (presentation), stores the top joints' Y (+0x96e, +0x96c), plays the boost trail sounds, and keeps
    /// the trail state of +0xd4 (moving 1, boosting 2, attacking 3; unchanged in a quick step) whose change starts and
    /// stops the Gear's loop sounds 7 and 9. Last it copies the boost request to 0x10000, the locomotion byte to +0xc6
    /// and the trail state to the previous-state bits.
    /// </summary>
    public static void BodyPoints(BattlingFighter fighter, BattlingMatchState match)
    {
        var body=fighter.Body; var gear=body.Gear;
        body.Point(in fighter.Position,in gear.TopA,out var first);
        body.Point(in fighter.Position,in gear.TopB,out var second);
        fighter.BodyTop.X=Half(unchecked(first.X+second.X)); fighter.BodyTop.Y=Half(unchecked(first.Y+second.Y)); fighter.BodyTop.Z=Half(unchecked(first.Z+second.Z));
        var surface=fighter.Flags&F.SurfaceMask;
        if ((fighter.Flags&F.Skid)!=0 && surface!=(F)0x20000000 && (fighter.Gear.ClassBits&1)==0)
        {
            match.Record(BattlingPresentationKind.Effect,fighter.Index,in first,9,0);
            match.Record(BattlingPresentationKind.Effect,fighter.Index,in second,9,0);
        }
        if (fighter.SurfaceTimer!=0)
        {
            // 8007d7a8(point, 0x20): dust under a foot that is near the ground and lower than at the last update.
            if (unchecked(fighter.GroundHeight-0x20)<unchecked(first.Y+0x40) && fighter.FirstJointY+6<first.Y) match.Record(BattlingPresentationKind.Effect,fighter.Index,in first,0x120,0);
            if (unchecked(fighter.GroundHeight-0x20)<unchecked(second.Y+0x40) && fighter.SecondJointY+6<second.Y) match.Record(BattlingPresentationKind.Effect,fighter.Index,in second,0x120,0);
            fighter.SurfaceTimer--;
        }
        if (surface==(F)0x20000000)
        {
            // 8007dc74(top, previous top): the wake on surface class 1; 8008eb88(fighter, 0x3a, top, 2) as the top dips below 0x80.
            match.Record(BattlingPresentationKind.Effect,fighter.Index,in fighter.BodyTop,0x200,0);
            if (match.ProgramState!=7 && fighter.BodyTop.Y>0x80 && fighter.PreviousBodyTop.Y<0x80) match.Record(BattlingPresentationKind.GearCue,fighter.Index,BattlingAnchor.BodyTop,0x3a,2);
        }
        fighter.FirstJointY=(short)first.Y; fighter.SecondJointY=(short)second.Y;
        body.Point(in fighter.Position,in gear.Bottom,out fighter.BodyBottom);
        fighter.BodyBottom.Y=unchecked(fighter.BodyBottom.Y-0x38);
        fighter.BodyCentre.X=Half(unchecked(fighter.BodyTop.X+fighter.BodyBottom.X));
        fighter.BodyCentre.Z=Half(unchecked(fighter.BodyTop.Z+fighter.BodyBottom.Z));
        fighter.BodyCentre.Y=Half(unchecked(fighter.BodyTop.Y+fighter.BodyBottom.Y));
        if ((fighter.Flags&F.BoostRequested)!=0 && fighter.Action==BattlingAction.Free && (fighter.Locomotion&BattlingLocomotion.Moving)!=0)
        {
            match.Record(BattlingPresentationKind.Effect,fighter.Index,BattlingAnchor.BodyTop,0x300,0);
            if ((fighter.Flags&F.BoostedBefore)==0)
            {
                match.Record(BattlingPresentationKind.StopGearSound,fighter.Index,BattlingAnchor.None,8,0);
                match.Record(BattlingPresentationKind.GearSound,fighter.Index,BattlingAnchor.BodyTop,8,2);
            }
        }
        if (fighter.Action!=BattlingAction.QuickStep)
        {
            if (fighter.Locomotion==BattlingLocomotion.Moving)
            {
                fighter.Marks=fighter.Marks&~M.TrailMask|(M)1;
                if ((fighter.Flags&F.BoostRequested)!=0) fighter.Marks=fighter.Marks&~M.TrailMask|(M)2;
            }
            else fighter.Marks&=~M.TrailMask;
            if (fighter.Action==BattlingAction.Attacking) fighter.Marks|=M.TrailMask;
        }
        int current=(int)(fighter.Marks&M.TrailMask), previous=(int)(fighter.Marks&M.PreviousTrailMask)>>2;
        if (current!=previous)
            switch (current)
            {
                case 0: case 3: Stop(match,fighter,7); Stop(match,fighter,9); break;
                case 1: match.Record(BattlingPresentationKind.GearSound,fighter.Index,BattlingAnchor.Position,7,2); Stop(match,fighter,9); break;
                case 2: match.Record(BattlingPresentationKind.GearSound,fighter.Index,BattlingAnchor.BodyTop,9,2); Stop(match,fighter,7); break;
            }
        fighter.Flags=fighter.Flags&~F.BoostedBefore|((fighter.Flags&F.BoostRequested)!=0?F.BoostedBefore:0);
        fighter.PreviousLocomotion=fighter.Locomotion;
        fighter.Marks=fighter.Marks&~M.PreviousTrailMask|(M)((int)(fighter.Marks&M.TrailMask)<<2);
    }

    static void Stop(BattlingMatchState match, BattlingFighter fighter, int gearEvent)=>match.Record(BattlingPresentationKind.StopGearSound,fighter.Index,BattlingAnchor.None,gearEvent,0);

    // ---------------------------------------------------------------- animation events 80074678

    /// <summary>
    /// 80074678(fighter, frame, count): nothing when +0x50 already holds the frame. Otherwise +0x50 takes it and the
    /// animation's event list is walked count times (at least once) for the frames frame, frame + 1, ...: every
    /// entry whose range holds the frame runs its record. Hit records (0) open the volume flag on their first frame,
    /// run 800740e4 and close the flag on their last; sound records (1) play once per call; effect records (2) spawn
    /// at most 20 distinct records per call; snap (3) is 80078154; hide (4) and show (5) set and clear a model
    /// node's hidden bit. Then the fighter's volumes are retired (80073ca4).
    /// </summary>
    public static void Events(BattlingFighter fighter, BattlingMatchState match, BattlingContent content, int frame, int count)
    {
        if ((short)count==0) count=1;
        if (fighter.EventFrame==(short)frame) return;
        fighter.EventFrame=(short)frame;
        var body=fighter.Body;
        var entries=body.Gear.Animations[fighter.Animation].Events;
        if (entries.Length>0)
        {
            bool sounded=false; Span<int> effects=stackalloc int[20]; int effectCount=0;
            for (int remaining=(short)count;remaining>0;remaining--,frame++)
            {
                int walked=(short)frame;
                for (int index=0;index<entries.Length;index++)
                {
                    var entry=entries[index];
                    if (walked<entry.First || entry.Last<walked) continue;
                    var record=entry.Record;
                    switch (record.Kind)
                    {
                        case BattlingEventKind.Hit:
                            if (walked==entry.First) fighter.Flags|=F.VolumeOpen;
                            // 800740e4 saves the walker's frame register (s5) in its frame; that stack word is the one the camera's
                            // wall routine later reads unwritten (BattlingMatch.CameraStaleY).
                            match.RecordFrame=walked; match.StaleWord=walked;
                            HitRecord(fighter,match,content,record,(fighter.Flags&F.VolumeOpen)!=0);
                            if (walked==entry.Last) fighter.Flags&=~F.VolumeOpen;
                            break;
                        case BattlingEventKind.Sounds:
                            if (sounded) break;
                            sounded=true;
                            match.Record(BattlingPresentationKind.GearCue,fighter.Index,BattlingAnchor.Position,record.FirstSound,2);
                            match.Record(BattlingPresentationKind.GearCue,fighter.Index,BattlingAnchor.Position,record.SecondSound,2);
                            break;
                        case BattlingEventKind.Effect:
                        {
                            bool seen=false;
                            for (int item=0;item<effectCount;item++) if (effects[item]==index) { seen=true; break; }
                            if (seen || effectCount>=20) break;
                            effects[effectCount++]=index;
                            body.Point(in fighter.Position,in record.A,out var point);
                            match.Record(BattlingPresentationKind.Effect,fighter.Index,in point,record.Value,1);
                            break;
                        }
                        case BattlingEventKind.Snap: Snap(fighter); break;
                        case BattlingEventKind.HidePart:
                            body.Hidden[record.Value]=true; match.Record(BattlingPresentationKind.Part,fighter.Index,BattlingAnchor.None,record.Value,1); break;
                        case BattlingEventKind.ShowPart:
                            body.Hidden[record.Value]=false; match.Record(BattlingPresentationKind.Part,fighter.Index,BattlingAnchor.None,record.Value,0); break;
                    }
                }
            }
        }
        RetireVolumes(fighter);
    }

    /// <summary>80078154: the fighter is put on its body top and stands (animation 0, locomotion and action 0, short blend).</summary>
    public static void Snap(BattlingFighter fighter)
    {
        fighter.Position=fighter.BodyTop; fighter.PositionW=fighter.BodyTopW;
        fighter.Animation=0; fighter.Locomotion=0; fighter.Action=0; fighter.Flags|=F.ShortBlend;
    }

    /// <summary>80073ca4: volumes extended this tick (state 2) stay live (1); all others are freed.</summary>
    public static void RetireVolumes(BattlingFighter fighter)
    {
        for (int index=0;index<BattlingFighter.VolumeCount;index++) { ref var volume=ref fighter.Volumes[index]; volume.State=volume.State==2?(byte)1:(byte)0; }
    }

    /// <summary>8007cd14: the tag of a record's first point, kind 0.</summary>
    static int Tag(int player, int bone, int vertex)=>bone<<24|vertex<<8&0xffff00|player<<7&0x80;

    // 80073cec(start, end, single, record; volume, bone, fighter).
    static void WriteVolume(BattlingFighter fighter, ref BattlingMeleeVolume volume, in BattlingVector start, in BattlingVector end, bool single, BattlingEventRecord record)
    {
        volume.PreviousStart=volume.Start; volume.PreviousEnd=volume.End;
        volume.Start=start; volume.End=end;
        volume.Bone=record.A.Bone;
        volume.Shape=(byte)(volume.Shape&~2|(single?2:0));
        volume.State=2;
        volume.Damage=(byte)fighter.AttackDamage;
        volume.ComboEntry=fighter.ComboEntry;
        volume.Kind=record.Value;
    }

    /// <summary>
    /// 800740e4(fighter, record, open): the record's two points (one when both name the same bone and vertex); the
    /// weapon trail of a trailing move (presentation). With the volume flag open: kind 0x20 is the ether shot (heat
    /// 80073e2c, projectile type 0 from the midpoint with the rule record's shot power, queue cleared; refused: effect
    /// 9 and queue cleared) and updates the read-out; other kinds update the read-out timer, then kind 4 and 0x21..0x26
    /// spawn projectile types 1 and 1..6 with the attack's damage, and every other kind extends the live volume of the
    /// same tag written in an earlier frame, or takes the first free volume as a fresh one.
    /// </summary>
    public static void HitRecord(BattlingFighter fighter, BattlingMatchState match, BattlingContent content, BattlingEventRecord record, bool open)
    {
        int player=Player(fighter);
        int tag=Tag(player,record.A.Bone,record.A.Vertex);
        var body=fighter.Body;
        BattlingVector first, second; bool single;
        bool trail=fighter.ComboEntry>=0 && fighter.Gear.Combos[fighter.ComboEntry].Trail!=0 || fighter.ComboEntry<0 && match.RestTrail!=0;
        body.Point(in fighter.Position,in record.A,out first);
        if (record.A.Bone==record.B.Bone && record.A.Vertex==record.B.Vertex)
        {
            if (trail && (record.Value&0x40)==0) match.Record(BattlingPresentationKind.Effect,fighter.Index,in first,0x400|tag&0x7f,0);
            second=first; single=true;
        }
        else
        {
            body.Point(in fighter.Position,in record.B,out second);
            single=false;
            if (trail && (record.Value&0x40)==0) match.Record(BattlingPresentationKind.Effect,fighter.Index,in first,0x500,0);
        }
        if (!open) return;
        ref var readout=ref match.Readouts[player];
        int kind=record.Value;
        if (kind==0x20)
        {
            // 80074244..8007436c: the heat is paid in the replay too; there the record decides whether the shot spawned.
            bool paid=BattlingFighterRules.PayHeat(fighter,match,fighter.ShotHeat,1);
            if (match.ProgramState!=4?paid:(fighter.NextRecord.Word&0x8000)!=0)
            {
                if (!single) { first.X=Half(unchecked(first.X+second.X)); first.Y=Half(unchecked(first.Y+second.Y)); first.Z=Half(unchecked(first.Z+second.Z)); }
                Spawn(fighter,match,content,in first,null,0,fighter.Gear.ShotPower);
                fighter.ClearQueue();
                fighter.CurrentRecord.Word|=0x8000;
            }
            else
            {
                match.Record(BattlingPresentationKind.Effect,fighter.Index,in first,9,0);
                fighter.ClearQueue();
                fighter.CurrentRecord.Word&=0x7fff;
            }
            readout.LastClock=fighter.AnimationClock; readout.StartClock=fighter.AnimationClock;
            readout.StartedName=BattlingComboReadout.Shot; readout.ComboState=BattlingComboReadout.Shot;
            readout.Damage=fighter.Gear.ShotPower;
            return;
        }
        if (readout.StartedName!=readout.ComboState) { readout.StartClock=fighter.AnimationClock; readout.StartedName=readout.ComboState; }
        readout.LastClock=fighter.AnimationClock;
        if (kind==4) { Spawn(fighter,match,content,in first,null,1,(short)fighter.AttackDamage); return; }
        if (kind>=0x21 && kind<0x27)
        {
            if (single) Spawn(fighter,match,content,in first,null,kind-0x20,(short)fighter.AttackDamage);
            else Spawn(fighter,match,content,in first,second,kind-0x20,(short)fighter.AttackDamage);
            return;
        }
        byte parity=(byte)match.FrameCounter;
        for (int index=0;index<BattlingFighter.VolumeCount;index++)
        {
            ref var volume=ref fighter.Volumes[index];
            // 80074604 compares the stored byte with the whole counter word.
            if (volume.State!=1 || volume.Owner!=tag || volume.Parity==match.FrameCounter) continue;
            WriteVolume(fighter,ref volume,in first,in second,single,record);
            volume.Shape&=unchecked((byte)~1);
            volume.Parity=parity;
            return;
        }
        for (int index=0;index<BattlingFighter.VolumeCount;index++)
        {
            ref var volume=ref fighter.Volumes[index];
            if (volume.State!=0) continue;
            WriteVolume(fighter,ref volume,in first,in second,single,record);
            volume.Owner=tag; volume.Shape|=1; volume.Parity=parity;
            return;
        }
    }

    // ---------------------------------------------------------------- projectiles 80073424 / 80073644

    /// <summary>
    /// 80073424(point, second, fighter, type; power): the first free of the 8 slots (none: nothing; the ninth "slot"
    /// the loop also probes is fighter +0x89c, which nothing writes). Direction: normalised (point - second) when a
    /// second point is given, else toward the opponent's position with Y - 0x90 (8008859c). The type record gives
    /// homing, speed, life, behaviour and mode, plus a spawn cue; velocity = direction * speed (80073064); position
    /// and previous position = point.
    /// </summary>
    public static void Spawn(BattlingFighter fighter, BattlingMatchState match, BattlingContent content, in BattlingVector point, BattlingVector? second, int type, short power)
    {
        int slot=-1;
        for (int index=0;index<BattlingFighter.ProjectileCount;index++) if (fighter.Projectiles[index].Active==0) { slot=index; break; }
        if (slot<0) return;
        ref var shot=ref fighter.Projectiles[slot];
        BattlingVector direction;
        if (second is { } other) direction=new(unchecked(point.X-other.X),unchecked(point.Y-other.Y),unchecked(point.Z-other.Z));
        else { var target=fighter.Opponent.Position; direction=new(unchecked(target.X-point.X),unchecked(target.Y-point.Y-0x90),unchecked(target.Z-point.Z)); }
        if ((uint)type>=(uint)content.ProjectileTypes.Length) throw new InvalidOperationException("Unknown Battling projectile type.");
        NormalizeLong(in direction,out shot.Direction);
        var record=content.ProjectileTypes[type];
        shot.Homing=record.Homing; shot.Speed=record.Speed; shot.Life=record.Life; shot.Behaviour=record.Behaviour; shot.Power=power; shot.Mode=record.Mode;
        if (record.SpawnEffect!=0) match.Record(BattlingPresentationKind.GearSound,fighter.Index,in point,record.SpawnEffect,2);
        Scale(in shot.Direction,shot.Speed,out shot.Velocity);
        shot.Position=point; shot.Previous=point; shot.Active=1;
    }

    /// <summary>8008859c: a long vector scaled down by SquareRoot0 of 8002dc9c's magnitude, then VectorNormalS.</summary>
    public static void NormalizeLong(in BattlingVector vector, out BattlingDirection direction)
    {
        // 8002dc9c returns the component of the largest magnitude (ties: x, then y); 8008859c negates it.
        int x=unchecked(vector.X<0?-vector.X:vector.X), y=unchecked(vector.Y<0?-vector.Y:vector.Y), z=unchecked(vector.Z<0?-vector.Z:vector.Z);
        int magnitude=x>=y && x>=z?vector.X:y>=z?vector.Y:vector.Z; if (magnitude<0) magnitude=unchecked(-magnitude);
        int root=BattlingMath.SquareRoot0(magnitude);
        if (root==0) throw new InvalidOperationException("8008859c divides by a zero root.");
        BattlingMath.Normalize(vector.X/root,vector.Y/root,vector.Z/root,out direction);
    }

    // GPF with sf = 1, lm = 0: IR = saturate((IR0 * IR) >> 12).
    static short Product(int factor, int value)
    {
        int product=factor*value>>12;
        return (short)(product<short.MinValue?short.MinValue:product>short.MaxValue?short.MaxValue:product);
    }

    /// <summary>80073064(direction, out, speed): GPF of the direction by the speed.</summary>
    public static void Scale(in BattlingDirection direction, int speed, out BattlingDirection result)
    {
        result.X=Product((short)speed,direction.X); result.Y=Product((short)speed,direction.Y); result.Z=Product((short)speed,direction.Z);
    }

    /// <summary>Kernel 8004901c(a, b, wa, wb, out): GPF of a by wa, then GPL of b by wb: each component is
    /// saturate((wa * a >> 12) + (wb * b >> 12)); the stored Z word also writes its sign into the following halfword.</summary>
    public static void Blend(in BattlingDirection a, in BattlingDirection b, int wa, int wb, out BattlingDirection result, out short pad)
    {
        static short Sum(int wa, int a, int wb, int b)
        {
            int value=(wa*a>>12)+(wb*b>>12);
            return (short)(value<short.MinValue?short.MinValue:value>short.MaxValue?short.MaxValue:value);
        }
        short fa=(short)wa, fb=(short)wb;
        result.X=Sum(fa,a.X,fb,b.X); result.Y=Sum(fa,a.Y,fb,b.Y); result.Z=Sum(fa,a.Z,fb,b.Z);
        pad=result.Z<0?(short)-1:(short)0;
    }

    /// <summary>
    /// 80073644: +0x8f4 = 0x10000 (the slot pointer +0x8f8 keeps its value), then for every live projectile: life
    /// counts down and the shot dies at -1; it dies with effect 1 when the terrain under it (unadjusted) lies above
    /// it; else previous = position, the distance to the opponent's body centre is stored and the nearest noted, the
    /// direction blends toward the opponent's centre by the homing weight, the velocity is rescaled and the shot
    /// moves by its behaviour (0 in two half steps with an effect at each; 1 with effect 2; 2..5 one step with trails;
    /// higher values do not move). After the move mode 1 accelerates by 0x10 below 0x70, mode 2 sets homing 0x600 -
    /// life * 0x30 and mode 3 stops homing. The trail colours of behaviours 3 and 4 draw from the cosmetic stream.
    /// </summary>
    public static void Projectiles(BattlingFighter fighter, BattlingMatchState match)
    {
        fighter.NearestShotDistance=0x10000;
        var opponent=fighter.Opponent;
        for (int index=0;index<BattlingFighter.ProjectileCount;index++)
        {
            ref var shot=ref fighter.Projectiles[index];
            if (shot.Active==0) continue;
            shot.Life--;
            if (shot.Life==-1) { shot.Active=0; continue; }
            int ground=match.Terrain.Height(in shot.Position,false,out match.ShotPlaneY);
            if (ground<shot.Position.Y) { shot.Active=0; match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,1,0); continue; }
            shot.Previous=shot.Position;
            var toward=new BattlingVector(unchecked(opponent.BodyCentre.X-shot.Position.X),unchecked(opponent.BodyCentre.Y-shot.Position.Y),unchecked(opponent.BodyCentre.Z-shot.Position.Z));
            int distance=BattlingMath.Length(in toward);
            shot.Distance=distance;
            if (distance<fighter.NearestShotDistance) { fighter.NearestShotDistance=distance; fighter.NearestShot=(sbyte)index; }
            BattlingMath.Normalize(toward.X,toward.Y,toward.Z,out var target);
            Blend(in target,in shot.Direction,shot.Homing,0x1000-shot.Homing,out shot.Direction,out shot.DirectionPad);
            Scale(in shot.Direction,shot.Speed,out shot.Velocity);
            switch (shot.Behaviour)
            {
                case 0:
                {
                    int x=Half((short)shot.Velocity.X), y=Half((short)shot.Velocity.Y), z=Half((short)shot.Velocity.Z);
                    shot.Position.X=unchecked(shot.Position.X+(short)x); shot.Position.Y=unchecked(shot.Position.Y+(short)y); shot.Position.Z=unchecked(shot.Position.Z+(short)z);
                    match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0xa,0);
                    shot.Position.X=unchecked(shot.Position.X+(short)x); shot.Position.Y=unchecked(shot.Position.Y+(short)y); shot.Position.Z=unchecked(shot.Position.Z+(short)z);
                    match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0xa,0);
                    break;
                }
                case 1:
                    Move(ref shot); match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,2,0); break;
                case 2: Move(ref shot); match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0x600|index,0); break;
                case 3: match.CosmeticRandom.Next(); Move(ref shot); match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0x600|index,0); break;
                case 4: match.CosmeticRandom.Next(); Move(ref shot); match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0x700|index,0); break;
                case 5: Move(ref shot); match.Record(BattlingPresentationKind.Effect,fighter.Index,in shot.Position,0x700|index,0); break;
            }
            switch (shot.Mode)
            {
                case 1: if (shot.Speed<0x70) shot.Speed+=0x10; break;
                case 2: shot.Homing=(short)(0x600-shot.Life*0x30); break;
                case 3: shot.Homing=0; break;
            }
        }
    }

    static void Move(ref BattlingProjectile shot)
    {
        shot.Position.X=unchecked(shot.Position.X+shot.Velocity.X); shot.Position.Y=unchecked(shot.Position.Y+shot.Velocity.Y); shot.Position.Z=unchecked(shot.Position.Z+shot.Velocity.Z);
    }

    // ---------------------------------------------------------------- hit resolution 80075b50

    static int Square(int value) => PsxMath.Square16(value);
    static int Shift(int product) => PsxMath.Round12(product);

    private static bool TrySegmentHit(int ax, int az, int bx, int bz, int cx, int cz, int radius, out int ux, out int uz, out int along, out int gap)
    {
        int dx=unchecked(bx-ax), dz=unchecked(bz-az);
        int length=BattlingMath.SquareRoot0(unchecked(Square(dx)+Square(dz)));
        if (length==0) { ux=uz=along=gap=0; return false; }
        ux=(dx<<12)/length; uz=(dz<<12)/length; int px=unchecked(cx-ax), pz=unchecked(cz-az);
        along=Shift(unchecked(px*ux+pz*uz)); int across=Shift(unchecked(pz*ux-px*uz));
        gap=unchecked(across*across-Square(radius));
        return gap<0 && along>=0 && along<=unchecked(length+radius);
    }

    /// <summary>80075750(a, b; centre, radius): whether segment a-b on X and Z passes within radius of the centre
    /// (perpendicular distance below the radius, the foot not before a and not more than radius past b).</summary>
    public static bool SegmentNear(int ax, int az, int bx, int bz, int cx, int cz, int radius) =>
        TrySegmentHit(ax,az,bx,bz,cx,cz,radius,out _,out _,out _,out _);

    /// <summary>80075888: SegmentNear, and on a hit the entry point (foot minus the half chord) in 80092654/8.</summary>
    public static bool SegmentHit(int ax, int az, int bx, int bz, int cx, int cz, int radius, ref int hitX, ref int hitZ)
    {
        if (!TrySegmentHit(ax,az,bx,bz,cx,cz,radius,out int ux,out int uz,out int along,out int gap)) return false;
        int entry=unchecked(along-BattlingMath.SquareRoot0(-gap));
        hitX=unchecked(Shift(unchecked(entry*ux))+ax); hitZ=unchecked(Shift(unchecked(entry*uz))+az);
        return true;
    }

    /// <summary>80075a4c(volume, centre, radius): the hit point is the centre; any of the four edges of the swept quad
    /// (previous start - start, previous end - end, start - end, previous start - previous end) near the circle.</summary>
    public static bool QuadNear(in BattlingMeleeVolume volume, int cx, int cz, int radius, ref int hitX, ref int hitZ)
    {
        hitX=cx; hitZ=cz;
        return SegmentNear(volume.PreviousStart.X,volume.PreviousStart.Z,volume.Start.X,volume.Start.Z,cx,cz,radius)
            || SegmentNear(volume.PreviousEnd.X,volume.PreviousEnd.Z,volume.End.X,volume.End.Z,cx,cz,radius)
            || SegmentNear(volume.Start.X,volume.Start.Z,volume.End.X,volume.End.Z,cx,cz,radius)
            || SegmentNear(volume.PreviousStart.X,volume.PreviousStart.Z,volume.PreviousEnd.X,volume.PreviousEnd.Z,cx,cz,radius);
    }

    // The body axis point at height y: fraction (y - top.y) / (bottom.y - top.y) in 12 bits.
    static BattlingVector AxisPoint(in BattlingVector top, in BattlingVector bottom, int y)
    {
        int span=unchecked(bottom.Y-top.Y);
        int fraction=unchecked((y-top.Y)<<12)/span;
        return new(unchecked((fraction*(bottom.X-top.X)>>12)+top.X),unchecked((fraction*span>>12)+top.Y),unchecked((fraction*(bottom.Z-top.Z)>>12)+top.Z));
    }

    /// <summary>
    /// 80075b50(victim): one opponent projectile and one opponent melee volume at most can hit per tick.
    /// Projectiles: a shot whose Y lies strictly between bottom.Y and top.Y of the victim's axis tests its last move
    /// against the circle of the hurt radius around the axis point at that height (80075888); otherwise a shot within
    /// the hurt radius of the centre (its stored distance) hits the end of the axis its move crossed. Damage is the
    /// shot's power, doubled from behind (reaction 3), else halved when guarding; stagger +2d/3, hit stun d/3 + 12;
    /// the shot dies. Volumes: live, not fresh, at a height inside the axis (a single point at its start's Y, a quad
    /// at the mean of its four Ys) and near the circle (80075888 or 80075a4c). The attacker's volume flag closes;
    /// damage is the volume's, halved when guarding; stun d; stagger +6d/5; all the attacker's volumes retire.
    /// The largest damage and its reaction kind become the pending reaction (+0x100 = kind + 1) with +0x970 and the
    /// hit position +0x974; +0x1668 counts the tick's hit.
    /// </summary>
    public static void HitResolution(BattlingFighter victim, BattlingMatchState match)
    {
        // The rebalanced program also seeds the largest damage with c0000000h on every projectile pass (80075be0); it is
        // read only when a hit counted, and a counted hit has set it, so it is not kept.
        var opponent=victim.Opponent;
        var top=victim.BodyTop; int topW=victim.BodyTopW; var bottom=victim.BodyBottom; int bottomW=victim.BodyBottomW;
        int radius=victim.Body.Gear.HurtRadius;
        int hits=0, most=0, reaction=0;
        BattlingVector hitAt=default, worst=default;
        for (int index=0;index<BattlingFighter.ProjectileCount;index++)
        {
            ref var shot=ref opponent.Projectiles[index];
            if (shot.Active==0) continue;
            bool hit=false;
            if (bottom.Y<shot.Position.Y && shot.Position.Y<top.Y)
            {
                hitAt=AxisPoint(in top,in bottom,shot.Position.Y);
                int x=match.HitX, z=match.HitZ;
                hit=SegmentHit(shot.Previous.X,shot.Previous.Z,shot.Position.X,shot.Position.Z,hitAt.X,hitAt.Z,radius,ref x,ref z);
                match.HitX=x; match.HitZ=z;
            }
            else if (shot.Distance<radius)
            {
                int toBottom=Math.Abs(unchecked(bottom.Y-shot.Previous.Y)), toTop=Math.Abs(unchecked(top.Y-shot.Previous.Y)), moved=Math.Abs(unchecked(shot.Position.Y-shot.Previous.Y));
                if (toBottom<toTop) { if (toBottom<moved) { hitAt=bottom; hit=true; } }
                else if (toTop<moved) { hitAt=top; hit=true; }
            }
            if (!hit) continue;
            victim.HitFlash=0xff; victim.Marks|=M.GuardedHit;
            int damage=shot.Power;
            if (match.Tables.Rebalanced)
            {
                // The rebalanced 80075db0..80075e4c: a downed victim takes the power without a sound, the facing or the
                // guard; otherwise a hit from behind is half as much again (reaction 3) and the guard still halves it,
                // rounding by the power's sign.
                if (victim.Locomotion!=BattlingLocomotion.Down)
                {
                    int angle=unchecked(match.Tables.Arctangent.Atan2(shot.Velocity.X,shot.Velocity.Z)-victim.Facing)&0xfff;
                    if ((uint)(angle-0x601)<0x3ff) { damage=unchecked((damage>>1)+damage); reaction=3; }
                    if ((victim.Flags&F.Guarding)!=0)
                    {
                        match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xf,1);
                        damage=unchecked(damage+(shot.Power<0?1:0))>>1; victim.HitFlash=0x80;
                    }
                    else match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xc,1);
                }
            }
            else
            {
                int angle=unchecked(match.Tables.Arctangent.Atan2(shot.Velocity.X,shot.Velocity.Z)-victim.Facing)&0xfff;
                if ((uint)(angle-0x601)<0x3ff) { damage*=2; reaction=3; match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xc,1); }
                else if ((victim.Flags&F.Guarding)!=0) { match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xf,1); victim.HitFlash=0x80; damage/=2; }
                else match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xc,1);
            }
            int stagger=unchecked(damage*2)/3;
            victim.Stagger=unchecked(victim.Stagger+stagger); victim.StaggerLoad=(short)(victim.StaggerLoad+stagger);
            victim.LastHit=hitAt;
            if (damage!=0) hits++;
            match.HitLight=hitAt; match.HitLightLevel=0x10;
            victim.HitStun=(short)(damage/3+12);
            worst=hitAt; shot.Active=0; most=damage;
            break;
        }
        for (int index=0;index<BattlingFighter.VolumeCount;index++)
        {
            ref var volume=ref opponent.Volumes[index];
            if (volume.State!=1 || (volume.Shape&1)!=0) continue;
            bool hit=false; int x=match.HitX, z=match.HitZ;
            if ((volume.Shape&2)!=0)
            {
                if (bottom.Y<volume.Start.Y && volume.Start.Y<top.Y)
                {
                    hitAt=AxisPoint(in top,in bottom,volume.Start.Y);
                    hit=SegmentHit(volume.PreviousStart.X,volume.PreviousStart.Z,volume.Start.X,volume.Start.Z,hitAt.X,hitAt.Z,radius,ref x,ref z);
                }
            }
            else
            {
                int sum=unchecked(volume.Start.Y+volume.PreviousStart.Y+volume.End.Y+volume.PreviousEnd.Y);
                int mean=(sum<0?sum+3:sum)>>2;
                if (bottom.Y<mean && mean<top.Y)
                {
                    hitAt=AxisPoint(in top,in bottom,mean);
                    hit=QuadNear(in volume,hitAt.X,hitAt.Z,radius,ref x,ref z);
                }
            }
            match.HitX=x; match.HitZ=z;
            if (!hit) continue;
            opponent.Flags&=~F.VolumeOpen;
            hitAt.X=match.HitX; hitAt.Z=match.HitZ;
            int damage;
            bool rebalanced=match.Tables.Rebalanced;
            if (rebalanced)
            {
                // The rebalanced 8007615c..800761b4: the melee mark for the next reaction; a downed victim takes 4/5 of
                // the volume's damage, written back to the volume, and no guard.
                victim.MeleeHit=1;
                if (victim.Locomotion==BattlingLocomotion.Down) volume.Damage=(byte)((volume.Damage*0xcccccccdUL)>>32);
            }
            if ((victim.Flags&F.Guarding)!=0 && !(rebalanced && victim.Locomotion==BattlingLocomotion.Down))
            {
                match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,0xf,1);
                match.HitLight=hitAt; match.HitLightLevel=4;
                victim.HitFlash=0xc0; victim.Marks|=M.GuardedHit; damage=volume.Damage>>1;
            }
            else
            {
                match.Record(BattlingPresentationKind.GearSound,victim.Index,in hitAt,volume.Sound,1);
                match.Record(BattlingPresentationKind.Effect,victim.Index,in hitAt,0,0);
                match.HitLight=hitAt; match.HitLightLevel=0x10;
                victim.HitFlash=0xff; victim.Marks&=~M.GuardedHit; damage=volume.Damage;
            }
            int stagger=damage*6/5;
            victim.StaggerLoad=(short)(victim.StaggerLoad+stagger);
            if (rebalanced)
            {
                // The rebalanced 80076288..80076298: the stun is the new counter, and the counter is stored as a halfword.
                int counter=unchecked(victim.Stagger+stagger);
                victim.HitStun=(short)counter; victim.Stagger=(int)((uint)victim.Stagger&0xffff0000u|(uint)counter&0xffff);
            }
            else { victim.HitStun=(short)damage; victim.Stagger=unchecked(victim.Stagger+stagger); }
            victim.LastHit=hitAt;
            if (damage!=0) hits++;
            if (most<damage) { worst=volume.Start; most=damage; reaction=volume.Kind; }
            RetireVolumes(opponent);
            break;
        }
        if (hits==0) { victim.PendingReaction=0; return; }
        victim.PendingReaction=reaction+1; victim.DamageTaken=most; victim.HitPosition=worst; victim.HitsTaken++;
    }
}
