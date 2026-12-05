// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using Xeno.Field;

namespace Xeno.Battle;

/// <summary>
/// Bytes of a heap block the kernel's model routines write (a record's GPU packet buffers, 8002cb54, or an object's work
/// buffer, 8002c8cc), with what each byte holds: a value the model knows, or why it does not (<see cref="Why"/>).
/// </summary>
public sealed class GearPacketMemory : IKernelHeapContents
{
    /// <summary>A byte the model knows.</summary>
    public const byte Known = 0;
    /// <summary>Never written since the block was taken: the memory under it (what the previous mode left).</summary>
    public const byte NeverWritten = 1;
    /// <summary>The low 24 bits of a linked packet's tag: the ordering-table entry's previous content (whatever was linked
    /// into that entry before it this frame).</summary>
    public const byte OrderLink = 2;
    /// <summary>A colour word's CODE byte from the GTE's RGBC (data 6), which the routine did not load.</summary>
    public const byte ColourCode = 3;
    /// <summary>A texture page / CLUT half-word from the kernel's 80059308 / 8005930c / 80059310 / 80059314 before this
    /// battle set them.</summary>
    public const byte TextureState = 4;
    /// <summary>A colour from lights the model does not hold.</summary>
    public const byte Light = 5;

    public string Name { get; }
    public readonly byte[] Bytes, State;
    public GearPacketMemory(string name, int size)
    {
        Name = name; Bytes = new byte[size]; State = new byte[size]; State.AsSpan().Fill(NeverWritten);
    }
    public int Length => Bytes.Length;
    public byte? Byte(int offset) => (uint)offset < (uint)Bytes.Length && State[offset] == Known ? Bytes[offset] : null;

    /// <summary>Why byte <paramref name="offset"/> is not known (empty when it is).</summary>
    public string Why(int offset) => (uint)offset >= (uint)Bytes.Length ? "outside the block" : State[offset] switch
    {
        Known => "",
        NeverWritten => "never written since the battle took the block (it holds what the memory held before: the previous mode's data)",
        OrderLink => "a linked packet's ordering-table link (whatever was linked into that ordering-table entry before it in that frame)",
        ColourCode => "a colour word's CODE byte from the GTE's RGBC, which the drawing routine does not load",
        TextureState => "a texture page / CLUT from the kernel's state before this battle set it",
        _ => "a colour from lights the model does not hold",
    };

    public void Put8(int at, byte value, byte state = Known) { Bytes[at] = value; State[at] = state; }
    public void Put16(int at, uint value, byte state = Known) { Put8(at, (byte)value, state); Put8(at + 1, (byte)(value >> 8), state); }
    public void Put32(int at, uint value, byte state = Known) { Put16(at, value, state); Put16(at + 2, value >> 16, state); }
    public uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(Bytes.AsSpan(at));
    public bool Known32(int at) => State[at] == Known && State[at + 1] == Known && State[at + 2] == Known && State[at + 3] == Known;
    public void CopyTo(int from, GearPacketMemory target, int to, int count)
    {
        Array.Copy(Bytes, from, target.Bytes, to, count); Array.Copy(State, from, target.State, to, count);
    }
}

/// <summary>
/// The kernel state the model routines share (executable globals): the texture page / CLUT the last state word set
/// (80059308 / 8005930c), the relocation bases and modes (80059310 / 80059314, 80050108 / 8005010c), the screen bounds
/// a primitive must touch (800500f8 x, 800500fc y as a packed word: the executable's 13fh and ee0000h, which only 8002dff0
/// changes) and the ordering-table shift 80050100 (2), and the GTE (<see cref="GteRegisters"/>). Values the battle did not set
/// yet are null (unknown).
/// </summary>
public sealed class GearPacketKernel
{
    public readonly GteRegisters Gte = new();
    public ushort? Page, Clut;
    public uint? PageBase, ClutBase;
    public uint? PageMode, ClutAsIs;
    public uint XBound = 0x13f, YBound = 0x00ee0000;
    public int OrderShift = 2;
    /// <summary>80050104: the Gear draw loop's culling switch for 8002c700 (8003101c); 0 for a controller with +4a bit 6.</summary>
    public uint Cull = 1;
    /// <summary>Whether the GTE's light state (LLM, LCM, BK) is the one retail has: false while a light the model does not
    /// hold is on (a Gear point light's position 800d3304..), when every colour the routines compute is unknown.</summary>
    public bool LightsKnown = true;
}

