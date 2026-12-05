// SPDX-License-Identifier: AGPL-3.0-only
using System.Buffers.Binary;
using System;

namespace Xeno.Battle;

/// <summary>Opcode handlers of the battle effect VM. Each names its retail routine; s1 in the comments is the operand
/// pointer (instruction + 1).</summary>
public sealed partial class BattleEffectVm
{
    static BattleEffectVm()
    {
        RegisterAimAndPins(); RegisterFacingAndMotion(); RegisterModules(); RegisterShatter(); RegisterRibbon(); RegisterAbilitySubs(); RegisterLateOpcodes(); RegisterVramSubs();
        // ---- program flow ----
        // 80 800c1dbc: clear the end state (+a8 &= cfffffff); the cycle callback +68, or else the default animation +b0.
        Register(static (vm, task, at, o) =>
        {
            task.VmWord &= 0xcfffffffu;
            if (task.Cycle != null) { task.Cycle(task); return Exit.Stop; }
            if (task.S8(0xb0) >= 0) vm.StartAnimation(task, task.S8(0xb0));
            task.VmWord &= 0xcfffffffu;
            return Exit.Stop;
        }, 0x80);
        // 81 800c1e9c: animation 3f behaves as 80; else wait 0, the cycle callback, end state 1 (held).
        Register(static (vm, task, at, o) =>
        {
            if (task.Animation == 0x3f) return Main[0x80]!(vm, task, at, o);
            task.Wait = 0; task.Cycle?.Invoke(task);
            task.VmWord = (task.VmWord & 0xcfffffffu) | 0x10000000u;
            return Exit.Stop;
        }, 0x81);
        // 82 800c1e5c: the cycle callback, the task's animation +af again (800245d8, +10 kept), wait 0 and a step.
        Register(static (vm, task, at, o) =>
        {
            task.Cycle?.Invoke(task);
            int velocity = task.S32(0x10);
            vm.StartAnimation(task, task.Animation);
            task.Set32(0x10, velocity); task.Wait = 0; vm.Step(task);
            return Exit.Stop;
        }, 0x82);
        // 85 800c1d00: pop the three-byte return address (80021c6c) into the cursor's low 24 bits.
        Register(static (vm, task, at, o) =>
        {
            int sp = task.LocalStack, value = task.Record[0x8e + sp] | task.Record[0x8f + sp] << 8 | task.Record[0x90 + sp] << 16;
            task.LocalStack = sp + 3; task.Cursor = value; return Exit.Continue;
        }, 0x85);
        // 86 800c1d84: wait (one tick, again) while the vertical velocity +10 is negative.
        Register(static (vm, task, at, o) => { if (task.S32(0x10) >= 0) return Exit.Advance; task.Wait = 1; return Exit.Stop; }, 0x86);
        // 87 800c1d9c: wait while the height +06 is above the ground +84 (y grows downwards).
        Register(static (vm, task, at, o) => { if (task.S16(6) >= task.S16(0x84)) return Exit.Advance; task.Wait = 1; return Exit.Stop; }, 0x87);
        // 8e 800c1cbc: the program ends (cursor 0).
        Register(static (vm, task, at, o) => { task.Cursor = -1; return Exit.Stop; }, 0x8e);
        // 8f 800c18fc: 800c3624 = 1, cursor 0, end state cleared.
        Register(static (vm, task, at, o) => { vm.SignalRaised = true; task.Cursor = -1; task.VmWord &= 0xcfffffffu; return Exit.Stop; }, 0x8f);
        // e1 800c1f08: jump to instruction + s16.
        Register(static (vm, task, at, o) => { task.Cursor = at + o.S16(0); return Exit.Continue; }, 0xe1);
        // d4 800c1d4c: jump as e1, then the cycle callback.
        Register(static (vm, task, at, o) => { task.Cursor = at + o.S16(0); task.Cycle?.Invoke(task); return Exit.Continue; }, 0xd4);
        // e2 800c1cc4: push instruction + 3 as three local bytes (80021cf8), jump to instruction + s16.
        Register(static (vm, task, at, o) =>
        {
            int ret = at + 3, sp = task.LocalStack - 3; task.LocalStack = sp;
            task.Record[0x8e + sp] = (byte)ret; task.Record[0x8f + sp] = (byte)(ret >> 8); task.Record[0x90 + sp] = (byte)(ret >> 16);
            task.Cursor = at + o.S16(0); return Exit.Continue;
        }, 0xe2);
        // e4 800c1ee4: pop the counter (80021c20); non-zero: push counter - 1 (80021ca0) and jump to instruction + s16.
        Register(static (vm, task, at, o) =>
        {
            int sp = task.LocalStack, counter = task.Record[0x8e + sp]; task.LocalStack = sp + 1;
            if (counter == 0) return Exit.Advance;
            task.LocalStack = sp; task.Record[0x8e + sp] = (byte)(counter - 1);
            task.Cursor = at + o.S16(0); return Exit.Continue;
        }, 0xe4);
        // fa 800c1d20: jump to instruction + s16 (+2) when the local (8001fba4) is non-zero.
        Register(static (vm, task, at, o) =>
        {
            if (ReadLocal(task, Local(task, o[0])) == 0) return Exit.Advance;
            task.Cursor = at + o.S16(1); return Exit.Continue;
        }, 0xfa);
        // f8 800c1924: branch on the action (table 80070e04): kinds 0..3, 5, 6 result byte equals the kind, 4 result 4 or 7,
        // 7 the next target, 8 the Combo flag, 9 the target is the actor; bit 7 inverts. The result byte is read for every
        // kind below 10 (800c196c) from the target's slot; kinds 0..6 use it.
        Register(static (vm, task, at, o) =>
        {
            int kind = o[2] & 0x7f; bool taken;
            switch (kind)
            {
                case 0: case 1: case 2: case 3: case 5: case 6: taken = vm.Host.ActionResult(task) == kind; break;
                case 4: { int result = vm.Host.ActionResult(task); taken = result is 4 or 7; break; }
                case 8: taken = vm.Host.ComboActive; break;
                // 7 (800c1a2c): another target follows the task's (800bf954: its index in 800d363c + 1 < 800d3678); the
                // task's target becomes the next one, after the last the first (800bf8cc).
                case 7:
                {
                    var targets = vm.Targets; int index = 0;
                    while (index < targets.Count && !ReferenceEquals(targets[index], task.Target)) index++;
                    taken = index + 1 < targets.Count;
                    if (targets.Count > 0) task.Target = index + 1 < targets.Count ? targets[index + 1] : targets[0];
                    break;
                }
                // 9 (800c19ac): the task's target is the actor (800c3e1c).
                case 9: taken = ReferenceEquals(task.Target, vm.Actor); break;
                default: throw new BattleEffectException($"Battle effect f8 kind {kind} (800c1924 table 80070e04) not implemented; task {task.Name} at bank offset 0x{at:x}.");
            }
            if ((o[2] & 0x80) != 0) taken = !taken;
            if (!taken) return Exit.Advance;
            task.Cursor = at + o.S16(0); return Exit.Continue;
        }, 0xf8);

        // fb 800c1454: an approach callback (800b5924) at instruction + s16 with radius byte 3 * 2.
        Register(static (vm, task, at, o) => { vm.WatchApproach(task, o[2] << 1, at + o.S16(0)); return Exit.Advance; }, 0xfb);

        // bc 800202f4: below 80h the task is placed at its parent's (+70) frame subgroup anchor n (object +34 table: x, y
        // bytes, scaled by the parent's +2c, x negated when the parent is mirrored, +3c bit 3), at the parent's z; from 80h
        // a point of the positioning switch (table 800185a8, case n &amp; 3f) becomes the position, or with bit 6 the
        // destination +a0..+a4 (80020a74).
        Register(static (vm, task, at, o) =>
        {
            int n = o[0];
            if ((n & 0x80) != 0) { vm.Place(task, at, n); return Exit.Advance; }
            var parent = task.Parent; if (parent == null || (parent.U32(0x3c) & 3) != 1) return Exit.Advance;
            var groups = parent.FrameSet?.Subgroups(parent.Frame) ?? new (int, int, int)[8];
            int x = (uint)n < groups.Length ? groups[n].X : 0, y = (uint)n < groups.Length ? groups[n].Y : 0;
            if ((parent.U32(0x3c) & 8) != 0) x = -x;
            int scale = parent.S16(0x2c);
            int dy = y * scale; if (dy < 0) dy += 0xfff; dy >>= 12;
            int dx = x * scale; if (dx < 0) dx += 0xfff; dx >>= 12;
            task.Set32(8, parent.S32(8)); task.Set32(0, parent.S32(0) + (dx << 16)); task.Set32(4, parent.S32(4) + (dy << 16));
            return Exit.Advance;
        }, 0xbc);

        // ac 80021644: heading +32 += (((rand & ff) * n) >> 8 - n / 2) << 4 (80021fe0).
        Register(static (vm, task, at, o) =>
        {
            int n = o[0], spread = ((vm.Host.Random() & 0xff) * n) >> 8; spread -= n >> 1;
            vm.SetHeading(task, (short)(task.U16(0x32) + (spread << 4))); return Exit.Advance;
        }, 0xac);
        // a8 8002176c: heading +32 += s8 << 4, then the velocity (80022974).
        Register(static (vm, task, at, o) => { task.Set16(0x32, task.U16(0x32) + ((sbyte)o[0] << 4)); vm.Velocity(task); return Exit.Advance; }, 0xa8);
        // ad 80021468: the bounce elasticity +a8 bits 1..10 = operand.
        Register(static (vm, task, at, o) => { task.VmWord = (task.VmWord & 0xfffff801u) | (uint)o[0] << 1; return Exit.Advance; }, 0xad);

        // c4 800215b8: the velocity (+0c/+10/+14) turned about z by ((rand & ff) * n >> 8 - n / 2) * 16 (RotMatrix 8003f738,
        // ApplyMatrixLV 8004947c).
        Register(static (vm, task, at, o) =>
        {
            int n = o[0], spread = ((vm.Host.Random() & 0xff) * n) >> 8; spread -= n >> 1;
            var matrix = new Xeno.Battling.BattlingMatrix(); Xeno.Battling.BattlingMath.RotMatrix(0, 0, (short)(spread << 4), ref matrix);
            Xeno.Battling.BattlingMath.Apply(in matrix, new Xeno.Battling.BattlingVector(task.S32(0xc), task.S32(0x10), task.S32(0x14)), out var turned);
            task.Set32(0xc, turned.X); task.Set32(0x10, turned.Y); task.Set32(0x14, turned.Z); return Exit.Advance;
        }, 0xc4);

        // c1 800201f0: a random place around the task: distance (rand & ff) * n >> 8, scaled by +2c and +3a (80022cac), along
        // x turned by RotMatrix(rand, rand, 0) and translated to the position (RotTrans 8004a54c, IR saturated to s16).
        Register(static (vm, task, at, o) =>
        {
            int n = o[0], distance = ((vm.Host.Random() & 0xff) * n) >> 8;
            int scaled = distance * task.S16(0x2c); if (scaled < 0) scaled += 0xfff;
            int v = (short)MotionScale(task, scaled >> 12);
            int ax = (short)vm.Host.Random(), ay = (short)vm.Host.Random();
            var matrix = new Xeno.Battling.BattlingMatrix(); Xeno.Battling.BattlingMath.RotMatrix(ax, ay, 0, ref matrix);
            int Axis(short column, int t) => (int)Math.Clamp((((long)t << 12) + (long)column * v) >> 12, -0x8000, 0x7fff);
            task.Set32(0, Axis(matrix.M00, task.S16(2)) << 16); task.Set32(4, Axis(matrix.M10, task.S16(6)) << 16); task.Set32(8, Axis(matrix.M20, task.S16(0xa)) << 16);
            return Exit.Advance;
        }, 0xc1);

        // cd 8001ff0c / ce 8001ffc0 / cf 8002008c: a rotation step (u16: bits 0..8 * 8, negated for y and z when mirrored, +ac
        // bit 2; subgroup bits 9..11; bit 12 absolute): subgroup 0 is the object's rotation x/y/z (+00/+02/+04, then +3c
        // bit 28), others the subgroup table's +2/+4/+6.
        for (int axis = 0; axis < 3; axis++)
        {
            int a = axis;
            Register((vm, task, at, o) =>
            {
                int word = (ushort)o.S16(0), step = (word & 0x1ff) << 3, group = (word >> 9) & 7; bool absolute = (word >> 12 & 1) != 0;
                if (a > 0 && (task.SpeedWord & 4) != 0) step = -step;
                if (group != 0)
                {
                    // 8001ff50..8001ff7c: only into a table the object has.
                    if (task.SubgroupTable is not { } table) return Exit.Advance;
                    var entry = table.AsSpan(group * 8 + 2 + a * 2, 2);
                    System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(entry, (short)(absolute ? step : System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(entry) + step));
                    vm.Host.Drew(task); return Exit.Advance;
                }
                task.SetObject16(a * 2, absolute ? step : task.ObjectS16(a * 2) + step);
                task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); vm.Host.Drew(task); return Exit.Advance;
            }, 0xcd + a);
        }

