// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Xeno.Disc;

namespace Xeno;

public enum WorldMapExitKind : byte { Confirm, Contact, Dock, Progress, Message }
public readonly record struct WorldMapEntry(int Id, int X, int Z);
/// <summary>One 16-byte exit record in map units (80094238). A Message region names no destination.</summary>
public readonly record struct WorldMapExit(int X, int Z, int Width, int Depth, int Field, int FieldFlags, int Entry, int Name, WorldMapExitKind Kind);
/// <summary>One 0x260-byte encounter region: the battle source that holds its formations and the four weight rows 80075e7c reads.</summary>
public sealed class WorldMapEncounterRegion
{
    public int Source;
    public readonly byte[] Weights = new byte[4 * 16];
    /// <summary>The two rows at +0x240 that 80075e7c does not read.</summary>
    public readonly byte[] UnreadWeights = new byte[2 * 16];
    /// <summary>The whole 0x260-byte block: sixteen 32-byte formation records, then the weight rows.</summary>
    public byte[] Block = [];
    /// <summary>Formation record <paramref name="formation"/> (enemy set, flags, arena, events, ...).</summary>
    public ReadOnlySpan<byte> Formation(int formation) => (uint)formation < 16 ? Block.AsSpan(formation * 32, 32) : throw new ArgumentOutOfRangeException(nameof(formation));
}
/// <summary>One landmark placement (+0x10): model, instance flags, position and rotation (4096 to the turn).</summary>
public readonly record struct WorldMapPlacement(int Model, int Flags, int X, int Y, int Z, int RotationX, int RotationY, int RotationZ);

/// <summary>Typed tables of one story world map, decoded from the disc files (the world-map program, map file b+1 metadata
/// and b+9 terrain). Positions are the retail 20.12 map coordinates; a cell is 128 map units.</summary>
public sealed class WorldMapPackage
{
    public int Configuration { get; private init; }
    public WorldMapProgram Program { get; private init; } = null!;
    /// <summary>Map file base: b+1 metadata, b+2/b+3 textures, b+9 terrain.</summary>
    public int Base { get; private init; }
    /// <summary>The story progress range that selects this configuration (0x80071b9c): first value, and the first value of
    /// the next configuration (null for the last).</summary>
    public int ProgressFirst { get; private init; }
    public int? ProgressBefore { get; private init; }
    public WorldMapYggdrasilRules? Yggdrasil { get; private set; }
    public WorldMapControlRules? Controls { get; private set; }
    /// <summary>Unpacked metadata (b+1).</summary>
    public byte[] Metadata { get; private init; } = [];
    public string TerrainSha256 { get; private set; } = "";
    /// <summary>Terrain vertex words and material halfwords per cell (z-major, 256 x 256).</summary>
    public uint[] VertexWords { get; private set; } = [];
    public ushort[] Materials { get; private set; } = [];
    public WorldMapPlacement[] Placements { get; private set; } = [];
    private readonly Dictionary<string, (int Start, int End)> _sections = new();
    public int Width { get; private init; }
    public int Depth { get; private init; }
    private byte[] _cells = [];
    /// <summary>The raw terrain b+9 (256 chunks of 2048 bytes) as the program reads it through the chunk table 8009c184.</summary>
    private byte[] _terrain = [];
    /// <summary>One chunk of the raw terrain (2048 bytes: four 9x9 tiles of vertex words at 0x144 steps, then the materials), as
    /// the chunk table 8009c184 points the draws at it.</summary>
    public ReadOnlySpan<byte> TerrainChunk(int chunk) => _terrain.AsSpan(chunk * 2048, 2048);
    private readonly int[] _originX = new int[16], _originZ = new int[16], _normalX = new int[16], _normalZ = new int[16];
    private readonly int[] _slideX = new int[16], _slideZ = new int[16];
    private readonly bool[] _passable = new bool[8 * 8];
    public WorldMapEntry[] Entries { get; private set; } = [];
    public readonly WorldMapExit[][] ExitGroups = new WorldMapExit[4][];
    /// <summary>Original records that can hand the map to a field. Dock records keep their destination while the
    /// ship sinks and moves; Progress and Message records describe regions rather than field transitions.</summary>
    public IEnumerable<WorldMapExit> FieldExits()
    {
        for (int group = 0; group < 3; group++)
            foreach (var exit in ExitGroups[group])
                if (exit.Kind is WorldMapExitKind.Confirm or WorldMapExitKind.Contact or WorldMapExitKind.Dock)
                    yield return exit;
    }
    public string?[] Names { get; private set; } = [];
    /// <summary>Names that are not plain text (null in <see cref="Names"/>), with the reason.</summary>
    public readonly Dictionary<int, string> LiveNames = new();
    public int FootPeriod { get; private init; }
    public int AboardPeriod { get; private init; }
    public int EncounterCount { get; private init; } = 1;
    public int FadeFrames { get; private init; }
    public int RemappedTerrain { get; private init; }
    public readonly int[] Stages = new int[3];
    public readonly byte[] RegionRemap = new byte[16];
    public readonly WorldMapEncounterRegion[] Regions = new WorldMapEncounterRegion[16];

