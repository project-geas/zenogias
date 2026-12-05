// SPDX-License-Identifier: AGPL-3.0-only
using Xeno.Battling;

namespace Xeno.Field;

/// <summary>
/// The walk of the per-frame actor update (8008120c..80081378, <see cref="ActorFrame"/>): the surface's motion (80082620)
/// and the walk (80082bb8) that turns the direction into the frame's velocity +0x30; the move itself commits later
/// (<see cref="Commit"/>, 80084a40).
/// </summary>
public sealed partial class FieldInterpreter
{
    private const int PushSpeeds = unchecked((int)0x800adfc4), PushHeadings = unchecked((int)0x800adfa8);

    /// <summary>
    /// 80082620: the surface's own motion added to the motion words +0x40..+0x48 before the walk. The material (+0x14; 0
    /// while +4 frees the layer or 800b21cc suspends the party's actors) pushes along heading table 800adfa8[bits 11..13]
    /// + 800b2178 at speed 800adfc4[bits 9..10] * 16 * 800b218c &gt;&gt; 12 (8007b614: cos, 0, -sin). An actor that is
    /// jumping (+0 0x800), falling (+0 0x1000) or the controlled one (+0 0x4000 isPlayerControlled) takes the airborne
    /// push (0x4000) only. Otherwise a slope (0x400000) or slip (0x20000) triangle
    /// slides it down its normal (+0x50..+0x58): the fall speed +0xf0 grows by the model's gravity up to 12 (24 on a
    /// slope) units, the model's lift is half of it, and the slide (the down-slope direction, a 1.12 normal, times the
    /// fall speed's integer part over two, times sixteen for the 16.16 motion words) is added (a slope also stands the
    /// actor, +0x104 | 0x8000); then, standing on no actor (+0x74 = 0xff, the controlled actor's step 80084158
    /// sets it), a slip slides it again and the grounded push (0x8000) is added. An actor standing on a turning model
    /// surface turns with it (<see cref="CarrierTurn"/>).
    /// </summary>
    private void SurfaceMotion(int index)
    {
        var entity = Entities[index]; var actor = Host.Actor(index);
        int layer = Host.ActorLayer(index);
        int material = ((entity.Flags4 >> (layer + 3)) & 1) != 0 || Host.PartyActorsSuspended ? 0 : actor.Material;
        int speed = (short)Host.OverlayHalf(PushSpeeds + ((material >> 8) & 6));
        int heading = (Host.OverlayHalf(PushHeadings + ((material >> 10) & 0xe)) + (Host.SurfacePushHeading & 0xffff)) & 0xfff;
        int scaled = unchecked((speed << 4) * (short)Host.SurfacePushScale) >> 12;       // 8007b614
        var push = new Fixed3(unchecked(Xeno.Battling.BattlingMath.Cos(heading) * scaled), 0, unchecked(-(Xeno.Battling.BattlingMath.Sin(heading) * scaled)));
        static Fixed3 Add(Fixed3 a, Fixed3 b) => new(unchecked(a.X + b.X), unchecked(a.Y + b.Y), unchecked(a.Z + b.Z));
        // 80082620 runs the slide for an actor that is neither jumping (+0 0x800) nor held or falling: field.cpp gates
        // the block on !_800_isJumping && (flags & 0x41000) == 0, and 0x41000 is the held height (0x40000, set by fe 1c)
        // or the falling flag (0x1000, set on the falling actor by 80085160) - not the controlled actor's 0x4000. The
        // controlled player slides down a steep face like every other actor: the slide adds the down-slope direction
        // to +0x40 and stands the actor (+0x104 | 0x8000), and the stopped bit makes the walk take the +0x40 branch,
        // so the player loses the direction while it slides. The still counter 800adb02 (the frames it did not move)
        // is what the slope jump past 0x20 needs.
        if ((entity.Flags0 & 0x800) == 0 && (entity.Flags0 & 0x41000) == 0)
        {
            int slideX = 0, slideZ = 0;
            if ((material & 0x420000) != 0)
            {
                var normal = Host.SurfaceNormal(index);
                int x = unchecked(-(normal.X * normal.Y)) >> 15, z = unchecked(-(normal.Z * normal.Y)) >> 15;
                Xeno.Battling.BattlingMath.Normalize(x == 0 ? 1 : x, 1, z == 0 ? 1 : z, out var unit);   // 80048d7c
                int fall = actor.Fall >> 17;
                slideX = unchecked((unit.X == 0 ? 1 : unit.X) * fall) << 4; slideZ = unchecked((unit.Z == 0 ? 1 : unit.Z) * fall) << 4;
                int limit = (material & 0x400000) != 0 ? 0x18 : 0xc;
                actor.Fall = (actor.Fall >> 16) < limit ? unchecked(actor.Fall + actor.Gravity) : limit << 16;
                actor.Lift = actor.Fall >> 1;                                                      // model +0x10
            }
            if ((material & 0x400000) != 0)
            {
                actor.Motion40 = new(unchecked(actor.Motion40.X + slideX), actor.Motion40.Y, unchecked(actor.Motion40.Z + slideZ));
                actor.Direction |= 0x8000;
            }
            if (actor.Carrier == 0xff)                                                    // 80082850: standing on no actor
            {
                if ((material & 0x20000) != 0) actor.Motion40 = new(unchecked(actor.Motion40.X + slideX), actor.Motion40.Y, unchecked(actor.Motion40.Z + slideZ));
                if ((material & 0x8000) != 0) actor.Motion40 = Add(actor.Motion40, push);
            }
        }
        else
        {
            // The airborne push (0x4000) only: the actor is jumping, falling or the controlled one.
            if ((material & 0x4000) != 0) actor.Motion40 = Add(actor.Motion40, push);
        }
        if (actor.Carrier != 0xff) CarrierTurn(index);                                 // 800828e0
        if ((entity.Flags4 & 0x22000) == 0x22000)
        {
            // 80082af4: the next Gear slot of the frame (800af858, 0 at the frame start 800811fc) carries the actor: its
            // controller's velocity words +0x128 / +0x130 (801e8670[n]) leave +0x40 / +0x48 ((v << 16) / +0x76 << 8).
            int slot = GearMotionIndex++; int rate = Speed(actor);
            actor.Motion40 = new(unchecked(actor.Motion40.X - ((Host.RigWord(slot, 0x128) << 16) / rate << 8)), actor.Motion40.Y,
                unchecked(actor.Motion40.Z - ((Host.RigWord(slot, 0x130) << 16) / rate << 8)));
        }
    }

