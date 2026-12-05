// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>The directed cutscene routines of the program (80076b34..80076fa8 shared, 8007ff70..80080cf8, 80082324..800843b0),
/// each reimplemented once: the map script interpreter 80076b34 with its opcode table 8009a3c0, the directing cameras and
/// their shared easing helpers, the sequencer, and the lit, scaled and emitting landmark tasks.</summary>
public static partial class WorldMapCutsceneRoutines
{
    private static int Lui(WorldMapProgram program, long address) => Unsigned(program, address, 0xf) << 16;
    private static int Imm(WorldMapProgram program, long address) => Signed(program, address, 9);

    /// <summary>800771d8: value moves by step toward target; it lands on the target when the gap is smaller than the step.</summary>
    public static int Approach(int value, int target, int step)
    {
        if (value == target) return value;
        return Math.Abs(target - value) < Math.Abs(step) ? target : unchecked(value + step);
    }

    /// <summary>The shared helpers' instruction words (80076da4 ease, 80076f54 distance, 80076fa8 follow, 800771d8 approach,
    /// 80093484 nearest).</summary>
    private static void ExpectDirecting(WorldMapProgram program) => Expect(program, "directing helpers",
        (0x80076e24, 0x0c024d21), (0x80076e34, 0x000210c3), (0x80076e60, 0x28420040), (0x80076f10, 0xa422bd38), (0x80076f24, 0xa422bd3a), (0x80076f38, 0xa422bd3c),
        (0x80076f54, 0x8c84005c), (0x80076f6c, 0x000228c3), (0x80076f7c, 0x28420040), (0x80076f8c, 0xac24d3f0), (0x80076f9c, 0xac22d3f0),
        (0x80077044, 0x0c024d21), (0x80077080, 0x28420200), (0x800770a4, 0xaca20000), (0x800771a4, 0xaca20000), (0x800771b8, 0xaca2000c),
        (0x800771d8, 0x1085000c), (0x800771fc, 0x0043102a), (0x80077204, 0x00862021), (0x80077208, 0x00a02021),
        (0x80093488, 0x3c02fc00), (0x800934b0, 0x3c020400), (0x800934a4, 0x000215c0));

    /// <summary>80076da4: the slot's drawn angles +0x38..+0x40 ease toward the wanted +0x50..+0x58: the gap (80093484) shifted
    /// by 3, or the wanted angle itself once that is below 0x40; the camera angles 8009bd38 are the drawn ones &gt;&gt; 12.</summary>
    private static void Ease(WorldMapCutscene map, WorldMapTaskSlot slot)
    {
        if (slot.Word(0x38) != slot.Word(0x50) || slot.Word(0x3c) != slot.Word(0x54) || slot.Word(0x40) != slot.Word(0x58))
        {
            int dx = slot.Word(0x50) - slot.Word(0x38), dy = slot.Word(0x54) - slot.Word(0x3c), dz = slot.Word(0x58) - slot.Word(0x40);
            WrapDifference(map, ref dx, ref dz);
            foreach (var (offset, gap) in new[] { (0x38, dx), (0x3c, dy), (0x40, dz) })
            {
                int step = gap >> 3;
                slot.Word(offset, Math.Abs(step) < 0x40 ? slot.Word(offset + 0x18) : slot.Word(offset) + step);
            }
        }
        map.Pitch = (short)(slot.Word(0x38) >> 12); map.Yaw = (short)(slot.Word(0x3c) >> 12); map.Roll = (short)(slot.Word(0x40) >> 12);
    }

    /// <summary>80076f54: the camera distance 8009d3f0 eases toward +0x5c by an eighth of the gap, or lands below 0x40.</summary>
    private static void EaseDistance(WorldMapCutscene map, WorldMapTaskSlot slot)
    {
        int wanted = slot.Word(0x5c);
        if (wanted == map.Distance) return;
        int step = (wanted - map.Distance) >> 3;
        map.Distance = Math.Abs(step) < 0x40 ? wanted : map.Distance + step;
    }

    /// <summary>80076fa8: the slot's place +0x28..+0x30 follows the goal 8009d55c by an eighth of the gap (80093484), the
    /// terrain window 8009bbb4/8009bbbc moving with x and z; below 0x200 an axis lands on the goal and the window takes the whole
    /// gap. The camera target 8009be28 is the place (four words).</summary>
    private static void Follow(WorldMapCutscene map, WorldMapTaskSlot slot)
    {
        if (slot.Word(0x28) != map.Position[0] || slot.Word(0x2c) != map.Position[1] || slot.Word(0x30) != map.Position[2])
        {
            int dx = map.Position[0] - slot.Word(0x28), dy = map.Position[1] - slot.Word(0x2c), dz = map.Position[2] - slot.Word(0x30);
            WrapDifference(map, ref dx, ref dz);
            int sx = dx >> 3, sy = dy >> 3, sz = dz >> 3;
            if (Math.Abs(sx) < 0x200) { map.Window[0] += dx; slot.Word(0x28, map.Position[0]); } else { map.Window[0] += sx; slot.Word(0x28, slot.Word(0x28) + sx); }
            slot.Word(0x2c, Math.Abs(sy) < 0x200 ? map.Position[1] : slot.Word(0x2c) + sy);
            if (Math.Abs(sz) < 0x200) { map.Window[2] += dz; slot.Word(0x30, map.Position[2]); } else { map.Window[2] += sz; slot.Word(0x30, slot.Word(0x30) + sz); }
        }
        for (int word = 0; word < 4; word++) map.Target[word] = slot.Word(0x28 + word * 4);
    }

    /// <summary>The cameras' last step (8008086c.., 80082ecc.., 80083f50..): one kernel draw (8003fa38) gives
    /// rand % (+0x7c &gt;&gt; 12) - (+0x7c &gt;&gt; 13), added to the camera record's eye and point y (8009bd42, 8009bd4a).</summary>
    private static void Tremble(WorldMapCutscene map, WorldMapTaskSlot slot)
    {
        int strength = slot.Word(0x7c), divisor = strength >> 12;
        if (divisor == 0) throw new InvalidOperationException("The camera tremble divides by +0x7c >> 12 = 0 (the retail division traps).");
        short shake = (short)(map.NextRandom() % divisor - (strength >> 13));
        map.Camera[1] += shake; map.Camera[5] += shake;
    }

    /// <summary>The camera record 80096f18 for draw form 0 (8009d144 = 0), as every directing camera calls it.</summary>
    private static void LookIfAngles(WorldMapCutscene map) { if (map.DrawForm == 0) map.Look(); }

    /// <summary>A view a directing camera's message sets: wanted pitch word +0x50 (and the drawn +0x38) from its lui, the camera
    /// angles (pitch, yaw, roll 0), the wanted and drawn yaw/roll words from the angles (&lt;&lt; 12), the wanted distance +0x5c
    /// and the camera distance from its lui.</summary>
    private static void SetView(WorldMapCutscene map, WorldMapTaskSlot slot, int distance, int pitch, int yaw, int pitchWord)
    {
        slot.Word(0x5c, distance); map.Pitch = (short)pitch; map.Yaw = (short)yaw; map.Roll = 0;
        slot.Word(0x50, pitchWord); slot.Word(0x38, pitchWord);
        slot.Word(0x54, map.Yaw << 12); slot.Word(0x3c, map.Yaw << 12);
        map.Distance = distance;
        slot.Word(0x58, map.Roll << 12); slot.Word(0x40, map.Roll << 12);
    }

