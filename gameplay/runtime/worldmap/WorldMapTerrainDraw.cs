// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno;

/// <summary>One textured three-point primitive (POLY_FT3, the terrain's: code 0x24, colour 0x80, 80097934..8009793c) the
/// terrain draw links: its screen corners, the depth it is linked at (slot <c>Depth &gt;&gt; 4</c>), the draw word (texture page),
/// the CLUT word and the three texels.</summary>
public readonly record struct WorldMapTriangle(int Depth, short X0, short Y0, short X1, short Y1, short X2, short Y2, ushort Page, ushort Clut, ushort Uv0, ushort Uv1, ushort Uv2);

/// <summary>
/// The map's terrain as the draw tasks draw it every frame (playable 80071b14 / 80071b30; the cutscene draws 80076ac8 / 80076ae4,
/// 800779f8 / 80077a14, 800789f4 / 80078a10), converted once.
/// <para>800983a0 (<see cref="Visibility"/>): the matrix is CompMatrix (8004931c) of the view 8009c808 and 8009d534 (the base
/// matrix 8009a180, copied by the window start 80097bc0 / 80097cb8). Over the 5 x 5 chunks about the camera target's chunk (x from
/// -((target x &gt;&gt; 12) &amp; 0x7ff) - 0x1000 in 0x800 steps, z from ((target z &gt;&gt; 12) &amp; 0x7ff) + 0x1000 down in 0x800 steps, the
/// draw space's z negated) 800987ac tests the chunk's square (y 0) against four planes: each corner is MVMVA'd with the matrix
/// and its translation, each plane (OuterProduct0 8004a4d8 of the program's vectors 8009bb4c..8009bb9c, 80098044: x and z of
/// 8009c828 and 8009c844, y and z of 8009c874 and 8009c7f0) takes its two components (32-bit products, the sum &gt;&gt; 12), and a
/// plane counts the square's edges whose ends are both negative: four on any plane (every corner outside) is -1 (hidden), no
/// edge on any plane is 1, else 0. The chunk's word 8009d618 is the result; a hidden or whole chunk gives its four tiles the
/// same, a partial one tests each 0x400 tile the same way (8009d650: tiles 0..3 as two words). Then the tiles of the quadrant
/// the target stands in (bit 0 x &gt;= 0x400 in the chunk, bit 1 z) are ORed with the table 8009b7a8 (four of 25 x 4 halves, -1
/// hiding the window's far tiles).</para>
/// <para>8009932c (<see cref="Draw"/>): the same matrix; the chunks of the window (the table 8009d570 about the kept window,
/// 800980d4, the target's chunk) whose word is not -1, rows then columns; a chunk with a hidden tile draws only its others,
/// else all four, each by 80099708 (the tile's 9 x 9 vertices: x from the tile's corner in 0x80 steps, z down in 0x80 steps, y
/// the word's height byte (signed) * 8, plus for a word with bit 0x1000 the wave (sin(clock + column * 0x200) * 2 sin(phase +
/// row * 0x200)) &gt;&gt; 20, the clock 8009c5bc and the phase 8009c618, kept as 16 bits) and 8009980c: each cell while fewer than
/// 0x7fe triangles are drawn this frame is two triangles; the cell's word gives the texels (u bits 16..19, v bits 20..23 in
/// 16-texel steps, mirrored by bits 13..14), the page (bits 8..10 through the table 8009cd54), the CLUT row (bit 11) and the
/// diagonal (bit 15). RTPT of (c0, c1 or c3 on the diagonal, c2), then (c1, c3, c2 or c0): a FLAG error skips the rest of the
/// cell; a triangle whose three x (low 16 bits) are all 0x140 or more or three y all 0xd8 or more (unsigned), whose farthest SZ is
/// 0xf00 or more or whose NCLIP is not positive is skipped; the CLUT is the fog table 8009ccb4 at IR0 (0xfff at most) &gt;&gt; 7, the
/// second 32 for the word's bit 11; the triangle is linked into slot (farthest SZ) &gt;&gt; 4.</para>
/// <para>The fog CLUTs (800979c8, at the set-up): the record's CLUT rows (0, 0x1e0) and (0, 0x1e1) blended toward the fog colour
/// 8009bb48 in 32 steps (800931d8) into rows 0x1b0..0x1cf and 0x1d0..0x1ef; the table 8009ccb4 is GetClut(0, 0x1b0 + i).</para>
/// </summary>
public sealed class WorldMapTerrainDraw
{
    public const uint VisibilityAddress = 0x800983a0, DrawAddress = 0x8009932c;
    public const int TriangleLimit = 0x7fe, DepthLimit = 0xf00, Window = 5, FogLevels = 32, FogRow = 0x1b0;
    private readonly WorldMapPackage _map;
    private readonly (int A, int B)[] _planes = new (int, int)[4];
    private readonly short[] _quadrants = new short[4 * 25 * 4];
    private readonly ushort[] _pages = new ushort[7];
    /// <summary>8009d618: the window's chunk words (-1 hidden, 0 partly, 1 whole) as the last <see cref="Visibility"/> left them.</summary>
    public readonly short[] Chunks = new short[25];
    /// <summary>8009d650: the window's tile words (four per chunk, -1 hidden), the quadrant table ORed in.</summary>
    public readonly short[] Tiles = new short[100];