/// <summary>
/// The kernel's model packet routines, one port each (the 17 primitive records at 8004fe50, 28h bytes: six draw routines
/// by mode, the build routine, the mesh stride 8, the command advance and the packet size):
/// <list type="bullet">
/// <item>8002c8cc(object, packets, mode): the object's work buffer (+30 bytes, once: +0 bit 0) and the build mode
/// (2: 3 the first time with a work buffer, then 4; 1 without), then per mesh group (+10: type u8, count s16) each
/// primitive's builder; a state word (c4 / c8, 8002cd64) is consumed and the primitive tried again; 8002ccac at the end.</item>
/// <item>8002c700(object, packets, ordering table, mode): unless 80050104 is 0, 8003101c culls the object by its bounding
/// box (+20..+2c); then each mesh group's draw routine of the mode. Mode 1 (the battle Gears') is ported.</item>
/// </list>
/// The model (part 1 of the rig's model resource) is addressed as retail relocates it: every object field is an offset
/// into it. A packet's ordering-table link is not modelled (<see cref="GearPacketMemory.OrderLink"/>).
/// </summary>
public static class GearPackets
{
    public readonly record struct PrimitiveType(uint Builder, uint Draw, int CommandAdvance, int Size);
    /// <summary>8004fe50: per type the builder (+18), the mode-1 draw (+4), the command advance (+20) and the packet size (+24).</summary>
    public static readonly PrimitiveType[] Types =
    [
        new(0x8002cdcc, 0x8002ed20, 4, 0x14), new(0x8002d814, 0x8002f2e0, 8, 0x20), new(0x8002d6ac, 0x8002f6b4, 4, 0x1c), new(0x8002da14, 0x8002f4b4, 8, 0x28),
        new(0x8002cf34, 0x8002e038, 4, 0x14), new(0x8002d984, 0x8002e04c, 8, 0x20), new(0x8002d77c, 0x8002e024, 4, 0x1c), new(0x8002da14, 0x8002e010, 8, 0x28),
        new(0x8002cf58, 0x8002f8d0, 4, 0x18), new(0x8002d530, 0x8002fae8, 0xc, 0x28), new(0x8002d180, 0x8002e240, 4, 0x24), new(0x8002d244, 0x8002e22c, 0xc, 0x34),
        new(0x8002d0c0, 0x8002e254, 4, 0x18), new(0x8002d0e4, 0x8002e268, 0xc, 0x28), new(0x8002d180, 0x8002e240, 4, 0x24), new(0x8002d244, 0x8002e22c, 0xc, 0x34),
        new(0x8002dafc, 0x80030750, 4, 0x20),
    ];
    public const int MeshStride = 8, ObjectHeader = 0x38;

    /// <summary>One object of a model (part 1: u32 count, 38h-byte headers from +10).</summary>
    public sealed class ModelObject
    {
        public readonly byte[] Model; public readonly int Header; public readonly int Index;
        public ModelObject(byte[] model, int index)
        {
            Model = model; Index = index; Header = 0x10 + index * ObjectHeader;
            if (Header + ObjectHeader > model.Length) throw new GearProgramException($"Model object {index}: its header runs past the {model.Length}-byte model (8002c3e8).");
        }
        public ushort Flags0 => BinaryPrimitives.ReadUInt16LittleEndian(Model.AsSpan(Header));
        public int Primitives => BinaryPrimitives.ReadUInt16LittleEndian(Model.AsSpan(Header + 4));
        public int Groups => BinaryPrimitives.ReadUInt16LittleEndian(Model.AsSpan(Header + 6));
        public int Vertices => (int)Word(8);
        public int Normals => (int)Word(0xc);
        public int Mesh => (int)Word(0x10);
        public int Commands => (int)Word(0x14);
        public uint WorkSize => Word(0x30);
        public uint PacketSize => Word(0x34);
        private uint Word(int at) => XenoBinary.U32(Model, Header + at);
        public short S16(int at) => XenoBinary.S16OrZero(Model, at);
        public ushort U16(int at) => XenoBinary.U16OrZero(Model, at);
        public uint U32(int at) => XenoBinary.U32OrZero(Model, at);
        public byte U8(int at) => (uint)at < (uint)Model.Length ? Model[at] : (byte)0;
    }

    /// <summary>A Gear set-up's per-object state: the object flags (+0, in the model copy: bit 0 work given, bit 1 normals
    /// computed) and the work buffers.</summary>
    public sealed class ObjectState
    {
        public ushort Flags;
        public GearPacketMemory? Work;
    }

    // ---------------------------------------------------------------- the build ----------------------------------------

    private sealed class Cursor
    {
        public required ModelObject Object;
        public required GearPacketMemory Packets;
        public GearPacketMemory? Work;
        public int Mesh, Command, Packet, WorkAt;
        public required GearPacketKernel Kernel;
        public GteRegisters Gte => Kernel.Gte;
        public string Name = "";
    }

    /// <summary>8002c8cc(object, packets, <paramref name="mode"/>) with the half at offset 0 of <paramref name="packets"/>;
    /// <paramref name="allocateWork"/> stands for its 80031bdc (the set-up's heap block, null when none is taken).</summary>
    public static void Build(GearPacketKernel kernel, ModelObject obj, ObjectState state, GearPacketMemory packets, int mode, Func<GearPacketMemory?> allocateWork, string name)
    {
        if ((state.Flags & 1) == 0 && obj.WorkSize != 0 && mode != 0)
        {
            state.Work = allocateWork() ?? throw new GearProgramException($"{name}: 8002c8cc takes a work buffer of {obj.WorkSize:x} bytes (8002c92c) and none was given.");
            state.Flags |= 1;
        }
        int s5;
        switch (mode)
        {
            case 0: s5 = 0; break;
            case 1: s5 = 1; break;
            case 2:
                if ((state.Flags & 2) != 0) s5 = (state.Flags & 1) != 0 ? 4 : 1;
                else if ((state.Flags & 1) != 0) { s5 = 3; state.Flags |= 2; }
                else s5 = 1;
                break;
            case 3:
                if ((state.Flags & 1) == 0) throw new GearProgramException($"{name}: 8002c8cc mode 3 without a work buffer leaves its build mode (s5) unset (8002c9f8).");
                s5 = 3; state.Flags |= 2; break;
            default: throw new GearProgramException($"{name}: 8002c8cc mode {mode} leaves its build mode (s5) unset (8002c9bc).");
        }
        var c = new Cursor { Object = obj, Packets = packets, Work = state.Work, Kernel = kernel, Name = name, Mesh = obj.Mesh, Command = obj.Commands, Packet = 0, WorkAt = 0 };
        for (int group = obj.Groups - 1; group != -1; group--)
        {
            int type = obj.U8(c.Mesh), count = obj.S16(c.Mesh + 2); c.Mesh += 4;
            if (type >= Types.Length) throw new GearProgramException($"{name}: mesh group type {type:x} is past the 17 primitive records (8004fe50).");
            var t = Types[type];
            for (int n = count - 1; n != -1;)
            {
                if (BuildOne(c, t.Builder, s5)) { c.Mesh += MeshStride; c.Packet += t.Size; c.Command += t.CommandAdvance; n--; }
                else c.Command += 4;
            }
        }
        kernel.PageMode = 0; kernel.ClutAsIs = 1;   // 8002ccac
    }

