// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>The cutscene task routines of the program's 80078e2c..8007a5d8 block (registered by the set-up 80078a60), each
/// reimplemented once: the shaking camera, the descent to the sea with its hanging parts, the wake, the trail, the splash and
/// the body riding the waves.</summary>
public static partial class WorldMapCutsceneRoutines
{
    /// <summary>A jump table of the program checked against the case addresses the conversion implements, in order.</summary>
    private static void Table(WorldMapProgram program, string what, long table, params uint[] targets)
    {
        for (int index = 0; index < targets.Length; index++)
            if ((uint)program.Word(table + index * 4) != targets[index]) throw new InvalidDataException($"Unverified {what} jump table: {table + index * 4:x8} holds {(uint)program.Word(table + index * 4):x8}, expected {targets[index]:x8}.");
    }

    /// <summary>80093354 then the hanging parts' turns, shared by the descent's tail with the flight's (same arithmetic in both
    /// routines): +0x50 / +0x58 / +0x60 advance by +0x54 / +0x5c / +0x64 (12 bits), and four RotMatrixYXZ (8004a92c) of
    /// (0, +0x50, 0), (0, +0x58, 0), (0, +0x60, 0) and (0, 0, +0x60) are copied to the instances the routine's stores name.</summary>
    private static void TurnParts(WorldMapCutscene map, WorldMapTaskSlot slot, (uint Store, int Instance, int Matrix)[] copies, string what)
    {
        var program = map.Program;
        slot.Word(0x50, (slot.Word(0x50) + slot.Word(0x54)) & 0xfff);
        slot.Word(0x58, (slot.Word(0x58) + slot.Word(0x5c)) & 0xfff);
        slot.Word(0x60, (slot.Word(0x60) + slot.Word(0x64)) & 0xfff);
        var rotations = new BattlingMatrix[4];
        BattlingMath.RotMatrixYXZ(0, (short)slot.Word(0x50), 0, ref rotations[0]);
        BattlingMath.RotMatrixYXZ(0, (short)slot.Word(0x58), 0, ref rotations[1]);
        BattlingMath.RotMatrixYXZ(0, (short)slot.Word(0x60), 0, ref rotations[2]);
        BattlingMath.RotMatrixYXZ(0, 0, (short)slot.Word(0x60), ref rotations[3]);
        foreach (var (store, instance, matrix) in copies)
        {
            if ((program.Code(store) >> 26) != 0x2b || (program.Code(store) & 0xffff) != 0x20 + instance * 0x54) throw new InvalidDataException($"Unverified {what} copy: {store:x8} holds {program.Code(store):x8}, not a store to instance {instance}'s rotation.");
            var target = map.Instances[instance]; target.Rotation = rotations[matrix]; target.Turned = true;
        }
    }

    /// <summary>The place +0x28..+0x30 of a slot in map units (the scratch place 1f8000a0 the emitter calls read).</summary>
    private static (short X, short Y, short Z) Units(WorldMapTaskSlot slot) => ((short)(slot.Word(0x28) >> 12), (short)(slot.Word(0x2c) >> 12), (short)(slot.Word(0x30) >> 12));

    private static void Emit(WorldMapCutscene map, int group, (short X, short Y, short Z) at) => map.Call(EmitterStart, group, 1, at.X, at.Y, at.Z, 0);

    /// <summary>800894c8: an emitter group's eight emitters stop (bit 0x80 of +0x4f cleared); recorded with its group.</summary>
    public const uint EmitterStop = 0x800894c8;

