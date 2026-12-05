// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>The cutscene task routines of the program's 8007a9b4..8007bf48 block (registered by the set-up 8007a5dc), each
/// reimplemented once: the scripted director, the quaking camera, the two growing rings, the stream and the track flight.</summary>
public static partial class WorldMapCutsceneRoutines
{
    /// <summary>80039e18: a sound started without asking 8003a65c for a voice (8003b644 with 0x600c); recorded with its
    /// (channel &lt;&lt; 16 | sound) low half, as <see cref="SoundStart"/>.</summary>
    public const uint SoundStartFixed = 0x80039e18;

    /// <summary>A message to a slot whose slot and message are the immediates of two instructions.</summary>
    private static void Send(WorldMapCutscene map, long slot, long message) => map.Message(Signed(map.Program, slot, 9), Signed(map.Program, message, 9));

    /// <summary>
    /// The director 8007a9b4 / 8007a9f8: a phase script. Init: +0x50 = 0, phase the script's first entry (8009a450) and
    /// +0x22 its first wait (8009a46c). Update (jump table 0x8006fbc4, 12 phases): 1 counts +0x22 down and below 0 takes the
    /// script's next entry (phase 8009a450[+0x50], wait 8009a46c[+0x50], +0x50 + 1); every other phase acts once and
    /// returns to 1: 2 starts emitter 0x11 (no place) and sound 1; 3 sends message 2 to slot 2, starts emitters 0xf and 0x10
    /// and sounds 4, 5, 6; 4 messages 3 to slot 2 and 1 to slot 3; 5 messages 6 to slot 2 and 1 to slots 4 and 5, sounds 7,
    /// 8, 9; 6 message 4 to slot 2, sound 0xa and sounds 0xb, 0xc without a voice (80039e18); 7 message 5 to slot 2; 8
    /// message 1 to slot 2; 9 message 1 to slot 6 and 7 to slot 2; 10 darkens the fader (message 0xd to slot 0, step 4);
    /// 11 ends the loop with exit code 0. Phase 0 does nothing.
    /// </summary>
    public sealed class QuakeDirector : IWorldMapTask
    {
        public static readonly QuakeDirector Instance = new();
        private const long Phases = 0x8009a450, Waits = 0x8009a46c;
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "director init", (0x8007a9c4, 0xac600050), (0x8007a9d0, 0x9484a450), (0x8007a9d8, 0xa4640020), (0x8007a9e4, 0x9422a46c), (0x8007a9ec, 0xa4620022));
            slot.Word(0x50, 0); slot.Phase = program.Half(Phases); slot.Frames = program.Half(Waits + slot.Word(0x50) * 2);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "director update", (0x8007aa1c, 0x2c62000c), (0x8007aa30, 0x8c22fbc4), (0x8007aa54, 0x044100b2), (0x8007aa70, 0x9422a450), (0x8007aa78, 0xa6020020), (0x8007aa88, 0x9423a46c),
                (0x8007aa90, 0xae020050), (0x8007aa98, 0xa6030022), (0x8007ab24, 0x0c00e798), (0x8007ac6c, 0x0c00e786), (0x8007ac8c, 0x0c00e786), (0x8007acf8, 0xac22d3cc), (0x8007ad0c, 0xac20d554),
                (0x8007ad14, 0xac20d7cc), (0x8007ad18, 0xa6020020), (0x8007aaa4, 0x0c022458), (0x8007aaf4, 0x0c022458), (0x8007ab04, 0x0c022458));
            Table(program, "director", 0x8006fbc4, 0x8007ad1c, 0x8007aa40, 0x8007aa9c, 0x8007aad8, 0x8007ab74, 0x8007ab94, 0x8007ac24, 0x8007ac9c, 0x8007acb0, 0x8007acc4, 0x8007ace4, 0x8007ad04);
            void Sound(long ori) => PlaySound(map, ori);
            void Fixed(long ori) => map.Call(SoundStartFixed, Unsigned(program, ori, 0xd));
            void Emitter(long group) => map.Call(EmitterStart, Signed(program, group, 9), 0, 0, 0, 0, 0);
            switch (slot.Phase)
            {
                case 1:
                    slot.Frames--;
                    if (slot.Frames >= 0) break;
                    int step = slot.Word(0x50);
                    slot.Phase = program.Half(Phases + step * 2); slot.Frames = program.Half(Waits + step * 2); slot.Word(0x50, step + 1);
                    break;
                case 2: Emitter(0x8007aa9c); slot.Phase = 1; Sound(0x8007aacc); break;
                case 3:
                    Send(map, 0x8007aad8, 0x8007aae0); slot.Phase = 1; Emitter(0x8007aae4); Emitter(0x8007aafc);
                    Sound(0x8007ab28); Sound(0x8007ab48); Sound(0x8007ab68);
                    break;
                case 4: Send(map, 0x8007ab74, 0x8007ab7c); Send(map, 0x8007ab80, 0x8007ab88); slot.Phase = 1; break;
                case 5:
                    Send(map, 0x8007ab94, 0x8007ab9c); Send(map, 0x8007aba0, 0x8007aba8); Send(map, 0x8007abac, 0x8007abb4); slot.Phase = 1;
                    Sound(0x8007abd8); Sound(0x8007abf8); Sound(0x8007ac18);
                    break;
                case 6: Send(map, 0x8007ac24, 0x8007ac2c); slot.Phase = 1; Sound(0x8007ac50); Fixed(0x8007ac70); Fixed(0x8007ac90); break;
                case 7: Send(map, 0x8007ac9c, 0x8007aca4); slot.Phase = 1; break;
                case 8: Send(map, 0x8007acb0, 0x8007acb8); slot.Phase = 1; break;
                case 9: Send(map, 0x8007acc4, 0x8007accc); Send(map, 0x8007acd0, 0x8007acd8); slot.Phase = 1; break;
                case 10: map.Message(0, Signed(program, 0x8007acec, 9)); map.FadeStep = Signed(program, 0x8007acf0, 9); slot.Phase = 1; break;
                case 11: map.Enabled = 0; map.ExitCode = 0; slot.Phase = 1; break;
            }
            return 1;
        }
    }

    /// <summary>
    /// The quaking camera 8007ad34 / 8007add4. Init: screen centre y 0x78, distance 0x1c0000, angles (0x40, 0x480, 0), the
    /// target and the party's place 8009d55c are the focus, the quake +0x50 0x1000. Update: a message (jump table
    /// 0x8006fbf4 on message - 1) is taken: 1 phase 1; 2 phase 2 with the quake 0x40000; 3 distance 0x640000, angles (-0x1e0,
    /// 0x480, 0), phase 0; 4 distance 0x1e0000, angles (0x40, 0x418, 0), draw form 0, target z the focus's, phase 0; 5 phase
    /// 3; 6 phase 4, draw form 1, +0x58 / +0x5c the focus x + 0xc7c00 and z + 0x3ec400; 7 phase 5. Then the phase (jump table
    /// 0x8006fc14): 1 grows the quake by 0x200 up to 0x8000, 2 shrinks it by 0x200 down to 0x8000, 3 by 0x100 down to 0x1000
    /// (each then phase 0); 5 turns the yaw by 4 until past 0x600 (then phase 0); these and 0 recompute the camera record
    /// (80096f18). 4 moves the target 0x3a000 in z (phase 0 past 0x77fffff) and builds the record itself: eye (+0x58 -
    /// target x, target y - 0x40, target z - +0x5c) &gt;&gt; 12 looking at (0, target y, 0), then the view (80097244) and its
    /// angles (80097070). Every frame then shakes the record by two kernel draws (8003fa38): each rand % (quake &gt;&gt; 12) -
    /// (quake &gt;&gt; 13), the first on x (eye and point), the second on y.
    /// </summary>
    public sealed class QuakeCamera : IWorldMapTask
    {
        public static readonly QuakeCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "quaking camera init", (0x8007ad54, 0xac22be0c), (0x8007ad60, 0xac22d3f0), (0x8007ad6c, 0xa422bd38), (0x8007ad78, 0xa422bd3a), (0x8007ad8c, 0xa420bd3c), (0x8007ad98, 0xac23be28),
                (0x8007ada0, 0xac23d55c), (0x8007adac, 0xac25be2c), (0x8007adb4, 0xac25d560), (0x8007adbc, 0xac26be30), (0x8007adc4, 0xac26d564), (0x8007adc8, 0xac430050));
            map.CentreY = Signed(program, 0x8007ad4c, 9); map.Distance = Unsigned(program, 0x8007ad58, 0xf) << 16;
            map.Pitch = (short)Signed(program, 0x8007ad64, 9); map.Yaw = (short)Signed(program, 0x8007ad70, 9); map.Roll = 0;
            for (int word = 0; word < 3; word++) { map.Target[word] = map.Focus[word]; map.Position[word] = map.Focus[word]; }
            slot.Word(0x50, Signed(program, 0x8007ada4, 9));
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "quaking camera update", (0x8007adf4, 0x96020004), (0x8007ae08, 0x2c620007), (0x8007ae20, 0x8c22fbf4), (0x8007ae3c, 0xa6020020), (0x8007ae44, 0xa6000004), (0x8007ae4c, 0xae020050),
                (0x8007ae58, 0xac22d3f0), (0x8007ae6c, 0xa422bd38), (0x8007ae78, 0xa422bd3a), (0x8007ae80, 0xa420bd3c), (0x8007ae98, 0x8c63c5b4), (0x8007aea4, 0xac22d3f0), (0x8007aeb0, 0xa422bd38),
                (0x8007aebc, 0xa422bd3a), (0x8007aec4, 0xa420bd3c), (0x8007aecc, 0xac20d144), (0x8007aed4, 0xac23be30), (0x8007af04, 0x8c42c5ac), (0x8007af0c, 0x00431021), (0x8007af10, 0xae020058),
                (0x8007af18, 0x8c42c5b4), (0x8007af24, 0xac23d144), (0x8007af28, 0x00441021), (0x8007af30, 0xae02005c), (0x8007af48, 0x2c620006), (0x8007af5c, 0x8c22fc14), (0x8007af74, 0x24420200),
                (0x8007af7c, 0x0062102a), (0x8007af98, 0x2463fe00), (0x8007af9c, 0x0043102a), (0x8007afbc, 0x2442ff00), (0x8007afc4, 0x28421000), (0x8007afe8, 0x24c6be30), (0x8007aff4, 0x00441021),
                (0x8007aff8, 0x0062182a), (0x8007b004, 0xa6000020), (0x8007b020, 0x00021303), (0x8007b024, 0xa4820000), (0x8007b038, 0xa420bd4c), (0x8007b040, 0xa420bd48), (0x8007b04c, 0xa423bd4a),
                (0x8007b054, 0x2463ffc0), (0x8007b05c, 0xa423bd42), (0x8007b064, 0x00021303), (0x8007b06c, 0xa422bd44), (0x8007b070, 0x0c025c91), (0x8007b088, 0x0c025c1c), (0x8007b0a8, 0x24420004),
                (0x8007b0b8, 0x28420601), (0x8007b0c4, 0xa6000020), (0x8007b0e8, 0x0c025bc6), (0x8007b0f0, 0x0c00fe8e), (0x8007b100, 0x00041b03), (0x8007b104, 0x0043001a), (0x8007b12c, 0x00001810),
                (0x8007b130, 0x00042343), (0x8007b134, 0x00641823), (0x8007b138, 0x0c00fe8e), (0x8007b14c, 0x0043001a), (0x8007b174, 0x00004010), (0x8007b1a4, 0xa5230000), (0x8007b1ac, 0xa424bd48),
                (0x8007b1b0, 0x01054023), (0x8007b1dc, 0xa423bd42), (0x8007b1e4, 0xa424bd4a));
            Table(program, "quaking camera message", 0x8006fbf4, 0x8007ae30, 0x8007ae38, 0x8007ae50, 0x8007ae8c, 0x8007aee0, 0x8007aee8, 0x8007af34);
            Table(program, "quaking camera", 0x8006fc14, 0x8007b0c8, 0x8007af6c, 0x8007af90, 0x8007afb4, 0x8007afd8, 0x8007b098);
            int B(long address) => Signed(program, address, 9);
            int Upper(long lui, long ori) => Unsigned(program, lui, 0xf) << 16 | Unsigned(program, ori, 0xd);
            switch (slot.Message)
            {
                case 1: slot.Message = 0; slot.Phase = (short)B(0x8007ae34); break;
                case 2: slot.Phase = (short)B(0x8007ae38); slot.Message = 0; slot.Word(0x50, Unsigned(program, 0x8007ae40, 0xf) << 16); break;
                case 3:
                    map.Distance = Unsigned(program, 0x8007ae50, 0xf) << 16; slot.Message = 0; slot.Phase = 0;
                    map.Pitch = (short)B(0x8007ae5c); map.Yaw = (short)B(0x8007ae70); map.Roll = 0;
                    break;
                case 4:
                    slot.Message = 0; slot.Phase = 0; map.Distance = Unsigned(program, 0x8007ae9c, 0xf) << 16;
                    map.Pitch = (short)B(0x8007aea8); map.Yaw = (short)B(0x8007aeb4); map.Roll = 0; map.DrawForm = 0; map.Target[2] = map.Focus[2];
                    break;
                case 5: slot.Message = 0; slot.Phase = (short)B(0x8007aee4); break;
                case 6:
                    slot.Message = 0; slot.Phase = (short)B(0x8007aef4);
                    slot.Word(0x58, map.Focus[0] + Upper(0x8007aee8, 0x8007aeec)); map.DrawForm = B(0x8007af1c);
                    slot.Word(0x5c, map.Focus[2] + Upper(0x8007aef0, 0x8007af08));
                    break;
                case 7: slot.Message = 0; slot.Phase = (short)B(0x8007af34); break;
            }
            bool look = true;
            switch (slot.Phase)
            {
                case 0: break;
                case 1:
                {
                    int top = Unsigned(program, 0x8007af70, 0xd);
                    slot.Word(0x50, slot.Word(0x50) + 0x200);
                    if (top < slot.Word(0x50)) { slot.Word(0x50, top); slot.Phase = 0; }
                    break;
                }
                case 2:
                    slot.Word(0x50, slot.Word(0x50) - 0x200);
                    if (!(B(0x8007af94) < slot.Word(0x50))) { slot.Word(0x50, Unsigned(program, 0x8007afa8, 0xd)); slot.Phase = 0; }
                    break;
                case 3:
                    slot.Word(0x50, slot.Word(0x50) - 0x100);
                    if (slot.Word(0x50) < 0x1000) { slot.Word(0x50, B(0x8007afcc)); slot.Phase = 0; }
                    break;
                case 4:
                    look = false;
                    map.Target[2] += Upper(0x8007afd8, 0x8007afdc);
                    if (Upper(0x8007afe0, 0x8007aff0) < map.Target[2]) slot.Phase = 0;
                    map.Camera[0] = (short)((slot.Word(0x58) - map.Target[0]) >> 12);
                    map.Camera[6] = 0; map.Camera[4] = 0;
                    map.Camera[5] = (short)(map.Target[1] >> 12); map.Camera[1] = (short)((map.Target[1] >> 12) + B(0x8007b054));
                    map.Camera[2] = (short)((map.Target[2] - slot.Word(0x5c)) >> 12);
                    map.LookAt(); map.Angles();
                    break;
                case 5:
                    map.Yaw = (short)(map.Yaw + 4);
                    if (map.Yaw >= 0x601) slot.Phase = 0;
                    break;
                default: look = false; break;
            }
            if (look) map.Look();
            int Draw()
            {
                int quake = slot.Word(0x50), modulus = quake >> 12;
                if (modulus == 0) throw new InvalidOperationException("8007b104: the quaking camera divides by a quake below 0x1000 (the retail division traps).");
                return map.NextRandom() % modulus - (quake >> 13);
            }
            int x = Draw(), y = Draw();
            map.Camera[0] += (short)x; map.Camera[4] += (short)x; map.Camera[1] += (short)y; map.Camera[5] += (short)y;
            return 1;
        }
    }

    /// <summary>
    /// The growing rings 8007b200 / 8007b394 and its copy 8007b604 / 8007b798, the same code over landmark instances b, b+1
    /// (b 4 and 6, the immediate of 8007b23c / 8007b640). Init: 8007a06c makes b and b+1 semi-transparent; +0x50,
    /// +0x54 cleared; instances b+2 and b+3 take the base matrix scaled by (0, 0x1000, 0) and are hidden; the task ends (3)
    /// until a message runs it. Update: a message shows b and b+1; both stand at (focus x, -0x40, focus z) in map units;
    /// +0x50 grows 0x180 a frame and, past 0x800, +0x54 too, each held at 0x7f00; b's rotation is the base matrix (8009a180)
    /// scaled by (+0x50, 0x1000, +0x50), b+1's by +0x54 (ScaleMatrix 80049dcc).
    /// </summary>
    public sealed class Rings : IWorldMapTask
    {
        public static readonly Rings First = new(0), Second = new(0x8007b604 - 0x8007b200);
        private readonly long _delta;
        private Rings(long delta) => _delta = delta;
        private const long InitBase = 0x8007b200, UpdateEnd = 0x8007b604;

        /// <summary>The copy is the original word for word but for the instance offsets: 8007b23c / 8007b240 in the init
        /// (b * 0x54 and b * 0x54 + 0x48) and the stores through the instance table in the update.</summary>
        private int Base(WorldMapProgram program)
        {
            int offset = Unsigned(program, 0x8007b23c + _delta, 9);
            if (offset % 0x54 != 0 || program.Code(0x8007b240 + _delta) != (0x24700000u | (uint)(offset + 0x48))) throw new InvalidDataException($"Unverified ring instances at {0x8007b23c + _delta:x8}.");
            var stores = new (long Address, int Instance, int Field)[] { (0x8007b3d0, 1, 0), (0x8007b3d4, 0, 0), (0x8007b3e4, 1, 0xc), (0x8007b3e8, 0, 0xc), (0x8007b3f0, 1, 8), (0x8007b3f4, 0, 8),
                (0x8007b408, 1, 0x10), (0x8007b40c, 0, 0x10), (0x8007b574, 0, 0x20), (0x8007b5b4, 1, 0x20) };
            for (long address = InitBase; address < UpdateEnd; address += 4)
            {
                uint original = program.Code(address), copy = program.Code(address + _delta);
                if (address is 0x8007b23c or 0x8007b240) continue;
                int store = Array.FindIndex(stores, entry => entry.Address == address);
                if (store >= 0)
                {
                    uint expected = (original & 0xffff0000) | (uint)(offset + stores[store].Instance * 0x54 + stores[store].Field);
                    if (copy != expected) throw new InvalidDataException($"Unverified ring store {address + _delta:x8}: {copy:x8}, expected {expected:x8}.");
                }
                // Every other store through the instance table ($s2) is shifted by the same instances (the matrix copies).
                else if (copy != original && !((original >> 26) is 0x2b or 0x29 && (original >> 21 & 31) == 18 && (copy & 0xffff0000) == (original & 0xffff0000)
                    && (int)(copy & 0xffff) - (int)(original & 0xffff) == offset - 0x150))
                    throw new InvalidDataException($"The ring copy differs at {address + _delta:x8}: {copy:x8}, the original {original:x8}.");
            }
            return offset / 0x54;
        }

        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "ring init", (0x8007b25c, 0x0c01e81b), (0x8007b278, 0xae800054), (0x8007b27c, 0xae800050), (0x8007b2d8, 0x0c012773), (0x8007b2f0, 0xae220020), (0x8007b334, 0xae230078),
                (0x8007b360, 0x24020003), (0x8007b368, 0xa6230054), (0x8007b36c, 0xa6230000), (0x8007b26c, 0x02202021));
            int b = Base(program);
            slot.Word(0x54, 0); slot.Word(0x50, 0);
            var scaled = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref scaled, slot.Word(0x50), 0x1000, slot.Word(0x50));
            map.Instances[b].Packets.Glow(); map.Instances[b + 1].Packets.Glow();                      // 8007b25c (b, b + 1)
            foreach (int index in new[] { b + 2, b + 3 }) { var part = map.Instances[index]; part.Rotation = scaled; part.Turned = true; part.Hidden = 1; }
            return 3;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "ring update", (0x8007b3cc, 0xa4c00004), (0x8007b3dc, 0x8c42c5ac), (0x8007b3e0, 0x2403ffc0), (0x8007b3fc, 0x8c42c5b4), (0x8007b418, 0x24420180), (0x8007b420, 0x28420801),
                (0x8007b434, 0x24420180), (0x8007b444, 0x28427f01), (0x8007b44c, 0x24027f00), (0x8007b45c, 0x28427f01), (0x8007b468, 0x24027f00), (0x8007b548, 0x0c012773), (0x8007b55c, 0x0c012773),
                (0x8007b5e4, 0x24020001));
            int b = Base(program);
            var first = map.Instances[b]; var second = map.Instances[b + 1];
            if (slot.Message != 0) { slot.Message = 0; second.Hidden = 0; first.Hidden = 0; }
            int y = Signed(program, 0x8007b3e0, 9);
            foreach (var part in new[] { second, first }) { part.X = map.Focus[0] >> 12; part.Y = y; part.Z = map.Focus[2] >> 12; part.Moved = true; }
            slot.Word(0x50, slot.Word(0x50) + 0x180);
            if (slot.Word(0x50) >= 0x801) slot.Word(0x54, slot.Word(0x54) + 0x180);
            if (slot.Word(0x50) >= 0x7f01) slot.Word(0x50, 0x7f00);
            if (slot.Word(0x54) >= 0x7f01) slot.Word(0x54, 0x7f00);
            var inner = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref inner, slot.Word(0x50), 0x1000, slot.Word(0x50));
            var outer = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref outer, slot.Word(0x54), 0x1000, slot.Word(0x54));
            first.Rotation = inner; first.Turned = true; second.Rotation = outer; second.Turned = true;
            return 1;
        }
    }

    /// <summary>The stream 8007ba08 / 8007ba10. Init ends the task (3). Update: message 1 takes the focus as the place and
    /// +0x22 0x3c; for +0x22 frames the place moves (-0x95d0, 0, 0x2f130) and emitter 9 starts there with the direction
    /// 8009a488 (three halfwords); then +0x22 is 0x3c again, the place is the focus, emitter 9 stops and the task ends.</summary>
    public sealed class Stream : IWorldMapTask
    {
        public static readonly Stream Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot) { Expect(map.Program, "stream init", (0x8007ba08, 0x03e00008), (0x8007ba0c, 0x24020003)); return 3; }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "stream update", (0x8007ba34, 0x1450000f), (0x8007ba3c, 0xa4c00004), (0x8007ba40, 0xa4c20022), (0x8007ba50, 0xacc20028), (0x8007ba60, 0xacc2002c), (0x8007ba70, 0xacc20030),
                (0x8007ba88, 0x1840001f), (0x8007ba8c, 0x3c03ffff), (0x8007ba90, 0x34636a30), (0x8007ba94, 0x3c050002), (0x8007ba98, 0x34a5f130), (0x8007baf8, 0x0c022458), (0x8007bb3c, 0x0c022532),
                (0x8007bb44, 0x24100003));
            if (slot.Message == 1)
            {
                slot.Message = 0; slot.Frames = (short)Signed(program, 0x8007ba38, 9);
                for (int word = 0; word < 3; word++) slot.Word(0x28 + word * 4, map.Focus[word]);
            }
            slot.Frames--;
            if (slot.Frames > 0)
            {
                slot.Word(0x28, slot.Word(0x28) + (Unsigned(program, 0x8007ba8c, 0xf) << 16 | Unsigned(program, 0x8007ba90, 0xd)));
                slot.Word(0x30, slot.Word(0x30) + (Unsigned(program, 0x8007ba94, 0xf) << 16 | Unsigned(program, 0x8007ba98, 0xd)));
                var at = Units(slot); long direction = (uint)((Unsigned(program, 0x8007bae4, 0xf) << 16) + Signed(program, 0x8007bae8, 9));
                map.Call(EmitterStart, Signed(program, 0x8007baa0, 9), 1, at.X, at.Y, at.Z, (int)direction, program.Half(direction), program.Half(direction + 2), program.Half(direction + 4));
                return 1;
            }
            slot.Frames = (short)Signed(program, 0x8007bb08, 9);
            for (int word = 0; word < 4; word++) slot.Word(0x28 + word * 4, map.Focus[word]);
            map.Call(EmitterStop, Signed(program, 0x8007bb40, 9));
            return 3;
        }
    }

    /// <summary>The track 8009a490 the track flight follows: records of four halfwords {x, y, z, w} in map units.</summary>
    public const uint FlightTrack = 0x8009a490;

    /// <summary>
    /// The track flight 8007bb60 / 8007bbec. Init: instances 1..3 hang from instance 0 (800848b4); +0x50 (track place) 0,
    /// +0x54 (roll) and +0x58 (speed) 0x100; instance 0's angles 0 and its rotation (8004a92c); the task ends (3) until a
    /// message runs it. Update (jump table 0x8006fc2c on +0x50 &gt;&gt; 12): records 0, 1 advance by the speed and roll by +4;
    /// 2..4 advance, slow by 8 to 0x80 and roll +4; 5..7 advance, speed up by 8 to 0x100 and roll -0x10; 8 ends the task
    /// (after this frame). Each frame instance 0 stands at the spline of the track (80076858, upper halves) at the place;
    /// its heading is the direction to the spline 0x80 further on (z negated, VectorNormal 80048d7c): yaw ratan2(x, z)
    /// (8004b32c), up RotMatrixYXZ(0, yaw, roll) applied to (0, -0x1000, 0) (80049cec), side = n x up and top = n x side
    /// (OuterProduct12, normalised); instance 0's rotation is the transpose (8004a8ec) of the rows side, top, n; its angles
    /// (80097070) give emitter 0x12's direction (pitch, yaw, -roll) at instance 0 while its y is at least -0x7f.
    /// </summary>
    public sealed class TrackFlight : IWorldMapTask
    {
        public static readonly TrackFlight Instance = new();
        /// <summary>The scratch pad's angle record 1f8000a8 the emitter call is given (its a2).</summary>
        private const int AngleRecord = 0x1f8000a8;
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "track flight init", (0x8007bb6c, 0x00002021), (0x8007bb74, 0x0c02122d), (0x8007bb7c, 0x00002021), (0x8007bb80, 0x0c02122d), (0x8007bb88, 0x00002021), (0x8007bb8c, 0x0c02122d),
                (0x8007bbb8, 0xac400050), (0x8007bbbc, 0xac430054), (0x8007bbc0, 0xac430058), (0x8007bbc4, 0xa4c00018), (0x8007bbc8, 0xa4c0001a), (0x8007bbcc, 0x0c012a4b), (0x8007bbd0, 0xa4c0001c),
                (0x8007bbd4, 0x24020003));
            foreach (long call in new[] { 0x8007bb74L, 0x8007bb80L, 0x8007bb8cL }) map.Instances[Signed(program, call + 4, 9)].Parent = 0;
            int speed = Signed(program, 0x8007bb98, 9);
            slot.Word(0x50, 0); slot.Word(0x54, speed); slot.Word(0x58, speed);
            var body = map.Instances[0]; body.RotationX = body.RotationY = body.RotationZ = 0;
            BattlingMath.RotMatrixYXZ(0, 0, 0, ref body.Rotation); body.Turned = true;
            return 3;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "track flight update", (0x8007bc30, 0x00021b03), (0x8007bc34, 0x2c620009), (0x8007bc4c, 0x8c22fc2c), (0x8007bc68, 0x00441021), (0x8007bc6c, 0x24630004), (0x8007bc8c, 0x2463fff8),
                (0x8007bc94, 0x28630080), (0x8007bca0, 0x24020080), (0x8007bcb0, 0x24420004), (0x8007bccc, 0x24630008), (0x8007bcd4, 0x28630101), (0x8007bce0, 0x24020100), (0x8007bcf0, 0x2442fff0),
                (0x8007bcfc, 0x24170003), (0x8007bd08, 0x2631a490), (0x8007bd18, 0x84a30016), (0x8007bd1c, 0x2402ffff), (0x8007bd30, 0x0c01da16), (0x8007bd44, 0x24840080), (0x8007bd5c, 0x0c01da16),
                (0x8007bd6c, 0x86820002), (0x8007bd74, 0xaea20008), (0x8007bd84, 0xaea2000c), (0x8007bd94, 0xaea20010), (0x8007bdd0, 0x00021023), (0x8007bdd4, 0x0c01235f), (0x8007bde4, 0x0c012ccb),
                (0x8007bde8, 0xa68000a0), (0x8007bdf4, 0x30420fff), (0x8007be08, 0x0c012a4b), (0x8007be0c, 0xa68200a4), (0x8007be1c, 0x2402f000), (0x8007be28, 0x0c01273b), (0x8007be3c, 0x0c012920),
                (0x8007be4c, 0x0c01235f), (0x8007be5c, 0x0c012920), (0x8007be68, 0x0c01235f), (0x8007be9c, 0xa68200f0), (0x8007bea8, 0xa68700f6), (0x8007beb4, 0xa68a00fc), (0x8007bebc, 0x0c012a3b),
                (0x8007becc, 0x0c025c1c), (0x8007bedc, 0x2842ff81), (0x8007bee8, 0x24040012), (0x8007bf0c, 0x00021023), (0x8007bf14, 0x0c022458));
            const uint advance = 0x8007bc5c, slow = 0x8007bc7c, fast = 0x8007bcbc;
            Table(program, "track flight", 0x8006fc2c, advance, advance, slow, slow, slow, fast, fast, fast, 0x8007bcfc);
            short result = 1;
            int record = slot.Word(0x50) >> 12;
            switch (record)
            {
                case 0 or 1:
                    slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58)); slot.Word(0x54, slot.Word(0x54) + 4);
                    break;
                case >= 2 and <= 4:
                    slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58)); slot.Word(0x58, slot.Word(0x58) - 8);
                    if (slot.Word(0x58) < 0x80) slot.Word(0x58, 0x80);
                    slot.Word(0x54, slot.Word(0x54) + 4);
                    break;
                case >= 5 and <= 7:
                    slot.Word(0x50, slot.Word(0x50) + slot.Word(0x58)); slot.Word(0x58, slot.Word(0x58) + 8);
                    if (slot.Word(0x58) >= 0x101) slot.Word(0x58, 0x100);
                    slot.Word(0x54, slot.Word(0x54) - 0x10);
                    break;
                case 8: result = 3; break;
            }
            int place = slot.Word(0x50);
            // 8007bd18: a record whose w two records on is -1 keeps the scratch place of the frame before (not on this track).
            if (program.Half(FlightTrack + (place >> 12) * 8 + 0x16) == -1) throw new NotSupportedException($"Track flight: the track ends at place {place:x} (8007bd20 would keep a stale scratch place).");
            var p0 = SplineAt(program, FlightTrack, place); var p1 = SplineAt(program, FlightTrack, place + 0x80);
            var body = map.Instances[0];
            body.X = p0.X >> 16; body.Y = p0.Y >> 16; body.Z = p0.Z >> 16; body.Moved = true;
            BattlingMath.Normalize((p1.X - p0.X) >> 12, (p1.Y - p0.Y) >> 12, -((p1.Z - p0.Z) >> 12), out var normal);
            var n = new BattlingVector(normal.X, normal.Y, normal.Z);
            short yaw = (short)(program.Yggdrasil.Arctangent.Atan2(n.X, n.Z) & 0xfff);
            var turn = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(0, yaw, (short)slot.Word(0x54), ref turn);
            var up = BattlingMath.ApplyShort(turn, 0, -0x1000, 0, false);
            var cross = BattlingMath.OuterProduct12(n, up); BattlingMath.Normalize(cross.X, cross.Y, cross.Z, out var side);
            cross = BattlingMath.OuterProduct12(n, new BattlingVector(side.X, side.Y, side.Z)); BattlingMath.Normalize(cross.X, cross.Y, cross.Z, out var top);
            var rows = new BattlingMatrix
            {
                M00 = side.X, M01 = side.Y, M02 = side.Z, M10 = top.X, M11 = top.Y, M12 = top.Z, M20 = (short)n.X, M21 = (short)n.Y, M22 = (short)n.Z,
            };
            BattlingMath.Transpose(rows, out var rotation);
            body.Rotation.M00 = rotation.M00; body.Rotation.M01 = rotation.M01; body.Rotation.M02 = rotation.M02;
            body.Rotation.M10 = rotation.M10; body.Rotation.M11 = rotation.M11; body.Rotation.M12 = rotation.M12;
            body.Rotation.M20 = rotation.M20; body.Rotation.M21 = rotation.M21; body.Rotation.M22 = rotation.M22; body.Turned = true;
            if (!map.AnglesOf(rows, out short pitch, out short heading, out short roll)) throw new NotSupportedException("Track flight: the heading is vertical (80097070 would keep the scratch angles of the frame before).");
            if (body.Y < Signed(program, 0x8007bedc, 0xa)) return result;
            map.Call(EmitterStart, Signed(program, 0x8007bee8, 9), 1, (short)body.X, (short)body.Y, (short)body.Z, AngleRecord, pitch, heading, (short)-roll);
            return result;
        }
    }
}
