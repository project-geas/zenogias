// SPDX-License-Identifier: AGPL-3.0-only
using Xeno.Battling;

namespace Xeno.Field;

/// <summary>
/// The actor frame after the scripts (8008110c): every actor's walk (<see cref="WalkPass"/>), the controlled actor's step
/// against the other actors (<see cref="ControlledStep"/>, 80084158), every other actor's move (<see cref="Commit"/>,
/// 80084a40), the talk and contact check (<see cref="TalkContact"/>, 8008399c) and the party's followers
/// (<see cref="Followers"/>, 800815f0). This is the one collision path of the field; the walk surface's own routines
/// (FieldWalkSurface) take every step and move, and the engine is told the result.
/// </summary>
public sealed partial class FieldInterpreter
{
    /// <summary>The party trail and its words (800b14f0, 800b2360, 800c3910, 800b234e, 800b21cf).</summary>
    public readonly FieldPartyTrail Trail = new();
    /// <summary>800adf64: a contact with an actor whose +0 has 0x8000000 stopped the controlled actor's lift once (8008399c).</summary>
    public int ContactLatch;

    /// <summary>One frame of every actor (8008110c after the scripts).</summary>
    public void ActorFrame()
    {
        Trail.Recorded = -1;                                                              // 80081130: 800c3910 = -1
        // 8008113c..800811c8: after the scripts every actor's +0x68 / +0x6a / +0x6c takes its whole position (the walks of
        // 8009aee0 and the exit walk 80092b40 compare against it the next frame).
        // An actor placed since its last move has its walk-surface words found again first (LocateSurface).
        for (int index = 0; index < Entities.Length; index++)
            if (Host.TryActorPosition(index, out var at)) { Host.Actor(index).Previous = at.Integer; LocateSurface(index); }
        WalkPass();
        int controlled = Host.ControlledActor;
        if ((uint)controlled >= (uint)Entities.Length) throw Error($"the actor frame's controlled actor {controlled} (800b226c) is not one of the field's {Entities.Length} actors");
        ControlledStep(controlled);                                                       // 800813e4
        for (int index = 0; index < Entities.Length; index++)                             // 8008142c..80081504
        {
            var entity = Entities[index];
            if ((entity.ObjectFlags & 0xf00) == 0 || (entity.Flags4 & 0x600) == 0x200 || (entity.ObjectFlags & 0xf80) != 0x200 || (entity.Flags0 & 0x10001) != 0 || index == controlled) continue;
            Commit(index, 0x7fffffff, 0);
            JumpLanded(index, false);                                                              // 800814b4
        }
        if (!Host.PlayerControlHeld && !Host.PartyActorsSuspended) TalkContact(controlled);   // 80081530..8008158c
        ActorsSettled = true;                                                             // 8008159c: 800adc0c = 1
        Followers();                                                                      // 800815a0
    }

    /// <summary>The walk loop (8008120c..80081394): a moving actor (+0 &amp; 0x10001 clear, +4 &amp; 0x600 not 0x200) takes its
    /// triangle's material (80080968), the surface's motion (80082620) and walks (80082bb8); a stopped one shows +0xea.</summary>
    public void WalkPass()
    {
        GearMotionIndex = 0;                                                                   // 800811fc
        for (int index = 0; index < Entities.Length; index++)
        {
            var entity = Entities[index];
            if ((entity.ObjectFlags & 0xf80) != 0x200) continue;
            if ((entity.Flags0 & 0x10001) == 0)
            {
                if ((entity.Flags4 & 0x600) == 0x200) continue;
                Host.Actor(index).Material = Material(index);                          // 80080968 -> +0x14
                SurfaceMotion(index);                                                  // 80082620
                Walk(index);
            }
            else StoppedAnimation(index);
        }
    }

