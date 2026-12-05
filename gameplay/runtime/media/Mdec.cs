// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;

namespace Xeno.Media;

/// <summary>
/// PlayStation MDEC frame decoder for STR bitstreams, versions 2 and 3. The bitstream is little-endian 16-bit words
/// read most-significant bit first: a header (u16 code count, u16 0x3800, u16 quantization scale, u16 version), then
/// macroblocks in column order (x outer, y inner), each six 8x8 blocks Cr, Cb, Y0, Y1, Y2, Y3. A block is a DC value
/// (v2: 10-bit signed; v3: MPEG-1 DC size code and differential) followed by MPEG-1 AC run/level codes, escape
/// 000001 + 6-bit run + 10-bit level, ending at EOB "10". Output is 4:2:0 YCbCr, full range.
/// Arithmetic (dequantization, integer IDCT, rounding) follows the reference decoder bit for bit.
/// </summary>
public static class Mdec
{
    private static readonly byte[] ZigZag =
    {
        0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5, 12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
        35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51, 58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
    };
    /// <summary>The MDEC quantization table (MPEG-1 default intra matrix), natural order.</summary>
    private static readonly byte[] Quant =
    {
        8, 16, 19, 22, 26, 27, 29, 34, 16, 16, 22, 24, 27, 29, 34, 37, 19, 22, 26, 27, 29, 34, 34, 38, 22, 22, 26, 27, 29, 34, 37, 40,
        22, 26, 27, 29, 32, 35, 40, 48, 26, 27, 29, 32, 35, 40, 48, 58, 26, 27, 29, 34, 38, 46, 56, 69, 27, 29, 35, 38, 46, 56, 69, 83,
    };

    // MPEG-1 table B.14 (dct_coeff_next): code bits (without the sign bit), run, level.
    private static readonly (string Code, int Run, int Level)[] AcCodes =
    {
        ("11",0,1),("011",1,1),("0100",0,2),("0101",2,1),("00101",0,3),("00111",3,1),("00110",4,1),("000110",1,2),("000111",5,1),
        ("000101",6,1),("000100",7,1),("0000110",0,4),("0000100",2,2),("0000111",8,1),("0000101",9,1),("00100110",0,5),("00100001",0,6),
        ("00100101",1,3),("00100100",3,2),("00100111",10,1),("00100011",11,1),("00100010",12,1),("00100000",13,1),("0000001010",0,7),
        ("0000001100",1,4),("0000001011",2,3),("0000001111",4,2),("0000001001",5,2),("0000001110",14,1),("0000001101",15,1),
        ("0000001000",16,1),("000000011101",0,8),("000000011000",0,9),("000000010011",0,10),("000000010000",0,11),("000000011011",1,5),
        ("000000010100",2,4),("000000011100",3,3),("000000010010",4,3),("000000011110",6,2),("000000010101",7,2),("000000010001",8,2),
        ("000000011111",17,1),("000000011010",18,1),("000000011001",19,1),("000000010111",20,1),("000000010110",21,1),
        ("0000000011010",0,12),("0000000011001",0,13),("0000000011000",0,14),("0000000010111",0,15),("0000000010110",1,6),
        ("0000000010101",1,7),("0000000010100",2,5),("0000000010011",3,4),("0000000010010",5,3),("0000000010001",9,2),
        ("0000000010000",10,2),("0000000011111",22,1),("0000000011110",23,1),("0000000011101",24,1),("0000000011100",25,1),
        ("0000000011011",26,1),("00000000011111",0,16),("00000000011110",0,17),("00000000011101",0,18),("00000000011100",0,19),
        ("00000000011011",0,20),("00000000011010",0,21),("00000000011001",0,22),("00000000011000",0,23),("00000000010111",0,24),
        ("00000000010110",0,25),("00000000010101",0,26),("00000000010100",0,27),("00000000010011",0,28),("00000000010010",0,29),
        ("00000000010001",0,30),("00000000010000",0,31),("000000000011000",0,32),("000000000010111",0,33),("000000000010110",0,34),
        ("000000000010101",0,35),("000000000010100",0,36),("000000000010011",0,37),("000000000010010",0,38),("000000000010001",0,39),
        ("000000000010000",0,40),("000000000011111",1,8),("000000000011110",1,9),("000000000011101",1,10),("000000000011100",1,11),
        ("000000000011011",1,12),("000000000011010",1,13),("000000000011001",1,14),("0000000000010011",1,15),("0000000000010010",1,16),
        ("0000000000010001",1,17),("0000000000010000",1,18),("0000000000010100",6,3),("0000000000011010",11,2),("0000000000011001",12,2),
        ("0000000000011000",13,2),("0000000000010111",14,2),("0000000000010110",15,2),("0000000000010101",16,2),("0000000000011111",27,1),
        ("0000000000011110",28,1),("0000000000011101",29,1),("0000000000011100",30,1),("0000000000011011",31,1),
    };
    private const int Eob = -1, Escape = -2;
    // Indexed by the next 16 bits: (run, level or Eob/Escape, code length); length 0 = invalid code.
    private static readonly (sbyte Run, short Level, byte Length)[] AcTable = BuildAc();
    private static readonly (string Code, int Size)[] LumaDc =
        { ("100",0),("00",1),("01",2),("101",3),("110",4),("1110",5),("11110",6),("111110",7),("1111110",8),("11111110",9),("111111110",10),("111111111",11) };
    private static readonly (string Code, int Size)[] ChromaDc =
        { ("00",0),("01",1),("10",2),("110",3),("1110",4),("11110",5),("111110",6),("1111110",7),("11111110",8),("111111110",9),("1111111110",10),("1111111111",11) };