    /// <summary>Configuration <paramref name="configuration"/> of an opened disc: the program's tables, the metadata (map file
    /// b+1, packed) and the terrain (b+9, 256 chunks of one sector) read straight from the disc files.</summary>
    public static WorldMapPackage Load(XenoDisc disc, int configuration, WorldMapProgram? program = null)
    {
        program ??= WorldMapProgram.Load(disc);
        return Decode(program, configuration, XenoDisc.Unpack(disc.File(program.FileIndex(disc, configuration, 1))), Terrain(disc, program.FileIndex(disc, configuration, 9)));
    }

    /// <summary>The same from the installed discs, metadata through the set's unpack cache.</summary>
    public static WorldMapPackage Load(XenoDiscSet set, int disc, int configuration, WorldMapProgram? program = null)
    {
        var source = set.Disc(disc);
        program ??= WorldMapProgram.Load(source);
        return Decode(program, configuration, set.Unpacked(disc, program.FileIndex(source, configuration, 1)).Span, Terrain(source, program.FileIndex(source, configuration, 9)));
    }

    private static byte[] Terrain(XenoDisc disc, int index)
    {
        if (disc.IsStream(index)) throw new InvalidDataException($"World-map terrain entry {index} is a stream.");
        return disc.File(index);
    }

    /// <summary>Metadata: count word 0x1a, 26 section offsets and the end offset; sections in header order. +0x14 "trees" is
    /// the tree table [8009c7ec] (<see cref="WorldMapTrees"/>), +0x18 "effects" the emitter table (<see cref="WorldMapEffects"/>).</summary>
    private static readonly string[] SectionNames = ["tables", "models", "collision", "placements", "trees", "effects", "names", "section_20", "section_24", "section_28"];
    /// <summary>Sections whose consumer is not established; reading them is refused.</summary>
    public static readonly IReadOnlyDictionary<string, string> Unconverted = new Dictionary<string, string>
    {
        ["section_20"] = "+0x20 (read at 0x80074e5c): content not identified",
        ["section_24"] = "+0x24 (read at 0x80075034): content not identified",
        ["section_28"] = "+0x28: no reader identified",
    };
    private static readonly WorldMapExitKind[] ExitKinds = [WorldMapExitKind.Confirm, WorldMapExitKind.Contact, WorldMapExitKind.Dock, WorldMapExitKind.Progress, WorldMapExitKind.Message];

    /// <summary>Decodes one configuration from its unpacked metadata (b+1) and raw terrain (b+9).</summary>
    public static WorldMapPackage Decode(WorldMapProgram program, int configuration, ReadOnlySpan<byte> metadata, ReadOnlySpan<byte> terrain)
    {
        if ((uint)configuration >= (uint)program.MapRecords.Length) throw new ArgumentOutOfRangeException(nameof(configuration), configuration, "The world-map program has twenty map records (0x8009b584).");
        // Records 9..19 belong to the cutscene modes 8..18 (0x8009b58c + mode*8); no progress selects them.
        bool story = configuration < program.Configurations.Length;
        var package = new WorldMapPackage
        {
            Configuration = configuration, Program = program, Base = program.MapRecords[configuration].Base, Width = 256, Depth = 256,
            Yggdrasil = program.Yggdrasil, Controls = program.Controls, Metadata = metadata.ToArray(),
            ProgressFirst = !story || configuration == 0 ? 0 : program.ProgressThresholds[configuration - 1],
            ProgressBefore = story && configuration < program.ProgressThresholds.Length ? program.ProgressThresholds[configuration] : null,
            FootPeriod = program.FootPeriod, AboardPeriod = program.AboardPeriod, EncounterCount = program.EncounterCount, FadeFrames = program.FadeFrames, RemappedTerrain = program.RemappedTerrain,
        };
        for (int shape = 0; shape < 16; shape++)
        {
            (package._originX[shape], package._originZ[shape]) = program.SplitOrigins[shape];
            (package._normalX[shape], package._normalZ[shape]) = program.SplitNormals[shape];
            (package._slideX[shape], package._slideZ[shape]) = program.SlideNormals[shape];
        }
        for (int mode = 0; mode < 8; mode++) for (int terrainType = 0; terrainType < 8; terrainType++) package._passable[mode * 8 + terrainType] = program.Passability[mode, terrainType];
        program.EncounterStages.CopyTo(package.Stages, 0); program.RegionRemap.CopyTo(package.RegionRemap, 0);
        package.ReadSections();
        package.ReadTables();
        package.ReadRegions();
        package.ReadPlacements();
        package.ReadTerrain(terrain);
        return package;
    }