    public WorldMapTerrainDraw(WorldMapPackage map)
    {
        _map = map; var program = map.Program; Expect(program);
        int Word(long address) => unchecked((int)program.Code(address));
        short Half(long address) => unchecked((short)(program.Code(address & ~3L) >> (int)((address & 2) * 8)));
        BattlingVector Vector(long address) => new(Word(address), Word(address + 4), Word(address + 8));
        // 80098044: four planes by OuterProduct0 (8004a4d8) of the program's vectors.
        var p1 = BattlingMath.OuterProduct0(Vector(0x8009bb6c), Vector(0x8009bb4c));
        var p2 = BattlingMath.OuterProduct0(Vector(0x8009bb4c), Vector(0x8009bb7c));
        var p3 = BattlingMath.OuterProduct0(Vector(0x8009bb8c), Vector(0x8009bb5c));
        var p4 = BattlingMath.OuterProduct0(Vector(0x8009bb5c), Vector(0x8009bb9c));
        _planes[0] = (p1.X, p1.Z); _planes[1] = (p2.X, p2.Z); _planes[2] = (p3.Y, p3.Z); _planes[3] = (p4.Y, p4.Z);
        for (int index = 0; index < _quadrants.Length; index++) _quadrants[index] = Half(0x8009b7a8 + index * 2);
        // 80097b1c..80097b80: GetTPage(1, 0, 0x200 + 0x80 k, 0) for k 0..3 and GetTPage(1, 0, 0x180 + 0x80 (k - 4), 0x100) for 4..6.
        for (int k = 0; k < 7; k++) _pages[k] = k < 4 ? TPage(0x200 + 0x80 * k, 0) : TPage(0x180 + 0x80 * (k - 4), 0x100);
    }

    private static ushort TPage(int x, int y) => (ushort)(1 << 7 | (y & 0x100) >> 4 | (x & 0x3ff) >> 6 | (y & 0x200) << 2);

    private static void Expect(WorldMapProgram program)
    {
        program.Expect("terrain draw",
            (0x800984a4, 0x304207ff), (0x800984ac, 0x2442f000), (0x8009857c, 0x24420800), (0x800987c0, 0x4a480012), (0x80098960, 0x24030004),
            (0x800986f4, 0x28420400), (0x80098728, 0x2463b7a8), (0x800998cc, 0x2d3807fe), (0x80099910, 0x4a280030), (0x8009992c, 0x2f0f0140),
            (0x80099950, 0x2f0f00d8), (0x800999a0, 0x2db80f00), (0x800999ac, 0x4b400006), (0x800999c4, 0x2dd81000), (0x800999e8, 0x000e71c3),
            (0x80099a28, 0x3c0a0700), (0x80099770, 0x30621000), (0x80099794, 0x00031d43), (0x800997b0, 0x00021143), (0x800997c4, 0x24e70080),
            (0x800997dc, 0x258cff80), (0x80097934, 0x24060024), (0x8009793c, 0x24050080), (0x80097930, 0x24070007), (0x80097b1c, 0x24040001),
            (0x80097b48, 0x24100180), (0x80097b4c, 0x24130100), (0x80097a54, 0x240301e0), (0x80097ab4, 0x240201b0), (0x80097a84, 0x24060020),
            (0x80099444, 0x2442f000), (0x80099460, 0x2442f000));
    }

