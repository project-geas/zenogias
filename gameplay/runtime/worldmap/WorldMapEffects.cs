// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// The map's effect emitters and their particles, kept in the retail layout. The emitters are the record metadata's section
/// +0x18 ([8009bcc0], 800769b4..800769d0 / 800735c8..800735e4): 0x200 records of 0x54 bytes in groups of eight, which the
/// program changes in place. The particles are the 0x100 records of 0x4c bytes 80088f64 allocates ([8009bdf4]).
/// <para>Emitter: +0 its repeat words (the start copies them to +4: low half the frames between repeats, high half the
/// repeats left, used with flag 0x10), +8 the most particles, +0xa the live particles, +0xc the particle's life (low) and
/// shape (high) words, +0xe emitting while nonzero, +0x10 the spawn period and +0x12 its countdown, +0x14 / +0x16 / +0x18
/// the place (map units), +0x1c..+0x20 the angles, +0x24 and +0x2c two offsets (s16 x, y, z), +0x34 the speed, +0x38..+0x3c
/// the acceleration, +0x40 / +0x42 the two spreads, +0x44 the size and +0x48 its change, +0x4c the colour (its top byte the
/// flags: 0x80 on, 0x40 / 0x20 a flat second / first direction, 0x10 limited repeats, 8 / 4 fixed second / first spread,
/// 3 the blend), +0x50 the colour change.</para>
/// <para>Particle: +0 its emitter, +2 its roll, +4 its life, +6 its shape (0 free), +8..+0x10 the place (20.12), +0x18..+0x20
/// the velocity, +0x28..+0x30 the acceleration, +0x38 / +0x3a the size and +0x3c / +0x3e its change, +0x40 the colour and
/// +0x44 its change, +0x48 the draw word (0x9d | blend &lt;&lt; 5).</para>
/// </summary>
public sealed class WorldMapEffects
{
    public const int EmitterCount = 0x200, EmitterSize = 0x54, ParticleCount = 0x100, ParticleSize = 0x4c, GroupSize = 8;
    /// <summary>The routines reimplemented here: start, stop, release, the per-frame spawn and move and their table init.</summary>
    public const uint Init = 0x80088f64, Start = 0x80089160, Stop = 0x800894c8, Release = 0x80089514, Tick = 0x80089748, Move = 0x80089580;
    public readonly byte[] Emitters, Particles = new byte[ParticleCount * ParticleSize];
    private readonly WorldMapProgram _program;
    /// <summary>The s5 / fp registers 80089748 keeps from one emitter to the next (stored into each active emitter's +4).</summary>
    private int _delay, _repeats;

    private WorldMapEffects(WorldMapProgram program, byte[] emitters) { _program = program; Emitters = emitters; }

    /// <summary>The record's emitters (a copy of its metadata section +0x18, which the program changes in place).</summary>
    public static WorldMapEffects Load(WorldMapPackage package)
    {
        var section = package.Section("effects");
        if (section.Length < EmitterCount * EmitterSize) throw new InvalidDataException($"World-map {package.Configuration} effect section is {section.Length:x} bytes, not 0x200 emitters of 0x54.");
        package.Program.ExpectEffects();
        return new(package.Program, section[..(EmitterCount * EmitterSize)].ToArray());
    }

