// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;

namespace Xeno.Battling;

/// <summary>A long vector (three s32 words), as the fighter records keep positions and velocities.</summary>
public struct BattlingVector
{
    public int X, Y, Z;

    public BattlingVector(int x, int y, int z) { X=x; Y=y; Z=z; }
}

/// <summary>A short vector (three s16 words), 4096 = 1.0 when it is a direction.</summary>
public struct BattlingDirection
{
    public short X, Y, Z;
}

/// <summary>The kernel MATRIX: a 3x3 rotation of s16 words (4096 = 1.0, row major) and an s32 translation.</summary>
public struct BattlingMatrix
{
    public short M00, M01, M02, M10, M11, M12, M20, M21, M22;
    public int Tx, Ty, Tz;
}

/// <summary>Integer ports of the kernel and program geometry helpers the Battling simulation calls. Angles are
/// 4096 to the turn and 4096 is 1.0. Sums that the geometry coprocessor forms are 44 bits wide there and cannot
/// overflow for these operands; its 12-bit shift is arithmetic, MAC keeps the low 32 bits and IR saturates to
/// s16.</summary>
public static class BattlingMath
{
    /// <summary>NCLIP (as NormalClip 8004a70c and the walkmesh routines issue it): three packed points (x low half, y high
    /// half), MAC0 kept to 32 bits.</summary>
    public static int NormalClip(int a, int b, int c)
    {
        long x0 = (short)a, y0 = (short)(a >> 16), x1 = (short)b, y1 = (short)(b >> 16), x2 = (short)c, y2 = (short)(c >> 16);
        return unchecked((int)(x0 * y1 + x1 * y2 + x2 * y0 - x0 * y2 - x1 * y0 - x2 * y1));
    }

    static readonly short[] Sine=new short[4096], Cosine=new short[4096], Root=new short[192], InverseRoot=new short[192];

    static BattlingMath()
    {
        // The kernel tables 800523f0 (sine and cosine pairs), 80056a00 and 80056b94 follow these closed forms
        // exactly; the nearest sine entry lies 5e-4 from a rounding boundary.
        for (int angle=0;angle<4096;angle++)
        {
            Sine[angle]=(short)Math.Round(4096*Math.Sin(angle*Math.PI/2048));
            Cosine[angle]=(short)Math.Round(4096*Math.Cos(angle*Math.PI/2048));
        }
        for (int entry=0;entry<192;entry++)
        {
            double root=Math.Sqrt((entry+64)/64.0);
            Root[entry]=(short)Math.Floor(root*4096);
            InverseRoot[entry]=(short)Math.Floor(4096/root);
        }
    }

    internal static ReadOnlySpan<short> SineTable=>Sine;
    internal static ReadOnlySpan<short> CosineTable=>Cosine;
    internal static ReadOnlySpan<short> RootTable=>Root;
    internal static ReadOnlySpan<short> InverseRootTable=>InverseRoot;

    /// <summary>Kernel 8003f8b0: the sine of the low 12 bits of the angle.</summary>
    public static int Sin(int angle)=>Sine[angle&0xfff];

    /// <summary>Kernel 8003f8cc: the cosine of the low 12 bits of the angle.</summary>
    public static int Cos(int angle)=>Cosine[angle&0xfff];

    /// <summary>Kernel SquareRoot0 80048c4c. The coprocessor counts the leading sign bits (LZCS/LZCR); an even
    /// count normalizes the operand to a mantissa (64..255 for positive, -256..-65 for negative via arithmetic shift)
    /// that indexes table 80056a00 (or the static kernel data at 80056780..800568fe immediately preceding it when a
    /// 32-bit squared distance overflows negative, e.g. Gear VM 0x4a lhu followed by 0x4f), and the entry is shifted
    /// back by half the exponent. 0 and -1 give 0.</summary>
    public static int SquareRoot0(int value)
    {
        if (value==0 || value==-1) return 0;
        int lzcr=value<0?BitOperations.LeadingZeroCount((uint)~value):BitOperations.LeadingZeroCount((uint)value);
        int even=lzcr&~1, mantissa=even>=24?value<<(even-24):value>>(24-even);
        int entry=value<0?RootNegative[mantissa+256]:Root[mantissa-64];
        return (int)((uint)(entry<<((31-even)>>1))>>12);
    }