    /// <summary>
    /// 80084158: the controlled actor against every other actor (+0 bit 1 clear) at the point its velocity reaches. Each
    /// other actor loses +4 bits 0x100 / 0x4000 / 0x8000; a model surface (+4 0x80) by its model's polygons (80083288,
    /// <see cref="ModelSurface"/>; +4 0x100, its top, the gates below skipped), a box actor (+0 0x2000) by its rectangle 8008237c, any other by the circle of both radii (+0x1e, squared
    /// as the GTE's SQR does). Outside it the actor loses +4 0x400000 / 0x800000. Inside it (unless the controlled actor's
    /// material has 0x400000, either +0 has 0x80, or 800b21cc suspends the party) the heights decide: an actor whose
    /// bottom is above the controlled actor's head, or whose top is below its feet, is passed (its top, the highest such,
    /// becomes the carrier height while the feet are above it: +4 0x800000); feet within 16 of its top, or an actor
    /// already under it (+4 0x800000), carry it: it takes the carrier's velocity as its motion, the carrier's top, and
    /// (on the ground) +0x74; otherwise it pushes against it: an actor without +0 0x10 counts +0xe3 up by 2 (to 0x30) and
    /// past 0x20 is shoved by a quarter of the velocity while the controlled actor stops; else both stop. Every actor
    /// reached gets +4 0x400000. Then the carrier gets +4 0x8000 and, when boarded this frame, the boarding record
    /// (+0x110); the move commits (80084a40) unless +0 0x10000 or +4 0x200000.
    /// </summary>
    public void ControlledStep(int index)
    {
        var (carrierTop, count, moves) = ControlledContacts(index);
        if (moves) Commit(index, carrierTop, count);
        JumpLanded(index, true);                                                                   // 800848b8
        // 800848f0: 8007cd60(0x20) takes 0x20 from the frame's work count 800adc10, which nothing decides by (80078008 clears
        // it, 8007cd40 sets it): not kept.
    }

