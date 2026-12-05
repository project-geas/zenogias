// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno;

/// <summary>One untextured four-point primitive (POLY_G4, code 0x38) a map draw links: screen corners, its depth (the
/// ordering-table slot is <c>Depth &gt;&gt; 4</c>), and the four corner colours (0x00BBGGRR as the packet stores them).</summary>
public readonly record struct WorldMapGouraudQuad(int Depth, short X0, short Y0, short X1, short Y1, short X2, short Y2, short X3, short Y3,
    uint C0, uint C1, uint C2, uint C3);

/// <summary>
/// The map's sky, drawn at the end of the draw tasks (playable 80071a58: 80073b04 at 80071b50, then 800737ec at 80071b58).
/// <para>800737ec, the gradient: RotMatrixYXZ (8004a92c) of (0, the camera yaw 8009bd3a, 0) with no translation, composed
/// under the view 8009c808 (CompMatrix 8004931c: the view's translation stays), then for each of four bands the four short
/// vectors at 8009a280 + band * 0x20 through RotTransPers4 (8004a73c: RTPT of the first three, RTPS of the fourth; it returns
/// SZ3 &gt;&gt; 2 and the FLAG of both). A band whose FLAG has bit 31 is not linked; the others go into slot
/// return &gt;&gt; [80050100] (the kernel's shift, 2). The templates (800736dc): POLY_G4, opaque, band 0 corners 0 / 1
/// 0xff7a70 and 2 / 3 0xfff5e0, band 1 0xc03745 above 0xff7a70, bands 2 and 3 0xc03745.</para>
/// <para>80073b04, the horizon: the same matrix; two quads from the short vectors at 8009a300 (RotTransPers4 each, the
/// second's return and FLAG decide); their texels are u = (yaw &gt;&gt; 2) &amp; 0x7f and u | 0x80, v 0 and 0x3f (80073b48..80073c10);
/// both are linked into one slot between two draw-mode packets (8009d3d8 / 8009d3e4, 800453ac), the first setting the
/// texture window to 128 texels wide (GP0 e2, mask 0x10: u &amp; 0x7f), the second clearing it. The templates (800739b8):
/// POLY_FT4 code 0x2e (semi-transparent), colour 0x30, page GetTPage(0, 1, 0x380, 0x100) (4-bit, abr 1 add), CLUT
/// (0x110, 0x1fe).</para>
/// </summary>
public static class WorldMapSky
{
    public const uint GradientAddress = 0x800737ec, HorizonAddress = 0x80073b04;
    public const uint Upper = 0xff7a70, Lower = 0xfff5e0, Deep = 0xc03745;
    public const ushort HorizonPage = 0x3e, HorizonClut = 0x1fe << 6 | 0x110 >> 4;
    /// <summary>The kernel ordering-table shift [80050100] (the boot executable's 2).</summary>
    public const int Shift = 2;
    private static readonly uint[][] BandColours = [[Upper, Upper, Lower, Lower], [Deep, Deep, Upper, Upper], [Deep, Deep, Deep, Deep], [Deep, Deep, Deep, Deep]];

    private static void Expect(WorldMapProgram program)
    {
        program.Expect("sky draw",
            (0x80071b50, 0x0c01cec1), (0x80071b58, 0x0c01cdfb), (0x80073854, 0x0c012a4b), (0x80073888, 0x0c0124c7), (0x80073908, 0x0c0129cf),
            (0x80073984, 0x1440ffc8), (0x80073c30, 0x0c012a4b), (0x80073cec, 0x0c0129cf), (0x80073b54, 0x00073882), (0x80073b58, 0x30e7007f),
            (0x80073b78, 0x34e90080), (0x80073bbc, 0x34e73f00), (0x800736e0, 0x34847a70), (0x800736e8, 0x34a5f5e0), (0x800736f0, 0x34633745),
            (0x8007373c, 0x24050038), (0x800739c0, 0x24050001), (0x800739f8, 0x24040110), (0x800739fc, 0x240501fe), (0x80073a1c, 0x24130030),
            (0x80073a34, 0x2402002c), (0x80073a9c, 0x24020080));
    }

    /// <summary>800737ec's and 80073b04's matrix: the view 8009c808 composed with RotMatrixYXZ(0, yaw, 0) (translation zero).</summary>
    private static GteMatrix Matrix(in BattlingMatrix view, int yaw)
    {
        var turn = new BattlingMatrix(); BattlingMath.RotMatrixYXZ(0, (short)yaw, 0, ref turn);
        BattlingMath.Compose(view, turn, out var m);
        return new GteMatrix(m.M00, m.M01, m.M02, m.M10, m.M11, m.M12, m.M20, m.M21, m.M22, m.Tx, m.Ty, m.Tz);
    }

