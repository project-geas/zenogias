// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>The cutscene task routines of the program's 8007c36c..8007d910 block (registered by the set-up 8007bf50), each
/// reimplemented once: the scripted director, the following camera with its two tracks, the ships carrying hanging parts
/// across the sea (one body ship, five ships riding the waves, one rising ship).</summary>
public static partial class WorldMapCutsceneRoutines
{
    /// <summary>An immediate a0/a1 of a call: addiu aN, $zero, imm, or move aN, $zero (0).</summary>
    private static int Argument(WorldMapProgram program, long address)
    {
        uint code = program.Code(address);
        if ((code & 0xffff07ff) == 0x00000021) return 0;                                                   // addu aN, $zero, $zero
        if (code >> 26 == 9 && (code >> 21 & 31) == 0) return (short)(code & 0xffff);
        throw new InvalidDataException($"Unverified call argument: {address:x8} holds {code:x8}, not an immediate.");
    }

    /// <summary>800848b4 (parent a0, child a1): the child instance hangs from the parent; each pair is the address of the
    /// a0 load and of the call (a1 in its delay slot).</summary>
    private static void Hang(WorldMapCutscene map, params (long Parent, long Call)[] calls)
    {
        foreach (var (parent, call) in calls)
        {
            if (map.Program.Code(call) != 0x0c02122d) throw new InvalidDataException($"Unverified landmark hanging: {call:x8} holds {map.Program.Code(call):x8}, not jal 800848b4.");
            map.Instances[Argument(map.Program, call + 4)].Parent = Argument(map.Program, parent);
        }
    }

    /// <summary>The instance a routine's halfword store (sh x, +off($base)) addresses: off / 0x54 (+0 of the record).</summary>
    private static WorldMapLandmarkInstance StoredInstance(WorldMapCutscene map, long store, int field)
    {
        uint code = map.Program.Code(store); int offset = (int)(code & 0xffff) - field;
        if ((code >> 26 != 0x29 && code >> 26 != 0x2b) || offset < 0 || offset % 0x54 != 0) throw new InvalidDataException($"Unverified instance store: {store:x8} holds {code:x8}.");
        return map.Instances[offset / 0x54];
    }

    /// <summary>An instance shown again with zero angles and their rotation (8004a92c), as the ships' inits do.</summary>
    private static void Upright(WorldMapLandmarkInstance body)
    {
        body.Hidden = 0; body.RotationX = 0; body.RotationY = 0; body.RotationZ = 0;
        BattlingMath.RotMatrixYXZ(0, 0, 0, ref body.Rotation); body.Turned = true;
    }

    private static void Stand(WorldMapLandmarkInstance body, WorldMapTaskSlot slot)
    {
        body.X = slot.Word(0x28) >> 12; body.Y = slot.Word(0x2c) >> 12; body.Z = slot.Word(0x30) >> 12; body.Moved = true;
    }

    /// <summary>80093484: a place difference (x and z in 20.12) brought within half the map: below -0x4000000 the map's
    /// width (chunks &lt;&lt; 23) is added, above 0x4000000 subtracted (z with the depth).</summary>
    public static void WrapDifference(WorldMapCutscene map, ref int x, ref int z) => WrapDifference(map.Program, map.ChunksX, map.ChunksZ, ref x, ref z);

    /// <summary>80093484 over any map's chunks in x and z (the one implementation; the playable camera's too).</summary>
    public static void WrapDifference(WorldMapProgram program, int chunksX, int chunksZ, ref int x, ref int z)
    {
        Expect(program, "place difference wrap", (0x80093488, 0x3c02fc00), (0x8009348c, 0x0062102a), (0x800934a4, 0x000215c0), (0x800934b0, 0x3c020400), (0x800934b4, 0x0043102a),
            (0x800934d0, 0x00621023), (0x800934d4, 0xac820000), (0x800934f0, 0x8c42d2b4), (0x80093528, 0xac820008));
        int width = chunksX << 23, depth = chunksZ << 23;
        if (x < -0x4000000) x += width; else if (0x4000000 < x) x -= width;
        if (z < -0x4000000) z += depth; else if (0x4000000 < z) z -= depth;
    }