    /// <summary>8002cd64: a state word (code c4: the texture page 8002ccc8, c8: the CLUT 8002cd24) answers 0, anything else 1.</summary>
    private static bool StateWord(Cursor c)
    {
        var k = c.Kernel; uint word = c.Object.U32(c.Command); int code = (int)(word >> 24);
        if ((code & 0xf0) != 0xc0) return true;
        if (code == 0xc4)
        {
            ushort value = (ushort)word; k.Page = value;
            if (k.PageMode == null) { k.Page = null; return false; }
            if (k.PageMode == 1) k.Page = k.PageBase is uint b ? (ushort)((uint)(value & 0xffe0) | b) : null;
            else if (k.PageMode == 2) k.Page = k.PageBase is uint b ? (ushort)b : null;
            return false;
        }
        if (code == 0xc8)
        {
            ushort value = (ushort)word; k.Clut = value;
            if (k.ClutAsIs == null) { k.Clut = null; return false; }
            if (k.ClutAsIs == 0) k.Clut = k.ClutBase is uint b ? (ushort)((uint)(value & 0xf) | b) : null;
            return false;
        }
        return true;
    }

    private static int Index(Cursor c, int k) => c.Object.S16(c.Mesh + 2 * k);
    private static int VertexAt(Cursor c, int index) => c.Object.Vertices + index * 8;
    private static int NormalAt(Cursor c, int index) => c.Object.Normals + index * 8;

    /// <summary>lwc2 of the 8-byte vector at <paramref name="at"/> (model) into V<paramref name="n"/>.</summary>
    private static void LoadVector(Cursor c, int n, int at) { c.Gte.WriteData(n * 2, c.Object.U32(at)); c.Gte.WriteData(n * 2 + 1, c.Object.U32(at + 4)); }
    /// <summary>lwc2 of a work buffer's normal; answers whether its six bytes are known (an object whose model flags have
    /// bit 1 and not bit 0 is built in mode 4 over a fresh work buffer: retail lights it from what the memory held).</summary>
    private static bool LoadVector(GteRegisters g, GearPacketMemory m, int n, int at)
    {
        if (at < 0 || at + 6 > m.Length) throw new GearProgramException($"{m.Name}: a normal at +{at:x} lies past the {m.Length:x}-byte work buffer.");
        g.WriteData(n * 2, m.U32(at)); g.WriteData(n * 2 + 1, (uint)(m.Bytes[at + 4] | m.Bytes[at + 5] << 8));
        for (int k = 0; k < 6; k++) if (m.State[at + k] != GearPacketMemory.Known) return false;
        return true;
    }

    /// <summary>Stores RGB<paramref name="fifo"/> (swc2 data 20+n) at <paramref name="at"/>.</summary>
    private static void StoreColour(Cursor c, int fifo, int at, bool inputs = true)
    {
        uint v = c.Gte.Data[20 + fifo]; byte rgb = c.Kernel.LightsKnown && inputs ? GearPacketMemory.Known : GearPacketMemory.Light;
        c.Packets.Put8(at, (byte)v, rgb); c.Packets.Put8(at + 1, (byte)(v >> 8), rgb); c.Packets.Put8(at + 2, (byte)(v >> 16), rgb);
        c.Packets.Put8(at + 3, (byte)(v >> 24), c.Gte.ColourCodeKnown[fifo] ? GearPacketMemory.Known : GearPacketMemory.ColourCode);
    }

    /// <summary>The packet's texture word: the command's half-word at <paramref name="from"/> and the kernel's page or CLUT.</summary>
    private static void PutTexture(Cursor c, int at, int from, ushort? high)
    {
        c.Packets.Put16(at, c.Object.U16(c.Command + from));
        if (high is ushort h) c.Packets.Put16(at + 2, h); else c.Packets.Put16(at + 2, 0, GearPacketMemory.TextureState);
    }

    /// <summary>8002db84(a, b, c, out): the face normal: OP (sf 0) of b - a and c - a (each as the s16 the registers take),
    /// divided by the square root (80048c4c) of its largest component's size (8002dc9c), VectorNormalS (80048d68).</summary>
    private static (short X, short Y, short Z) FaceNormal(Cursor c, int a, int b, int d)
    {
        var o = c.Object;
        int ax = o.S16(a), ay = o.S16(a + 2), az = o.S16(a + 4);
        int ux = o.S16(b) - ax, uy = o.S16(b + 2) - ay, uz = o.S16(b + 4) - az, vx = o.S16(d) - ax, vy = o.S16(d + 2) - ay, vz = o.S16(d + 4) - az;
        // 8004a4d8(c - a, b - a, out): the first vector is the rotation's diagonal (ctc2, low halves), the second IR.
        long d1 = (short)vx, d2 = (short)vy, d3 = (short)vz, i1 = (short)ux, i2 = (short)uy, i3 = (short)uz;
        int x = unchecked((int)(i3 * d2 - i2 * d3)), y = unchecked((int)(i1 * d3 - i3 * d1)), z = unchecked((int)(i2 * d1 - i1 * d2));
        int largest;   // 8002dc9c: the component of largest size (x before y before z)
        int ux1 = Math.Abs(x), uy1 = Math.Abs(y), uz1 = Math.Abs(z);
        if (ux1 >= uy1 && ux1 >= uz1) largest = x; else if (uy1 >= ux1 && uy1 >= uz1) largest = y; else largest = z;
        int root = Xeno.Battling.BattlingMath.SquareRoot0(Math.Abs(largest));
        // div without a zero check (8002dc44..): the R3000 answers -1 for a non-negative dividend over 0, else 1.
        static int Div(int n, int r) => r != 0 ? n / r : n >= 0 ? -1 : 1;
        Xeno.Battling.BattlingMath.Normalize(Div(x, root), Div(y, root), Div(z, root), out var normal);
        return (normal.X, normal.Y, normal.Z);
    }