    /// <summary>
    /// 800828e0..80082af0: an actor standing on a turning model surface (its carrier's +4 bits 0xc0) turns with it: the
    /// boarding record (+0x110) keeps the carrier's rotation y; the change since the last frame turns the actor about the
    /// carrier at the record's distance (800825ac, taken again while the actor walks), the move added to +0x40 / +0x48:
    /// angle = ratan2(carrier - actor) - change - 0x800; cos / sin(angle) * distance &lt;&lt; 4 + carrier - actor.
    /// </summary>
    private void CarrierTurn(int index)
    {
        var me = Host.Actor(index); int carrier = me.Carrier;
        if ((Entities[carrier].Flags4 & 0xc0) != 0xc0) return;
        var record = me.CarrierRecord ?? throw Error($"actor {index} stands on actor {carrier} without its boarding record (+0x110)");
        var turning = Host.Actor(carrier);
        int change = (short)(turning.RotationY - record.Y);
        record.Y = turning.RotationY;
        var at = Host.ActorPosition(index); var there = Host.ActorPosition(carrier);
        if ((me.Direction & 0x8000) == 0) record.Distance = (short)Root((short)(there.X >> 16) - (short)(at.X >> 16), (short)(there.Z >> 16) - (short)(at.Z >> 16));
        me.CarrierRecord = record;
        int angle = (short)Host.Ratan2(unchecked(there.Z - at.Z), unchecked(there.X - at.X)) - change - 0x800;
        int x = unchecked((Xeno.Battling.BattlingMath.Cos(angle) * record.Distance << 4) + there.X - at.X);
        int z = unchecked((Xeno.Battling.BattlingMath.Sin(angle) * record.Distance << 4) + there.Z - at.Z);
        me.Motion40 = new(unchecked(me.Motion40.X + x), me.Motion40.Y, unchecked(me.Motion40.Z + z));
    }

