// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battle;

/// <summary>
/// 9e, the object's light words (f9 5b..5e), the cue sound f9 52 and the module 4 / 5 drawings (c3 24 / 25).
/// </summary>
public sealed partial class BattleEffectVm
{
    /// <summary>800cbb08: pad 1's held buttons as 800bec18 reads them each battle frame (8003569c: low byte L2 R2 L1 R1
    /// triangle circle cross square, high byte select L3 R3 start up right down left).</summary>
    public int HeldButtons;

    /// <summary>The module 4 / 5 files, matched whole (directory 14 file 4 / 5, both discs).</summary>
    private const string StretchModule = "6b53e33996d44b095b1264a6301956672547550c877a9589b50f05460b8c54ab", TrailModule = "f47e5565d4b6159c48bbe1ca09c4c9ca12948d65d1324739f120e5fe4cd80d32";
    /// <summary>The module 6 file, matched whole (directory 14 file 6, both discs).</summary>
    private const string WarpModule = "a647bafc3608e0d86dd5f72d6f867aef0e4004bc1f3b2a2079d5392dfce84d01";

    /// <summary>The screen warp c3 54 runs (module 6), while its loop holds the battle frame; null otherwise.</summary>
    public BattleScreenWarp? ScreenWarp;
    /// <summary>StoreImage (800448f8) on the battle's one VRAM: the words of (x, y, width, height).</summary>
    public Func<int, int, int, int, ushort[]>? StoreVram;
    /// <summary>StoreImage of the frame on screen (0, 0, 320, 224) as 15-bit words, row by row; null when nothing is drawn
    /// (headless runs).</summary>
    public Func<ushort[]?>? CaptureDisplay;

    /// <summary>c3 54 runs the warp's loop inside the opcode: met in the frame's task loop, at any step depth (the task's own
    /// step, or a step nested in one of its instructions: 82 800c1e5c steps the restarted program at once), every step stops
    /// right after it and the frame waits (<see cref="Frame"/>), then goes on from that instruction; met outside the task loop
    /// (a step the playback runs between frames) the frame cannot stop there, and the warp holds the frames that follow.</summary>
    private void HoldStep() { if (_inTaskLoop && _stepDepth >= 1) _stepHeld = true; else WarpOutsideFrame++; }
    /// <summary>c3 54s met outside the frame's task loop (reports).</summary>
    public int WarpOutsideFrame;

    /// <summary>One frame of the battle frame held by the screen warp's own VSync loop (801fcad8..801fcc5c): its tick, which
    /// the presenter draws; then the three frames after the loop, the last loading the kept places back and clearing (0, 0,
    /// 320, 448) to black (801fcccc..801fcd44); the battle frame then goes on.</summary>
    public void HoldFrame()
    {
        var warp = ScreenWarp ?? throw new BattleEffectException("The battle frame is held without a screen warp.");
        if (warp.FramesLeft > 0) { warp.Tick(); return; }
        if (++warp.After < 3) return;
        for (int n = 0; n < BattleScreenWarp.Kept.Length; n++) UploadVram?.Invoke(BattleScreenWarp.Kept[n].X, BattleScreenWarp.Kept[n].Y, 0x40, 0x100, warp.KeptWords[n]);
        ClearVram?.Invoke(0, 0, 320, 448);
        ScreenWarp = null;
    }

    /// <summary>800ba59c: heading +32 and the velocity from +18 &gt;&gt; 3 (cos/sin &gt;&gt; 1, &gt;&gt; 8).</summary>
    private static void JumpHeading(BattleEffectTask task, int heading)
    {
        task.Set16(0x32, heading); int speed = task.S32(0x18) >> 3;
        task.Set32(0xc, ((Xeno.Battling.BattlingMath.Cos((short)heading) >> 1) * speed) >> 8);
        task.Set32(0x14, -((Xeno.Battling.BattlingMath.Sin((short)heading) >> 1) * speed) >> 8);
    }

    /// <summary>88 800c18ec -> 800ba614: a jump to the destination (+a0..+a4) at the forward speed +18 under the gravity +1c:
    /// the destination's ground (800a5914 from +78 with depth 4, else 800a579c; 800a5870), the higher of it and the
    /// destination's y; d = SquareRoot0 of the planar distance; +10 = ((-g * d) &lt;&lt; 4) / (+18 &gt;&gt; 11) + (+18 * dy) / d;
    /// then the heading -ratan2(dz, dx) (800ba59c).</summary>
    private void JumpTo(BattleEffectTask task, int at)
    {
        JumpGeometry(task, out int heading, out int distance, out int y);
        int dy = unchecked((y << 16) - task.S32(4)) >> 16;
        int speed = task.S32(0x18) >> 11;
        if (distance == 0 || speed == 0) throw new BattleEffectException($"Battle effect 88 at 0x{at:x} (task {task.Name}): a jump with distance {distance} and speed +18 >> 11 = {speed} divides by zero (800ba70c / 800ba72c).");
        task.Set32(0x10, unchecked((-task.S32(0x1c) * distance) << 4) / speed + unchecked(task.S32(0x18) * dy) / distance);
        JumpHeading(task, heading);
    }

