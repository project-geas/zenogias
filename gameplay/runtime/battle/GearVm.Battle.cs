// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Battle;

/// <summary>The Gear handlers that read and change battle state through the host: the action's end, the effect bundle,
/// targets and combatant places, the goal selectors (+58 / 800aef68), the request queue, messages (battle overlay
/// addresses).</summary>
public sealed partial class GearVm
{
    partial void RegisterBattle()
    {
        FrameAdjust = Follow;
        // 02 800ab180: with the action flag +35 set, waits while the battle is pending (800bf6f8), then ends the action
        // (800ab1d8: +35 = 0, 80080c6c); without it the run ends the action after the cursor is stored (sp+158 ->
        // 800b9258).
        Set(0x02, (c, f) =>
        {
            if (c.U8(0x35) == 0) { f.ActionEnded = true; return; }
            if (Host.Pending() != 0) { f.Wait(); return; }
            EndAction(c);
        });
        // 03 800ab1b0: with +35 set, waits while pending, then ends the action (800ab1d8); else goes on.
        Set(0x03, (c, f) =>
        {
            if (c.U8(0x35) == 0) return;
            if (Host.Pending() != 0) { f.Wait(); return; }
            EndAction(c);
        });
        // 04 800ab1fc: unless a bundle is loaded (+0c), loads Gear effect bundle 800c3530[operand] + argument.
        Set(0x04, (c, f) => { int index = f.S16(); if (c.Bundle == null) c.Bundle = Host.LoadBundle(index, f.Argument); });
        // 05 800ab284: prepares the loaded bundle once the disc is idle (+23 = 1, the instruction stays), then waits for
        // the disc again and goes on (+23 = 0). Without a bundle, or once prepared (+18), it goes on.
        Set(0x05, (c, f) =>
        {
            if (c.U8(0x23) != 0)
            {
                if (Host.DiscBusy()) { f.Wait(); return; }
                c.Set8(0x23, 0); return;
            }
            if (c.Bundle == null || Host.BundlePrepared(c)) return;
            if (!Host.DiscBusy()) { Host.PrepareBundle(c); c.Set8(0x23, 1); }
            f.Wait();
        });
        // 06 800ab44c -> 800b0060: releases the bundle (+63 = 0, +0c = +18 = 0).
        Set(0x06, (c, f) => FreeBundle(c));
        // 07 800ab45c: 8002a498(0).
        Set(0x07, (_, _) => Host.StopEffectSounds());
        // 14 800ab778: operand low byte selects the Gear whose programs are used (800af438), the high byte the animation;
        // the argument selects the Gear that starts it (800aa934); with argument fd the own queue (+2b) is off for the
        // start and the run leaves without storing its cursor (800adee8). +2b is restored after.
        Set(0x14, (c, f) =>
        {
            int word = f.U16(), source = Select(c, word & 0xff), animation = word >> 8;
            int slot = Select(c, f.Argument);
            int held = c.U8(0x2b);
            if (f.Argument == 0xfd) c.Set8(0x2b, 0);
            // The mask 1 << slot (u16) visits slots 0..12; 800aa934 does nothing for a missing Gear or program source.
            if (slot < 13 && Host.Gear(slot) is { } target && ((word & 0xff) == 0xff ? target : Host.Gear(source)) is { } programs)
            {
                try { StartFrom(target, programs, animation); }
                catch (GearProgramException error) { throw new GearProgramException($"14 in {c.Name} (slot {c.Slot}) animation {c.Animation:x} word {word:x4} argument {f.Argument:x}, 800c3e30 {Host.Targets:x}, 800c3d40 {Host.ActingGear:x}: {error.Message}"); }
            }
            c.Set8(0x2b, held);
            if (f.Argument == 0xfd) f.Left = true;
        });
        // 1f 800abff4: the Gear the selector names from the run's own controller (sp+148, 800af438) becomes the one the
        // following instructions act on (s4), when it exists.
        Set(0x1f, (c, f) =>
        {
            var original = f.Original ?? c;
            if (Host.Gear(Select(original, f.Argument) & 0xff) is { } other) f.Controller = other;
        });
        // 2f 800ac794: waits while the battle is pending (800bf6f8).
        Set(0x2f, (_, f) => { if (Host.Pending() != 0) f.Wait(); });
        // 33 800ac818: jump to the instruction + s16 while 800d36b8 is set.
        Set(0x33, (_, f) => { int offset = f.S16(); if (Host.JumpFlag) f.Cursor = f.Start + offset; });
        // 3a 800ac984: unless the next action record (800aa7dc(2)) is feh, +22 is set and +35 clear (then on), waits while
        // the battle is pending.
        // Both ways end in going on when nothing is pending, and the record only decides with +22 set and +35 clear, so
        // it is read only then (800aa7dc only reads).
        Set(0x3a, (c, f) =>
        {
            if (Host.Pending() == 0) return;
            if (c.U8(0x22) != 0 && c.U8(0x35) == 0 && (Host.NextActionKind(2) & 0xff) != 0xfe) return;
            f.Wait();
        });
        // 3b 800ac9d4: jump to the instruction + s16 when the Gear's slot bit of 800c48e8 is set.
        Set(0x3b, (c, f) => { int offset = f.S16(); if (((Host.SlotMask >> c.Slot) & 1) != 0) f.Cursor = f.Start + offset; });
        // 3e 800acaa0: over the targets (800c3e30) the action result kinds (table 80070744: 0/1 -> 0, 2/3/5 -> 5, else 4):
        // with an argument below 8 every target's kind must equal it; with 8 every target must have a Gear whose +4a
        // bit 1 is set; then jump to the instruction + s16.
        Set(0x3e, (c, f) =>
        {
            bool all = true; int targets = Host.Targets;
            for (int slot = 0; slot < 13; slot++)
            {
                if (((targets >> slot) & 1) == 0) continue;
                int result = Host.ActionResult(slot) & 0xff;
                int kind = result switch { 0 or 1 => 0, 2 or 3 or 5 => 5, _ => 4 };
                if (kind != f.Argument && f.Argument < 8) all = false;
                if (f.Argument == 8 && (Host.Gear(slot) is not { } gear || (gear.U16(0x4a) & 2) == 0)) all = false;
            }
            int offset = f.S16();
            if (all) f.Cursor = f.Start + offset;
        });
        // 3c 800aca04: word = ticks << 8 | sound; the argument names the set (800ae220).
        Set(0x3c, (c, f) => { int word = f.U16(); Host.FadeSound(c, f.Argument, word & 0xff, word >> 8); });
        // 3f 800acbcc: 800bf6cc (the running action's hit publication); a Perfect Works build then clears 800c2048.
        Set(0x3f, (_, _) => { Host.HitCue(); Host.ClearCameraSkip(); });
        // 4a 800ace70: argument fb: the root moves toward the goal to +8e from it (each axis goal + d*+8e/(distance+1));
        // else the root x/z = the selected combatant's home (800c3eb0 +0e/+10, u16).
        Set(0x4a, (c, f) =>
        {
            var s = c.Skeleton;
            if (f.Argument == 0xfb)
            {
                int dx = s.S32(0, GearSkeleton.Translation) - c.S16(0x88), dy = s.S32(0, GearSkeleton.Translation + 4) - c.S16(0x8a), dz = s.S32(0, GearSkeleton.Translation + 8) - c.S16(0x8c);
                int distance = Root(unchecked(dx * dx + dy * dy + dz * dz)) + 1, reach = c.S16(0x8e);
                s.Set32(0, GearSkeleton.Translation, c.S16(0x88) + Divide(unchecked(dx * reach), distance));
                s.Set32(0, GearSkeleton.Translation + 4, c.S16(0x8a) + Divide(unchecked(dy * reach), distance));
                s.Set32(0, GearSkeleton.Translation + 8, c.S16(0x8c) + Divide(unchecked(dz * reach), distance));
                return;
            }
            var home = Host.Home(Select(c, f.Argument));
            s.Set32(0, GearSkeleton.Translation, home.X & 0xffff); s.Set32(0, GearSkeleton.Translation + 8, home.Z & 0xffff);
        });
        // 4f 800ad0f0: forward speed +80 = half the distance to the goal over the argument (1 when 0) updates, in the
        // root's scale (+1c * root scale z); negated when the goal lies behind the heading (ratan2 of the goal direction
        // minus +56, +400h, 12 bits, below 800h).
        Set(0x4f, (c, f) =>
        {
            var s = c.Skeleton;
            GoalDelta(c, out int dx, out int dy, out int dz);
            int ticks = f.Argument == 0 ? 1 : f.Argument;
            int step = Divide(Root(unchecked(dx * dx + dy * dy + dz * dz)), ticks);
            int scale = c.MotionScale * s.S16(0, GearSkeleton.Scale + 4) >> 12;
            int speed = Divide(step << 12, scale);
            c.Set16(0x80, PsxMath.Half(speed));
            int angle = Atan(-dx, -dz);
            if ((((angle - s.U16(0, GearSkeleton.Rotation + 2)) + 0x400) & 0xfff) < 0x800) c.Set16(0x80, -c.U16(0x80));
        });
        // 51 800ad25c: +58 = 0; the goal = the selected combatant's home (800c3eb0 +0e, +12, +10).
        Set(0x51, (c, f) =>
        {
            c.Set16(0x58, 0);
            var home = Host.Home(Select(c, f.Argument));
            c.Set16(0x88, home.X); c.Set16(0x8a, home.Y); c.Set16(0x8c, home.Z);
        });
        // 52 800ad2bc: +58 = argument, +5a (record), +64..+68 (offset) = the operands; with an argument 800aef68 at once.
        Set(0x52, (c, f) =>
        {
            c.Set16(0x58, f.Argument); c.Set16(0x5a, f.U16()); c.Set16(0x64, f.U16()); c.Set16(0x66, f.U16()); c.Set16(0x68, f.U16());
            if (f.Argument != 0) Follow(c);
        });
        // 53 800ad2fc: the goal's y = the ground under the goal (800a579c scan, 800a5870; 0 off the ground).
        Set(0x53, (c, _) => { var (_, height) = Host.Ground(c.S16(0x88), 0, c.S16(0x8c), -1); c.Set16(0x8a, height); });
        // 54 800ad338 / 55 800ad370: +8e = / += operand * (+1c * root scale z >> 12) >> 12; 56 800ad3a8: +8e += operand.
        Set(0x54, static (c, f) => c.Set16(0x8e, Reach(c, f.S16())));
        Set(0x55, static (c, f) => c.Set16(0x8e, c.U16(0x8e) + Reach(c, f.S16())));
        Set(0x56, static (c, f) => c.Set16(0x8e, c.U16(0x8e) + f.U16()));
        // 57 800ad3c0: +8e += the selected Gear's radius (800aa650).
        Set(0x57, (c, f) => c.Set16(0x8e, c.U16(0x8e) + Radius(Select(c, f.Argument))));
        // 58 800ad3f0: +58 = argument, +5a = +64..+68 = 0; with an argument 800aef68 at once.
        Set(0x58, (c, f) =>
        {
            c.Set16(0x58, f.Argument); c.Set16(0x5a, 0); c.Set16(0x64, 0); c.Set16(0x66, 0); c.Set16(0x68, 0);
            if (f.Argument != 0) Follow(c);
        });
        // 59 800ad424 / 5a 800ad468: +58 = 0; the goal = arena point +482 / +47c of entry `argument` (12 bytes each).
        Set(0x59, (c, f) => ArenaGoal(c, 0x482 + f.Argument * 12));
        Set(0x5a, (c, f) => ArenaGoal(c, 0x47c + f.Argument * 12));
        // 5b 800ad4ac: the request queue +2b: argument 1 holds requests (+2b = 1) unless some are queued; 2 releases it
        // and starts the queued requests in order (800aa934 from the requesting Gear's programs), then the run leaves
        // without storing its cursor (800adee8) when any were queued; other arguments set +2b.
        Set(0x5b, (c, f) =>
        {
            int count = c.U8(0x2b);
            if (f.Argument == 1 && count >= 2) return;
            c.Set8(0x2b, f.Argument);
            if (f.Argument != 2) return;
            c.Set8(0x2b, 0);
            if (count < 2) return;
            for (int index = 1; index < count; index++)
            {
                int source = c.U8(0x2b + index), animation = c.U8(0x2f + index);
                StartFrom(c, Host.Gear(source) ?? throw new GearProgramException($"Gear 5b at 0x{f.Start:x}: queued request from slot {source}, which has no Gear."), animation);
            }
            f.Left = true;
        });
        // 5d 800ad5a0: skeleton record (s16 operand) +52 = argument.
        Set(0x5d, static (c, f) => { int record = f.S16(); c.Skeleton.Set16(record, 0x52, f.Argument); });
        // 5e 800ad5d4: +1c (motion scale) = operand; 5f 800ad5e8: +4a = operand.
        Set(0x5e, static (c, f) => c.Set16(0x1c, f.U16()));
        Set(0x5f, static (c, f) => c.Set16(0x4a, f.U16()));
        // 60 800ad5fc: the goal = the middle of the Gear's station (800c3eb4[slot]) in the arena table +100 (8 bytes
        // each: x0 z0 x1 z1), y 0.
        Set(0x60, (c, _) =>
        {
            int at = 0x100 + Host.Station(c.Slot) * 8;
            c.Set16(0x8a, 0);
            c.Set16(0x88, (Host.ArenaWord(at) + Host.ArenaWord(at + 4)) >> 1);
            c.Set16(0x8c, (Host.ArenaWord(at + 2) + Host.ArenaWord(at + 6)) >> 1);
        });
        // 61 800ad660: jump to the instruction + s16 when 800885d0(slot) is set.
        Set(0x61, (c, f) => { int offset = f.S16(); if ((Host.StationFlag(c.Slot) & 0xff) != 0) f.Cursor = f.Start + offset; });
        // 6c 800add34: waits while the disc is busy (800286cc).
        Set(0x6c, (_, f) => { if (Host.DiscBusy()) f.Wait(); });
        // 6d 800add4c: +38 = argument bit 0.
        Set(0x6d, static (c, f) => c.Set8(0x38, f.Argument & 1));
        // 6e 800add58: waits while the selected Gear's +38 equals operand bit 0.
        Set(0x6e, (c, f) => { int slot = Select(c, f.Argument); int value = f.U16(); if (Host.Gear(slot) is { } gear && gear.U8(0x38) == (value & 1)) f.Wait(); });
        // 6f 800adda8: +3a = the target mask 800c3e30 with an argument, else -1.
        Set(0x6f, (c, f) => c.Set16(0x3a, f.Argument != 0 ? Host.Targets : -1));
        // 70 800addcc: when +3a equals the target mask, jump to the instruction + s16 and yield (800adeb8); else on.
        Set(0x70, (c, f) => { int offset = f.S16(); if (c.S16(0x3a) == Host.Targets) { f.Cursor = f.Start + offset; f.Running = false; } });
        // 71 800addf8: without an argument 800d39e4 = operand (the ability resource 73 casts).
        Set(0x71, (_, f) => { int id = f.U16(); if (f.Argument == 0) Host.AbilityResource = id; });
        // 72 800ade1c: yields past itself once the requested resource is cast (800591b1), else waits on itself.
        Set(0x72, (_, f) => { if (Host.AbilityCast) f.Running = false; else f.Wait(); });
        // 73 800ade38: yields after requesting the cast of resource 800d39e4 (800b8054).
        Set(0x73, (_, f) => { f.Running = false; Host.RequestAbility(Host.AbilityResource); });
        // 74 800ade50: 800bf998, then the run leaves without storing its cursor.
        Set(0x74, (_, f) => { Host.ProgramEnded(); f.Left = true; });
    }