    /// <summary>80084158 up to its move: the contacts, and the carrier top, carrier count and whether the move commits
    /// (+0 0x10000 and +4 0x200000 clear) that it hands 80084a40.</summary>
    public (int CarrierTop, int Count, bool Moves) ControlledContacts(int index)
    {
        var self = Entities[index]; var me = Host.Actor(index); var at = Host.ActorPosition(index);
        int nextX = (short)(unchecked(at.X + me.Velocity.X) >> 16), nextZ = (short)(unchecked(at.Z + me.Velocity.Z) >> 16);   // 800831d0
        int feet = (short)(at.Y >> 16), head = feet - me.Height;
        int carrierTop = 0x7fffffff, count = 0; bool boarded = false;
        uint flags = self.Flags0; int previous = me.Carrier; uint airborne = flags & 0x40800;
        for (int other = 0; other < Entities.Length; other++)
        {
            if (other == index) continue;
            var entity = Entities[other];
            if ((entity.Flags0 & 1) != 0) continue;
            uint otherFlags = entity.Flags0;
            entity.Flags4 &= 0xffff3eff;
            var actor = Host.Actor(other); var there = Host.ActorPosition(other);
            int bottom, top;
            if ((entity.Flags4 & 0x80) != 0)
            {
                // 800842b8: a model surface: its polygons under the point (80083288) give the top; the gates of 80084438 are
                // skipped. Standing on it again takes its plane normal (+0x50..+0x58) and marks it (+4 0x4000).
                if (!ModelSurface(other, nextX, nextZ, out top, out var normal)) { entity.Flags4 &= 0xff3fffff; continue; }
                entity.Flags4 |= 0x100;
                bottom = top + actor.Height;
                if (me.Carrier == other) { Host.SetSurfaceNormal(index, normal); entity.Flags4 |= 0x4000; }
            }
            else
            {
                bool reached;
                if ((otherFlags & 0x2000) != 0) reached = InsideBox(nextX, nextZ, other, 0);                                    // 8008237c
                else
                {
                    int dx = (unchecked(there.X + actor.Velocity.X) >> 16) - nextX, dz = (unchecked(there.Z + actor.Velocity.Z) >> 16) - nextZ;
                    int reach = me.Radius + actor.Radius;
                    reached = unchecked(Square(dx) + Square(dz)) < Square(reach);                                                   // 8004a414
                }
                if (!reached) { entity.Flags4 &= 0xff3fffff; continue; }
                if ((me.Material & 0x400000) != 0 || ((otherFlags | flags) & 0x80) != 0 || Host.PartyActorsSuspended) continue;   // 80084438..8008449c
                bottom = (short)(there.Y >> 16); top = bottom - actor.Height;
            }
            bool stand;
            if (me.Carrier == other && airborne == 0) stand = true;
            else if (bottom < head || feet < top)
            {
                // 80084660: passed over or under; above it, its top is a carrier height.
                entity.Flags4 &= ~0x100u;
                if (feet < top) { entity.Flags4 |= 0x800000; if (top < carrierTop) carrierTop = top; }
                else entity.Flags4 &= 0xff7fffff;
                entity.Flags4 |= 0x400000;
                continue;
            }
            else stand = feet < top + 0x10 || (entity.Flags4 & 0x800000) != 0;
            if (stand)
            {
                // 80084520: carried.
                carrierTop = top; entity.Flags4 |= 0x800000;
                me.Motion40 = actor.Velocity; count = 2;
                if (airborne == 0) { me.Carrier = (byte)other; boarded = true; }
            }
            else if ((otherFlags & 0x10) == 0 && Shoved(entity, actor)) { me.Velocity = default; me.Motion40 = default; }
            else
            {
                // 80084628: both stop.
                actor.Motion40 = default; actor.Velocity = default; me.Velocity = default; me.Motion40 = default;
            }
            entity.Flags4 |= 0x400000;

            bool Shoved(FieldScriptEntity pushed, FieldActor words)
            {
                // 80084578: +0xe3 counts the frames pushed against it; past 0x20 a quarter of the velocity moves it.
                if (words.Counter3 < 0x30) words.Counter3 += 2;
                if (words.Counter3 < 0x21) return false;
                words.Motion40 = new(unchecked(words.Motion40.X + me.Velocity.X / 4), words.Motion40.Y, unchecked(words.Motion40.Z + me.Velocity.Z / 4));
                return true;
            }
        }
        if (!boarded) me.Carrier = 0xff;                                                           // 80084710
        else
        {
            var carrier = Entities[me.Carrier]; carrier.Flags4 |= 0x8000;
            if (previous == 0xff)
            {
                // 80084768..80084850: the boarding record (+0x110, 80031bdc(12) the first time): the carrier's rotation and
                // the whole distance between them (800825ac).
                var words = Host.Actor(me.Carrier); var there = Host.ActorPosition(me.Carrier);
                me.CarrierRecord = (words.RotationX, words.RotationY, words.RotationZ, (short)Root((short)(there.X >> 16) - (short)(at.X >> 16), (short)(there.Z >> 16) - (short)(at.Z >> 16)));
            }
        }
        return (carrierTop, count, (self.Flags0 & 0x10000) == 0 && (self.Flags4 & 0x200000) == 0);
    }

    private static int Square(int value) => PsxMath.Square16(value);

    /// <summary>8008237c(x, z, actor, margin): the point lies inside the actor's rectangle (x ± (+0x18 + margin), z ± (+0x1c +
    /// margin) around its whole position): NormalClip of each edge with the point (packed (x &lt;&lt; 16) + z) is not negative.</summary>
    private bool InsideBox(int x, int z, int index, int margin)
    {
        var actor = Host.Actor(index); var at = Host.ActorPosition(index);
        int ax = (short)(at.X >> 16), az = (short)(at.Z >> 16);
        int point = unchecked((x << 16) + z);
        int left = unchecked((ax - actor.Width - margin) << 16), right = unchecked((ax + actor.Width + margin) << 16);
        int far = az + actor.Depth + margin, near = az - actor.Depth - margin;
        int a = unchecked(left + far), b = unchecked(right + far), c = unchecked(right + near), d = unchecked(left + near);
        return BattlingMath.NormalClip(a, b, point) >= 0 && BattlingMath.NormalClip(b, c, point) >= 0 && BattlingMath.NormalClip(c, d, point) >= 0 && BattlingMath.NormalClip(d, a, point) >= 0;
    }