    private static void PutNormal(GearPacketMemory work, int at, (short X, short Y, short Z) n)
    {
        work.Put16(at, (ushort)n.X); work.Put16(at + 2, (ushort)n.Y); work.Put16(at + 4, (ushort)n.Z);
    }

    private static void NormalToGte(GteRegisters g, (short X, short Y, short Z) n)
    {
        g.WriteData(0, (ushort)n.X | (uint)(ushort)n.Y << 16); g.WriteData(1, (ushort)n.Z);
    }

    private static GearPacketMemory WorkOf(Cursor c) => c.Work ?? throw new GearProgramException($"{c.Name}: the build writes object {c.Object.Index}'s work buffer (+18) and it has none (+30 is 0: retail writes through the model's placeholder pointer).");

    /// <summary>The flat lighting of types 1 and 9 (8002d898..8002d940): with mode bit 0 the face normal of the first three
    /// corners (bit 1: into the work buffer) and NCS (8004a19c) into +4; bit 2 alone: NCS of the work buffer's normal; the
    /// work cursor +8 either way.</summary>
    private static void FlatLight(Cursor c, int s5)
    {
        var g = c.Gte;
        if ((s5 & 1) != 0)
        {
            var n = FaceNormal(c, VertexAt(c, Index(c, 0)), VertexAt(c, Index(c, 1)), VertexAt(c, Index(c, 2)));
            if ((s5 & 2) != 0) PutNormal(WorkOf(c), c.WorkAt, n);
            NormalToGte(g, n); g.Command(0x4ac8041e); StoreColour(c, 2, c.Packet + 4);
        }
        else if ((s5 & 4) != 0) { bool known = LoadVector(g, WorkOf(c), 0, c.WorkAt); g.Command(0x4ac8041e); StoreColour(c, 2, c.Packet + 4, known); }
        c.WorkAt += 8;
    }

    /// <summary>The flat lighting of types 0 and 8 (8002cdf0..8002cf18): the command colour (RGBC) with NCCS (8004a260).</summary>
    private static void FlatColour(Cursor c, int s5, int length)
    {
        var g = c.Gte; var p = c.Packets; int at = c.Packet; uint command = c.Object.U32(c.Command);
        p.Put8(at + 3, (byte)length);
        if ((s5 & 1) != 0)
        {
            var n = FaceNormal(c, VertexAt(c, Index(c, 0)), VertexAt(c, Index(c, 1)), VertexAt(c, Index(c, 2)));
            if ((s5 & 2) != 0)
            {
                var w = WorkOf(c); w.Put32(c.WorkAt, command); c.WorkAt += 4; PutNormal(w, c.WorkAt, n);
                NormalToGte(g, n); g.WriteData(6, command); g.Command(0x4b08041b); StoreColour(c, 2, at + 4); c.WorkAt += 8;
            }
            else { NormalToGte(g, n); g.WriteData(6, command); g.Command(0x4b08041b); StoreColour(c, 2, at + 4); }
            p.Put8(at + 7, (byte)(command >> 24));
        }
        else if ((s5 & 4) != 0)
        {
            c.WorkAt += 4; bool known = LoadVector(g, WorkOf(c), 0, c.WorkAt); g.WriteData(6, command); g.Command(0x4b08041b); StoreColour(c, 2, at + 4, known);
            c.WorkAt += 8; p.Put8(at + 7, (byte)(command >> 24));
        }
        else p.Put32(at + 4, command);
    }

    /// <summary>NCT / NCCT of the vertex normals of corners 0..2 (+0c) into the colour words at the three offsets.</summary>
    private static void VertexColours(Cursor c, bool withCommand, int o0, int o1, int o2)
    {
        var g = c.Gte;
        for (int k = 0; k < 3; k++) LoadVector(c, k, NormalAt(c, Index(c, k)));
        if (withCommand) { g.WriteData(6, c.Object.U32(c.Command)); g.Command(0x4b18043f); } else g.Command(0x4ad80420);
        StoreColour(c, 0, c.Packet + o0); StoreColour(c, 1, c.Packet + o1); StoreColour(c, 2, c.Packet + o2);
    }

