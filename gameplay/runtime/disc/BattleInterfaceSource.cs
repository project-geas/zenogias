// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Disc;

/// <summary>One drawn piece of a battle interface glyph: a texture crop (null: an untextured piece), its offset and size in
/// screen pixels and its flips.</summary>
public sealed record InterfaceQuad(string? Texture, int X, int Y, int Width, int Height, bool FlipX, bool FlipY);
/// <summary>A command-ring row (800c2f4c layouts): glyph (≥ 0x4000: entry of the command mapping), position, shade flags.</summary>
/// <summary>A fixed glyph of the result screen at a position with a tint (RGBA 0..1).</summary>
public readonly record struct InterfaceLabel(int Glyph, int X, int Y, float Red, float Green, float Blue, float Alpha);

/// <summary>
/// The battle interface read from the disc at battle load, everything <c>BattleInterface</c> draws: the glyph table (font
/// part: u32 count, u16 offsets, per glyph u16 quads + u16 reserved, 28 bytes per quad: u, v, w, h, x, y (s16), flags,
/// reserved, depth, CLUT x, CLUT y, page x, page y (u16), flip x, flip y) over the TIMs of the sprite part, uploaded through
/// the one VRAM loader (<see cref="ModelTextures"/>, <see cref="PsxVram.DecodePage"/>); the raster labels the battle draws
/// as text (names, item and technique texts) through the one font (<see cref="XenoFont"/>, <see cref="LabelRaster"/>); and
/// the layout tables of the battle overlay. Combat: directory 12 file 1 (parts 0 font, 1 sprites, 2 item records, 15 item
/// descriptions). Result screen (801e252c): directory 18 file 0 (parts 1 font, 2 sprites, 3 portraits).
/// </summary>
public sealed class BattleInterfaceData
{
    public required Dictionary<string, RgbaImage> Textures { get; init; }
    public required InterfaceQuad[]?[] Glyphs { get; init; }
    public required Dictionary<string, RgbaImage> Names { get; init; }
    /// <summary>8001bb74..8001bb98 (read by 80077454): window fill (136, 118, 84), subtracted (ABR 2).</summary>
    public (int Red, int Green, int Blue) WindowColor { get; init; } = (136, 118, 84);
    public int[] Descriptors { get; init; } = [];
    /// <summary>800c3068: 72 HP digit columns (24 per slot; on foot 0..6, mounted 7..11).</summary>
    public int[] PartyColumns { get; init; } = [];
    public int[] PartyOffsets { get; init; } = [];
    public RgbaImage?[] Portraits { get; init; } = [];
    public InterfaceLabel[] SummaryLabels { get; init; } = [];
    public InterfaceLabel[] ProgressLabels { get; init; } = [];
    public RgbaImage[] ProgressBars { get; init; } = [];
    public (string Name, int X, int Y)[] RewardHeadings { get; init; } = [];
    public bool Result { get; init; }
}

public static class BattleInterfaceSource
{
    public const int CombatDirectory = 12, CombatFile = 1, ResultDirectory = 18, ResultFile = 0, SystemDirectory = 1, SystemFile = 5;

    /// <summary>The combat interface: glyphs, Item descriptors (records part +4),
    /// party window columns (800c3068, 72 s16) and offsets (800c3254, 9 s16), and the labels: the enemy set's attack names
    /// (directory 13 file 2s, name bundle at u16 +0x30). The lists' texts are rendered into VRAM by BattleHudLists. The party
    /// window columns start at 800c3068 (24 per slot: on foot 0..6, mounted 7..11).</summary>
    public static BattleInterfaceData Combat(XenoDisc disc, int enemySet, XenoFont font)
    {
        var banks = ResourceContainer.Split(disc.DirectoryFile(CombatDirectory, CombatFile), maxCount: 1024);
        var (textures, glyphs) = Glyphs(XenoDisc.Unpack(banks[0]), XenoDisc.Unpack(banks[1]), "battle.ui.");
        var overlay = new BattleOverlayTables(disc);
        var records = XenoDisc.Unpack(banks[2]);
        if (records.Length < 48 * 16) throw new InvalidDataException("Truncated Item descriptors.");
        var descriptors = new int[48];
        for (int item = 0; item < 48; item++) descriptors[item] = BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(item * 16 + 4));
        var columns = new int[72]; var offsets = new int[9];
        for (int index = 0; index < 72; index++) columns[index] = overlay.Half(0x800c3068 + (uint)index * 2);
        for (int index = 0; index < 9; index++) offsets[index] = overlay.Half(0x800c3254 + (uint)index * 2);