    private static (sbyte, short, byte)[] BuildAc()
    {
        var table = new (sbyte, short, byte)[1 << 16];
        void Fill(string code, int run, int level)
        {
            int length = code.Length, value = Convert.ToInt32(code, 2), span = 1 << (16 - length);
            for (int at = value << (16 - length), end = at + span; at < end; at++)
            {
                if (table[at].Item3 != 0) throw new InvalidOperationException("Ambiguous MPEG-1 coefficient code " + code);
                table[at] = ((sbyte)run, (short)level, (byte)length);
            }
        }
        Fill("10", 0, Eob); Fill("000001", 0, Escape);
        foreach (var (code, run, level) in AcCodes) Fill(code, run, level);
        return table;
    }

    private ref struct Bits
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _bit;
        public Bits(ReadOnlySpan<byte> data) { _data = data; _bit = 0; }
        // Byte k of the big-endian bit order is byte k^1 of the little-endian 16-bit words.
        private int Byte(int index) { index ^= 1; return index < _data.Length ? _data[index] : 0; }
        public int Peek(int count)
        {
            int at = _bit >> 3, offset = _bit & 7;
            uint window = (uint)(Byte(at) << 24 | Byte(at + 1) << 16 | Byte(at + 2) << 8 | Byte(at + 3));
            return (int)((window << offset) >> (32 - count));
        }
        public void Skip(int count) { _bit += count; }
        public int Read(int count) { int value = Peek(count); _bit += count; return value; }
        public int ReadSigned(int count) { int value = Read(count); return (value << (32 - count)) >> (32 - count); }
        public bool Overrun => _bit > _data.Length * 8 + 32;
    }

    /// <summary>Frame header: (quantization scale, version).</summary>
    public static (int Scale, int Version) Header(ReadOnlySpan<byte> bitstream)
    {
        if (bitstream.Length < 8) throw new InvalidDataException("MDEC frame has no header.");
        return (BinaryPrimitives.ReadUInt16LittleEndian(bitstream[4..]), BinaryPrimitives.ReadUInt16LittleEndian(bitstream[6..]));
    }

    /// <summary>Decodes a frame into 4:2:0 planes: <paramref name="y"/> width*height, chroma (width/2)*(height/2).</summary>
    public static void Decode(ReadOnlySpan<byte> bitstream, int width, int height, Span<byte> y, Span<byte> cb, Span<byte> cr)
    {
        if (width % 16 != 0 || height % 16 != 0) throw new InvalidDataException("MDEC frames are whole macroblocks.");
        if (y.Length < width * height || cb.Length < width * height / 4 || cr.Length < width * height / 4) throw new ArgumentException("Plane buffers are too small.");
        var (scale, version) = Header(bitstream);
        if (version is not (2 or 3)) throw new InvalidDataException($"Unsupported MDEC bitstream version {version}.");
        var bits = new Bits(bitstream); bits.Skip(64);
        Span<short> block = stackalloc short[64];
        Span<int> lastDc = stackalloc int[3];
        lastDc[0] = lastDc[1] = lastDc[2] = 128;
        int chromaWidth = width / 2;
        for (int mbx = 0; mbx < width / 16; mbx++)
        for (int mby = 0; mby < height / 16; mby++)
        {
            for (int n = 0; n < 6; n++)
            {
                // Stream order Cr, Cb, Y0..Y3 (reference block indices 5, 4, 0, 1, 2, 3).
                int index = n switch { 0 => 5, 1 => 4, _ => n - 2 };
                DecodeBlock(ref bits, block, index, scale, version, lastDc);
                if (index < 4)
                {
                    int x = mbx * 16 + (index & 1) * 8, row = mby * 16 + (index >> 1) * 8;
                    Idct.Put(block, y.Slice(row * width + x), width);
                }
                else Idct.Put(block, (index == 4 ? cb : cr).Slice(mby * 8 * chromaWidth + mbx * 8), chromaWidth);
            }
            if (bits.Overrun) throw new InvalidDataException("MDEC bitstream ended inside a macroblock.");
        }
    }

    private static void DecodeBlock(scoped ref Bits bits, scoped Span<short> block, int n, int scale, int version, scoped Span<int> lastDc)
    {
        block.Clear();
        if (version == 2) block[0] = (short)(2 * bits.ReadSigned(10) + 1024);
        else
        {
            int component = n <= 3 ? 0 : n - 3;
            int size = DcSize(ref bits, component == 0 ? LumaDc : ChromaDc), diff = 0;
            if (size != 0)
            {
                diff = bits.Read(size);
                if ((diff & (1 << (size - 1))) == 0) diff -= (1 << size) - 1;
            }
            lastDc[component] += diff;
            block[0] = (short)(lastDc[component] * 8);
        }
        int i = 0;
        while (true)
        {
            var (run, level, length) = AcTable[bits.Peek(16)];
            if (length == 0) throw new InvalidDataException("Invalid MDEC coefficient code.");
            bits.Skip(length);
            if (level == Eob) break;
            int value;
            if (level == Escape)
            {
                i += bits.Read(6) + 1;
                value = bits.ReadSigned(10);
                if (i > 63) throw new InvalidDataException("MDEC coefficient run passes the block.");
                int j = ZigZag[i];
                if (value < 0) { value = -value; value = (int)((uint)(value * scale * Quant[j]) >> 3); value = (value - 1) | 1; value = -value; }
                else { value = (int)((uint)(value * scale * Quant[j]) >> 3); value = (value - 1) | 1; }
                block[j] = (short)value;
            }
            else
            {
                i += run + 1;
                if (i > 63) throw new InvalidDataException("MDEC coefficient run passes the block.");
                int j = ZigZag[i];
                value = (level * scale * Quant[j]) >> 3;
                if (bits.Read(1) != 0) value = -value;
                block[j] = (short)value;
            }
        }
    }

    private static int DcSize(scoped ref Bits bits, (string Code, int Size)[] table)
    {
        int peek = bits.Peek(10);
        foreach (var (code, size) in table)
            if (peek >> (10 - code.Length) == Convert.ToInt32(code, 2)) { bits.Skip(code.Length); return size; }
        throw new InvalidDataException("Invalid MDEC DC size code.");
    }

    /// <summary>Full-range BT.601 (JFIF) YCbCr 4:2:0 to RGB8, each chroma sample covering 2x2 pixels.</summary>
    public static void ToRgb(ReadOnlySpan<byte> y, ReadOnlySpan<byte> cb, ReadOnlySpan<byte> cr, int width, int height, Span<byte> rgb)
    {
        int chromaWidth = width / 2;
        for (int row = 0; row < height; row++)
        for (int x = 0; x < width; x++)
        {
            int c = (row >> 1) * chromaWidth + (x >> 1);
            int luma = y[row * width + x] << 16, u = cb[c] - 128, v = cr[c] - 128;
            int at = (row * width + x) * 3;
            rgb[at] = PsxMath.ClipByte((luma + 91881 * v + 32768) >> 16);
            rgb[at + 1] = PsxMath.ClipByte((luma - 22554 * u - 46802 * v + 32768) >> 16);
            rgb[at + 2] = PsxMath.ClipByte((luma + 116130 * u + 32768) >> 16);
        }
    }
}

