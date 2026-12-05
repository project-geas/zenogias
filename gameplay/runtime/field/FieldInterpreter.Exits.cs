// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Field;

/// <summary>
/// The exit opcode 47 (80092ea0): an exit actor's script (usually its contact entry) sends the controlled actor out of the
/// field. One handler; the walk goes through the host's one actor mover (the scene's walk surface and collision).
/// </summary>
public sealed partial class FieldInterpreter
{
    private void RegisterExits()
    {
        // 47 field entry (80092ea0): waits (yield, PC kept) while 800adbdc or 800adbe4 is clear or the field is busy
        // (800adb2c, 8004f308 == -1, 800adb90); then 800a0c4c (the controlled actor's +0 |= 0x80) and the exit walk
        // 80092894(0x3e0, 0, 0, 0). The PC stays on the 47 until the walk ends (+6).
        Register(0x47, static vm =>
        {
            var control = vm.Host.Control;
            if (control.Running == 0 || control.Ready == 0 || vm.Host.FieldBusy) { vm.Yielded = true; return; }
            int controlled = vm.Host.ControlledActor;
            if ((uint)controlled >= (uint)vm.Entities.Length) throw vm.Error($"47: the controlled actor {controlled} has no script entity");
            vm.Entities[controlled].Flags0 |= 0x80;   // 800a0c4c
            vm.ExitWalk(0x3e0);
        });
        // fe 68 x z flags (80092c20): the same gate as 47 (yield, PC kept); x (8009cf78, flags 0x80) and z (8009cfbc, 0x40);
        // 800b2350 keeps the controlled actor's +0 from the walk's first frame (80092d10..80092d5c); 800a0c4c sets its 0x80;
        // the walk 80092894(0, 1, x, z) to the point. On arrival (it returns 0) +0 loses 0x80 again unless the kept word
        // had it (80092d84..80092dd8), and 800b2350 = 0 (80092ddc). 7 bytes.
        Register(0x168, static vm =>
        {
            var control = vm.Host.Control;
            if (control.Running == 0 || control.Ready == 0 || vm.Host.FieldBusy) { vm.Yielded = true; return; }   // 80092c38..80092cb4
            int flags = vm.U8(6);
            int x = vm.Operand(2, flags, 0x80), z = vm.Operand(4, flags, 0x40);
            int controlled = vm.Host.ControlledActor;
            if ((uint)controlled >= (uint)vm.Entities.Length) throw vm.Error($"fe 68: the controlled actor {controlled} has no script entity");
            var entity = vm.Entities[controlled];
            if (control.WalkKeptFlags == 0) control.WalkKeptFlags = entity.Flags0;                  // 80092d18..80092d5c
            entity.Flags0 |= 0x80;                                                                   // 800a0c4c
            if (!vm.Walk(0, x, z)) return;
            if ((control.WalkKeptFlags & 0x80) == 0) vm.Entities[vm.Host.ControlledActor].Flags0 &= ~0x80u;   // 80092d84..80092dd8
            control.WalkKeptFlags = 0;                                                               // 80092ddc
        });
    }

    /// <summary>
    /// 80092894(angle, 0, 0, 0), the exit walk of the controlled actor (800b226c) as 47 runs it:
    /// 800b2176 = -1; the actor's +4 |= 0x38 and its drawn object's speed +0x18 = 0x80000 (8 units a frame). On the first
    /// run (800adbec still set) the change is recorded as 98 records it (80092f44: variables 4/6/8/0x12), with variable 2 =
    /// entry (operand 4) and 8004f34c = field (operand 2), 800adbec = 0. The goal is the running (exit) actor's point plus
    /// its forward vector (+0x60/+0x64) plus 40 units at its facing (field entity +0x52) + angle - 0x400: x + (rcos * 40)
    /// &gt;&gt; 12 (8003f8cc), z - (rsin * 40) &gt;&gt; 12 (8003f8b0). Within 16 units (2 * |8|, 80099a8c / 80099a4c) of
    /// it, or after 0x41 frames without moving (+0x6e counts frames the position equals +0x68..+0x6c), the actor stops
    /// (+0x104 / +0x106 = +0x106 | 0x8000, speed 0, animation 0 through 800821f4), its running slot's state becomes 0xffff
    /// (flags &amp; 0xfe7fffff), +0 loses 0x200000, +0x6e = 0 and the PC moves past the 47 (+6). Otherwise it walks
    /// towards the goal: +0x104 / +0x106 = -ratan2(dz, dx) &amp; 0xfff (8007b694). Either way the frame ends (800b00c0).
    /// </summary>
    private void ExitWalk(int angle) => Walk(angle, null, null);