    private static bool BuildOne(Cursor c, uint builder, int s5)
    {
        var p = c.Packets; int at = c.Packet; var o = c.Object; var g = c.Gte; var k = c.Kernel;
        byte Code() => o.U8(c.Command + 3);
        switch (builder)
        {
            case 0x8002cdcc: FlatColour(c, s5, 4); return true;                                         // F3 lit
            case 0x8002cf58: FlatColour(c, s5, 4); return true;                                         // F4 lit (retail writes length 4)
            case 0x8002cf34: p.Put8(at + 3, 4); p.Put32(at + 4, o.U32(c.Command)); return true;       // F3
            case 0x8002d0c0: p.Put8(at + 3, 5); p.Put32(at + 4, o.U32(c.Command)); return true;       // F4
            case 0x8002d814: case 0x8002d530:                                                          // FT3 / FT4 lit
            {
                if (!StateWord(c)) return false;
                bool quad = builder == 0x8002d530;
                p.Put8(at + 3, (byte)(quad ? 9 : 7));
                PutTexture(c, at + 0xc, 4, k.Clut); PutTexture(c, at + 0x14, 6, k.Page);
                if (quad) { p.Put16(at + 0x1c, o.U16(c.Command + 8)); p.Put16(at + 0x24, o.U16(c.Command + 0xa)); }
                else p.Put16(at + 0x1c, o.U16(c.Command));
                FlatLight(c, s5);
                p.Put8(at + 7, Code());
                return true;
            }
            case 0x8002d984:                                                                           // FT3
                if (!StateWord(c)) return false;
                p.Put8(at + 3, 7); PutTexture(c, at + 0xc, 4, k.Clut); PutTexture(c, at + 0x14, 6, k.Page); p.Put16(at + 0x1c, o.U16(c.Command)); p.Put8(at + 7, Code());
                return true;
            case 0x8002d0e4:                                                                           // FT4
                if (!StateWord(c)) return false;
                p.Put8(at + 3, 9); p.Put32(at + 4, o.U32(c.Command)); PutTexture(c, at + 0xc, 4, k.Clut); PutTexture(c, at + 0x14, 6, k.Page);
                p.Put16(at + 0x1c, o.U16(c.Command + 8)); p.Put16(at + 0x24, o.U16(c.Command + 0xa));
                return true;
            case 0x8002d6ac:                                                                           // G3 lit (+ command to the work buffer with bit 1)
                p.Put8(at + 3, 6);
                if ((s5 & 2) != 0) { WorkOf(c).Put32(c.WorkAt, o.U32(c.Command)); c.WorkAt += 4; }
                VertexColours(c, true, 4, 0xc, 0x14); p.Put8(at + 7, Code());
                return true;
            case 0x8002d77c:                                                                           // G3
                p.Put8(at + 3, 6); VertexColours(c, true, 4, 0xc, 0x14); p.Put8(at + 7, Code());
                return true;
            case 0x8002da14:                                                                           // GT3
                if (!StateWord(c)) return false;
                p.Put8(at + 3, 9); VertexColours(c, false, 4, 0x10, 0x1c);
                PutTexture(c, at + 0xc, 4, k.Clut); PutTexture(c, at + 0x18, 6, k.Page); p.Put16(at + 0x24, o.U16(c.Command)); p.Put8(at + 7, Code());
                return true;
            case 0x8002d180:                                                                           // G4
                p.Put8(at + 3, 8); VertexColours(c, true, 4, 0xc, 0x14);
                LoadVector(c, 0, NormalAt(c, Index(c, 3))); g.WriteData(6, o.U32(c.Command)); g.Command(0x4b08041b); StoreColour(c, 2, at + 0x1c);
                p.Put8(at + 7, Code());
                return true;
            case 0x8002d244:                                                                           // GT4
                if (!StateWord(c)) return false;
                p.Put8(at + 3, 0xc); VertexColours(c, false, 4, 0x10, 0x1c);
                LoadVector(c, 0, NormalAt(c, Index(c, 3))); g.Command(0x4ac8041e); StoreColour(c, 2, at + 0x28);
                PutTexture(c, at + 0xc, 4, k.Clut); PutTexture(c, at + 0x18, 6, k.Page);
                p.Put16(at + 0x24, o.U16(c.Command + 8)); p.Put16(at + 0x30, o.U16(c.Command + 0xa)); p.Put8(at + 7, Code());
                return true;
            case 0x8002dafc:                                                                           // environment-mapped FT3
            {
                // SetPolyFT3 (80043c60), SetShadeTex(1) (80043c24), GetTPage(1, 0, 280h, 0) & ffe0h | 80059310,
                // GetClut(0, 1e0h) & fh | 80059314.
                p.Put8(at + 3, 7); p.Put8(at + 7, 0x25);
                if (k.PageBase is uint pb) p.Put16(at + 0x16, (uint)(Xeno.Menu.MenuPacket.Page(1, 0, 0x280, 0) & 0xffe0) | pb); else p.Put16(at + 0x16, 0, GearPacketMemory.TextureState);
                if (k.ClutBase is uint cb) p.Put16(at + 0xe, (uint)(Xeno.Menu.MenuPacket.Clut(0, 0x1e0) & 0xf) | cb); else p.Put16(at + 0xe, 0, GearPacketMemory.TextureState);
                return true;
            }
            default: throw new GearProgramException($"{c.Name}: builder {builder:x8} is not ported.");
        }
    }

    // ---------------------------------------------------------------- the draw -----------------------------------------

    /// <summary>8003101c(object, 1): 0 (drawn) when a corner of one of three triangles of the bounding box (+20 min, +28 max)
    /// projects with SZ neither 0 nor ffffh inside the screen bounds (80030ee8); 1 (culled) otherwise.</summary>
    public static bool Culled(GearPacketKernel kernel, ModelObject obj)
    {
        var g = kernel.Gte; int h = obj.Header;
        short x0 = obj.S16(h + 0x20), y0 = obj.S16(h + 0x22), z0 = obj.S16(h + 0x24), x1 = obj.S16(h + 0x28), y1 = obj.S16(h + 0x2a), z1 = obj.S16(h + 0x2c);
        static short Mid(short a, short b) => (short)(a + PsxMath.Half(b - a));
        void V(int n, short x, short y, short z) { g.WriteData(n * 2, (ushort)x | (uint)(ushort)y << 16); g.WriteData(n * 2 + 1, (ushort)z); }
        bool Any()
        {
            g.Command(0x4a280030);
            for (int k = 0; k < 3; k++)
            {
                uint sz = g.ReadData(17 + k), xy = g.ReadData(12 + k);
                if (((sz + 1) & 0xffff) < 2) continue;
                if (xy < kernel.YBound && (xy & 0xffff) < kernel.XBound) return true;
            }
            return false;
        }
        V(0, x0, y0, z0); V(1, x1, y1, z1); V(2, Mid(x0, x1), Mid(y0, y1), Mid(z0, z1)); if (Any()) return false;
        V(0, x1, y0, z0); V(1, x0, y1, z0); V(2, x1, y1, z0); if (Any()) return false;
        V(0, x0, y0, z1); V(1, x1, y0, z1); V(2, x0, y1, z1); if (Any()) return false;
        return true;
    }