    /// <summary>
    /// The frame's draw passes write field entity +0x2c..+0x48, the whole matrix, whose translation +0x40..+0x48 is the
    /// drawn position (2d reads it, 8009a024). Every entity first copies its model matrix +0xc (80074a88 for models,
    /// 80075c34 for sprites): its own position. A model (+0x58 without 0x40) without a turn axis (+0x12c bits 0..1, the
    /// 80074b40 branch) and without a rig record (+0x128 = 0xffff, else 801e72cc) that is linked (+0x75, 80074c74) takes
    /// the linked actor's whole matrix times its own (80074d20, CompMatrix): its place in the field, not the offset.
    /// </summary>
    public void DrawPass()
    {
        for (int index = 0; index < Entities.Length; index++)
        {
            if (!Host.TryActorPosition(index, out var at)) continue;
            var actor = Host.Actor(index); var entity = Entities[index];
            if ((entity.ObjectFlags & 0x40) == 0 && (entity.Flags12C & 3) == 0 && actor.RigRecord == 0xffff && actor.Linked != 0xff)
            {
                var whole = WholeMatrix(index, 0);
                actor.Drawn = ((short)whole.TX, (short)whole.TY, (short)whole.TZ);
            }
            else actor.Drawn = ((short)(at.X >> 16), (short)(at.Y >> 16), (short)(at.Z >> 16));
        }
    }

    /// <summary>80080968: 0 when +4 bit (layer + 3) frees the actor of its layer, else its triangle's material word.</summary>
    private int Material(int index) => ((Entities[index].Flags4 >> (Host.ActorLayer(index) + 3)) & 1) != 0 ? 0 : Host.SurfaceMaterial(index);

    /// <summary>800af858: the Gear slots whose velocity the frame's actors took so far (0 at the frame start, 800811fc).</summary>
    public int GearMotionIndex;

    /// <summary>800adc0c: cleared on field load (80070ab8), set once the frame's actor update has run (8008159c).</summary>
    public bool ActorsSettled;

    /// <summary>80081290..80081370: a model actor (+4 bit 0x1000000, not moved by a script) plays animation 2 once +0xe8 and
    /// +0xea differ; a sprite actor (+4 bit 0x200000) takes +0xea into +0xe8 and plays it (800821f4).</summary>
    private void StoppedAnimation(int index)
    {
        var entity = Entities[index]; var actor = Host.Actor(index);
        if ((entity.Flags4 & 0x1000000) != 0 && (entity.Flags0 & 0x10000) == 0)
        {
            if ((short)actor.Animation == (short)actor.WalkAnimation) return;
            actor.WalkAnimation = 2; actor.Animation = 2;                             // 800245d8(model, 2)
            Host.ActorChanged(index, ActorChange.Animation);
        }
        else if ((entity.Flags4 & 0x200000) != 0)
        {
            if ((short)actor.Animation == (short)actor.WalkAnimation) return;
            actor.Animation = actor.WalkAnimation;
            PlayAnimation(index);                                                      // 80081370: 800821f4
        }
    }

