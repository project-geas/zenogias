// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno;

/// <summary>
/// The map's trees: billboards from the record's tree table (metadata +0x14, [8009c7ec]: 256 entries {offset from the table,
/// count} per terrain chunk, which 80085f58 relocates, then 8-byte records {x, y, z, 0}), drawn by the draw tasks' 8008615c
/// (playable 80071ab0, the scripted draw 80076a6c).
/// <para>8008615c: over the 5 x 5 chunks of the window (rows 8009c83c.., columns 8009c838.. of the 9 x 9 chunk table 8009d570
/// that 800981c8 builds about the camera target; 800980d4 runs after it in the same draw task and keeps 8009c838 / 8009c83c
/// at the target's chunk + 2 within the table, so the window is the chunks within two of the target's chunk as the previous
/// draw left it, <see cref="Keep"/>) whose loaded flag 8009d618 is not -1, rows first, each chunk's records in order, the
/// count 8009be04 starting at 0, 80099bfc draws each record while fewer than 0x200 are drawn: the record's x and z less the
/// camera target 8009be28 / 8009be30 (&gt;&gt; 12), taken the short way round the map (beyond 0x4000 the record's chunks &lt;&lt; 11),
/// z negated, rotated by the view 8009c808 (MVMVA 4a486012, no translation) plus the view's translation is the translation
/// of the matrix 8009a180 turned by RotMatrixZ(-roll 8009bd3c) (8004b18c at 80086298); RTPT of the corners (-0x18, -0x48, 0),
/// (0x18, -0x48, 0), (-0x18, 0, 0); a FLAG error (bit 31) skips the record, as do the first three x all outside 0..0x13f
/// (unsigned) or y all outside 0..0xd7, and SZ3 at or beyond 0xe00; RTPS of (0x18, 0, 0); the CLUT is the depth cue's
/// IR0 (0xfff at most) &gt;&gt; 8 into the sixteen CLUTs (0xf0, 0x1f0 + i) (80085fa8..80085fc0, 8009d478); the packet (the
/// template 80085fe0: POLY_FT4 code 0x2c, colour 0x80, texels (0, 0x40) (0x1f, 0x40) (0, 0x6f) (0x1f, 0x6f), page
/// GetTPage(0, 0, 0x380, 0x100)) is linked into slot SZ3 &gt;&gt; 4.</para>
/// <para>The loaded flags follow the chunk loads (80098cc0); the map is drawn here with every chunk loaded.</para>
/// </summary>
public sealed class WorldMapTrees
{
    public const uint Address = 0x8008615c, KeepAddress = 0x800980d4;
    public const int Limit = 0x200, DepthLimit = 0xe00, Window = 5;
    /// <summary>The template's draw word (GetTPage(0, 0, 0x380, 0x100)) and texels (80085fe0).</summary>
    public const ushort Page = 0x1e, Uv0 = 0x4000, Uv1 = 0x401f, Uv2 = 0x6f00, Uv3 = 0x6f1f;
    private static readonly (int X, int Y, int Z)[] Corners = [(-0x18, -0x48, 0), (0x18, -0x48, 0), (-0x18, 0, 0), (0x18, 0, 0)];
    private readonly WorldMapPackage _map;
    private readonly (short X, short Y, short Z)[][] _chunks = new (short, short, short)[256][];
    /// <summary>The window's chunk (8009c838 / 8009c83c less 2, in map chunks) as the last 800980d4 left it.</summary>
    public (int X, int Z)? Centre { get; private set; }

    public WorldMapTrees(WorldMapPackage map)
    {
        _map = map; Expect(map.Program);
        var table = map.Section("trees");
        if (table.Length < 256 * 8) throw new System.IO.InvalidDataException($"World-map {map.Configuration} tree table is {table.Length} bytes, under its 256 entries.");
        for (int chunk = 0; chunk < 256; chunk++)
        {
            int offset = BinaryPrimitives.ReadInt32LittleEndian(table[(chunk * 8)..]), count = BinaryPrimitives.ReadInt32LittleEndian(table[(chunk * 8 + 4)..]);
            var trees = _chunks[chunk] = new (short, short, short)[Math.Max(0, count)];
            if (count <= 0) continue;
            if (offset <= 0 || offset + count * 8 > table.Length) throw new System.IO.InvalidDataException($"World-map {map.Configuration} tree list {chunk} ({offset:x}, {count}) leaves its table.");
            for (int index = 0; index < count; index++)
            {
                var record = table.Slice(offset + index * 8, 8);
                trees[index] = (BinaryPrimitives.ReadInt16LittleEndian(record), BinaryPrimitives.ReadInt16LittleEndian(record[2..]), BinaryPrimitives.ReadInt16LittleEndian(record[4..]));
            }
        }
    }

    public IReadOnlyList<(short X, short Y, short Z)> Chunk(int chunk) => _chunks[chunk];