    // Static SLUS_006.64 / SLUS_006.69 halfwords at 80056780..800568fe (192 entries, identical on both discs),
    // read by retail SquareRoot0 80048c4c when a negative 32-bit operand indexes 80056a00 + (mantissa - 64) * 2.
    static readonly short[] RootNegative=
    [
        4128,8064,7168,8064,0,0,26504,-32763,-24048,-32763,25801,-32763,25784,-32763,25796,-32763,
        -28956,-32767,4120,8064,4336,8064,4272,8064,4276,8064,4280,8064,29520,5378,-31588,64,
        8192,8224,8224,8224,8224,2056,2056,8200,8224,8224,8224,8224,8224,8224,8224,8224,
        6176,4112,4112,4112,4112,4112,4112,4112,1040,1028,1028,1028,1028,4100,4112,4112,
        4112,16705,16705,16705,257,257,257,257,257,257,257,257,257,257,4112,4112,
        4112,16962,16962,16962,514,514,514,514,514,514,514,514,514,514,4112,4112,
        32,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
        0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
        29520,5383,-30308,64,-28584,-32767,26216,-32764,26252,-32764,24132,-32764,25952,-32764,26012,-32764,
        26092,-32764,25308,-32764,24736,-32764,26988,-32764,25992,-32764,23900,-32764,26168,-32764,27736,-32764,
        23876,-32764,28084,-32764,26760,-32763,-26268,-32767,0,0,0,0,0,0,0,0,
        0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,
    ];

    // SQR on IR: the coprocessor squares the low 16 bits of each word.
    static int Square(int value) => PsxMath.Square16(value);

    /// <summary>Program 80088754: SquareRoot0 of X squared plus Z squared of a long vector. Each component is
    /// truncated to s16 before squaring, the Y square is computed and not added, and the sum wraps in 32
    /// bits.</summary>
    public static int LengthXZ(in BattlingVector vector)=>SquareRoot0(unchecked(Square(vector.X)+Square(vector.Z)));

    /// <summary>Program 800886fc: SquareRoot0 of the squared s16-truncated components of a long vector (SQR, 32-bit sums).</summary>
    public static int Length(in BattlingVector vector)=>SquareRoot0(unchecked(Square(vector.X)+Square(vector.Y)+Square(vector.Z)));

    /// <summary>Program 800887a4: SquareRoot0 of the squared s16-truncated differences of two points.</summary>
    public static int Distance(in BattlingVector from, in BattlingVector to)
        =>SquareRoot0(unchecked(Square(to.X-from.X)+Square(to.Y-from.Y)+Square(to.Z-from.Z)));

    /// <summary>Program 80088838: as 800887a4 without the Y difference.</summary>
    public static int DistanceXZ(in BattlingVector from, in BattlingVector to)
        =>SquareRoot0(unchecked(Square(to.X-from.X)+Square(to.Z-from.Z)));

    /// <summary>Kernel VectorNormalS 80048d68 (body 80048dd8): the s16-truncated components are squared and added
    /// (the retail add traps on overflow, as this does), the sum is normalized as in SquareRoot0 to index the
    /// inverse-root table 80056b94, and each component times that entry is shifted right by half the exponent.
    /// A zero vector stays zero.</summary>
    public static void Normalize(int x, int y, int z, out BattlingDirection normal)
    {
        int shortX=(short)x, shortY=(short)y, shortZ=(short)z;
        int sum=checked(shortX*shortX+shortY*shortY+shortZ*shortZ);
        if (sum==0) { normal=default; return; }
        int even=BitOperations.LeadingZeroCount((uint)sum)&~1, mantissa=even>=24?sum<<(even-24):sum>>(24-even);
        int factor=InverseRoot[mantissa-64], shift=(31-even)>>1;
        normal.X=(short)(shortX*factor>>shift); normal.Y=(short)(shortY*factor>>shift); normal.Z=(short)(shortZ*factor>>shift);
    }