    /// <summary>
    /// 80082bb8: an actor not marked idle (+0 bit 0x1000000) walks along +0x104 (bit 15 = stands). Walk animation 1, or 2
    /// for the controlled actor with button 0x40 held after its control step; a held 1 or 2 stays while +0 has 0x1800.
    /// Standing with no motion (+0x40..+0x48 zero, 8008492c) and +0 &amp; 0x40800 clear stops it: idle animation +0xe6,
    /// motion and velocity cleared. Otherwise the step is the model velocity of the direction (80081f80) plus the motion
    /// words; a movement zone (+0x12c bit 0x1000, 80082494) or a blocked walk (8007b814 = -1, or no triangle on the
    /// actor's layer) stops it the same way without changing the animation. +0xea overrides the animation; the step,
    /// halved on a material with 0x100, becomes the velocity +0x30..+0x38.
    /// </summary>
    private void Walk(int index)
    {
        var entity = Entities[index]; var actor = Host.Actor(index);
        if ((entity.Flags0 & 0x1000000) != 0) return;
        int direction = (short)actor.Direction;
        int animation = 1;
        if ((entity.Flags0 & 0x4000) != 0 && (((Host.Buttons & 0x40) != 0) ^ Host.InvertRunButton) && Host.PlayerControlTicked) animation = 2;   // 800afe9c, 800adb68
        if ((entity.Flags0 & 0x1800) != 0 && (short)actor.Animation != animation && (short)actor.Animation is 1 or 2) animation = (short)actor.Animation;
        if (actor.Counter3 >= 9) actor.Counter3--;                                   // +0xe3
        bool moving = actor.Motion40 != default || StillCheck(index) == -1;           // 8008492c
        Fixed3 step = default; bool stop, blocked = false;
        stop = (direction & 0x8000) != 0 && !moving && (entity.Flags0 & 0x40800) == 0;
        if (!stop)
        {
            if ((direction & 0x8000) == 0)
            {
                var velocity = ModelVelocity(index, direction);                         // 80081f80 -> model +0x0c / +0x14
                actor.ObjectC = velocity.X; actor.Object14 = velocity.Z;
                Host.FaceDirection(index, direction);
                step = new(unchecked(velocity.X + actor.Motion40.X), unchecked(actor.Lift + actor.Motion40.Y), unchecked(velocity.Z + actor.Motion40.Z)); // model +0xc/+0x10/+0x14
                actor.Direction106 = (ushort)direction;
            }
            else step = actor.Motion40;
            // 80082494 (the movement zone), then the walk surface's step (8007b814 / 8007bac0, SurfaceStep): it hands back
            // the step along the surface. The move itself commits after the controlled actor's step (80084a40).
            int heading = (direction & 0x8000) == 0 ? direction : actor.Direction106 & 0xfff;      // 80082d6c / 80082d8c
            blocked = !InsideZone(index, step) || SurfaceStep(index, ref step, heading) == -1;
        }
        if (stop)
        {
            animation = (short)actor.IdleAnimation;                                    // 80082f5c
            actor.Direction |= 0x8000;
        }
        if (stop || blocked)
        {
            actor.Fall = 0x10000;                                                      // +0xf0
            actor.Motion40 = default; step = default;
            actor.ObjectC = 0; actor.Object14 = 0;                                     // model +0xc / +0x14 (80082f8c)
            actor.Direction106 |= 0x8000;
        }
        entity.Flags4 &= ~0x1000u;
        if ((entity.Flags0 & 0x800) != 0)
        {
            // 80082fc0..8008303c: a jumping actor. Without the launch (800b2344 = 0) the model's speed word is its rate
            // +0x82 * 48 (* 96 running, animation 2) while it is off the ground (model y +6 != its ground +0x84),
            // else 0; the jump animation 800b2346 replaces the stand and material checks.
            if ((short)Host.LaunchEnabled == 0)
            {
                bool airborne = (short)(actor.ModelPosition.Y >> 16) != actor.Ground;           // 80082fd4: model +6 against +0x84
                actor.ModelSpeed = airborne ? (short)actor.Model82 * ((short)animation == 2 ? 0x60 : 0x30) : 0;
            }
            animation = (short)Host.LaunchAnimation;
        }
        else
        {
            if ((actor.Direction & 0x8000) != 0) animation = (short)actor.IdleAnimation;
            if ((Material(index) & 0x200000) != 0)                            // 8008305c: 80080968 again, after the move
            {
                // 80083074..800830a8: animation 6 either way (80083094 sits in the branch's delay slot); a standing actor
                // already playing it also gets +4 bit 0x1000.
                if ((actor.Direction & 0x8000) != 0 && (short)actor.Animation == 6) entity.Flags4 |= 0x1000;
                animation = 6;
            }
        }
        if ((short)actor.WalkAnimation != 0xff) animation = (short)actor.WalkAnimation;
        if ((short)actor.Animation != animation && (entity.Flags0 & 0x2000000) == 0)
        {
            actor.Animation = (ushort)animation;
            PlayAnimation(index);                                                      // 800830ec: 800821f4
        }
        if ((actor.Material & 0x100) != 0) step = step with { X = step.X >> 1, Z = step.Z >> 1 };
        actor.Velocity = step; actor.Motion40 = default;
        Host.ActorChanged(index, ActorChange.Direction);
    }

