// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;

namespace Xeno.Disc;

/// <summary>
/// The VRAM a field starts with, built as the field loader builds it: the shared field TIMs, then the field's
/// texture upload stream, then the archive's own TIMs. Any field, one routine.
/// </summary>
public static class FieldVram
{
    /// <summary>Field overlay: directory 0 file 14 (disc 1 entry 36, disc 2 entry 31; LZSS), loaded at 8006faf0.</summary>
    public const int OverlayDirectory = 0, OverlayFile = 14;
    public const uint OverlayBase = 0x8006faf0;
    public const int JapanOverlayLength = 260413, JapanOverlayDelta = -0x1b8;
    public static int OverlayOffset(byte[] overlay, uint usAddress) =>
        checked((int)(usAddress - OverlayBase) + (overlay.Length == JapanOverlayLength ? JapanOverlayDelta : 0));
    /// <summary>
    /// 800776fc..80077754 upload eight shared TIMs through 80070340 with the 12-byte rows of 800adc44: pixel x, y,
    /// CLUT x, y and a CLUT width, height that replace the TIM's own CLUT size when non-zero (800703e8/80070400).
    /// </summary>
    public const uint SharedPlacements = 0x800adc44;
    public const int SharedCount = 8;
    /// <summary>The shared field TIM bundle, directory 4 entry 0xa5 (u32 count, u32 offsets).</summary>
    public const int SharedFile = 0xa7 - 2;

    public readonly record struct Placement(int X, int Y, int ClutX, int ClutY, int ClutWidth, int ClutHeight);

    public static Placement[] ReadPlacements(byte[] overlay)
    {
        int at = OverlayOffset(overlay, SharedPlacements);
        if (at + SharedCount * 12 > overlay.Length) throw new InvalidDataException("Field overlay too short for the shared TIM placements at 800adc44.");
        var rows = new Placement[SharedCount];
        for (int index = 0; index < SharedCount; index++)
        {
            short S(int offset) => BinaryPrimitives.ReadInt16LittleEndian(overlay.AsSpan(at + index * 12 + offset));
            rows[index] = new(S(0), S(2), S(4), S(6), S(8), S(10));
        }
        return rows;
    }

    /// <summary>The shared TIM bundle's member <paramref name="index"/>.</summary>
    public static PsxTim SharedTim(byte[] bundle, int index)
    {
        int count = BinaryPrimitives.ReadInt32LittleEndian(bundle);
        if ((uint)index >= (uint)count) throw new InvalidDataException($"Shared field TIM {index} is not among the bundle's {count}.");
        int start = BinaryPrimitives.ReadInt32LittleEndian(bundle.AsSpan(4 + index * 4));
        if (start < 0 || start >= bundle.Length) throw new InvalidDataException($"Shared field TIM {index} starts outside the bundle.");
        return PsxTim.Read(bundle, start);
    }

    public static void UploadShared(PsxVram vram, byte[] bundle, Placement[] placements)
    {
        for (int index = 0; index < placements.Length; index++)
        {
            var row = placements[index]; var tim = SharedTim(bundle, index);
            (int, int)? clutSize = tim.Clut is { } clut ? (row.ClutWidth != 0 ? row.ClutWidth : clut.Width, row.ClutHeight != 0 ? row.ClutHeight : clut.Height) : null;
            vram.Upload(tim, (row.X, row.Y), (row.ClutX, row.ClutY), clutSize);
        }
    }