    /// <summary>Kernel 8004a92c (RotMatrixYXZ): the rotation Ry.Rx.Rz of three s16 angles into the 3x3 part, translation
    /// left. Each angle indexes the sine/cosine pairs 800523f0 by its low 12 bits, a negative angle by the low 12 bits of
    /// its negation with the sine negated; every product is shifted right by 12 on its own, in the retail order.</summary>
    public static void RotMatrixYXZ(short angleX, short angleY, short angleZ, ref BattlingMatrix matrix)
    {
        var (sinX, cosX) = SinCos(angleX); var (sinY, cosY) = SinCos(angleY); var (sinZ, cosZ) = SinCos(angleZ);
        matrix.M12=(short)-sinX;
        matrix.M02=(short)(sinY*cosX>>12);
        matrix.M22=(short)(cosY*cosX>>12);
        matrix.M10=(short)(sinZ*cosX>>12);
        matrix.M11=(short)(cosZ*cosX>>12);
        int sinYsinX=sinY*sinX>>12, cosYsinX=cosY*sinX>>12;
        matrix.M00=(short)((cosY*cosZ>>12)+(sinYsinX*sinZ>>12));
        matrix.M01=(short)(-(cosY*sinZ>>12)+(sinYsinX*cosZ>>12));
        matrix.M21=(short)((sinY*sinZ>>12)+(cosYsinX*cosZ>>12));
        matrix.M20=(short)(-(sinY*cosZ>>12)+(cosYsinX*sinZ>>12));
    }

    // The sine/cosine pair of an s16 angle as 8004a92c, 8004ae4c and 8004afec read table 800523f0: the low 12 bits of a
    // non-negative angle, of the negation of a negative one with the sine negated.
    public static (int Sin, int Cos) SinCos(int angle) => angle >= 0 ? (Sine[angle & 0xfff], Cosine[angle & 0xfff]) : (-Sine[-angle & 0xfff], Cosine[-angle & 0xfff]);

    /// <summary>Kernel RotMatrixY 8004afec: the rotation about Y applied in front of the matrix (rows 0 and 2 become
    /// (cos.row0 + sin.row2) &gt;&gt; 12 and (cos.row2 - sin.row0) &gt;&gt; 12 from the old rows, 32-bit products, each
    /// stored as its low 16 bits); row 1 and the translation are left.</summary>
    public static void RotMatrixY(int angle, ref BattlingMatrix matrix)
    {
        var (sin, cos) = SinCos(angle);
        int m00 = matrix.M00, m01 = matrix.M01, m02 = matrix.M02, m20 = matrix.M20, m21 = matrix.M21, m22 = matrix.M22;
        unchecked
        {
            matrix.M00 = (short)(cos * m00 + sin * m20 >> 12); matrix.M01 = (short)(cos * m01 + sin * m21 >> 12); matrix.M02 = (short)(cos * m02 + sin * m22 >> 12);
            matrix.M20 = (short)(-sin * m00 + cos * m20 >> 12); matrix.M21 = (short)(-sin * m01 + cos * m21 >> 12); matrix.M22 = (short)(-sin * m02 + cos * m22 >> 12);
        }
    }