    /// <summary>80092894(angle, mode, x, z). Mode 0 (<paramref name="x"/> null) is <see cref="ExitWalk"/>; mode 1 (fe 68)
    /// walks to the point (x, z) instead of the exit actor's goal, skips the lifecycle yield and the field-change record,
    /// clears +4's 0x38 again on arrival (80092b08..80092b1c), and while walking undoes the fe prefix's advance (80092bc4..
    /// 80092be4: the PC stays on the fe). Arrival adds 6 past the opcode byte (80092b34). Returns whether the actor
    /// arrived.</summary>
    private bool Walk(int angle, int? x, int? z)
    {
        bool point = x is not null;
        var control = Host.Control;
        control.PlayerHold = -1;                                                             // 800928e4
        int controlled = Host.ControlledActor;
        var entity = Entities[controlled]; var walker = Host.Actor(controlled);
        entity.Flags4 |= 0x38;                                                               // 8009291c
        walker.ObjectSpeed = 0x80000;                                                        // 80092924
        var here = Host.ActorPosition(controlled).Integer;
        int x0 = (short)here.X, z0 = (short)here.Z;                                          // +0x22 / +0x2a
        if (!point && (control.Running == 0 || control.Ready == 0)) Yielded = true;          // 80092938..80092964
        if (!point && control.Exit != 0)                                                     // 80092968: record once
            RequestFieldChange(ImmediateOrVariable(2), ImmediateOrVariable(4));
        int goalX, goalZ;
        if (point) { goalX = x!.Value; goalZ = z!.Value; }                                  // 80092a44 (a2 / a3)
        else
        {
            var exit = Host.Actor(Actor); var place = Host.ActorPosition(Actor).Integer;
            int facing = (short)exit.RotationY + angle - 0x400;
            goalX = (short)(exit.ForwardX + (short)place.X) + ((Xeno.Battling.BattlingMath.Cos(facing) * 40) >> 12);
            goalZ = (short)(exit.ForwardZ + (short)place.Z) + (-(Xeno.Battling.BattlingMath.Sin(facing) * 40) >> 12);
        }
        int dx = goalX - x0, dz = goalZ - z0;
        int distance = Root(dx, dz);                                        // 80099a4c: Square0 of the s16 differences (lwc2 to IR1/IR2), SquareRoot0
        bool arrived = distance <= 16;                                                       // 80092a60: 2 * 80099a8c(8)
        if (!arrived)
        {
            if (walker.Previous == here) walker.StuckFrames++; else walker.StuckFrames = 0;   // 80092b40..80092b90 (+0x68: ActorFrame)
            arrived = (short)walker.StuckFrames >= 0x41;
        }
        Yielded = true;
        if (arrived)
        {
            ushort stand = (ushort)(walker.Direction106 | 0x8000);
            walker.Direction = stand; walker.Direction106 = stand;                           // 80092a6c..80092a7c
            walker.ObjectSpeed = 0; walker.Animation = 0;                                    // 80092a80, 80092a84
            Host.ActorChanged(controlled, ActorChange.Direction);
            PlayAnimation(controlled);                                                       // 800821f4
            var slot = entity.Current;
            slot.State = 0xffff; slot.Flags &= 0xfe7fffff;                                   // 80092ad8..80092af8
            entity.Flags0 &= ~0x200000u;                                                     // 80092b04
            if (point) entity.Flags4 &= ~0x38u;                                              // 80092b08..80092b1c
            walker.StuckFrames = 0;                                                          // 80092b28
            Advance(point ? 7 : 6);
            return true;
        }
        ushort heading = (ushort)(-Host.Ratan2(dz, dx) & 0xfff);                             // 8007b694
        walker.Direction = heading; walker.Direction106 = heading;
        Host.ActorChanged(controlled, ActorChange.Direction);
        return false;
    }
}