    /// <summary>
    /// 80081f80: the walk velocity of the direction (x by cos, z by -sin, low 12 bits cleared). A sprite actor (object flags
    /// bit 0x40 clear), or a model with +4 bit 0x2000 (rate 0x80000) or 0x80000 (rate 0x40000, and model +0x18 =
    /// 0x4000000 / +0x76), moves at ((rate / +0x76) &gt;&gt; 8) * 32, scaled by +0xf4 / +0xf8. Any other model turns to the
    /// direction (model +0x32) and moves at its own speed (80022974): ((model +0x18 &gt;&gt; 4) &lt;&lt; 8) / its rate (model +0xac
    /// bits 7..18, the +0x76 that 21 hands it through 80021bcc), cos and -sin &gt;&gt; 2, the product &gt;&gt; 6.
    /// </summary>
    private Fixed3 ModelVelocity(int index, int direction)
    {
        var entity = Entities[index]; var actor = Host.Actor(index);
        int angle = direction & 0xfff, rate;
        if ((entity.ObjectFlags & 0x40) == 0) rate = 0x40000;
        else if ((entity.Flags4 & 0x2000) != 0)
        {
            if ((entity.Flags4 & 0x20000) != 0)
            {
                // 80082158: the actor's own Gear slot (+0x12c bits 13..15) gives the velocity: -(+0x128 / +0x130) << 16.
                int slot = (int)(entity.Flags12C >> 13) & 7;
                return new(unchecked(-Host.RigWord(slot, 0x128) << 16) & ~0xfff, 0, unchecked(-Host.RigWord(slot, 0x130) << 16) & ~0xfff);
            }
            rate = 0x80000;
        }
        else if ((entity.Flags4 & 0x80000) != 0) { rate = 0x40000; actor.ModelSpeed = 0x4000000 / Speed(actor); }
        else
        {
            int modelRate = actor.ModelRate;
            if (modelRate == 0) throw Error($"actor {index}: model walk divides by its rate (model +0xac bits 7..18), which is 0");
            // 80021fe0: model +0x32 = the direction, then 80022974 writes the velocity +0x0c / +0x14 from +0x18.
            int speed = (actor.ModelSpeed >> 4 << 8) / modelRate;
            int mx = unchecked((Xeno.Battling.BattlingMath.Cos(angle) >> 2) * speed) >> 6;
            int mz = unchecked(-((Xeno.Battling.BattlingMath.Sin(angle) >> 2) * speed)) >> 6;
            actor.ModelHeading = (short)direction; actor.ObjectC = mx; actor.Object14 = mz;
            return new(mx & ~0xfff, 0, mz & ~0xfff);
        }
        int step = ((rate / Speed(actor)) >> 8) << 5;
        int x = unchecked((Xeno.Battling.BattlingMath.Cos(angle) * step >> 12) * actor.ScaleX);
        int z = unchecked((-(Xeno.Battling.BattlingMath.Sin(angle) * step) >> 12) * actor.ScaleZ);
        return new(x & ~0xfff, 0, z & ~0xfff);
    }

    /// <summary>
    /// 80082494: with +0x12c bit 0x1000 the stepped point (x + step x &gt;&gt; 16, z + step z &gt;&gt; 16) must lie inside the zone 17
    /// set: each edge (corner i, corner i+1, point) packed as (a &lt;&lt; 16) + b and handed to NormalClip (8004a70c) must not
    /// turn negative.
    /// </summary>
    private bool InsideZone(int index, Fixed3 step)
    {
        if ((Entities[index].Flags12C & 0x1000) == 0) return true;
        var at = Host.ActorPosition(index); var zone = Host.Actor(index).Zone;
        int point = unchecked(((unchecked(at.X + step.X) >> 16) << 16) + (unchecked(at.Z + step.Z) >> 16));
        int Corner(int i) => unchecked((zone[2 * i] << 16) + zone[2 * i + 1]);
        for (int edge = 0; edge < 4; edge++)
            if (BattlingMath.NormalClip(Corner(edge), Corner((edge + 1) & 3), point) < 0) return false;
        return true;
    }