    /// <summary>The instruction words the constants are read from.</summary>
    private static void Expect(WorldMapProgram program) => program.Expect("tree draw",
        (0x80086160, 0x2404ffe8), (0x80086164, 0x2402ffb8), (0x80086168, 0x24030018), (0x80086298, 0x0c012c63), (0x8008629c, 0x00042023),
        (0x800862bc, 0x2a020010), (0x800863a0, 0x2a020005), (0x80099c44, 0x2a190200), (0x80099c6c, 0x2b0ec000), (0x80099c7c, 0x2b0e4000),
        (0x80099cf8, 0x4a486012), (0x80099d74, 0x4a280030), (0x80099d90, 0x2f0f0140), (0x80099db4, 0x2f0f00d8), (0x80099de0, 0x2dd80e00),
        (0x80099dfc, 0x4a180001), (0x80099e0c, 0x2df81000), (0x80085fa8, 0x240400f0), (0x80085fb0, 0x260501f0), (0x80086058, 0x2402002c),
        (0x80072d84, 0x24040800), (0x80072d88, 0x24040b00), (0x80072d94, 0x0c0122ac), (0x80072d98, 0x24050e80));

    /// <summary>The depth cue the trees' fog reads: the set-up's 80072bb0 runs InitGeom's registers through SetFogNearFar(near,
    /// 0xe80, H) at 80072d94, near 0xb00 when the exit code 8009d7cc (the record's, 80071ccc) is 2, else 0x800.</summary>
    public static GteDepthCue Cue(WorldMapPackage map) =>
        GteDepthCue.InitGeom.FogNearFar(map.Program.MapRecords[map.Configuration].ExitMode == 2 ? 0xb00 : 0x800, 0xe80, map.Program.Projection);

    /// <summary>800980d4 (after 8008615c in the draw task; the set-up's 80097c38 the same): the window follows the camera
    /// target's chunk (<paramref name="targetX"/>, <paramref name="targetZ"/> in 20.12).</summary>
    public void Keep(int targetX, int targetZ) => Centre = (targetX >> 23, targetZ >> 23);

    /// <summary>8008615c with the view 8009c808, the camera roll 8009bd3c, the target (map units), the projection H, the
    /// screen offset y and the depth cue: the drawn packets in link order.</summary>
    public void Draw(in BattlingMatrix view, int roll, int targetX, int targetZ, int h, int offsetY, GteDepthCue cue, List<WorldMapQuad> quads)
    {
        var centre = Centre ?? throw new InvalidOperationException("8008615c draws before 80097c38 built the chunk window.");
        var record = _map.Program.MapRecords[_map.Configuration];
        var local = _map.Program.BaseMatrixValue(); BattlingMath.RotMatrixZ(-(short)roll, ref local);
        var rotation = view with { Tx = 0, Ty = 0, Tz = 0 };
        int drawn = 0;
        for (int row = 0; row < Window; row++)
            for (int column = 0; column < Window; column++)
            {
                int cx = PsxMath.Mod(centre.X - 2 + column, record.ChunksX), cz = PsxMath.Mod(centre.Z - 2 + row, record.ChunksZ);
                foreach (var tree in _chunks[cz * record.ChunksX + cx])
                {
                    if (drawn >= Limit) break;
                    // 80099c64..80099ca8: below -0x4000 one map width is added, at or beyond 0x4000 one is taken off.
                    int dx = tree.X - targetX, dz = tree.Z - targetZ;
                    if (dx < -0x4000) dx += record.ChunksX << 11; if (dx >= 0x4000) dx -= record.ChunksX << 11;
                    if (dz < -0x4000) dz += record.ChunksZ << 11; if (dz >= 0x4000) dz -= record.ChunksZ << 11;
                    var moved = BattlingMath.ApplyShort(rotation, dx, tree.Y, -dz, false);
                    var matrix = new GteMatrix(local.M00, local.M01, local.M02, local.M10, local.M11, local.M12, local.M20, local.M21, local.M22,
                        unchecked(view.Tx + moved.X), unchecked(view.Ty + moved.Y), unchecked(view.Tz + moved.Z));
                    var c0 = FieldProjection.Rtps(matrix, Corners[0], h, WorldMapParticleDraw.OffsetX, offsetY);
                    var c1 = FieldProjection.Rtps(matrix, Corners[1], h, WorldMapParticleDraw.OffsetX, offsetY);
                    var c2 = FieldProjection.Rtps(matrix, Corners[2], h, WorldMapParticleDraw.OffsetX, offsetY, cue);
                    if (((c0.Flag | c1.Flag | c2.Flag) & 0x80000000) != 0) continue;
                    if ((uint)(c0.X & 0xffff) >= 0x140 && (uint)(c1.X & 0xffff) >= 0x140 && (uint)(c2.X & 0xffff) >= 0x140) continue;
                    if ((uint)c0.Y >= 0xd8 && (uint)c1.Y >= 0xd8 && (uint)c2.Y >= 0xd8) continue;
                    if (c2.Z >= DepthLimit) continue;
                    var c3 = FieldProjection.Rtps(matrix, Corners[3], h, WorldMapParticleDraw.OffsetX, offsetY);
                    int fog = Math.Min(cue.Ir0(FieldProjection.Divide(h, c3.Z)), 0xfff) >> 8;
                    quads.Add(new(c2.Z, (short)c0.X, (short)c0.Y, (short)c1.X, (short)c1.Y, (short)c2.X, (short)c2.Y, (short)c3.X, (short)c3.Y,
                        0x80, 0x80, 0x80, Page, (ushort)(0xf0 >> 4 | (0x1f0 + fog) << 6), Uv0, Uv1, Uv2, Uv3, false));
                    drawn++;
                }
            }
    }
}