    /// <summary>Kernel RotMatrixX 8004ae4c: the rotation about X applied in front of the matrix (rows 1 and 2 become
    /// (cos.row1 - sin.row2) &gt;&gt; 12 and (sin.row1 + cos.row2) &gt;&gt; 12 from the old rows, each stored as its low 16
    /// bits); row 0 and the translation are left.</summary>
    public static void RotMatrixX(int angle, ref BattlingMatrix matrix)
    {
        var (sin, cos) = SinCos(angle);
        int m10 = matrix.M10, m11 = matrix.M11, m12 = matrix.M12, m20 = matrix.M20, m21 = matrix.M21, m22 = matrix.M22;
        unchecked
        {
            matrix.M10 = (short)(cos * m10 - sin * m20 >> 12); matrix.M11 = (short)(cos * m11 - sin * m21 >> 12); matrix.M12 = (short)(cos * m12 - sin * m22 >> 12);
            matrix.M20 = (short)(sin * m10 + cos * m20 >> 12); matrix.M21 = (short)(sin * m11 + cos * m21 >> 12); matrix.M22 = (short)(sin * m12 + cos * m22 >> 12);
        }
    }

    /// <summary>Kernel RotMatrixZ 8004b18c: the rotation about Z applied in front of the matrix (rows 0 and 1 become
    /// (cos.row0 - sin.row1) &gt;&gt; 12 and (sin.row0 + cos.row1) &gt;&gt; 12 from the old rows, each stored as its low 16
    /// bits); row 2 and the translation are left.</summary>
    public static void RotMatrixZ(int angle, ref BattlingMatrix matrix)
    {
        var (sin, cos) = SinCos(angle);
        int m00 = matrix.M00, m01 = matrix.M01, m02 = matrix.M02, m10 = matrix.M10, m11 = matrix.M11, m12 = matrix.M12;
        unchecked
        {
            matrix.M00 = (short)(cos * m00 - sin * m10 >> 12); matrix.M01 = (short)(cos * m01 - sin * m11 >> 12); matrix.M02 = (short)(cos * m02 - sin * m12 >> 12);
            matrix.M10 = (short)(sin * m00 + cos * m10 >> 12); matrix.M11 = (short)(sin * m01 + cos * m11 >> 12); matrix.M12 = (short)(sin * m02 + cos * m12 >> 12);
        }
    }

    /// <summary>Kernel MulMatrix0 8004920c: the rotation of a . b into the result (MVMVA per column of b, shifted right by 12,
    /// IR saturated to s16); the result's translation is left.</summary>
    public static void MulMatrix0(in BattlingMatrix a, in BattlingMatrix b, ref BattlingMatrix result)
    {
        var product = result;
        product.M00 = Row(a.M00, a.M01, a.M02, b.M00, b.M10, b.M20); product.M10 = Row(a.M10, a.M11, a.M12, b.M00, b.M10, b.M20); product.M20 = Row(a.M20, a.M21, a.M22, b.M00, b.M10, b.M20);
        product.M01 = Row(a.M00, a.M01, a.M02, b.M01, b.M11, b.M21); product.M11 = Row(a.M10, a.M11, a.M12, b.M01, b.M11, b.M21); product.M21 = Row(a.M20, a.M21, a.M22, b.M01, b.M11, b.M21);
        product.M02 = Row(a.M00, a.M01, a.M02, b.M02, b.M12, b.M22); product.M12 = Row(a.M10, a.M11, a.M12, b.M02, b.M12, b.M22); product.M22 = Row(a.M20, a.M21, a.M22, b.M02, b.M12, b.M22);
        result = product;
    }