        var labels = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var set = disc.DirectoryFile(13, enemySet * 2);
        int start = BinaryPrimitives.ReadUInt16LittleEndian(set.AsSpan(0x30));
        var names = set.AsSpan(start).ToArray();
        for (int index = 0; index < Entries(names, 256); index++) if (Entry(names, index, font.Lead) is { } text) labels[index.ToString(System.Globalization.CultureInfo.InvariantCulture)] = text;
        var rasters = new Dictionary<string, RgbaImage>(StringComparer.Ordinal);
        foreach (var (key, text) in labels)
        {
            var image = LabelRaster.Render(font, text, disc);
            if (image == null) continue;
            rasters[key] = image;
        }
        return new() { Textures = textures, Glyphs = glyphs, Names = rasters, Descriptors = descriptors, PartyColumns = columns, PartyOffsets = offsets };
    }

    /// <summary>The result screen (801e252c): glyphs, the summary labels (glyphs 800c3268, x 800c327c, y 800c32a0; 18), the
    /// party portraits (part 3: eleven 24x24 TIMs of 0x460 bytes, page 8-bit at (0,0) through CLUT row 480), the progression
    /// labels and bars of the result program (directory 16 file 2) and the labels: reward names (system banks 22, 23, 17, 50,
    /// 51 by drop class), learned abilities (bank c, bank 20 at c*16+n), headings (bank 18: 20, 21, 24) and quantities.</summary>
    public static BattleInterfaceData Result(XenoDisc disc, XenoFont font)
    {
        var banks = ResourceContainer.Split(disc.DirectoryFile(ResultDirectory, ResultFile), maxCount: 1024);
        var (textures, glyphs) = Glyphs(XenoDisc.Unpack(banks[1]), XenoDisc.Unpack(banks[2]), "battle.result.ui.");
        var overlay = new BattleOverlayTables(disc);
        var summary = new InterfaceLabel[18];
        for (int index = 0; index < 18; index++)
            summary[index] = new(overlay.Bytes(0x800c3268 + (uint)index, 1)[0], overlay.Half(0x800c327c + (uint)index * 2), (ushort)overlay.Half(0x800c32a0 + (uint)index * 2), 1, 1, 1, 1);
        var portraitData = XenoDisc.Unpack(banks[3]); var portraits = new RgbaImage?[11];
        for (int character = 0; character < 11; character++)
        {
            if (portraitData.Length < (character + 1) * 0x460) throw new InvalidDataException("Truncated Result party portraits.");
            var blob = portraitData.AsSpan(character * 0x460, 0x460).ToArray();
            if (BinaryPrimitives.ReadUInt32LittleEndian(blob) != 16 || BinaryPrimitives.ReadUInt32LittleEndian(blob.AsSpan(4)) != 9) throw new InvalidDataException($"Result portrait {character} is not an 8-bit TIM with a CLUT.");
            var vram = new PsxVram(); vram.Upload(PsxTim.Read(blob));
            portraits[character] = vram.DecodePage(128, 480 << 6, 0, 0, 24, 24);
        }
        // The progression window of the result program (directory 16 file 2): heading glyphs at (56 + 8i, 128) / (104 + 8i, 128)
        // in (1, .5, .5), the two "Level" rows at (136 + 8i, 128/136), and the stat names at (88, 144 + 8i), alternating grey.
        var progress = new List<InterfaceLabel>();
        int[] heading = [21, 40, 57, 40, 47, 30, 51, 237];
        for (int index = 0; index < heading.Length; index++) progress.Add(new(heading[index], index < 5 ? 56 + index * 8 : 104 + (index - 5) * 8, 128, 1, .5f, .5f, 1));
        foreach (var (y, first) in new[] { (128, 17), (136, 14) })
        {
            int[] row = [first, 25, 48, 36, 59];
            for (int index = 0; index < row.Length; index++) progress.Add(new(row[index], 136 + index * 8, y, 1, 1, 1, 1));
        }
        int[] stats = [222, 223, 224, 225, 226, 228, 235];
        for (int index = 0; index < stats.Length; index++) { float grey = index % 2 == 0 ? 1 : .5f; progress.Add(new(stats[index], 88, 144 + index * 8, grey, grey, grey, 1)); }
        var bars = new RgbaImage[4]; (int, int, int)[] tops = [(255, 128, 128), (128, 255, 128), (255, 0, 0), (0, 0, 255)];
        for (int kind = 0; kind < 4; kind++)
        {
            var bar = bars[kind] = new RgbaImage(1, 6); var (r, g, b) = tops[kind];
            for (int row = 0; row < 6; row++) { bar.Pixels[row * 4] = (byte)(r * (6 - row) / 6); bar.Pixels[row * 4 + 1] = (byte)(g * (6 - row) / 6); bar.Pixels[row * 4 + 2] = (byte)(b * (6 - row) / 6); bar.Pixels[row * 4 + 3] = 255; }
        }
        var labels = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var system = ResourceContainer.Split(XenoDisc.Unpack(disc.DirectoryFile(SystemDirectory, SystemFile)), maxCount: 1024);
        foreach (var (category, member) in new[] { (0, 22), (1, 23), (2, 17), (3, 50), (4, 51) })
        {
            int count = Math.Min(Entries(system[member], 512), 256);
            for (int id = 1; id < count; id++) if (Entry(system[member], id, font.Lead) is { } name) labels[(category * 256 + id).ToString(System.Globalization.CultureInfo.InvariantCulture)] = name;
        }
        for (int character = 0; character < 11; character++)
            for (int bit = 0; bit < 16; bit++)
            {
                if (bit < Entries(system[character], 512) && Entry(system[character], bit, font.Lead) is { } chi) labels[$"ability.0.{character}.{bit}"] = chi;
                if (Entry(system[20], character * 16 + bit, font.Lead) is { } ether) labels[$"ability.1.{character}.{bit}"] = ether;
            }
        foreach (var (name, id) in new[] { ("heading.items", 20), ("heading.gold", 21), ("heading.learned", 24) }) if (Entry(system[18], id, font.Lead) is { } text) labels[name] = text;
        for (int quantity = 1; quantity <= 8; quantity++) labels[$"quantity.{quantity}"] = [(byte)(22 + quantity)];
        var rasters = new Dictionary<string, RgbaImage>(StringComparer.Ordinal);
        foreach (var (key, text) in labels) if (LabelRaster.Render(font, text, disc) is { } image) rasters[key] = image;
        return new()
        {
            Textures = textures, Glyphs = glyphs, Names = rasters, Portraits = portraits, SummaryLabels = summary, ProgressLabels = progress.ToArray(), ProgressBars = bars,
            RewardHeadings = [("heading.items", 32, 32), ("heading.gold", 184, 64)], Result = true,
        };
    }

    /// <summary>The glyph table over its sprite TIMs: each textured quad becomes a crop of its page through its CLUT
    /// (status = page x/64 | page y/256 &lt;&lt; 4 | depth &lt;&lt; 7, CLUT = y &lt;&lt; 6 | x/16), shared by key.</summary>
    public static (Dictionary<string, RgbaImage> Textures, InterfaceQuad[]?[] Glyphs) Glyphs(byte[] font, byte[] sprites, string prefix)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(font);
        if (count is < 1 or > 1024 || font.Length < 4 + 2 * count || BinaryPrimitives.ReadUInt16LittleEndian(font.AsSpan(4)) != 4 + 2 * count) throw new InvalidDataException("Invalid battle interface glyph table.");
        var vram = new PsxVram(); ModelTextures.Upload(vram, sprites, relocate: false);
        var textures = new Dictionary<string, RgbaImage>(StringComparer.Ordinal); var glyphs = new InterfaceQuad[]?[count];
        for (int id = 0; id < count; id++)
        {
            int offset = BinaryPrimitives.ReadUInt16LittleEndian(font.AsSpan(4 + id * 2));
            if (offset < 4 + 2 * count || offset + 4 > font.Length) throw new InvalidDataException($"Battle interface glyph {id} offset {offset:#x} is invalid.");
            int polygons = BinaryPrimitives.ReadUInt16LittleEndian(font.AsSpan(offset));
            if (polygons > 1024 || offset + 4 + 28 * polygons > font.Length) throw new InvalidDataException($"Battle interface glyph {id} is truncated.");
            var quads = new List<InterfaceQuad>();
            for (int index = 0; index < polygons; index++)
            {
                int baseAt = offset + 4 + 28 * index;
                short S(int at) => BinaryPrimitives.ReadInt16LittleEndian(font.AsSpan(baseAt + at));
                int U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(font.AsSpan(baseAt + at));
                var q = font.AsSpan(baseAt);
                int u = S(0), v = S(2), width = S(4), height = S(6), x = S(8), y = S(10), depth = U(16), cx = U(18), cy = U(20), tx = U(22), ty = U(24), flipX = q[26], flipY = q[27];
                if (depth > 2 || cx % 16 != 0 || flipX > 1 || flipY > 1 || width < 0 || height < 0) throw new InvalidDataException($"Battle interface glyph {id} quad {index} is unsupported.");
                string? key = null;
                if (width > 0 && height > 0)
                {
                    int status = (tx / 64 & 15) | (ty / 256 & 1) << 4 | depth << 7, clut = cy << 6 | cx / 16;
                    key = $"{prefix}{status:x4}-{clut:x4}-{u}-{v}-{width}-{height}";
                    if (!textures.ContainsKey(key)) textures[key] = vram.DecodePage(status, clut, u, v, width, height);
                }
                quads.Add(new(key, x, y, width, height, flipX != 0, flipY != 0));
            }
            glyphs[id] = quads.ToArray();
        }
        return (textures, glyphs);
    }

    /// <summary>The target cursor: a packet buffer in the boot executable (file offset 0xcf6c, 368 bytes; one sub-buffer):
    /// vertices (s16 x, y, z, pad) and F3 / G3 packets (code &amp; 0x1c 0 or 0x10, 4 or 6 words; three vertex indices at +8 / +16,
    /// colours at +4 per corner for G3). As drawn untextured and unlit, in engine units (x / 64, -y / 64, z / 64).</summary>
    public static MeshModel TargetMarker(byte[] executable)
    {
        const int Size = 368;
        int start = XenoExecutable.FileOffset(executable, 0x8001c76cu);
        if (start < 0 || executable.Length < start + Size) throw new InvalidDataException("The boot executable has no target-cursor packets.");
        var marker = executable.AsSpan(start, Size).ToArray();
        int I(int at) => BinaryPrimitives.ReadInt32LittleEndian(marker.AsSpan(at));
        if (I(8) != 1) throw new InvalidDataException("The target cursor has more than one packet sub-buffer.");
        int vertexOffset = I(12), vertexCount = I(16), packetOffset = I(28), packetCount = I(32);
        var group = new MeshGroup { Texture = "", Blend = "opaque", Unshaded = true, Cull = "back" };
        int cursor = 12 + packetOffset;
        for (int index = 0; index < packetCount; index++)
        {
            int words = marker[cursor], flags = marker[cursor + 2], code = marker[cursor + 3], kind = (code & 0x1c) | ((flags ^ 1) & 1) << 8;
            if (!(kind == 0 && words == 4 || kind == 0x10 && words == 6) || cursor + words * 4 > marker.Length) throw new InvalidDataException($"Target cursor packet {index} (kind {kind:#x}, {words} words) is not F3/G3.");
            for (int corner = 0; corner < 3; corner++)
            {
                int vertex = BinaryPrimitives.ReadUInt16LittleEndian(marker.AsSpan(cursor + (kind == 0 ? 8 : 16) + corner * 2));
                if (vertex >= vertexCount) throw new InvalidDataException($"Target cursor packet {index} names vertex {vertex}.");
                int at = 12 + vertexOffset + vertex * 8, color = cursor + 4 + (kind == 0x10 ? corner * 4 : 0);
                group.Vertices.Add(BinaryPrimitives.ReadInt16LittleEndian(marker.AsSpan(at)) / 64.0); group.Vertices.Add(-BinaryPrimitives.ReadInt16LittleEndian(marker.AsSpan(at + 2)) / 64.0); group.Vertices.Add(BinaryPrimitives.ReadInt16LittleEndian(marker.AsSpan(at + 4)) / 64.0);
                group.Uv.Add(0); group.Uv.Add(0);
                for (int channel = 0; channel < 3; channel++) group.Colors.Add(marker[color + channel] / 255.0);
                group.Colors.Add(1);
            }
            cursor += words * 4;
        }
        return new MeshModel { Blocks = [new MeshBlock { Groups = [group] }] };
    }

    /// <summary>Entries of a text table (u32 last index + 1), refused beyond <paramref name="limit"/>.</summary>
    public static int Entries(byte[] table, int limit)
    {
        if (table.Length < 4) throw new InvalidDataException("Truncated text table.");
        long count = BinaryPrimitives.ReadUInt32LittleEndian(table) + 1L;
        if (count < 1 || count > Math.Max(limit, 1024) || table.Length < 4 + count * 2) throw new InvalidDataException("Invalid text table.");
        return (int)count;
    }

    /// <summary>Entry <paramref name="index"/> of a text table up to its 0, or null when it lies beyond the table or is an
    /// unassigned retail entry (empty or a single 01).</summary>
    public static byte[]? Entry(byte[] table, int index, int wideLead = XenoText.WideLead)
    {
        int count = Entries(table, 1024);
        if ((uint)index >= count) return null;
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(table.AsSpan(4 + index * 2));
        if (offset < 4 + count * 2 || offset >= table.Length) throw new InvalidDataException($"Text table entry {index} offset {offset:#x} is invalid.");
        int end = offset;
        while (end < table.Length)
        {
            byte b = table[end];
            if (b == 0) break;
            if (b == 0x0f && end + 1 < table.Length)
                end += table[end + 1] == 4 ? 2 : 3;
            else if (wideLead != 0 && b >= wideLead)
                end += 2;
            else
                end++;
        }
        if (end >= table.Length || table[end] != 0) throw new InvalidDataException($"Text table entry {index} is unterminated.");
        var text = table.AsSpan(offset, end - offset).ToArray();
        return text.Length == 0 || text is [1] ? null : text;
    }
}