    /// <summary>The terrain matrix: CompMatrix(view 8009c808, 8009d534 = the base matrix 8009a180).</summary>
    public BattlingMatrix Matrix(in BattlingMatrix view)
    {
        BattlingMath.Compose(view, _map.Program.BaseMatrixValue(), out var matrix);
        return matrix;
    }

    /// <summary>800987ac: -1 when every corner of the square (x, z pairs in the draw space, y 0) is outside one plane, 1 when no
    /// edge is outside any plane, else 0.</summary>
    private int Square(in BattlingMatrix matrix, ReadOnlySpan<(int X, int Z)> corners)
    {
        Span<int> mx = stackalloc int[4], my = stackalloc int[4], mz = stackalloc int[4];
        for (int corner = 0; corner < 4; corner++)
        {
            var v = BattlingMath.ApplyShort(matrix, corners[corner].X, 0, corners[corner].Z, true);
            mx[corner] = v.X; my[corner] = v.Y; mz[corner] = v.Z;
        }
        int outside = 0;
        Span<int> d = stackalloc int[4];
        for (int plane = 0; plane < 4; plane++)
        {
            var (a, b) = _planes[plane];
            for (int corner = 0; corner < 4; corner++)
                d[corner] = plane < 2 ? unchecked(mx[corner] * a + mz[corner] * b) >> 12 : unchecked(my[corner] * a + mz[corner] * b) >> 12;
            // The edges 0-1, 1-3, 3-2 and 2-0 with both ends negative.
            int count = (d[0] < 0 && d[1] < 0 ? 1 : 0) + (d[1] < 0 && d[3] < 0 ? 1 : 0) + (d[3] < 0 && d[2] < 0 ? 1 : 0) + (d[2] < 0 && d[0] < 0 ? 1 : 0);
            if (count == 4) return -1;
            outside |= count;
        }
        return outside == 0 ? 1 : 0;
    }

    /// <summary>800983a0 with the view 8009c808 and the camera target 8009be28 / 8009be30 (20.12).</summary>
    public void Visibility(in BattlingMatrix view, int targetX, int targetZ)
    {
        var matrix = Matrix(view);
        int x0 = -((targetX >> 12) & 0x7ff) - 0x1000, z = ((targetZ >> 12) & 0x7ff) + 0x1000;
        Span<(int X, int Z)> corners = stackalloc (int, int)[4];
        for (int row = 0; row < Window; row++, z -= 0x800)
        {
            int x = x0;
            for (int column = 0; column < Window; column++, x += 0x800)
            {
                int at = row * Window + column;
                short X(int value) => (short)value;
                corners[0] = (X(x), X(z)); corners[1] = (X(x + 0x800), X(z)); corners[2] = (X(x), X(z - 0x800)); corners[3] = (X(x + 0x800), X(z - 0x800));
                int whole = Square(matrix, corners);
                Chunks[at] = (short)whole;
                if (whole != 0) { Tiles[at * 4] = Tiles[at * 4 + 1] = Tiles[at * 4 + 2] = Tiles[at * 4 + 3] = (short)whole; continue; }
                short hx = X(x + 0x400), hz = X(z - 0x400), fx = X(x + 0x800), fz = X(z - 0x800);
                corners[0] = (X(x), X(z)); corners[1] = (hx, X(z)); corners[2] = (X(x), hz); corners[3] = (hx, hz); Tiles[at * 4] = (short)Square(matrix, corners);
                corners[0] = (hx, X(z)); corners[1] = (fx, X(z)); corners[2] = (hx, hz); corners[3] = (fx, hz); Tiles[at * 4 + 1] = (short)Square(matrix, corners);
                corners[0] = (X(x), hz); corners[1] = (hx, hz); corners[2] = (X(x), fz); corners[3] = (hx, fz); Tiles[at * 4 + 2] = (short)Square(matrix, corners);
                corners[0] = (hx, hz); corners[1] = (fx, hz); corners[2] = (hx, fz); corners[3] = (fx, fz); Tiles[at * 4 + 3] = (short)Square(matrix, corners);
            }
        }
        // 800986dc..80098770: the target's quadrant of its chunk picks the table that hides the window's far tiles.
        int quadrant = (((targetX >> 12) & 0x7ff) >= 0x400 ? 1 : 0) | (((targetZ >> 12) & 0x7ff) >= 0x400 ? 2 : 0);
        for (int index = 0; index < Tiles.Length; index++) Tiles[index] |= _quadrants[quadrant * 100 + index];
    }

