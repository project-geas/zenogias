// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Field;

/// <summary>A GTE matrix: rotation in 4.12 (rows) and a translation in integer units.</summary>
public readonly record struct GteMatrix(short M11, short M12, short M13, short M21, short M22, short M23, short M31, short M32, short M33, int TX, int TY, int TZ)
{
    public static readonly GteMatrix Identity = new(0x1000, 0, 0, 0, 0x1000, 0, 0, 0, 0x1000, 0, 0, 0);
    public short this[int row, int column] => (row * 3 + column) switch { 0 => M11, 1 => M12, 2 => M13, 3 => M21, 4 => M22, 5 => M23, 6 => M31, 7 => M32, _ => M33 };
}

/// <summary>One RTPS result: the screen point (SX2, SY2), the depth SZ3 and the FLAG bits the step raised.</summary>
public readonly record struct GteProjection(int X, int Y, int Z, uint Flag);

/// <summary>
/// The GTE's depth-cue registers DQA (s16) and DQB (s32), which every perspective transform uses for MAC0 = DQB + DQA * n
/// (n = H / SZ3, the division RTPS computes): InitGeom (80048bc4: 80048c18 / 80048c24) sets DQA = -1062h and DQB =
/// 1400000h; SetFogNearFar (80048ab0, the field's 80074990 each frame while its depth cue 800b218e is on, near 800b2198,
/// far 800b219a, H 800af9f8; the world map's frame 80072bb0 at 80072d94) replaces them unless far - near &lt; 100. A battle
/// does not inherit them: every battle runs as game module 2 (record 800180ac, entry 8001b6c4; the field's 800795d4 and the
/// map's 800711b0 select it), whose set-up 8001b844 calls InitGeom at 8001b894 before the battle overlay's 80070f40, and
/// nothing after that writes DQA / DQB (the only writers are 80048c18 / 80048c24 and SetFogNearFar's 8004a0a4 / 8004a0b0).
/// </summary>
public readonly record struct GteDepthCue(int Dqa, int Dqb)
{
    /// <summary>InitGeom's values (80048c18..80048c28).</summary>
    public static readonly GteDepthCue InitGeom = new(-0x1062, 0x1400000);

    /// <summary>80048ab0 SetFogNearFar(near, far, h): with far - near &gt;= 100, DQA = ((-near * far / (far - near)) &lt;&lt; 8) /
    /// h clamped to -8000h..7fffh and DQB = ((far &lt;&lt; 12) / (far - near)) &lt;&lt; 12 (32-bit arithmetic, divisions truncated);
    /// otherwise the registers stay.</summary>
    public GteDepthCue FogNearFar(int near, int far, int h)
    {
        int span = unchecked(far - near);
        if (span < 100) return this;
        if (h == 0) throw new DivideByZeroException("SetFogNearFar (80048ab0) divides by the projection distance 0 (break 7 at 80048b50).");
        int a = unchecked(-near * far) / span, b = unchecked(far << 12) / span;
        int dqa = Math.Clamp(unchecked(a << 8) / h, -0x8000, 0x7fff);
        return new(dqa, unchecked(b << 12));
    }

    /// <summary>The registers every battle projects with: InitGeom's, which the battle module's set-up runs (8001b894 in
    /// 8001b844, called at 8001b748 before the overlay's 80070f40), whatever the field or the map left.</summary>
    public static GteDepthCue Battle => InitGeom;

    /// <summary>IR0 of a transform whose division gave <paramref name="n"/>: MAC0 = DQB + DQA * n (32 bits) shifted down by 12,
    /// saturated to 0..1000h (RTPS, and RTPT's last vector).</summary>
    public int Ir0(long n) => (int)Math.Clamp((long)unchecked((int)(Dqb + (long)Dqa * n)) >> 12, 0, 0x1000);

    /// <summary>The MAC0 flags of a transform whose division gave <paramref name="n"/>: bit 16 (positive overflow) and bit
    /// 15 (negative overflow) of DQB + DQA * n beyond 32 bits, bit 12 when IR0 = MAC0 &gt;&gt; 12 leaves 0..1000h.</summary>
    public uint Flags(long n)
    {
        long mac0 = Dqb + (long)Dqa * n; uint flag = 0;
        if (mac0 > int.MaxValue) flag |= 1u << 16; else if (mac0 < int.MinValue) flag |= 1u << 15;
        long ir0 = mac0 >> 12; if (ir0 is < 0 or > 0x1000) flag |= 1u << 12;
        return flag;
    }

    /// <summary>FLAG bit 15 of an RTPS whose SZ3 is <paramref name="sz3"/> (0..ffffh) with projection distance <paramref name="h"/>.</summary>
    public bool NegativeOverflow(int sz3, int h) => (Flags(FieldProjection.Divide(h, sz3)) & 0x8000) != 0;
}