    /// <summary>8008492c: -1 unless the actor stands still on its own layer: no surface flags 0x420000, 800adb98 clear, no
    /// velocity, 800adc0c = 1, no carrier (+0x74), +0 &amp; 0x401800 clear; then by +4 bits 1/2/4 and the layer +0x10.</summary>
    private int StillCheck(int index)
    {
        var entity = Entities[index]; var actor = Host.Actor(index);
        if ((actor.Material & 0x420000) != 0 || actor.Velocity != default || !ActorsSettled || actor.Carrier != 0xff || (entity.Flags0 & 0x401800) != 0) return -1;
        int layer = Host.ActorLayer(index);
        if ((entity.Flags4 & 1) != 0 && layer == 0) return -1;
        if ((entity.Flags4 & 2) != 0 && layer == 1) return -1;
        if ((entity.Flags4 & 4) == 0) return 0;
        return layer == 2 ? -1 : 0;
    }
}

/// <summary>The walk-to family (80099ac0): the actor's +0x104 is aimed at a point each frame and the per-frame actor update
/// walks it there.</summary>
public sealed partial class FieldInterpreter
{
    private void RegisterWalkTo()
    {
        Register(0x4a, static vm =>                                                           // 80099980: walk to x, z
        {
            var slot = vm.Entity.Current; slot.Flags &= 0xfe7fffff; slot.State = 0xffff;
            if (vm.WalkTo(0xffff)) vm.Advance(6);
        });
        Register(0x4b, static vm =>                                                           // 80098430: walk to x, z for at most +6 frames
        {
            var slot = vm.Entity.Current; slot.Flags &= 0xfe7fffff;
            if (slot.State == 0xffff) slot.State = (ushort)vm.ImmediateOrVariable(6);
            if (vm.WalkTo(vm.ImmediateOrVariable(6))) vm.Advance(8);
        });
        Register(0x52, static vm =>                                                           // 800980fc: walk to the actor of +1
        {
            var slot = vm.Entity.Current; slot.Flags = (slot.Flags & 0xfe7fffff) | 0x1000000; slot.State = 0xffff;
            if (vm.WalkTo(0xffff)) vm.Advance(2);
        });
        Register(0x53, static vm =>                                                           // 80098038: walk to the actor of +1, at most +2 frames
        {
            var slot = vm.Entity.Current; slot.Flags = (slot.Flags & 0xfe7fffff) | 0x1000000;
            if (slot.State == 0xffff) slot.State = (ushort)vm.ImmediateOrVariable(2);
            if (vm.WalkTo(vm.ImmediateOrVariable(2))) vm.Advance(4);
        });
        Register(0x4e, static vm => { vm.WalkFrom(1); vm.Entity.Current.State = 0xffff; if (vm.WalkTo(0xffff)) vm.Advance(6); });   // 80098370: x, z from where the walk began
        Register(0x4f, static vm =>                                                           // 80098274: the same, at most +6 frames
        {
            vm.WalkFrom(1); var slot = vm.Entity.Current;
            if (slot.State == 0xffff) slot.State = (ushort)vm.ImmediateOrVariable(6);
            if (vm.WalkTo(vm.ImmediateOrVariable(6))) vm.Advance(8);
        });
        Register(0x44, static vm =>                                                           // 80098184: along direction +1 from where the walk began, at most +3 frames
        {
            vm.WalkFrom(3); var slot = vm.Entity.Current;
            if (slot.State == 0xffff) slot.State = (ushort)vm.ImmediateOrVariable(3);
            if (vm.WalkTo(vm.ImmediateOrVariable(3))) vm.Advance(5);
        });
    }

    /// <summary>A walk relative to its start: on its first frame (slot mode 0) the slot takes <paramref name="mode"/> and +0xd0 /
    /// +0xd4 / +0xd8 the whole position (80098398..800983d0, 800981b4..800981d8).</summary>
    private void WalkFrom(int mode)
    {
        var slot = Entity.Current;
        if (((slot.Flags >> 23) & 3) != 0) return;
        slot.Flags = (slot.Flags & 0xfe7fffff) | ((uint)mode << 23);
        var at = Host.ActorPosition(Actor);
        Host.Actor(Actor).Step = new((short)(at.X >> 16), (short)(at.Y >> 16), (short)(at.Z >> 16));
    }

    private static int Root(int a) => Xeno.Battling.BattlingMath.SquareRoot0(unchecked((short)a * (short)a));                   // 80099a8c
    private static int Root(int a, int b) => Xeno.Battling.BattlingMath.SquareRoot0(unchecked((short)a * (short)a + (short)b * (short)b)); // 80099a4c