/// <summary>
/// renderString's one-line raster of the battle's labels: a 57-cell (228-pixel) buffer, 13 rows; each font bit becomes
/// ink with a one-pixel outline around it (index 1/3 light (238, 238, 238), index 2 the blue outline (49, 33, 132)), the
/// glyph's 12-pixel cell and the two rows above it cleared before it is drawn. Codes from the font's lead take a second
/// byte (a 256-glyph page; ff ff is the executable's fallback glyph 800501d0).
/// </summary>
public static class LabelRaster
{
    public static RgbaImage? Render(XenoFont font, ReadOnlySpan<byte> encoded, XenoDisc? disc = null)
    {
        var pixels = Cells(font, encoded, disc, out int cursor);
        if (cursor == 0) return null;
        var image = new RgbaImage(cursor, 13);
        for (int y = 0; y < 13; y++)
            for (int x = 0; x < cursor; x++)
            {
                int at = (y * cursor + x) * 4;
                switch (pixels[y, x])
                {
                    case 1 or 3: image.Pixels[at] = image.Pixels[at + 1] = image.Pixels[at + 2] = 238; image.Pixels[at + 3] = 255; break;
                    case 2: image.Pixels[at] = 49; image.Pixels[at + 1] = 33; image.Pixels[at + 2] = 132; image.Pixels[at + 3] = 255; break;
                }
            }
        return image;
    }