/// <summary>
/// The one field screen projection: 8007f814 (dialogue openers) and 80086200 (positional sound) both compose the view
/// matrix 800afa64 (<see cref="FieldCamera.ViewMatrix"/>) with the actor's model matrix (field entity +0xc) through
/// CompMatrix 8004931c (<see cref="PsxGte"/>), set it as the GTE rotation and translation (80049efc / 80049f8c) and project
/// the local point (0, lift, 0) with RotTransPers 8004a64c. RTPS follows the hardware (unsigned Newton-Raphson division,
/// IR saturation).
/// </summary>
public static class FieldProjection
{
    /// <summary>Screen offset (OFX, OFY) of the 320x224 field frame and the GTE H (SetGeomScreen, a0's distance).</summary>
    public const int OffsetX = 160, OffsetY = 112;

    private static readonly ushort[] Unr = BuildUnr();
    private static ushort[] BuildUnr()
    {
        var table = new ushort[0x101];
        for (int index = 0; index < table.Length; index++) table[index] = (ushort)Math.Max(0, (0x40000 / (index + 0x100) + 1) / 2 - 0x101);
        return table;
    }

    private static int Saturate16(long value) => (int)Math.Clamp(value, -0x8000, 0x7fff);

    /// <summary>RotTransPers 8004a64c (RTPS, sf=1, lm=0): the screen point of <paramref name="vector"/> with the GTE screen
    /// offset (OFX, OFY) of the caller's draw context (the field's by default).</summary>
    public static (int X, int Y) RotTransPers(in GteMatrix m, (int X, int Y, int Z) vector, int h, int offsetX = OffsetX, int offsetY = OffsetY)
    {
        var point = Rtps(m, vector, h, offsetX, offsetY); return (point.X, point.Y);
    }

    /// <summary>One RTPS step (sf=1, lm=0) as the hardware computes it: MAC1..3 = (TR &lt;&lt; 12 + R.V) &gt;&gt; 12, IR1/IR2
    /// saturated to s16, SZ3 = MAC3 clamped to 0..0xffff, the unsigned Newton-Raphson division of H by SZ3 (0x1ffff when
    /// H &gt;= SZ3 * 2), SX2/SY2 clamped to -0x400..0x3ff. <see cref="GteProjection.Flag"/> holds the FLAG bits this step
    /// raises: MAC1..3 overflow (30..25, beyond 44 bits), IR1 / IR2 / IR3 saturated (24, 23, 22; not in the summary), SZ3 clamped (18), the division
    /// overflow (17), SX2 / SY2 clamped (14, 13); bit 31 is their summary (bits 30..23 and 18..13). The depth-cue MAC0 /
    /// IR0 flags (16, 15, 12) are computed by the overload that takes the depth cue.</summary>
    public static GteProjection Rtps(in GteMatrix m, (int X, int Y, int Z) vector, int h, int offsetX, int offsetY) => Rtps(m, vector, h, offsetX, offsetY, null);

    /// <summary>The GTE's unsigned Newton-Raphson division of H by SZ3 (16.16, at most 1ffffh); 1ffffh when H &gt;= SZ3 * 2.</summary>
    public static long Divide(int h, int sz)
    {
        if (h >= sz * 2) return 0x1ffff;
        int shift = 0; while (shift < 16 && (sz << shift & 0x8000) == 0) shift++;
        long numerator = (long)h << shift, divisor = (long)sz << shift;
        long u = Unr[(divisor - 0x7fc0) >> 7] + 0x101;
        divisor = (0x2000080 - divisor * u) >> 8;
        divisor = (0x0000080 + divisor * u) >> 8;
        return Math.Min(0x1ffff, (numerator * divisor + 0x8000) >> 16);
    }