    private sealed class Draw
    {
        public required ModelObject O;
        public required GearPacketMemory P;
        public GearPacketMemory? Work;
        public required GearPacketKernel K;
        public required string Name;
        public int Prim, Packet, WorkAt;
        public GteRegisters G => K.Gte;
        public int Index(int prim, int k) => O.S16(prim + 2 * k);
        public void Vertex(int n, int prim, int k) { int at = O.Vertices + Index(prim, k) * 8; G.WriteData(n * 2, O.U32(at)); G.WriteData(n * 2 + 1, O.U32(at + 4)); }
        public void Normal(int n, int prim, int k) { int at = O.Normals + Index(prim, k) * 8; G.WriteData(n * 2, O.U32(at)); G.WriteData(n * 2 + 1, O.U32(at + 4)); }
        public bool Bounds(params uint[] xy)
        {
            bool y = false, x = false;
            foreach (uint v in xy) if (v < K.YBound) { y = true; break; }
            if (!y) return false;
            foreach (uint v in xy) if ((v & 0xffff) < K.XBound) { x = true; break; }
            return x;
        }
        public void Link(int at, int length) { P.Put16(at, 0, GearPacketMemory.OrderLink); P.Put8(at + 2, 0, GearPacketMemory.OrderLink); P.Put8(at + 3, (byte)length); }
        public void Colour(int at, uint highFrom, bool highKnown, int fifo, bool inputs = true)
        {
            uint v = G.Data[20 + fifo]; byte rgb = K.LightsKnown && inputs ? GearPacketMemory.Known : GearPacketMemory.Light;
            P.Put8(at, (byte)v, rgb); P.Put8(at + 1, (byte)(v >> 8), rgb); P.Put8(at + 2, (byte)(v >> 16), rgb);
            P.Put8(at + 3, (byte)(highFrom >> 24), highKnown ? GearPacketMemory.Known : GearPacketMemory.ColourCode);
        }
        public bool WorkVector(int n, int at)
        {
            var w = Work ?? throw new GearProgramException($"{Name}: object {O.Index} draws from its work buffer (+18) and has none (retail reads through the model's placeholder 35353535h).");
            return LoadVector(G, w, n, at);
        }
        public uint WorkWord(int at, out bool known)
        {
            var w = Work ?? throw new GearProgramException($"{Name}: object {O.Index} draws from its work buffer (+18) and has none (retail reads through the model's placeholder 35353535h).");
            if (at < 0 || at + 4 > w.Length) throw new GearProgramException($"{Name}: object {O.Index}'s work word +{at:x} lies past its {w.Length:x}-byte work buffer.");
            known = w.Known32(at); return w.U32(at);
        }
    }

    /// <summary>8002c700(object, packets + <paramref name="half"/>, ordering table, 1): the mode-1 draw of every mesh group
    /// into the buffer half (0 or the packet size). Answers false when 8003101c culled the object.</summary>
    public static bool DrawObject(GearPacketKernel kernel, ModelObject obj, ObjectState state, GearPacketMemory packets, int half, string name)
    {
        if (kernel.Cull != 0 && Culled(kernel, obj)) return false;
        var d = new Draw { O = obj, P = packets, Work = state.Work, K = kernel, Name = name, Prim = obj.Mesh, Packet = half, WorkAt = 0 };
        for (int group = obj.Groups - 1; group != -1; group--)
        {
            int type = obj.U8(d.Prim), count = obj.S16(d.Prim + 2);
            if (type >= Types.Length) throw new GearProgramException($"{name}: mesh group type {type:x} is past the 17 primitive records (8004fe50).");
            d.Prim += 4;
            int start = d.Prim;
            DrawGroup(d, Types[type].Draw, count);
            d.Prim = start + count * MeshStride;
        }
        return true;
    }

    private static void DrawGroup(Draw d, uint routine, int count)
    {
        switch (routine)
        {
            case 0x8002e038: GenericTriangle(d, count, 4, 4, 0x14); break;
            case 0x8002e04c: GenericTriangle(d, count, 8, 7, 0x20); break;
            case 0x8002e024: GenericTriangle(d, count, 8, 6, 0x1c); break;
            case 0x8002e010: GenericTriangle(d, count, 0xc, 9, 0x28); break;
            case 0x8002e254: GenericQuad(d, count, 4, 5, 0x18); break;
            case 0x8002e268: GenericQuad(d, count, 8, 9, 0x28); break;
            case 0x8002e240: GenericQuad(d, count, 8, 8, 0x24); break;
            case 0x8002e22c: GenericQuad(d, count, 0xc, 0xc, 0x34); break;
            case 0x8002f2e0: TexturedTriangle(d, count); break;
            case 0x8002ed20: FlatTriangle(d, count); break;
            case 0x8002f4b4: GouraudTexturedTriangle(d, count); break;
            case 0x8002f6b4: GouraudTriangle(d, count); break;
            case 0x8002f8d0: FlatQuad(d, count); break;
            case 0x8002fae8: TexturedQuad(d, count); break;
            case 0x80030750: Environment(d, count); break;
            default: throw new GearProgramException($"{d.Name}: draw routine {routine:x8} is not ported.");
        }
    }

    private static int Next(Draw d, int prim) => prim + MeshStride;