    /// <summary>Kernel RotMatrix 8004abbc (the library routine, distinct from 8003f738): the rotation Rz.Ry.Rx of three s16
    /// angles into the 3x3 part, translation left. A negative angle reads the pairs 800523f0 at the low 12 bits of its
    /// negation, the sine negated; each product keeps its low 32 bits (multu) and shifts right by 12 on its own, in the
    /// routine's order.</summary>
    public static void RotMatrixZyx(short angleX, short angleY, short angleZ, ref BattlingMatrix matrix)
    {
        static int P(int a, int b) => unchecked(a * b) >> 12;
        var (sinX, cosX) = SinCos(angleX); var (sinY, cosY) = SinCos(angleY); var (sinZ, cosZ) = SinCos(angleZ);
        matrix.M20 = (short)-sinY;                                                    // 8004ac90 / 8004ac58
        matrix.M21 = (short)P(sinX, cosY); matrix.M22 = (short)P(cosX, cosY);
        matrix.M00 = (short)P(cosY, cosZ); matrix.M10 = (short)P(sinZ, cosY);
        int sinXsinY = P(sinX, sinY);
        matrix.M01 = (short)(P(sinXsinY, cosZ) - P(sinZ, cosX));
        matrix.M11 = (short)(P(sinXsinY, sinZ) + P(cosX, cosZ));
        int cosXsinY = P(sinY, cosX);
        matrix.M02 = (short)(P(cosXsinY, cosZ) + P(sinX, sinZ));
        matrix.M12 = (short)(P(cosXsinY, sinZ) - P(sinX, cosZ));
    }

    /// <summary>Kernel RotMatrix 8003f738: writes the rotation Rx.Ry.Rz of three angles into the 3x3 part and
    /// leaves the translation. Every product is shifted right by 12 on its own, and the three-factor terms shift
    /// twice, exactly in the retail order.</summary>
    public static void RotMatrix(int angleX, int angleY, int angleZ, ref BattlingMatrix matrix)
    {
        int sinX=Sine[angleX&0xfff], cosX=Cosine[angleX&0xfff], sinY=Sine[angleY&0xfff], cosY=Cosine[angleY&0xfff], sinZ=Sine[angleZ&0xfff], cosZ=Cosine[angleZ&0xfff];
        int cosZsinY=cosZ*-sinY>>12, sinZsinY=sinZ*-sinY>>12;
        matrix.M00=(short)(cosZ*cosY>>12);
        matrix.M01=(short)(-(sinZ*cosY)>>12);
        matrix.M02=(short)sinY;
        matrix.M10=(short)((sinZ*cosX>>12)-(cosZsinY*sinX>>12));
        matrix.M11=(short)((cosZ*cosX>>12)+(sinZsinY*sinX>>12));
        matrix.M12=(short)(-(cosY*sinX)>>12);
        matrix.M20=(short)((cosZsinY*cosX>>12)+(sinZ*sinX>>12));
        matrix.M21=(short)((cosZ*sinX>>12)-(sinZsinY*cosX>>12));
        matrix.M22=(short)(cosY*cosX>>12);
    }

    // MVMVA with the shift: one row times a short vector, IR result.
    static short Row(int a, int b, int c, int x, int y, int z)
    {
        int value=(int)((long)a*x+(long)b*y+(long)c*z>>12);
        return (short)(value<short.MinValue?short.MinValue:value>short.MaxValue?short.MaxValue:value);
    }

    // MVMVA with the shift: one row times a short vector, MAC result.
    static int LongRow(int a, int b, int c, int x, int y, int z)=>(int)((long)a*x+(long)b*y+(long)c*z>>12);