/// <summary>Integer 8x8 inverse DCT with 11-bit row and 20-bit column shifts, output clipped to 0..255.</summary>
public static class Idct
{
    private const int W1 = 22725, W2 = 21407, W3 = 19266, W4 = 16383, W5 = 12873, W6 = 8867, W7 = 4520, RowShift = 11, ColShift = 20;

    public static void Put(Span<short> block, Span<byte> destination, int stride)
    {
        for (int row = 0; row < 8; row++) Row(block.Slice(row * 8, 8));
        for (int column = 0; column < 8; column++) Column(block, column, destination, stride);
    }

    private static void Row(Span<short> r)
    {
        if (r[1] == 0 && r[2] == 0 && r[3] == 0 && r[4] == 0 && r[5] == 0 && r[6] == 0 && r[7] == 0)
        {
            short dc = (short)(r[0] * 8);
            for (int i = 0; i < 8; i++) r[i] = dc;
            return;
        }
        int a0 = W4 * r[0] + (1 << (RowShift - 1)), a1 = a0, a2 = a0, a3 = a0;
        a0 += W2 * r[2]; a1 += W6 * r[2]; a2 -= W6 * r[2]; a3 -= W2 * r[2];
        int b0 = W1 * r[1] + W3 * r[3], b1 = W3 * r[1] - W7 * r[3], b2 = W5 * r[1] - W1 * r[3], b3 = W7 * r[1] - W5 * r[3];
        if (r[4] != 0 || r[5] != 0 || r[6] != 0 || r[7] != 0)
        {
            a0 += W4 * r[4] + W6 * r[6]; a1 += -W4 * r[4] - W2 * r[6]; a2 += -W4 * r[4] + W2 * r[6]; a3 += W4 * r[4] - W6 * r[6];
            b0 += W5 * r[5] + W7 * r[7]; b1 += -W1 * r[5] - W5 * r[7]; b2 += W7 * r[5] + W3 * r[7]; b3 += W3 * r[5] - W1 * r[7];
        }
        r[0] = (short)((a0 + b0) >> RowShift); r[7] = (short)((a0 - b0) >> RowShift);
        r[1] = (short)((a1 + b1) >> RowShift); r[6] = (short)((a1 - b1) >> RowShift);
        r[2] = (short)((a2 + b2) >> RowShift); r[5] = (short)((a2 - b2) >> RowShift);
        r[3] = (short)((a3 + b3) >> RowShift); r[4] = (short)((a3 - b3) >> RowShift);
    }