    /// <summary>8002e058 (types 4..7 in mode 1): RTPT; NCLIP; a corner on screen; MAC0 &gt; 0: AVSZ3, the corners stored
    /// (+8, stride), then OTZ 0 skips the link.</summary>
    private static void GenericTriangle(Draw d, int count, int stride, int length, int size)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - size;
        d.Vertex(0, prim, 0); d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += size;
            d.Vertex(0, prim, 0); d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            if (!ProjectTriangle(d, out uint t1, out uint t2, out uint t3, out int mac0)) continue; g.Command(0x4b58002d);
            if (mac0 <= 0) continue;
            d.P.Put32(s3 + 8, t1); d.P.Put32(s3 + 8 + stride, t2); d.P.Put32(s3 + 8 + 2 * stride, t3);
            if (g.ReadData(7) == 0) continue;
            d.Link(s3, length);
        }
        d.Packet = s3 + size;
    }

    private static bool ProjectTriangle(Draw d, out uint t1, out uint t2, out uint t3, out int mac0)
    {
        var g = d.G;
        t1 = g.ReadData(12); t2 = g.ReadData(13); t3 = g.ReadData(14);
        g.Command(0x4b400006);
        if (!d.Bounds(t1, t2, t3)) { mac0 = 0; return false; }
        mac0 = (int)g.ReadData(24);
        return true;
    }

    private static bool ProjectTriangleLit(Draw d, int s3, int off1, int off2)
    {
        if (!ProjectTriangle(d, out uint t1, out uint t2, out uint t3, out int mac0)) return false;
        d.P.Put32(s3 + 8, t1); d.P.Put32(s3 + off1, t2);
        if (mac0 <= 0) return false;
        d.G.Command(0x4b58002d); d.P.Put32(s3 + off2, t3);
        return d.G.ReadData(7) != 0;
    }

    private static bool ProjectQuad(Draw d, int cur, out uint t1, out uint t2, out uint t3, out uint t4)
    {
        var g = d.G;
        g.Command(0x4b400006);
        t1 = g.ReadData(12);
        if ((int)g.ReadData(24) <= 0) { t2 = t3 = t4 = 0; return false; }
        t2 = g.ReadData(13); d.Vertex(0, cur, 3); t3 = g.ReadData(14);
        g.Command(0x4a180001); t4 = g.ReadData(14); g.Command(0x4b68002e);
        return d.Bounds(t1, t2, t3, t4) && g.ReadData(7) != 0;
    }

    /// <summary>8002e274 (types 10..15): RTPT; NCLIP; MAC0 &gt; 0: RTPS of corner 3, AVSZ4; a corner on screen; OTZ 0 skips;
    /// the link, then the four corners.</summary>
    private static void GenericQuad(Draw d, int count, int stride, int length, int size)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - size;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += size;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            if (!ProjectQuad(d, cur, out uint t1, out uint t2, out uint t3, out uint t4)) continue;
            d.Link(s3, length);
            d.P.Put32(s3 + 8, t1); d.P.Put32(s3 + 8 + stride, t2); d.P.Put32(s3 + 8 + 2 * stride, t3); d.P.Put32(s3 + 8 + 3 * stride, t4);
        }
        d.Packet = s3 + size;
    }

    /// <summary>8002f2e0 (type 1, FT3 lit): corners 0 and 1 stored when on screen whatever the facing; MAC0 &gt; 0: AVSZ3,
    /// corner 2; OTZ 0 skips; NCS of the work buffer's normal: +4 = the packet's code and the colour; the link.</summary>
    private static void TexturedTriangle(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x20; int t9 = d.WorkAt;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            prim = Next(d, prim); s3 += 0x20; t9 += 8;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            if (!ProjectTriangleLit(d, s3, 0x10, 0x18)) continue;
            bool known = d.WorkVector(0, t9 - 8); g.Command(0x4ac8041e);
            d.Colour(s3 + 4, (uint)d.P.Bytes[s3 + 7] << 24, d.P.State[s3 + 7] == GearPacketMemory.Known, 2, known);
            d.Link(s3, 7);
        }
        d.Packet = s3 + 0x20; d.WorkAt = t9;
    }

    /// <summary>8002ed20 (type 0, F3 lit): the corners stored when on screen; MAC0 &gt; 0: NCCS of the work buffer's normal with
    /// its command (RGBC): +4 = the command's code and the colour; the link (no OTZ test).</summary>
    private static void FlatTriangle(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x14; int a2 = d.WorkAt;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            prim = Next(d, prim); s3 += 0x14; a2 += 0xc;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            if (!ProjectTriangle(d, out uint t1, out uint t2, out uint t3, out int mac0)) continue;
            d.P.Put32(s3 + 8, t1); g.Command(0x4b58002d); d.P.Put32(s3 + 0xc, t2); d.P.Put32(s3 + 0x10, t3);
            if (mac0 <= 0) continue;
            uint command = d.WorkWord(a2 - 0xc, out bool word); bool known = d.WorkVector(0, a2 - 8) && word; g.WriteData(6, command); g.Command(0x4b08041b);
            d.Colour(s3 + 4, command, word, 2, known);
            d.Link(s3, 4);
        }
        d.Packet = s3 + 0x14; d.WorkAt = a2;
    }

    /// <summary>8002f4b4 (type 3, GT3 lit): corners 0 and 1 stored when on screen; MAC0 &gt; 0: AVSZ3, corner 2; OTZ 0 skips;
    /// NCT of the vertex normals: +4 = code and RGB0, +10 / +1c the FIFO's RGB1 / RGB2 (their CODE from RGBC).</summary>
    private static void GouraudTexturedTriangle(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x28;
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0); d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += 0x28;
            if (!ProjectTriangleLit(d, s3, 0x14, 0x20)) continue;
            d.Normal(0, cur, 0); d.Normal(1, cur, 1); d.Normal(2, cur, 2); g.Command(0x4ad80420);
            d.Colour(s3 + 4, (uint)d.P.Bytes[s3 + 7] << 24, d.P.State[s3 + 7] == GearPacketMemory.Known, 0);
            StoreFifo(d, 1, s3 + 0x10); StoreFifo(d, 2, s3 + 0x1c);
            d.Link(s3, 9);
        }
        d.Packet = s3 + 0x28;
    }

    private static void StoreFifo(Draw d, int fifo, int at, bool inputs = true)
    {
        uint v = d.G.Data[20 + fifo]; byte rgb = d.K.LightsKnown && inputs ? GearPacketMemory.Known : GearPacketMemory.Light;
        d.P.Put8(at, (byte)v, rgb); d.P.Put8(at + 1, (byte)(v >> 8), rgb); d.P.Put8(at + 2, (byte)(v >> 16), rgb);
        d.P.Put8(at + 3, (byte)(v >> 24), d.G.ColourCodeKnown[fifo] ? GearPacketMemory.Known : GearPacketMemory.ColourCode);
    }

    /// <summary>8002f6b4 (type 2, G3 lit): as 8002f4b4 with NCCT and the work buffer's command word (RGBC; the work cursor
    /// +4 per primitive): +4 = the command's code and RGB0, +c / +14 RGB1 / RGB2.</summary>
    private static void GouraudTriangle(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x1c; int s7 = d.WorkAt;
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0); d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s7 += 4; s3 += 0x1c;
            if (!ProjectTriangleLit(d, s3, 0x10, 0x18)) continue;
            d.Normal(0, cur, 0); d.Normal(1, cur, 1); uint command = d.WorkWord(s7 - 4, out bool word); d.Normal(2, cur, 2);
            g.WriteData(6, command); g.RgbcKnown = word; g.Command(0x4b18043f);
            d.Colour(s3 + 4, command, word, 0, word); StoreFifo(d, 1, s3 + 0xc, word); StoreFifo(d, 2, s3 + 0x14, word);
            d.Link(s3, 6);
        }
        d.Packet = s3 + 0x1c; d.WorkAt = s7;
    }

    /// <summary>8002f8d0 (type 8, F4 lit): MAC0 &gt; 0: RTPS of corner 3, AVSZ4; a corner on screen; OTZ 0 skips; NCCS of the
    /// work buffer's normal with its command; the four corners, +4 = the command's code and the colour; the link.</summary>
    private static void FlatQuad(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x18; int a2 = d.WorkAt;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += 0x18;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2); a2 += 0xc;
            if (!ProjectQuad(d, cur, out uint t1, out uint t2, out uint t3, out uint t4)) continue;
            uint command = d.WorkWord(a2 - 0xc, out bool word); bool known = d.WorkVector(0, a2 - 8) && word; g.WriteData(6, command); g.Command(0x4b08041b);
            d.P.Put32(s3 + 8, t1); d.P.Put32(s3 + 0xc, t2); d.P.Put32(s3 + 0x10, t3); d.P.Put32(s3 + 0x14, t4);
            d.Colour(s3 + 4, command, word, 2, known);
            d.Link(s3, 5);
        }
        d.Packet = s3 + 0x18; d.WorkAt = a2;
    }

    /// <summary>8002fae8 (type 9, FT4 lit): as 8002f8d0 with NCS of the work buffer's normal (cursor +8) and the packet's code.</summary>
    private static void TexturedQuad(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x28; int t9 = d.WorkAt;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += 0x28;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2); t9 += 8;
            if (!ProjectQuad(d, cur, out uint t1, out uint t2, out uint t3, out uint t4)) continue;
            bool known = d.WorkVector(0, t9 - 8); g.Command(0x4ac8041e);
            d.P.Put32(s3 + 8, t1); d.P.Put32(s3 + 0x10, t2); d.P.Put32(s3 + 0x18, t3); d.P.Put32(s3 + 0x20, t4);
            d.Colour(s3 + 4, (uint)d.P.Bytes[s3 + 7] << 24, d.P.State[s3 + 7] == GearPacketMemory.Known, 2, known);
            d.Link(s3, 9);
        }
        d.Packet = s3 + 0x28; d.WorkAt = t9;
    }

    /// <summary>80030750 (type 16, environment map): corners 0 and 1 stored when on screen; MAC0 &gt; 0: AVSZ3, corner 2; OTZ
    /// 0 skips; each corner's u / v = (MAC1 / MAC2 of RT x its vertex normal (MVMVA sf 1, no translation)) &gt;&gt; 6 + 40h; the link.</summary>
    private static void Environment(Draw d, int count)
    {
        var g = d.G; int prim = d.Prim; int s3 = d.Packet - 0x20;
        d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
        for (int a1 = count; ; )
        {
            d.Vertex(0, prim, 0);
            g.Command(0x4a280030);
            if (a1-- == 0) break;
            int cur = prim; prim = Next(d, prim); s3 += 0x20;
            d.Vertex(1, prim, 1); d.Vertex(2, prim, 2);
            if (!ProjectTriangleLit(d, s3, 0x10, 0x18)) continue;
            for (int k = 0; k < 3; k++)
            {
                d.Normal(0, cur, k); g.Command(0x4a486012);
                uint u = g.ReadData(25), v = g.ReadData(26);
                d.P.Put8(s3 + 0xc + 8 * k, (byte)((u >> 6) + 0x40)); d.P.Put8(s3 + 0xd + 8 * k, (byte)((v >> 6) + 0x40));
            }
            d.Link(s3, 7);
        }
        d.Packet = s3 + 0x20;
    }
}
