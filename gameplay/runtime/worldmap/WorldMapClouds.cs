// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno;

/// <summary>
/// The map's clouds, reimplemented once for the playable map and the cutscene modes (every set-up calls 800863e0 and
/// 800865a0 and sets the frame hook 8009cd40 to the mover 80086700; the draw tasks end with 80086798).
/// <para>800863e0: eighty clouds of 16 bytes at [8009d150]: a 4 x 4 grid of 0x800-unit cells (row z, column x), five clouds a
/// cell at the offsets 8009af30 + n * 16 (x +0, z +8), each x / z = (offset + cell * 0x800) &lt;&lt; 12 and its height
/// y = (-(rand &gt;&gt; 10) * 8 - 0x200) &lt;&lt; 12; then for each cloud (8 bytes at [8009ceb4]) k = (rand &amp; 3) + 1, the drift
/// +0 = 3547 k and +4 = -(k &lt;&lt; 11) (20.12 units a frame) and the look +2 = rand &amp; 1. rand is the kernel's 8003fa38
/// (240 draws).</para>
/// <para>80086700 (the hook): each cloud moves by its drift, x and z kept in 0..0x1ffffff (a 0x2000-unit square the clouds
/// tile the map with).</para>
/// <para>800865a0: two buffers of 0x120 POLY_FT4 (code 0x2e, colour 0x26 each, texture page 80043a1c(0, 1, 0x3c0, 0x100):
/// 4-bit, abr 1 (add), the CLUT 80043a58(0x130, 0x1fe)).</para>
/// <para>80086798: see <see cref="Draw"/>.</para>
/// </summary>
public sealed class WorldMapClouds
{
    public const uint InitAddress = 0x800863e0, MoverAddress = 0x80086700, DrawAddress = 0x80086798, TemplateAddress = 0x800865a0;
    public const int Count = 0x50;
    /// <summary>The template's colour, draw word (texture page, abr 1) and CLUT word (800865e4..80086648).</summary>
    public const byte Shade = 0x26;
    public const ushort Page = 0x3f, Clut = 0x1fe << 6 | 0x130 >> 4;
    /// <summary>The cloud places (20.12; [8009d150] +0, +4, +8).</summary>
    public readonly int[] X = new int[Count], Y = new int[Count], Z = new int[Count];
    /// <summary>The drift and look ([8009ceb4] +0, +2, +4).</summary>
    public readonly short[] DriftX = new short[Count], Look = new short[Count], DriftZ = new short[Count];
    private static bool _verified;