    private static void Column(Span<short> block, int c, Span<byte> destination, int stride)
    {
        int c0 = block[c], c1 = block[8 + c], c2 = block[16 + c], c3 = block[24 + c], c4 = block[32 + c], c5 = block[40 + c], c6 = block[48 + c], c7 = block[56 + c];
        int a0 = W4 * (c0 + ((1 << (ColShift - 1)) / W4)), a1 = a0, a2 = a0, a3 = a0;
        a0 += W2 * c2; a1 += W6 * c2; a2 += -W6 * c2; a3 += -W2 * c2;
        int b0 = W1 * c1 + W3 * c3, b1 = W3 * c1 - W7 * c3, b2 = W5 * c1 - W1 * c3, b3 = W7 * c1 - W5 * c3;
        a0 += W4 * c4; a1 -= W4 * c4; a2 -= W4 * c4; a3 += W4 * c4;
        b0 += W5 * c5; b1 -= W1 * c5; b2 += W7 * c5; b3 += W3 * c5;
        a0 += W6 * c6; a1 -= W2 * c6; a2 += W2 * c6; a3 -= W6 * c6;
        b0 += W7 * c7; b1 -= W5 * c7; b2 += W3 * c7; b3 -= W1 * c7;
        destination[c] = PsxMath.ClipByte((a0 + b0) >> ColShift);
        destination[stride + c] = PsxMath.ClipByte((a1 + b1) >> ColShift);
        destination[2 * stride + c] = PsxMath.ClipByte((a2 + b2) >> ColShift);
        destination[3 * stride + c] = PsxMath.ClipByte((a3 + b3) >> ColShift);
        destination[4 * stride + c] = PsxMath.ClipByte((a3 - b3) >> ColShift);
        destination[5 * stride + c] = PsxMath.ClipByte((a2 - b2) >> ColShift);
        destination[6 * stride + c] = PsxMath.ClipByte((a1 - b1) >> ColShift);
        destination[7 * stride + c] = PsxMath.ClipByte((a0 - b0) >> ColShift);
    }
}