    /// <summary>8009932c with the view, the camera target (20.12), the window's chunk (800980d4's), the draw clock and wave phase,
    /// H, the screen offset y and the depth cue: the linked triangles in link order (at most 0x7fe).</summary>
    public void Draw(in BattlingMatrix view, int targetX, int targetZ, (int X, int Z) centre, int clock, int phase, int h, int offsetY, GteDepthCue cue, List<WorldMapTriangle> triangles)
    {
        triangles.Clear();
        var record = _map.Program.MapRecords[_map.Configuration];
        var m = Matrix(view);
        var matrix = new GteMatrix(m.M00, m.M01, m.M02, m.M10, m.M11, m.M12, m.M20, m.M21, m.M22, m.Tx, m.Ty, m.Tz);
        int x0 = -((targetX >> 12) & 0x7ff) - 0x1000, z = ((targetZ >> 12) & 0x7ff) + 0x1000;
        var vx = new int[81]; var vy = new int[81]; var vz = new int[81];
        for (int row = 0; row < Window; row++, z -= 0x800)
        {
            int x = x0;
            for (int column = 0; column < Window; column++, x += 0x800)
            {
                int at = row * Window + column;
                if (Chunks[at] == -1) continue;
                int cx = PsxMath.Mod(centre.X - 2 + column, record.ChunksX), cz = PsxMath.Mod(centre.Z - 2 + row, record.ChunksZ);
                var chunk = _map.TerrainChunk(cz * record.ChunksX + cx);
                bool hidden = Tiles[at * 4] == -1 || Tiles[at * 4 + 1] == -1 || Tiles[at * 4 + 2] == -1 || Tiles[at * 4 + 3] == -1;
                for (int tile = 0; tile < 4; tile++)
                {
                    if (hidden && Tiles[at * 4 + tile] == -1) continue;
                    int tx = (short)(x + (tile & 1) * 0x400), tz = (short)(z - (tile >> 1) * 0x400);
                    Tile(chunk.Slice(tile * 0x144, 0x144), tx, tz, clock, phase, matrix, h, offsetY, cue, vx, vy, vz, triangles);
                }
            }
        }
    }

