// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno;

/// <summary>One particle packet 80089c78 links (a POLY_FT4 of 0x28 bytes): the particle, the screen corners (SXY of the
/// shape's four corners), the depth SZ3 of the fourth corner (its ordering-table slot is <see cref="Slot"/>), the colour
/// (+4..+6), the draw word (+0x16) and the four texel words (+0xc, +0x14, +0x1c, +0x24).</summary>
public readonly record struct WorldMapParticlePacket(int Index, int Depth, short X0, short Y0, short X1, short Y1, short X2, short Y2, short X3, short Y3,
    byte R, byte G, byte B, ushort Page, ushort Uv0, ushort Uv1, ushort Uv2, ushort Uv3)
{
    /// <summary>The ordering-table slot (SZ3 &gt;&gt; 4, 8008a234).</summary>
    public int Slot => Depth >> 4;
}

/// <summary>
/// 80089c78, the particles' draw (each draw task calls it after 80089748), reimplemented once for the cutscenes and the
/// playable map. For every particle with a shape (<see cref="WorldMapEffects"/>): the scale (+0x38, +0x3a, 0x1000) and the
/// base matrix 8009a180, turned by the roll +2 (RotMatrixZ 8004b18c) when bit 0 of +0x47 is set, scaled (ScaleMatrix
/// 80049dcc); the shape's four corners (short vectors at 8009b040 + shape * 32); the place (&gt;&gt; 12) less the camera target
/// 8009be28 in x and z, taken the short way round the map (80093534), z negated, rotated by the view 8009c808 (MVMVA, no
/// translation) and added to the view's translation: that is the matrix's translation. RTPT of the first three corners and
/// RTPS of the fourth (H the projection, offset (0xa0, 8009be0c)); a FLAG error (bit 31) skips the particle, as do all four
/// x at or right of 0x140, all four y at or below 0xd8, and a depth SZ3 at or beyond 0xc00. The packet takes the colour
/// +0x40..+0x42, the draw word +0x48, the texels 8009aff0 + shape * 8 (+0, +2, +4) and 8009aff6 + shape * 8, and is linked
/// into ordering-table slot SZ3 &gt;&gt; 4 of the draw buffer (each new packet in front of the slot's earlier ones).
/// <para>Side effect: every particle with a shape writes its scale vector into the scratch pad 1f800098..1f8000a3 (0x1000
/// at 1f8000a0), which the map scripts' kept place (opcode 4, 1f8000a0) shares.</para>
/// </summary>
public static class WorldMapParticleDraw
{
    public const uint Address = 0x80089c78;
    /// <summary>The screen offset x the map's geometry uses (SetGeomOffset 0xa0, 8007199c).</summary>
    public const int OffsetX = 0xa0;
    private static bool _verified;