    /// <summary>
    /// The director 8007c36c / 8007c3b8: a script of (phase, frames) pairs, phases from the halfwords 8009a4d8 and frames
    /// from 8009a4e8 (+0x50 the next pair; init takes the first). Phase 1 counts +0x22 down and takes the next pair below 0;
    /// the others act once and go to phase 1 (jump table 0x8006fc50, 0x41 entries): 2 message 1 to the camera (slot 2) and
    /// sounds 0xd..0xf; 0x10 emitter 0x14 at the target and sounds 0x10..0x12; 0x11 message 2 to the camera, darken (0xd to
    /// the fader) with blend 1 step 0x40, sounds 0x13..0x15; 0x12 message 3 to the camera, 1 to slots 3..7, clear (0xc)
    /// with blend 1 step 1; 0x13 message 4 to the camera and 1 to slot 9; 0x14 message 6 to the camera, 2 to slots 3 and 9;
    /// 0x16 darken with blend 2 step 4; 0x40 ends the loop with exit code 0.
    /// </summary>
    public sealed class Director : IWorldMapTask
    {
        public static readonly Director Instance = new();
        private static void Take(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            int next = slot.Word(0x50);
            slot.Phase = map.Program.Half(0x8009a4d8 + next * 2); slot.Frames = map.Program.Half(0x8009a4e8 + next * 2);
            slot.Word(0x50, next + 1);
        }
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "director init", (0x8007c37c, 0xac600050), (0x8007c388, 0x9442a4d8), (0x8007c390, 0xa4620020), (0x8007c3a0, 0x9424a4e8), (0x8007c3a8, 0xac620050), (0x8007c3b4, 0xa4640022));
            slot.Word(0x50, 0); Take(map, slot); return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "director update", (0x8007c3dc, 0x2c620041), (0x8007c3f4, 0x8c22fc50), (0x8007c418, 0x044100bd), (0x8007c434, 0x9422a4d8), (0x8007c43c, 0xa6020020), (0x8007c44c, 0x9423a4e8),
                (0x8007c454, 0xae020050), (0x8007c45c, 0xa6030022), (0x8007c478, 0xa6020020), (0x8007c4e0, 0xa4c000a2), (0x8007c4e8, 0x8c42be28), (0x8007c4f0, 0x8c63be30), (0x8007c504, 0x0c022458),
                (0x8007c59c, 0xac22cca4), (0x8007c5a4, 0xa6020020), (0x8007c5b4, 0xac22d3cc), (0x8007c668, 0xac22cca4), (0x8007c670, 0xac22d3cc), (0x8007c6dc, 0xac22cca4), (0x8007c6e8, 0xac22d3cc),
                (0x8007c6fc, 0xac20d554), (0x8007c704, 0xac20d7cc), (0x8007c708, 0xa6020020));
            const uint none = 0x8007c70c;
            var targets = new uint[0x41]; Array.Fill(targets, none);
            targets[1] = 0x8007c404; targets[2] = 0x8007c460; targets[0x10] = 0x8007c4d8; targets[0x11] = 0x8007c574; targets[0x12] = 0x8007c60c; targets[0x13] = 0x8007c67c;
            targets[0x14] = 0x8007c69c; targets[0x16] = 0x8007c6c8; targets[0x40] = 0x8007c6f4;
            Table(program, "director", 0x8006fc50, targets);
            int B(long address) => Signed(program, address, 9);
            void Send(long slot0, long message) => map.Message(B(slot0), B(message));
            void Sound(long ori) => PlaySound(map, ori);
            if ((uint)slot.Phase >= 0x41) return 1;
            switch (slot.Phase)
            {
                case 1:
                    slot.Frames--;
                    if (slot.Frames >= 0) return 1;
                    Take(map, slot);
                    break;
                case 2:
                    Send(0x8007c460, 0x8007c468); slot.Phase = 1;
                    Sound(0x8007c48c); Sound(0x8007c4ac); Sound(0x8007c4cc);
                    break;
                case 0x10:
                    map.Call(EmitterStart, B(0x8007c4d8), 1, (short)(map.Target[0] >> 12), 0, (short)(map.Target[2] >> 12), 0);
                    Sound(0x8007c528); Sound(0x8007c548); Sound(0x8007c568); slot.Phase = 1;
                    break;
                case 0x11:
                    Send(0x8007c574, 0x8007c57c); map.Message(0, B(0x8007c588));
                    map.FadeBlend = B(0x8007c594); slot.Phase = 1; map.FadeStep = B(0x8007c5ac);
                    Sound(0x8007c5c0); Sound(0x8007c5e0); Sound(0x8007c600);
                    break;
                case 0x12:
                    Send(0x8007c60c, 0x8007c614); Send(0x8007c618, 0x8007c620); Send(0x8007c624, 0x8007c62c); Send(0x8007c630, 0x8007c638); Send(0x8007c63c, 0x8007c644); Send(0x8007c648, 0x8007c650);
                    map.Message(0, B(0x8007c65c));
                    map.FadeBlend = B(0x8007c660); map.FadeStep = B(0x8007c660); slot.Phase = 1;
                    break;
                case 0x13: Send(0x8007c67c, 0x8007c684); Send(0x8007c688, 0x8007c690); slot.Phase = 1; break;
                case 0x14: Send(0x8007c69c, 0x8007c6a4); Send(0x8007c6a8, 0x8007c6b0); Send(0x8007c6b4, 0x8007c6bc); slot.Phase = 1; break;
                case 0x16:
                    map.Message(0, B(0x8007c6d0)); map.FadeBlend = B(0x8007c6d4); map.FadeStep = B(0x8007c6e0); slot.Phase = 1;
                    break;
                case 0x40: map.Enabled = 0; map.ExitCode = 0; slot.Phase = 1; break;
            }
            return 1;
        }
    }

    /// <summary>
    /// The following camera 8007c724 / 8007c7d8. Init: screen centre y 0x78, distance 0x400000, draw form 1, +0x7c (the shake
    /// span) 0x1000, angles (-0x40, 0, 0), the target and the followed place 8009d55c both the focus, speed +0x58 0x40, track
    /// place +0x50 0. Update: messages 1..6 (jump table 0x8006fd58) set the phase: 1 phase 1 to place +0x5c 0x8200 slowing
    /// by +0x60 1; 2 phase 3; 3 phase 4; 4 phase 5 to 0xa800 slowing by 8; 5 kept; 6 phase 6 from the second track's start
    /// at speed 0x40. With draw form 0 the camera record follows the angles (80096f18). Phases (jump table 0x8006fd70): 1
    /// runs +0x50 on by +0x58 until past +0x5c (phase 2), 2 slows by +0x60 to a stop (phase 0); 3 widens the shake to 0xf000;
    /// 4 starts emitters 0x1a and 0x1b at the target and narrows the shake by 0x120 a frame back to 0x1000 (then stops
    /// them); 5 restarts at speed 0x100 (phase 1). Phases 0..5 follow the followed place in z (the difference wrapped,
    /// 80093484, moves the terrain window) and fly the first track 8009a4f8; 6 follows it in x, y and z and flies the
    /// second track 8009a568, slowing by 1 a frame past 0x4800. The flown camera record is the spline of the track
    /// (80076858) as the camera path's, looked at (80097244) and read back into the angles (80097070). Every phase ends
    /// with the shake: the eye's and point's y move by rand % (+0x7c &gt;&gt; 12) - (+0x7c &gt;&gt; 13) (8003fa38).
    /// </summary>
    public sealed class FollowingCamera : IWorldMapTask
    {
        public static readonly FollowingCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "following camera init", (0x8007c72c, 0xac22be0c), (0x8007c738, 0xac22d3f0), (0x8007c750, 0xac22d144), (0x8007c75c, 0xac62007c), (0x8007c764, 0x8c84c5ac), (0x8007c76c, 0x8ca5c5b0),
                (0x8007c774, 0x8cc6c5b4), (0x8007c780, 0xa422bd38), (0x8007c78c, 0xa420bd3a), (0x8007c794, 0xa420bd3c), (0x8007c79c, 0xac24be28), (0x8007c7a4, 0xac24d55c), (0x8007c7ac, 0xac25be2c),
                (0x8007c7b4, 0xac25d560), (0x8007c7bc, 0xac26be30), (0x8007c7c4, 0xac26d564), (0x8007c7c8, 0xac620058), (0x8007c7d4, 0xac600050));
            map.CentreY = Signed(program, 0x8007c724, 9); map.Distance = Unsigned(program, 0x8007c730, 0xf) << 16; map.DrawForm = Signed(program, 0x8007c73c, 9);
            slot.Word(0x7c, Signed(program, 0x8007c754, 9));
            map.Pitch = (short)Signed(program, 0x8007c778, 9); map.Yaw = 0; map.Roll = 0;
            for (int word = 0; word < 3; word++) { map.Target[word] = map.Focus[word]; map.Position[word] = map.Focus[word]; }
            slot.Word(0x58, Signed(program, 0x8007c784, 9)); slot.Word(0x50, 0);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "following camera update", (0x8007c800, 0x96420004), (0x8007c808, 0x2442ffff), (0x8007c814, 0x2c620006), (0x8007c82c, 0x8c22fd58), (0x8007c840, 0xa6420020), (0x8007c848, 0xae42005c),
                (0x8007c860, 0xa6400004), (0x8007c868, 0xa6420020), (0x8007c870, 0xa6420020), (0x8007c878, 0xae42005c), (0x8007c880, 0xa6400004), (0x8007c888, 0xae420060), (0x8007c890, 0xa6420020),
                (0x8007c898, 0xa6400004), (0x8007c89c, 0xae400050), (0x8007c8a0, 0xae420058), (0x8007c8a8, 0x8c42d144), (0x8007c8d8, 0x0c025bc6), (0x8007c8e8, 0x2c620007), (0x8007c8fc, 0x8c22fd70),
                (0x8007c918, 0x00431023), (0x8007c920, 0xae420058), (0x8007c924, 0xae400058), (0x8007c928, 0xa6400020), (0x8007c938, 0x00441021), (0x8007c93c, 0x0062182a), (0x8007c944, 0xae420050),
                (0x8007c94c, 0xa6420020), (0x8007c954, 0x2610d564), (0x8007c95c, 0x2631be30), (0x8007c978, 0x0c024d21), (0x8007c984, 0x24a5bbbc), (0x8007c998, 0xaca20000), (0x8007c99c, 0xae240000),
                (0x8007c9a8, 0x2463a4f8), (0x8007c9b8, 0xae42007c), (0x8007c9c0, 0xa6400020), (0x8007c9dc, 0x8c42be28), (0x8007c9e4, 0x8c63be30), (0x8007c9f4, 0x0c022458), (0x8007ca04, 0x0c022458),
                (0x8007ca14, 0x2442fee0), (0x8007ca18, 0xae42007c), (0x8007ca1c, 0x28421000), (0x8007ca2c, 0xae42007c), (0x8007ca30, 0x0c022532), (0x8007ca34, 0xa6400020), (0x8007ca38, 0x0c022532),
                (0x8007ca4c, 0xae420058), (0x8007ca80, 0x0c024d21), (0x8007ca9c, 0x8ca5d55c), (0x8007caa4, 0x8cc6d560), (0x8007cab8, 0xac25be28), (0x8007cac0, 0xac26be2c), (0x8007cac4, 0xae270000),
                (0x8007cad8, 0xae420050), (0x8007cadc, 0x28424801), (0x8007caf0, 0x2442ffff), (0x8007caf8, 0xae420058), (0x8007cafc, 0xae400058), (0x8007cb08, 0x2463a568), (0x8007cb18, 0x84a30016),
                (0x8007cb30, 0x0c01da16), (0x8007cb3c, 0xa420bd4c), (0x8007cb44, 0xa420bd48), (0x8007cb4c, 0xac20bd58), (0x8007cb54, 0xac20bd50), (0x8007cb68, 0xac23bd54), (0x8007cb70, 0x8c63be2c),
                (0x8007cb78, 0x00021023), (0x8007cb80, 0xa424bd40), (0x8007cb88, 0xa422bd44), (0x8007cb98, 0xa423bd4a), (0x8007cba4, 0xa422bd42), (0x8007cbb0, 0x0c025c91), (0x8007cbbc, 0x2484c808),
                (0x8007cbc8, 0x0c025c1c), (0x8007cbd0, 0x0c00fe8e), (0x8007cbe4, 0x0043001a), (0x8007cc0c, 0x00002810), (0x8007cc1c, 0x00042343), (0x8007cc20, 0x00a42823), (0x8007cc40, 0xa4e30000),
                (0x8007cc48, 0xa424bd4a));
            Table(program, "following camera messages", 0x8006fd58, 0x8007c83c, 0x8007c854, 0x8007c85c, 0x8007c86c, 0x8007c8a4, 0x8007c88c);
            Table(program, "following camera phases", 0x8006fd70, 0x8007c950, 0x8007c92c, 0x8007c90c, 0x8007c9b4, 0x8007c9c4, 0x8007ca48, 0x8007ca58);
            int B(long address) => Signed(program, address, 9);
            switch (slot.Message)
            {
                case 1: slot.Phase = 1; slot.Word(0x5c, Unsigned(program, 0x8007c844, 0xd)); slot.Message = 0; slot.Word(0x60, B(0x8007c850)); break;
                case 2: slot.Message = 0; slot.Phase = (short)B(0x8007c858); break;
                case 3: slot.Message = 0; slot.Phase = (short)B(0x8007c85c); break;
                case 4: slot.Phase = (short)B(0x8007c86c); slot.Word(0x5c, Unsigned(program, 0x8007c874, 0xd)); slot.Message = 0; slot.Word(0x60, B(0x8007c87c)); break;
                case 6: slot.Phase = (short)B(0x8007c88c); slot.Message = 0; slot.Word(0x50, 0); slot.Word(0x58, B(0x8007c894)); break;
            }
            if (map.DrawForm == 0) map.Look();
            long track = 0;
            void Run()
            {
                slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58));
                if (slot.Word(0x5c) < slot.Word(0x50)) slot.Phase = 2;
            }
            void FollowZ()
            {
                int dx = 0, dz = map.Position[2] - map.Target[2]; WrapDifference(map, ref dx, ref dz);
                map.Window[2] += dz; map.Target[2] = map.Position[2];
                track = Track1;
            }
            switch (slot.Phase)
            {
                case 0: FollowZ(); break;
                case 1: Run(); FollowZ(); break;
                case 2:
                    slot.Word(0x58, slot.Word(0x58) - slot.Word(0x60));
                    if (slot.Word(0x58) < 0) { slot.Word(0x58, 0); slot.Phase = 0; }
                    Run(); FollowZ();
                    break;
                case 3: slot.Word(0x7c, Unsigned(program, 0x8007c9b4, 0xd)); slot.Phase = 0; FollowZ(); break;
                case 4:
                {
                    (short, short, short) at = ((short)(map.Target[0] >> 12), 0, (short)(map.Target[2] >> 12));
                    Emit(map, B(0x8007c9c4), at); Emit(map, B(0x8007c9fc), at);
                    slot.Word(0x7c, slot.Word(0x7c) + B(0x8007ca14));
                    if (slot.Word(0x7c) < 0x1000)
                    {
                        slot.Word(0x7c, B(0x8007ca28)); slot.Phase = 0;
                        map.Call(EmitterStop, B(0x8007ca24)); map.Call(EmitterStop, B(0x8007ca3c));
                    }
                    FollowZ();
                    break;
                }
                case 5: slot.Word(0x58, B(0x8007ca48)); slot.Phase = 1; FollowZ(); break;
                case 6:
                {
                    int dx = 0, dz = map.Position[2] - map.Target[2]; WrapDifference(map, ref dx, ref dz);
                    map.Window[2] += dz; map.Target[0] = map.Position[0]; map.Target[1] = map.Position[1]; map.Target[2] = map.Position[2];
                    slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58));
                    if (slot.Word(0x50) >= 0x4801) { slot.Word(0x58, slot.Word(0x58) - 1); if (slot.Word(0x58) < 0) slot.Word(0x58, 0); }
                    track = Track2;
                    break;
                }
            }
            if (track != 0)
            {
                int place = slot.Word(0x50); long at = track + (place >> 12) * 8;
                if (program.Half(at + 0x16) != -1)
                {
                    var eye = SplineAt(program, track, place);
                    map.Camera[6] = 0; map.Camera[4] = 0; map.Up[2] = 0; map.Up[0] = 0; map.Up[1] = Signed(program, 0x8007cb60, 9);
                    map.Camera[0] = (short)(eye.X >> 16); map.Camera[2] = (short)-(short)(eye.Z >> 16); map.Camera[5] = (short)(map.Target[1] >> 12);
                    map.Camera[1] = (short)(eye.Y >> 16);
                }
                map.LookAt(); map.Angles();
            }
            // 8007cbd0..8007cc48: the shake in y.
            int span = slot.Word(0x7c), shake = map.NextRandom() % (span >> 12) - (span >> 13);
            map.Camera[1] += (short)shake; map.Camera[5] += (short)shake;
            return 1;
        }
    }

    /// <summary>The followed camera's tracks: records of four halfwords {x, y, z, w}, a w of -1 two records on ends one.</summary>
    public const uint Track1 = 0x8009a4f8, Track2 = 0x8009a568;

    /// <summary>
    /// The lead ship 8007cc6c / 8007cd20. Init: instances 0, 2, 1 and 3 hang from instance 4 (800848b4), instance 4 shown
    /// upright; the place +0x28 0xd00000, y 0, +0x30 0x400000, speed +0x40 -0x4000 in z. Update: message 1 or 2 sets the
    /// phase; the place moves by the speed in z and is wrapped (80093354); instance 4 stands there with emitter 0x13; phase 1
    /// adds emitter 0x1f and phases 0 and 1 hand their z to the followed place 8009d564; phase 2 keeps emitter 0x1f only.
    /// </summary>
    public sealed class LeadShip : IWorldMapTask
    {
        public static readonly LeadShip Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "lead ship init", (0x8007ccc0, 0xa4400150), (0x8007cccc, 0x0c012a4b), (0x8007ccec, 0xac640040), (0x8007ccf4, 0xac640028), (0x8007ccfc, 0xac60003c), (0x8007cd00, 0xac600038),
                (0x8007cd04, 0xac60002c), (0x8007cd08, 0xac640030));
            Hang(map, (0x8007cc78, 0x8007cc80), (0x8007cc88, 0x8007cc8c), (0x8007cc94, 0x8007cc98), (0x8007cca0, 0x8007cca4));
            Upright(StoredInstance(map, 0x8007ccc0, 0));
            slot.Word(0x40, Signed(program, 0x8007cce4, 9)); slot.Word(0x28, Unsigned(program, 0x8007ccf0, 0xf) << 16);
            slot.Word(0x3c, 0); slot.Word(0x38, 0); slot.Word(0x2c, 0); slot.Word(0x30, Unsigned(program, 0x8007ccf8, 0xf) << 16);
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "lead ship update", (0x8007cd54, 0x24020001), (0x8007cd58, 0x14620003), (0x8007cd68, 0x24020002), (0x8007cd6c, 0x14620003), (0x8007cd74, 0xa6000004), (0x8007cd78, 0xa6020020),
                (0x8007cd88, 0x00431021), (0x8007cd8c, 0x0c024cd5), (0x8007cda0, 0xae220008), (0x8007cdb0, 0xae22000c), (0x8007cdc0, 0xae220010), (0x8007cdf0, 0x0c022458), (0x8007ce00, 0x1062000c),
                (0x8007ce04, 0x28620002), (0x8007ce24, 0x1062000c), (0x8007ce3c, 0x0c022458), (0x8007ce4c, 0xac22d564), (0x8007ce5c, 0x0c022458));
            if (slot.Message is 1 or 2) { slot.Phase = slot.Message; slot.Message = 0; }
            slot.Word(0x30, slot.Word(0x30) + slot.Word(0x40)); map.Wrap(slot, 0x28);
            var body = map.Instances[4]; Stand(body, slot);
            var at = Units(slot); Emit(map, Signed(program, 0x8007cdb8, 9), at);
            switch (slot.Phase)
            {
                case 1: Emit(map, Signed(program, 0x8007ce34, 9), at); map.Position[2] = slot.Word(0x30); break;
                case 0: map.Position[2] = slot.Word(0x30); break;
                case 2: Emit(map, Signed(program, 0x8007ce28, 9), at); break;
            }
            return 1;
        }
    }

    /// <summary>
    /// The ships riding the waves, one routine pair each (8007ce84 / 8007cf18, 8007d078 / 8007d110, 8007d228 / 8007d2b8,
    /// 8007d414 / 8007d4a4, 8007d600 / 8007d690), each with its own constants. Init: the routine's parts hang from its body
    /// instance (800848b4), the body is shown upright, the place +0x28 / +0x30 and the speed +0x40 in z are set. Update:
    /// the place moves by the speed and is wrapped (80093354), rides the sea surface less 0x4000 (80093a5c), the body stands
    /// there and the routine's emitter starts at it. On message 1 the first routine starts its second emitter (phase 1)
    /// every frame; the sinking ones hide the body and parts, stop their emitter, start their splash emitter if they have
    /// one, and end (3).
    /// </summary>
    public sealed class WaveShip : IWorldMapTask
    {
        private readonly (long Parent, long Call)[] _hangs;
        private readonly long _body, _x, _z, _speed, _height, _place, _emitter, _second, _stop, _splash;
        private readonly long[] _hides;
        private readonly (long Address, uint Code)[] _init, _update;
        private WaveShip(long[] hangs, long body, long x, long z, long speed, long height, long place, long emitter, long second, long stop, long splash, long[] hides,
            (long, uint)[] init, (long, uint)[] update)
        {
            _hangs = new (long, long)[hangs.Length / 2];
            for (int index = 0; index < _hangs.Length; index++) _hangs[index] = (hangs[index * 2], hangs[index * 2 + 1]);
            _body = body; _x = x; _z = z; _speed = speed; _height = height; _place = place; _emitter = emitter; _second = second; _stop = stop; _splash = splash; _hides = hides; _init = init; _update = update;
        }
        public static readonly WaveShip Escort = new([0x8007ce90, 0x8007ce98], 0x8007ceb4, 0x8007cee4, 0x8007ceec, 0x8007ced8, 0x8007cf8c, 0x8007cf98, 0x8007cfb0, 0x8007d010, 0, 0, [],
            [(0x8007ceb4, 0xa44001a4), (0x8007cec0, 0x0c012a4b), (0x8007cee0, 0xac640040), (0x8007cee8, 0xac640028), (0x8007cef0, 0xa4600020), (0x8007cf00, 0xac640030)],
            [(0x8007cf50, 0x14530003), (0x8007cf58, 0xa6000004), (0x8007cf5c, 0xa6020020), (0x8007cf70, 0x0c024cd5), (0x8007cf80, 0x0c024e97), (0x8007cf8c, 0x2442c000), (0x8007cf90, 0xae02002c),
             (0x8007cf98, 0xae2301ac), (0x8007cfa8, 0xae2201b0), (0x8007cfb8, 0xae2201b4), (0x8007cff8, 0x0c022458), (0x8007d008, 0x14530012), (0x8007d04c, 0x0c022458)]);
        public static readonly WaveShip Sinking1 = new([0x8007d084, 0x8007d08c, 0x8007d094, 0x8007d098], 0x8007d0b4, 0x8007d0e4, 0, 0x8007d0d8, 0x8007d174, 0x8007d180, 0x8007d198, 0, 0x8007d1f0, 0,
            [0x8007d1fc, 0x8007d200, 0x8007d208],
            [(0x8007d0b4, 0xa44002f4), (0x8007d0c0, 0x0c012a4b), (0x8007d0e0, 0xac640040), (0x8007d0f0, 0xac640028), (0x8007d0f8, 0xac600030)],
            [(0x8007d140, 0x1043002b), (0x8007d158, 0x0c024cd5), (0x8007d168, 0x0c024e97), (0x8007d174, 0x2442c000), (0x8007d178, 0xae02002c), (0x8007d180, 0xae2302fc), (0x8007d190, 0xae220300),
             (0x8007d1a0, 0xae220304), (0x8007d1e0, 0x0c022458), (0x8007d1f8, 0xa6000004), (0x8007d1fc, 0xa62202f4), (0x8007d200, 0xa622024c), (0x8007d204, 0x0c022532), (0x8007d208, 0xa62202a0),
             (0x8007d20c, 0x24020003)]);
        public static readonly WaveShip Sinking2 = new([0x8007d234, 0x8007d23c], 0x8007d258, 0x8007d288, 0x8007d290, 0x8007d27c, 0x8007d31c, 0x8007d328, 0x8007d340, 0, 0x8007d398, 0x8007d3b0,
            [0x8007d3a4, 0x8007d3ac],
            [(0x8007d258, 0xa4400348), (0x8007d264, 0x0c012a4b), (0x8007d284, 0xac640040), (0x8007d28c, 0xac640028), (0x8007d2a0, 0xac640030)],
            [(0x8007d2e8, 0x1043002b), (0x8007d300, 0x0c024cd5), (0x8007d310, 0x0c024e97), (0x8007d31c, 0x2442c000), (0x8007d320, 0xae02002c), (0x8007d328, 0xae230350), (0x8007d338, 0xae220354),
             (0x8007d348, 0xae220358), (0x8007d388, 0x0c022458), (0x8007d3a0, 0xa6000004), (0x8007d3a4, 0xa6220348), (0x8007d3a8, 0x0c022532), (0x8007d3ac, 0xa622039c), (0x8007d3f0, 0x0c022458),
             (0x8007d3f8, 0x24020003)]);
        public static readonly WaveShip Sinking3 = new([0x8007d420, 0x8007d428], 0x8007d444, 0x8007d474, 0x8007d47c, 0x8007d468, 0x8007d508, 0x8007d514, 0x8007d52c, 0, 0x8007d584, 0x8007d59c,
            [0x8007d590, 0x8007d598],
            [(0x8007d444, 0xa44003f0), (0x8007d450, 0x0c012a4b), (0x8007d470, 0xac640040), (0x8007d478, 0xac640028), (0x8007d48c, 0xac640030)],
            [(0x8007d4d4, 0x1043002b), (0x8007d4ec, 0x0c024cd5), (0x8007d4fc, 0x0c024e97), (0x8007d508, 0x2442c000), (0x8007d50c, 0xae02002c), (0x8007d514, 0xae2303f8), (0x8007d524, 0xae2203fc),
             (0x8007d534, 0xae220400), (0x8007d574, 0x0c022458), (0x8007d58c, 0xa6000004), (0x8007d590, 0xa62203f0), (0x8007d594, 0x0c022532), (0x8007d598, 0xa62204ec), (0x8007d5dc, 0x0c022458),
             (0x8007d5e4, 0x24020003)]);
        public static readonly WaveShip Steady = new([0x8007d60c, 0x8007d614], 0x8007d630, 0x8007d660, 0x8007d668, 0x8007d654, 0x8007d6e4, 0x8007d6f0, 0x8007d708, 0, 0, 0, [],
            [(0x8007d630, 0xa4400444), (0x8007d63c, 0x0c012a4b), (0x8007d65c, 0xac640040), (0x8007d664, 0xac640028), (0x8007d678, 0xac640030)],
            [(0x8007d6c8, 0x0c024cd5), (0x8007d6d8, 0x0c024e97), (0x8007d6e4, 0x2442c000), (0x8007d6e8, 0xae02002c), (0x8007d6f0, 0xae23044c), (0x8007d700, 0xae220450), (0x8007d710, 0xae220454),
             (0x8007d750, 0x0c022458), (0x8007d758, 0x24020001)]);

        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "wave ship init", _init);
            Hang(map, _hangs);
            Upright(StoredInstance(map, _body, 0));
            slot.Word(0x40, Signed(program, _speed, 9)); slot.Word(0x28, Unsigned(program, _x, 0xf) << 16);
            slot.Word(0x3c, 0); slot.Word(0x38, 0); slot.Word(0x2c, 0); slot.Word(0x30, _z == 0 ? 0 : Unsigned(program, _z, 0xf) << 16);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "wave ship update", _update);
            var body = StoredInstance(map, _place, 8);
            if (_second != 0 && slot.Message == 1) { slot.Message = 0; slot.Phase = 1; }
            if (_stop != 0 && slot.Message == 1)
            {
                slot.Message = 0;
                foreach (long hide in _hides) StoredInstance(map, hide, 0).Hidden = 1;
                map.Call(EmitterStop, Signed(program, _stop, 9));
                if (_splash != 0) Emit(map, Signed(program, _splash, 9), Units(slot));
                return 3;
            }
            slot.Word(0x30, slot.Word(0x30) + slot.Word(0x40)); map.Wrap(slot, 0x28);
            slot.Word(0x2c, map.Package.SurfaceHeight(slot.Word(0x28), slot.Word(0x30), map.Clock, map.WavePhase) + Signed(program, _height, 9));
            Stand(body, slot);
            Emit(map, Signed(program, _emitter, 9), Units(slot));
            if (_second != 0 && slot.Phase == 1) Emit(map, Signed(program, _second, 9), Units(slot));
            return 1;
        }
    }

    /// <summary>
    /// The rising ship 8007d774 / 8007d7fc. Init: instance 16 hidden with zero angles and rotation; the place (0xd00000,
    /// -0x280000, 0x400000), speed +0x40 -0x6000 in z; the task ends (3). Update: message 1 shows instance 16 and moves the
    /// place to the camera target's x and 0x400000 beyond its z; message 2 is phase 2. The place moves by the speed in z and
    /// is wrapped (80093354); instance 16 stands there; in phase 2 the followed place 8009d55c is the place.
    /// </summary>
    public sealed class RisingShip : IWorldMapTask
    {
        public static readonly RisingShip Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "rising ship init", (0x8007d788, 0x24020001), (0x8007d794, 0xa4a20540), (0x8007d7a4, 0x0c012a4b), (0x8007d7ac, 0x24020003), (0x8007d7c4, 0xac640028), (0x8007d7cc, 0xac640030),
                (0x8007d7d4, 0xac64002c), (0x8007d7e4, 0xac640040));
            var body = StoredInstance(map, 0x8007d794, 0); Upright(body); body.Hidden = 1;
            slot.Word(0x28, Unsigned(program, 0x8007d7bc, 0xf) << 16); slot.Word(0x30, Unsigned(program, 0x8007d7c8, 0xf) << 16); slot.Word(0x2c, Unsigned(program, 0x8007d7d0, 0xf) << 16);
            slot.Word(0x3c, 0); slot.Word(0x38, 0); slot.Word(0x40, Signed(program, 0x8007d7d8, 9));
            return 3;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "rising ship update", (0x8007d82c, 0x10620006), (0x8007d838, 0x1062000f), (0x8007d848, 0xa6000004), (0x8007d84c, 0xa4a00540), (0x8007d85c, 0xae020028), (0x8007d864, 0x8c42be30),
                (0x8007d868, 0x3c030040), (0x8007d874, 0xae020030), (0x8007d878, 0xa6000004), (0x8007d87c, 0xa6020020), (0x8007d890, 0x0c024cd5), (0x8007d8a4, 0xae220008), (0x8007d8b4, 0xae22000c),
                (0x8007d8c4, 0xae220010), (0x8007d8d0, 0x1462000b), (0x8007d8e0, 0xac22d55c), (0x8007d8ec, 0xac22d560), (0x8007d8f8, 0xac22d564));
            var body = StoredInstance(map, 0x8007d84c, 0);
            if (slot.Message == 1)
            {
                slot.Message = 0; body.Hidden = 0;
                slot.Word(0x28, map.Target[0]); slot.Word(0x30, map.Target[2] + (Unsigned(program, 0x8007d868, 0xf) << 16));
            }
            else if (slot.Message == 2) { slot.Message = 0; slot.Phase = 2; }
            slot.Word(0x30, slot.Word(0x30) + slot.Word(0x40)); map.Wrap(slot, 0x28);
            Stand(body, slot);
            if (slot.Phase == 2) for (int word = 0; word < 3; word++) map.Position[word] = slot.Word(0x28 + word * 4);
            return 1;
        }
    }
}