    /// <summary>The raster's two-bit cells (bit 0 ink, bit 1 outline) over 13 rows and 240 columns; <paramref name="width"/>
    /// is the advance drawn. The menu program packs two of these per 4-bit texel (<see cref="Xeno.Menu.MenuVram"/>). Each glyph
    /// is stamped by <see cref="Stamp"/> (80034ffc) into plane 0 of a 60-word strip at its 4-pixel column.</summary>
    public static int[,] Cells(XenoFont font, ReadOnlySpan<byte> encoded, XenoDisc? disc, out int width)
    {
        const int Words = 60;
        var strip = new ushort[Words * Rows];
        width = Render(font, encoded, disc, strip, Words, 0, 228);
        var pixels = new int[Rows, 240];
        for (int y = 0; y < Rows; y++)
            for (int x = 0; x < 240; x++) pixels[y, x] = strip[y * Words + x / 4] >> (x % 4 * 4) & 3;
        return pixels;
    }

    /// <summary>
    /// 80034eac(text, buffer, words, plane) over a strip the caller keeps (the battle's label buffers): each character
    /// stamped (<see cref="Stamp"/>, 80034ffc) into <paramref name="plane"/> of the <paramref name="rowWords"/>-word rows at its
    /// 4-pixel column, the strip's other bits kept; returns the advance drawn. Characters stop once the next would pass
    /// <paramref name="limit"/> pixels.
    /// </summary>
    public static int Render(XenoFont font, ReadOnlySpan<byte> encoded, XenoDisc? disc, Span<ushort> strip, int rowWords, int plane, int limit)
    {
        int cursor = 0, position = 0;
        byte[]? fallback = null;
        while (position < encoded.Length)
        {
            int code = encoded[position++], lead = 0;
            // 80034eac makes one pass of the text engine 80033df0, and these controls end that pass before any later
            // character: 01 (80033ff4: cursor = 100, return), 02 (80034498: wait flags 48h, return), 03 (80033fd0: flag 8,
            // return). The label keeps the advance drawn before them (800345a0 stores it per glyph; 80034f84 returns it).
            if (code is 1 or 2 or 3) break;
            if (code < font.Base || code > font.Highest) throw new InvalidDataException($"Label code {code:#x} is a control or outside the font.");
            int advance = font.Advance(code);
            if (font.Lead != 0 && code >= font.Lead)
            {
                if (position == encoded.Length) throw new InvalidDataException("Truncated two-byte label character.");
                lead = code; code = encoded[position++];
                advance = lead == font.Lead && code < font.Trail ? 8 : 12;
                if (lead == 255 && code == 255) fallback ??= Fallback(disc ?? throw new InvalidDataException("The fallback glyph needs the boot executable."));
            }
            if (cursor + advance > limit) break;
            Stamp(strip, rowWords, cursor / 4, plane, Glyph(font, lead, code, fallback));
            cursor += advance;
        }
        return cursor;
    }

