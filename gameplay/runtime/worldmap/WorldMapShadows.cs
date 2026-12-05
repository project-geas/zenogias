// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno;

/// <summary>
/// The map's ground shadows: 80074794(kind, place) appends {x &gt;&gt; 12, kind, z &gt;&gt; 12} to a ring of sixteen 8-byte
/// records ([8009d30c], count 8009be38, (count + 1) &amp; 0xf); the draw task's 800747dc (80071ab8) draws the count records from
/// the ring's start and clears the count. The callers are the movers' updates, each as its last step: the player task
/// (8008b274..8008b288, kind 0, +0x24 clear), the party members (8008bafc..8008bb10, kind 0, +0x24 clear), the leader's Gear
/// task (8008d34c..8008d388) and the party Gear tasks (8008dcac..8008dcec), kind 1 unless in phase 2 or, outside travel mode 2
/// (8009be10), carrying character 7 (8006f364 + task), and the Yggdrasil (80090670..800906a8, kind 2 in states 2, 8 and 0x10).
/// </summary>
public sealed class WorldMapShadows
{
    /// <summary>Kinds: a party member on foot, a Gear, the Yggdrasil.</summary>
    public const int Walker = 0, Gear = 1, Ship = 2;
    private readonly (short X, short Kind, short Z)[] _ring = new (short, short, short)[16];
    /// <summary>8009be38.</summary>
    public int Count { get; private set; }

    /// <summary>80074794(kind, place 20.12).</summary>
    public void Register(int kind, int x, int z) { _ring[Count] = ((short)(x >> 12), (short)kind, (short)(z >> 12)); Count = (Count + 1) & 0xf; }

    /// <summary>The records a draw reads (the count from the ring's start, map units) and the count cleared (800747dc's end,
    /// 80074e1c, only when the count is not 0).</summary>
    public List<(int Kind, int X, int Z)> Take()
    {
        var records = new List<(int Kind, int X, int Z)>();
        for (int index = 0; index < Count; index++) records.Add((_ring[index].Kind, _ring[index].X, _ring[index].Z));
        Count = 0; return records;
    }