    /// <summary>
    /// 80081c54: the controlled actor's move (unless 800b21cc suspends the party) writes the trail record at the head index
    /// (800b2360) and steps the head back (&amp; 0x1f); 800c3910 = 0.
    /// </summary>
    public void RecordTrail(int index)
    {
        if (index != Host.ControlledActor || Host.PartyActorsSuspended) return;
        var entity = Entities[index]; var actor = Host.Actor(index); var at = Host.ActorPosition(index);
        var record = Trail.Records[Trail.Index[0]];
        record.VelocityX = actor.ObjectC; record.Lift = actor.Lift; record.VelocityZ = actor.Object14;
        (record.NormalX, record.NormalY, record.NormalZ) = Host.SurfaceNormal(index);
        record.Direction = (ushort)(actor.Direction106 & 0xfff); record.Ground = (ushort)actor.Ground;
        record.X = (short)(at.X >> 16); record.Y = (short)(at.Y >> 16); record.Z = (short)(at.Z >> 16);
        record.Animation = actor.Animation; record.Material = actor.Material;
        record.Flags0 = entity.Flags0; record.Flags4 = entity.Flags4; record.Layer = (byte)Host.ActorLayer(index);
        System.Array.Copy(actor.Triangles, record.Triangles, 4);                                  // 80081ec0..80081f10
        Trail.Recorded = 0;
        Trail.Index[0] = (Trail.Index[0] - 1) & 0x1f;
    }

    /// <summary>
    /// 800815f0: the party's followers: every actor idle-marked by a7 (+0 0x1000000), not the controlled one and drawn (+0x58
    /// bit 0x20 clear). While 800b234e is set each plays its idle animation (+0xe6). Otherwise one whose character is in a
    /// party slot (8009fa00) takes the velocity of its record's direction (80081f80) and replays the trail: at once while
    /// 800b21cf is 1 (its index one ahead of the head); else, while not jumping (record +0 bit 0x800 clear, +4 loses 0x1000),
    /// on a slope / slip material or once the leader recorded this frame and it is 10 (slot 1) or 20 (slot 2) records
    /// behind; a follower that caught up with the head stands (+0 &amp;= ~0x800, idle animation), one on the ground whose
    /// leader did not move plays its idle animation (+4 0x1000 when that is 6). Replaying a record copies +0 bit 0x800,
    /// the animation, the layer, the normal, the model velocity and lift, the position and ground, and the direction into
    /// +0x104 / +0x106, then steps its index back.
    /// </summary>
    public void Followers()
    {
        int controlled = Host.ControlledActor;
        for (int index = 0; index < Entities.Length; index++)
        {
            var entity = Entities[index];
            if ((entity.Flags0 & 0x1000000) == 0 || index == controlled || (entity.ObjectFlags & 0x20) != 0) continue;
            var actor = Host.Actor(index);
            if (Trail.FollowersStand != 0)
            {
                if ((short)actor.Animation != (short)actor.IdleAnimation) Animate(index, (short)actor.IdleAnimation);
                continue;
            }
            int slot = PartySlotOf((short)actor.Character);                                     // 8009fa00(+0xe4)
            if (slot < 0) continue;
            var record = Trail.Records[Trail.Index[slot]];
            var velocity = ModelVelocity(index, (short)record.Direction);                       // 80081f80
            actor.ObjectC = velocity.X; actor.Object14 = velocity.Z; Host.FaceDirection(index, (short)record.Direction);
            if (Trail.KeepUp == 1) Trail.Index[slot] = (Trail.Index[0] + 1) & 0x1f;
            else
            {
                if ((record.Flags0 & 0x800) == 0)
                {
                    entity.Flags4 &= ~0x1000u;
                    if ((actor.Material & 0x420000) == 0)
                    {
                        if (Trail.Recorded == -1)
                        {
                            if (actor.Ground == (short)(Host.ActorPosition(index).Y >> 16))
                            {
                                if ((short)actor.Animation == 6) entity.Flags4 |= 0x1000;
                                else if ((short)actor.Animation != (short)actor.IdleAnimation) Animate(index, (short)actor.IdleAnimation);
                                continue;
                            }
                        }
                        else if (((Trail.Index[0] + (slot == 1 ? 10 : 20)) & 0x1f) != Trail.Index[slot]) continue;
                    }
                }
                if (Trail.Index[slot] == Trail.Index[0])
                {
                    entity.Flags0 &= ~0x800u;
                    Animate(index, (short)actor.IdleAnimation);
                    continue;
                }
            }
            // 8008191c: +0 bit 0x800 from the record read first (its index before 800b21cf moved it), the rest from the
            // record at the follower's index now.
            if ((record.Flags0 & 0x800) != 0) entity.Flags0 |= 0x800; else entity.Flags0 &= ~0x800u;
            record = Trail.Records[Trail.Index[slot]];
            if ((short)record.Animation != (short)actor.Animation) Animate(index, (short)record.Animation);
            Host.SetActorLayer(index, record.Layer);
            actor.ObjectC = record.VelocityX; actor.Lift = record.Lift; actor.Object14 = record.VelocityZ;
            // 800819a4..80081bc4: the triangles, normal, position and ground the leader left.
            System.Array.Copy(record.Triangles, actor.Triangles, 4);
            Host.SetSurfaceNormal(index, (record.NormalX, record.NormalY, record.NormalZ));
            Host.MoveActorTo(index, new(record.X << 16, record.Y << 16, record.Z << 16));
            actor.Ground = (short)record.Ground; actor.Located = Host.ActorPosition(index);
            actor.Direction = record.Direction; actor.Direction106 = record.Direction;
            Host.ActorChanged(index, ActorChange.Direction);
            Trail.Index[slot] = (Trail.Index[slot] - 1) & 0x1f;
        }
    }