    private static void RegisterLateOpcodes()
    {
        Register(static (vm, task, at, o) => { vm.JumpTo(task, at); return Exit.Advance; }, 0x88);
        // 9e 800c188c: +9e = 1; while select (800cbb08 bit 100h) is not held the cursor stays and the step ends, else the
        // cursor advances and the step goes on (its wait ends it at the loop head).
        Register(static (vm, task, at, o) =>
        {
            task.Wait = 1;
            return (vm.HeldButtons & 0x100) != 0 ? Exit.Advance : Exit.Stop;
        }, 0x9e);
        // f9 5b / 5c (800b48ec / 800b4904 -> 800b6990): the drawing object's +44 / +4c (three s16) = the record at operand +
        // s16; 5d / 5e (800b491c / 800b4934 -> 800b69e4): += it.
        for (int k = 0; k < 4; k++)
        {
            int field = (k & 1) == 0 ? 0x44 : 0x4c; bool add = k >= 2;
            RegisterSub((vm, task, at, o) =>
            {
                int record = o.At + o.S16(0); var d = o.Data;
                for (int axis = 0; axis < 3; axis++)
                {
                    int value = (short)(d[record + axis * 2] | d[record + axis * 2 + 1] << 8);
                    task.SetObject16(field + axis * 2, add ? task.ObjectS16(field + axis * 2) + value : value);
                }
            }, 0x5b + k);
        }
        // f9 52 800b42ac: with a sound set (+50), 80039ec4(set +14 << 16 | u8, u8 channel): the sound on driver channel
        // (channel & fe) ^ 8 (the host gets the channel in bits 8.. of the sound).
        RegisterSub(static (vm, task, at, o) => { if (task.SoundSet != null) vm.Host.Sound(task, task.SoundSet, o[0] | o[1] << 8, 0x80039ec4); }, 0x52);
        // c3 24 800b4cdc -> 801fc7b0 (module 4): a module drawing task (8001d1d8, tick 801fc0ec, draw 801fc508) holding the
        // task (+48), its offset +38..+40 = 0; the task's +ac bit 5 is set. Each frame the offset gathers the task's velocity
        // and the task's place gives it back (the drawing stretches from the place).
        RegisterSub(static (vm, task, at, o) =>
        {
            if (vm.ModuleIdentity() != StretchModule) throw new BattleEffectException($"Battle effect c3 24 on {task.Name} calls 801fc7b0 of module {vm.ModuleLoaded}, whose code is not module 4's (the routine at that address is not ported).");
            task.SpeedWord |= 0x20;
            vm.StartModuleDrawing(task, new BattleStretchDrawing(task), "stretch");
        }, 0x24);
        // c3 54 800b4270 -> 801fc898 (module 6): the screen warp (BattleScreenWarp). The frame on screen goes to VRAM (2c0h,
        // 100h) with bit 15 set, the two Gear texture places it covers kept aside; the battle frame then waits while the
        // warp's own loop runs (HoldFrame).
        RegisterSub(static (vm, task, at, o) =>
        {
            if (vm.ModuleIdentity() != WarpModule) throw new BattleEffectException($"Battle effect c3 54 on {task.Name} calls 801fc898 of module {vm.ModuleLoaded}, whose code is not module 6's (the routine at that address is not ported).");
            var store = vm.StoreVram ?? throw new BattleEffectException($"Battle effect c3 54 on {task.Name} keeps VRAM rectangles (StoreImage 800448f8), and the interpreter has no VRAM owner.");
            var warp = new BattleScreenWarp(vm.ModuleByte(0xe14) != 0) { KeptWords = System.Array.ConvertAll(BattleScreenWarp.Kept, k => store(k.X, k.Y, 0x40, 0x100)) };
            if (vm.CaptureDisplay?.Invoke() is { } screen)
            {
                for (int n = 0; n < screen.Length; n++) screen[n] |= 0x8000;
                vm.UploadVram?.Invoke(BattleScreenWarp.CopyX, BattleScreenWarp.CopyY, 320, 224, screen);
            }
            vm.ScreenWarp = warp; vm.CountModule("warp");
            vm.HoldStep();
        }, 0x54);
        // c3 25 800b4cf0 -> 801fc6fc (module 5): a module drawing task (tick 801fc0ec, draw 801fc5c4) holding the task (+58),
        // +38..+40 = 0 and +48..+50 the task's place; +ac bit 5 set. Each frame +38 -= the task's forward speed +18.
        RegisterSub(static (vm, task, at, o) =>
        {
            if (vm.ModuleIdentity() != TrailModule) throw new BattleEffectException($"Battle effect c3 25 on {task.Name} calls 801fc6fc of module {vm.ModuleLoaded}, whose code is not module 5's (the routine at that address is not ported).");
            task.SpeedWord |= 0x20;
            vm.StartModuleDrawing(task, new BattleTrailDrawing(task, task.S32(0), task.S32(4), task.S32(8)), "trail");
        }, 0x25);
    }
}

