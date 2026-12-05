// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>The cutscene task routines of the program's 8007de14..8007ff6c block (registered by the set-up 8007d918), each
/// reimplemented once: the script director, the approaching camera, the lander, the five beams and the glow. Each routine's
/// whole instruction range and its jump tables are verified by digest (<see cref="WorldMapProgram.Digest"/>); the constants
/// below carry the address of the instruction that holds them.</summary>
public static partial class WorldMapCutsceneRoutines
{
    private static readonly HashSet<(WorldMapProgram, long)> Verified = new();
    /// <summary>Checks instruction (or table) ranges against their digests once per program.</summary>
    private static void ExpectDigest(WorldMapProgram program, string what, params (long Start, long End, string Hash)[] ranges)
    {
        lock (Verified)
        {
            if (Verified.Contains((program, ranges[0].Start))) return;
            foreach (var (start, end, hash) in ranges)
                if (program.Digest(start, end) != hash) throw new InvalidDataException($"Unverified {what}: {start:x8}..{end:x8} has digest {program.Digest(start, end)}, expected {hash}.");
            Verified.Add((program, ranges[0].Start));
        }
    }

    /// <summary>80089514: the particles an emitter group spawned are cleared (group * 8 + n ids in [8009bdf4]); recorded with
    /// its group.</summary>
    public const uint ParticleClear = 0x80089514;

    /// <summary>The scratch angles 1f8000a8 an emitter call passes as a2 (the emitter's turn), recorded as the pointer the
    /// retail call passes.</summary>
    private const int ScratchAngles = 0x1f8000a8;

    private static void EmitAt(WorldMapCutscene map, int group, int x, int y, int z, int third) => map.Call(EmitterStart, group, 1, (short)x, (short)y, (short)z, third);
    /// <summary>An emitter start with the scratch angles 1f8000a8 (pitch, yaw, roll) as its turn.</summary>
    private static void EmitTurned(WorldMapCutscene map, int group, int x, int y, int z, (short Pitch, short Yaw, short Roll) turn)
        => map.Call(EmitterStart, group, 1, (short)x, (short)y, (short)z, ScratchAngles, turn.Pitch, turn.Yaw, turn.Roll);
    /// <summary>The turn of the fixed tilt: (0, ratan2(0x85a, 0xda6) &amp; 0xfff, 0) (8007f6cc..8007f708, 8007fb0c..8007fb54).</summary>
    private static (short, short, short) TiltTurn(WorldMapCutscene map) => (0, (short)(map.Program.Yggdrasil.Arctangent.Atan2(0x85a, 0xda6) & 0xfff), 0);

    private static void Messages(WorldMapCutscene map, params (int Slot, int Message)[] messages) { foreach (var (slot, message) in messages) map.Message(slot, message); }