    /// <summary>
    /// 80099ac0(<paramref name="arrival"/>): the model's walk speed word (model +0x18; 0x8000000 / +0x76 with +4 bit 0x2000,
    /// else 0x4000000 / +0x76 once) gives the arrival radius (|speed &gt;&gt; 15| + 1). The target by the slot's mode (bits
    /// 23..24): 0 the operands x +1, z +3 (flags +5), 1 the same added to +0xd0 / +0xd8, 2 the actor of operand +1 (radius
    /// widened by both actors' +0x1e), 3 a step along direction operand +1 from +0xd0 / +0xd8. +0 |= 0x400000. While the
    /// slot's count (state) is nonzero and the target is beyond the radius, the count falls, +0x104/+0x106 aim at the target
    /// and the frame yields (false). Otherwise the actor stands (+0x104/+0x106 = +0x106, or +0x11c with +0 bit 0x8000,
    /// | 0x8000; with <paramref name="arrival"/> 0 it faces the target), the slot's state and mode reset and +0 loses
    /// 0x2200800 (true).
    /// </summary>
    public bool WalkTo(int arrival)
    {
        var entity = Entity; var actor = Host.Actor(Actor); var slot = entity.Current;
        if ((entity.Flags4 & 0x2000) != 0) actor.ModelSpeed = 0x8000000 / Speed(actor);
        else if (actor.ModelSpeed == 0) actor.ModelSpeed = 0x4000000 / Speed(actor);
        int radius = Root(actor.ModelSpeed >> 15) + 1, widen = 0;
        var position = Host.ActorPosition(Actor);
        int x0 = (short)(position.X >> 16), z0 = (short)(position.Z >> 16), x, z;
        switch ((slot.Flags >> 23) & 3)
        {
            case 0: { int flags = U8(5); x = Operand(1, flags, 0x80); z = Operand(3, flags, 0x40); break; }
            case 1: { int flags = U8(5); x = unchecked(Operand(1, flags, 0x80) + actor.Step.X); z = unchecked(Operand(3, flags, 0x40) + actor.Step.Z); break; }
            case 2:
            {
                int target = ActorOperand(1);
                if (target == 0xff) return true;                                    // 80099c54: returns 0 (done) and changes nothing
                Target(target, "walk to actor");
                widen = Root(unchecked(Host.Actor(target).Radius + actor.Radius));
                var at = Host.ActorPosition(target); x = (short)(at.X >> 16); z = (short)(at.Z >> 16);
                if (U8(1) == Host.ControlledActor) entity.Flags0 |= 0x200000;
                break;
            }
            default:
            {
                int angle = ImmediateOrVariable(1) & 0xfff;
                x = unchecked(actor.Step.X + (Xeno.Battling.BattlingMath.Cos(angle) << 12 >> 12));
                z = unchecked(actor.Step.Z + (-(Xeno.Battling.BattlingMath.Sin(angle) << 12) >> 12));
                break;
            }
        }
        int dx = unchecked(x - x0), dz = unchecked(z - z0);
        int distance = Root(dx, dz);
        entity.Flags0 |= 0x400000;
        ushort aim = (ushort)(-Host.Ratan2(dz, dx) & 0xfff);                          // 8007b694 on (dx, 0, dz)
        if (slot.State != 0 && radius + widen < distance)
        {
            slot.State = (ushort)(slot.State - 1);
            Yielded = true;
            actor.Direction = aim; actor.Direction106 = aim;
            Host.ActorChanged(Actor, ActorChange.Direction);
            return false;
        }
        ushort stand = arrival != 0 ? (ushort)(((entity.Flags0 & 0x8000) != 0 ? actor.Direction11C : actor.Direction106) | 0x8000) : aim;
        actor.Direction = stand; actor.Direction106 = stand;
        Host.ActorChanged(Actor, ActorChange.Direction);
        slot.State = 0xffff; slot.Flags &= 0xfe7fffff;
        entity.Flags0 &= 0xfddff7ff;
        return true;
    }

    private int Speed(FieldActor actor) => actor.AnimationSpeed != 0 ? actor.AnimationSpeed : throw Error("walk-to divides by the animation speed +0x76, which is 0");
}