    /// <summary>800ab1d8: the action ends (80059464 = 800591ac = 0, 80080c6c(slot)) and +35 = 0.</summary>
    private void EndAction(GearController c) { c.Set8(0x35, 0); Host.EndAction(c.Slot); }

    /// <summary>800aa934 with a program source: <paramref name="target"/> runs <paramref name="animation"/> of
    /// <paramref name="source"/>'s tables.</summary>
    private void StartFrom(GearController target, GearController source, int animation) => Start(target, animation, Host.Targets, source);

    /// <summary>800af438: a Gear selector: ff the first target (800c3e30), fe the acting Gear (800c3d40), fd/f9 this
    /// Gear's slot (+20), fc its owner (+21), fa 1fh, f8/f7 slot*2 + 0dh/0eh, else the byte itself.</summary>
    private int Select(GearController c, int selector)
    {
        switch (selector & 0xff)
        {
            case 0xff: { int targets = Host.Targets, slot = 0; while (slot < 13 && ((targets >> slot) & 1) == 0) slot++; return slot; }
            case 0xfe: return Host.ActingGear & 0xff;
            case 0xfd: case 0xf9: return c.Slot;
            case 0xfc: return c.U8(0x21);
            case 0xfa: return 0x1f;
            case 0xf8: return (c.Slot * 2 + 0xd) & 0xff;
            case 0xf7: return (c.Slot * 2 + 0xe) & 0xff;
            default: return selector & 0xff;
        }
    }