    /// <summary>Rows of a glyph cell: the font's 11 rows with the outline row above and below.</summary>
    public const int Rows = 13;

    /// <summary>The executable's fallback glyph 800501d0 (the 22 bytes 80034ffc draws for ff ff).</summary>
    public static byte[] Fallback(XenoDisc disc)
    {
        var executable = disc.Executable();
        return executable.AsSpan(XenoExecutable.FileOffset(executable, 0x800501d0u), 22).ToArray();
    }

    /// <summary>
    /// 80034ffc's glyph choice: a one-byte code is [8005935c] + (code - base) * 22; ff ff is the fallback glyph 800501d0;
    /// another lead byte selects a 256-glyph page after the narrow set ([8005935c] + [80059350] + (lead - [8005934c]) *
    /// 0x1600 + code * 22). 11 rows of 16 bits each.
    /// </summary>
    public static ReadOnlySpan<byte> Glyph(XenoFont font, int lead, int code, ReadOnlySpan<byte> fallback)
    {
        int offset;
        if (lead == 0) offset = font.GlyphOffset + (code - font.Base) * 22;
        else if (lead == 0xff && code == 0xff) return fallback.Length == 22 ? fallback : throw new InvalidDataException("The fallback glyph 800501d0 is not loaded.");
        else offset = font.GlyphOffset + font.WideOffset + (lead - font.Lead) * 256 * 22 + code * 22;
        if (offset < font.GlyphOffset || offset + 22 > font.Data.Length) throw new InvalidDataException($"Glyph {lead:x2} {code:x2} is outside the font.");
        return font.Data.AsSpan(offset, 22);
    }