    /// <summary>Kernel CompMatrix 8004931c (its rotation part alone is MulMatrix0 8004920c): result = parent .
    /// local. Each rotation element is the row-column sum shifted right by 12 and saturated to s16. The
    /// translation is the parent rotation applied to the low 16 bits of each local translation word, shifted
    /// right by 12, plus the parent translation (a trapping add in retail, as here).</summary>
    public static void Compose(in BattlingMatrix parent, in BattlingMatrix local, out BattlingMatrix result)
    {
        BattlingMatrix composed;
        composed.M00=Row(parent.M00,parent.M01,parent.M02,local.M00,local.M10,local.M20);
        composed.M10=Row(parent.M10,parent.M11,parent.M12,local.M00,local.M10,local.M20);
        composed.M20=Row(parent.M20,parent.M21,parent.M22,local.M00,local.M10,local.M20);
        composed.M01=Row(parent.M00,parent.M01,parent.M02,local.M01,local.M11,local.M21);
        composed.M11=Row(parent.M10,parent.M11,parent.M12,local.M01,local.M11,local.M21);
        composed.M21=Row(parent.M20,parent.M21,parent.M22,local.M01,local.M11,local.M21);
        composed.M02=Row(parent.M00,parent.M01,parent.M02,local.M02,local.M12,local.M22);
        composed.M12=Row(parent.M10,parent.M11,parent.M12,local.M02,local.M12,local.M22);
        composed.M22=Row(parent.M20,parent.M21,parent.M22,local.M02,local.M12,local.M22);
        int x=(short)local.Tx, y=(short)local.Ty, z=(short)local.Tz;
        composed.Tx=checked(LongRow(parent.M00,parent.M01,parent.M02,x,y,z)+parent.Tx);
        composed.Ty=checked(LongRow(parent.M10,parent.M11,parent.M12,x,y,z)+parent.Ty);
        composed.Tz=checked(LongRow(parent.M20,parent.M21,parent.M22,x,y,z)+parent.Tz);
        result=composed;
    }

    private static short Scale16(short value, int factor) => unchecked((short)(value * factor >> 12));

    /// <summary>Kernel ScaleMatrixL 8004974c: row i of the rotation times scale i (32-bit product, shifted right by 12, kept to
    /// its low 16 bits).</summary>
    public static void ScaleMatrixRows(ref BattlingMatrix matrix, int x, int y, int z)
    {
        matrix.M00=Scale16(matrix.M00,x); matrix.M01=Scale16(matrix.M01,x); matrix.M02=Scale16(matrix.M02,x);
        matrix.M10=Scale16(matrix.M10,y); matrix.M11=Scale16(matrix.M11,y); matrix.M12=Scale16(matrix.M12,y);
        matrix.M20=Scale16(matrix.M20,z); matrix.M21=Scale16(matrix.M21,z); matrix.M22=Scale16(matrix.M22,z);
    }

    /// <summary>Kernel ScaleMatrix 80049dcc: column j of the rotation times scale j (32-bit product), shifted right by
    /// 12 and kept to its low 16 bits (no saturation, unlike 800731f8).</summary>
    public static void ScaleMatrix(ref BattlingMatrix matrix, int x, int y, int z)
    {
        matrix.M00=Scale16(matrix.M00,x); matrix.M10=Scale16(matrix.M10,x); matrix.M20=Scale16(matrix.M20,x);
        matrix.M01=Scale16(matrix.M01,y); matrix.M11=Scale16(matrix.M11,y); matrix.M21=Scale16(matrix.M21,y);
        matrix.M02=Scale16(matrix.M02,z); matrix.M12=Scale16(matrix.M12,z); matrix.M22=Scale16(matrix.M22,z);
    }

    /// <summary>Kernel 80049cec (ApplyMatrixSV into longs) and RotTrans 8004a6dc (with the translation): MVMVA of the
    /// rotation and an s16-truncated vector, MAC kept.</summary>
    public static BattlingVector ApplyShort(in BattlingMatrix matrix, int x, int y, int z, bool translate)
    {
        x=(short)x; y=(short)y; z=(short)z;
        int tx=translate?matrix.Tx:0, ty=translate?matrix.Ty:0, tz=translate?matrix.Tz:0;
        return new(unchecked((int)(((long)tx<<12)+(long)matrix.M00*x+(long)matrix.M01*y+(long)matrix.M02*z>>12)),
                   unchecked((int)(((long)ty<<12)+(long)matrix.M10*x+(long)matrix.M11*y+(long)matrix.M12*z>>12)),
                   unchecked((int)(((long)tz<<12)+(long)matrix.M20*x+(long)matrix.M21*y+(long)matrix.M22*z>>12)));
    }

