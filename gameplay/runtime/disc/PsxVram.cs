// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Disc;

/// <summary>One rectangle of a TIM: its stored position and size in VRAM words, and its words.</summary>
public readonly record struct TimBlock(int X, int Y, int Width, int Height, ReadOnlyMemory<byte> Words);

/// <summary>A PlayStation TIM (magic 0x10): flags bits 0-1 the pixel mode (4/8/15/24 bit), bit 3 a CLUT block first.</summary>
public sealed class PsxTim
{
    public int PixelMode { get; }
    public TimBlock? Clut { get; }
    public TimBlock Pixels { get; }
    /// <summary>Bytes the TIM occupies from its start (header, CLUT and pixel blocks).</summary>
    public int Length { get; }

    public PsxTim(byte[] file, int start)
    {
        var memory = file.AsMemory(start); var data = memory;
        if (data.Length < 8 || BinaryPrimitives.ReadUInt32LittleEndian(data.Span) != 0x10) throw new InvalidDataException("TIM: missing magic 0x10.");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[4..]);
        if ((flags & ~0xfu) != 0) throw new InvalidDataException($"TIM: unknown flag bits {flags:#x}.");
        PixelMode = (int)(flags & 7);
        int offset = 8;
        TimBlock Block()
        {
            if (offset + 12 > data.Length) throw new InvalidDataException("TIM: truncated block header.");
            var span = data.Span;
            int size = BinaryPrimitives.ReadInt32LittleEndian(span[offset..]);
            int x = BinaryPrimitives.ReadUInt16LittleEndian(span[(offset + 4)..]), y = BinaryPrimitives.ReadUInt16LittleEndian(span[(offset + 6)..]);
            int width = BinaryPrimitives.ReadUInt16LittleEndian(span[(offset + 8)..]), height = BinaryPrimitives.ReadUInt16LittleEndian(span[(offset + 10)..]);
            if (size != 12 + 2 * width * height || offset + size > data.Length) throw new InvalidDataException($"TIM: block size {size} does not match {width}x{height} words.");
            var block = new TimBlock(x, y, width, height, memory.Slice(offset + 12, width * height * 2));
            offset += size; return block;
        }
        if ((flags & 8) != 0) Clut = Block();
        Pixels = Block();
        Length = offset;
    }

    public static PsxTim Read(byte[] file, int start = 0) => new(file, start);
}

/// <summary>
/// The 1024x512 16-bit PlayStation frame buffer the field loaders fill, and the texture-page decoder every model,
/// sprite and background picture reads through. One implementation for fields, battles and maps.
/// </summary>
public sealed class PsxVram
{
    public const int Width = 1024, Height = 512;
    public ushort[] Words { get; }

    public PsxVram() { Words = new ushort[Width * Height]; }
    private PsxVram(ushort[] words) { Words = words; }
    public PsxVram Clone() => new((ushort[])Words.Clone());

    public ushort this[int x, int y] => Words[y * Width + x];

    /// <summary>Raised after every write with the written rectangle (x, y, width, height): the live owner re-decodes the
    /// pictures that read it. Load-time writes happen before anything listens.</summary>
    public event Action<int, int, int, int>? Written;
    private void Changed(int x, int y, int width, int height) { if (width > 0 && height > 0) Written?.Invoke(x, y, width, height); }