    /// <summary>The instruction words this reimplementation reads its constants from (base matrix, shape and texel tables,
    /// the roll bit, the cull limits, the depth limit, the slot shift).</summary>
    public static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("particle draw",
            (0x80089c84, 0x3c05800a), (0x80089c88, 0x24a5c808), (0x80089cd8, 0x24a5a180), (0x80089d40, 0x26f7b040), (0x80089d68, 0x26d6aff0), (0x80089dd4, 0x24021000),
            (0x80089e28, 0x30420001), (0x80089e38, 0x0c012c63), (0x80089e44, 0x0c012773), (0x80089ee4, 0x2508b058), (0x80089f38, 0x0c024d4d), (0x80089fa4, 0x4a486012),
            (0x8008a04c, 0x4a280030), (0x8008a09c, 0x4a180001), (0x8008a0cc, 0x28420140), (0x8008a11c, 0x284200d8), (0x8008a170, 0x28420c00), (0x8008a1fc, 0x2508aff6),
            (0x8008a234, 0x00021103), (0x8008a238, 0x8cc30070));
        _verified = true;
    }

    /// <summary>80089c78 over the particles with the view 8009c808 (<paramref name="view"/>, its translation in map units),
    /// the camera target (<paramref name="targetX"/>, <paramref name="targetZ"/>: 8009be28 / 8009be30 &gt;&gt; 12), the
    /// projection H and the screen offset y. The drawn packets are added to <paramref name="packets"/> in particle order.
    /// Returns whether any particle had a shape (the scratch pad's 1f8000a0 then holds 0x1000, 0).</summary>
    public static bool Draw(WorldMapProgram program, WorldMapEffects effects, in BattlingMatrix view, int targetX, int targetZ, WorldMapPackage map, int h, int offsetY, List<WorldMapParticlePacket> packets)
    {
        Expect(program);
        var data = effects.Particles; bool any = false;
        var rotation = view with { Tx = 0, Ty = 0, Tz = 0 };
        for (int index = 0; index < WorldMapEffects.ParticleCount; index++)
        {
            int p = index * WorldMapEffects.ParticleSize, shape = BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(p + 6));
            if (shape == 0) continue;
            any = true;
            var local = program.BaseMatrixValue();
            if ((data[p + 0x47] & 1) != 0) BattlingMath.RotMatrixZ(BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(p + 2)), ref local);
            BattlingMath.ScaleMatrix(ref local, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 0x38)), BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 0x3a)), 0x1000);
            int dx = (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p + 8)) >> 12) - targetX, dz = (BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p + 0x10)) >> 12) - targetZ;
            WorldMapSeaObjects.WrapUnits(map, ref dx, ref dz);
            var moved = BattlingMath.ApplyShort(rotation, dx, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p + 0xc)) >> 12, -dz, false);
            var matrix = new GteMatrix(local.M00, local.M01, local.M02, local.M10, local.M11, local.M12, local.M20, local.M21, local.M22,
                unchecked(view.Tx + moved.X), unchecked(view.Ty + moved.Y), unchecked(view.Tz + moved.Z));
            (int X, int Y, int Z) Corner(int corner)
            {
                long at = 0x8009b040 + shape * 32 + corner * 8;
                return (program.Half(at), program.Half(at + 2), program.Half(at + 4));
            }
            var c0 = FieldProjection.Rtps(matrix, Corner(0), h, OffsetX, offsetY); var c1 = FieldProjection.Rtps(matrix, Corner(1), h, OffsetX, offsetY);
            var c2 = FieldProjection.Rtps(matrix, Corner(2), h, OffsetX, offsetY);
            if (((c0.Flag | c1.Flag | c2.Flag) & 0x80000000) != 0) continue;
            var c3 = FieldProjection.Rtps(matrix, Corner(3), h, OffsetX, offsetY);
            if ((c3.Flag & 0x80000000) != 0) continue;
            if (c0.X >= 0x140 && c1.X >= 0x140 && c2.X >= 0x140 && c3.X >= 0x140) continue;
            if (c0.Y >= 0xd8 && c1.Y >= 0xd8 && c2.Y >= 0xd8 && c3.Y >= 0xd8) continue;
            if (c3.Z >= 0xc00) continue;
            ushort Texel(long address) => (ushort)program.Half(address);
            packets.Add(new(index, c3.Z, (short)c0.X, (short)c0.Y, (short)c1.X, (short)c1.Y, (short)c2.X, (short)c2.Y, (short)c3.X, (short)c3.Y,
                data[p + 0x40], data[p + 0x41], data[p + 0x42], BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 0x48)),
                Texel(0x8009aff0 + shape * 8), Texel(0x8009aff2 + shape * 8), Texel(0x8009aff4 + shape * 8), Texel(0x8009aff6 + shape * 8)));
        }
        return any;
    }

    /// <summary>The packets in the order the GPU draws them: the ordering table from its far end (highest slot) to its near
    /// end, and within a slot the packet linked last first (each link puts the packet in front of the slot's list).</summary>
    public static void DrawOrder(List<WorldMapParticlePacket> packets) => packets.Sort((a, b) => a.Slot != b.Slot ? b.Slot.CompareTo(a.Slot) : b.Index.CompareTo(a.Index));

    /// <summary>The digest the oracle exports: SHA-1 (first 16 hex digits) of every packet in particle order as little-endian
    /// words {index, SZ3, x0, y0, x1, y1, x2, y2, x3, y3, r, g, b, draw word, uv0, uv1, uv2, uv3}.</summary>
    public static string Digest(IReadOnlyList<WorldMapParticlePacket> packets)
    {
        var bytes = new byte[packets.Count * 18 * 4]; int at = 0;
        void Put(int value) { BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), value); at += 4; }
        foreach (var k in packets)
        {
            Put(k.Index); Put(k.Depth); Put(k.X0); Put(k.Y0); Put(k.X1); Put(k.Y1); Put(k.X2); Put(k.Y2); Put(k.X3); Put(k.Y3);
            Put(k.R); Put(k.G); Put(k.B); Put(k.Page); Put(k.Uv0); Put(k.Uv1); Put(k.Uv2); Put(k.Uv3);
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..16].ToLowerInvariant();
    }
}