    /// <summary>The instruction words this reimplementation reads its constants from.</summary>
    public static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("cloud routine",
            // 800863e0: the grid, the offsets 8009af30 / 8009af38, the height draw.
            (0x8008643c, 0x0014b2c0), (0x80086440, 0x0012aac0), (0x80086454, 0x8c22af30), (0x80086470, 0x8c22af38), (0x80086484, 0x0c00fe8e),
            (0x8008648c, 0x00021283), (0x80086494, 0x000210c0), (0x80086498, 0x2442fe00), (0x800864a4, 0x2a020050), (0x800864b4, 0x2a420004),
            (0x800864e8, 0x30420003), (0x80086514, 0x001212c0), (0x80086524, 0x30420001), (0x80086530, 0x2a620050),
            // 80086700: the wrap.
            (0x80086704, 0x3c0901ff), (0x8008670c, 0x3c0bfe00), (0x80086710, 0x3c0a0200),
            // 800865a0: the template.
            (0x800865e4, 0x24130026), (0x800865f4, 0x2414002c), (0x8008660c, 0x240603c0), (0x80086608, 0x24050001), (0x80086604, 0x00002021),
            (0x8008662c, 0x24040130), (0x80086630, 0x240501fe), (0x80086640, 0x24050001),
            // 80086798: the tables, the tilt, the limits.
            (0x800867dc, 0x24e7adb0), (0x80086824, 0x24c6ad50), (0x80086864, 0x2484ad40), (0x80086888, 0x3c0401ff), (0x800868e8, 0x2442a180),
            (0x800869b4, 0x24c40400), (0x80086a24, 0x2484fe97), (0x80086a58, 0x24840169), (0x80086ac4, 0x3c157f85), (0x80086ac8, 0x36b5e000),
            (0x80086b1c, 0x284200f1), (0x80086e5c, 0x28620581), (0x80086e64, 0x28620401), (0x80087000, 0x28a20d01), (0x80087094, 0x28630b01),
            (0x80086f38, 0x2c420140), (0x80086f74, 0x2c4200d8), (0x8008735c, 0x24c60180), (0x80087360, 0x24e7fe80), (0x8008744c, 0x24a50060),
            (0x8008745c, 0x2484ffa0), (0x800876d0, 0x2a620050));
        _verified = true;
    }

    /// <summary>800863e0 with the kernel generator <paramref name="random"/>.</summary>
    public static WorldMapClouds Start(WorldMapProgram program, Func<int> random)
    {
        Expect(program);
        var clouds = new WorldMapClouds(); int index = 0;
        for (int row = 0; row < 4; row++)
            for (int column = 0; column < 4; column++)
                for (int entry = 0; entry < 5; entry++, index++)
                {
                    clouds.X[index] = unchecked(program.Word(0x8009af30 + entry * 16) + (column << 11) << 12);
                    clouds.Z[index] = unchecked(program.Word(0x8009af38 + entry * 16) + (row << 11) << 12);
                    clouds.Y[index] = unchecked((-(random() >> 10) * 8 - 0x200) << 12);
                }
        for (index = 0; index < Count; index++)
        {
            int k = (random() & 3) + 1;
            clouds.DriftX[index] = (short)(k * 3547); clouds.DriftZ[index] = (short)-(k << 11);
            clouds.Look[index] = (short)(random() & 1);
        }
        return clouds;
    }

    /// <summary>80086700, the frame hook 80086798 calls first.</summary>
    public void Move()
    {
        for (int index = 0; index < Count; index++)
        {
            int x = unchecked(X[index] + DriftX[index]), z = unchecked(Z[index] + DriftZ[index]);
            if (x > 0x1ffffff) x = unchecked(x - 0x2000000);
            if (x < 0) x += 0x2000000;
            if (z > 0x1ffffff) z = unchecked(z - 0x2000000);
            if (z < 0) z += 0x2000000;
            X[index] = x; Z[index] = z;
        }
    }

    /// <summary>
    /// 80086798 after its hook (<paramref name="hook"/>: only the mover 80086700 is converted). The cloud turn
    /// M = RotMatrixY(yaw) . RotMatrixX((pitch + 0x400) / 8) . RotMatrixY(-yaw) of the base matrix 8009a180 (8004920c twice), the
    /// view 8009c808 times M (MVMVA per column, IR kept) as every cloud's rotation. The camera's side planes: from the camera
    /// record 8009bd40 / 8009bd44 doubled less half the sine / cosine of the yaw 8009bd3a, the directions yaw -/+ 0x169.
    /// Clouds in order while fewer than 0xf1 primitives are linked: the place less the camera target (8009be28 / 8009be30,
    /// both masked to 0x1ffffff) &gt;&gt; 12, taken the short way round the 0x2000 square, z negated; NCLIP against each side
    /// (MAC0 &gt; 0 skips); the translation is the view's plus the view times (dx, y &gt;&gt; 12, -dz). The centre's RTPS: a FLAG
    /// error (0x7f85e000) skips the cloud; its depth picks the form: beyond 0x580 three quads (the mesh 8009ad50, the layer's texels
    /// 64 square, a primitive deeper than 0xd00 ends the cloud and one deeper than 0xb00 ends it after linking), beyond 0x400
    /// three layers of four quads (8009adb0, 32 texels), else three layers (8 units apart) of a 4 x 4 grid of 0x60-unit quads
    /// (16 texels) from the mesh's first corner, each layer first tested whole (0x180 square). A quad is skipped on a FLAG
    /// error (bit 31; 0x7f85e000 in the grid), when no corner has x in 0..0x13f or none y in 0..0xd7 (unsigned); its depth is
    /// the larger of SZ0 and SZ1, else SZ2 when larger, else SZ3 when larger. The texels start at 8009ad40[look * 4 + layer].
    /// Linked quads are added to <paramref name="quads"/> in link order with their depth.
    /// </summary>
    public void Draw(WorldMapProgram program, uint hook, in BattlingMatrix view, ReadOnlySpan<short> camera, short pitch, short yaw, int targetX, int targetZ, int h, int offsetY, GteDepthCue cue, List<WorldMapQuad> quads)
    {
        Expect(program);
        if (hook != MoverAddress) throw new NotSupportedException($"The cloud draw 80086798 calls the frame hook {hook:x8}; only the cloud mover 80086700 is converted.");
        Move();
        // 80086888..80086a10: the cloud turn.
        int tilt = pitch + 0x400; tilt = (tilt < 0 ? tilt + 7 : tilt) >> 3;
        BattlingMatrix x = program.BaseMatrixValue(), back = program.BaseMatrixValue(), turn = program.BaseMatrixValue(), xb = default, m = default;
        BattlingMath.RotMatrixX(tilt, ref x); BattlingMath.RotMatrixY(-yaw, ref back); BattlingMath.RotMatrixY(yaw, ref turn);
        BattlingMath.MulMatrix0(x, back, ref xb); BattlingMath.MulMatrix0(turn, xb, ref m);
        var rotation = view with { Tx = 0, Ty = 0, Tz = 0 }; BattlingMatrix composite = default;
        BattlingMath.MulMatrix0(rotation, m, ref composite);
        // 80086a18..80086af8: the side directions and the eye.
        int left = BattlingMath.Cos(yaw - 0x169) << 16 | BattlingMath.Sin(yaw - 0x169) & 0xffff;
        int right = BattlingMath.Cos(yaw + 0x169) << 16 | BattlingMath.Sin(yaw + 0x169) & 0xffff;
        int eyeX = camera[0] * 2 + (-BattlingMath.Sin(yaw) >> 1), eyeZ = camera[2] * 2 + (-BattlingMath.Cos(yaw) >> 1);
        int tx = targetX & 0x1ffffff, tz = targetZ & 0x1ffffff;
        (int X, int Y, int Z)[] far = new (int, int, int)[12], middle = new (int, int, int)[48];
        for (int i = 0; i < 12; i++) far[i] = (program.Half(0x8009ad50 + i * 8), program.Half(0x8009ad52 + i * 8), program.Half(0x8009ad54 + i * 8));
        for (int i = 0; i < 48; i++) middle[i] = (program.Half(0x8009adb0 + i * 8), program.Half(0x8009adb2 + i * 8), program.Half(0x8009adb4 + i * 8));
        int linked = 0;
        for (int cloud = 0; cloud < Count; cloud++)
        {
            if (linked >= 0xf1) return;
            int dx = unchecked(X[cloud] - tx) >> 12, dz = unchecked(Z[cloud] - tz) >> 12;
            if (dx < -0x1000) dx += 0x2000; else if (dx >= 0x1000) dx -= 0x2000;
            if (dz < -0x1000) dz += 0x2000; else if (dz >= 0x1000) dz -= 0x2000;
            dz = -dz;
            int place = (dz - eyeZ) << 16 | (dx - eyeX) & 0xffff;
            if (BattlingMath.NormalClip(place, right, 0) > 0 || BattlingMath.NormalClip(0, left, place) > 0) continue;
            var moved = BattlingMath.ApplyShort(rotation, dx, Y[cloud] >> 12, dz, false);
            var matrix = new GteMatrix(composite.M00, composite.M01, composite.M02, composite.M10, composite.M11, composite.M12, composite.M20, composite.M21, composite.M22,
                unchecked(view.Tx + moved.X), unchecked(view.Ty + moved.Y), unchecked(view.Tz + moved.Z));
            var centre = Project(matrix, (0, 0, 0), h, offsetY, cue);
            if ((centre.Flag & 0x7f85e000) != 0) continue;
            int texels = Look[cloud] * 4;
            if (centre.Z > 0x580)
            {
                for (int layer = 0; layer < 3; layer++)
                {
                    int uv = (ushort)program.Half(0x8009ad40 + (texels++) * 2);
                    int result = Quad(matrix, far[layer * 4], far[layer * 4 + 1], far[layer * 4 + 2], far[layer * 4 + 3], h, offsetY, cue, 0x80000000, uv, 0x3f, 0xd00, quads, ref linked);
                    if (result < 0) break;
                    if (result > 0xb00) break;
                }
            }
            else if (centre.Z > 0x400)
            {
                for (int layer = 0; layer < 3; layer++)
                    for (int part = 0; part < 4; part++)
                    {
                        int at = (layer * 4 + part) * 4;
                        int uv = (ushort)program.Half(0x8009ad40 + (texels + layer) * 2) + ((part & 2) << 12) + ((part & 1) << 5);
                        Quad(matrix, middle[at], middle[at + 1], middle[at + 2], middle[at + 3], h, offsetY, cue, 0x80000000, uv, 0x1f, int.MaxValue, quads, ref linked);
                    }
            }
            else
            {
                var (cx, cy, cz) = far[0];
                for (int layer = 0; layer < 3; layer++)
                {
                    int y = (short)(cy - layer * 8);
                    // 80087340..80087414: the layer's whole 0x180 square first.
                    var whole0 = Project(matrix, (cx, y, cz), h, offsetY, cue);
                    if ((whole0.Flag & 0x7f85e000) != 0) continue;
                    uint flag = Project(matrix, ((short)(cx + 0x180), y, cz), h, offsetY, cue).Flag | Project(matrix, (cx, y, (short)(cz - 0x180)), h, offsetY, cue).Flag
                        | Project(matrix, ((short)(cx + 0x180), y, (short)(cz - 0x180)), h, offsetY, cue).Flag;
                    if ((Summary(flag) & 0x7f85e000) != 0) continue;
                    for (int row = 0; row < 4; row++)
                        for (int column = 0; column < 4; column++)
                        {
                            short x0 = (short)(cx + column * 0x60), x1 = (short)(x0 + 0x60), z0 = (short)(cz - row * 0x60), z1 = (short)(z0 - 0x60);
                            int uv = (ushort)program.Half(0x8009ad40 + (texels + layer) * 2) + (row << 12) + (column << 4);
                            Quad(matrix, (x0, y, z0), (x1, y, z0), (x0, y, z1), (x1, y, z1), h, offsetY, cue, 0x7f85e000, uv, 0xf, int.MaxValue, quads, ref linked);
                        }
                }
            }
        }
    }

    /// <summary>One quad: RTPT of three corners, RTPS of the fourth (each FLAG tested with <paramref name="errors"/>), the screen
    /// tests, the depth, then the link with texels uv, uv | size, uv | size &lt;&lt; 8, uv | size * 0x101. Returns the depth when
    /// linked, 0 when skipped, -1 when the depth passed <paramref name="limit"/> (nothing linked).</summary>
    private static int Quad(in GteMatrix matrix, (int X, int Y, int Z) a, (int X, int Y, int Z) b, (int X, int Y, int Z) c, (int X, int Y, int Z) d, int h, int offsetY, GteDepthCue cue, uint errors, int uv, int size, int limit, List<WorldMapQuad> quads, ref int linked)
    {
        var p0 = Project(matrix, a, h, offsetY, cue); var p1 = Project(matrix, b, h, offsetY, cue); var p2 = Project(matrix, c, h, offsetY, cue);
        if ((Summary(p0.Flag | p1.Flag | p2.Flag) & errors) != 0) return 0;
        var p3 = Project(matrix, d, h, offsetY, cue);
        if ((Summary(p3.Flag) & errors) != 0) return 0;
        if (!((ushort)p0.X < 0x140 || (ushort)p1.X < 0x140 || (ushort)p2.X < 0x140 || (ushort)p3.X < 0x140)) return 0;
        if (!((ushort)p0.Y < 0xd8 || (ushort)p1.Y < 0xd8 || (ushort)p2.Y < 0xd8 || (ushort)p3.Y < 0xd8)) return 0;
        // 80086fb4..80087010: the larger of SZ0 and SZ1; SZ2 when larger, else SZ3 when larger.
        int depth = Math.Max(p0.Z, p1.Z);
        if (depth < p2.Z) depth = p2.Z; else if (depth < p3.Z) depth = p3.Z;
        if (depth > limit) return -1;
        quads.Add(new(depth, (short)p0.X, (short)p0.Y, (short)p1.X, (short)p1.Y, (short)p2.X, (short)p2.Y, (short)p3.X, (short)p3.Y, Shade, Shade, Shade, Page, Clut,
            (ushort)uv, (ushort)(uv | size), (ushort)(uv | size << 8), (ushort)(uv | size * 0x101), true));
        linked++;
        return depth;
    }

    /// <summary>FLAG bit 31 summarises bits 30..23 and 18..13.</summary>
    private static uint Summary(uint flag) => (flag & 0x7f87e000) != 0 ? flag | 0x80000000 : flag;

    private static GteProjection Project(in GteMatrix matrix, (int X, int Y, int Z) vector, int h, int offsetY, GteDepthCue cue)
        => FieldProjection.Rtps(matrix, vector, h, WorldMapParticleDraw.OffsetX, offsetY, cue);
}