    /// <summary>Kernel OuterProduct12 8004a480: a x b with a's s16-truncated components on the matrix diagonal and b's in
    /// IR, OP with the shift (MAC kept).</summary>
    public static BattlingVector OuterProduct12(in BattlingVector a, in BattlingVector b)
    {
        long d1=(short)a.X, d2=(short)a.Y, d3=(short)a.Z, i1=(short)b.X, i2=(short)b.Y, i3=(short)b.Z;
        return new(unchecked((int)(d2*i3-d3*i2>>12)), unchecked((int)(d3*i1-d1*i3>>12)), unchecked((int)(d1*i2-d2*i1>>12)));
    }

    /// <summary>Kernel OuterProduct0 8004a4d8: as <see cref="OuterProduct12"/> with OP sf=0 (4b70000c): the products are kept
    /// unshifted (MAC1..3, low 32 bits).</summary>
    public static BattlingVector OuterProduct0(in BattlingVector a, in BattlingVector b)
    {
        long d1=(short)a.X, d2=(short)a.Y, d3=(short)a.Z, i1=(short)b.X, i2=(short)b.Y, i3=(short)b.Z;
        return new(unchecked((int)(d2*i3-d3*i2)), unchecked((int)(d3*i1-d1*i3)), unchecked((int)(d1*i2-d2*i1)));
    }

    /// <summary>Program 800731f8: multiplies the three columns of the rotation by three s16 factors (4096 = 1.0),
    /// each product shifted right by 12 and saturated to s16.</summary>
    public static void ScaleColumns(ref BattlingMatrix matrix, short x, short y, short z)
    {
        matrix.M00=Row(matrix.M00,0,0,x,0,0); matrix.M10=Row(matrix.M10,0,0,x,0,0); matrix.M20=Row(matrix.M20,0,0,x,0,0);
        matrix.M01=Row(matrix.M01,0,0,y,0,0); matrix.M11=Row(matrix.M11,0,0,y,0,0); matrix.M21=Row(matrix.M21,0,0,y,0,0);
        matrix.M02=Row(matrix.M02,0,0,z,0,0); matrix.M12=Row(matrix.M12,0,0,z,0,0); matrix.M22=Row(matrix.M22,0,0,z,0,0);
    }

    /// <summary>Kernel ApplyMatrixLV 8004947c (and ApplyRotMatrixLV 8004998c, the same arithmetic on the matrix
    /// 80049efc loaded): the rotation applied to a long vector. Each component is split in sign and magnitude
    /// into a part above bit 15 and the low 15 bits; the high parts are multiplied without a shift and then
    /// shifted left by 3, the low parts are multiplied and shifted right by 12, and the two are added in 32
    /// bits.</summary>
    public static void Apply(in BattlingMatrix matrix, in BattlingVector vector, out BattlingVector result)
    {
        Split(vector.X,out int highX,out int lowX); Split(vector.Y,out int highY,out int lowY); Split(vector.Z,out int highZ,out int lowZ);
        BattlingVector applied;
        applied.X=unchecked(LongRow(matrix.M00,matrix.M01,matrix.M02,lowX,lowY,lowZ)+(matrix.M00*highX+matrix.M01*highY+matrix.M02*highZ<<3));
        applied.Y=unchecked(LongRow(matrix.M10,matrix.M11,matrix.M12,lowX,lowY,lowZ)+(matrix.M10*highX+matrix.M11*highY+matrix.M12*highZ<<3));
        applied.Z=unchecked(LongRow(matrix.M20,matrix.M21,matrix.M22,lowX,lowY,lowZ)+(matrix.M20*highX+matrix.M21*highY+matrix.M22*highZ<<3));
        result=applied;
    }

    // The high part enters IR and keeps its low 16 bits.
    static void Split(int value, out int high, out int low)
    {
        if (value>=0) { high=(short)(value>>15); low=value&0x7fff; return; }
        int magnitude=unchecked(-value);
        high=(short)unchecked(-(magnitude>>15)); low=-(magnitude&0x7fff);
    }