    /// <summary>
    /// 80034ffc(lead, code, buffer + 2*word, rowWords, plane): a glyph into a 4-bit strip of <paramref name="rowWords"/>-word
    /// rows. The cell is three words (12 pixels) by <see cref="Rows"/> rows: its plane bits (plane 0 the bits 0-1 of every
    /// pixel, 0xcccc kept; plane 1 the bits 2-3, 0x3333 kept) are cleared, then each set font bit (row r, column c; bit 7 - c
    /// of the row's low byte for c &lt; 8, bit 23 - c of the high byte) sets the ink bit (1, or 4 in plane 1) at pixel
    /// (c + 1, r + 1) and the outline bit (2, or 8) at the 3 x 3 pixels around it, inside the cell's 12 columns.
    /// </summary>
    public static void Stamp(Span<ushort> strip, int rowWords, int word, int plane, ReadOnlySpan<byte> bitmap)
    {
        if (bitmap.Length < 22) throw new ArgumentException("A glyph has 22 bytes.", nameof(bitmap));
        if (word < 0 || word + 3 > rowWords || rowWords * Rows > strip.Length) throw new ArgumentOutOfRangeException(nameof(word), $"Glyph cell at word {word} does not fit a {rowWords}-word strip of {strip.Length} words.");
        ushort keep = plane == 0 ? (ushort)0xcccc : (ushort)0x3333;
        int ink = plane == 0 ? 1 : 4, outline = plane == 0 ? 2 : 8;
        for (int row = 0; row < Rows; row++)
            for (int k = 0; k < 3; k++) strip[row * rowWords + word + k] &= keep;
        for (int row = 0; row < 11; row++)
        {
            int bits = BinaryPrimitives.ReadUInt16LittleEndian(bitmap[(row * 2)..]);
            for (int column = 0; column < 12; column++)
            {
                if ((bits & 1 << (column < 8 ? 7 - column : 23 - column)) == 0) continue;
                for (int dy = 0; dy < 3; dy++)
                    for (int dx = 0; dx < 3; dx++)
                        if (column + dx < 12) strip[(row + dy) * rowWords + word + (column + dx) / 4] |= (ushort)((dx == 1 && dy == 1 ? ink : outline) << ((column + dx) % 4 * 4));
            }
        }
    }
}