        // 8b 800c1b90: the hit cue (800bd2e4).
        Register(static (vm, task, at, o) => { vm.Host.HitCue(task); return Exit.Advance; }, 0x8b);

        // 89 800c18dc -> 800ba768: aim a jump at the destination: flight time t = -(2 vy / g); fractions of the position
        // cleared; speed +18 = (planar distance << 16) / t; vy += ((min(destination y, ground under it) << 16) - y) / t;
        // heading -ratan2(dz, dx) with the velocity (800ba59c); one vertical step (80022b2c). (min of the two: y grows down)
        Register(static (vm, task, at, o) => { vm.AimJump(task); return Exit.Advance; }, 0x89);

        // ---- sub-opcodes ----
        // c3 / ec / f9 800c1488: sub-opcode (operand byte 1) through 800b3f04 with the bytes after it; e8 800c136c: the
        // same with the local its byte 2 names (8001fba4). The dispatcher then advances by 8004fc40[op].
        Register(static (vm, task, at, o) => vm.Sub(task, at, o[0], new Operands(task.Code, at + 2)), 0xc3, 0xec, 0xf9);
        Register(static (vm, task, at, o) =>
        {
            var local = Local(task, o[1]);
            return vm.Sub(task, at, o[0], local.Local ? new Operands(task.Record, local.Address) : new Operands(task.Code, local.Address));
        }, 0xe8);
        // c8 800c1fc8: the kernel handler (8001fbe4) of opcode o[0] with its operand bytes at the local o[1] names; then
        // the cursor advances by c8's length. Only kernel opcodes reach 8001fbe4.
        Register(static (vm, task, at, o) =>
        {
            int op = o[0];
            var handler = KernelHandlerOf(op) ?? (BattleEffectOpcodes.BattleHandler(op) == BattleEffectOpcodes.DefaultHandler ? throw vm.Unimplemented(task, at, op, -1)
                : throw new BattleEffectException($"Sprite program c8 at 0x{at:x} (task {task.Name}) runs the kernel handler {BattleEffectOpcodes.KernelHandler(op):x8} of opcode {op:x2}, which this interpreter only has as the battle's {BattleEffectOpcodes.BattleHandler(op):x8}."));
            var local = Local(task, o[1]);
            var exit = handler(vm, task, at, local.Local ? new Operands(task.Record, local.Address) : new Operands(task.Code, local.Address));
            if (exit != Exit.Advance) throw new BattleEffectException($"Battle effect c8 at 0x{at:x} (task {task.Name}): opcode {op:x2} moves the cursor, which 800c1ff8 would overwrite.");
            return Exit.Advance;
        }, 0xc8);
        // b3 800214ac: the view-table index (+a8 bits 11..16) = s8 operand &amp; 3f.
        Register(static (vm, task, at, o) => { task.VmWord = (task.VmWord & 0xfffe07ffu) | (uint)((sbyte)o[0] & 0x3f) << 11; return Exit.Advance; }, 0xb3);
        // c6 8001fc54 / c9 8001fc78: with a travel record (+a8 bit 0) its +0c = the byte / the s16.
        Register(static (vm, task, at, o) => { if (task.Travelling) task.SetTravel16(0xc, o[0]); return Exit.Advance; }, 0xc6);
        Register(static (vm, task, at, o) => { if (task.Travelling) task.SetTravel16(0xc, o.S16(0)); return Exit.Advance; }, 0xc9);
        // 8d 8001fc34 -> 8002cc10: the model drawing's texture page 80059310 = GetTPage(0, 0, x, y) &amp; 1f of the set's
        // picture origin (+24 +4 / +6), mode 80050108 = 1.
        Register(static (vm, task, at, o) =>
        {
            var (x, y) = task.SetOrigin;
            vm.ModelTexturePage = ((x & 0x3ff) >> 6 | (y & 0x100) >> 4) & 0x1f; vm.ModelTextureMode = 1; return Exit.Advance;
        }, 0x8d);
        // 94 8001fdc8: a model task (+3c mode 2) turns its object (+20 +2) to the parent's heading (+70 +32) and redraws
        // (800215a4: +3c bit 28); a sprite does nothing.
        Register(static (vm, task, at, o) =>
        {
            if ((task.U32(0x3c) & 3) != 2) return Exit.Advance;
            var parent = task.Parent ?? throw new BattleEffectException($"Sprite program 94 at 0x{at:x} (task {task.Name}) turns to its parent's heading (+70), and the task has none.");
            task.SetObject16(2, parent.S16(0x32)); task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); vm.Host.Drew(task); return Exit.Advance;
        }, 0x94);
        // fc 8001fe64 -> 8001fb30 -> 8002dde4(list, 1, +24 +4, +24 +6, 0, 0, 0): an upload list at operand + s24 (count, count
        // words skipped, then per entry tag 1100h a picture placed at the set's origin + its (dx, dy), tag 1101h a palette at
        // its own (x + dx, y + dy), each w x h words after the rect; another tag ends the list) goes to VRAM (LoadImage).
        Register(static (vm, task, at, o) =>
        {
            var upload = vm.UploadVram ?? throw new BattleEffectException($"Sprite program fc at 0x{at:x} (task {task.Name}) uploads pictures to VRAM, and the interpreter has no VRAM owner.");
            int list = at + 1 + (o[0] | o[1] << 8 | (sbyte)o[2] << 16);
            byte[] code = task.Code;
            int U16(int offset) => code[offset] | code[offset + 1] << 8;
            int count = U16(list) | U16(list + 2) << 16, cursor = list + count * 4 + 4;
            for (int entry = 0; entry < count; entry++)
            {
                int tag = U16(cursor) | U16(cursor + 2) << 16; cursor += 4;
                int x, y;
                if (tag == 0x1100) { x = task.SetOrigin.X + U16(cursor + 4); y = task.SetOrigin.Y + U16(cursor + 6); }
                else if (tag == 0x1101) { x = U16(cursor) + U16(cursor + 4); y = U16(cursor + 2) + U16(cursor + 6); }
                else break;
                cursor += 8;
                int w = U16(cursor), h = U16(cursor + 2); cursor += 4;
                var words = new ushort[w * h];
                for (int i = 0; i < words.Length; i++) words[i] = (ushort)U16(cursor + 2 * i);
                upload((short)x, (short)y, w, h, words);
                cursor += w * h * 2;
            }
            return Exit.Advance;
        }, 0xfc);
        // f5 80021140: a model child's TMD at operand + s24 (8002c59c) becomes the drawing object's model: its packets are
        // built (8002cb54 / 8002c8cc into object +2c / +30, the old ones freed) and object +34 = the TMD (8002130c). The
        // packets are the presentation's; the record words do not change.
        Register(static (vm, task, at, o) =>
        {
            int model = at + 1 + (o[0] | o[1] << 8 | (sbyte)o[2] << 16);
            if (model < 0 || model + 0x10 > task.Code.Length) throw new BattleEffectException($"Sprite program f5 at 0x{at:x} (task {task.Name}) names a model at 0x{model:x}, outside its bank.");
            task.Model = task.Code; task.ModelAt = model; task.ModelKind = SpriteModelKind.FieldModelBlock; vm.Host.Drew(task); return Exit.Advance;
        }, 0xf5);
        // f6 800211dc: as f5 with the TMD prepared by 8002c3e8 and its header skipped: object +34 = model + 10h.
        Register(static (vm, task, at, o) =>
        {
            int model = at + 1 + (o[0] | o[1] << 8 | (sbyte)o[2] << 16) + 0x10;
            if (model < 0x10 || model > task.Code.Length) throw new BattleEffectException($"Sprite program f6 at 0x{at:x} (task {task.Name}) names a model at 0x{model - 0x10:x}, outside its bank.");
            task.Model = task.Code; task.ModelAt = model; task.ModelKind = SpriteModelKind.FieldModel; vm.Host.Drew(task); return Exit.Advance;
        }, 0xf6);
        // f7 80021278: the f6 build, then its tail (80021300) clears the word at [s2 + 10h] + 4 with the caller's s2: on the
        // kernel step the opcode byte (800248d4), so it reads 107h, an unaligned address (an address error on the console); on
        // the battle step the task (800c11d4), so it writes through the vertical velocity +10 as a pointer.
        Register(static (vm, task, at, o) => throw new BattleEffectException($"Sprite program f7 at 0x{at:x} (task {task.Name}): 80021300 clears the word at [s2 + 10h] + 4 with the step's s2 ({(vm.OverlayStep ? "the task: its +10 used as a pointer" : "the opcode byte: an unaligned read at 107h, an address error")}); not a defined instruction."), 0xf7);
        // ef 80021aa0: z position +08 = s16 &lt;&lt; 16.
        Register(static (vm, task, at, o) => { task.Set32(8, o.S16(0) << 16); return Exit.Advance; }, 0xef);
        // Kernel a4 80020d9c (the battle's is 800c181c): the task's owner (+74) starts animation s8 n (800245d8).
        KernelOnly[0xa4] = static (vm, task, at, o) =>
        {
            vm.StartAnimation(task.Target ?? throw new BattleEffectException($"Sprite program a4 at 0x{at:x} (task {task.Name}): kernel 80020d9c starts an animation on the owner (+74), which the task does not have."), (sbyte)o[0]);
            return Exit.Advance;
        };
        // Kernel a7 8001fdf0 (reached through c8 only; the battle's is 800c1f2c): bit 7 a global pause of (n &amp; 7f) + 1
        // frames; else wait += (n + 1) ticks time-scaled, at least one.
        KernelOnly[0xa7] = static (vm, task, at, o) =>
        {
            int n = o[0];
            if ((n & 0x80) != 0) { vm.GlobalPause = (n & 0x7f) + 1; return Exit.Advance; }
            int ticks = (n + 1) * task.TimeFactor; if (ticks < 0) ticks += 0xff; ticks >>= 8; if (ticks == 0) ticks = 1;
            task.Wait = task.Wait + ticks; return Exit.Advance;
        };
        // sub 56 800b41b8: the attack voice: with the voice bank loaded (800c3622) and the task's slot not yet voiced in this
        // action (800c3626, cleared as an attack starts, 800b9904), the slot's character (ids 9, 10, 8 use 2, 6, 15) speaks
        // sound id + 52h of the resident battle set (80039e60).
        RegisterSub(static (vm, task, at, o) =>
        {
            if (!vm.VoiceLoaded) return;
            int slot = task.Slot; if ((vm.VoicedMask >> slot & 1) != 0) return;
            int character = vm.Host.Character(slot); character = character switch { 9 => 2, 10 => 6, 8 => 15, _ => character };
            vm.VoicedMask |= 1 << slot;
            if (vm.CommonSounds != null) vm.Host.Sound(task, vm.CommonSounds, character + 0x52, 0x80039e60);
        }, 0x56);
        // sub 1f 800b47f8: ground following on (+3c bit 26 cleared), then the ground lookup 800ba8f4.
        RegisterSub(static (vm, task, at, o) => { task.Set32(0x3c, task.U32(0x3c) & ~0x04000000u); vm.Ground(task); }, 0x1f);
        // sub 30 800b4604: a drawn sprite's object pivot (+3c / +3d) = subgroup n's x / y of the current frame (object +34 table).
        RegisterSub(static (vm, task, at, o) =>
        {
            if ((task.U32(0x3c) & 3) != 1 || task.FrameSet == null) return;
            var groups = task.FrameSet.Subgroups(task.Frame); int n = o[0];
            if ((uint)n >= groups.Length) throw new BattleEffectException($"Battle effect sub 30 at 0x{at:x} (task {task.Name}) names subgroup {n} of 8.");
            task.Object[0x3c] = (byte)groups[n].X; task.Object[0x3d] = (byte)groups[n].Y;
        }, 0x30);
        // sub 34 800b4568: gravity +1c = ((s8 * 2 * +82) >> 12 << 5) * (skip + 1)^2.
        RegisterSub(static (vm, task, at, o) =>
        {
            int g = ((sbyte)o[0] << 1) * task.S16(0x82); if (g < 0) g += 0xfff;
            task.Set32(0x1c, ((g >> 12) << 5) * (vm.FrameSkip + 1) * (vm.FrameSkip + 1));
        }, 0x34);
        // sub 4f 800b4280: a sound of the task's sound set (+50, its id word +14 << 16 | operand byte) through 80039db8;
        // nothing without a set.
        RegisterSub(static (vm, task, at, o) => { if (task.SoundSet != null) vm.Host.Sound(task, task.SoundSet, o[0], 0x80039db8); }, 0x4f);

        // b9 8001fcf0: a sound of the task's set (+50) through 80039e60; b0 8001fcfc: of the battle's common set 8005919c.
        Register(static (vm, task, at, o) => { if (task.SoundSet != null) vm.Host.Sound(task, task.SoundSet, o[0], 0x80039e60); return Exit.Advance; }, 0xb9);
        Register(static (vm, task, at, o) => { if (vm.CommonSounds != null) vm.Host.Sound(task, vm.CommonSounds, o[0], 0x80039e60); return Exit.Advance; }, 0xb0);

        // ca 800c1390: fader record at instruction + 1 + s16: r, g, b, duration, mode + 1 (0: the running fader's, 800b3b6c).
        Register(static (vm, task, at, o) =>
        {
            int record = at + 1 + o.S16(0); var c = task.Code;
            int mode = c[record + 4] == 0 ? vm.FaderMode ?? 1 : c[record + 4] - 1;
            vm.FaderMode = mode; if (!vm.FaderHeld) vm.Host.Fade(mode, c[record], c[record + 1], c[record + 2], c[record + 3] >> 1);
            return Exit.Advance;
        }, 0xca);
        // cb 800c13e4: tremor record at instruction + 1 + s16: x, y, z, duration (800b3658).
        Register(static (vm, task, at, o) =>
        {
            int record = at + 1 + o.S16(0); var c = task.Code;
            vm.Host.Shake(c[record], c[record + 1], c[record + 2], c[record + 3]); return Exit.Advance;
        }, 0xcb);

        // e0 80021440 -> 80023b84: a child task on the header at instruction + 1 + s16 (same bank and sets), linked to the
        // parent (+70) and its owner (+74), inheriting position, velocity, speed, heading, scale, frame, speed scale, sound
        // set, time factor and the parent's animation (+8d).
        Register(static (vm, task, at, o) => { vm.Spawn(task, task.Code, at + 1 + o.S16(0)); return Exit.Advance; }, 0xe0);
        // bd 80021410: a child task (80023b84) on animation n of the common effect bank (the table at 8006be20, directory 44
        // file 0), drawing from the parent's set (+24).
        Register(static (vm, task, at, o) =>
        {
            var common = vm.CommonBank ?? throw new BattleEffectException($"Battle effect bd at 0x{at:x} (task {task.Name}) needs the common effect bank (directory 44).");
            vm.Spawn(task, common.Data, common.AnimationHeader(o[0])); return Exit.Advance;
        }, 0xbd);
        // 93 80020e30: a drawn child takes its parent's (+70) drawing: a set without sheet pictures (8001ee68: frame table
        // byte 1 bit 7 clear) makes it drawing type 14 (+40 bits 13..16); the parent's subgroup table is copied; the frame
        // counter is set again (8001d2b0).
        Register(static (vm, task, at, o) =>
        {
            var parent = task.Parent; if (parent == null || (task.U32(0x3c) & 3) == 0) return Exit.Advance;
            if (task.FrameSet is { SheetPictures: false }) task.Set32(0x40, (task.U32(0x40) & 0xfffe1fffu) | 0xeu << 13);
            // 80020e8c..80020f20: with the parent's subgroup table, the child's (made by 8001d4e8) takes its eight entries and
            // the parent's pivot (+3c / +3d).
            if (parent.SubgroupTable is { } table)
            {
                table.CopyTo(task.MakeSubgroupTable(), 0);
                task.Object[0x3c] = parent.Object[0x3c]; task.Object[0x3d] = parent.Object[0x3d];
            }
            vm.SetFrame(task, task.Frame); return Exit.Advance;
        }, 0x93);
        // a9 80021698 / aa 800216f4 / ab 80021730: x / y / z += (s8 * +2c >> 12, scaled by +3a) << 16; x negated when
        // mirrored (+ac bit 2).
        for (int axis = 0; axis < 3; axis++)
        {
            int a = axis;
            Register((vm, task, at, o) =>
            {
                int v = (sbyte)o[0] * task.S16(0x2c); if (v < 0) v += 0xfff;
                int step = MotionScale(task, v >> 12) << 16; if (a == 0 && (task.SpeedWord & 4) != 0) step = -step;
                task.Set32(a * 4, task.S32(a * 4) + step); return Exit.Advance;
            }, 0xa9 + a);
        }
        // 96 8001feec -> 8001ce74: release the tasks the task spawned.
        Register(static (vm, task, at, o) => { vm.ReleaseChildren(task); return Exit.Advance; }, 0x96);

        // a4 800c181c: the target (+74) plays reaction animation s8: a sprite (+48 set) through 800245d8; a body without a
        // sprite set (a Gear) through its Gear controller, 800aa454(target slot, 1 << the task's slot, animation).
        Register(static (vm, task, at, o) =>
        {
            var target = task.Target ?? throw new BattleEffectException($"Battle effect a4 at 0x{at:x} (task {task.Name}) has no target task (+74).");
            if (target.Animations == null) { vm.Host.GearAnimation(target.Slot, 1 << task.Slot, (sbyte)o[0]); return Exit.Advance; }
            vm.StartAnimation(target, (sbyte)o[0]); return Exit.Advance;
        }, 0xa4);

        // e9 80021374 / ea 800213a8: the object's x / y scale (+06 / +08) += s16 * 2; +3c bit 28 (redraw, 800215a4).
        Register(static (vm, task, at, o) => { task.SetObject16(6, task.ObjectS16(6) + (o.S16(0) << 1)); task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); vm.Host.Drew(task); return Exit.Advance; }, 0xe9);
        Register(static (vm, task, at, o) => { task.SetObject16(8, task.ObjectS16(8) + (o.S16(0) << 1)); task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); vm.Host.Drew(task); return Exit.Advance; }, 0xea);

        // ---- locals ----
        // b4 80021480: push the operand byte (80021ca0).
        Register(static (vm, task, at, o) => { int sp = task.LocalStack - 1; task.LocalStack = sp; task.Record[0x8e + sp] = o[0]; return Exit.Advance; }, 0xb4);
        // b8 80021494: the local stack byte -= the signed operand.
        Register(static (vm, task, at, o) => { task.LocalStack = task.LocalStack - (sbyte)o[0]; return Exit.Advance; }, 0xb8);
        // e5 80020c20: local = ((rand & ff) * operand byte 2) >> 8.
        Register(static (vm, task, at, o) =>
        {
            var local = Local(task, o[0]); int value = ((vm.Host.Random() & 0xff) * o[1]) >> 8;
            WriteLocal(task, local, value);
            return Exit.Advance;
        }, 0xe5);
        // df 80020db4: local (8001fba4) = operand byte 2.
        Register(static (vm, task, at, o) => { WriteLocal(task, Local(task, o[0]), o[1]); return Exit.Advance; }, 0xdf);
        // bf 8001fee0: +36 = operand byte.
        Register(static (vm, task, at, o) => { task.Set16(0x36, o[0]); return Exit.Advance; }, 0xbf);
        // 9f 800c1ff8: nothing; the cursor advances.
        Register(static (vm, task, at, o) => Exit.Advance, 0x9f);
        // cc 8001fd2c: the local-data window +88 = instruction + s16.
        Register(static (vm, task, at, o) => { task.Window = at + o.S16(0); return Exit.Advance; }, 0xcc);

        // ---- motion registers ----
        // 8a 80021794: stop horizontal motion (+0c, +14, +18 = 0).
        Register(static (vm, task, at, o) => { task.Set32(0xc, 0); task.Set32(0x14, 0); task.Set32(0x18, 0); return Exit.Advance; }, 0x8a);
        // a0 80021958 / a5 80021884: forward speed +18 = / += ((s8 << 4) * (skip+1) * +82) >> 12 << 8, then 80022974.
        Register(static (vm, task, at, o) => { task.Set32(0x18, vm.Speed(task, o[0])); vm.Velocity(task); return Exit.Advance; }, 0xa0);
        Register(static (vm, task, at, o) => { task.Set32(0x18, task.S32(0x18) + vm.Speed(task, o[0])); vm.Velocity(task); return Exit.Advance; }, 0xa5);
        // a1 800219ac: vertical velocity +10 = (speed << 8) / time factor (a travel's own value when +a8 bit 0 and +7c set;
        // no task here carries a travel record).
        Register(static (vm, task, at, o) =>
        {
            int v = task.Travelling && task.TravelS32(0) != 0 ? task.TravelS32(0) : vm.Speed(task, o[0]);
            task.Set32(0x10, (v << 8) / Math.Max(1, task.TimeFactor));
            BattleEffectVm.Trace?.Invoke($"a1 {task.Name} operand={(sbyte)o[0]} speed={v} time={task.TimeFactor} m82={task.S16(0x82)} vy={task.S32(0x10)} gravity={task.S32(0x1c)}");
            return Exit.Advance;
        }, 0xa1);
        // a6 800218dc: +10 += (((s8 << 4) * (skip+1) * +82) >> 12 << 16) / time factor, unless travelling (+a8 bit 0).
        Register(static (vm, task, at, o) =>
        {
            if ((task.VmWord & 1) != 0) return Exit.Advance;
            int v = (sbyte)o[0] << 4; v *= vm.FrameSkip + 1; v *= task.S16(0x82); if (v < 0) v += 0xfff; v >>= 12;
            task.Set32(0x10, task.S32(0x10) + (v << 16) / Math.Max(1, task.TimeFactor)); return Exit.Advance;
        }, 0xa6);
        // a3 800217a4: gravity +1c from the operand (scaled by +82, the inverse time factor squared and (skip+1)^2).
        Register(static (vm, task, at, o) =>
        {
            if (task.Travelling && task.TravelS32(4) != 0) { task.Set32(0x1c, task.TravelS32(4)); return Exit.Advance; }
            int a0 = ((sbyte)o[0] << 6) * task.S16(0x82); if (a0 < 0) a0 += 0xfff; a0 = (a0 >> 12) << 5;
            int inverse = 0x10000 / Math.Max(1, task.TimeFactor), square = inverse * inverse; if (square < 0) square += 0xff;
            int g = a0 * (square >> 8); if (g < 0) g += 0xff; g >>= 8;
            task.Set32(0x1c, g * (vm.FrameSkip + 1) * (vm.FrameSkip + 1)); return Exit.Advance;
        }, 0xa3);
        // a7 800c1f2c: advance, then bit 7: a global pause of (n & 7f) + 1 frames and one tick; else wait (n + 2) ticks
        // scaled by the time factor (at least one).
        Register(static (vm, task, at, o) =>
        {
            task.Cursor = at + 2; int n = o[0];
            if ((n & 0x80) != 0) { vm.GlobalPause = (n & 0x7f) + 1; task.Wait = task.Wait + 1; return Exit.Stop; }
            int ticks = (n + 2) * task.TimeFactor; if (ticks < 0) ticks += 0xff; ticks >>= 8; if (ticks == 0) ticks = 1;
            task.Wait = task.Wait + ticks; return Exit.Stop;
        }, 0xa7);

        // ---- drawing registers ----
        // 91 80020de8 / 92 80020df8: +2b bit 0 (raw texture) clear / set, then the colour applies (8001f6b0).
        Register(static (vm, task, at, o) => { task.Set8(0x2b, task.U8(0x2b) & 0xfe); SpritePieces.ApplyLook(task); vm.Host.Drew(task); return Exit.Advance; }, 0x91);
        Register(static (vm, task, at, o) => { task.Set8(0x2b, task.U8(0x2b) | 1); SpritePieces.ApplyLook(task); vm.Host.Drew(task); return Exit.Advance; }, 0x92);
        // f1 80020f4c: colour +28..+2a; a model task (+3c mode 2) also takes it as its object colour words (+38/+3a/+3c);
        // a sprite (mode 1) applies it to its primitives (8001f6b0).
        Register(static (vm, task, at, o) =>
        {
            for (int i = 0; i < 3; i++) task.Set8(0x28 + i, o[i]);
            uint mode = task.U32(0x3c) & 3;
            if (mode == 2) for (int i = 0; i < 3; i++) task.SetObject16(0x38 + i * 2, o[i]);
            SpritePieces.ApplyLook(task);
            if (mode is 1 or 2) vm.Host.Drew(task);
            return Exit.Advance;
        }, 0xf1);
        // f2 80020fc8: colour += signed bytes, each clamped to 0..ff (80021ad8); a model task's object colour words += the
        // signed bytes (unclamped); a sprite applies it (8001f6b0); a drawing of type 15 whose object has a model (+34)
        // and +40 bit 1 clear recolours the model's primitives with the object colour (800b2aec), the presentation's.
        Register(static (vm, task, at, o) =>
        {
            for (int i = 0; i < 3; i++) task.Set8(0x28 + i, Math.Clamp(task.U8(0x28 + i) + (sbyte)o[i], 0, 0xff));
            uint mode = task.U32(0x3c) & 3;
            if (mode == 2) for (int i = 0; i < 3; i++) task.SetObject16(0x38 + i * 2, task.ObjectS16(0x38 + i * 2) + (sbyte)o[i]);
            SpritePieces.ApplyLook(task);
            if (mode is 1 or 2) vm.Host.Drew(task);
            // 80021080..800210e0: type 15 with a model (object +34) and +40 bit 1 clear: 800b2aec on both packet buffers with
            // the object's colour words.
            if (((task.U32(0x40) >> 13) & 0xf) == 15 && task.Model != null && task.ModelKind == SpriteModelKind.Tmd && (task.U32(0x40) & 2) == 0)
            {
                var model = vm.TmdOf(task);
                for (int buffer = 0; buffer < 2; buffer++)
                {
                    var colours = task.PacketColours[buffer] ??= BattleModelPackets.Prepared(model);
                    BattleModelPackets.Recolour(model, colours, (short)task.ObjectS16(0x38), (short)task.ObjectS16(0x3a), (short)task.ObjectS16(0x3c));
                }
            }
            return Exit.Advance;
        }, 0xf2);
        // ba 80020f38 -> 80023290: blend mode +3c bits 5..7 = n &amp; 7, +2b bit 1 = (n &amp; 7) != 0; drawing modes 8/9 step the
        // mode down, others apply the drawing (8001f6b0).
        Register(static (vm, task, at, o) => { if (Blend(task, o[0])) { SpritePieces.ApplyLook(task); vm.Host.Drew(task); } return Exit.Advance; }, 0xba);
        // bb 80020e14: roll +30 += signed operand.
        Register(static (vm, task, at, o) => { task.Set16(0x30, task.U16(0x30) + (sbyte)o[0]); return Exit.Advance; }, 0xbb);
        // ae 800214d4 / af 80021570 / b6 80021518 / b7 80021544 (kernel table 80018468): the drawing object's rotation word
        // (+4 z for ae/af, +0 x for b6, +2 y for b7) += (af: =) s8 operand << 4, negated when mirrored (+ac bit 2) for ae/af;
        // +3c bit 28 (redraw); nothing without an object (+20).
        static Exit Rotate(BattleEffectVm vm, BattleEffectTask task, byte operand, int word, bool add, bool mirror)
        {
            if ((task.U32(0x3c) & 3) == 0) return Exit.Advance;
            int step = (sbyte)operand << 4; if (mirror && (task.SpeedWord & 4) != 0) step = -step;
            int now = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(task.Object.AsSpan(word));
            task.SetObject16(word, (short)(add ? now + step : step));
            task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); vm.Host.Drew(task);
            return Exit.Advance;
        }
        Register(static (vm, task, at, o) => Rotate(vm, task, o[0], 4, true, true), 0xae);
        Register(static (vm, task, at, o) => Rotate(vm, task, o[0], 4, false, true), 0xaf);
        Register(static (vm, task, at, o) => Rotate(vm, task, o[0], 0, true, false), 0xb6);
        Register(static (vm, task, at, o) => Rotate(vm, task, o[0], 2, true, false), 0xb7);
        // b5 80021318: a drawn task (+3c mode != 0) takes scale s8 << 8 (80022000).
        Register(static (vm, task, at, o) => { if ((task.U32(0x3c) & 3) != 0) vm.SetScale(task, (sbyte)o[0] << 8); return Exit.Advance; }, 0xb5);
        // e7 80021340: scale += s16 * 2 (80022000).
        Register(static (vm, task, at, o) => { vm.SetScale(task, (short)(task.S16(0x2c) + (o.S16(0) << 1))); return Exit.Advance; }, 0xe7);
        // be 800c1ba0: a packed frame word: frame (1ff, aliased through the bank's table +60 with 8000h), mirror (200h),
        // flip (400h), hold ((w >> 11) &amp; f) + 1 ticks; the cursor advances 3 and the step stops.
        Register(static (vm, task, at, o) =>
        {
            int word = o.S16(0), ticks = ((word >> 11) & 0xf) + 1, frame = word & 0x1ff;
            ticks *= task.TimeFactor; if (ticks < 0) ticks += 0xff; ticks >>= 8; if (ticks == 0) ticks = 1;
            if ((task.U32(0x3c) & 3) != 1) task.Frame = frame;
            else
            {
                if (word < 0 && frame != 0)
                {
                    if (task.AliasTable < 0) throw new BattleEffectException($"Battle effect be with an aliased frame needs the bank's alias table (+60); task {task.Name} at 0x{at:x}.");
                    frame = task.Code[task.AliasTable + frame - 1];
                }
                uint speed = (task.SpeedWord & ~8u) | (uint)((word >> 6) & 8); task.SpeedWord = speed;
                uint mode = (task.U32(0x3c) & ~8u) | ((((speed >> 3) ^ (speed >> 2)) & 1u) << 3);
                mode = ((word >> 10) & 1) != 0 ? mode | 0x10 : mode & ~0x10u; task.Set32(0x3c, mode);
                vm.SetFrame(task, frame);
            }
            task.Wait = task.Wait + ticks; task.Cursor = at + 3; return Exit.Stop;
        }, 0xbe);
    }

    private Exit Sub(BattleEffectTask task, int at, int sub, Operands operands)
    {
        if (sub < 1 || sub > BattleEffectOpcodes.SubCount) throw new BattleEffectException($"Battle effect sub-opcode {sub:x2} at 0x{at:x} (task {task.Name}) is outside 800b3f04's 1..6b.");
        var handler = Subs[sub] ?? throw Unimplemented(task, at, task.Code[at], sub);
        _repeat = false;
        handler(this, task, at, operands);
        // A sub that moved the cursor back by the dispatcher's advance (800c1ffc) runs again: the cursor stays.
        if (_repeat) { task.Cursor = at; return Exit.Continue; }
        return Exit.Advance;
    }

    /// <summary>80023440: a header's drawing type (flags &gt;&gt; 8 &amp; 7, + 8 with bit 14); 80023468 (table 80018664): the drawing
    /// mode (+3c bits 0..1) of a type: 0 5 6 a..e a sprite (1), 1 4 8 9 none (0), 2 7 f a model (2); 3 keeps the parent's type.</summary>
    public static int HeaderType(byte[] bank, int header) => ((bank[header + 1] >> 0) & 7) + ((bank[header + 1] & 0x40) != 0 ? 8 : 0);
    public static int DrawingMode(int type) => type switch { 1 or 4 or 8 or 9 => 0, 2 or 7 or 15 => 2, _ => 1 };

    /// <summary>80023b84: a child task of <paramref name="parent"/> running the program of <paramref name="header"/>: the
    /// header's drawing type and mode; the parent's drawing bits (+40 8..12 and 18, +3c bits 3, 4 and 8..15), position,
    /// velocity, speed, heading, scale, frame counter, motion scale +3a (with +b0 bit 9), slot, time factor (+ac 7..18),
    /// +ac bits 2 and 6, +b0 bits 8 and 9, parent (+70), owner (+74), sets (+44/+48;
    /// +4c stays empty), speed scale +82, sound set +50, animation (+8d), ground triangle +78, and for a drawn child the
    /// object's rotation and scale; then the program starts (80023538) and the type's start (80024730).</summary>
    public BattleEffectTask Spawn(BattleEffectTask parent, byte[] bank, int header, SpriteSetRecord? record = null)
    {
        // 80023bbc..80023bdc: bit 8 suppresses the kernel allocation count for this spawn,
        // including nested initial program execution; the caller's flag is restored at the tail.
        bool counting = CountTasks;
        if ((parent.U32(0xb0) & 0x100) != 0) CountTasks = false;
        try
        {
            parent.Set32(0xb0, parent.U32(0xb0) | 0x800);
            var child = new BattleEffectTask { Name = $"{parent.Name}/{header:x}", Parent = parent, Target = parent.Target, Animations = parent.Animations, Primary = parent.Primary, Alternate = parent.Alternate, OnAlternate = parent.OnAlternate, AliasTable = parent.AliasTable, SoundSet = parent.SoundSet, Ticker = BattleEffectTicker.EndsWithProgram, SetRecord = record ?? parent.Place };
            child.Initialize();
            int type = HeaderType(bank, header);
            if (type == 3) type = (int)((parent.U32(0x40) >> 13) & 0xf);
            int mode = DrawingMode(type); child.HasObject = mode != 0;
            uint drawing = (uint)(type & 0xf) << 13 | (parent.U32(0x40) & 0x1f00u) | (parent.U32(0x40) & 0x40000u);
            uint word = (uint)(mode & 3) | (parent.U32(0x3c) & 8u) | (parent.U32(0x3c) & 0x10u) | (parent.U32(0x3c) & 0xff00u);
            child.Set32(0x3c, (word | 0x04000000u) & ~4u);
            child.Set32(0x18, parent.S32(0x18)); child.Set16(0x32, parent.S16(0x32)); child.Set16(0x2c, parent.S16(0x2c)); child.Set16(0x34, parent.U16(0x34));
            uint b0 = parent.U32(0xb0) & 0x200u;
            if ((parent.U32(0xb0) & 0x200u) != 0) { drawing = (drawing & ~0x1f00u) | 0x300u; child.Set16(0x3a, parent.U16(0x3a)); }
            child.Set32(0x40, drawing);
            child.Slot = parent.Slot;
            child.Set32(0xb0, (b0 & ~0x100u) | (parent.U32(0xb0) & 0x100u));
            child.SpeedWord = (child.SpeedWord & ~0x40u) | (parent.SpeedWord & 0x40u);
            child.SpeedWord = (child.SpeedWord & 0xfff8007fu) | (parent.SpeedWord & 0x7ff80u);
            child.SpeedWord = (child.SpeedWord & ~4u) | (parent.SpeedWord & 4u);
            // 80023e4c..80023e6c: outside a travelling parent (+a8 bit 0 clear) the child shares the parent's +7c record.
            child.Travel = parent.Travelling ? null : parent.Travel;
            child.VmWord &= ~1u;
            child.Set16(0x82, parent.S16(0x82)); child.Set8(0x8d, parent.U8(0xaf)); child.Set32(0x78, parent.S32(0x78));
            foreach (int field in new[] { 0x0, 0x4, 0x8, 0xc, 0x10, 0x14 }) child.Set32(field, parent.S32(field));
            if (mode != 0) Array.Copy(parent.Object, child.Object, 0xc);
            Start(child, bank, header);
            parent.Children.Add(child); Add(child);
            TypeStart(child, type);
            Spawns++; if (child.Ticker == BattleEffectTicker.CameraController) ControllersStarted++;
            Host.Spawned(child);
            return child;
        }
        finally { CountTasks = counting; }
    }

    /// <summary>
    /// 80023fd8(n, set, &amp;point, 18h): a task without a parent running animation n of <paramref name="set"/> (the frame set
    /// it draws from, 80023a48 +24). The header's drawing type and mode as for a child; while the battle runs (800591ad) it
    /// takes from the action's actor (800c3e1c) its target (+74), speed (+18), heading (+32), drawing bits (+40 8..12,
    /// +3c 3, 4 and 8..15), scale (+2c), +ac bit 2 and time factor (7..18), +7c, the +a8/+ac view bits, sound set (+50)
    /// and animation (+8d = +af); its sets (+44/+48) and frame counter clear, speed scale +82 = 800591a8 (2000h), its place
    /// is the point (s16 &lt;&lt; 16); then the program starts (80023538) and the type's start (80024730).
    /// </summary>
    public BattleEffectTask SpawnFree(Xeno.Disc.SpriteBank set, int animation, short x, short y, short z, string name, SpriteSetRecord? record = null)
    {
        int header = set.AnimationHeader(animation);
        var task = new BattleEffectTask { Name = name, Primary = set, Ticker = BattleEffectTicker.EndsWithProgram, SetRecord = record ?? new SpriteSetRecord() };
        task.Initialize();
        int type = HeaderType(set.Data, header), mode = DrawingMode(type); task.HasObject = mode != 0;
        if (Actor is { } actor)
        {
            task.Target = actor.Target; task.Set32(0x18, actor.S32(0x18)); task.Set16(0x32, actor.S16(0x32));
            task.Set32(0x40, (int)((task.U32(0x40) & ~0x1f00u) | (actor.U32(0x40) & 0x1f00u)));
            task.Set32(0x3c, (int)((task.U32(0x3c) & ~0x18u) | (actor.U32(0x3c) & 0x18u)));
            task.Record[0x3d] = actor.Record[0x3d]; task.Set16(0x2c, actor.S16(0x2c));
            task.Set32(0x3c, (int)((task.U32(0x3c) | 0x04000000u) & ~4u));
            task.SpeedWord = (task.SpeedWord & ~4u) | (actor.SpeedWord & 4u);
            task.SpeedWord = (task.SpeedWord & 0xfff8007fu) | (actor.SpeedWord & 0x7ff80u);
            task.Set32(0x7c, actor.S32(0x7c)); task.Travel = actor.Travel;
            task.VmWord = (task.VmWord & 0x3fffffffu) | (actor.VmWord & 0xc0000000u);
            task.SpeedWord = (task.SpeedWord & ~3u) | (actor.SpeedWord & 3u);
            task.SoundSet = actor.SoundSet; task.Set8(0x8d, actor.U8(0xaf));
        }
        task.Set16(0x34, 0);
        task.Set32(0x40, (int)((task.U32(0x40) & 0xfffe1fffu) | (uint)(type & 0xf) << 13));
        task.Set32(0x3c, (int)((task.U32(0x3c) & ~3u) | (uint)(mode & 3)));
        task.Set16(0x82, 0x2000);
        task.Set32(0, x << 16); task.Set32(4, y << 16); task.Set32(8, z << 16);
        Start(task, set.Data, header);
        Add(task);
        TypeStart(task, type);
        Spawns++; if (task.Ticker == BattleEffectTicker.CameraController) ControllersStarted++;
        Host.Spawned(task);
        return task;
    }

    /// <summary>80024730: the start of a drawing type. 0c / 0d: frame counter +34 = 1 and the type becomes 0a / 0b; 0a / 0b:
    /// +34 = 0; then the camera takes the controller (800bc158) and the task starts at the eye controller's position
    /// (8006f99c; type 0b from 0b itself: the target controller's 8006f9ac) and is ticked by 800bc018. 07: a counted tick
    /// (80022e8c -> 80022df4, the default's). 08: +2b = 68h, +34 = 1. 09: +36 = 3, +2b = 60h, +34 = 1.</summary>
    private void TypeStart(BattleEffectTask task, int type)
    {
        switch (type)
        {
            case 0xa: case 0xb: case 0xc: case 0xd:
            {
                var camera = Camera ?? throw new BattleEffectException($"Battle effect task {task.Name} is a camera controller (drawing type {type:x}, 80024730 -> 800bc158) but the interpreter has no battle camera.");
                bool target = type == 0xb;
                if (type >= 0xc) { task.Set16(0x34, 1); task.Set32(0x40, (task.U32(0x40) & 0xfffe1fffu) | (uint)(type - 2) << 13); }
                else task.Set16(0x34, 0);
                camera.AttachController(task);
                var position = target ? camera.TargetController : camera.EyeController;
                task.Set32(0, position.X); task.Set32(4, position.Y); task.Set32(8, position.Z);
                task.Ticker = BattleEffectTicker.CameraController;
                break;
            }
            // 800248a0..800248a8: both then hold the frame counter +34 at 1 (their primitives draw while it is 0).
            case 8: task.Set8(0x2b, 0x68); task.Set16(0x34, 1); break;
            case 9: task.Set16(0x36, 3); task.Set8(0x2b, 0x60); task.Set16(0x34, 1); break;
        }
    }

    /// <summary>8001ce74: release every task <paramref name="parent"/> spawned (their end callbacks run).</summary>
    public void ReleaseChildren(BattleEffectTask parent)
    {
        // 8001ce74: each child leaves the task list and its end callback runs (a camera controller's is 800bbee0).
        foreach (var child in parent.Children.ToArray()) if (!child.KeepOnRelease) EndTask(child);
        parent.Children.RemoveAll(child => !child.KeepOnRelease);
    }

    /// <summary>800ba768.</summary>
    private void JumpGeometry(BattleEffectTask task, out int heading, out int distance, out int height)
    {
        int dx = task.S16(0xa0) - task.S16(2), dz = task.S16(0xa4) - task.S16(0xa);
        var arctangent = Arctangent ?? throw new BattleEffectException("The battle effect interpreter needs the kernel arctangent (8004b32c).");
        heading = -arctangent.Atan2(dz, dx);
        distance = Xeno.Battling.BattlingMath.SquareRoot0(unchecked((short)dx * (short)dx + (short)dz * (short)dz));
        int ground = Terrain == null ? task.S16(0xa2) : Terrain.Ground(task.S16(0xa0), task.S16(0xa2), task.S16(0xa4), task.S32(0x78)).Height;
        height = task.S16(0xa2) < ground ? task.S16(0xa2) : ground;  // 800ba870..800ba88c: the higher of the two (y down)
    }

    public void AimJump(BattleEffectTask task)
    {
        int gravity = task.S32(0x1c); if (gravity == 0) throw new BattleEffectException($"Battle effect 89 on {task.Name}: a jump aimed without gravity divides by zero (800ba790).");
        int time = -(task.S32(0x10) * 2 / gravity);
        task.Set32(4, (int)(task.U32(4) & 0xffff0000u)); task.Set32(0, (int)(task.U32(0) & 0xffff0000u)); task.Set32(8, (int)(task.U32(8) & 0xffff0000u));
        JumpGeometry(task, out int heading, out int distance, out int height);
        task.Set32(0x18, time != 0 ? (distance << 16) / time : 0);
        if (time != 0) task.Set32(0x10, task.S32(0x10) + ((height << 16) - task.S32(4)) / time);
        JumpHeading(task, heading);
        Motion(task, verticalOnly: true);
    }

    /// <summary>The a0/a1/a5 speed term: ((s8 operand &lt;&lt; 4) * (skip + 1) * +82) &gt;&gt; 12 &lt;&lt; 8, rounded toward zero.</summary>
    private int Speed(BattleEffectTask task, byte operand)
    {
        int v = (sbyte)operand << 4; v *= FrameSkip + 1; v *= task.S16(0x82); if (v < 0) v += 0xfff; return (v >> 12) << 8;
    }

    /// <summary>80022974: velocity +0c / +14 from the forward speed +18 and heading +32 (kernel cosine 8003f8cc, sine 8003f8b0).</summary>
    internal void Velocity(BattleEffectTask task)
    {
        int s0 = (task.S32(0x18) >> 4) << 8; s0 /= Math.Max(1, task.TimeFactor);
        int heading = task.S16(0x32);
        task.Set32(0xc, ((Xeno.Battling.BattlingMath.Cos(heading) >> 2) * s0) >> 6);
        task.Set32(0x14, -((Xeno.Battling.BattlingMath.Sin(heading) >> 2) * s0) >> 6);
    }

    /// <summary>80022000: with a drawing object, scale +2c and the object's three scale words; +3c bit 28 (redraw).</summary>
    internal void SetScale(BattleEffectTask task, int scale)
    {
        task.Set16(0x2c, scale); task.SetObject16(6, scale); task.SetObject16(8, scale); task.SetObject16(0xa, scale);
        task.Set32(0x3c, task.U32(0x3c) | 0x10000000u); Host.Drew(task);
    }

    /// <summary>800222bc: a set other than the attached one (+44) is attached (80022224 copies its tables under the same
    /// picture origin) and +3c bit 30 is set; an empty set (0) changes nothing. In a battle (800591ad) every call then places
    /// the record's pictures again (80022340..80022390): a packed set's frames at (300h, 100h), a sheet set's at the origin
    /// the sprite was made with (+7c bytes 0eh..11h).</summary>
    internal void AttachSet(BattleEffectTask task, Xeno.Disc.SpriteBank? set)
    {
        if (set == null) return;
        if (!ReferenceEquals(set, task.Attached ?? task.Primary)) { task.Set32(0x3c, task.U32(0x3c) | 0x40000000u); task.Attached = set; }
        if (!OverlayStep) return;
        if (!set.SheetPictures) task.Place.Origin = (0x300, 0x100);
        else if (task.Travel is { } travel) task.Place.Origin = (BinaryPrimitives.ReadInt16LittleEndian(travel.AsSpan(0xe)), BinaryPrimitives.ReadInt16LittleEndian(travel.AsSpan(0x10)));
        else throw new BattleEffectException($"Sprite task {task.Name} attaches a sheet set in a battle (800222bc), which reads the picture origin from its +7c record, and the task has none.");
    }

    /// <summary>800245d8 for a sprite task: animation n of its set (negative: the alternate set), via
    /// <see cref="BattleEffectTask.Animations"/>: +b0 bit 400h records whether the set attached so far (+44) was not the
    /// primary (+48); the set is attached (800222bc), +af = n, +40 bit 20 set, the program starts at its header (+58,
    /// 80023538) and the drawing takes its direction again (800223b0 with +80).</summary>
    public void StartAnimation(BattleEffectTask task, int animation)
    {
        // 800245f4: no primary set (+48) ends the program (+64 = 0).
        if (task.Animations == null) { task.Cursor = -1; return; }
        var attached = task.Attached ?? task.Primary;
        task.Set32(0xb0, attached != null && !ReferenceEquals(attached, task.Primary) ? task.U32(0xb0) | 0x400u : task.U32(0xb0) & ~0x400u);
        // 80024634 / 8002468c -> 800222bc: the alternate set (+4c) for a negative animation, else the primary (+48); a set
        // other than the attached one (+44) is attached (80022224 copies its tables under the same picture origin, +3c
        // bit 30); an empty set leaves the attached one.
        if (task.SetRecordOf != null && (animation < 0 ? task.Alternate : task.Primary) is { } next && !ReferenceEquals(next, attached))
            throw new BattleEffectException($"Sprite task {task.Name} attaches another set (animation {animation}) while its +24 is the set record of {task.SetRecordOf!.Name} (fb, 800b9814): 800222bc would rebuild that shared record; not modelled.");
        AttachSet(task, animation < 0 ? task.Alternate : task.Primary);
        // 80024640..800246c8, in a battle: an alternate animation whose record's set (+24 +0) is packed puts its pictures at
        // (300h, 100h); a primary one takes back the origin the sprite was made with (+7c bytes 0eh..11h), whatever its set.
        if (OverlayStep)
        {
            if (animation < 0) { if ((task.Attached ?? task.Primary) is { SheetPictures: false }) task.Place.Origin = (0x300, 0x100); }
            else
            {
                var travel = task.Travel ?? throw new BattleEffectException($"Sprite task {task.Name} starts animation {animation} in a battle (800245d8), which takes the picture origin from its +7c record, and the task has none.");
                task.Place.Origin = (BinaryPrimitives.ReadInt16LittleEndian(travel.AsSpan(0xe)), BinaryPrimitives.ReadInt16LittleEndian(travel.AsSpan(0x10)));
            }
        }
        var (bank, header) = task.Animations(animation);
        task.Animation = animation; task.OnAlternate = animation < 0;
        NoteAttach(task.FrameSet);   // 80024638 / 80024690: 800222bc attaches the set (80022224)
        task.Set32(0x40, task.U32(0x40) | 0x100000u);
        Start(task, bank, header);
        Direction(task, task.S16(0x80));
    }
}