    /// <summary>The transpose kernel 8004a8ec builds (rotation only).</summary>
    public static void Transpose(in BattlingMatrix matrix, out BattlingMatrix result)
    {
        result=matrix;
        result.M01=matrix.M10; result.M10=matrix.M01; result.M02=matrix.M20; result.M20=matrix.M02; result.M12=matrix.M21; result.M21=matrix.M12;
    }

    /// <summary>Program 8008b650: turns an angle toward a target by a step, the short way round. At exactly half
    /// a turn the direction is the low bit of one generator value (set: backward). A turn that passes the target
    /// lands on it. The result is the low 16 bits, signed; an angle already congruent to the target modulo 4096
    /// is returned unchanged.</summary>
    public static short Approach(int current, int target, int step, ref BattlingRandom random)
    {
        int turn=unchecked(current-target)&0xfff;
        if (turn==0) return (short)current;
        bool backward=turn==0x800?(random.Next()&1)!=0:turn<0x800;
        int moved=unchecked(backward?current-step:current+step), rest=((short)moved-(short)target)&0xfff;
        return (backward?rest<=0x800:rest>=0x800)?(short)moved:(short)target;
    }
}

/// <summary>Kernel ratan2 8004b32c over its octant table 80057030 (1025 s16 entries, the arctangent of n/1024 in
/// 4096ths of a turn). The table is original data without a closed form and is supplied by the installed
/// content.</summary>
public sealed class BattlingArctangent
{
    public const int OctantEntries=1025;
    readonly short[] _octant;

    /// <summary>The octant from the boot executable (80057030, 1025 halfwords), the one place it is read.</summary>
    public static BattlingArctangent FromExecutable(byte[] executable)
    {
        if (executable.Length < 2048 + 28) throw new System.IO.InvalidDataException("The boot executable has no header.");
        long load = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan(24));
        long offset = 2048 + 0x80057030L - load;
        if (offset < 2048 || offset + OctantEntries * 2 > executable.Length) throw new System.IO.InvalidDataException("The ratan2 octant 80057030 lies outside the boot executable.");
        var octant = new short[OctantEntries];
        for (int index = 0; index < octant.Length; index++) octant[index] = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(executable.AsSpan((int)offset + index * 2));
        return new(octant);
    }

    /// <summary>The octant table (a copy).</summary>
    public short[] Octant => (short[])_octant.Clone();

    public BattlingArctangent(ReadOnlySpan<short> octant)
    {
        if (octant.Length!=OctantEntries) throw new ArgumentException("The ratan2 octant table has 1025 entries.",nameof(octant));
        _octant=octant.ToArray();
    }

    /// <summary>8004b32c(a, b): the angle of (a, b) in -0x800..0x800, 0 along +b and 0x400 along +a. Both
    /// operands are made positive; the smaller is divided by the larger as a 10-bit fraction (the larger is
    /// shifted down instead when the smaller has bits at 0x200000 or above) to index the octant, which is
    /// reflected at 0x400 when a is the larger, at 0x800 for negative b, and negated for negative a. The most
    /// negative word has no magnitude and is refused.</summary>
    public int Atan2(int a, int b)
    {
        if (a==int.MinValue || b==int.MinValue) throw new ArgumentOutOfRangeException(nameof(a),"ratan2 has no rule for the most negative word.");
        bool mirrored=b<0, negative=a<0;
        if (mirrored) b=-b;
        if (negative) a=-a;
        if (a==0 && b==0) return 0;
        int angle=a<b?_octant[(a&0x7fe00000)!=0?a/(b>>10):(a<<10)/b]:0x400-_octant[(b&0x7fe00000)!=0?b/(a>>10):(b<<10)/a];
        if (mirrored) angle=0x800-angle;
        return negative?-angle:angle;
    }
}