    /// <summary>800aa650 of a slot: its Gear's radius, 0 without a Gear.</summary>
    private int Radius(int slot) => Host.Gear(slot)?.Radius() ?? 0;

    private static int Reach(GearController c, int value) => value * (c.MotionScale * c.Skeleton.S16(0, GearSkeleton.Scale + 4) >> 12) >> 12;

    private void ArenaGoal(GearController c, int offset)
    {
        c.Set16(0x58, 0);
        c.Set16(0x88, Host.ArenaWord(offset)); c.Set16(0x8a, Host.ArenaWord(offset + 2)); c.Set16(0x8c, Host.ArenaWord(offset + 4));
    }

    private int Atan(int a, int b) => (Arctangent ?? throw new GearProgramException("The Gear interpreter needs the kernel arctangent (8004b32c).")).Atan2(a, b);

    /// <summary>
    /// 800aef68 (every run while +58 is set, and 52/58 at once): the goal follows a Gear. +58 selects it (ff the first
    /// bit of +10a, fe 800c3d40, fd +20, fc +21, fa 1fh, 1..7fh slot +58-1, else slot 0). For another Gear the goal is
    /// the offset +64..+68 carried through its root drawing matrix (+0c) or, with a record +5a, that record's matrix
    /// composed on it (8004931c), as RotTrans; the root's rotation track (+70) of kind 7/8 takes it as its target. For
    /// this Gear or a slot without one, the goal is that slot's home (800c3eb0 + slot*1ch +0e/+12/+10, read as halfwords:
    /// past the eleven combatants, e.g. slot 0dh for an empty +10a, those bytes lie in the action records 800c3fe8).
    /// </summary>
    private void Follow(GearController c)
    {
        int selector = c.S16(0x58), slot = 0;
        if (selector == 0xff) { int mask = c.U16(0x10a); while (slot < 13 && ((mask >> slot) & 1) == 0) slot++; }
        if (selector == 0xfe) slot = Host.ActingGear & 0xffff;
        if (selector == 0xfd) slot = c.Slot;
        if (selector == 0xfc) slot = c.U8(0x21);
        if (selector == 0xfa) slot = 0x1f;
        if ((uint)(selector - 1) < 0x7f) slot = selector - 1;
        if (Host.Gear(slot) is { } other && slot != c.Slot)
        {
            var s = other.Skeleton; var matrix = s.Matrix(0, 0x0c);
            int record = c.S16(0x5a);
            if (record != 0) Xeno.Battling.BattlingMath.Compose(matrix, s.Matrix(record, 0x2c), out matrix);
            var point = Xeno.Battling.BattlingMath.ApplyShort(matrix, c.S16(0x64), c.S16(0x66), c.S16(0x68), true);
            c.Set16(0x88, point.X); c.Set16(0x8a, point.Y); c.Set16(0x8c, point.Z);
            if (c.Skeleton.Track(0, 0) is { } track && (uint)(track.U8(2) - 7) < 2)
            {
                track.Set16(0xa, point.X); track.Set16(0xc, point.Y); track.Set16(0xe, point.Z);
            }
            return;
        }
        var home = Host.Home(slot);
        c.Set16(0x88, home.X); c.Set16(0x8a, home.Y); c.Set16(0x8c, home.Z);
    }

    /// <summary>800b0060: a loaded bundle (+0c) is given back: its sound set unregistered when +63 (8003852c), +63 = 0, the
    /// buffer freed (800320e8), +0c = +18 = 0. Called by 06, 800a9ff0 and 800b136c.</summary>
    public void FreeBundle(GearController c)
    {
        if (c.Bundle == null) return;
        Host.ReleaseBundle(c); c.Set8(0x63, 0); c.Bundle = null;
    }
}