/// <summary>Module 4's drawing (801fc7b0; tick 801fc0ec): offset +38..+40 += the task's velocity, the task's place -= it.
/// The draw (801fc508): the sprite's built parts repeated along x, their bounding width apart, from the offset's whole part
/// (+3a) right while a copy's left edge projects left of x 141h, then from +3a again left while a copy's right edge projects
/// at x 0 or more (the copy at +3a is drawn twice); see <see cref="Copies"/> and <see cref="PartCorners"/>.</summary>
public sealed class BattleStretchDrawing(BattleEffectTask task) : BattleModuleDrawing
{
    public readonly BattleEffectTask Task = task;
    public int X, Y, Z;

    /// <summary>801fc000: the bounding rectangle of the first <paramref name="count"/> built parts (x from 400h / -400h down
    /// and up, y alike): (min x, min y, max x + w, max y + h).</summary>
    public static (int Left, int Top, int Right, int Bottom) Bounds(byte[] parts, int count)
    {
        int left = 0x400, top = 0x400, right = -0x400, bottom = -0x400;
        for (int n = 0; n < count; n++)
        {
            int at = n * Xeno.Disc.SpriteBank.PartSize, x = XenoBinary.S16(parts, at), y = XenoBinary.S16(parts, at + 2);
            if (y < top) top = y; if (x < left) left = x; if (bottom < y + parts[at + 7]) bottom = y + parts[at + 7]; if (right < x + parts[at + 6]) right = x + parts[at + 6];
        }
        return ((short)left, (short)top, (short)right, (short)bottom);
    }

    /// <summary>801fc6c0..801fc77c: the x offsets the parts are drawn at, in draw order; <paramref name="screenX"/> projects a
    /// sprite-local point (x, y, 0) to its screen x (8004a64c). Stops after <paramref name="limit"/> copies (retail loops
    /// for as long as the projection allows, without end for a width of 0).</summary>
    public System.Collections.Generic.List<int> Copies(byte[] parts, int count, Func<int, int, int> screenX, int limit = 256)
    {
        var (left, top, right, _) = Bounds(parts, count); int width = right - left;
        var offsets = new System.Collections.Generic.List<int>();
        for (int x = (short)(X >> 16); offsets.Count < limit && screenX((short)(left + x), top) < 0x141; x = (short)(x + width)) offsets.Add(x);
        for (int x = (short)(X >> 16); offsets.Count < limit && screenX((short)(right + x), top) >= 0; x = (short)(x - width)) offsets.Add(x);
        return offsets;
    }

    /// <summary>801fc168 for part <paramref name="n"/> at (<paramref name="dx"/>, <paramref name="dy"/>): the four corners
    /// (x, y), (x + w, y), (x, y + h), (x + w, y + h), the two x swapped when mirrored (+14 bit 4) and the two y when flipped
    /// (bit 5), plus the offset, each axis kept to 16 bits and shifted by the sprite's +40 bits 8..12 (RotTransPers4 8004a7bc
    /// projects them with z 0); u .. u + w - 1 and v .. v + h - 1 across them.</summary>
    internal static void PartBounds(byte[] parts, int n, out int x0, out int x1, out int y0, out int y1)
    {
        int at = n * Xeno.Disc.SpriteBank.PartSize, x = XenoBinary.S16(parts, at), y = XenoBinary.S16(parts, at + 2);
        int w = parts[at + 6], h = parts[at + 7]; uint flags = XenoBinary.U32(parts, at + 0x14);
        x0 = (flags & 0x10) != 0 ? x + w : x; x1 = (flags & 0x10) != 0 ? x : x + w;
        y0 = (flags & 0x20) != 0 ? y + h : y; y1 = (flags & 0x20) != 0 ? y : y + h;
    }