    /// <summary>LoadImage of 16-bit words, row by row (libgpu 80044894).</summary>
    public void Write(int x, int y, int width, int height, ReadOnlySpan<ushort> words)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > Width || y + height > Height) throw new InvalidDataException($"VRAM upload ({x},{y},{width},{height}) leaves the frame buffer.");
        if (words.Length < width * height) throw new InvalidDataException($"VRAM upload ({x},{y},{width},{height}) has only {words.Length} words.");
        for (int row = 0; row < height; row++) words.Slice(row * width, width).CopyTo(Words.AsSpan((y + row) * Width + x, width));
        Changed(x, y, width, height);
    }

    /// <summary>StoreImage (libgpu 800448f8): the words of a rectangle, row by row.</summary>
    public ushort[] Read(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > Width || y + height > Height) throw new InvalidDataException($"VRAM read ({x},{y},{width},{height}) leaves the frame buffer.");
        var words = new ushort[width * height];
        for (int row = 0; row < height; row++) Array.Copy(Words, (y + row) * Width + x, words, row * width, width);
        return words;
    }

    /// <summary>
    /// MoveImage (libgpu 8004495c, GPU command 0x80): returns without a copy when the width or height is 0; otherwise the
    /// GPU reads the whole source and writes it, each coordinate wrapping inside the 1024x512 frame buffer and the size
    /// masked as the GPU masks it ((n - 1) &amp; 0x3ff / 0x1ff, plus 1).
    /// </summary>
    public void Move(int sx, int sy, int width, int height, int dx, int dy)
    {
        if ((short)width == 0 || (short)height == 0) return;
        width = ((width - 1) & 0x3ff) + 1; height = ((height - 1) & 0x1ff) + 1;
        var buffer = new ushort[width * height];
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++) buffer[row * width + column] = Words[((sy + row) & 511) * Width + ((sx + column) & 1023)];
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++) Words[((dy + row) & 511) * Width + ((dx + column) & 1023)] = buffer[row * width + column];
        ChangedWrapped(dx & 1023, dy & 511, width, height);
    }

    private void ChangedWrapped(int x, int y, int width, int height)
    {
        Changed(x, y, Math.Min(width, Width - x), Math.Min(height, Height - y));
        if (x + width > Width) Changed(0, y, x + width - Width, Math.Min(height, Height - y));
        if (y + height > Height) Changed(x, 0, Math.Min(width, Width - x), y + height - Height);
        if (x + width > Width && y + height > Height) Changed(0, 0, x + width - Width, y + height - Height);
    }

    /// <summary>
    /// ClearImage (libgpu 80044764 -> _clr 80045e44): the width is clipped to 0..1023 and the height to 0..511 (the VRAM
    /// size less one, 800568d4/6). A rectangle whose x and width are multiples of 64 is a GPU fill (command 0x02: from
    /// x &amp; 0x3f0, width ((w &amp; 0x3ff) + 15) &amp; ~15, height h &amp; 0x1ff, wrapping inside the frame buffer); any other is
    /// drawn as a monochrome rectangle (command 0x60) with the draw area opened to the whole VRAM, offset 0 and no mask:
    /// exactly (x, y, w, h), x and y as the GPU's signed 11-bit vertex, clipped to the frame buffer. Either way each word is
    /// the colour's top five bits per channel, bit 15 clear.
    /// </summary>
    public void Fill(int x, int y, int width, int height, int red, int green, int blue)
    {
        width = Math.Clamp((int)(short)width, 0, Width - 1); height = Math.Clamp((int)(short)height, 0, Height - 1);
        ushort word = (ushort)((red & 0xff) >> 3 | ((green & 0xff) >> 3) << 5 | ((blue & 0xff) >> 3) << 10);
        if ((x & 0x3f) == 0 && (width & 0x3f) == 0)
        {
            x &= 0x3f0; y &= 0x1ff; width = ((width & 0x3ff) + 15) & ~15; height &= 0x1ff;
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++) Words[((y + row) & 511) * Width + ((x + column) & 1023)] = word;
            ChangedWrapped(x, y, width, height);
            return;
        }
        int left = (x << 21) >> 21, top = (y << 21) >> 21;
        int x0 = Math.Max(left, 0), y0 = Math.Max(top, 0), x1 = Math.Min(left + width, Width), y1 = Math.Min(top + height, Height);
        if (x1 <= x0 || y1 <= y0) return;
        for (int row = y0; row < y1; row++) Words.AsSpan(row * Width + x0, x1 - x0).Fill(word);
        Changed(x0, y0, x1 - x0, y1 - y0);
    }

    /// <summary>LoadImage: <paramref name="width"/> x <paramref name="height"/> little-endian words at (x, y).</summary>
    public void Write(int x, int y, int width, int height, ReadOnlySpan<byte> words)
    {
        if (x < 0 || y < 0 || width < 0 || height < 0 || x + width > Width || y + height > Height) throw new InvalidDataException($"VRAM upload ({x},{y},{width},{height}) leaves the frame buffer.");
        if (words.Length < width * height * 2) throw new InvalidDataException($"VRAM upload ({x},{y},{width},{height}) has only {words.Length} bytes.");
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
                Words[(y + row) * Width + x + column] = BinaryPrimitives.ReadUInt16LittleEndian(words[((row * width + column) * 2)..]);
        Changed(x, y, width, height);
    }

    /// <summary>MoveImage (GPU 0x80 VRAM-to-VRAM copy).</summary>
    public void Copy(int sx, int sy, int width, int height, int dx, int dy)
    {
        if (sx < 0 || sy < 0 || dx < 0 || dy < 0 || sx + width > Width || dx + width > Width || sy + height > Height || dy + height > Height) throw new InvalidDataException($"VRAM copy ({sx},{sy},{width},{height})->({dx},{dy}) leaves the frame buffer.");
        var buffer = new ushort[width * height];
        for (int row = 0; row < height; row++) Array.Copy(Words, (sy + row) * Width + sx, buffer, row * width, width);
        for (int row = 0; row < height; row++) Array.Copy(buffer, row * width, Words, (dy + row) * Width + dx, width);
        Changed(dx, dy, width, height);
    }

    /// <summary>
    /// Uploads a TIM as PsyQ OpenTIM/ReadTIM/LoadImage do: the CLUT block, then the pixel block, each at its stored
    /// rectangle unless replaced. Returns the written rectangles, pixels first.
    /// </summary>
    public IReadOnlyList<(int X, int Y, int Width, int Height)> Upload(PsxTim tim, (int X, int Y)? pixelsAt = null, (int X, int Y)? clutAt = null, (int Width, int Height)? clutSize = null)
    {
        var written = new List<(int, int, int, int)>();
        if (tim.Clut is { } clut)
        {
            var (x, y) = clutAt ?? (clut.X, clut.Y);
            var (width, height) = clutSize ?? (clut.Width, clut.Height);
            if (width * height > clut.Width * clut.Height) throw new InvalidDataException($"TIM CLUT upload {width}x{height} exceeds the stored {clut.Width}x{clut.Height} block.");
            Write(x, y, width, height, clut.Words.Span);
            written.Add((x, y, width, height));
        }
        var pixels = tim.Pixels; var (px, py) = pixelsAt ?? (pixels.X, pixels.Y);
        Write(px, py, pixels.Width, pixels.Height, pixels.Words.Span);
        written.Insert(0, (px, py, pixels.Width, pixels.Height));
        return written;
    }

    /// <summary>The MDEC's 15-bit output (depth 3) of an unsigned 8-bit RGB pixel: each channel (c + 4) &gt;&gt; 3, at most 31
    /// (the hardware rounds; Mednafen's hardware-tested RGB_to_RGB555), bit 15 from the command's STP bit (25), which
    /// DecDCTin 801d46a0 clears for mode bit 1 clear.</summary>
    public static ushort MdecWord(byte red, byte green, byte blue, bool stp = false)
    {
        static int Five(byte channel) => Math.Min(31, (channel + 4) >> 3);
        return (ushort)(Five(red) | Five(green) << 5 | Five(blue) << 10 | (stp ? 0x8000 : 0));
    }

    /// <summary>15-bit colour to 8-bit channels as the converters scale them: c * 255 / 31, alpha 0 for word 0. Drawn
    /// semi-transparent (abr 0: B/2 + F/2), a texel with the STP bit (15) blends at alpha 128.</summary>
    public static void Color(ushort word, Span<byte> rgba, bool semiTransparent = false)
    {
        rgba[0] = (byte)((word & 31) * 255 / 31); rgba[1] = (byte)((word >> 5 & 31) * 255 / 31); rgba[2] = (byte)((word >> 10 & 31) * 255 / 31);
        rgba[3] = word == 0 ? (byte)0 : semiTransparent && (word & 0x8000) != 0 ? (byte)128 : (byte)255;
    }

    /// <summary>
    /// The texels (u..u+w, v..v+h) of texture page <paramref name="status"/> (GPU draw-mode bits: x/64 in 0-3, y/256
    /// in 4, colour depth in 7-8) through CLUT <paramref name="clut"/> (x/16 in 0-5, y in 6-14). Black word 0 is
    /// transparent, as the GPU skips it. <paramref name="semiTransparent"/>: drawn by a semi-transparent abr 0 primitive.
    /// </summary>
    public RgbaImage DecodePage(int status, int clut, int u = 0, int v = 0, int width = 256, int height = 256, bool semiTransparent = false)
    {
        if (u < 0 || v < 0 || width < 1 || height < 1 || u + width > 256 || v + height > 256) throw new InvalidDataException($"Texture rectangle ({u},{v},{width},{height}) leaves its 256x256 page.");
        int tx = (status & 15) * 64, ty = (status >> 4 & 1) * 256, depth = status >> 7 & 3;
        int px = (clut & 63) * 16, py = clut >> 6 & 0x3ff;
        // PS1 GPU hardware (GP0 E1h) treats reserved colour depth 3 identically to 2 (15-bit direct), matching VramPictureSet.PageWords.
        if (depth < 2 && py >= Height) throw new InvalidDataException($"CLUT {clut:#06x} row {py} is outside VRAM.");
        var image = new RgbaImage(width, height); var pixels = image.Pixels;
        if (depth < 2)
        {
            int packing = depth == 0 ? 4 : 2, bits = depth == 0 ? 4 : 8, mask = (1 << bits) - 1;
            int colors = Math.Min(1 << bits, Width - px);
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                {
                    int x = u + column;
                    int wordX = tx + x / packing;
                    if (wordX >= Width) throw new InvalidDataException($"Texture page {status:#06x} reads past VRAM column {Width}.");
                    int index = Words[(ty + v + row) * Width + wordX] >> (x % packing * bits) & mask;
                    var target = pixels.AsSpan((row * width + column) * 4, 4);
                    if (index < colors) Color(Words[py * Width + px + index], target, semiTransparent);
                    else { target[0] = target[1] = target[2] = 0; target[3] = 255; }
                }
        }
        else
        {
            for (int row = 0; row < height; row++)
                for (int column = 0; column < width; column++)
                {
                    int wordX = tx + u + column;
                    if (wordX >= Width) throw new InvalidDataException($"Texture page {status:#06x} reads past VRAM column {Width}.");
                    Color(Words[(ty + v + row) * Width + wordX], pixels.AsSpan((row * width + column) * 4, 4), semiTransparent);
                }
        }
        return image;
    }

    /// <summary>
    /// <paramref name="texels"/> x <paramref name="height"/> texels of colour depth <paramref name="depth"/> starting at VRAM
    /// word (x, y), read across texture pages as the GPU reads consecutive pages (each page's part through
    /// <see cref="DecodePage"/>), through CLUT <paramref name="clut"/>. The rows must stay inside one page row.
    /// </summary>
    public RgbaImage DecodeSpan(int x, int y, int texels, int height, int depth, int clut)
    {
        if (depth is < 0 or > 2) throw new InvalidDataException($"Picture depth {depth} is not 4, 8 or 16 bit.");
        int packing = 4 >> depth;
        if (texels < 1 || height < 1 || x < 0 || y < 0 || x + (texels + packing - 1) / packing > Width || y % 256 + height > 256 || y + height > Height)
            throw new InvalidDataException($"Picture of {texels}x{height} texels at VRAM ({x},{y}) leaves VRAM or crosses a texture-page row.");
        var image = new RgbaImage(texels, height);
        for (int offset = 0; offset < texels;)
        {
            int word = x + offset / packing, u = word % 64 * packing, count = Math.Min(texels - offset, 256 - u);
            int status = word / 64 | (y / 256) << 4 | depth << 7;
            image.Paste(DecodePage(status, clut, u, y % 256, count, height), offset, 0);
            offset += count;
        }
        return image;
    }

    /// <summary>A 15-bit rectangle as colours (no transparency), each channel (c &lt;&lt; 3) | (c &gt;&gt; 2).</summary>
    public RgbaImage DecodeDirect(int x, int y, int width, int height)
    {
        if (x < 0 || y < 0 || x + width > Width || y + height > Height) throw new InvalidDataException($"Picture ({x},{y},{width},{height}) leaves VRAM.");
        var image = new RgbaImage(width, height);
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
            {
                ushort word = Words[(y + row) * Width + x + column]; int at = (row * width + column) * 4;
                for (int channel = 0; channel < 3; channel++) { int c = word >> (channel * 5) & 31; image.Pixels[at + channel] = (byte)(c << 3 | c >> 2); }
                image.Pixels[at + 3] = 255;
            }
        return image;
    }
}
