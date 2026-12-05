// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using Xeno.Battling;
using Xeno.Field;
using Xeno.Disc;

namespace Xeno.Battle;

/// <summary>
/// The Gears' GPU packets (<see cref="GearPackets"/>): built at each set-up (8009ec4c -> 8002c8cc) and rewritten by the Gear
/// draw every frame (800a9a50's loop 800a9e70 -> 8009f844 -> 8002c700), into the set-up's heap blocks
/// (<see cref="GearSetupHeap.Packets"/>), so a retail read past a skeleton finds the bytes retail finds there.
/// </summary>
public sealed partial class BattleGears
{
    /// <summary>The kernel state and the GTE the model routines share in the battle.</summary>
    public readonly GearPacketKernel PacketKernel = new();
    /// <summary>800c3b7c: the back colour pulse's angle (0 at 800a8b48, 800a8b0c; 80h more each 800a9a50).</summary>
    private short _pulseAngle;
    /// <summary>800c3b80: the pulse, (rcos(800c3b7c) + 1000h) &gt;&gt; 5, 0..100h (800a9b68..800a9b9c).</summary>
    public short Pulse { get; private set; }
    /// <summary>sp+20..22 of 800a9a50: the pulsing back colour, 800aa514(800c3b80, 20h, the arena's +474..+476).</summary>
    private readonly byte[] _pulseBack = new byte[3];
    /// <summary>800c3d14 (800bcd98's mask, <see cref="Xeno.Combat.BattleEncounter.MarkerMask"/>): the slots that draw with the pulsing
    /// back colour.</summary>
    public int BackMask => _encounter.MarkerMask;

    /// <summary>800a9a50's first steps (800a9b00..800a9bf4): 800c3b7c += 80h, 800c3b80 = (rcos + 1000h) &gt;&gt; 5 (8003f8cc), and
    /// the pulsing back colour bytes 800aa514(800c3b80, 20h, the arena's +474 / +475 / +476).</summary>
    private void StepPulse()
    {
        _pulseAngle = unchecked((short)(_pulseAngle + 0x80));
        Pulse = PulseOf(_pulseAngle);
        for (int i = 0; i < 3; i++) _pulseBack[i] = PulseColour(Pulse, 0x20, _arena[0x474 + i]);
    }

    /// <summary>A battle's Gears made after <paramref name="frames"/> battle frames (a first boarding): 800c3b7c is where
    /// those frames' 800a9a50 left it (80h each from 0), the colour of the last one's.</summary>
    public void StartPulse(int frames)
    {
        if (frames <= 0) return;
        _pulseAngle = unchecked((short)((frames - 1) * 0x80));
        StepPulse();
    }

    /// <summary>800a9b68..800a9b9c: (rcos(angle) + 1000h) &gt;&gt; 5 (rounded toward zero), as s16.</summary>
    public static short PulseOf(short angle)
    {
        int v = BattlingMath.Cos(angle) + 0x1000;
        return unchecked((short)((v < 0 ? v + 0x1f : v) >> 5));
    }

    /// <summary>800aa514(pulse, amplitude, base): base + (amplitude * pulse) / 100h (s16 operands, the product rounded toward
    /// zero), ffh when the s16 sum is 100h or more; the low byte.</summary>
    public static byte PulseColour(int pulse, int amplitude, int baseColour)
    {
        int product = (short)amplitude * (short)pulse;
        int sum = baseColour + ((product < 0 ? product + 0xff : product) >> 8);
        return (byte)((short)sum >= 0x100 ? 0xff : sum);
    }

    /// <summary>The back colour 800a9e84..800a9ec8 hands 8004a0ec for <paramref name="slot"/>: the pulsing one (sp+20..22) when
    /// 800c3d14's bit is set (true), else the arena's +474..+476. The GTE's BK is these &lt;&lt; 4.</summary>
    public bool TargetBack(int slot, out byte r, out byte g, out byte b)
    {
        bool pulsing = slot is >= 0 and < 16 && (BackMask >> slot & 1) != 0;
        if (pulsing) { r = _pulseBack[0]; g = _pulseBack[1]; b = _pulseBack[2]; }
        else { r = _arena[0x474]; g = _arena[0x475]; b = _arena[0x476]; }
        return pulsing;
    }