    /// <summary>
    /// The companion texture stream (directory 4 entry 183 + 2*field): 2048-byte aligned records of kind 0x1200/0x1201
    /// with x, y, an origin offset, a row width and per-transfer row counts; read by 8002bbd8/8002bfc0 in the main
    /// executable. A record with zero width or height ends the stream.
    /// </summary>
    public static void UploadStream(PsxVram vram, ReadOnlySpan<byte> data)
    {
        int offset = 0;
        while (offset + 28 <= data.Length)
        {
            int kind = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            int x = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 4)..]), y = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 6)..]);
            int mx = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 8)..]), my = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 10)..]);
            int width = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 12)..]), height = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 14)..]);
            int chunks = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 18)..]);
            if (width == 0 || height == 0) break;
            if (kind is not (0x1200 or 0x1201)) throw new InvalidDataException($"Texture stream: record kind {kind:#x} at {offset:#x} is not 0x1200/0x1201.");
            if (width > 1024 || height > 1024 || chunks > 1024) throw new InvalidDataException($"Texture stream: record at {offset:#x} has {width}x{height} in {chunks} transfers.");
            if (offset + 28 + chunks * 2 > data.Length) throw new InvalidDataException($"Texture stream: transfer table at {offset:#x} is truncated.");
            var heights = new int[chunks];
            for (int index = 0; index < chunks; index++) heights[index] = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 28 + index * 2)..]);
            offset += (28 + chunks * 2 + 2047) & ~2047;
            foreach (int rows in heights)
            {
                // The header height is rows per transfer sector, not the image height.
                if (rows > height || width * rows * 2 > 2048 || x + mx + width > 1024 || y + my + rows > 512) throw new InvalidDataException($"Texture stream: transfer of {width}x{rows} at ({x + mx},{y + my}) leaves VRAM or its sector.");
                if (offset + width * rows * 2 > data.Length) throw new InvalidDataException("Texture stream: transfer data is truncated.");
                vram.Write(x + mx, y + my, width, rows, data[offset..]);
                y += rows;
                offset += (width * rows * 2 + 2047) & ~2047;
            }
        }
    }

    /// <summary>Archive section 0: u32 count, u32 offsets, each a run of TIMs that 800771f8 uploads at their own rectangles.</summary>
    public static int UploadArchiveImages(PsxVram vram, byte[] images)
    {
        if (images.Length < 4) throw new InvalidDataException("Field image section has no count.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(images), uploaded = 0;
        if (count < 0 || 4 + count * 4 > images.Length) throw new InvalidDataException($"Field image section count {count} does not fit.");
        for (int index = 0; index < count; index++)
        {
            int start = BinaryPrimitives.ReadInt32LittleEndian(images.AsSpan(4 + index * 4));
            if (start < 0 || start >= images.Length) throw new InvalidDataException($"Field image {index} starts outside its section.");
            // 800771f8 calls ReadTIM until it returns 0; PsyQ ReadTIM stops at a word that is not the TIM magic.
            while (start + 8 <= images.Length && BinaryPrimitives.ReadUInt32LittleEndian(images.AsSpan(start)) == 0x10)
            {
                var tim = PsxTim.Read(images, start); vram.Upload(tim); uploaded++; start += tim.Length;
            }
        }
        return uploaded;
    }

    /// <summary>
    /// Archive section 4 (the sprite pages, u32 count + u32 offsets) at field load (80070ef8..80070f90): for each slot i below
    /// the count whose placement row (archive +0 + 8i, the table 800b1f78: x, y, ..., flag s16 at +6) has flag 0, 80022a70
    /// uploads entry i's pictures (u32 count + u32 offsets; each u16 width, u16 height, then the words) side by side at
    /// (x + 0x40 k, y). These are the pictures of the slot's sheet sprite banks (frame table bit 0x8000).
    /// </summary>
    public static int UploadSpritePages(PsxVram vram, ReadOnlySpan<byte> archive, byte[] pages)
    {
        if (pages.Length == 0) return 0;
        if (pages.Length < 4) throw new InvalidDataException("Field sprite page section has no count.");
        int count = BinaryPrimitives.ReadInt32LittleEndian(pages), uploaded = 0;
        // Both native loops use signed lw/blez: 80070f3c/44 for the slots, 80022a9c/ab0 for pictures.
        // A nonpositive count returns before reading its offsets; some authored entries contain such words.
        if (count <= 0) return 0;
        if (count > (pages.Length - 4) / 4 || count > archive.Length / 8) throw new InvalidDataException($"Field sprite page section count {count} does not fit.");
        for (int slot = 0; slot < count; slot++)
        {
            int x = BinaryPrimitives.ReadUInt16LittleEndian(archive[(slot * 8)..]), y = BinaryPrimitives.ReadUInt16LittleEndian(archive[(slot * 8 + 2)..]);
            if (BinaryPrimitives.ReadInt16LittleEndian(archive[(slot * 8 + 6)..]) != 0) continue;
            int entry = BinaryPrimitives.ReadInt32LittleEndian(pages.AsSpan(4 + slot * 4));
            if (entry < 0 || entry > pages.Length - 4) throw new InvalidDataException($"Field sprite page entry {slot} starts outside its section.");
            int pictures = BinaryPrimitives.ReadInt32LittleEndian(pages.AsSpan(entry));
            if (pictures <= 0) continue;
            if (pictures > (pages.Length - entry - 4) / 4) throw new InvalidDataException($"Field sprite page entry {slot} lists {pictures} pictures past its section.");
            for (int k = 0; k < pictures; k++)
            {
                long address = (long)entry + BinaryPrimitives.ReadInt32LittleEndian(pages.AsSpan(entry + 4 + k * 4));
                if (address < 0 || address > pages.Length - 4) throw new InvalidDataException($"Field sprite page {slot}.{k} starts outside its section.");
                int at = (int)address;
                int width = BinaryPrimitives.ReadUInt16LittleEndian(pages.AsSpan(at)), height = BinaryPrimitives.ReadUInt16LittleEndian(pages.AsSpan(at + 2));
                if (x + 0x40 * k + width > PsxVram.Width || y + height > PsxVram.Height || at + 4 + width * height * 2 > pages.Length) throw new InvalidDataException($"Field sprite page {slot}.{k}: {width}x{height} at ({x + 0x40 * k},{y}) leaves VRAM or its section.");
                vram.Write(x + 0x40 * k, y, width, height, pages.AsSpan(at + 4, width * height * 2));
                uploaded++;
            }
        }
        return uploaded;
    }
}