    private static bool _verified;
    private static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("shadow draw",
            (0x80074814, 0x2403fff0), (0x80074818, 0x24020010), (0x80074a68, 0x24021800), (0x80074aec, 0x24021800), (0x80074af4, 0x24021000), (0x80074afc, 0x24024800),
            (0x80074da8, 0x28621000), (0x80074ac4, 0x3c048007), (0x80074ac8, 0x9484ee66), (0x8007465c, 0x2402002c), (0x80074638, 0x24160080), (0x80074634, 0x24170040),
            (0x80074664, 0x24020048), (0x8007463c, 0x241500f0), (0x80074640, 0x2414008f), (0x80074644, 0x241300ff), (0x8007464c, 0x24040120), (0x80074650, 0x240501fe),
            (0x800746a0, 0x24060380), (0x800746a4, 0x24070100), (0x80074654, 0x24020009), (0x80074a40, 0x10620007), (0x80074a50, 0x1062000a), (0x80074b04, 0x0c012773),
            (0x80074ad0, 0x0c012bfb), (0x80074adc, 0x0c0126b3), (0x800749ac, 0x0c024dd0), (0x80074998, 0x0c024e5e), (0x800749bc, 0x0c012920), (0x800749cc, 0x0c01235f),
            (0x80074cf0, 0x4a280030), (0x80074d80, 0x4a180001), (0x80074b90, 0x4a49e012), (0x80074c70, 0x4a480012), (0x800746b8, 0x0c010eff));
        _verified = true;
    }

    /// <summary>The template 80074594 writes into every packet: POLY_FT4 (code 0x2c, SetSemiTrans 80043bfc), colour
    /// (0x40, 0x40, 0x48), texels (0x80..0x8f, 0xf0..0xff), CLUT GetClut(0x120, 0x1fe), page GetTPage(0, 0, 0x380, 0x100).</summary>
    public const ushort Page = 0x1e, Clut = 0x1fe << 6 | 0x120 >> 4;

    /// <summary>
    /// 800747dc: each record's matrix stands on the ground: the ground height 80093978 and normal 80093740 at the place,
    /// row 0 = VectorNormal((0, 0, 0x1000) x normal), row 1 the normal, row 2 = VectorNormal(normal x row 0) (OuterProduct12
    /// 8004a480, VectorNormal 80048d7c); kind 1 scales it by 0x1800 (ScaleMatrix 80049dcc), kind 2 multiplies it by the base
    /// matrix 8009a180 turned by RotMatrixY(8006ee66, the Yggdrasil heading) (MulMatrix 80049acc) and scales it by (0x1800,
    /// 0x1000, 0x4800). The rotation is the view's (8009c808) times it (MVMVA per column), the translation the view applied to
    /// (x - target x, ground, target z - z) &gt;&gt; 12 (no wrap) plus the view's. RTPT of (-16, 0, 16), (16, 0, 16), (-16, 0, -16)
    /// (a FLAG error skips the record), RTPS of (16, 0, -16); the packet is linked at the smallest of the four depths when
    /// it is below 0x1000 (slot depth &gt;&gt; 4). Returns the packets in the GPU's order; the count is cleared.
    /// </summary>
    public void Draw(WorldMapPackage map, in BattlingMatrix view, int targetX, int targetZ, int shipHeading, int offsetY, List<WorldMapQuad> quads)
    {
        var program = map.Program; quads.Clear();
        if (Count == 0) return;
        Expect(program);
        var records = Take();
        foreach (var (kind, x, z) in records)
        {
            int px = x << 12, pz = z << 12;
            int ground = map.GroundHeight(px, pz);
            var normal = map.GroundNormal(px, pz);
            var n = new BattlingVector(normal.X, normal.Y, normal.Z);
            var side = BattlingMath.OuterProduct12(new BattlingVector(0, 0, 0x1000), n); BattlingMath.Normalize(side.X, side.Y, side.Z, out var row0);
            var front = BattlingMath.OuterProduct12(n, new BattlingVector(row0.X, row0.Y, row0.Z)); BattlingMath.Normalize(front.X, front.Y, front.Z, out var row2);
            var m = new BattlingMatrix { M00 = row0.X, M01 = row0.Y, M02 = row0.Z, M10 = normal.X, M11 = normal.Y, M12 = normal.Z, M20 = row2.X, M21 = row2.Y, M22 = row2.Z };
            if (kind == Gear) BattlingMath.ScaleMatrix(ref m, 0x1800, 0x1800, 0x1800);
            else if (kind == Ship)
            {
                var turned = program.BaseMatrixValue(); BattlingMath.RotMatrixY(shipHeading, ref turned);
                BattlingMath.MulMatrix0(m, turned, ref m);
                BattlingMath.ScaleMatrix(ref m, 0x1800, 0x1000, 0x4800);
            }
            var r = m; BattlingMath.MulMatrix0(view, m, ref r);
            var moved = BattlingMath.ApplyShort(view, (px - targetX) >> 12, ground >> 12, (targetZ - pz) >> 12, true);
            var matrix = new GteMatrix(r.M00, r.M01, r.M02, r.M10, r.M11, r.M12, r.M20, r.M21, r.M22, moved.X, moved.Y, moved.Z);
            var c0 = FieldProjection.Rtps(matrix, (-16, 0, 16), program.Projection, WorldMapParticleDraw.OffsetX, offsetY);
            var c1 = FieldProjection.Rtps(matrix, (16, 0, 16), program.Projection, WorldMapParticleDraw.OffsetX, offsetY);
            var c2 = FieldProjection.Rtps(matrix, (-16, 0, -16), program.Projection, WorldMapParticleDraw.OffsetX, offsetY);
            if (((c0.Flag | c1.Flag | c2.Flag) & 0x80000000) != 0) continue;
            var c3 = FieldProjection.Rtps(matrix, (16, 0, -16), program.Projection, WorldMapParticleDraw.OffsetX, offsetY);
            int depth = Math.Min(Math.Min(c0.Z, c1.Z), Math.Min(c2.Z, c3.Z));
            if (depth >= 0x1000) continue;
            quads.Add(new WorldMapQuad(depth, (short)c0.X, (short)c0.Y, (short)c1.X, (short)c1.Y, (short)c2.X, (short)c2.Y, (short)c3.X, (short)c3.Y,
                0x40, 0x40, 0x48, Page, Clut, 0xf080, 0xf08f, 0xff80, 0xff8f, true));
        }
        // The GPU's order: the far slot first; within a slot the packet linked last first.
        WorldMapQuadOrder.DrawOrder(quads);
    }
}