    /// <summary>800a44c0(800d3368), before the colour matrix (800a9e40): each lit point light (width 800d330a + 14h n not 0)
    /// takes its position 800d3304..: with an owner (+10 not negative) that has a controller, the owner's bone point:
    /// CompMatrix(root +0c, record (bone + 1) +2c) (8004931c: the skeleton + bone * 7ch + a8h), SetRotMatrix /
    /// SetTransMatrix and MVMVA (sf, RT . V0 + TR) of the point +8..+c, the low halves of MAC1..3; without one, the point
    /// itself.</summary>
    public static void PlaceLight(GearRibbon light, Func<int, GearSkeleton?> owner, GteRegisters g)
    {
        if ((short)light.Width == 0) return;
        if (light.Owner >= 0 && owner(light.Owner) is { } s)
        {
            BattlingMath.Compose(s.Matrix(0, 0x0c), s.Matrix(light.Bone + 1, 0x2c), out var m);
            SetMatrix(g, 0, m); g.WriteControl(5, (uint)m.Tx); g.WriteControl(6, (uint)m.Ty); g.WriteControl(7, (uint)m.Tz);
            g.WriteData(0, (ushort)light.Offset[0] | (uint)(ushort)light.Offset[1] << 16); g.WriteData(1, (uint)(short)light.Offset[2]);
            g.Command(0x4a480012);
            for (int i = 0; i < 3; i++) light.Position[i] = (short)g.Data[25 + i];
            return;
        }
        for (int i = 0; i < 3; i++) light.Position[i] = (short)light.Offset[i];
    }

    /// <summary>8009f8f4..8009fb58: the light matrix's row 1 + n for point light n of the Gear drawn: 0 while its width
    /// (800d330a + 14h n) is 0; else the direction from the root (+5c, +60 lowered by (controller +24 * ((controller +1c *
    /// root +4e) &gt;&gt; 12)) &gt;&gt; 13, +64) to the light's position 800d3304.., each component (d &lt;&lt; 12) / (|d| + 1) * width /
    /// (width + |d| + 1) (|d| SquareRoot0 80048c4c of the s16 differences' squares; 32-bit products, truncating divisions).</summary>
    public static (short X, short Y, short Z) LightRow(GearRibbon light, int scale, int lift, GearSkeleton s)
    {
        short width = (short)light.Width;
        if (width == 0) return (0, 0, 0);
        int lowered = unchecked((short)lift * (((ushort)scale * s.S16(0, GearSkeleton.Scale + 2)) >> 12));
        int dx = (short)(light.Position[0] - s.U16(0, GearSkeleton.Translation));
        int dy = (short)(light.Position[1] - ((s.S32(0, GearSkeleton.Translation + 4) - lowered) >> 13));
        int dz = (short)(light.Position[2] - s.U16(0, GearSkeleton.Translation + 8));
        int d = BattlingMath.SquareRoot0(unchecked(dx * dx + dy * dy + dz * dz)) + 1;
        short Component(int v) => unchecked((short)(v * 0x1000 / d * width / (width + d)));
        return (Component(dx), Component(dy), Component(dz));
    }
    /// <summary>800c3666: the party Gears' texture places taken (bits 0..2; 800bb540 takes the first free one).</summary>
    private int _texturePlaces;

    /// <summary>800bb540: a party Gear's texture place: the first free of the three (800c3666), the page at 800c3668 + 4n
    /// (x, y), the CLUT at (0, 1c0h + slot).</summary>
    private (int X, int Y, int ClutX, int ClutY) PartyPlace(int slot)
    {
        int n = 0; while (n < 3 && (_texturePlaces >> n & 1) != 0) n++;
        if (n == 3) throw new GearProgramException($"Slot {slot}: 800bb540 finds no free texture place (800c3666 = {_texturePlaces:x}) and reads past the three at 800c3668.");
        _texturePlaces |= 1 << n;
        int at = checked((int)(0x800c3668 - GearRigSource.BattleOverlayBase)) + n * 4;
        return (BinaryPrimitives.ReadInt16LittleEndian(Overlay.AsSpan(at)), BinaryPrimitives.ReadInt16LittleEndian(Overlay.AsSpan(at + 2)), 0, slot + 0x1c0);
    }

    /// <summary>800c3666 on an ability resource's party change (800b7da8..800b7df8): <paramref name="keep"/> &lt; 0 (kind 1) frees
    /// every place (sh 0); else the bit <paramref name="keep"/> (the actor's slot) is cleared.</summary>
    public void ReleaseTexturePlaces(int keep) => _texturePlaces = keep < 0 ? 0 : _texturePlaces & ~(1 << keep) & 0xffff;

