// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Battle;

/// <summary>Control flow, waits, counters and resume cursors of the Gear interpreter (battle overlay addresses; the field
/// mecha module's copies at 801e3d84.. are the same code).</summary>
public sealed partial class GearVm
{
    partial void RegisterFlow()
    {
        // 00 800ab114: stays on itself (s3 = s5) and yields.
        Set(0x00, static (_, f) => f.Wait());
        // 01 800ab11c: on the start run (flags -1) waits; else +40 += the frame's updates and the instruction waits while
        // +40 < operand (signed); once it passes +40 = 0 and the frame's step is spent (sp+140 = 0).
        Set(0x01, static (c, f) =>
        {
            if (f.Flags == -1) { f.Wait(); return; }
            int limit = f.S16();
            c.Set16(0x40, c.U16(0x40) + f.Step);
            if (c.S16(0x40) < limit) { f.Wait(); return; }
            c.Set16(0x40, 0); f.Step = 0;
        });
        // 20 800ac030: waits on the start run and while the update's flag 100h is set.
        Set(0x20, static (_, f) => { if (f.Flags == -1 || (f.Flags & 0x100) != 0) f.Wait(); });
        // 21 800ac058: +3c = argument (the group the next update reports in flag 1); waits on the start run and while
        // flag 1 is set.
        Set(0x21, static (c, f) => { c.Group = f.Argument; if (f.Flags == -1 || (f.Flags & 1) != 0) f.Wait(); });
        // 22 800ac088: counts +42 per run in which its flag is set (argument ff: flag 400h; else +3c = argument and flag
        // 4) until the operand; then +42 = 0 and on.
        Set(0x22, static (c, f) =>
        {
            if (f.Flags == -1) { f.Wait(); return; }
            int limit = f.S16();
            int flag = 0x400;
            if (f.Argument != 0xff) { c.Group = f.Argument; flag = 4; }
            if ((f.Flags & flag) == 0) { f.Wait(); return; }
            c.Set16(0x42, c.U16(0x42) + 1);
            if (c.U16(0x42) < limit) { f.Wait(); return; }
            c.Set16(0x42, 0);
        });
        // 24 800ac184: +34 = argument bit 0 (the Gear's update and drawing switch).
        Set(0x24, static (c, f) => c.Set8(0x34, f.Argument & 1));
        // 28/29 800ac560: the distance to the goal (800aeef8) over +8e (+8e = 1 when 0); the operand names a record (low
        // byte) and a group (high byte): while the record's rotation track (+70, its +10) or else translation track (+74)
        // is not in that group the instruction waits; then 28 passes while the quotient is below the argument, 29 once
        // it is not.
        Handler distanceTrack = (c, f) =>
        {
            int distance = Distance(c);
            if (c.S16(0x8e) == 0) c.Set16(0x8e, 1);
            int word = f.U16(), record = word & 0xff, group = word >> 8;
            int quotient = Divide(distance, c.S16(0x8e));
            var skeleton = c.Skeleton; bool tracked;
            if (skeleton.Track(record, 0) is { } rotation) tracked = rotation.S16(0x10) == group;
            else tracked = skeleton.Track(record, 1) is { } translation && translation.S16(0x10) == (group & 0xff);
            if (!tracked) { f.Wait(); return; }
            bool below = quotient < f.Argument;
            if (f.Opcode == 0x28 ? !below : below) f.Wait();
        };
        Set(0x28, distanceTrack); Set(0x29, distanceTrack);
        // 2a/2b 800ac660/800ac684: 2a passes while the goal distance is below +8e, 2b while +8e is below it.
        Set(0x2a, static (c, f) => { if (!(Distance(c) < c.S16(0x8e))) f.Wait(); });
        Set(0x2b, static (c, f) => { if (!(c.S16(0x8e) < Distance(c))) f.Wait(); });
        // 2c/2d 800ac6a8: the same against the root's distance to the operand point (three s16).
        Set(0x2c, static (c, f) => { if (!(PointDistance(c, f) < c.S16(0x8e))) f.Wait(); });
        Set(0x2d, static (c, f) => { if (!(c.S16(0x8e) < PointDistance(c, f))) f.Wait(); });
        // 2e 800ac758: +48 = +8e; with an argument +4c = the instruction + s16 operand (taken when the goal distance
        // reaches +48, 800aafa8), else +4c cleared.
        Set(0x2e, static (c, f) => { c.Set16(0x48, c.U16(0x8e)); int offset = f.S16(); c.ConditionResume = f.Argument != 0 ? f.Start + offset : -1; });
        // 30 800ac7ac: clears its own operand word (a loop counter in the program) and goes on.
        Set(0x30, static (_, f) => { f.Program[f.Cursor] = 0; f.Program[f.Cursor + 1] = 0; f.Cursor += 2; });
        // 31 800ac7b8: the counter instruction at the instruction + s16: its argument is the limit, its operand the count;
        // the count += 1 and while it is below the limit the program goes on after the counter instruction.
        Set(0x31, static (_, f) =>
        {
            int target = f.Start + f.S16();
            if (target < 0 || target + 4 > f.Program.Length) throw new GearProgramException($"Gear 31 at 0x{f.Start:x}: its counter 0x{target:x} is outside the program.");
            int limit = f.Program[target + 1];
            int count = (short)(f.Program[target + 2] | f.Program[target + 3] << 8) + 1;
            f.Program[target + 2] = (byte)count; f.Program[target + 3] = (byte)(count >> 8);
            if ((short)count < limit) f.Cursor = target + 4;
        });
        // 32 800ac80c -> 800ad704: jump to the instruction + s16.
        Set(0x32, static (_, f) => { int offset = f.S16(); f.Cursor = f.Start + offset; });
        // 34 800ac838: jump to the instruction + s16 while +22 is clear.
        Set(0x34, static (c, f) => { int offset = f.S16(); if (c.U8(0x22) == 0) f.Cursor = f.Start + offset; });
        // 35 800ac85c: jump to the instruction + s16 (800adea8) unless the kernel random (8003fa38) is below 4000h.
        Set(0x35, (_, f) => { int offset = f.S16(); if (Host.Random() >= 0x4000) f.Cursor = f.Start + offset; });
        // 36 800ac880: timer: +44 = 0, +46 = operand; with an argument +50 = the instruction + s16 (taken when +44
        // reaches +46), else cleared.
        Set(0x36, static (c, f) => { c.Set16(0x44, 0); c.Set16(0x46, f.U16()); int offset = f.S16(); c.TimerResume = f.Argument != 0 ? f.Start + offset : -1; });
        // 37 800ac8c0: landing: with an argument +54 = the instruction + s16 (taken when the root falls below the
        // ground), else cleared.
        Set(0x37, static (c, f) => { int offset = f.S16(); c.LandingResume = f.Argument != 0 ? f.Start + offset : -1; });
        // 5c 800ad550: jump to the instruction + s16 when the root position equals the goal (+88..+8c).
        Set(0x5c, static (c, f) =>
        {
            int offset = f.S16(); var s = c.Skeleton;
            if (c.S16(0x88) == s.S32(0, GearSkeleton.Translation) && c.S16(0x8a) == s.S32(0, GearSkeleton.Translation + 4) && c.S16(0x8c) == s.S32(0, GearSkeleton.Translation + 8)) f.Cursor = f.Start + offset;
        });
        // 63 800ad6dc: call: +9a = -1, +98 = +9c = 0, +9e = argument, +a0 = the next instruction; jump to the instruction
        // + s16 (the sub-timeline 800ae2a4 resumes +a0).
        Set(0x63, static (c, f) =>
        {
            int offset = f.S16();
            c.Set16(0x9a, -1); c.Set16(0x98, 0); c.Set16(0x9c, 0); c.Set16(0x9e, f.Argument);
            c.CallReturn = f.Cursor; c.TimelineData = null; f.Cursor = f.Start + offset;
        });
        // 64 800ad714: +3e = operand.
        Set(0x64, static (c, f) => c.Set16(0x3e, f.U16()));
    }