    /// <summary>
    /// The shaking camera 80078e2c / 80078ea4. Init: screen centre y 0x78, distance 0x200000, draw form 0, phase 0x10 and
    /// +0x22 0x40, +0x50/+0x54/+0x58/+0x74 cleared, angles (-0xc0, 0x680, 0). Update (jump table 0x8006fb60, 19 phases):
    /// 0x10 waits for message 1, fades sound 0x36 out over 8, asks the fader to darken (message 0xd to slot 0) with blend 1,
    /// step 0x20, waits 8 (0x11), then distance 0x960000 and angles (-0x30, 0x40, 0), waits 0x10 (0x12), asks the fader to
    /// clear (0xc) with blend 1, step 0x80 and goes to phase 0 with +0x22 1. Phases 0..2 each wait out +0x22 and send
    /// message 1 to slots 5, then 3, then 4, 2 and 6 (starting sounds 0x62 and 0x63 after 0); 3 waits 0x28 frames; 4 and 5
    /// shake the camera record (after 80096f18) by two kernel draws (8003fa38) each frame, rand % 12 - 6 for 0x28 frames and
    /// rand % 4 - 2 for 0x78 (eye and point looked at alike: x by the first, y by the second), and 4 ends with sound 0x79 and
    /// sounds 0x62, 0x63 faded out over 0x100; 6 waits 0x5a then darkens (blend 2, step 4) fading 0x79 out; 7 waits 0x50 and
    /// ends the loop with exit code 0. Every phase but 4 and 5 recomputes the camera record (80096f18) at the end.
    /// </summary>
    public sealed class ShakingCamera : IWorldMapTask
    {
        public static readonly ShakingCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "shaking camera init", (0x80078e34, 0xac22be0c), (0x80078e4c, 0xac22d3f0), (0x80078e58, 0xac20d144), (0x80078e60, 0xa4620020), (0x80078e78, 0xa422bd38), (0x80078e84, 0xa422bd3a),
                (0x80078e90, 0xa420bd3c), (0x80078e94, 0xa4620022), (0x80078ea0, 0xac600074), (0x80078e68, 0xac600058), (0x80078e6c, 0xac600054), (0x80078e70, 0xac600050));
            map.CentreY = Signed(program, 0x80078e2c, 9); map.Distance = Unsigned(program, 0x80078e38, 0xf) << 16; map.DrawForm = 0;
            slot.Phase = (short)Signed(program, 0x80078e50, 9);
            slot.Word(0x58, 0); slot.Word(0x54, 0); slot.Word(0x50, 0);
            map.Pitch = (short)Signed(program, 0x80078e64, 9); map.Yaw = (short)Signed(program, 0x80078e7c, 9); map.Roll = 0;
            slot.Frames = (short)Signed(program, 0x80078e88, 9); slot.Word(0x74, 0);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "shaking camera update", (0x80078ed4, 0x2c620013), (0x80078eec, 0x8c22fb60), (0x80079058, 0x3c112aaa), (0x8007905c, 0x3631aaab), (0x80079070, 0x0c025bc6), (0x80079078, 0x0c00fe8e),
                (0x8007908c, 0x00082043), (0x800790a8, 0x0c00fe8e), (0x800790d0, 0xa6030000), (0x800790dc, 0xa424bd48), (0x80079128, 0xa422bd42), (0x80079130, 0xa423bd4a), (0x800791e4, 0x0c025bc6),
                (0x800791ec, 0x0c00fe8e), (0x800791fc, 0x00021083), (0x80079214, 0x0c00fe8e), (0x80079258, 0xa6020000), (0x8007926c, 0xa423bd42), (0x8007928c, 0xa422bd48), (0x80079294, 0xa423bd4a),
                (0x80079314, 0xac22cca4), (0x80079320, 0xac22d3cc), (0x80079350, 0xac20d554), (0x80079358, 0xac20d7cc), (0x800793ac, 0xac22d3cc), (0x800793b8, 0xac30cca4), (0x800793fc, 0xa422bd38),
                (0x80079408, 0xa422bd3a), (0x80079410, 0xa420bd3c), (0x80079458, 0xac22cca4), (0x80079464, 0xac22d3cc), (0x8007946c, 0xa6400020), (0x80079470, 0xa6420022), (0x8007947c, 0x2442fffc),
                (0x80079480, 0x2c420002), (0x800794ac, 0x0c025bc6));
            const uint wait = 0x80079474;
            Table(program, "shaking camera", 0x8006fb60, 0x80078efc, 0x80078f7c, 0x80078fbc, 0x80079014, 0x8007903c, 0x800791b8, 0x800792b4, 0x8007932c,
                wait, wait, wait, wait, wait, wait, wait, wait, 0x80079364, 0x800793d0, 0x8007942c);
            bool Count() { slot.Frames--; return slot.Frames > 0; }
            void Next(long frames) { slot.Frames = (short)Signed(program, frames, 9); slot.Phase++; }
            void Sound(long ori) => PlaySound(map, ori);
            void Fade(long ori, long frames) => map.Call(SoundFade, Unsigned(program, ori, 0xd), 0, Signed(program, frames, 9));
            void Shake(long modulus, long bias)
            {
                // The draws in order: the first moves x (eye 8009bd40, point 8009bd48), the second y (8009bd42, 8009bd4a).
                int Draw() { int value = map.NextRandom(); return modulus == 0 ? value % 12 + Signed(program, bias, 9) : value % 4 + Signed(program, bias, 9); }
                int x = Draw(), y = Draw();
                map.Camera[0] += (short)x; map.Camera[4] += (short)x; map.Camera[1] += (short)y; map.Camera[5] += (short)y;
            }
            switch (slot.Phase)
            {
                case 0:
                    if (Count()) break;
                    Next(0x80078f20);
                    map.Message(Signed(program, 0x80078f14, 9), Signed(program, 0x80078f18, 9));
                    Sound(0x80078f50); Sound(0x80078f70);
                    break;
                case 1:
                    if (Count()) break;
                    Next(0x80078fa0); map.Message(Signed(program, 0x80078f94, 9), Signed(program, 0x80078f98, 9));
                    break;
                case 2:
                    if (Count()) break;
                    Next(0x80078fe0); map.Message(Signed(program, 0x80078fd4, 9), Signed(program, 0x80078fd8, 9));
                    map.Message(Signed(program, 0x80078ff4, 9), Signed(program, 0x80078ffc, 9)); map.Message(Signed(program, 0x80079000, 9), Signed(program, 0x80079008, 9));
                    break;
                case 3:
                    if (Count()) break;
                    Next(0x8007902c);
                    break;
                case 4:
                    slot.Frames--; map.Look(); Shake(0, 0x800790a4);
                    if (slot.Frames > 0) break;
                    Next(0x80079140);
                    Sound(0x8007916c); Fade(0x8007918c, 0x80079180); Fade(0x800791ac, 0x800791a0);
                    break;
                case 5:
                    slot.Frames--; map.Look(); Shake(1, 0x80079210);
                    if (slot.Frames > 0) break;
                    Next(0x800792a4);
                    break;
                case 6:
                    if (Count()) break;
                    Next(0x800792d8); map.Message(0, Signed(program, 0x800792d0, 9));
                    Fade(0x80079308, 0x800792fc);
                    map.FadeBlend = Signed(program, 0x8007930c, 9); map.FadeStep = Signed(program, 0x80079318, 9);
                    break;
                case 7:
                    if (Count()) break;
                    slot.Frames = 0; map.Enabled = 0; map.ExitCode = 0;
                    break;
                case 0x10:
                    if (slot.Message != 1) break;
                    Fade(0x80079390, 0x80079370); map.Message(0, Signed(program, 0x8007939c, 9));
                    map.FadeStep = Signed(program, 0x800793a4, 9); map.FadeBlend = 1;      // 800793b8: the message value (1)
                    slot.Frames = (short)Signed(program, 0x800793b0, 9); slot.Message = 0; slot.Phase++;
                    break;
                case 0x11:
                    if (Count()) break;
                    map.Distance = Unsigned(program, 0x800793e8, 0xf) << 16;
                    map.Pitch = (short)Signed(program, 0x800793f4, 9); map.Yaw = (short)Signed(program, 0x80079400, 9); map.Roll = 0;
                    Next(0x80079418);
                    break;
                case 0x12:
                    if (Count()) break;
                    map.Message(0, Signed(program, 0x8007944c, 9));
                    map.FadeBlend = Signed(program, 0x80079450, 9); map.FadeStep = Signed(program, 0x8007945c, 9);
                    slot.Phase = 0; slot.Frames = (short)Signed(program, 0x80079468, 9);
                    break;
            }
            if ((uint)(slot.Phase - 4) >= 2) map.Look();
            return 1;
        }
    }

    /// <summary>
    /// The descent 800795e4 / 80079778. Init: landmark instances 1..13 hang from instance 0 (800848b4); the phase cleared; the
    /// place +0x28..+0x34 is the focus and the camera target follows it; the turns as the flight's (+0x50 0 by 0x40, +0x58
    /// 0x200 by 0x60, +0x60 0x300 by 0x50); instance 0's angles (-0x100, 0, -0x40); sound 0x36 started. Update (jump table
    /// 0x8006fbb0): 0 drops 0x4000 and moves -0x8000 in z a frame (the terrain window with it) with emitter 0xb at the place,
    /// until y reaches -0x18000: emitter 0xc, rise speed +0x3c -0x4000, sound 0x71; 1 both emitters, +0x22 0x20 frames then
    /// 0xc stops, instance 0 tilts (+4 x, +2 z a frame), y by +0x3c (growing 0x100 a frame), z -0x8000, until y reaches
    /// -0x18000 again: emitter 0xc, speed +0x40 -0x8000, sound 0x71; 2 both emitters, tilts back (-2, -1), z by +0x40
    /// (growing 0x100) until z falls to 0x1580000: 0xc stops, message 1 to slot 1, +0x22 8; 3 the same motion for 8 frames,
    /// then message 1 to slot 1 again; 4 on a message hides instances 0..13 and stops 0xb. Every frame then wraps the place
    /// (80093354), stands instance 0 there, moves the target with it, turns the hanging parts and rotates instance 0 by its
    /// angles (8004a92c).
    /// </summary>
    public sealed class Descent : IWorldMapTask
    {
        public static readonly Descent Instance = new();
        private static readonly (uint Store, int Instance, int Matrix)[] Copies =
        [
            (0x80079ca4, 3, 3), (0x80079ce4, 2, 3), (0x80079d24, 1, 3), (0x80079d6c, 5, 2), (0x80079dac, 4, 2), (0x80079df4, 12, 0), (0x80079e34, 8, 0), (0x80079e74, 10, 0), (0x80079eb4, 6, 0),
            (0x80079efc, 13, 1), (0x80079f3c, 9, 1), (0x80079f7c, 11, 1), (0x80079fbc, 7, 1),
        ];
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            // 800795f8..8007968c: thirteen calls 800848b4(0, n), n = 1..13.
            for (int child = 1; child <= 13; child++)
            {
                long call = 0x800795f8 + (child - 1) * 12;
                Expect(program, "landmark hanging", (child == 1 ? call - 8 : call - 4, 0x00002021), (call, 0x0c02122d));
                map.Instances[Signed(program, call + 4, 9)].Parent = 0;
            }
            Expect(program, "descent init", (0x800796a0, 0xa4400020), (0x800796b8, 0xac430028), (0x800796bc, 0xac44002c), (0x800796c0, 0xac450030), (0x800796cc, 0xac430034), (0x800796d4, 0xac430054),
                (0x800796dc, 0xac430058), (0x800796e4, 0xac43005c), (0x800796ec, 0xac430060), (0x800796f4, 0xac400050), (0x800796f8, 0xac430064), (0x8007973c, 0xa4620018), (0x80079744, 0xa460001a),
                (0x80079748, 0xa462001c), (0x80079758, 0x0c00e798), (0x8007975c, 0x34840036), (0x80079710, 0xacc30000));
            Flight.InitFocusSlot(map, slot, 0x800796d0);
            var body = map.Instances[0];
            body.RotationX = (short)Signed(program, 0x80079738, 9); body.RotationY = 0; body.RotationZ = (short)Signed(program, 0x80079740, 9);
            map.Call(SoundStart, Unsigned(program, 0x8007975c, 0xd));
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "descent update", (0x800797ac, 0x2c620005), (0x800797c4, 0x8c22fbb0), (0x80079804, 0x0c022458), (0x80079818, 0xae22002c), (0x8007982c, 0xae220030), (0x8007983c, 0xac620000),
                (0x80079848, 0x0045102a), (0x80079864, 0xae23003c), (0x80079870, 0xa6220020), (0x8007986c, 0x0c022458), (0x8007989c, 0xa6220022), (0x800798d0, 0x0c022458), (0x800798e0, 0x0c022458),
                (0x80079904, 0x0c022532), (0x80079920, 0xa6420018), (0x80079924, 0xa643001c), (0x80079938, 0xae22002c), (0x80079944, 0xae23003c), (0x80079954, 0xae220030), (0x80079964, 0xac620000),
                (0x80079970, 0x0044102a), (0x80079988, 0xae270040), (0x80079990, 0x0c022458), (0x80079994, 0xa6220020), (0x800799f0, 0x0c022458), (0x80079a00, 0x0c022458), (0x80079a18, 0xa6420018),
                (0x80079a1c, 0xa643001c), (0x80079a34, 0xae220030), (0x80079a48, 0xac820000), (0x80079a58, 0xae220040), (0x80079a60, 0x0043102a), (0x80079a74, 0xa6230022), (0x80079a7c, 0x0c022532),
                (0x80079a80, 0xa6220020), (0x80079a88, 0x0c025ddc), (0x80079aa8, 0xa6420018), (0x80079aac, 0xa643001c), (0x80079ac4, 0xae220030), (0x80079ad8, 0xac820000), (0x80079aec, 0xa6230022),
                (0x80079af8, 0xae220040), (0x80079b00, 0x0c025ddc), (0x80079b18, 0xa6220020), (0x80079b30, 0xa6200004), (0x80079b68, 0x0c022532), (0x80079b6c, 0xa6420000), (0x80079b70, 0x0c024cd5),
                (0x80079b88, 0xac620008), (0x80079b98, 0xac62000c), (0x80079ba8, 0xac620010), (0x80079bc0, 0xaca20000), (0x80079be4, 0x00431021), (0x80079bec, 0x30420fff), (0x80079c0c, 0x30420fff),
                (0x80079c34, 0xa66200a2), (0x80079c40, 0xa66200aa), (0x80079c54, 0xa66200b2), (0x80079c64, 0xa66200bc), (0x80079c60, 0x0c012a4b), (0x80079c6c, 0x0c012a4b), (0x80079c78, 0x0c012a4b),
                (0x80079c84, 0x0c012a4b), (0x80079ff8, 0x0c012a4b), (0x80079ffc, 0x24840018), (0x8007a01c, 0xac640020));
            Table(program, "descent", 0x8006fbb0, 0x800797d4, 0x800798a0, 0x800799c0, 0x80079a98, 0x80079b1c);
            var body = map.Instances[0];
            int floor = Unsigned(program, 0x80079834, 0xf) << 16 | Unsigned(program, 0x80079844, 0xd);
            int B(long address) => Signed(program, address, 9);
            switch (slot.Phase)
            {
                case 0:
                {
                    var at = Units(slot); Emit(map, B(0x800797d4), at);
                    int step = B(0x80079810);
                    slot.Word(0x2c, slot.Word(0x2c) + B(0x80079814)); slot.Word(0x30, slot.Word(0x30) + step); map.Window[2] += step;
                    if (slot.Word(0x2c) < floor) break;
                    slot.Word(0x3c, B(0x80079860)); slot.Phase++;
                    Emit(map, B(0x80079854), at); map.Call(SoundStart, Unsigned(program, 0x80079890, 0xd));
                    slot.Frames = (short)B(0x80079894);
                    break;
                }
                case 1:
                {
                    var at = Units(slot); Emit(map, B(0x800798a0), at); Emit(map, B(0x800798d8), at);
                    slot.Frames--;
                    if (slot.Frames <= 0) map.Call(EmitterStop, B(0x80079908));
                    int step = B(0x8007990c);
                    body.RotationX = (short)(body.RotationX + B(0x80079918)); body.RotationZ = (short)(body.RotationZ + B(0x8007991c));
                    slot.Word(0x2c, slot.Word(0x2c) + slot.Word(0x3c)); slot.Word(0x3c, slot.Word(0x3c) + B(0x80079940));
                    slot.Word(0x30, slot.Word(0x30) + step); map.Window[2] += step;
                    if (slot.Word(0x2c) < floor) break;
                    slot.Word(0x40, step); slot.Phase++;
                    Emit(map, B(0x8007997c), at); map.Call(SoundStart, Unsigned(program, 0x800799b4, 0xd));
                    break;
                }
                case 2:
                {
                    var at = Units(slot); Emit(map, B(0x800799c0), at); Emit(map, B(0x800799f8), at);
                    body.RotationX = (short)(body.RotationX + B(0x80079a10)); body.RotationZ = (short)(body.RotationZ + B(0x80079a14));
                    slot.Word(0x30, slot.Word(0x30) + slot.Word(0x40)); map.Window[2] += slot.Word(0x40);
                    slot.Word(0x40, slot.Word(0x40) + B(0x80079a54));
                    if ((Unsigned(program, 0x80079a5c, 0xf) << 16) < slot.Word(0x30)) break;
                    slot.Frames = (short)B(0x80079a68); slot.Phase++;
                    map.Call(EmitterStop, B(0x80079a6c)); map.Message(B(0x80079a84), B(0x80079a8c));
                    break;
                }
                case 3:
                    body.RotationX = (short)(body.RotationX + B(0x80079aa0)); body.RotationZ = (short)(body.RotationZ + B(0x80079aa4));
                    slot.Word(0x30, slot.Word(0x30) + slot.Word(0x40)); map.Window[2] += slot.Word(0x40);
                    slot.Word(0x40, slot.Word(0x40) + B(0x80079ae4));
                    slot.Frames--;
                    if (slot.Frames > 0) break;
                    map.Message(B(0x80079afc), B(0x80079b04)); slot.Phase++;
                    break;
                case 4:
                    if (slot.Message == 0) break;
                    slot.Message = 0;
                    // 80079b34..80079b6c: instances 13..1, then 0, hidden (+0 = 1).
                    for (int instance = 13; instance >= 0; instance--)
                    {
                        long store = instance == 0 ? 0x80079b6c : 0x80079b34 + (13 - instance) * 4;
                        if ((program.Code(store) & 0xffff) != instance * 0x54) throw new InvalidDataException($"Unverified descent hide: {store:x8} holds {program.Code(store):x8}.");
                        map.Instances[instance].Hidden = 1;
                    }
                    map.Call(EmitterStop, B(0x80079b2c));
                    break;
            }
            map.Wrap(slot, 0x28);
            body.X = slot.Word(0x28) >> 12; body.Y = slot.Word(0x2c) >> 12; body.Z = slot.Word(0x30) >> 12; body.Moved = true;
            for (int word = 0; word < 4; word++) map.Target[word] = slot.Word(0x28 + word * 4);
            TurnParts(map, slot, Copies, "descent");
            BattlingMath.RotMatrixYXZ(body.RotationX, body.RotationY, body.RotationZ, ref body.Rotation); body.Turned = true;
            return 1;
        }
    }

    /// <summary>
    /// The wake 8007a144 / 8007a1b4. Init: +0x20, +0x6c, +0x70 cleared; 8007a06c makes the polygons of instances 14 and 15
    /// (their models' packets) semi-transparent (<see cref="WorldMapInstancePackets.Glow"/>); the task ends (3) until a message runs it. Update: instances 14
    /// and 15 stand at instance 0's place; +0x6c grows 0xc0 a frame, and from 0x800 +0x70 grows 0x100 (15 bits); at 0x6000
    /// the task ends with both cleared and the message taken; instance 14's rotation is the base matrix (8009a180) scaled by
    /// (+0x6c, 0x1000, +0x6c), instance 15's by (+0x70, 0x1000, +0x70) (ScaleMatrix 80049dcc).
    /// </summary>
    public sealed class Wake : IWorldMapTask
    {
        public static readonly Wake Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "wake init", (0x8007a164, 0xa4400020), (0x8007a168, 0xac400070), (0x8007a16c, 0xac40006c), (0x8007a17c, 0x0c01e81b), (0x8007a19c, 0x0c01e81b), (0x8007a1a8, 0x24020003),
                (0x8007a0bc, 0xa215fffd), (0x8007a0c0, 0x0c010e87), (0x8007a0d0, 0x0c010e96), (0x8007a114, 0x0c00fe5a));
            slot.Phase = 0; slot.Word(0x70, 0); slot.Word(0x6c, 0);
            map.Instances[14].Packets.Glow(); map.Instances[15].Packets.Glow();                        // 8007a17c, 8007a19c
            return 3;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "wake update", (0x8007a1f0, 0xae4304a0), (0x8007a210, 0xae4304f4), (0x8007a22c, 0x244200c0), (0x8007a230, 0xacc2006c), (0x8007a234, 0x28420800), (0x8007a248, 0x24420100),
                (0x8007a24c, 0x30427fff), (0x8007a25c, 0x28426000), (0x8007a26c, 0xa4c00004), (0x8007a280, 0x24a5a180), (0x8007a31c, 0xac220008), (0x8007a324, 0xac220000), (0x8007a334, 0xac220014),
                (0x8007a33c, 0xac220004), (0x8007a344, 0xac230018), (0x8007a34c, 0xac230010), (0x8007a350, 0x0c012773), (0x8007a364, 0x0c012773), (0x8007a37c, 0xae4204b8), (0x8007a3bc, 0xae42050c));
            var body = map.Instances[0];
            foreach (int index in new[] { 14, 15 }) { var part = map.Instances[index]; part.X = body.X; part.Y = body.Y; part.Z = body.Z; part.Moved = true; }
            short result = 1;
            slot.Word(0x6c, slot.Word(0x6c) + 0xc0);
            if (slot.Word(0x6c) >= 0x800) slot.Word(0x70, (slot.Word(0x70) + 0x100) & 0x7fff);
            if (slot.Word(0x70) >= 0x6000) { result = 3; slot.Message = 0; slot.Word(0x70, 0); slot.Word(0x6c, 0); }
            var inner = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref inner, slot.Word(0x6c), 0x1000, slot.Word(0x6c));
            var outer = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref outer, slot.Word(0x70), 0x1000, slot.Word(0x70));
            map.Instances[14].Rotation = inner; map.Instances[14].Turned = true;
            map.Instances[15].Rotation = outer; map.Instances[15].Turned = true;
            return result;
        }
    }

    /// <summary>The trail 8007a410 / 8007a430. Init: +0x22 0x60, then the task ends (3). Update: message 1 takes instance 0's
    /// place (map units into 20.12); for +0x22 frames the place moves 0x20000 in z and emitter 9 starts there; then +0x22
    /// is 0x60 again, the place is the focus, emitter 9 stops and the task ends.</summary>
    public sealed class Trail : IWorldMapTask
    {
        public static readonly Trail Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "trail init", (0x8007a424, 0xa4430022));
            slot.Frames = (short)Signed(map.Program, 0x8007a41c, 9); return 3;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "trail update", (0x8007a454, 0x14500010), (0x8007a464, 0xa4c00004), (0x8007a474, 0xacc20028), (0x8007a4a4, 0xa4c20022), (0x8007a4b4, 0x3c050002), (0x8007a4c0, 0x00451021),
                (0x8007a4cc, 0xacc20030), (0x8007a500, 0x0c022458), (0x8007a514, 0xa4c20022), (0x8007a52c, 0xacc20028), (0x8007a540, 0xacc20034), (0x8007a544, 0x0c022532), (0x8007a548, 0x24040009));
            if (slot.Message == 1)
            {
                var body = map.Instances[0]; slot.Message = 0;
                slot.Word(0x28, body.X << 12); slot.Word(0x2c, body.Y << 12); slot.Word(0x30, body.Z << 12);
            }
            slot.Frames--;
            if (slot.Frames > 0)
            {
                slot.Word(0x30, slot.Word(0x30) + (Unsigned(program, 0x8007a4b4, 0xf) << 16));
                Emit(map, Signed(program, 0x8007a4b0, 9), Units(slot));
                return 1;
            }
            slot.Frames = (short)Signed(program, 0x8007a510, 9);
            for (int word = 0; word < 4; word++) slot.Word(0x28 + word * 4, map.Focus[word]);
            map.Call(EmitterStop, Signed(program, 0x8007a548, 9));
            return 3;
        }
    }

    /// <summary>The splash 8007a568 / 8007a570: init ends the task (3); a message runs the update once: the message taken,
    /// emitter 0xa starts at instance 0's place, and the task ends.</summary>
    public sealed class Splash : IWorldMapTask
    {
        public static readonly Splash Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot) { Expect(map.Program, "splash init", (0x8007a568, 0x03e00008), (0x8007a56c, 0x24020003)); return 3; }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "splash update", (0x8007a594, 0xa4400004), (0x8007a5c4, 0x0c022458), (0x8007a5c8, 0x2404000a), (0x8007a5d0, 0x24020003));
            slot.Message = 0; var body = map.Instances[0];
            Emit(map, Signed(map.Program, 0x8007a5c8, 9), ((short)body.X, (short)body.Y, (short)body.Z));
            return 3;
        }
    }

    /// <summary>The body on the waves 800794d8 / 80079538. Init: place +0x28 0x2000000, +0x30 0x1500000, phase cleared;
    /// instance 16's angles (0, 0x780, 0) and its rotation (8004a92c). Update: a message hides instance 16 (+0 = 1); the
    /// place is wrapped (80093354), its height is the sea surface there (80093a5c,
    /// <see cref="WorldMapPackage.SurfaceHeight"/>) plus 0x18000, and instance 16 stands at the place.</summary>
    public sealed class Waves : IWorldMapTask
    {
        public static readonly Waves Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "waves init", (0x800794fc, 0xac620028), (0x80079504, 0xac620030), (0x80079510, 0xa4600020), (0x80079514, 0xa4a00558), (0x80079518, 0xa4a2055a), (0x8007951c, 0xa4a0055c),
                (0x80079520, 0x0c012a4b), (0x8007952c, 0x24020001));
            slot.Word(0x28, Unsigned(program, 0x800794f0, 0xf) << 16); slot.Word(0x30, Unsigned(program, 0x80079500, 0xf) << 16); slot.Phase = 0;
            var body = map.Instances[16];
            body.RotationX = 0; body.RotationY = (short)Signed(program, 0x80079508, 9); body.RotationZ = 0;
            BattlingMath.RotMatrixYXZ(body.RotationX, body.RotationY, body.RotationZ, ref body.Rotation); body.Turned = true;
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "waves update", (0x8007955c, 0x10400005), (0x8007956c, 0xa6000004), (0x80079570, 0xa4620540), (0x80079574, 0x0c024cd5), (0x80079584, 0x0c024e97), (0x8007958c, 0x3c030001),
                (0x80079590, 0x34638000), (0x80079598, 0xae02002c), (0x800795ac, 0xac820548), (0x800795bc, 0xac82054c), (0x800795cc, 0xac830550));
            var body = map.Instances[16];
            if (slot.Message != 0) { slot.Message = 0; body.Hidden = 1; }
            map.Wrap(slot, 0x28);
            slot.Word(0x2c, map.Package.SurfaceHeight(slot.Word(0x28), slot.Word(0x30), map.Clock, map.WavePhase) + 0x18000);
            body.X = slot.Word(0x28) >> 12; body.Y = slot.Word(0x2c) >> 12; body.Z = slot.Word(0x30) >> 12; body.Moved = true;
            return 1;
        }
    }
}