    private short H(byte[] data, int at) => BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(at));
    private void H(byte[] data, int at, int value) => BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(at), unchecked((short)value));
    private int W(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    private void W(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);

    /// <summary>80088f64: every emitter's +4 word, +0xa, +0x12 and its place and angles cleared; every particle's +4 and +6
    /// cleared (the rest of the allocation is left as the allocator gives it).</summary>
    public void Initialise()
    {
        for (int index = 0; index < EmitterCount; index++)
        {
            int e = index * EmitterSize;
            W(Emitters, e + 4, 0); foreach (int offset in new[] { 0xa, 0x12, 0x18, 0x16, 0x14, 0x20, 0x1e, 0x1c }) H(Emitters, e + offset, 0);
        }
        Array.Clear(Particles);
    }

    /// <summary>80089160: group <paramref name="group"/>'s eight emitters. When the group's first emitter is not on, each is
    /// turned on with no live particles, its countdown at its period and its repeats from +0. Then the place (+0x14..+0x1b,
    /// eight bytes copied: x, y, z and the caller's fourth halfword) and the angles (+0x1c..+0x20, the negated direction) are
    /// set, each zero when not given.</summary>
    public void StartGroup(int group, (short X, short Y, short Z, short W)? place, (short X, short Y, short Z)? direction)
    {
        bool on = (Emitters[group * GroupSize * EmitterSize + 0x4f] & 0x80) != 0;
        for (int member = 0; member < GroupSize; member++)
        {
            int e = (group * GroupSize + member) * EmitterSize;
            if (!on)
            {
                Emitters[e + 0x4f] |= 0x80; H(Emitters, e + 0xa, 0); H(Emitters, e + 0x12, H(Emitters, e + 0x10)); W(Emitters, e + 4, W(Emitters, e));
            }
            if (place is { } p) { H(Emitters, e + 0x14, p.X); H(Emitters, e + 0x16, p.Y); H(Emitters, e + 0x18, p.Z); H(Emitters, e + 0x1a, p.W); }
            else { W(Emitters, e + 0x14, 0); H(Emitters, e + 0x18, 0); }
            if (direction is { } d) { H(Emitters, e + 0x1c, -d.X); H(Emitters, e + 0x1e, -d.Y); H(Emitters, e + 0x20, -d.Z); }
            else { W(Emitters, e + 0x1c, 0); H(Emitters, e + 0x20, 0); }
        }
    }

    /// <summary>8008c1dc(group, mover, scratch): on terrain type 3 under the mover's place (80093f18) the group starts
    /// (80089160) at the place (+0x28..+0x30 &gt;&gt; 12) with the direction (0, heading +0x5c, 0); on any other terrain it stops
    /// (800894c8). <paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/> are 20.12.</summary>
    public void TerrainTrail(WorldMapPackage map, int group, int x, int y, int z, int heading)
    {
        var program = map.Program;
        program.Expect("terrain trail 8008c1dc", (0x8008c1fc, 0x0c024fc6), (0x8008c20c, 0x24030003), (0x8008c210, 0x14430015), (0x8008c250, 0x8e22005c), (0x8008c258, 0x0c022458), (0x8008c268, 0x0c022532));
        if ((short)map.TerrainType(x, z) == 3) StartGroup(group, ((short)(x >> 12), (short)(y >> 12), (short)(z >> 12), 0), (0, (short)heading, 0));
        else StopGroup(group);
    }

    /// <summary>The groups whose first emitter is on (flag 0x80 of +0x4f, set by 80089160): the groups emitting now.</summary>
    public System.Collections.Generic.IEnumerable<int> GroupsOn()
    {
        for (int group = 0; group < EmitterCount / GroupSize; group++) if ((Emitters[group * GroupSize * EmitterSize + 0x4f] & 0x80) != 0) yield return group;
    }

    /// <summary>800894c8: the group's eight emitters turned off (flag 0x80 cleared); their particles live on.</summary>
    public void StopGroup(int group) { for (int member = 0; member < GroupSize; member++) Emitters[(group * GroupSize + member) * EmitterSize + 0x4f] &= 0x7f; }

    /// <summary>80089514: every live particle of the group's emitters has its life set to 0 (freed on the next move).</summary>
    public void ReleaseGroup(int group)
    {
        for (int index = 0; index < ParticleCount; index++)
        {
            int p = index * ParticleSize, emitter = H(Particles, p);
            if (emitter >= group * GroupSize && emitter < group * GroupSize + GroupSize && H(Particles, p + 6) != 0) H(Particles, p + 4, 0);
        }
    }

    /// <summary>
    /// 80089748 (each draw task calls it before drawing the particles): every emitter that is on counts down its repeats
    /// (flag 0x10: the delay +4, then a repeat; none left turns it off) and its spawn countdown +0x12; at zero the countdown
    /// restarts at +0x10 and, while +0xe is set and fewer than +8 particles live, the first free particle is born: its place is
    /// the emitter's place plus its first offset (RotMatrixYXZ 8004a92c of the angles, ApplyMatrixSV 80049cec) plus a random
    /// direction (three kernel draws, 0x800 either side; flag 0x20 keeps it flat, the draw skipped; VectorNormal 80048d7c)
    /// times the first spread (fixed with flag 4, else a draw modulo +0x40); its velocity points (VectorNormal) from there to
    /// the second offset plus a second random direction times the second spread (flags 0x40 and 8, +0x42), at the speed +0x34;
    /// its roll is ratan2 (8004b32c) of that direction's y and x; the rest is copied. Then 80089580 moves every live
    /// particle.
    /// </summary>
    public void Frame(Func<int> random, BattlingArctangent arctangent)
    {
        for (int index = 0; index < EmitterCount; index++)
        {
            int e = index * EmitterSize, flags = Emitters[e + 0x4f];
            if ((flags & 0x80) == 0) continue;
            if ((flags & 0x10) != 0)
            {
                int word = W(Emitters, e + 4); _repeats = word >> 16; _delay = (short)word;
                if (_delay != 0) { _delay--; Store(e); continue; }
                if (_repeats == 0) { Emitters[e + 0x4f] = (byte)(flags ^ 0x80); Store(e); continue; }
                _repeats--;
            }
            int countdown = H(Emitters, e + 0x12);
            if (countdown != 0) { H(Emitters, e + 0x12, countdown - 1); Store(e); continue; }
            H(Emitters, e + 0x12, H(Emitters, e + 0x10));
            int most = H(Emitters, e + 8);
            if (H(Emitters, e + 0xe) == 0 || most <= 0 || H(Emitters, e + 0xa) >= most) { Store(e); continue; }
            int free = -1;
            for (int slot = 0; slot < ParticleCount; slot++) if (H(Particles, slot * ParticleSize + 6) == 0) { free = slot; break; }
            if (free >= 0) Spawn(index, flags, free * ParticleSize, random, arctangent);
            Store(e);
        }
        MoveParticles();
    }

    private void Store(int e) => W(Emitters, e + 4, unchecked(_repeats << 16 | _delay));

    private void Spawn(int index, int flags, int p, Func<int> random, BattlingArctangent arctangent)
    {
        int e = index * EmitterSize;
        H(Particles, p, index); W(Particles, p + 4, W(Emitters, e + 0xc));
        var turn = new BattlingMatrix();
        BattlingMath.RotMatrixYXZ(H(Emitters, e + 0x1c), H(Emitters, e + 0x1e), H(Emitters, e + 0x20), ref turn);
        BattlingDirection Direction(bool flat)
        {
            int y = flat ? 0 : (random() & 0xfff) - 0x800, x = (random() & 0xfff) - 0x800, z = (random() & 0xfff) - 0x800;
            BattlingMath.Normalize(x, y, z, out var normal); return normal;
        }
        int Spread(bool fixedSpread, int offset)
        {
            int spread = (ushort)H(Emitters, e + offset);
            if (fixedSpread) return spread;
            if (spread == 0) throw new InvalidOperationException($"World-map emitter {index} divides a draw by a zero spread (80089748 traps).");
            return random() % spread;
        }
        int px = H(Emitters, e + 0x14) << 12, py = H(Emitters, e + 0x16) << 12, pz = H(Emitters, e + 0x18) << 12;
        var first = BattlingMath.ApplyShort(turn, H(Emitters, e + 0x24), H(Emitters, e + 0x26), H(Emitters, e + 0x28), false);
        var one = Direction((flags & 0x20) != 0); int spreadOne = Spread((flags & 4) != 0, 0x40);
        unchecked
        {
            int x = one.X * spreadOne + (first.X << 12) + px, y = one.Y * spreadOne + (first.Y << 12) + py, z = one.Z * spreadOne + (first.Z << 12) + pz;
            W(Particles, p + 8, x); W(Particles, p + 0xc, y); W(Particles, p + 0x10, z);
            var second = BattlingMath.ApplyShort(turn, H(Emitters, e + 0x2c), H(Emitters, e + 0x2e), H(Emitters, e + 0x30), false);
            var two = Direction((flags & 0x40) != 0); int spreadTwo = Spread((flags & 8) != 0, 0x42);
            int tx = (two.X * spreadTwo + (second.X << 12) + px - x) >> 12, ty = (two.Y * spreadTwo + (second.Y << 12) + py - y) >> 12, tz = (two.Z * spreadTwo + (second.Z << 12) + pz - z) >> 12;
            BattlingMath.Normalize(tx, ty, tz, out var heading);
            int speed = W(Emitters, e + 0x34);
            W(Particles, p + 0x18, heading.X * speed >> 12); W(Particles, p + 0x1c, heading.Y * speed >> 12); W(Particles, p + 0x20, heading.Z * speed >> 12);
            H(Particles, p + 2, arctangent.Atan2(heading.Y, heading.X));
        }
        W(Particles, p + 0x28, H(Emitters, e + 0x38)); W(Particles, p + 0x2c, H(Emitters, e + 0x3a)); W(Particles, p + 0x30, H(Emitters, e + 0x3c));
        W(Particles, p + 0x40, W(Emitters, e + 0x4c)); W(Particles, p + 0x44, W(Emitters, e + 0x50));
        W(Particles, p + 0x38, W(Emitters, e + 0x44)); W(Particles, p + 0x3c, W(Emitters, e + 0x48));
        H(Particles, p + 0x48, (flags & 3) << 5 | 0x9d);
        H(Emitters, e + 0xa, H(Emitters, e + 0xa) + 1);
    }

    /// <summary>80089580: every particle with a shape: while its life is above 0 it counts down, moves by its velocity,
    /// which grows by its acceleration, its colour channels (bytes 0..2) change by the signed bytes of +0x44 within 0..0xff
    /// and its size by +0x3c / +0x3e; at life 0 its emitter's live count drops and the particle is freed.</summary>
    private void MoveParticles()
    {
        for (int index = 0; index < ParticleCount; index++)
        {
            int p = index * ParticleSize;
            if (H(Particles, p + 6) == 0) continue;
            if (H(Particles, p + 4) <= 0)
            {
                int e = H(Particles, p) * EmitterSize; H(Emitters, e + 0xa, H(Emitters, e + 0xa) - 1);
                H(Particles, p, 0); W(Particles, p + 4, 0); continue;
            }
            unchecked
            {
                H(Particles, p + 4, H(Particles, p + 4) - 1);
                for (int axis = 0; axis < 3; axis++)
                {
                    int velocity = W(Particles, p + 0x18 + axis * 4);
                    W(Particles, p + 8 + axis * 4, W(Particles, p + 8 + axis * 4) + velocity);
                    W(Particles, p + 0x18 + axis * 4, velocity + W(Particles, p + 0x28 + axis * 4));
                }
                int colour = W(Particles, p + 0x40), change = W(Particles, p + 0x44), mixed = colour & unchecked((int)0xff000000);
                for (int channel = 0; channel < 3; channel++)
                    mixed |= Math.Clamp((colour >> channel * 8 & 0xff) + (sbyte)(change >> channel * 8), 0, 0xff) << channel * 8;
                W(Particles, p + 0x40, mixed);
                H(Particles, p + 0x38, H(Particles, p + 0x38) + H(Particles, p + 0x3c)); H(Particles, p + 0x3a, H(Particles, p + 0x3a) + H(Particles, p + 0x3e));
            }
        }
    }

    /// <summary>The live particles (shape nonzero).</summary>
    public int Live { get { int live = 0; for (int index = 0; index < ParticleCount; index++) if (H(Particles, index * ParticleSize + 6) != 0) live++; return live; } }

    /// <summary>The digests the cutscene oracle exports: SHA-1 (first 16 hex digits) of the emitters, with +4 cleared where
    /// flag 0x10 is not set (80089c1c stores the registers another emitter left there; nothing reads it) and +0x1a cleared
    /// (80089160 copies the caller's fourth place halfword there; nothing reads it), and of the particles.</summary>
    public (string Emitters, string Particles) Digests()
    {
        var emitters = (byte[])Emitters.Clone();
        for (int index = 0; index < EmitterCount; index++)
        {
            if ((emitters[index * EmitterSize + 0x4f] & 0x10) == 0) Array.Clear(emitters, index * EmitterSize + 4, 4);
            Array.Clear(emitters, index * EmitterSize + 0x1a, 2);
        }
        static string Hash(byte[] data) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(data))[..16].ToLowerInvariant();
        return (Hash(emitters), Hash(Particles));
    }
}