    /// <summary>RotTransPers4 (8004a73c) of four short vectors: the screen points, SZ3 of the fourth, and the FLAG of the RTPT
    /// (the depth cue on its third vector) or'ed with the RTPS's.</summary>
    private static (GteProjection P0, GteProjection P1, GteProjection P2, GteProjection P3, uint Flag) Project(in GteMatrix matrix, WorldMapProgram program, long at, int h, int offsetY, GteDepthCue cue)
    {
        (int, int, int) V(int index) => (program.Half(at + index * 8), program.Half(at + index * 8 + 2), program.Half(at + index * 8 + 4));
        var p0 = FieldProjection.Rtps(matrix, V(0), h, WorldMapParticleDraw.OffsetX, offsetY);
        var p1 = FieldProjection.Rtps(matrix, V(1), h, WorldMapParticleDraw.OffsetX, offsetY);
        var p2 = FieldProjection.Rtps(matrix, V(2), h, WorldMapParticleDraw.OffsetX, offsetY, cue);
        var p3 = FieldProjection.Rtps(matrix, V(3), h, WorldMapParticleDraw.OffsetX, offsetY, cue);
        uint rtpt = p0.Flag | p1.Flag | p2.Flag; if ((rtpt & 0x7f87e000) != 0) rtpt |= 0x80000000;
        return (p0, p1, p2, p3, rtpt | p3.Flag);
    }

    /// <summary>800737ec: the linked bands in link order (their depth is SZ3 of the band's fourth vector, its slot
    /// (SZ3 &gt;&gt; 2) &gt;&gt; <see cref="Shift"/>).</summary>
    public static void Gradient(WorldMapProgram program, in BattlingMatrix view, int yaw, int h, int offsetY, GteDepthCue cue, List<WorldMapGouraudQuad> bands)
    {
        Expect(program); bands.Clear();
        var matrix = Matrix(view, yaw);
        for (int band = 0; band < 4; band++)
        {
            var (p0, p1, p2, p3, flag) = Project(matrix, program, 0x8009a280 + band * 0x20, h, offsetY, cue);
            if ((flag & 0x80000000) != 0) continue;
            var c = BandColours[band];
            bands.Add(new(p3.Z, (short)p0.X, (short)p0.Y, (short)p1.X, (short)p1.Y, (short)p2.X, (short)p2.Y, (short)p3.X, (short)p3.Y, c[0], c[1], c[2], c[3]));
        }
    }

    /// <summary>80073b04: the two horizon quads in link order (both at the second's depth), or none when the second's FLAG has
    /// bit 31. Their texels are as the packets carry them; the draw-mode packet around them wraps u at 128 (u &amp; 0x7f).</summary>
    public static void Horizon(WorldMapProgram program, in BattlingMatrix view, int yaw, int h, int offsetY, GteDepthCue cue, List<WorldMapQuad> quads)
    {
        Expect(program); quads.Clear();
        var matrix = Matrix(view, yaw);
        int u = (yaw & 0xffff) >> 2 & 0x7f;
        ushort uv0 = (ushort)u, uv1 = (ushort)(u | 0x80), uv2 = (ushort)(u | 0x3f00), uv3 = (ushort)(u | 0x80 | 0x3f00);
        var first = Project(matrix, program, 0x8009a300, h, offsetY, cue);
        var second = Project(matrix, program, 0x8009a320, h, offsetY, cue);
        if ((second.Flag & 0x80000000) != 0) return;
        int depth = second.P3.Z;
        foreach (var (p0, p1, p2, p3, _) in new[] { first, second })
            quads.Add(new(depth, (short)p0.X, (short)p0.Y, (short)p1.X, (short)p1.Y, (short)p2.X, (short)p2.Y, (short)p3.X, (short)p3.Y,
                0x30, 0x30, 0x30, HorizonPage, HorizonClut, uv0, uv1, uv2, uv3, true));
    }

    /// <summary>A quad drawn through the 128-texel texture window (u &amp; 0x7f): its texels run from u to u + 0x80 across the
    /// quad, so it is cut where the texel crosses 0x80 into a part with texels u..0x7f and one with 0..u - 1, each in the page.</summary>
    public static IEnumerable<WorldMapQuad> Windowed(WorldMapQuad k)
    {
        int u0 = k.Uv0 & 0xff;
        int span = ((k.Uv1 & 0xff) - u0) is > 0 and var d ? d : 0x80;
        int v0 = k.Uv0 >> 8, v2 = k.Uv2 >> 8;
        ushort Uv(int u, int v) => (ushort)(u | v << 8);
        if (u0 == 0) { yield return k with { Uv1 = Uv(0x7f, v0), Uv3 = Uv(0x7f, v2) }; yield break; }
        float f = (0x80 - u0) / (float)span;
        short L(short a, short b) => (short)Math.Round(a + (b - a) * f);
        short x01 = L(k.X0, k.X1), y01 = L(k.Y0, k.Y1), x23 = L(k.X2, k.X3), y23 = L(k.Y2, k.Y3);
        yield return k with { X1 = x01, Y1 = y01, X3 = x23, Y3 = y23, Uv1 = Uv(0x7f, v0), Uv3 = Uv(0x7f, v2) };
        yield return k with { X0 = x01, Y0 = y01, X2 = x23, Y2 = y23, Uv0 = Uv(0, v0), Uv1 = Uv(u0 - 1, v0), Uv2 = Uv(0, v2), Uv3 = Uv(u0 - 1, v2) };
    }
}