    /// <summary><see cref="Rtps(in GteMatrix, (int, int, int), int, int, int)"/> with the depth cue's MAC0 flags (bits 16,
    /// 15, 12; <see cref="GteDepthCue.Flags"/>) when <paramref name="cue"/> is given.</summary>
    public static GteProjection Rtps(in GteMatrix m, (int X, int Y, int Z) vector, int h, int offsetX, int offsetY, GteDepthCue? cue)
    {
        uint flag = 0; long[] mac = new long[3]; int[] tr = [m.TX, m.TY, m.TZ]; int[] v = [(short)vector.X, (short)vector.Y, (short)vector.Z];
        for (int row = 0; row < 3; row++)
        {
            long sum = (long)tr[row] * 0x1000; for (int k = 0; k < 3; k++) sum += (long)m[row, k] * v[k];
            if (sum >= 1L << 43) flag |= 1u << (30 - row); else if (sum < -(1L << 43)) flag |= 1u << (27 - row);
            mac[row] = (long)(int)(sum >> 12);
        }
        if (mac[0] is < -0x8000 or > 0x7fff) flag |= 1u << 24;
        if (mac[1] is < -0x8000 or > 0x7fff) flag |= 1u << 23;
        if (mac[2] is < -0x8000 or > 0x7fff) flag |= 1u << 22;
        int ir1 = Saturate16(mac[0]), ir2 = Saturate16(mac[1]);
        if (mac[2] is < 0 or > 0xffff) flag |= 1u << 18;
        int sz = (int)Math.Clamp(mac[2], 0, 0xffff);
        long n = Divide(h, sz);
        if (h >= sz * 2) flag |= 1u << 17;
        if (cue is { } depthCue) flag |= depthCue.Flags(n);
        long x = (n * ir1 + ((long)offsetX << 16)) >> 16, y = (n * ir2 + ((long)offsetY << 16)) >> 16;
        if (x is < -0x400 or > 0x3ff) flag |= 1u << 14;
        if (y is < -0x400 or > 0x3ff) flag |= 1u << 13;
        if ((flag & 0x7f87e000) != 0) flag |= 0x80000000;
        return new((int)Math.Clamp(x, -0x400, 0x3ff), (int)Math.Clamp(y, -0x400, 0x3ff), sz, flag);
    }

    /// <summary>8007f814 / 80086200: CompMatrix(view 800afa64, the actor's model matrix field entity +0xc) and the screen
    /// point of the local (0, lift, 0).</summary>
    /// <summary>
    /// The actor draw pass's screen test (80075e84..80075ecc) on the projected point's SXY word (sp+0x98): the high half (Y)
    /// plus 9 must be below 0x143 and the low half (X) plus 0x27 below 0x18f, both unsigned; otherwise the point is off
    /// screen (script entity +4 bit 0x200). On the 320x224 field frame: x in -0x27..0x167, y in -9..0x139.
    /// </summary>
    public static bool OffScreen(int x, int y) => (uint)(y + 9) >= 0x143 || (uint)(x + 0x27) >= 0x18f;

    /// <summary>The actor draw pass's skip (80075b9c..80075bdc, 80075e4c, 80075ec4..80075ecc): RTPS of the actor's point
    /// (0, -2 * trunc(pitch / 3), 0) through CompMatrix(view, actor); the draw is skipped when the FLAG word's error bit
    /// (31) is set.</summary>
    public static bool SpritePassClipped(in GteMatrix view, in GteMatrix actor, short pitch, int h)
    {
        int lift = -2 * (pitch / 3);
        return (Rtps(PsxGte.CompMatrix(view, actor), (0, lift, 0), h, OffsetX, OffsetY).Flag & 0x80000000) != 0;
    }

    public static (int X, int Y) ActorPoint(in GteMatrix view, in GteMatrix actor, int lift, int h) => RotTransPers(PsxGte.CompMatrix(view, actor), (0, lift, 0), h);

    /// <summary>The actor's model matrix (field entity +0xc): RotMatrix of its rotation (+0x50/+0x52/+0x54) scaled by the
    /// script entity's scale (+0xf4/+0xf6/+0xf8, 0x1000 at creation 80080cc8; 80072254), translation its position in
    /// field units.</summary>
    public static GteMatrix ActorMatrix(FieldActor actor, Fixed3 position, int scaleX = 0x1000, int scaleY = 0x1000, int scaleZ = 0x1000)
        => PsxGte.ScaleMatrix(PsxGte.RotMatrix((short)actor.RotationX, (short)actor.RotationY, (short)actor.RotationZ), scaleX, scaleY, scaleZ) with { TX = position.X >> 16, TY = position.Y >> 16, TZ = position.Z >> 16 };
}