    /// <summary>The executable's screen bounds 800500f8 / 800500fc and ordering-table shift 80050100.</summary>
    private void ReadPacketBounds()
    {
        var exe = _disc.Executable(); uint load = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(0x18));
        uint W(uint address) => BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(checked((int)(0x800 + address - load))));
        PacketKernel.XBound = W(0x800500f8); PacketKernel.YBound = W(0x800500fc); PacketKernel.OrderShift = (int)W(0x80050100);
    }

    private static void SetMatrix(GteRegisters g, int at, in BattlingMatrix m)
    {
        static uint P(short a, short b) => (ushort)a | (uint)(ushort)b << 16;
        g.WriteControl(at, P(m.M00, m.M01)); g.WriteControl(at + 1, P(m.M02, m.M10)); g.WriteControl(at + 2, P(m.M11, m.M12));
        g.WriteControl(at + 3, P(m.M20, m.M21)); g.WriteControl(at + 4, (ushort)m.M22);
    }

    private static BattlingMatrix Matrix(in GteMatrix m) => PsxGte.ToBattlingMatrix(m);

    /// <summary>The frame's view matrix 800d30bc (800bb9d4, before the controllers and the camera tracks run: LookAt of the
    /// drawn eye and target, the shake in its translation).</summary>
    private BattlingMatrix DrawView()
    {
        var v = Matrix(Camera.View()); var s = Camera.ShakeOffset;
        v.Tx += s.X; v.Ty += s.Y; v.Tz += s.Z;
        return v;
    }

    /// <summary>800a9e38..800a9f3c: with 800c3b74, the colour matrix [800d2fc0] (80049f5c: column 0 the arena light's
    /// colour +46c..+470, columns 1 / 2 the point lights' colours), then for slots 0..1eh with a controller the back colour
    /// (8004a0ec: the arena's +474..+476 &lt;&lt; 4), 80050104 = 0 for +4a bit 6 else 1, and 8009f844 in mode 1 into buffer
    /// half <paramref name="half"/> (800be808's +c84).</summary>
    public void DrawGears(in BattlingMatrix view, int half)
    {
        var k = PacketKernel; var g = k.Gte;
        // 800a9e40: the point lights' positions (800a44c0), before 800c3b74 is read.
        foreach (var light in Ribbons) PlaceLight(light, owner => (uint)owner < (uint)Controllers.Length ? Controllers[owner]?.Skeleton : null, g);
        if (!(Effects?.Flag800c3b74 ?? true)) return;   // 800c3b74 (the effect interpreter's subs 57 / 58)
        // The battle's GTE before the draw: InitGeom (8001b894), SetGeomScreen 200h, the draw context's offset.
        g.WriteControl(24, (uint)(Camera.GeomOffsetX << 16)); g.WriteControl(25, (uint)(Camera.GeomOffsetY << 16)); g.WriteControl(26, BattleCamera.ScreenDistance);
        g.WriteControl(27, unchecked((uint)GteDepthCue.Battle.Dqa)); g.WriteControl(28, (uint)GteDepthCue.Battle.Dqb); g.WriteControl(29, 0x155); g.WriteControl(30, 0x100);
        // RGBC is the last GTE user's (not modelled before the draw).
        g.RgbcKnown = false; Array.Clear(g.ColourCodeKnown);
        var colour = new BattlingMatrix
        {
            M00 = (short)ArenaWord(0x46c), M10 = (short)ArenaWord(0x46e), M20 = (short)ArenaWord(0x470),
            M01 = (short)Ribbons[0].Colour[0], M11 = (short)Ribbons[0].Colour[1], M21 = (short)Ribbons[0].Colour[2],
            M02 = (short)Ribbons[1].Colour[0], M12 = (short)Ribbons[1].Colour[1], M22 = (short)Ribbons[1].Colour[2],
        };
        SetMatrix(g, 16, colour);
        for (int slot = 0; slot < 0x1f; slot++)
        {
            if (Controllers[slot] is not { } c) continue;
            // A clone (800ab8e0, slots 13h..1eh) copied its owner's skeleton records, +68 / +6c included: it draws into the
            // owner's packet buffers.
            if ((SetUpBlocks[slot] ?? (slot >= 0x13 ? SetUpBlocks[c.U8(0x21)] : null)) is not { } blocks)
                throw new GearProgramException($"Gear {c.Name} (slot {slot}): 8009f844 draws it, and its set-up's blocks (packets, model) are not modelled.");
            // 800a9e80..800a9ec8: 8004a0ec(the slot's back colour) (800c3d14's bit: the pulse's, else the arena's).
            TargetBack(slot, out byte br, out byte bg, out byte bb);
            g.WriteControl(13, (uint)br << 4); g.WriteControl(14, (uint)bg << 4); g.WriteControl(15, (uint)bb << 4);
            k.Cull = (c.U16(0x4a) & 0x40) != 0 ? 0u : 1u;
            DrawGear(c, blocks, view, half);
            k.Cull = 0;
        }
    }

    /// <summary>
    /// 8009f844(controller, view, light matrix 800ccb94, 1) for the records' packets: nothing unless +34; the point lights
    /// (800d330a + 14h n, n = 0, 1) give the light matrix's rows 1 and 2 (<see cref="LightRow"/>); VR = CompMatrix(view, root +0c) (8009fb80),
    /// L' = MulMatrix0(light, root +2c) (8009ff24); per record from 1 with an object and +7 set: the light matrix
    /// MulMatrix0(L', +2c) (80049f2c), RT / TR = CompMatrix(VR, +2c), with +52 &gt; 0 the rotation a scale diagonal (+1c), its
    /// column 1 VR's when +52 is 1 (8009ffb8..800a001c); 8002c700(object, the half's buffer, mode 1).
    /// </summary>
    private void DrawGear(GearController c, GearSetupHeap blocks, in BattlingMatrix view, int half)
    {
        if (c.U8(0x34) == 0) return;
        var k = PacketKernel; var g = k.Gte;
        // The light matrix 800ccb94: row 0 the arena light, rows 1 / 2 the point lights' (8009f8f4..8009fb58, written there
        // for each Gear drawn).
        k.LightsKnown = true;
        var (x1, y1, z1) = LightRow(Ribbons[0], c.U16(0x1c), c.S16(0x24), c.Skeleton); var (x2, y2, z2) = LightRow(Ribbons[1], c.U16(0x1c), c.S16(0x24), c.Skeleton);
        var light = new BattlingMatrix { M00 = (short)ArenaWord(0x464), M01 = (short)ArenaWord(0x466), M02 = (short)ArenaWord(0x468), M10 = x1, M11 = y1, M12 = z1, M20 = x2, M21 = y2, M22 = z2 };
        RecordMatrices(view, light, c.Skeleton, c.U16(0x1c), (r, block, l, m) =>
        {
            SetMatrix(g, 8, l); SetMatrix(g, 0, m); g.WriteControl(5, (uint)m.Tx); g.WriteControl(6, (uint)m.Ty); g.WriteControl(7, (uint)m.Tz);
            if (block >= blocks.Objects.Length)
                throw new GearProgramException($"Gear {c.Name}: record {r} draws object {block}, past its model's {blocks.Objects.Length} objects (8009f6b0 reads the object table past its end).");
            var obj = new GearPackets.ModelObject(blocks.Model, block);
            // A record set up without an object (8009eeac: +68 = +6c = 0) that has one now draws at address 0 (+c84 * the
            // size): low kernel memory, which the model does not hold; the GTE runs the same.
            var packets = blocks.Packets[r] ?? new GearPacketMemory($"Gear {c.Name} record {r}: memory at 00000000 (+68 / +6c are 0, 8009eeac)", checked(2 * (int)obj.PacketSize));
            if (blocks.Packets[r] != null && (half + 1) * (int)obj.PacketSize > packets.Length)
                throw new GearProgramException($"Gear {c.Name}: record {r} draws object {block} ({obj.PacketSize:x}h of packets per half) into buffers built for {packets.Length / 2:x}h: retail writes past the block into the next heap block, which is not modelled.");
            GearPackets.DrawObject(k, obj, blocks.Objects[block], packets, half * (int)obj.PacketSize, $"Gear {c.Name} record {r} (object {block})");
        });
    }

    /// <summary>8009f844's matrices for the records it draws: VR = CompMatrix(view, root +0c) (8009fb80), L' =
    /// MulMatrix0(<paramref name="light"/> (rows 1 and 2 the point lights'), root +2c) (8009ff24); per record from 1 whose
    /// object (+8) is not ffffh and +7 is set: the light matrix MulMatrix0(L', +2c) (80049f2c), the drawing matrix
    /// CompMatrix(VR, +2c), with +52 &gt; 0 its rotation the scale diagonal (<paramref name="scale"/>, controller +1c) with
    /// column 1 VR's when +52 is 1 (8009ffb8..800a001c).</summary>
    public static void RecordMatrices(in BattlingMatrix view, in BattlingMatrix light, GearSkeleton s, int scale, Action<int, int, BattlingMatrix, BattlingMatrix> each)
    {
        BattlingMath.Compose(view, s.Matrix(0, 0x0c), out var vr);
        var lightRoot = new BattlingMatrix(); BattlingMath.MulMatrix0(light, s.Matrix(0, 0x2c), ref lightRoot);
        for (int r = 1; r < s.Count; r++)
        {
            int block = s.U16(r, 8);
            if (block == 0xffff || s.U8(r, 7) == 0) continue;
            var local = s.Matrix(r, 0x2c);
            var l = new BattlingMatrix(); BattlingMath.MulMatrix0(lightRoot, local, ref l);
            BattlingMath.Compose(vr, local, out var m);
            if (s.S16(r, 0x52) > 0)
            {
                m.M02 = 0; m.M10 = 0; m.M12 = 0; m.M20 = 0; m.M00 = (short)scale; m.M22 = (short)scale;
                if (s.S16(r, 0x52) == 1) { m.M01 = vr.M01; m.M11 = vr.M11; m.M21 = vr.M21; }
                else { m.M01 = 0; m.M11 = (short)scale; m.M21 = 0; }
            }
            each(r, block, l, m);
        }
    }
}