    /// <summary>
    /// The script director 8007de14 / 8007de98. Init: the command and wait lists of the arrival position (8009a65c + position
    /// * 8: two pointers), +0x54 / +0x58 = the lists, the first command the phase, the first wait +0x22, +0x50 = 1. Update
    /// (jump table 0x8006fd8c, 0x41 entries): phase 1 counts +0x22 down and past zero takes the next command and wait;
    /// every command makes its calls and returns to phase 1: 2 sounds 0x1c..0x1e with messages; 3 clears particles 0x22..0x24
    /// with messages; 4, 5, 8, 16..18, 24, 25 messages to the camera, lander and beams; 6 / 9 darken (message 0xd to the
    /// fader, blend 1, step 0x40 / 0x80); 7 / 10 clear (0xc) with messages; 61 the arrival's three sounds (8009a5a0 +
    /// position * 6); 62 sounds 0x19..0x1b; 63 darkens with blend 2, step 4; 64 ends the loop (exit code 0).
    /// </summary>
    public sealed class ScriptDirector : IWorldMapTask
    {
        public static readonly ScriptDirector Instance = new();
        private static void Verify(WorldMapProgram program) => ExpectDigest(program, "script director", (0x8007de14, 0x8007e450, "190f652180f4815f"), (0x8006fd8c, 0x8006fe90, "b4667c1958a812bb"));
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program; Verify(program);
            long scripts = 0x8009a65c + map.Arrival * 8;                                            // 8007de34 / 8007de48
            uint commands = (uint)program.Word(scripts), waits = (uint)program.Word(scripts + 4);
            slot.Word(0x54, unchecked((int)commands)); slot.Word(0x50, 0); slot.Word(0x58, unchecked((int)waits));
            slot.Phase = program.Half(commands); slot.Frames = program.Half(waits); slot.Word(0x50, 1);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program; Verify(program);
            void Sounds(params int[] sounds) { foreach (int sound in sounds) map.Call(SoundStart, sound); }
            void Fader(int message, int blend, int step) { map.Message(0, message); map.FadeBlend = blend; map.FadeStep = step; }
            var others = new[] { (4, 3), (5, 3), (6, 3), (7, 3), (8, 3) };
            switch (slot.Phase)
            {
                case 1:                                                                                    // 8007dee0
                {
                    slot.Frames--;
                    if (slot.Frames >= 0) return 1;
                    int index = slot.Word(0x50);
                    slot.Phase = program.Half((uint)slot.Word(0x54) + index * 2); slot.Frames = program.Half((uint)slot.Word(0x58) + index * 2); slot.Word(0x50, index + 1);
                    return 1;
                }
                case 2: Sounds(0x1c, 0x1d, 0x1e); Messages(map, (2, 2), (3, 2)); Messages(map, others); break;   // 8007df3c
                case 3:                                                                                    // 8007dff8
                    foreach (int group in new[] { 0x22, 0x23, 0x24 }) map.Call(ParticleClear, group);
                    Messages(map, (2, 3), (3, 3)); Messages(map, others); break;
                case 4: Messages(map, (2, 4), (3, 4)); Messages(map, others); break;                     // 8007e06c
                case 5: Messages(map, (2, 5)); break;                                                     // 8007e0c8
                case 6: Fader(0xd, 1, 0x40); break;                                                       // 8007e0dc
                case 7: Messages(map, (3, 5), (4, 4), (5, 4), (6, 4), (7, 4), (8, 4)); Fader(0xc, 1, 0x40); break; // 8007e0fc
                case 8: Messages(map, (2, 6)); break;                                                     // 8007e164
                case 9: Fader(0xd, 1, 0x80); break;                                                       // 8007e178
                case 10: Fader(0xc, 1, 0x80); Messages(map, (9, 1), (2, 7)); break;                        // 8007e198
                case 16: Messages(map, (2, 4), (3, 0x10)); Messages(map, others); break;                  // 8007e1dc
                case 17: Messages(map, (2, 0x10)); break;                                                 // 8007e238
                case 18: Messages(map, (2, 0x11)); break;                                                 // 8007e24c
                case 24: Messages(map, (2, 4), (3, 0x18)); Messages(map, others); break;                  // 8007e260
                case 25: Messages(map, (2, 0x18)); break;                                                 // 8007e2bc
                case 61:                                                                                   // 8007e2d0: 8009a5a0 + position * 6
                    for (int index = 0; index < 3; index++) map.Call(SoundStart, program.Half(0x8009a5a0 + map.Arrival * 6 + index * 2) & 0xffff);
                    break;
                case 62: Sounds(0x19, 0x1a, 0x1b); break;                                                 // 8007e38c
                case 63: Fader(0xd, 2, 4); break;                                                         // 8007e3f4
                case 64: map.Enabled = 0; map.ExitCode = 0; slot.Phase = 0; return 1;                     // 8007e424
                default: return 1;
            }
            slot.Phase = 1;                                                                                // 8007e41c
            return 1;
        }
    }

    /// <summary>
    /// The approaching camera 8007e450 / 8007e4e4. Init: draw form 0, +0x7c 0x1000, screen centre y 0x78, the target and the
    /// place 8009d55c at the focus, message 1 to itself, +0x58 0x40, phase and +0x50 cleared. Update: a
    /// message (jump table 0x8006fe94) sets the distance and angles of a view (1..4, 6, 17) or starts a move (5, 16, 24; 7
    /// a shake); with draw form 0 the camera record follows (80096f18). Phases (jump table 0x8006fef4): 1, 16 and 24 move the
    /// target -0x42d00 in x and 0x6d300 in z a frame (the terrain window with it) to their stops, turning (yaw -8, pitch by
    /// +0x5c, +0x5c growing 0x300) and drawing back 0x8000; 3 moves (-0x4c400, +0xff80, -0x65580) to its stop drawing back
    /// 0x20000, yaw +0x20, pitch -4; 4 and 25 ease a turn out; 2, 5 and 17 ease the shake (+0x7c) back to 0x1000. Every frame
    /// shakes the record's y by rand % (+0x7c &gt;&gt; 12) - (+0x7c &gt;&gt; 13) (kernel 8003fa38).
    /// </summary>
    public sealed class ApproachCamera : IWorldMapTask
    {
        public static readonly ApproachCamera Instance = new();
        private static void Verify(WorldMapProgram program) => ExpectDigest(program, "approach camera", (0x8007e450, 0x8007ebbc, "359e73b48329029a"), (0x8006fe94, 0x8006fef4, "4d071e01ca59c056"), (0x8006fef4, 0x8006ff5c, "a4b6d7bc3cfe339e"));
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            map.DrawForm = 0; slot.Word(0x7c, 0x1000); map.CentreY = 0x78;
            for (int word = 0; word < 3; word++) map.Target[word] = map.Position[word] = map.Focus[word];   // 8007e49c..8007e4c4
            slot.Message = 1; slot.Word(0x58, 0x40); slot.Phase = 0; slot.Word(0x50, 0);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            void View(int distance, int pitch, int yaw) { map.Distance = distance; slot.Message = 0; map.Pitch = (short)pitch; map.Yaw = (short)yaw; map.Roll = 0; }
            void Start(int phase) { slot.Phase = (short)phase; slot.Message = 0; slot.Word(0x5c, -0x8000); }
            switch (slot.Message)
            {
                case 1: View(0x500000, 0x150, 0xf50); break;                                              // 8007e540
                case 2: View(0x4d0000, 0xc60, 0x380); break;                                              // 8007e564
                case 3: View(0x400000, 0x30, 0x160); break;                                               // 8007e588
                case 4: View(0x400000, 0x30, 0x960); break;                                               // 8007e5ac
                case 5: Start(1); break;                                                                  // 8007e5d0
                case 6: slot.Phase = 3; slot.Word(0x7c, 0x1000); View(0x200000, -0x58, 0xe58); break;     // 8007e5d8
                case 7: slot.Phase = 5; slot.Message = 0; slot.Word(0x7c, 0x40000); break;                // 8007e60c
                case 16: Start(0x10); break;                                                              // 8007e624
                case 17: slot.Phase = 0x10; slot.Word(0x7c, 0x1000); View(0x400000, 0xe0, 0x798); break;  // 8007e62c
                case 24: Start(0x18); break;                                                              // 8007e674
            }
            if (map.DrawForm == 0) { map.Wrap(slot, 0x28); map.Look(); }                                  // 8007e688..8007e6c4
            // 8007ea70: the move's turn.
            void Turn()
            {
                map.Wrap(slot, 0x28);
                map.Yaw -= 8; map.Pitch = (short)(map.Pitch + (slot.Word(0x5c) >> 12)); slot.Word(0x5c, slot.Word(0x5c) + 0x300);
                map.Distance += 0x8000;
                if (map.Pitch >= 0x81) map.Pitch = 0x80;
            }
            // 8007e6f8 / 8007e914 / 8007e9b8: x -0x42d00, z +0x6d300 a frame until x is at most the stop and z past it.
            void Move(int stopX, int stopZ, Action reached)
            {
                map.Target[0] += -0x42d00; map.Target[2] += 0x6d300;
                if (!(stopX - 1 < map.Target[0]) && stopZ < map.Target[2]) { map.Target[0] = stopX; map.Target[2] = stopZ; reached(); }
                else { map.Window[0] += -0x42d00; map.Window[2] += 0x6d300; }
                Turn();
            }
            void Ease(int step) { slot.Word(0x7c, slot.Word(0x7c) - step); if (slot.Word(0x7c) < 0x1000) slot.Word(0x7c, 0x1000); }
            switch (slot.Phase)
            {
                case 1: Move(0x1f9e000, 0x5998000, () => { slot.Phase = 2; slot.Word(0x7c, 0x10000); }); break;
                case 2: Ease(0x80); break;                                                               // 8007e778
                case 3:                                                                                   // 8007e784
                    map.Target[0] += -0x4c400; map.Target[1] += 0xff80; map.Target[2] += -0x65580;
                    if (!(0x1497fff < map.Target[0]) && !(0x4af1fff < map.Target[2])) { map.Target[0] = 0x1498000; map.Target[2] = 0x4af2000; slot.Phase = 4; slot.Word(0x5c, 0x20000); }
                    else { map.Window[0] += -0x4c400; map.Window[2] += -0x65580; }
                    map.Wrap(slot, 0x28); map.Distance += 0x20000; map.Yaw += 0x20; map.Pitch -= 4;
                    break;
                case 4:                                                                                   // 8007e8b0
                    map.Yaw = (short)(map.Yaw + (slot.Word(0x5c) >> 12)); slot.Word(0x5c, slot.Word(0x5c) - 0x800);
                    if (slot.Word(0x5c) < 0) { slot.Word(0x5c, 0); slot.Phase = 0; }
                    break;
                case 5:                                                                                   // 8007e8ec
                    slot.Word(0x7c, slot.Word(0x7c) - 0x2000);
                    if (slot.Word(0x7c) < 0x1000) { slot.Word(0x7c, 0x1000); slot.Phase = 0; }
                    break;
                case 0x10: Move(0x1f9e000, 0x5998000, () => { slot.Phase = 0x11; slot.Word(0x7c, 0x8000); }); break;
                case 0x11: Ease(0x200); break;                                                           // 8007e994
                case 0x18: Move(0x2152000, 0x5aa3000, () => { slot.Phase = 0x19; slot.Word(0x60, 0x10000); }); break;
                case 0x19:                                                                                // 8007eaf4
                    map.Yaw = (short)(map.Yaw - (slot.Word(0x60) >> 12)); slot.Word(0x60, slot.Word(0x60) - 0x200);
                    if (slot.Word(0x60) < 0) slot.Word(0x60, 0);
                    break;
            }
            // 8007eb28: the shake (signed division remainder).
            int shake = map.NextRandom() % (slot.Word(0x7c) >> 12) - (slot.Word(0x7c) >> 13);
            map.Camera[1] += (short)shake; map.Camera[5] += (short)shake;
            return 1;
        }
    }

    /// <summary>The lander's and beams' fixed turn: rows (0xda6, 0, 0x85a), (0, -0x1000, 0), (-0x85a, 0, 0xda6)
    /// (8007f630..8007f668, 8007fb9c..8007fbd0).</summary>
    private static BattlingMatrix Tilt() => new() { M00 = 0xda6, M01 = 0, M02 = 0x85a, M10 = 0, M11 = -0x1000, M12 = 0, M20 = -0x85a, M21 = 0, M22 = 0xda6 };

    /// <summary>A spinning instance: its z angle turns 0x100 a frame (12 bits); its rotation is the turn times RotMatrixYXZ of
    /// its angles (MulMatrix0 8004920c), scaled by (sx, sy, sz) (ScaleMatrix 80049dcc).</summary>
    private static void Spin(WorldMapLandmarkInstance instance, in BattlingMatrix turn, int sx, int sy, int sz)
    {
        instance.RotationZ = (short)((instance.RotationZ + 0x100) & 0xfff);
        var own = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(instance.RotationX, instance.RotationY, instance.RotationZ, ref own);
        var product = new BattlingMatrix(); BattlingMath.MulMatrix0(turn, own, ref product);
        BattlingMath.ScaleMatrix(ref product, sx, sy, sz);
        instance.Rotation = product; instance.Turned = true;
    }

    /// <summary>
    /// The lander 8007eca4 / 8007ee34 (instance 1 with 2 and 3 hanging from it). Init: 8007ebbc makes instances 1..3's
    /// packets semi-transparent (abr 3, 3, 1); instance 1 shown, unturned; the direction +0x38..+0x40 (-0x85a, 0, 0xda6), the
    /// stop +0x50 / +0x54 of the arrival position (8009a674 + position * 8, x and z &lt;&lt; 12) and the place 13952
    /// directions before the focus. Update: any message resets the direction and the stop; messages (jump table 0x8006ff5c)
    /// 1..4, 16, 24 put the lander back on its line (and 4, 16, 24 start moving phases), 5 aims it at (0x1f9e000, 0x5998000)
    /// along (-0x988, 0x227, -0xcab). The place advances by the direction &lt;&lt; 7. Phases (jump table 0x8006ffbc): 0 stops
    /// at the arrival's stop and messages the beams; 1 and 16 reach (0x1f9e000, 0x5998000) and start emitters 0x20 (0x21);
    /// 2 lands on the ground (80093978 at (0x1498000, 0x4af2000)) with emitters 0x25..0x27; 3, 17 and 24 hide instances 1..3
    /// at their stops (17 ends the task with messages 5, 24 with messages 2). Instance 1 stands at the wrapped place; while
    /// flying (0, 1, 16, 24) it spins under the fixed turn, while landing (2, 3) under the turn that faces its direction
    /// (OuterProduct12 8004a480 with the up axis, VectorNormal, transposed 8004a8ec), scaled (0x800, 0x800, 0x1800), with
    /// emitter 0x22 at the place; phases 4, 17 and 65 stop emitter 0x22.
    /// </summary>
    public sealed class Lander : IWorldMapTask
    {
        public static readonly Lander Instance = new();
        private static void Verify(WorldMapProgram program) => ExpectDigest(program, "lander", (0x8007eca4, 0x8007f8ac, "a8e657713f200b26"), (0x8006ff5c, 0x8006ffbc, "7334dbbe0c42d267"), (0x8006ffbc, 0x800700c4, "7108d522d1edb8a7"), (0x800700c4, 0x800701cc, "6cf6908edf9ede21"));
        private static void Aim(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            slot.Word(0x38, -0x85a); slot.Word(0x3c, 0); slot.Word(0x40, 0xda6);
            long stop = 0x8009a674 + map.Arrival * 8;                                                   // 8007ed88 / 8007eda0
            slot.Word(0x50, map.Program.Half(stop) << 12); slot.Word(0x54, map.Program.Half(stop + 4) << 12);
        }
        /// <summary>The place on the lander's line: the focus less 13952 directions, plus the given multiple in x and z.</summary>
        private static void Line(WorldMapCutscene map, WorldMapTaskSlot slot, int ahead, bool height)
        {
            unchecked
            {
                slot.Word(0x28, map.Focus[0] - slot.Word(0x38) * 13952 + slot.Word(0x38) * ahead);
                if (height) slot.Word(0x2c, map.Focus[1]);
                slot.Word(0x30, map.Focus[2] - slot.Word(0x40) * 13952 + slot.Word(0x40) * ahead);
            }
        }
        private static void Hide(WorldMapCutscene map) { map.Instances[3].Hidden = 1; map.Instances[2].Hidden = 1; map.Instances[1].Hidden = 1; }

        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            map.Instances[2].Parent = 1; map.Instances[3].Parent = 1;                                   // 8007ecc0 / 8007eccc: 800848b4(1, 2), (1, 3)
            map.Instances[1].Packets.Beam(3); map.Instances[2].Packets.Beam(3); map.Instances[3].Packets.Beam(1);   // 8007ecfc, 8007ed14, 8007ed2c
            var body = map.Instances[1];
            body.Hidden = 0; body.RotationX = body.RotationY = body.RotationZ = 0;
            BattlingMath.RotMatrixYXZ(0, 0, 0, ref body.Rotation); body.Turned = true;
            slot.Phase = 0; Aim(map, slot);
            Line(map, slot, 0, true);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            short result = 1;
            if (slot.Message != 0) Aim(map, slot);
            void Take(int phase) { slot.Message = 0; slot.Phase = (short)phase; }
            switch (slot.Message)
            {
                case 1: Take(0); Line(map, slot, 0, true); break;                                         // 8007ef10
                case 2: Take(0); Line(map, slot, 11520, false); break;                                    // 8007ef88
                case 3: Take(0); Line(map, slot, 7680, false); break;                                     // 8007f018
                case 4: Take(1); Line(map, slot, 13056, false); break;                                    // 8007f0a4
                case 5:                                                                                   // 8007f0b0
                    slot.Phase = 2; slot.Word(0x38, -0x988); slot.Word(0x3c, 0x227); slot.Word(0x40, -0xcab); slot.Message = 0;
                    slot.Word(0x28, 0x1f9e000); slot.Word(0x30, 0x5998000);
                    break;
                case 16:                                                                                  // 8007f0f0
                    slot.Message = 0; slot.Phase = 0x10;
                    slot.Word(0x28, unchecked(slot.Word(0x38) * 13056 + 0x56f2000)); slot.Word(0x30, unchecked(slot.Word(0x40) * 13056 + 0x7f2c000));
                    break;
                case 24: Take(0x18); Line(map, slot, 13056, false); break;                                // 8007f150
            }
            // 8007f1ec: the place advances.
            slot.Word(0x28, slot.Word(0x28) + (slot.Word(0x38) << 7)); slot.Word(0x2c, slot.Word(0x2c) + (slot.Word(0x3c) << 7)); slot.Word(0x30, slot.Word(0x30) + (slot.Word(0x40) << 7));
            int x = slot.Word(0x28), y = slot.Word(0x2c), z = slot.Word(0x30);
            var beams = new[] { 4, 5, 6, 7, 8 };
            switch (slot.Phase)
            {
                case 0:                                                                                   // 8007f250
                    if (x < slot.Word(0x50) && slot.Word(0x54) < z) { slot.Word(0x28, slot.Word(0x50)); slot.Word(0x30, slot.Word(0x54)); foreach (int beam in beams) map.Message(beam, 2); }
                    break;
                case 1:                                                                                   // 8007f2cc
                    if (!(0x1f9dfff < x) && 0x5998000 < z)
                    {
                        slot.Word(0x28, 0x1f9e000); slot.Word(0x30, 0x5998000); slot.Phase = 0x40;
                        EmitAt(map, 0x20, 0x1f9e000 >> 12, y >> 12, 0x5998000 >> 12, 0);
                    }
                    break;
                case 2:                                                                                   // 8007f348
                    if (unchecked((int)0xfff80000) < y)
                    {
                        int ground = map.Package.GroundHeight(0x1498000, 0x4af2000) >> 12;
                        foreach (int group in new[] { 0x25, 0x26, 0x27 }) EmitAt(map, group, 0x1498, ground, 0x4af2, 0);
                        slot.Phase = 3;
                    }
                    break;
                case 3:                                                                                   // 8007f3c4
                    if (0x100000 < y)
                    {
                        slot.Word(0x28, x - (slot.Word(0x38) << 7)); slot.Word(0x2c, y - (slot.Word(0x3c) << 7)); slot.Word(0x30, z - (slot.Word(0x40) << 7));
                        Hide(map); slot.Phase = 0x41;
                    }
                    break;
                case 0x10:                                                                                // 8007f428
                    if (!(0x1f9dfff < x) && 0x5998000 < z)
                    {
                        slot.Phase = 0x11;
                        EmitAt(map, 0x20, 0x1f9e, y >> 12, 0x5998, 0); EmitAt(map, 0x21, 0x1f9e, y >> 12, 0x5998, 0);
                    }
                    break;
                case 0x11:                                                                                // 8007f4a0
                    if (!(0x199cfff < x) && 0x6367000 < z)
                    {
                        slot.Word(0x28, 0x199d000); slot.Word(0x30, 0x6367000); Hide(map);
                        foreach (int beam in beams) map.Message(beam, 5);
                        result = 3;
                    }
                    break;
                case 0x18:                                                                                // 8007f52c
                    if (!(0x1eb4fff < x) && 0x5ee6000 < z) { Hide(map); foreach (int beam in beams) map.Message(beam, 2); slot.Phase = 0x41; }
                    break;
                case 0x40: slot.Word(0x28, 0x1f9e000); slot.Word(0x30, 0x5998000); break;               // 8007f5ac
                case 0x41: result = 3; break;                                                             // 8007f5c8
            }
            map.Wrap(slot, 0x28);
            var body = map.Instances[1];
            body.X = slot.Word(0x28) >> 12; body.Y = slot.Word(0x2c) >> 12; body.Z = slot.Word(0x30) >> 12; body.Moved = true;
            (short, short, short) turn;
            switch (slot.Phase)
            {
                case 0 or 1 or 0x10 or 0x18: Spin(body, Tilt(), 0x800, 0x800, 0x1800); turn = TiltTurn(map); break; // 8007f630
                case 2 or 3:                                                                              // 8007f71c
                {
                    // 80097070 reads the facing's angles into the scratch the emitter takes.
                    var direction = new BattlingVector(0x988, -0x227, -0xcab);
                    var side = BattlingMath.OuterProduct12(new BattlingVector(0, 0x1000, 0), direction);
                    BattlingMath.Normalize(side.X, side.Y, side.Z, out var c);
                    var top = BattlingMath.OuterProduct12(direction, new BattlingVector(c.X, c.Y, c.Z));
                    BattlingMath.Normalize(top.X, top.Y, top.Z, out var u);
                    var facing = new BattlingMatrix { M00 = (short)c.X, M01 = (short)c.Y, M02 = (short)c.Z, M10 = (short)u.X, M11 = (short)u.Y, M12 = (short)u.Z, M20 = (short)direction.X, M21 = (short)direction.Y, M22 = (short)direction.Z };
                    if (!map.AnglesOf(facing, out short pitch, out short yaw, out short roll)) throw new InvalidDataException("Lander: the facing is vertical (80097070 would keep stale scratch angles).");
                    turn = (pitch, yaw, roll);
                    BattlingMath.Transpose(facing, out var transposed);
                    Spin(body, transposed, 0x800, 0x800, 0x1800);
                    break;
                }
                case 4 or 0x11 or 0x41: map.Call(EmitterStop, 0x22); return result;                     // 8007f70c
                default: return result;
            }
            EmitTurned(map, 0x22, slot.Word(0x28) >> 12, slot.Word(0x2c) >> 12, slot.Word(0x30) >> 12, turn);
            return result;
        }
    }

    /// <summary>
    /// The beams 8007f8ac / 8007f968 (slots 4..8, each turning the instance of its slot number). Init: 8007ebbc sets the
    /// instance's packets (abr 1 for slot 8, else 3); the direction (-0x85a, 0, 0xda6), phase 0, the scale +0x5c of the slot (8009a68c +
    /// (slot - 4) * 2), +0x22 0x3c. Update: messages (jump table 0x800701cc) 2 and 5 hold (phase 1), 3 and 4 restore the
    /// instance (shown, unturned, the scale back, emitters 0x23 / 0x24 stopped; 3 to phase 0 with +0x22 0x3c, 4 to phase 1
    /// with 4). Phase 0 follows the lander (slot 3's place) with emitters 0x23 and 0x24 beside it; phase 1 counts +0x22 out,
    /// then shrinks the scale 0x80 a frame. The instance spins under the fixed turn at the place, scaled (+0x5c, +0x5c,
    /// 0x2000); a negative scale hides it and ends the task.
    /// </summary>
    public sealed class Beam : IWorldMapTask
    {
        public static readonly Beam Instance = new();
        private static void Verify(WorldMapProgram program) => ExpectDigest(program, "beam", (0x8007f8ac, 0x8007fc8c, "27ca49dbec1b55e2"), (0x800701cc, 0x800701e0, "fc0ba0b2d1dce4c6"));
        private static int Scale(WorldMapCutscene map, int index) => map.Program.Half(0x8009a684 + index * 2) & 0xffff;   // 8007f93c / 8007fa64
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            int index = SlotOf(map, slot);
            if (index < 4 || index >= map.Instances.Length) throw new InvalidDataException($"The beam task runs in slot {index}, which names no beam instance.");
            slot.Word(0x38, -0x85a); slot.Word(0x40, 0xda6); slot.Phase = 0; slot.Word(0x3c, 0);
            slot.Word(0x5c, Scale(map, index)); slot.Frames = 0x3c;
            map.Instances[index].Packets.Beam(index - 4 == 4 ? 1 : 3);                                  // 8007f8f4..8007f910
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            int index = SlotOf(map, slot); var instance = map.Instances[index];
            void Restore()
            {
                slot.Word(0x5c, Scale(map, index));
                instance.Hidden = 0; instance.RotationX = instance.RotationY = instance.RotationZ = 0;
                BattlingMath.RotMatrixYXZ(0, 0, 0, ref instance.Rotation); instance.Turned = true;
                map.Call(EmitterStop, 0x23); map.Call(EmitterStop, 0x24);
            }
            switch (slot.Message)
            {
                case 1: slot.Message = 0; break;                                                          // 8007f9f8
                case 2: slot.Phase = 1; slot.Message = 0; break;                                          // 8007fa00
                case 3: slot.Frames = 0x3c; slot.Word(0x38, -0x85a); slot.Word(0x40, 0xda6); slot.Message = 0; slot.Phase = 0; slot.Word(0x3c, 0); Restore(); break; // 8007fa10
                case 4: slot.Frames = 4; slot.Phase = 1; slot.Message = 0; Restore(); break;              // 8007fa40
                case 5: slot.Phase = 1; slot.Message = 0; slot.Frames = 0x1e; break;                     // 8007fa9c
            }
            if (slot.Phase == 0)                                                                          // 8007fad0
            {
                var lander = map.Tasks[3];                                                                // 8007f998: the task list + 0x180
                slot.Word(0x28, lander.Word(0x28)); slot.Word(0x2c, lander.Word(0x2c)); slot.Word(0x30, lander.Word(0x30));
                int ex = (slot.Word(0x28) + 0x42d000) >> 12, ey = slot.Word(0x2c) >> 12, ez = (slot.Word(0x30) + unchecked((int)0xff92d000)) >> 12;
                EmitTurned(map, 0x23, ex, ey, ez, TiltTurn(map)); EmitTurned(map, 0x24, ex, ey, ez, TiltTurn(map));
            }
            else if (slot.Phase == 1)                                                                     // 8007fb70
            {
                slot.Frames--;
                if (slot.Frames < 0) { slot.Frames = 0; slot.Word(0x5c, slot.Word(0x5c) - 0x80); }
            }
            // 8007fb9c: the spin; the place; the scale.
            instance.RotationZ = (short)((instance.RotationZ + 0x100) & 0xfff);
            var own = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(instance.RotationX, instance.RotationY, instance.RotationZ, ref own);
            var product = new BattlingMatrix(); BattlingMath.MulMatrix0(Tilt(), own, ref product);
            instance.X = slot.Word(0x28) >> 12; instance.Y = slot.Word(0x2c) >> 12; instance.Z = slot.Word(0x30) >> 12; instance.Moved = true;
            BattlingMath.ScaleMatrix(ref product, slot.Word(0x5c), slot.Word(0x5c), 0x2000);
            instance.Rotation = product; instance.Turned = true;
            if (slot.Word(0x5c) >= 0) return 1;
            slot.Word(0x5c, 0); instance.Hidden = 1;
            return 3;
        }
    }

    /// <summary>
    /// The glow 8007fc8c / 8007fd30 (instances 9 and 10). Init: 8007a06c sets their packets; the place
    /// (0x1498000, -0x80000, 0x4af2000), +0x54 -0x800, phase and +0x50 cleared, +0x58 0x80; the task ends until a message
    /// runs it. Update: message 1 is taken; both instances stand at the place; instance 9's rotation is the base matrix
    /// (8009a180) scaled by (+0x50, 0x1000, +0x50), instance 10's by (+0x54, 0x1000, +0x54); both scales grow 0x180 a frame
    /// up to 0x7fff; 800809ec fades the draw buffer's packets' colour to +0x58, which falls 3 a frame; below 0 the task ends.
    /// </summary>
    public sealed class Glow : IWorldMapTask
    {
        public static readonly Glow Instance = new();
        private static void Verify(WorldMapProgram program) => ExpectDigest(program, "glow", (0x8007fc8c, 0x8007ff70, "2388f5f12744842a"));
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            slot.Word(0x28, 0x1498000); slot.Word(0x2c, unchecked((int)0xfff80000)); slot.Word(0x54, -0x800); slot.Phase = 0; slot.Word(0x30, 0x4af2000); slot.Word(0x50, 0); slot.Word(0x58, 0x80);
            map.Instances[9].Packets.Glow(); map.Instances[10].Packets.Glow();                          // 8007fcc0, 8007fcd4
            return 3;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Verify(map.Program);
            if (slot.Message == 1) slot.Message = 0;
            foreach (int index in new[] { 10, 9 }) { var part = map.Instances[index]; part.X = slot.Word(0x28) >> 12; part.Y = slot.Word(0x2c) >> 12; part.Z = slot.Word(0x30) >> 12; part.Moved = true; }
            var inner = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref inner, slot.Word(0x50), 0x1000, slot.Word(0x50));
            var outer = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref outer, slot.Word(0x54), 0x1000, slot.Word(0x54));
            map.Instances[9].Rotation = inner; map.Instances[9].Turned = true; map.Instances[10].Rotation = outer; map.Instances[10].Turned = true;
            slot.Word(0x50, Math.Min(slot.Word(0x50) + 0x180, 0x7fff)); slot.Word(0x54, Math.Min(slot.Word(0x54) + 0x180, 0x7fff));
            foreach (int index in new[] { 9, 10 }) map.Instances[index].Packets.Tint(map.DrawBuffer, 0x28, slot.Word(0x58), slot.Word(0x58), slot.Word(0x58));   // 8007fef4, 8007ff24
            slot.Word(0x58, slot.Word(0x58) - 3);
            if (slot.Word(0x58) >= 0) return 1;
            slot.Word(0x58, 0); return 3;
        }
    }
}