    private void ReadSections()
    {
        var data = Metadata;
        // The story maps carry 26 sections (the ten below and sixteen encounter regions); some cutscene records (10, 11, 13..16)
        // carry only the ten, with no encounter regions (their modes run no encounter check).
        int count = data.Length < 4 ? 0 : (int)BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count is not (0x1a or 0x0a) || data.Length < 4 + (count + 1) * 4) throw new InvalidDataException($"World-map {Configuration} metadata (b+1) has {count} sections, neither 26 nor 10.");
        var offsets = new int[count + 1];
        for (int index = 0; index <= count; index++) offsets[index] = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4 + index * 4));
        bool sorted = true; for (int index = 1; index <= count; index++) sorted &= offsets[index] >= offsets[index - 1];
        // The packer pads the unpacked file past the last section with zeros: under 8 bytes on retail, up to 11 on the Perfect
        // Works Build's maps 1, 4, 5 and 6. Anything else after the last section is refused.
        if (offsets[0] != 4 + (count + 1) * 4 || !sorted || offsets[count] > data.Length || data.AsSpan(offsets[count]).ContainsAnyExcept((byte)0)) throw new InvalidDataException($"Invalid world-map {Configuration} metadata section table (first {offsets[0]:x}, sorted {sorted}, end {offsets[count]:x}, length {data.Length:x}).");
        for (int index = 0; index < SectionNames.Length; index++) _sections[SectionNames[index]] = (offsets[index], offsets[index + 1]);
        HasRegions = count == 0x1a;
        if (!HasRegions) return;
        for (int region = 0; region < 16; region++)
        {
            int start = offsets[10 + region], end = offsets[11 + region];
            if (end - start != 0x260) throw new InvalidDataException($"World-map {Configuration} encounter region {region} is {end - start:x} bytes, not 0x260.");
            _sections[$"region.{region}"] = (start, end);
        }
    }

    /// <summary>Raw bytes of a decoded metadata section; unidentified sections are refused.</summary>
    public ReadOnlySpan<byte> Section(string name)
    {
        if (Unconverted.TryGetValue(name, out var reason)) throw new InvalidOperationException($"World-map metadata {name} is not converted: {reason}.");
        var (start, end) = _sections.TryGetValue(name, out var range) ? range : throw new ArgumentException("No world-map metadata section " + name);
        return Metadata.AsSpan(start, end - start);
    }

    private void ReadTables()
    {
        var (start, end) = _sections["tables"]; var data = Metadata;
        int entriesOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start)), groupsOffset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + 4));
        // 0x80073448: 8-byte records {x, id, z, 0}; the first id match wins and id -1 ends the list.
        var entries = new List<WorldMapEntry>(); int cursor = start + entriesOffset;
        while (true)
        {
            if (cursor < start || cursor + 8 > end) throw new InvalidDataException($"Unterminated world-map {Configuration} entry table.");
            short x = Half(cursor), id = Half(cursor + 2), z = Half(cursor + 4), unused = Half(cursor + 6); cursor += 8;
            if (id == -1) break;
            if (unused != 0) throw new InvalidDataException($"World-map {Configuration} entry {id} has fourth word {unused}, which no reader uses.");
            if (entries.Exists(entry => entry.Id == id)) throw new InvalidDataException($"Duplicate world-map {Configuration} entry id {id}.");
            entries.Add(new(id, x, z));
        }
        Entries = entries.ToArray();
        // 0x80094238: four group pointers; 16-byte records {x, z, width, depth, field, entry, name, kind}, field -1 ends.
        // A name that is not plain text (live campaign text, or a code with no glyph) is kept undecoded with the reason; only its
        // prompt is refused.
        var names = Section("names").ToArray(); Names = new string?[XenoText.Count(names)];
        int wideLead = Program.IsJapanese ? 248 : XenoText.WideLead;
        for (int name = 0; name < Names.Length; name++)
        {
            try { Names[name] = XenoText.PlainMessage(names, name, wideLead); }
            catch (Exception error) when (error is NotSupportedException or InvalidDataException) { LiveNames[name] = error.Message; }
        }
        // Groups 0..2 are the movers' (80094238 with the group of the party, Gear or Yggdrasil). Group 3 is read only by the
        // progress re-resolve 80094364, which the leave path calls (80071140..80071158) only when the exit taken has kind 3;
        // with no kind-3 exit it is never read, and its pointer need not be valid (record 17's fourth pointer is not).
        ExitGroups[3] = [];
        for (int group = 0; group < 3; group++)
        {
            cursor = start + BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(start + groupsOffset + group * 4)); var exits = new List<WorldMapExit>();
            while (true)
            {
                if (cursor < start || cursor + 16 > end) throw new InvalidDataException($"Unterminated world-map {Configuration} exit group {group}.");
                int x = Half(cursor), z = Half(cursor + 2), width = Half(cursor + 4), depth = Half(cursor + 6), field = Half(cursor + 8), entry = Half(cursor + 10), name = Half(cursor + 12), kind = Half(cursor + 14);
                if (field == -1) break;
                if ((uint)kind >= ExitKinds.Length) throw new InvalidDataException($"World-map {Configuration} exit group {group} record at {cursor:x} has unknown kind {kind}.");
                if ((uint)name >= (uint)Names.Length || width < 0 || depth < 0) throw new InvalidDataException($"Invalid world-map {Configuration} exit record at {cursor:x} (name {name}, size {width}x{depth}).");
                if (ExitKinds[kind] == WorldMapExitKind.Message && (field != 0 || entry != 0)) throw new InvalidDataException($"World-map {Configuration} message region at {cursor:x} names a destination.");
                exits.Add(new(x, z, width, depth, field & 0x3fff, field & 0xc000, entry, name, ExitKinds[kind]));
                cursor += 16;
            }
            ExitGroups[group] = exits.ToArray();
        }
        // Kind 3 re-resolves in group 3 by progress (0x80094364); disc 1 has no such record, so its layout is unproven.
        bool progress = false;
        foreach (var group in ExitGroups) foreach (var exit in group) progress |= exit.Kind == WorldMapExitKind.Progress;
        if (progress) throw new NotSupportedException($"World-map {Configuration} has progress exits (group 3, kind 3, 0x80094364), whose layout is not established.");
    }

    /// <summary>Whether the metadata carries the sixteen encounter regions (sections 10..25).</summary>
    public bool HasRegions { get; private set; }

    private void ReadRegions()
    {
        if (!HasRegions) return;
        for (int region = 0; region < 16; region++)
        {
            var block = Section($"region.{region}");
            // 0x80075f0c..0x80075f50 reads rows 0..3 at +0x200; the two rows at +0x240 have no reader in this routine.
            var record = Regions[region] = new() { Source = WorldMapProgram.EncounterSource + Configuration * 16 + region, Block = block.ToArray() };
            block.Slice(0x200, 64).CopyTo(record.Weights);
            block.Slice(0x240, 32).CopyTo(record.UnreadWeights);
        }
    }

    /// <summary>Placements (+0x10: count halfword, 16-byte records {model, flags, x, y, z, rx, ry, rz}). The party stands on a
    /// landmark mesh (+0x0c) only for a placement with the program's collision flag (0x80084d38): the flag is kept as data
    /// (<see cref="CollisionPlacements"/>); the mover refuses where retail would search them (80095414 -> 80084d00 at
    /// 800955f4, the walk-on-mesh path 0x80095748), see <see cref="WorldMapMover.Move"/>.</summary>
    private void ReadPlacements()
    {
        var (start, end) = _sections["placements"]; int count = BinaryPrimitives.ReadUInt16LittleEndian(Metadata.AsSpan(start));
        if (start + 2 + count * 16 > end) throw new InvalidDataException($"Truncated world-map {Configuration} placement table.");
        Placements = new WorldMapPlacement[count]; var collision = new List<int>();
        for (int index = 0; index < count; index++)
        {
            int at = start + 2 + index * 16;
            var placement = Placements[index] = new(BinaryPrimitives.ReadUInt16LittleEndian(Metadata.AsSpan(at)), BinaryPrimitives.ReadUInt16LittleEndian(Metadata.AsSpan(at + 2)), Half(at + 4), Half(at + 6), Half(at + 8), Half(at + 10), Half(at + 12), Half(at + 14));
            if ((placement.Flags & Program.LandmarkCollisionFlag) != 0) collision.Add(index);
        }
        CollisionPlacements = collision.ToArray();
    }

    /// <summary>The placements whose flags carry the program's landmark collision bit (0x80084d38..0x80084d44); the cutscene
    /// record 16 has one (placement 18). No mode that moves a party runs on such a record.</summary>
    public int[] CollisionPlacements { get; private set; } = [];

    private short Half(int offset) => BinaryPrimitives.ReadInt16LittleEndian(Metadata.AsSpan(offset));

    /// <summary>Terrain b+9: chunk z*16+x is sector z*16+x; four 9x9 tiles of vertex words (row-major tiles z, x), then 16x16
    /// material halfwords at 0x510 (0x80093660, 0x80093e8c).</summary>
    private void ReadTerrain(ReadOnlySpan<byte> raw)
    {
        if (raw.Length != 256 * 2048) throw new InvalidDataException($"World-map {Configuration} terrain (b+9) is {raw.Length} bytes, not 256 chunks.");
        TerrainSha256 = Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(); _terrain = raw.ToArray();
        VertexWords = new uint[256 * 256]; Materials = new ushort[256 * 256]; _cells = new byte[256 * 256 * 4];
        for (int chunkZ = 0; chunkZ < 16; chunkZ++) for (int chunkX = 0; chunkX < 16; chunkX++)
        {
            var chunk = raw.Slice((chunkZ * 16 + chunkX) * 2048, 2048);
            for (int tile = 0; tile < 4; tile++) for (int row = 0; row < 8; row++) for (int column = 0; column < 8; column++)
            {
                uint word = BinaryPrimitives.ReadUInt32LittleEndian(chunk[(tile * 0x144 + (row * 9 + column) * 4)..]);
                if ((word & 0xc3000000) != 0) throw new InvalidDataException($"World-map {Configuration} vertex word {word:x8} (chunk {chunkX},{chunkZ}) uses bits 24, 25, 30 or 31, which have no established meaning.");
                VertexWords[(chunkZ * 16 + tile / 2 * 8 + row) * 256 + chunkX * 16 + tile % 2 * 8 + column] = word;
            }
            for (int row = 0; row < 16; row++) for (int column = 0; column < 16; column++)
            {
                ushort material = BinaryPrimitives.ReadUInt16LittleEndian(chunk[(0x510 + (row * 16 + column) * 2)..]);
                if (material >> 10 != 0) throw new InvalidDataException($"World-map {Configuration} material word {material:x4} (chunk {chunkX},{chunkZ}) uses bits 10..15, which no called routine reads.");
                Materials[(chunkZ * 16 + row) * 256 + chunkX * 16 + column] = material;
            }
        }
        for (int cell = 0; cell < 256 * 256; cell++)
        {
            int material = Materials[cell]; uint word = VertexWords[cell];
            _cells[cell * 4] = (byte)(material & 15); _cells[cell * 4 + 1] = (byte)(material >> 4 & 7); _cells[cell * 4 + 2] = (byte)(material >> 7 & 7); _cells[cell * 4 + 3] = (byte)(word >> 26 & 15);
        }
    }

    /// <summary>The cell table as rows of {split, positive terrain, negative terrain, region} (z-major, 256 x 256).</summary>
    public ReadOnlySpan<byte> Cells => _cells;

    /// <summary>Encounter regions under cells a party on foot can reach from any entry point (flood fill over travel mode 1).</summary>
    public int[] FootRegions()
    {
        var open = new bool[256 * 256];
        for (int cell = 0; cell < open.Length; cell++) open[cell] = MayEnter(1, _cells[cell * 4 + 1]) || MayEnter(1, _cells[cell * 4 + 2]);
        var seen = new bool[open.Length]; var pending = new Stack<int>();
        foreach (var entry in Entries)
        {
            int cell = (entry.Z >> 7) * 256 + (entry.X >> 7);
            if ((uint)cell < (uint)open.Length && open[cell] && !seen[cell]) { seen[cell] = true; pending.Push(cell); }
        }
        while (pending.Count > 0)
        {
            int cell = pending.Pop(), z = cell / 256, x = cell % 256;
            foreach (var (nz, nx) in new[] { (z - 1, x), (z + 1, x), (z, x - 1), (z, x + 1) })
            {
                if ((uint)nz >= 256 || (uint)nx >= 256) continue;
                int next = nz * 256 + nx;
                if (open[next] && !seen[next]) { seen[next] = true; pending.Push(next); }
            }
        }
        var regions = new SortedSet<int>();
        for (int cell = 0; cell < seen.Length; cell++)
        {
            if (!seen[cell]) continue;
            for (int side = 1; side <= 2; side++)
            {
                int kind = _cells[cell * 4 + side], region = _cells[cell * 4 + 3];
                if (MayEnter(1, kind)) regions.Add(kind == RemappedTerrain ? RegionRemap[region] : region);
            }
        }
        return [.. regions];
    }

    /// <summary>80093e8c: the point's material cell. The chunk is (short)((z &gt;&gt; 20) / 8 * the record's chunks in x 8009d160 +
    /// (x &gt;&gt; 20) / 8) of the chunk table 8009c184 (80093e94..80093f00, division rounding toward zero), the cell inside it bits
    /// 19..22 of x and z (80093ec4..80093ef4: (z &amp; 0x7ff000) &gt;&gt; 19 rows of 16, (x &amp; 0x7ff000) &gt;&gt; 19), the halfword at +0x510.
    /// Nothing bounds the point: the ship's sea state tests the mover's output 1f800090 (8008f64c -> 80093f18), which after a
    /// second refusal is the slide vector, a small and possibly negative pair that lands in chunk 0.</summary>
    private int Cell(int x, int z)
    {
        var record = Program.MapRecords[Configuration];
        int chunk = unchecked((short)((z >> 20) / 8 * record.ChunksX + (x >> 20) / 8));
        if ((uint)chunk >= 256u) throw new ArgumentOutOfRangeException(nameof(x), $"The point ({x:x}, {z:x}) lies outside the record's chunk table.");
        int row = chunk / 16 * 16 + ((z & 0x7ff000) >> 19), column = chunk % 16 * 16 + ((x & 0x7ff000) >> 19);
        return (row * Width + column) * 4;
    }

    /// <summary>
    /// 80093a5c: the height of the moving surface (the sea) under a point (x, z in 20.12), in 20.12. 80093660 finds the
    /// point's vertex word (chunk (z &gt;&gt; 23) * the record's chunks in x + (x &gt;&gt; 23) of the chunk table 8009c184, tile
    /// bits 1 (x) and 2 (z) of the 0x400-unit halves, then row * 9 + column of the tile's 9x9 words). Each of the cell's four
    /// corners is its height byte (signed, times 8) plus a wave: (sin(clock + i * 0x200) * 2 sin(phase + j * 0x200)) &gt;&gt; 20,
    /// i and j the corner's column and row inside the chunk's eighth (bits 19..21 of x and z, plus one for the far corners),
    /// clock the draw clock 8009c5bc and phase the word 8009c618. Bit 7 of the word's second byte picks the cell's diagonal;
    /// the point's side of it (table 8009b244..8009b25c) picks the triangle; its normal is OuterProduct0 (8004a4d8) of two
    /// edges, normalised (VectorNormal 80048d7c); the plane through the triangle's first corner gives the height at the point
    /// (800935dc, integer division).
    /// </summary>
    public int SurfaceHeight(int x, int z, int clock, int phase)
    {
        Program.ExpectSurfaceHeight();
        int at = VertexAt(x, z);
        unchecked
        {
            int column = (int)((uint)x >> 19 & 7), row = (int)((uint)z >> 19 & 7);
            int Corner(int offset, int i, int j)
            {
                int wave = BattlingMath.Sin(phase + (j << 9)) << 4 >> 3;
                return (BattlingMath.Sin(clock + (i << 9)) * wave >> 20) + ((sbyte)_terrain[at + offset] << 3);
            }
            int h0 = (short)Corner(0, column, row), h1 = (short)Corner(4, column + 1, row), h2 = (short)Corner(0x24, column, row + 1), h3 = Corner(0x28, column + 1, row + 1);
            bool split = (_terrain[at + 1] & 0x80) != 0;
            var normal = TriangleNormal(x, z, split, h0, h1, h2, h3, 0x80);
            int px = (x >> 12) & 0x7f, pz = -((z >> 12) & 0x7f), qx = split ? 0 : 0x80, qy = split ? h0 : h1;
            if (normal.Y == 0) throw new InvalidOperationException($"80093a5c: the surface triangle under ({x:x}, {z:x}) is vertical (the retail division traps).");
            int height = (-(normal.X * (px - qx)) - normal.Z * pz) / normal.Y + qy;
            return height << 12;
        }
    }

    /// <summary>
    /// 80093978: the terrain's height under a point (x, z in 20.12), in 20.12 (as the player task's 8008a3e0 places a party).
    /// The same cell triangle as <see cref="SurfaceHeight"/> without the wave: the corners are the height bytes, the edges
    /// 0x10 (80093740: OuterProduct0 8004a4d8 of two edges, normalised by VectorNormal 80048d7c); the point (x / 8, z / 8 in
    /// the cell's 16 bits) on the plane through the first corner (0 or 0x10000, the byte &lt;&lt; 12) by 800935dc, shifted
    /// left by 3.
    /// </summary>
    public int GroundHeight(int x, int z)
    {
        Program.ExpectGroundHeight();
        int at = VertexAt(x, z);
        unchecked
        {
            int h0 = (sbyte)_terrain[at], h1 = (sbyte)_terrain[at + 4], h2 = (sbyte)_terrain[at + 0x24], h3 = (sbyte)_terrain[at + 0x28];
            bool split = (_terrain[at + 1] & 0x80) != 0;
            var normal = TriangleNormal(x, z, split, h0, h1, h2, h3, 0x10);
            int px = ((x < 0 ? x + 7 : x) >> 3) & 0xffff, pz = -(((z < 0 ? z + 7 : z) >> 3) & 0xffff), qx = split ? 0 : 0x10000, qy = (split ? h0 : h1) << 12;
            if (normal.Y == 0) throw new InvalidOperationException($"80093978: the terrain triangle under ({x:x}, {z:x}) is vertical (the retail division traps).");
            int height = (-(normal.X * (px - qx)) - normal.Z * pz) / normal.Y + qy;
            return height << 3;
        }
    }

    /// <summary>80093740(out, x, z): the unit normal of the terrain's cell triangle under the point (x, z in 20.12): the same
    /// triangle as <see cref="GroundHeight"/>, edges 0x10 (80093788..80093930), OuterProduct0 8004a4d8, VectorNormal 80048d7c.</summary>
    public BattlingDirection GroundNormal(int x, int z)
    {
        Program.ExpectGroundHeight();
        int at = VertexAt(x, z);
        int h0 = (sbyte)_terrain[at], h1 = (sbyte)_terrain[at + 4], h2 = (sbyte)_terrain[at + 0x24], h3 = (sbyte)_terrain[at + 0x28];
        return TriangleNormal(x, z, (_terrain[at + 1] & 0x80) != 0, h0, h1, h2, h3, 0x10);
    }

    /// <summary>The signed height byte of the point's vertex word (80093660 then lb: the byte the camera's distance choice
    /// 80091ff8 reads, 80092118..80092120).</summary>
    public int VertexHeight(int x, int z) => (sbyte)_terrain[VertexAt(x, z)];

    /// <summary>80093660: the offset in the terrain of the point's vertex word (chunk (z &gt;&gt; 23) * the record's chunks in x +
    /// (x &gt;&gt; 23) of the chunk table 8009c184, tile bits 1 (x) and 2 (z) of the 0x400-unit halves, then row * 9 + column
    /// of the tile's 9x9 words).</summary>
    private int VertexAt(int x, int z)
    {
        var record = Program.MapRecords[Configuration];
        unchecked
        {
            int chunk = (short)((z >> 20) / 8 * record.ChunksX + (x >> 20) / 8);
            int localX = (x >> 12) & 0x7ff, localZ = (z >> 12) & 0x7ff, tile = 0;
            if (localX >= 0x400) { tile |= 1; localX -= 0x400; }
            if (localZ >= 0x400) { tile |= 2; localZ -= 0x400; }
            int word = (short)((localZ >> 4) / 8 * 9 + (localX >> 4) / 8);
            int at = chunk * 2048 + tile * 0x144 + word * 4;
            if (chunk < 0 || at + 0x2c > _terrain.Length) throw new ArgumentOutOfRangeException(nameof(x), $"The point ({x:x}, {z:x}) lies outside the record's terrain.");
            return at;
        }
    }

    /// <summary>The normal of the point's cell triangle (80093740 / 80093a5c): bit 7 of the vertex word's second byte picks the
    /// diagonal, the point's side of it (table 8009b244..8009b25c) the triangle; two edges of the given length with the corner
    /// height differences, OuterProduct0 (8004a4d8) of the second and the first, VectorNormal (80048d7c).</summary>
    private BattlingDirection TriangleNormal(int x, int z, bool split, int h0, int h1, int h2, int h3, int edge)
    {
        unchecked
        {
            int u = ((x < 0 ? x + 7 : x) >> 3) & 0xffff, v = ((z < 0 ? z + 7 : z) >> 3) & 0xffff;
            int side = split ? u * Program.Word(0x8009b254) + -v * Program.Word(0x8009b25c) : (u - 0x10000) * Program.Word(0x8009b244) + -v * Program.Word(0x8009b24c);
            BattlingVector a, b;
            if (split) { if (side < 0) { a = new(edge, h3 - h0, -edge); b = new(0, h2 - h0, -edge); } else { a = new(edge, h1 - h0, 0); b = new(edge, h3 - h0, -edge); } }
            else if (side < 0) { a = new(-edge, h2 - h1, -edge); b = new(-edge, h0 - h1, 0); }
            else { a = new(0, h3 - h1, -edge); b = new(-edge, h2 - h1, -edge); }
            var cross = BattlingMath.OuterProduct0(b, a);
            BattlingMath.Normalize(cross.X, cross.Y, cross.Z, out var normal);
            return normal;
        }
    }

    /// <summary>80093f18: the terrain type on the point's side of its cell's split line.</summary>
    public int TerrainType(int x, int z)
    {
        int cell = Cell(x, z), shape = _cells[cell];
        // 80093f38..80093f4c / 80093f64..80093f88: x / 8 and z / 8 rounding toward zero (the slide vector may be negative), low halfword.
        int u = ((x < 0 ? x + 7 : x) >> 3) & 0xffff, v = ((z < 0 ? z + 7 : z) >> 3) & 0xffff;
        int side = unchecked(((u - _originX[shape]) * _normalX[shape] >> 12) + ((v - _originZ[shape]) * _normalZ[shape] >> 12));
        return side > 0 ? _cells[cell + 1] : _cells[cell + 2];
    }

    /// <summary>80094088 over 80093fe4: the slide normal {x, z} of the split shape of the point's cell.</summary>
    public (int X, int Z) SlideNormal(int x, int z)
    {
        int shape = _cells[Cell(x, z)];
        return (_slideX[shape], _slideZ[shape]);
    }

    /// <summary>80094028: bits 26..29 of the vertex word under the point.</summary>
    public int Region(int x, int z) => _cells[Cell(x, z) + 3];

    /// <summary>80075e94..80075ec8: on the remapped terrain type the region comes from the table at 8009a3a0.</summary>
    public int EncounterRegion(int x, int z)
    {
        int region = Region(x, z);
        return TerrainType(x, z) == RemappedTerrain ? RegionRemap[region] : region;
    }

    /// <summary>80094060: whether a travel mode may enter a terrain type.</summary>
    public bool MayEnter(int mode, int terrain) => _passable[mode * 8 + terrain];

    /// <summary>80073448: the first entry with the id; an unknown id resolves to the map origin.</summary>
    public (int X, int Z) Entry(int id)
    {
        foreach (var entry in Entries) if (entry.Id == id) return (entry.X << 12, entry.Z << 12);
        return (0, 0);
    }

    /// <summary>80094238: index of the first record of the group that contains the point (both edges inclusive), or -1.</summary>
    public int ExitAt(int group, int x, int z)
    {
        x = (x >> 12) & 0xffff; z = (z >> 12) & 0xffff; var records = ExitGroups[group];
        for (int index = 0; index < records.Length; index++)
        {
            ref readonly var exit = ref records[index];
            if (x >= exit.X && exit.X + exit.Width >= x && z >= exit.Z && exit.Z + exit.Depth >= z) return index;
        }
        return -1;
    }

    /// <summary>80094238 as its callers see it: the shown exit's name (8009bd24), the message region's text (800a2e68) and the
    /// exit record (800ad7d8, here its index in the group), each -1 when the point lies in none. The first record that
    /// contains the point decides; a message region (kind 4) shows its text and no name.</summary>
    public (int Shown, int Message, int Record) ExitShown(int group, int x, int z)
    {
        int index = ExitAt(group, x, z);
        if (index < 0) return (-1, -1, -1);
        var exit = ExitGroups[group][index];
        return exit.Kind == WorldMapExitKind.Message ? (-1, exit.Name, -1) : (exit.Name, -1, index);
    }

    /// <summary>80075ecc..80075f04: the weight row for a story progress value.</summary>
    public int EncounterRow(int progress)
    {
        if ((uint)progress >= 0xffff) throw new ArgumentOutOfRangeException(nameof(progress), "Story progress lies past the encounter stage table.");
        int row = 0; while (row < 3 && progress >= Stages[row]) row++;
        return row;
    }
}
