// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Disc;

/// <summary>A VRAM write a frame build queues (800251c8): LoadImage of <see cref="Words"/>, or ClearImage to black when
/// <see cref="Words"/> is null (a queue entry with no source, 80025094 -> 80044764).</summary>
public readonly record struct SpriteUpload(int X, int Y, int Width, int Height, ushort[]? Words);

/// <summary>Where a set record (sprite task +24) puts its pictures: +4/+6 the picture origin (packed frames are uploaded
/// there; a sheet set's page 0), +8/+0a the palette place (CLUT).</summary>
public readonly record struct SpritePlace((int X, int Y) Origin, (int X, int Y) Clut);

public sealed partial class SpriteBank
{
    /// <summary>The size of one built part (drawing object +30): x +0, y +2 (s16), u +4, v +5, w +6, h +7, the two
    /// control bytes +8/+9, texture page +0a, CLUT +0c, colour word +10 (code byte +13 bit 1 = semi-transparent), flags +14
    /// (bits 0..2 subgroup, 3 eight-bit, 4 mirrored, 5 flipped).</summary>
    public const int PartSize = 0x18;

    /// <summary>
    /// 8001dae8 (and for sheet sets 8001d53c), the kernel's frame build: the parts of frame <paramref name="frame"/> written
    /// into <paramref name="parts"/> (bytes a part does not set keep their old value, as in the object's buffer), the frame's
    /// header bytes 3 / 1 scaled by <paramref name="scale"/> (+36 / +38), and the VRAM writes it queues in the order the queue
    /// applies them (80025044 takes the last queued first): for a packed set the frame's rectangle cleared (origin, header
    /// bytes 4 x 5), each piece's words at origin + its place (last piece first), then with <paramref name="palettes"/> (+3c
    /// bit 30) the variant's palettes at the CLUT. Returns the part count (+40 bits 2..7), or -1 when the frame is past the
    /// set's (nothing is built). <paramref name="semi"/> is the +3c byte &gt;&gt; 5, <paramref name="colour"/> the task's +28 word;
    /// <paramref name="pages"/> the actor page table a sheet piece takes its page from (+7c +18 while +a8 bit 0), or null.
    /// </summary>
    /// <param name="subgroups">The drawing object's subgroup table (+34), made on the first subgroup control (8001dd84..
    /// 8001ddb4: 80031bdc / 800234ac) when the caller keeps one; null = the table is not kept (the controls are read past).</param>
    public int BuildParts(int frame, Span<byte> parts, SpritePlace place, int semi, uint colour, int scale, bool palettes, int variant,
        IReadOnlyDictionary<int, (int X, int Y)>? pages, List<SpriteUpload> uploads, out int height, out int extent, Func<byte[]>? subgroups = null)
    {
        height = extent = 0;
        int count = U16(FrameTable) & 0x1ff;
        if (frame > count) return -1;
        var queued = new List<SpriteUpload>();
        if (palettes && PaletteCount != 0)
        {
            var words = PaletteWords(variant);
            queued.Add(new(place.Clut.X, place.Clut.Y, PaletteCount * 16, 1, words));
        }
        int data = FrameTable + U16(FrameTable + frame * 2), header = U8(data), pieces = header & 0x3f;
        height = PsxMath.Scale12(U8(data + 3), scale); extent = PsxMath.Scale12(U8(data + 1), scale);
        int ox = place.Origin.X, oy = place.Origin.Y;
        bool sheet = SheetPictures;
        int cursor = data + (sheet ? 4 + pieces * 2 : 6 + pieces * 4), group = 4;
        for (int piece = 0; piece < pieces; piece++)
        {
            var part = parts.Slice(piece * PartSize, PartSize);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(part[0x14..]) & ~0x20u;
            part[8] = 0; part[9] = 0;
            while (true)
            {
                int control = U8(cursor);
                if ((control & 0x80) == 0) break;
                cursor++;
                if ((control & 0x40) != 0)
                {
                    // 8001dd84..8001de40: the subgroup's entry: offsets +0 / +1 (bit 0x20; otherwise kept), z rotation +6 =
                    // the angle byte << 4 (bit 0x10) or 0.
                    group = control & 7;
                    var table = subgroups?.Invoke();
                    if ((control & 0x20) != 0) { if (table != null) { table[group * 8] = U8(cursor); table[group * 8 + 1] = U8(cursor + 1); } cursor += 2; }
                    int angle = 0;
                    if ((control & 0x10) != 0) angle = U8(cursor++) << 4;
                    if (table != null) BinaryPrimitives.WriteInt16LittleEndian(table.AsSpan(group * 8 + 6), (short)angle);
                    continue;
                }
                if ((control & 4) != 0) flags |= 0x20;
                if ((control & 1) != 0) part[8] = U8(cursor++);
                if ((control & 2) != 0) part[9] = U8(cursor++);
            }
            int format = U8(cursor), blend = (format >> 4) & 3, palette = format & 0xf;
            BinaryPrimitives.WriteUInt32LittleEndian(part[0x10..], colour);
            if (blend != 0 || semi != 0) { part[0x13] |= 2; blend = blend != 0 ? blend - 1 : semi - 1; }
            int u, v, w, h, depth; ushort page;
            ushort Clut(int x, int y) => (ushort)((y << 6) | ((x >> 4) & 0x3f));
            ushort Page(int tp, int abr, int x, int y) => (ushort)(((tp & 3) << 7) | ((abr & 3) << 5) | ((y & 0x100) >> 4) | ((x & 0x3ff) >> 6) | ((y & 0x200) << 2));
            ushort clut;
            if (!sheet)
            {
                // 8001de94: the piece word (tile offset / 4, place: x bits 0..4 in VRAM words, y bits 5..10).
                int entry = data + 6 + piece * 4, word = U16(entry + 2), xu = word & 0x1f, yu = (word >> 5) & 0x3f;
                int tile = FrameTable + U16(entry) * 4; depth = U16(tile + 2) & 1;
                int columns = depth == 1 ? U8(tile) >> 1 : U8(tile) >> 2;
                u = depth == 1 ? ((ox & 0x3f) << 1) + (xu << 1) : ((ox & 0x3f) << 2) + (xu << 2);
                v = yu + (oy & 0xff); w = U8(tile); h = U8(tile + 1);
                page = Page(depth, blend, ox, oy);
                clut = Clut(place.Clut.X + (palette << 4), place.Clut.Y);
                var words = new ushort[columns * U8(tile + 1)];
                if (tile + 4 + words.Length * 2 > Data.Length) throw new InvalidDataException($"Sprite frame {frame} piece {piece}: its {columns} x {U8(tile + 1)} words leave the set.");
                for (int i = 0; i < words.Length; i++) words[i] = U16(tile + 4 + i * 2);
                queued.Add(new((short)(ox + xu), (short)(oy + yu), columns, U8(tile + 1), words));
                flags = (flags & ~8u) | (uint)depth << 3;
            }
            else
            {
                // 8001d780: the piece's picture: format byte (bit 0 eight-bit, bits 1..3 page, bit 4 its own page and CLUT).
                int tile = FrameTable + U16(data + 4 + piece * 2), kind = U8(tile);
                depth = kind & 1; flags = (flags & ~8u) | (uint)depth << 3;
                int shift = (place.Origin.X & 0x3f) >> (depth == 1 ? 1 : 2), row = oy & 0xff;
                if ((kind & 0x10) != 0)
                {
                    tile++; kind |= U8(tile) << 8;
                    int index = (kind >> 1) & 7;
                    page = Page(kind & 1, blend, 0x300 + (index & 3) * 0x40, (index >> 2) * 0x100);
                    clut = Clut((kind >> 1) & 0xf0, ((kind >> 9) & 0xf) + 0x1cc);
                }
                else
                {
                    if (pages != null)
                    {
                        int index = (kind >> 1) & 7;
                        (int X, int Y) entry = pages.TryGetValue(index, out var p) ? p : throw new InvalidDataException($"Sprite sheet page {index} has no entry in its actor page table.");
                        row = entry.Y & 0xff; shift = (entry.X & 0x3f) >> 2;
                        page = (ushort)((depth << 7) | ((blend & 3) << 5) | ((entry.Y & 0x100) >> 4) | ((entry.X & 0x3ff) >> 6) | ((entry.Y & 0x200) << 2));
                    }
                    else page = (ushort)((depth << 7) | ((blend & 3) << 5) | ((oy & 0x100) >> 4) | (((ox + ((kind << 5) & 0x1c0)) & 0x3ff) >> 6) | ((oy & 0x200) << 2));
                    clut = (ushort)((place.Clut.Y << 6) | (((place.Clut.X + (palette << 4)) >> 4) & 0x3f));
                }
                u = shift + U8(tile + 1); v = row + U8(tile + 2); w = U8(tile + 3); h = U8(tile + 4);
            }
            flags = (flags & ~7u) | (uint)group;
            flags = (flags & ~0x10u) | (uint)((format >> 2) & 0x10);
            BinaryPrimitives.WriteUInt32LittleEndian(part[0x14..], flags);
            part[4] = (byte)u; part[5] = (byte)v; part[6] = (byte)w; part[7] = (byte)h;
            BinaryPrimitives.WriteUInt16LittleEndian(part[0xa..], page); BinaryPrimitives.WriteUInt16LittleEndian(part[0xc..], clut);
            if ((header & 0x80) != 0)
            {
                BinaryPrimitives.WriteInt16LittleEndian(part, (short)(U8(cursor + 1) | (sbyte)U8(cursor + 2) << 8));
                BinaryPrimitives.WriteInt16LittleEndian(part[2..], (short)(U8(cursor + 3) | (sbyte)U8(cursor + 4) << 8));
                cursor += 2;
            }
            else { BinaryPrimitives.WriteInt16LittleEndian(part, (sbyte)U8(cursor + 1)); BinaryPrimitives.WriteInt16LittleEndian(part[2..], (sbyte)U8(cursor + 2)); }
            cursor += 3;
        }
        if (!sheet) queued.Add(new((short)ox, (short)oy, U8(data + 4), U8(data + 5), null));
        // The queue (800251c8) is taken from its last entry (80025044).
        for (int i = queued.Count - 1; i >= 0; i--) uploads.Add(queued[i]);
        return pieces;
    }
}