    public static (int X, int Y)[] PartCorners(byte[] parts, int n, int dx, int dy, int shift)
    {
        PartBounds(parts, n, out int x0, out int x1, out int y0, out int y1);
        int X(int v) => (short)((short)(v + dx) << shift); int Y(int v) => (short)((short)(v + dy) << shift);
        return [(X(x0), Y(y0)), (X(x1), Y(y0)), (X(x0), Y(y1)), (X(x1), Y(y1))];
    }
    public override bool Tick()
    {
        int vx = Task.S32(0xc), vy = Task.S32(0x10), vz = Task.S32(0x14);
        X += vx; Y += vy; Z += vz;
        Task.Set32(0, Task.S32(0) - vx); Task.Set32(4, Task.S32(4) - vy); Task.Set32(8, Task.S32(8) - vz);
        return false;
    }
}

/// <summary>Module 5's drawing (801fc6fc; tick 801fc0ec): +48..+50 the place it started from, +38 -= the task's forward
/// speed +18 each frame. Its draw (801fc5c4) puts the task back at the start, rebuilds the task's object matrix (80022038)
/// with the place's whole parts as its translation (80049d9c), composes the frame's view 8004fbb8 with it (CompMatrix
/// 8004931c) and draws the task's built parts 16 times side by side (<see cref="Offsets"/>, <see cref="PartCorners"/>), each
/// part a POLY_FT4 filed at its own entry (<see cref="BattleCamera.QuadEntry"/>).</summary>
public sealed class BattleTrailDrawing(BattleEffectTask task, int x, int y, int z) : BattleModuleDrawing
{
    public readonly BattleEffectTask Task = task;
    public readonly int StartX = x, StartY = y, StartZ = z;
    public int Length;
    public override bool Tick() { Length -= Task.S32(0x18); return false; }

    /// <summary>801fc5e4..801fc654: the task's place becomes the start (+48..+50), 80022038 rebuilds its object matrix when +3c
    /// bit 28 is set, and 80049d9c puts the place's whole parts in the matrix's translation.</summary>
    public override void Draw()
    {
        Task.Set32(0, StartX); Task.Set32(4, StartY); Task.Set32(8, StartZ);
        BattleEffectVm.RebuildObjectMatrix(Task);
    }

    /// <summary>The matrix the parts are projected with (801fc658..801fc680): CompMatrix(the frame's view, the task's object
    /// matrix at its place).</summary>
    public Xeno.Field.GteMatrix Matrix(in Xeno.Field.GteMatrix view) => Xeno.Field.PsxGte.CompMatrix(view, BattleEffectVm.ObjectMatrix(Task) with { TX = Task.S16(2), TY = Task.S16(6), TZ = Task.S16(0xa) });

    /// <summary>801fc000: the parts' bounding width (right - left of x .. x + w).</summary>
    public static int Width(byte[] parts, int count)
    {
        int left = 0x400, right = -0x400;
        for (int n = 0; n < count; n++)
        {
            int at = n * Xeno.Disc.SpriteBank.PartSize, x = (short)(parts[at] | parts[at + 1] << 8);
            left = Math.Min(left, x); right = Math.Max(right, x + parts[at + 6]);
        }
        return (short)right - (short)left;
    }

    /// <summary>801fc684..801fc6cc: the 16 x offsets the parts are drawn at: (+38 &gt;&gt; 16) % width - width, then a width
    /// further each time; none for a width of 0 (the division is undefined).</summary>
    public int[] Offsets(int width)
    {
        if (width == 0) return [];
        var offsets = new int[16]; int x = (short)(Length >> 16) % width - width;
        for (int copy = 0; copy < 16; copy++, x += width) offsets[copy] = x;
        return offsets;
    }

    /// <summary>801fc110 for part <paramref name="n"/> at x offset <paramref name="dx"/>: the corner vectors v0..v3 handed to
    /// RotTransPers4 (z 0): (x, y), (x + w, y), (x + w, y + h), (x, y + h) with the two x swapped when mirrored (+14 bit 4)
    /// and the two y when flipped (bit 5), plus the offset, kept to 16 bits and shifted by +40 bits 8..12 (as s16); none when
    /// v1's x is negative, and v0 / v3 start at x 0 when v0's is. Packet corners 0, 1, 2, 3 are v0, v1, v3, v2 (u .. u + w - 1,
    /// v .. v + h - 1 across them).</summary>
    public static (short X, short Y)[]? PartCorners(byte[] parts, int n, int dx, int shift)
    {
        BattleStretchDrawing.PartBounds(parts, n, out int x0, out int x1, out int y0, out int y1);
        short X(int v) => (short)((short)(v + dx) << shift); short Y(int v) => (short)((short)v << shift);
        short left = X(x0), right = X(x1);
        if (right < 0) return null;
        if (left < 0) left = 0;
        return [(left, Y(y0)), (right, Y(y0)), (right, Y(y1)), (left, Y(y1))];
    }
}