    /// <summary>800821f4 after +0xe8 = the animation (0 for a negative one).</summary>
    private void Animate(int index, int animation)
    {
        var actor = Host.Actor(index);
        actor.Animation = (ushort)(animation < 0 ? 0 : animation);
        PlayAnimation(index);                                                                      // 800821f4
    }

    /// <summary>
    /// 8008399c: the controlled actor's talk and contact. Every other actor (+0 bit 1 clear, not its carrier) is tried;
    /// the first that qualifies this frame for talk (circle 0x20 pressed in the frame, 800c2694; once per frame; the actor's +4
    /// without 0x4000000 and +0 without 0x220000) starts its script 2 at priority 3, else contact (+0 without 0xa20000)
    /// its script 3 at priority 4, in a free slot (priority 0xf, not reserved) unless a slot already runs it; the actor
    /// then stands (+0x106 | 0x8000 into +0x104). An actor the step touched (+4 0x100, a model surface) qualifies anywhere;
    /// +4 0x80 alone clears 800adf64. A box actor (+0 0x2000) qualifies inside its rectangle widened by 16, any other within
    /// both radii + 0x20 (talk; contact within + 8) of its talk point (position + +0x60 / +0x62 / +0x64), both only when
    /// the heights overlap. Talk to a box actor with +4 0x40000, or to a round one, needs the controlled actor to face it
    /// (+0x106 within 0x2bc of the direction to it). Each choice writes the octant toward the actor into its +0x12c bits
    /// 9..11; contact with an actor whose +0 has 0x8000000 once (800adf64) stops the controlled actor's lift.
    /// </summary>
    public void TalkContact(int index)
    {
        var me = Host.Actor(index); var at = Host.ActorPosition(index);
        int feet = (short)(at.Y >> 16), head = feet - me.Height;
        int near = me.Radius + 8, far = me.Radius + 0x20;
        int facing = me.Direction106 & 0xfff, x = (short)(at.X >> 16), z = (short)(at.Z >> 16);
        bool talked = false; int priority = 7;
        bool pressed = (Host.PressedButtons & 0x20) != 0;
        for (int other = 0; other < Entities.Length; other++)
        {
            var entity = Entities[other];
            if ((entity.Flags0 & 1) != 0 || me.Carrier == other) continue;
            var actor = Host.Actor(other); var there = Host.ActorPosition(other);
            int script = 0xff;
            int bottom = (short)(there.Y >> 16);                                               // + script entity +0x62 (no writer: 0)
            int dx = (short)(there.X >> 16) - x + actor.ForwardX, dz = (short)(there.Z >> 16) - z + actor.ForwardZ;
            int Octant(int angle) => angle & 0xe00;
            void Mark(int bits) => entity.Flags12C = (entity.Flags12C & ~0xe00u) | (uint)bits;
            if ((entity.Flags4 & 0x180) != 0)
            {
                if ((entity.Flags4 & 0x100) != 0)
                {
                    if (pressed && !talked && (entity.Flags4 & 0x4000000) == 0)
                    {
                        if ((entity.Flags0 & 0x220000) == 0)                                    // 800b2174 (no writer but the field start: 0)
                        {
                            talked = true; script = 2; priority = 3;
                            Mark(Octant(-Host.Ratan2(dz, dx)));                                 // 80083b28
                        }
                    }
                    else if ((entity.Flags0 & 0xa20000) == 0)
                    {
                        script = 3; priority = 4;
                        Mark(((-(Host.Ratan2(dz, dx) >> 9)) & 7) << 9);                        // 80083b90
                        if (ContactLatch == 0 && (entity.Flags0 & 0x8000000) != 0) { ContactLatch = 1; me.Lift = 0; }
                    }
                }
                else ContactLatch = 0;
            }
            if ((entity.Flags0 & 0x2000) != 0)
            {
                // 80083c14: a box actor.
                if (bottom >= head && feet >= bottom - actor.Height && other != index && InsideBox(x, z, other, 0x10))
                {
                    if (pressed && !talked && (entity.Flags4 & 0x4000000) == 0)
                    {
                        if ((entity.Flags0 & 0x220000) == 0)
                        {
                            int toward = -Host.Ratan2(dz, dx);
                            if ((entity.Flags4 & 0x40000) == 0 || (uint)(((facing - (toward & 0xfff)) & 0xfff) - 0x2bc) >= 0xa89)
                            {
                                talked = true; script = 2; priority = 3;
                                Mark(((toward >> 9) & 7) << 9);
                            }
                        }
                    }
                    else if ((entity.Flags0 & 0xa20000) == 0)
                    {
                        script = 3; priority = 4;
                        Mark(((-(Host.Ratan2(dz, dx) >> 9)) & 7) << 9);
                    }
                }
            }
            else
            {
                // 80083df8: a round actor, at its talk point.
                int distance = unchecked(Square(dx) + Square(dz));
                if (distance < Square(far + actor.Radius) && bottom >= head && feet >= bottom - actor.Height && other != index)
                {
                    bool talk = false;
                    if (pressed && !talked && (entity.Flags4 & 0x4000000) == 0)
                    {
                        if ((entity.Flags0 & 0x220000) != 0) goto Start;
                        int toward = -Host.Ratan2(dz, dx);
                        if ((uint)(((facing - (toward & 0xfff)) & 0xfff) - 0x2bc) < 0xa89) goto Start;
                        talked = true; talk = true; script = 2; priority = 3;
                        Mark(((toward >> 9) & 7) << 9);
                    }
                    if (!talk && (entity.Flags0 & 0xa20000) == 0 && distance < Square(near + actor.Radius))
                    {
                        script = 3; priority = 4;
                        Mark(((-(Host.Ratan2(dz, dx) >> 9)) & 7) << 9);
                    }
                }
            }
        Start:
            if (script == 0xff || Holds(entity, script)) continue;                                // 80084090..800840c4
            for (int slot = 0; slot < FieldScriptEntity.SlotCount; slot++)
            {
                var free = entity.Slots[slot];
                if (!free.IsFree || free.Reserved) continue;
                free.Pc = (ushort)Script.Entry(other, script); free.Script = (byte)script; free.Priority = priority;   // 80083fe4 (800a3090)
                actor.Direction106 |= 0x8000; actor.Direction = actor.Direction106;
                Host.ActorChanged(other, ActorChange.Direction);
                break;
            }
        }
    }
}