    private static void GoalDelta(GearController c, out int dx, out int dy, out int dz)
    {
        var s = c.Skeleton;
        dx = c.S16(0x88) - s.S32(0, GearSkeleton.Translation);
        dy = c.S16(0x8a) - s.S32(0, GearSkeleton.Translation + 4);
        dz = c.S16(0x8c) - s.S32(0, GearSkeleton.Translation + 8);
    }

    /// <summary>800aeef8: SquareRoot0 (80048c4c) of the squared distance from the root (+5c..+64) to the goal (+88..+8c).</summary>
    public static int Distance(GearController c)
    {
        GoalDelta(c, out int dx, out int dy, out int dz);
        return Root(unchecked(dx * dx + dy * dy + dz * dz));
    }

    private static int Root(int square) => Xeno.Battling.BattlingMath.SquareRoot0(square);

    /// <summary>800ac6a8: the root's distance to the operand point (three s16).</summary>
    private static int PointDistance(GearController c, GearRunFrame f)
    {
        var s = c.Skeleton;
        int dx = f.S16() - s.S32(0, GearSkeleton.Translation), dy = f.S16() - s.S32(0, GearSkeleton.Translation + 4), dz = f.S16() - s.S32(0, GearSkeleton.Translation + 8);
        return Root(unchecked(dx * dx + dy * dy + dz * dz));
    }

    /// <summary>MIPS div (toward zero); a zero divisor is retail's break 7.</summary>
    public static int Divide(int value, int divisor)
    {
        if (divisor == 0) throw new GearProgramException("Gear interpreter division by zero (break 7).");
        if (divisor == -1 && value == int.MinValue) return value;
        return value / divisor;
    }
}