    // ---- the map script ----

    /// <summary>80076b34: the update every script task shares.</summary>
    public const uint ScriptUpdate = 0x80076b34;

    /// <summary>
    /// The map script interpreter 80076b34 (one opcode table, 8009a3c0, for every script). The task's init (800827c8,
    /// 800838e8, ...: lui/addiu of the script, stored at +0x50) names the script; each frame the interpreter runs commands
    /// from +0x50 until one returns 0, advancing +0x50 by the returned count of halfwords. A command is a word (opcode in its
    /// low half, argument in its high half, arithmetic) and two more halfwords. Opcodes: 0 ends the loop (exit code 0); 1
    /// waits the argument's frames in +0x22; 2 messages slot a1 with b; 3 sets the focus 8009c5ac to (a1, b, c) map units;
    /// 4 keeps a place (a1, b, c) for 5, which starts the emitter group a1 there; 6 stops an emitter group (800894c8); 7
    /// releases one (80089514); 8 sets the music's volume (8003a89c, a1 over b frames); 9 starts a sound of the record's set;
    /// 10 fades one (a1, level b, frames c); 11 sets the fader's blend and step.
    /// </summary>
    public sealed class Script : IWorldMapTask
    {
        private static readonly System.Collections.Generic.Dictionary<uint, Script> Scripts = new();
        private readonly uint _init;
        private Script(uint init) => _init = init;
        public static Script Of(uint init) { lock (Scripts) { if (!Scripts.TryGetValue(init, out var script)) Scripts[init] = script = new(init); return script; } }

        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            // init: lui v0 0x800a at +0x10, addiu v0 at +0x14, sw v0 0x50(a0) at +0x18, jr ra, addiu v0 1.
            Expect(program, "map script init", (_init, 0x3c02800a), (_init + 4, 0x8c42be24), (_init + 0x10, 0x3c02800a), (_init + 0x18, 0xac820050), (_init + 0x1c, 0x03e00008), (_init + 0x20, 0x24020001));
            slot.Word(0x50, Lui(program, _init + 0x10) + Imm(program, _init + 0x14));
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "map script interpreter", (0x80076b44, 0x2631a3c0), (0x80076b64, 0x8e030050), (0x80076b6c, 0x00621821), (0x80076b70, 0xae030050), (0x80076b74, 0x8c650000), (0x80076b78, 0x84660004),
                (0x80076b7c, 0x84670006), (0x80076b80, 0x30a2ffff), (0x80076b8c, 0x8c420000), (0x80076b94, 0x0040f809), (0x80076b98, 0x00052c03), (0x80076ba0, 0x14a0fff0), (0x80076ba4, 0x00051040));
            Table(program, "map script opcode", 0x8009a3c0, 0x80076bc4, 0x80076bdc, 0x80076c18, 0x80076c3c, 0x80076c68, 0x80076c88, 0x80076cb4, 0x80076cd4, 0x80076cf4, 0x80076d1c, 0x80076d50, 0x80076d8c);
            Expect(program, "map script opcodes", (0x80076bc8, 0xac20d554), (0x80076bd0, 0xac20d7cc), (0x80076bd8, 0x00001021), (0x80076bec, 0xa4850022), (0x80076bfc, 0xa4820022), (0x80076c04, 0x28420001),
                (0x80076c08, 0x00021040), (0x80076c24, 0x0c025ddc), (0x80076c30, 0x24020004), (0x80076c4c, 0xac25c5ac), (0x80076c54, 0xac26c5b0), (0x80076c5c, 0xac27c5b4), (0x80076c64, 0x24020004),
                (0x80076c6c, 0xa42500a0), (0x80076c74, 0xa42600a2), (0x80076c7c, 0xa42700a4), (0x80076c84, 0x24020004), (0x80076c9c, 0x0c022458), (0x80076ca8, 0x24020002), (0x80076cbc, 0x0c022532),
                (0x80076cc8, 0x24020002), (0x80076cdc, 0x0c022545), (0x80076ce8, 0x24020002), (0x80076cf8, 0x8c842528), (0x80076d04, 0x0c00ea27), (0x80076d10, 0x24020004), (0x80076d38, 0x0c00e798),
                (0x80076d3c, 0x00852025), (0x80076d44, 0x24020002), (0x80076d74, 0x0c00e8ee), (0x80076d80, 0x24020004), (0x80076d90, 0xac25cca4), (0x80076d98, 0xac26d3cc), (0x80076da0, 0x24020004));
            int advance = 0;
            for (int guard = 0; ; guard++)
            {
                if (guard > 0x1000) throw new InvalidDataException($"Map script at {slot.Word(0x50):x8} runs more than 0x1000 commands in a frame.");
                uint at = unchecked((uint)(slot.Word(0x50) + advance * 2)); slot.Word(0x50, unchecked((int)at));
                int opcode = (ushort)program.Half(at), a1 = program.Half(at + 2), b = program.Half(at + 4), c = program.Half(at + 6);
                advance = opcode switch
                {
                    0 => End(map),
                    1 => Wait(slot, a1),
                    2 => Taken(map.Message(a1, b), 4),
                    3 => Focus(map, a1, b, c),
                    4 => Keep(map, a1, b, c),
                    5 => Then(() => Emit(map, a1, map.ScriptPlace), 2),
                    6 => Then(() => map.Call(EmitterStop, a1), 2),
                    7 => Then(() => map.Call(EmitterRelease, a1), 2),
                    8 => Then(() => map.Call(MusicVolume, a1, b), 4),
                    9 => Then(() => map.Call(SoundStart, a1 & 0xffff), 2),
                    10 => Then(() => map.Call(SoundFade, a1 & 0xffff, b, c), 4),
                    11 => Then(() => { map.FadeBlend = a1; map.FadeStep = b; }, 4),
                    _ => throw new NotSupportedException($"Map script interpreter 80076b34: opcode {opcode} (operands {a1}, {b}, {c}) at {at:x8} is outside the opcode table 8009a3c0."),
                };
                if (advance == 0) return 1;
            }
            static int End(WorldMapCutscene map) { map.Enabled = 0; map.ExitCode = 0; return 0; }
            static int Wait(WorldMapTaskSlot slot, int frames)
            {
                if (slot.Frames == 0) { slot.Frames = (short)frames; return 0; }
                slot.Frames--; return slot.Frames < 1 ? 2 : 0;
            }
            static int Taken(bool _, int count) => count;
            static int Focus(WorldMapCutscene map, int x, int y, int z) { map.Focus[0] = x << 12; map.Focus[1] = y << 12; map.Focus[2] = z << 12; return 4; }
            static int Keep(WorldMapCutscene map, int x, int y, int z) { map.ScriptPlace = ((short)x, (short)y, (short)z); return 4; }
            static int Then(Action action, int count) { action(); return count; }
        }
    }

    /// <summary>80089514: an emitter group's live effects released (+4 cleared in the list [8009bdf4]); recorded with its group.</summary>
    public const uint EmitterRelease = 0x80089514;
    /// <summary>8003a89c: the music's volume (the handle [80062528], volume a1 over a2 frames); recorded with a1 and a2.</summary>
    public const uint MusicVolume = 0x8003a89c;
    /// <summary>80039850 opens the music sequence the set-up copied to 80062648 (its handle goes to 80062528).</summary>
    public const uint MusicOpen = 0x80039850;

    // ---- the sequencer, its camera and landmarks (set-up 8007ff70) ----

    /// <summary>
    /// The sequencer 8008032c / 80080370. Two tables of halfwords, steps 8009a698 and frames 8009a6ac, indexed by +0x50.
    /// Init: +0x50 = 0, phase = steps[0], +0x22 = frames[0]. Update (jump table 0x800701e0, 0x41 phases): 1 counts +0x22 down
    /// and below 0 takes phase steps[+0x50] and +0x22 frames[+0x50], +0x50 one on; 2 messages slot 3 with 1, 3 slot 2 with 2,
    /// 4 asks the fader to darken (0xd, blend 1, step 0x80), 5 to clear (0xc, blend 1, step 0x80) and messages slot 4 with 1,
    /// 6 slot 2 with 3, 7 darkens (blend 2, step 4), 8 starts sounds 0x16, 0x17 and 0x18; each of these returns to phase 1. 0x40
    /// ends the loop (exit code 0) at phase 0.
    /// </summary>
    public sealed class Sequencer : IWorldMapTask
    {
        public static readonly Sequencer Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "sequencer init", (0x8008033c, 0xac600050), (0x80080348, 0x9484a698), (0x80080350, 0xa4640020), (0x8008035c, 0x9422a6ac), (0x80080364, 0xa4620022));
            slot.Word(0x50, 0); slot.Phase = program.Half(0x8009a698); slot.Frames = program.Half(0x8009a6ac + slot.Word(0x50) * 2);
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "sequencer update", (0x80080394, 0x2c620041), (0x800803a8, 0x8c2201e0), (0x800803cc, 0x04410065), (0x800803e8, 0x9422a698), (0x80080400, 0x9423a6ac), (0x80080408, 0xae020050),
                (0x80080418, 0x0c025ddc), (0x8008042c, 0x0c025ddc), (0x80080440, 0x0c025ddc), (0x80080450, 0xac22cca4), (0x8008045c, 0xac22d3cc), (0x8008046c, 0x0c025ddc), (0x80080478, 0x0c025ddc),
                (0x80080488, 0xac22cca4), (0x80080494, 0xac22d3cc), (0x800804a4, 0x0c025ddc), (0x800804b8, 0x0c025ddc), (0x800804c8, 0xac22cca4), (0x800804d4, 0xac22d3cc), (0x800804f8, 0x0c00e798),
                (0x80080518, 0x0c00e798), (0x80080538, 0x0c00e798), (0x80080548, 0xa6020020), (0x80080550, 0xac20d554), (0x80080558, 0xac20d7cc), (0x8008055c, 0xa6000020));
            const uint none = 0x80080560;
            var targets = new uint[0x41]; Array.Fill(targets, none);
            targets[1] = 0x800803b8; targets[2] = 0x80080414; targets[3] = 0x80080428; targets[4] = 0x8008043c; targets[5] = 0x80080468; targets[6] = 0x800804a0; targets[7] = 0x800804b4; targets[8] = 0x800804e0; targets[0x40] = 0x8008054c;
            Table(program, "sequencer", 0x800701e0, targets);
            int I(long address) => Imm(program, address);
            switch (slot.Phase)
            {
                case 1:
                    slot.Frames--;
                    if (slot.Frames >= 0) break;
                    {
                        int step = slot.Word(0x50);
                        slot.Phase = program.Half(0x8009a698 + step * 2); slot.Frames = program.Half(0x8009a6ac + step * 2); slot.Word(0x50, step + 1);
                    }
                    break;
                case 2: map.Message(I(0x80080414), I(0x8008041c)); slot.Phase = 1; break;
                case 3: map.Message(I(0x80080428), I(0x80080430)); slot.Phase = 1; break;
                case 4: map.Message(0, I(0x80080444)); map.FadeBlend = I(0x80080448); map.FadeStep = I(0x80080454); slot.Phase = 1; break;
                case 5: map.Message(0, I(0x80080470)); map.Message(I(0x80080474), I(0x8008047c)); map.FadeBlend = I(0x80080480); map.FadeStep = I(0x8008048c); slot.Phase = 1; break;
                case 6: map.Message(I(0x800804a0), I(0x800804a8)); slot.Phase = 1; break;
                case 7: map.Message(0, I(0x800804bc)); map.FadeBlend = I(0x800804c0); map.FadeStep = I(0x800804cc); slot.Phase = 1; break;
                case 8:
                    map.Call(SoundStart, Unsigned(program, 0x800804fc, 0xd)); map.Call(SoundStart, Unsigned(program, 0x8008051c, 0xd)); map.Call(SoundStart, Unsigned(program, 0x8008053c, 0xd));
                    slot.Phase = 1; break;
                case 0x40: map.Enabled = 0; map.ExitCode = 0; slot.Phase = 0; break;
            }
            return 1;
        }
    }

    /// <summary>
    /// The rising camera 80080578 / 80080600. Init: draw form 0, +0x7c 0x1000, screen centre y 0x78, the target and the goal
    /// 8009d55c at the focus, and a message 1 to itself. Messages: 1 starts phase 1 with angles (0x10, 0x8e0, 0), +0x50 and
    /// the distance 0x800000, +0x54/+0x58 the pitch and +0x5c/+0x60 the yaw (&lt;&lt; 12); 2 phase 2 with +0x7c 0x8000; 3 phase 3
    /// with +0x7c 0x80000. The camera record (80096f18) for draw form 0. Phase 1: +0x50 falls 0x10000 a frame to 0x300000 and
    /// the distance closes a 32nd of the gap; +0x54 falls 0x4000 to -0x100000 and +0x58 closes a 16th (the pitch +0x58 &gt;&gt; 12);
    /// +0x5c falls 0x10000 to 0x2e0000 and +0x60 closes a 32nd (the yaw). Phase 3: +0x7c falls 0x4000 to 0x1000, then phase 0.
    /// Then the tremble.
    /// </summary>
    public sealed class RisingCamera : IWorldMapTask
    {
        public static readonly RisingCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "rising camera init", (0x8008058c, 0xac20d144), (0x80080594, 0xac62007c), (0x800805b8, 0xac22be0c), (0x800805c4, 0xac24be28), (0x800805cc, 0xac24d55c), (0x800805d4, 0xac25be2c),
                (0x800805dc, 0xac25d560), (0x800805e4, 0xac26be30), (0x800805ec, 0xac26d564), (0x800805f0, 0xa4620004), (0x800805fc, 0xa4600020));
            map.DrawForm = 0; slot.Word(0x7c, Imm(program, 0x80080584)); map.CentreY = Imm(program, 0x800805b0);
            for (int axis = 0; axis < 3; axis++) { map.Target[axis] = map.Focus[axis]; map.Position[axis] = map.Focus[axis]; }
            slot.Message = (short)Imm(program, 0x800805bc); slot.Phase = 0;
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "rising camera update", (0x80080668, 0xa6020020), (0x80080674, 0xa4820000), (0x80080684, 0xa422bd3a), (0x8008068c, 0xa420bd3c), (0x80080690, 0xae030050), (0x800806a0, 0xae020058),
                (0x800806a4, 0xae020054), (0x800806b4, 0xac23d3f0), (0x800806bc, 0xae020060), (0x800806c4, 0xae02005c), (0x800806e4, 0xae02007c), (0x8008071c, 0x0c025bc6),
                (0x80080768, 0x0062182a), (0x80080778, 0xae020050), (0x80080794, 0x00021143), (0x800807a0, 0xac22d3f0), (0x800807b4, 0x0043102a), (0x800807c0, 0xae030054), (0x800807d8, 0x00021103),
                (0x800807e0, 0xae020058), (0x800807ec, 0xa422bd38), (0x80080800, 0x0062182a), (0x80080810, 0xae02005c), (0x80080828, 0x00021143), (0x80080830, 0xae020060), (0x8008083c, 0xa422bd3a),
                (0x80080854, 0xae02007c), (0x80080858, 0x28421000), (0x80080864, 0xae02007c), (0x80080868, 0xa6000020), (0x8008086c, 0x0c00fe8e));
            switch (slot.Message)
            {
                case 1:
                    slot.Phase = 1; slot.Message = 0;
                    map.Pitch = (short)Imm(program, 0x8008066c); map.Yaw = (short)Imm(program, 0x80080678); map.Roll = 0;
                    slot.Word(0x50, Lui(program, 0x8008067c));
                    slot.Word(0x58, map.Pitch << 12); slot.Word(0x54, map.Pitch << 12);
                    map.Distance = Lui(program, 0x8008067c);
                    slot.Word(0x60, map.Yaw << 12); slot.Word(0x5c, map.Yaw << 12);
                    break;
                case 2: slot.Phase = 2; slot.Message = 0; slot.Word(0x7c, Unsigned(program, 0x800806d4, 0xd)); break;
                case 3: slot.Phase = 3; slot.Message = 0; slot.Word(0x7c, Lui(program, 0x800806dc)); break;
            }
            LookIfAngles(map);
            if (slot.Phase == 1)
            {
                int fall = Lui(program, 0x80080760);
                slot.Word(0x50, slot.Word(0x50) + fall);
                if (!((Lui(program, 0x80080754) | Unsigned(program, 0x80080758, 0xd)) < slot.Word(0x50))) slot.Word(0x50, Lui(program, 0x80080774));
                int gap = slot.Word(0x50) - map.Distance;
                if (gap != 0) map.Distance += gap >> 5;
                slot.Word(0x54, slot.Word(0x54) + Imm(program, 0x800807ac));
                if (slot.Word(0x54) < Lui(program, 0x800807a8)) slot.Word(0x54, Lui(program, 0x800807a8));
                gap = slot.Word(0x54) - slot.Word(0x58);
                if (gap != 0) { slot.Word(0x58, slot.Word(0x58) + (gap >> 4)); map.Pitch = (short)(slot.Word(0x58) >> 12); }
                slot.Word(0x5c, slot.Word(0x5c) + fall);
                if (!((Lui(program, 0x800807f0) | Unsigned(program, 0x800807f8, 0xd)) < slot.Word(0x5c))) slot.Word(0x5c, Lui(program, 0x8008080c));
                gap = slot.Word(0x5c) - slot.Word(0x60);
                if (gap != 0) { slot.Word(0x60, slot.Word(0x60) + (gap >> 5)); map.Yaw = (short)(slot.Word(0x60) >> 12); }
            }
            else if (slot.Phase == 3)
            {
                slot.Word(0x7c, slot.Word(0x7c) + Imm(program, 0x80080850));
                if (slot.Word(0x7c) < 0x1000) { slot.Word(0x7c, 0x1000); slot.Phase = 0; }
            }
            Tremble(map, slot);
            return 1;
        }
    }

    /// <summary>The burst 80080900 / 80080944: init keeps the focus at +0x28..+0x30; message 1 (taken) starts emitter groups
    /// 0x28, 0x29 and 0x2a at that place.</summary>
    public sealed class Burst : IWorldMapTask
    {
        public static readonly Burst Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "burst init", (0x80080918, 0xac620028), (0x80080928, 0xac62002c), (0x80080938, 0xac620030));
            for (int axis = 0; axis < 3; axis++) slot.Word(0x28 + axis * 4, map.Focus[axis]);
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "burst update", (0x80080964, 0x1462001d), (0x80080974, 0xa4c00004), (0x800809ac, 0x0c022458), (0x800809c0, 0x0c022458), (0x800809d4, 0x0c022458));
            if (slot.Message != 1) return 1;
            slot.Message = 0; var at = Units(slot);
            Emit(map, Imm(program, 0x80080968), at); Emit(map, Imm(program, 0x800809b4), at); Emit(map, Imm(program, 0x800809c8), at);
            return 1;
        }
    }

    /// <summary>
    /// The halo 80080a28 / 80080ac4 on landmark instances 0 and 1. Init: place +0x28 the focus x, +0x2c -0x80000, +0x30 the
    /// focus z; +0x50 0, +0x54 -0x800, +0x58 0x80; 8007a06c makes both models' polygons semi-transparent; the task
    /// ends (3) until a message runs it. Update: a message 1 is taken; both instances stand at the place; instance 0's rotation
    /// is the base matrix 8009a180 scaled by (+0x50, 0x1000, +0x50), instance 1's by (+0x54, 0x1000, +0x54) (ScaleMatrix
    /// 80049dcc); +0x50 and +0x54 grow 0x180 up to 0x7fff; 800809ec writes +0x58 into both models' packet colours of the draw buffer;
    /// +0x58 falls by 4 and below 0 the task ends at 0.
    /// </summary>
    public sealed class Halo : IWorldMapTask
    {
        public static readonly Halo Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "halo init", (0x80080a54, 0xac430028), (0x80080a60, 0xac43002c), (0x80080a70, 0xac430054), (0x80080a78, 0xac400050), (0x80080a7c, 0xac430058), (0x80080a80, 0xac450030),
                (0x80080a90, 0x0c01e81b), (0x80080aa4, 0x0c01e81b), (0x80080aac, 0x24020003));
            slot.Word(0x28, map.Focus[0]); slot.Word(0x2c, Lui(program, 0x80080a58)); slot.Word(0x54, Imm(program, 0x80080a6c)); slot.Word(0x50, 0);
            slot.Word(0x58, Imm(program, 0x80080a74)); slot.Word(0x30, map.Focus[2]);
            map.Instances[0].Packets.Glow(); map.Instances[1].Packets.Glow();                          // 80080a90, 80080aa4
            return 3;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "halo update", (0x80080af8, 0x14620002), (0x80080b00, 0xa6000004), (0x80080b10, 0xae22005c), (0x80080b14, 0xae220008), (0x80080b44, 0x24c6a180), (0x80080b98, 0xae220020),
                (0x80080c04, 0x0c012773), (0x80080c14, 0x0c012773), (0x80080c24, 0x24420180), (0x80080c44, 0x24420180), (0x80080c20, 0x24037fff), (0x80080cc8, 0x2442fffc), (0x80080cdc, 0xae000058),
                (0x80080ce0, 0x24020003));
            if (slot.Message == 1) slot.Message = 0;
            foreach (int index in new[] { 0, 1 })
            {
                var part = map.Instances[index];
                part.X = slot.Word(0x28) >> 12; part.Y = slot.Word(0x2c) >> 12; part.Z = slot.Word(0x30) >> 12; part.Moved = true;
            }
            var inner = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref inner, slot.Word(0x50), 0x1000, slot.Word(0x50));
            var outer = map.BaseMatrix(); BattlingMath.ScaleMatrix(ref outer, slot.Word(0x54), 0x1000, slot.Word(0x54));
            map.Instances[0].Rotation = inner; map.Instances[0].Turned = true;
            map.Instances[1].Rotation = outer; map.Instances[1].Turned = true;
            slot.Word(0x50, Math.Min(slot.Word(0x50) + 0x180, 0x7fff));
            slot.Word(0x54, Math.Min(slot.Word(0x54) + 0x180, 0x7fff));
            foreach (int index in new[] { 0, 1 }) map.Instances[index].Packets.Tint(map.DrawBuffer, 0x28, slot.Word(0x58), slot.Word(0x58), slot.Word(0x58));   // 80080c88, 80080cb8
            slot.Word(0x58, slot.Word(0x58) - 4);
            if (slot.Word(0x58) >= 0) return 1;
            slot.Word(0x58, 0); return 3;
        }
    }

    // ---- the tour (set-up 80082324) ----

    /// <summary>
    /// The touring camera 800827ec / 800828dc. Init: +0x7c 0x1000; the place +0x28..+0x30, the target and the goal 8009d55c at
    /// the focus; phase and message cleared; distance and +0x5c 0x500000; angles (-0x220, 0, 0) with their words; draw form 0;
    /// screen centre y 0x78. Messages 1..12 (table 0x8007041c) take a view, a goal or a phase: 1 phase 1 with the wanted angles
    /// at the drawn ones; 2, 6, 8, 10, 11 set a view (distance, pitch, yaw) and phase 0, 5, 7, 9, 10, with 4, 6, 8, 10, 11
    /// also cutting the place and the goal (4 only the goal); 3, 5, 7, 9, 12 take phases 2, 4, 6, 8, 11. Then the camera record
    /// (80096f18, draw form 0), the phase (table 0x8007044c) approaching the wanted words (800771d8) and the goal, and the easing
    /// (80076da4, 80076f54, 80076fa8) and the tremble.
    /// </summary>
    public sealed class TourCamera : IWorldMapTask
    {
        public static readonly TourCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "tour camera init", (0x80082800, 0xac62007c), (0x80082810, 0xac22be28), (0x80082818, 0xac22d55c), (0x8008281c, 0xac620028), (0x80082868, 0xac65005c), (0x80082870, 0xa422bd38),
                (0x80082888, 0xac620050), (0x8008288c, 0xac620038), (0x8008289c, 0xac20d144), (0x800828a4, 0xac25d3f0), (0x800828c4, 0xac22be0c), (0x800828d8, 0xac640040));
            slot.Word(0x7c, Imm(program, 0x800827f8));
            for (int axis = 0; axis < 3; axis++) { map.Target[axis] = map.Focus[axis]; map.Position[axis] = map.Focus[axis]; slot.Word(0x28 + axis * 4, map.Focus[axis]); }
            slot.Phase = 0; slot.Message = 0;
            slot.Word(0x5c, Lui(program, 0x80082844));
            map.Pitch = (short)Imm(program, 0x8008285c); map.Yaw = 0; map.Roll = 0;
            slot.Word(0x50, Lui(program, 0x80082874)); slot.Word(0x38, slot.Word(0x50));
            map.DrawForm = 0; map.Distance = Lui(program, 0x80082844);
            slot.Word(0x54, map.Yaw << 12); slot.Word(0x3c, map.Yaw << 12);
            map.CentreY = Imm(program, 0x800828bc);
            slot.Word(0x58, map.Roll << 12); slot.Word(0x40, map.Roll << 12);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            ExpectDirecting(program);
            Expect(program, "tour camera update", (0x80082914, 0x2c62000c), (0x8008292c, 0x8c22041c), (0x80082cd4, 0x0c025bc6), (0x80082ce4, 0x2c62000c), (0x80082cf8, 0x8c22044c),
                (0x80082eac, 0x0c01db69), (0x80082eb8, 0x0c01dbd5), (0x80082ec4, 0x0c01dbea), (0x80082ecc, 0x0c00fe8e), (0x80082ea0, 0x0c024cd5),
                (0x80082a08, 0xac25d55c), (0x80082a10, 0xac24d560), (0x80082a18, 0xac23d564), (0x80082abc, 0xac25d55c), (0x80082ac0, 0xae250028), (0x80082c70, 0xac25d55c), (0x80082c74, 0xae250028),
                (0x80082c7c, 0xac26d560), (0x80082c80, 0xae26002c), (0x80082c88, 0xac23d564), (0x80082c90, 0xae230030), (0x80082c98, 0xa6200004), (0x80082c9c, 0xa6220020));
            Table(program, "tour camera message", 0x8007041c, 0x8008293c, 0x80082964, 0x800829d8, 0x800829e0, 0x80082a24, 0x80082a2c, 0x80082ad4, 0x80082adc, 0x80082b3c, 0x80082b44, 0x80082be4, 0x80082c94);
            Table(program, "tour camera phase", 0x8007044c, 0x80082ea8, 0x80082d08, 0x80082d28, 0x80082d5c, 0x80082d9c, 0x80082ea8, 0x80082dc4, 0x80082ea8, 0x80082dd4, 0x80082ea8, 0x80082ea8, 0x80082e04);
            int L(long address) => Lui(program, address);
            int P(long upper, long lower) => Pair(program, upper, lower);
            void Phase(int phase) { slot.Message = 0; slot.Phase = (short)phase; }
            void View(long distance, long pitch, long yaw, long pitchWord) => SetView(map, slot, L(distance), Imm(program, pitch), Imm(program, yaw), L(pitchWord));
            void Cut(int x, int y, int z, bool place)
            {
                map.Position[0] = x; map.Position[1] = y; map.Position[2] = z;
                if (place) { slot.Word(0x28, x); slot.Word(0x2c, y); slot.Word(0x30, z); }
            }
            switch (slot.Message)
            {
                case 1: Phase(1); slot.Word(0x50, slot.Word(0x38)); slot.Word(0x54, slot.Word(0x3c)); slot.Word(0x58, slot.Word(0x40)); break;
                case 2: Phase(0); View(0x80082964, 0x80082968, 0x80082980, 0x8008298c); break;
                case 3: Phase(Imm(program, 0x800829dc)); break;
                case 4: Phase(3); Cut(P(0x800829e0, 0x800829e4), P(0x800829e8, 0x800829ec), P(0x800829f0, 0x800829f4), false); break;
                case 5: Phase(Imm(program, 0x80082a28)); break;
                case 6:
                    Phase(5); slot.Word(0x7c, Imm(program, 0x80082a3c)); View(0x80082a40, 0x80082a48, 0x80082a5c, 0x80082a68);
                    Cut(P(0x80082a2c, 0x80082a30), L(0x80082ab4), P(0x80082a84, 0x80082a9c), true); break;
                case 7: Phase(Imm(program, 0x80082ad8)); break;
                case 8: Phase(7); View(0x80082af0, 0x80082af8, 0x80082b0c, 0x80082b18); Cut(P(0x80082adc, 0x80082ae0), P(0x80082ae4, 0x80082ae8), P(0x80082b38, 0x80082c54), true); break;
                case 9: Phase(Imm(program, 0x80082b40)); break;
                case 10: Phase(9); View(0x80082b50, 0x80082b58, 0x80082b6c, 0x80082b78); Cut(P(0x80082b44, 0x80082b48), L(0x80082bc4), P(0x80082b94, 0x80082bac), true); break;
                case 11: Phase(10); View(0x80082bf8, 0x80082c00, 0x80082c14, 0x80082c20); Cut(P(0x80082be4, 0x80082be8), P(0x80082bec, 0x80082bf0), P(0x80082c3c, 0x80082c54), true); break;
                case 12: Phase(Imm(program, 0x80082c94)); break;
            }
            LookIfAngles(map);
            int A(int offset, int target, int step) { int value = Approach(slot.Word(offset), target, step); slot.Word(offset, value); return value; }
            switch (slot.Phase)
            {
                case 1: A(0x50, L(0x80082d08), Imm(program, 0x80082d14)); A(0x54, L(0x80082d18), L(0x80082d24)); break;
                case 2: A(0x50, L(0x80082d28), L(0x80082d34)); A(0x54, L(0x80082d38), L(0x80082d40)); A(0x5c, L(0x80082d4c), L(0x80082d58)); break;
                case 3: A(0x50, L(0x80082d5c), L(0x80082d68)); A(0x54, L(0x80082d6c), L(0x80082d74)); A(0x5c, L(0x80082d80), L(0x80082d88)); break;
                case 4:
                    slot.Word(0x7c, slot.Word(0x7c) + Imm(program, 0x80082da4));
                    if (Unsigned(program, 0x80082da0, 0xd) < slot.Word(0x7c)) { slot.Word(0x7c, Unsigned(program, 0x80082da0, 0xd)); slot.Phase = 0; }
                    break;
                case 6: A(0x54, L(0x80082dc4), Imm(program, 0x80082dd0)); break;
                case 8: A(0x50, L(0x80082dd4), Imm(program, 0x80082de0)); A(0x54, L(0x80082de4), Unsigned(program, 0x80082dec, 0xd)); break;
                case 11:
                    A(0x50, L(0x80082e04), Imm(program, 0x80082e10)); A(0x54, L(0x80082e14), Imm(program, 0x80082e1c)); A(0x5c, L(0x80082e28), Imm(program, 0x80082e30));
                    map.Position[0] = Approach(map.Position[0], P(0x80082e3c, 0x80082e40), Imm(program, 0x80082e58));
                    map.Position[1] = Approach(map.Position[1], P(0x80082e5c, 0x80082e60), Imm(program, 0x80082e6c));
                    map.Position[2] = Approach(map.Position[2], P(0x80082e78, 0x80082e7c), Imm(program, 0x80082e94));
                    WrapGoal(map);
                    break;
            }
            Ease(map, slot); EaseDistance(map, slot); Follow(map, slot); Tremble(map, slot);
            return 1;
        }
    }

    /// <summary>80093354 on the goal 8009d55c: x and z kept inside the map.</summary>
    private static void WrapGoal(WorldMapCutscene map)
    {
        WorldMapMover.Wrap(ref map.Position[0], ref map.Position[2], map.Package);
    }

    /// <summary>
    /// The lights 80083214 / 80083264 (one task per slot from 3: landmark instance 78 + slot). Init: 80083108 makes the model's
    /// polygons semi-transparent (abr 3). Update (messages by table 0x8007047c): 1, 2 and 4 take the slot's record of 14
    /// halfwords (slot - 3) from tables 8009aabc, 8009ab48 and 8009abd4 (the instance's place, then +0x50..+0x78) and phase
    /// 1; 3 phase 0. In phase 1 (80082f64) the instance turns (RotMatrix 8003f738 of (0, +0x68, 0)) scaled by (+0x70 &amp; 0x7fff,
    /// 0x1000, sin(+0x6c) * 6) (ScaleMatrix 80049dcc); +0x50 and +0x54 move by +0x5c and +0x60, bouncing between 0x40..0xff and
    /// 0x80..0xff; +0x6c turns by 8 (12 bits) and +0x70 grows by +0x74. 800831d8 writes the colours into the model's packets
    /// (draw only).
    /// </summary>
    public sealed class Lights : IWorldMapTask
    {
        public static readonly Lights Instance = new();
        private static int Index(WorldMapCutscene map, WorldMapTaskSlot slot) => SlotOf(map, slot);
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "lights init", (0x80083234, 0x24421998), (0x8008324c, 0x0c020c42), (0x80083258, 0x24020001), (0x80083250, 0x24070003));
            map.Instances[0x1998 / 0x54 + Index(map, slot)].Packets.Light(3);                          // 8008324c (abr 3)
            return 1;
        }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "lights update", (0x80083268, 0x2485fffd), (0x800832a4, 0x24421a94), (0x800832b0, 0x2c820005), (0x800832c4, 0x8c22047c), (0x80083478, 0x0c020bd9),
                (0x800832f8, 0x8424aabc), (0x80083380, 0x8424ab48), (0x80083414, 0x8424abd4), (0x800833e4, 0xa6000004), (0x800833ec, 0xa6000020),
                (0x80082fb8, 0xae430004), (0x80082fbc, 0x30427fff), (0x80082fc8, 0x0c00fe2c), (0x80082fe4, 0x0c00fdce), (0x80082ff0, 0x0c012773), (0x80083008, 0xae620020),
                (0x80083060, 0x28820100), (0x80083068, 0x28820040), (0x80083074, 0x240300ff), (0x8008307c, 0x24030040), (0x80083098, 0x28620100), (0x800830a0, 0x28620080), (0x800830b4, 0x24030080),
                (0x800830d4, 0x24420008), (0x800830d8, 0x30420fff));
            Table(program, "lights message", 0x8007047c, 0x80083470, 0x800832d4, 0x8008335c, 0x800833e4, 0x800833f0);
            int record = Index(map, slot) - 3;
            var instance = map.Instances[(0x1a94 + record * 0x54) / 0x54];
            void Take(long table)
            {
                slot.Phase = 1; slot.Message = 0;
                long at = table + record * 28;
                instance.X = program.Half(at); instance.Y = program.Half(at + 2); instance.Z = program.Half(at + 4); instance.Moved = true;
                for (int half = 3; half < 14; half++) slot.Word(0x50 + (half - 3) * 4, program.Half(at + half * 2));
            }
            switch (slot.Message)
            {
                case 1: Take(0x8009aabc); break;
                case 2: Take(0x8009ab48); break;
                case 3: slot.Message = 0; slot.Phase = 0; break;
                case 4: Take(0x8009abd4); break;
            }
            if (slot.Phase == 1)
            {
                var turn = new BattlingMatrix(); BattlingMath.RotMatrix(0, (short)slot.Word(0x68), 0, ref turn);
                BattlingMath.ScaleMatrix(ref turn, slot.Word(0x70) & 0x7fff, 0x1000, BattlingMath.Sin(slot.Word(0x6c)) * 6);
                instance.Rotation = turn; instance.Turned = true;
                slot.Word(0x50, slot.Word(0x50) + slot.Word(0x5c));
                slot.Word(0x54, slot.Word(0x54) + slot.Word(0x60));
                int red = slot.Word(0x50);
                if (red >= 0x100) { slot.Word(0x50, 0xff); slot.Word(0x5c, -slot.Word(0x5c)); }
                else if (red < 0x40) { slot.Word(0x50, 0x40); slot.Word(0x5c, -slot.Word(0x5c)); }
                int green = slot.Word(0x54);
                if (green >= 0x100) { slot.Word(0x54, 0xff); slot.Word(0x60, -slot.Word(0x60)); }
                else if (green < 0x80) { slot.Word(0x54, 0x80); slot.Word(0x60, -slot.Word(0x60)); }
                slot.Word(0x6c, (slot.Word(0x6c) + 8) & 0xfff);
                slot.Word(0x70, slot.Word(0x70) + slot.Word(0x74));
            }
            instance.Packets.Tint(map.DrawBuffer, 0x20, slot.Word(0x50), slot.Word(0x54), slot.Word(0x58));   // 800834ac
            return 1;
        }
    }

    /// <summary>The window restart 800834d0 / 800834d8: a message 1 (taken) restarts the terrain window at the focus (80097d64,
    /// then 80097bc0: <see cref="StartWindow"/>) and waits for its chunks (800967e4 / 80096668).</summary>
    public sealed class WindowRestart : IWorldMapTask
    {
        public static readonly WindowRestart Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot) { Expect(map.Program, "window restart init", (0x800834d0, 0x03e00008), (0x800834d4, 0x24020001)); return 1; }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            Expect(map.Program, "window restart", (0x800834f8, 0x14620014), (0x80083500, 0xa4800004), (0x80083514, 0x0c025f59), (0x80083520, 0x2484c5ac), (0x80083524, 0x0c025ef0));
            if (slot.Message != 1) return 1;
            slot.Message = 0; StartWindow(map);
            return 1;
        }
    }

    // ---- the column (set-up 8008355c) ----

    /// <summary>
    /// The column's camera 8008390c / 80083a00: the touring camera's shape with its own views. Init: +0x7c 0x1000; place,
    /// target and goal at the focus; distance and +0x5c 0x960000; angles (-0x20, 0x400, 0); draw form 0; centre y 0x78.
    /// Messages 1..6 (table 0x80070490) set a view and phase 1..6, some moving the target, the goal and the place (and the
    /// terrain window with them). Phases (table 0x800704a8): 1 approaches the pitch word to -0x400000 and the yaw word to 0 by
    /// -0x8000 and +0x5c to 0x380000 by -0xd000; 5 the pitch word to 0x200000 by 0x2000. Then the easing and the tremble.
    /// </summary>
    public sealed class ColumnCamera : IWorldMapTask
    {
        public static readonly ColumnCamera Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "column camera init", (0x80083920, 0xac62007c), (0x80083930, 0xac22be28), (0x80083938, 0xac22d55c), (0x8008393c, 0xac620028), (0x80083988, 0xac65005c), (0x80083990, 0xa422bd38),
                (0x8008399c, 0xa422bd3a), (0x800839ac, 0xac620050), (0x800839b0, 0xac620038), (0x800839c0, 0xac20d144), (0x800839c8, 0xac25d3f0), (0x800839e8, 0xac22be0c), (0x800839fc, 0xac640040));
            slot.Word(0x7c, Imm(program, 0x80083918));
            for (int axis = 0; axis < 3; axis++) { map.Target[axis] = map.Focus[axis]; map.Position[axis] = map.Focus[axis]; slot.Word(0x28 + axis * 4, map.Focus[axis]); }
            slot.Phase = 0; slot.Message = 0;
            SetView(map, slot, Lui(program, 0x80083964), Imm(program, 0x8008397c), Imm(program, 0x80083994), Lui(program, 0x800839a0));
            map.DrawForm = 0; map.CentreY = Imm(program, 0x800839e0);
            return 1;
        }

        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            ExpectDirecting(program);
            Expect(program, "column camera update", (0x80083a34, 0x2c620006), (0x80083a4c, 0x8c220490), (0x80083ea0, 0x0c025bc6), (0x80083eb0, 0x2c620007), (0x80083ec4, 0x8c2204a8),
                (0x80083f30, 0x0c01db69), (0x80083f3c, 0x0c01dbd5), (0x80083f48, 0x0c01dbea), (0x80083f50, 0x0c00fe8e),
                (0x80083b50, 0xac22be2c), (0x80083b58, 0xac22d560), (0x80083b60, 0xae02002c), (0x80083be4, 0xac23be28), (0x80083bec, 0xac23d55c), (0x80083bf0, 0xae030028), (0x80083c0c, 0xaca20000),
                (0x80083c94, 0xac22be28), (0x80083cb4, 0xac22d564), (0x80083cc4, 0xac22be2c), (0x80083ce0, 0x24420100), (0x80083ce4, 0x2463ff00), (0x80083d78, 0xac22be2c), (0x80083d90, 0xac22be30),
                (0x80083db0, 0x24420180), (0x80083e30, 0xac22be2c), (0x80083e48, 0xac22be30), (0x80083e64, 0x2442ff00), (0x80083e68, 0xac620000));
            Table(program, "column camera message", 0x80070490, 0x80083a5c, 0x80083ad4, 0x80083b64, 0x80083c10, 0x80083cfc, 0x80083db4);
            Table(program, "column camera phase", 0x800704a8, 0x80083f2c, 0x80083ed4, 0x80083f2c, 0x80083f2c, 0x80083f2c, 0x80083f18, 0x80083f2c);
            int L(long address) => Lui(program, address);
            void Begin(int phase, long distance, long pitch, long yaw, long pitchWord)
            {
                slot.Phase = (short)phase; slot.Message = 0;
                SetView(map, slot, L(distance), Imm(program, pitch), Imm(program, yaw), L(pitchWord));
            }
            void Move(int axis, int value) { map.Target[axis] = value; map.Position[axis] = value; slot.Word(0x28 + axis * 4, value); }
            switch (slot.Message)
            {
                case 1: Begin(1, 0x80083a60, 0x80083a68, 0x80083a7c, 0x80083a88); break;
                case 2: Begin(2, 0x80083ad8, 0x80083ae0, 0x80083af4, 0x80083b00); Move(1, L(0x80083b48)); break;
                case 3:
                    Begin(3, 0x80083b68, 0x80083b70, 0x80083b84, 0x80083b90);
                    Move(0, L(0x80083bb4)); map.Window[0] = map.Window[0] + L(0x80083bb4) - map.Focus[0];
                    break;
                case 4:
                    Begin(4, 0x80083c14, 0x80083c1c, 0x80083c30, 0x80083c3c);
                    Move(0, L(0x80083c8c)); Move(2, L(0x80083ca4)); Move(1, L(0x80083cbc));
                    map.Window[0] += Imm(program, 0x80083ce0); map.Window[2] += Imm(program, 0x80083ce4);
                    break;
                case 5:
                    Begin(5, 0x80083d00, 0x80083d08, 0x80083d1c, 0x80083d28);
                    Move(1, L(0x80083d70)); Move(2, L(0x80083d88)); map.Window[2] += Imm(program, 0x80083db0);
                    break;
                case 6:
                    Begin(6, 0x80083db8, 0x80083dc0, 0x80083dd4, 0x80083de0);
                    Move(1, L(0x80083e28)); Move(2, L(0x80083e40)); map.Window[2] += Imm(program, 0x80083e64);
                    break;
            }
            LookIfAngles(map);
            int A(int offset, int target, int step) { int value = Approach(slot.Word(offset), target, step); slot.Word(offset, value); return value; }
            switch (slot.Phase)
            {
                case 1: A(0x50, L(0x80083ed4), Imm(program, 0x80083ee0)); A(0x54, 0, Imm(program, 0x80083eec)); A(0x5c, L(0x80083ef8), Pair(program, 0x80083efc, 0x80083f04)); break;
                case 5: A(0x50, L(0x80083f18), Imm(program, 0x80083f24)); break;
            }
            Ease(map, slot); EaseDistance(map, slot); Follow(map, slot); Tremble(map, slot);
            return 1;
        }
    }

    /// <summary>
    /// The column 80083fe4 / 80084068 on landmark instances 7 and 8. Init: place (0x1800000, 0x80000, 0x1a00000), phase 0, both
    /// instances hidden and standing at the place. Messages: 1 shows both and takes phase 1; 2 phase 2 stopping emitter groups
    /// 3, 5, 6, 7, 0xa; 3 phase 3 stopping 7, 8, 9; 4 phase 4 stopping 5, 6, 7, 0xa, 0xb, 0xc. Phases (table 0x800704c8) rise
    /// (+0x2c approaches -0x180000 by -0x400) and start groups at the place: 1 3, 5, 6, 7, 0xa; 2 7, 8, 9; 3 5, 6, 7, 0xa, 0xb,
    /// 0xc; 4 0xd and 0xe (0xe at ground height 0). Both instances stand at the place every frame.
    /// </summary>
    public sealed class Column : IWorldMapTask
    {
        public static readonly Column Instance = new();
        public short Init(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            Expect(program, "column init", (0x80084000, 0xaca20028), (0x80084008, 0xaca2002c), (0x80084010, 0xaca20030), (0x80084018, 0xa4a00020), (0x8008401c, 0xa46202a0), (0x80084020, 0xa462024c));
            slot.Word(0x28, Lui(program, 0x80083fe8)); slot.Word(0x2c, Lui(program, 0x80084004)); slot.Word(0x30, Lui(program, 0x8008400c)); slot.Phase = 0;
            foreach (int index in new[] { 8, 7 }) { var part = map.Instances[index]; part.Hidden = 1; Stand(part, slot); }
            return 1;
        }
        private static void Stand(WorldMapLandmarkInstance part, WorldMapTaskSlot slot) { part.X = slot.Word(0x28) >> 12; part.Y = slot.Word(0x2c) >> 12; part.Z = slot.Word(0x30) >> 12; part.Moved = true; }
        public short Update(WorldMapCutscene map, WorldMapTaskSlot slot)
        {
            var program = map.Program;
            // The four rises share the approach (-0x180000 by -0x400): 800841b8/800841c4, 80084244/80084250, 800842b0/800842bc, 8008434c/80084358.
            foreach (var (target, step) in new[] { (0x80084244L, 0x80084250L), (0x800842b0L, 0x800842bcL), (0x8008434cL, 0x80084358L) })
                if (program.Code(target) != program.Code(0x800841b8) || program.Code(step) != program.Code(0x800841c4)) throw new InvalidDataException($"Unverified column rise at {target:x8}.");
            Expect(program, "column update", (0x800840ec, 0xa4a002a0), (0x800840f4, 0xa4a0024c), (0x80084104, 0x0c022532), (0x80084194, 0x2c620005), (0x800841a8, 0x8c2204c8), (0x800843a4, 0xa64000a2),
                (0x800843a8, 0x0c022458), (0x800843bc, 0xae62005c), (0x800843c0, 0xae620008));
            Table(program, "column phase", 0x800704c8, 0x800843b0, 0x800841b8, 0x80084244, 0x800842b0, 0x8008434c);
            int I(long address) => Imm(program, address);
            void Stop(params long[] groups) { foreach (long group in groups) map.Call(EmitterStop, I(group)); }
            switch (slot.Message)
            {
                case 1: slot.Message = 0; slot.Phase = 1; map.Instances[8].Hidden = 0; map.Instances[7].Hidden = 0; break;
                case 2: slot.Message = 0; slot.Phase = 2; Stop(0x800840f8, 0x80084110, 0x80084118, 0x80084120, 0x80084128); break;
                case 3: slot.Message = 0; slot.Phase = 3; Stop(0x8008412c, 0x80084144, 0x8008414c); break;
                case 4: slot.Message = 0; slot.Phase = 4; Stop(0x800840d8, 0x80084164, 0x8008416c, 0x80084174, 0x8008417c, 0x80084180); break;
            }
            void Rise(params long[] groups)
            {
                slot.Word(0x2c, Approach(slot.Word(0x2c), Lui(program, 0x800841b8), I(0x800841c4)));
                var at = Units(slot);
                foreach (long group in groups) Emit(map, I(group), at);
            }
            switch (slot.Phase)
            {
                case 1: Rise(0x800841c8, 0x80084204, 0x80084214, 0x80084224, 0x80084234); break;
                case 2: Rise(0x80084254, 0x80084290, 0x800842a0); break;
                case 3: Rise(0x800842c0, 0x800842fc, 0x8008430c, 0x8008431c, 0x8008432c, 0x8008433c); break;
                case 4: { Rise(0x8008435c); var at = Units(slot); Emit(map, I(0x80084398), (at.X, 0, at.Z)); break; }
            }
            Stand(map.Instances[7], slot); Stand(map.Instances[8], slot);
            return 1;
        }
    }
}