    /// <summary>80099708 and 8009980c over one tile's 9 x 9 words.</summary>
    private void Tile(ReadOnlySpan<byte> tile, int x0, int z0, int clock, int phase, GteMatrix matrix, int h, int offsetY, GteDepthCue cue, int[] vx, int[] vy, int[] vz, List<WorldMapTriangle> triangles)
    {
        Span<uint> words = stackalloc uint[81];
        for (int index = 0; index < 81; index++) words[index] = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tile[(index * 4)..]);
        for (int row = 0; row < 9; row++)
        {
            int wave = unchecked(BattlingMath.Sin(phase + (row << 9)) * 2);
            for (int column = 0; column < 9; column++)
            {
                uint word = words[row * 9 + column]; int index = row * 9 + column;
                int y = unchecked((int)(word << 24) >> 21);
                if ((word & 0x1000) != 0) y = unchecked((BattlingMath.Sin(clock + (column << 9)) * wave >> 20) + y);
                vx[index] = (short)(x0 + column * 0x80); vy[index] = (short)y; vz[index] = (short)(z0 - row * 0x80);
            }
        }
        for (int row = 0; row < 8; row++)
            for (int column = 0; column < 8; column++)
            {
                if (triangles.Count >= TriangleLimit) return;
                uint word = words[row * 9 + column];
                int c0 = row * 9 + column, c1 = c0 + 1, c2 = c0 + 9, c3 = c0 + 10;
                int b = (int)((word >> 12) & 0xf0 | (word >> 8) & 0xf000);
                (int s0, int s1, int s2, int s3) = ((word >> 13) & 3) switch
                {
                    0 => (b, b + 0xf, b + 0xf00, b + 0xf0f),
                    1 => (b + 0xf, b, b + 0xf0f, b + 0xf00),
                    2 => (b + 0xf00, b + 0xf0f, b, b + 0xf),
                    _ => (b + 0xf0f, b + 0xf00, b + 0xf, b),
                };
                bool diagonal = (word & 0x8000) != 0;
                int page = (int)(word >> 8 & 7);
                if (page >= _pages.Length) throw new System.IO.InvalidDataException($"Terrain word {word:x8} names page 7, past the seven-entry table 8009cd54 (8009980c reads a stray scratch half).");
                int fogRow = (word & 0x800) != 0 ? FogLevels : 0;
                // The first triangle (c0, c1 or c3, c2); a FLAG error ends the cell, a culled triangle leaves the second.
                if (!Triangle(c0, diagonal ? c3 : c1, c2, s0, diagonal ? s3 : s1, s2, out bool error)) { if (error) continue; }
                Triangle(c1, c3, diagonal ? c0 : c2, s1, s3, diagonal ? s0 : s2, out _);

                bool Triangle(int a, int bIndex, int c, int ua, int ub, int uc, out bool flagError)
                {
                    var p0 = FieldProjection.Rtps(matrix, (vx[a], vy[a], vz[a]), h, WorldMapParticleDraw.OffsetX, offsetY);
                    var p1 = FieldProjection.Rtps(matrix, (vx[bIndex], vy[bIndex], vz[bIndex]), h, WorldMapParticleDraw.OffsetX, offsetY);
                    var p2 = FieldProjection.Rtps(matrix, (vx[c], vy[c], vz[c]), h, WorldMapParticleDraw.OffsetX, offsetY, cue);
                    flagError = ((p0.Flag | p1.Flag | p2.Flag) & 0x80000000) != 0;
                    if (flagError) return false;
                    if ((uint)(p0.X & 0xffff) >= 0x140 && (uint)(p1.X & 0xffff) >= 0x140 && (uint)(p2.X & 0xffff) >= 0x140) return false;
                    if ((uint)p0.Y >= 0xd8 && (uint)p1.Y >= 0xd8 && (uint)p2.Y >= 0xd8) return false;
                    int depth = Math.Max(p0.Z, Math.Max(p1.Z, p2.Z));
                    if (depth >= DepthLimit) return false;
                    int Pack(GteProjection p) => (p.X & 0xffff) | p.Y << 16;
                    if (BattlingMath.NormalClip(Pack(p0), Pack(p1), Pack(p2)) <= 0) return false;
                    int ir0 = Math.Min(cue.Ir0(FieldProjection.Divide(h, p2.Z)), 0xfff);
                    ushort clut = (ushort)((FogRow + fogRow + (ir0 >> 7)) << 6);
                    triangles.Add(new(depth, (short)p0.X, (short)p0.Y, (short)p1.X, (short)p1.Y, (short)p2.X, (short)p2.Y, _pages[page], clut, (ushort)ua, (ushort)ub, (ushort)uc));
                    return true;
                }
            }
    }

    /// <summary>800979c8's fog CLUTs: rows (0, 0x1e0) and (0, 0x1e1) of <paramref name="vram"/> blended toward the fog colour (the
    /// program's bytes 8009bb48..8009bb4a) in 32 steps by 800931d8 (level t: f = t * 0x1000 / 32; each colour but 0 becomes the
    /// stp bit with each 5-bit channel ((channel &lt;&lt; 3) (0x1000 - f) + fog f) &gt;&gt; 15), written at rows 0x1b0..0x1ef.</summary>
    public static void FogCluts(WorldMapProgram program, PsxVram vram)
    {
        uint fog = program.Code(0x8009bb48);
        int fr = (int)(fog & 0xff), fg = (int)(fog >> 8 & 0xff), fb = (int)(fog >> 16 & 0xff);
        var rows = new ushort[256 * FogLevels];
        for (int source = 0; source < 2; source++)
        {
            var colours = vram.Read(0, 0x1e0 + source, 256, 1);
            for (int level = 0; level < FogLevels; level++)
            {
                int f = (level << 12) / FogLevels, keep = 0x1000 - f;
                for (int entry = 0; entry < 256; entry++)
                {
                    int c = colours[entry];
                    if (c == 0) { rows[level * 256 + entry] = 0; continue; }
                    int r = unchecked((int)((uint)(((c & 0x1f) << 3) * keep + fr * f) >> 15));
                    int g = unchecked((int)((uint)((c >> 2 & 0xf8) * keep + fg * f) >> 15));
                    int bl = unchecked((int)((uint)((c >> 7 & 0xf8) * keep + fb * f) >> 15));
                    rows[level * 256 + entry] = (ushort)(c & 0x8000 | r | g << 5 | bl << 10);
                }
            }
            vram.Write(0, FogRow + source * FogLevels, 256, FogLevels, rows);
        }
    }
}
