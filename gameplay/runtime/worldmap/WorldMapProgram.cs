// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Xeno.Battling;
using Xeno.Disc;

namespace Xeno;

/// <summary>The minimap the map draws while campaign word +0x1842 is 0 (80073e30, 80073fd4, 80074040, 800740b8).</summary>
public sealed record WorldMapMinimapRules(
    (int X, int Y, int Width, int Height) Rect, int TexturePage, int TextureClut, (int U, int V, int Width, int Height) TextureUv, int Grey,
    (int X, int Z)[][] RadarTriangles, (int X, int Y) RadarOrigin, (int X, int Z) RadarDivisors, (int R, int G, int B) RadarColor,
    int PointVariable, (int X, int Y) PointOrigin, (int X, int Y) MovingOrigin, IReadOnlyDictionary<int, string> MovingPoints, (int X, int Y)[] PointTable, int PointSize, (int R, int G, int B) PointColor);

/// <summary>
/// The constant tables of the world-map program (directory 0 file 15, loaded at 0x8006faf0) and the kernel ratan2
/// octant, read straight from the installed disc. Every value is guarded by the instruction words that consume it;
/// a program that differs is refused. The same tables serve every configuration.
/// </summary>
public sealed class WorldMapProgram
{
    /// <summary>The program is directory 0 file 15, beside the field overlay (directory 0 file 14): the directory table
    /// (disc sector 40) starts directory 0 at entry 22 on Disc 1 and 17 on Disc 2, so it is entry 37 and entry 32, and
    /// both hold the same bytes (packed 92180 bytes, unpacked SHA-256 below).</summary>
    public const int ProgramDirectory = 0, ProgramFile = 15, DataDirectory = 0x24;
    public const long ProgramBase = 0x8006faf0;
    public const string ProgramSha256 = "4c15fd32b3a03d7cd5ea4403dcaabc70abaf99b6aaca65d63d6866803edaac70";
    /// <summary>Battles launched from the map are addressed as source 0x800 + configuration*16 + region.</summary>
    public const int EncounterSource = 0x800;

    private readonly byte[] _program;
    /// <summary>0x80071b9c: progress thresholds of configurations 1..8 (ascending).</summary>
    public int[] ProgressThresholds { get; }
    /// <summary>0x80071be0: per configuration {base file, chunks x, chunks z, exit mode}.</summary>
    public (int Base, int ChunksX, int ChunksZ, int ExitMode)[] Configurations { get; }
    /// <summary>Every map record 0x8009b584 + index*8 {base file, chunks x, chunks z, exit code}: the nine configurations,
    /// then the records of the cutscene modes 8..18 (0x8009b58c + mode*8, index mode + 1). See <see cref="MapRecord"/>.</summary>
    public (int Base, int ChunksX, int ChunksZ, int ExitMode)[] MapRecords { get; }
    public int[] EncounterStages { get; }
    /// <summary>8007194c's exit record at 8009b6e4, read by 80071170/80071184: the ship's Triangle return.</summary>
    public (int Field, int Entry) BridgeReturn { get; }
    public (int X, int Z)[] SplitOrigins { get; } = new (int, int)[16];
    public (int X, int Z)[] SplitNormals { get; } = new (int, int)[16];
    public (int X, int Z)[] SlideNormals { get; } = new (int, int)[16];
    /// <summary>0x80094060: [travel mode, terrain] may enter.</summary>
    public bool[,] Passability { get; } = new bool[8, 8];
    public int RemappedTerrain { get; }
    public byte[] RegionRemap { get; } = new byte[16];
    public int FootPeriod { get; }
    public int AboardPeriod { get; }
    /// <summary>0x80075270: initial encounter timer count written to 8009bcc4 (1 in retail, 0 when encounters are disabled).</summary>
    public int EncounterCount { get; }
    public int FadeFrames { get; }
    /// <summary>The fader's opening level (0x800923dc), its step a frame (8009d3cc = 4, 0x80072324) and its draw mode
    /// (8009cca4 = 2, 0x80072320: subtract).</summary>
    public int FadeTop { get; }
    public int FadeStep { get; }
    public int FadeBlend { get; }
    public int FootSpeed { get; }
    public int CameraDistance { get; }
    public int CameraPitch { get; }
    public int Projection { get; }
    public int LandmarkCollisionFlag { get; }
    /// <summary>The configuration in which the playable set-up sets 80059179 to 1, so the frame loop never serves L2+R2
    /// (80072910..80072938, 800714c8).</summary>
    public int GearGateConfiguration { get; }
    /// <summary>The landmark instance the map's init hides: 800847f0..800847f4 store 1 into instance +0 at offset
    /// imm / 0x54 (instances are 0x54 bytes, 800847a8), and the draw loop 800848f4 skips an instance whose +0 is set
    /// (800849bc..800849c4).</summary>
    public int HiddenPlacement { get; }
    /// <summary>The mode table 0x8009a058: per arrival mode (+0x2320 &amp; 0x7fff) its {init, update, free} routines.</summary>
    public (uint Init, uint Update, uint Free)[] Modes { get; } = new (uint, uint, uint)[19];
    /// <summary>The playable map's task list 0x80099e8c: {init, update} per task, ended by a zero record.</summary>
    public (uint Init, uint Update)[] Tasks { get; }
    public WorldMapYggdrasilRules Yggdrasil { get; }
    public WorldMapControlRules Controls { get; }
    public WorldMapMinimapRules Minimap { get; }

    /// <summary>The program of an opened disc (its FAT file 37) and the boot executable's ratan2 octant.</summary>
    public static WorldMapProgram Load(XenoDisc disc) => new(XenoDisc.Unpack(disc.DirectoryFile(ProgramDirectory, ProgramFile)), disc.Executable());

    public WorldMapProgram(byte[] program, byte[] executable)
    {
        if (program.Length < 180422) throw new InvalidDataException($"Truncated world-map program (directory 0 file 15): {program.Length} bytes.");
        _program = program;
        Expect("Yggdrasil bridge return", (0x8007194c, 0x2442b6e4), (0x80071964, 0xac22d7d8),
            (0x80071968, 0x34632000), (0x80071970, 0xa4830000));
        BridgeReturn = ((ushort)Half(0x8009b6ec), (ushort)Half(0x8009b6ee));
        // 0x80071b9c: the first compared threshold is 0x8009b566; the list ends with -1.
        var thresholds = Halves(0x8009b566, 9);
        if (thresholds[8] != -1) throw new InvalidDataException("Invalid world-map progress thresholds (no -1 at 0x8009b576).");
        for (int index = 1; index < 8; index++) if (thresholds[index] < thresholds[index - 1]) throw new InvalidDataException("World-map progress thresholds at 0x8009b566 are not ascending.");
        ProgressThresholds = thresholds[..8];
        // 0x80071be0: record 0x8009b57c + (index+1)*8 = {base, chunks x, chunks z, exit mode}.
        Configurations = new (int, int, int, int)[9];
        for (int index = 0; index < 9; index++)
        {
            var record = Halves(0x8009b584 + index * 8, 4);
            if (record[1] != 16 || record[2] != 16) throw new InvalidDataException($"World-map configuration {index} has {record[1]}x{record[2]} chunks (0x8009b584); only 16x16 is established.");
            Configurations[index] = (record[0], record[1], record[2], record[3]);
        }
        // 0x80071c04..0x80071c0c: a mode of 8 or more takes record 0x8009b58c + mode*8; the mode table has 19 modes.
        Expect("map record selection", (0x80071b9c, 0x28820008), (0x80071ba4, 0x000418c0), (0x80071c08, 0x2442b58c), (0x80071c0c, 0x00622821));
        MapRecords = new (int, int, int, int)[20];
        for (int index = 0; index < MapRecords.Length; index++)
        {
            var record = Halves(0x8009b584 + index * 8, 4);
            if (index >= 9 && (record[1] != 16 || record[2] != 16)) throw new InvalidDataException($"World-map record {index} has {record[1]}x{record[2]} chunks (0x8009b584); only 16x16 is established.");
            MapRecords[index] = index < 9 ? Configurations[index] : (record[0], record[1], record[2], record[3]);
        }
        // 0x80075ecc: weight row thresholds start at 0x8009b57a and end with -1.
        var rows = Halves(0x8009b57a, 4);
        if (rows[3] != -1) throw new InvalidDataException("Invalid world-map encounter stage thresholds (0x8009b57a).");
        EncounterStages = rows[..3];
        for (int shape = 0; shape < 16; shape++)
        {
            // 0x80093f18: origin {x,z} at 0x8009b464, normal {x,z} at 0x8009b364 (16-byte records).
            SplitOrigins[shape] = (Word(0x8009b464 + shape * 16), Word(0x8009b464 + shape * 16 + 8));
            SplitNormals[shape] = (Word(0x8009b364 + shape * 16), Word(0x8009b364 + shape * 16 + 8));
            // 0x80094088: slide normal {x, z} at 0x8009b264 (16-byte records), the retry direction of a refused step (0x800951a8).
            SlideNormals[shape] = (Word(0x8009b264 + shape * 16), Word(0x8009b26c + shape * 16));
        }
        // 0x80094060: halfword [travel mode*8 + terrain] at 0x8009bac8, 1 = may enter.
        for (int mode = 0; mode < 8; mode++)
        {
            var row = Halves(0x8009bac8 + mode * 16, 8);
            for (int terrain = 0; terrain < 8; terrain++) Passability[mode, terrain] = row[terrain] switch { 0 => false, 1 => true, var other => throw new InvalidDataException($"World-map passability [{mode},{terrain}] is {other} (0x8009bac8).") };
        }
        // 0x80075eb4..0x80075ec8: on terrain 4 the region is replaced through 0x8009a3a0.
        Expect("remapped terrain type", (0x80075eb4, 0x24030004));
        RemappedTerrain = 4;
        var remap = Halves(0x8009a3a0, 16);
        for (int region = 0; region < 16; region++) RegionRemap[region] = remap[region] is >= 0 and < 16 ? (byte)remap[region] : throw new InvalidDataException($"Encounter region remap {region} is {remap[region]} (0x8009a3a0).");
        // 0x80075258..0x80075270: aboard/foot step periods and initial timer count (retail 0x300 / 0x180 / 1; patches may alter the immediates).
        Expect("encounter period guard", (0x80075258, 0x30424000));
        uint aboardWord = Code(0x80075260), footWord = Code(0x80075264), countWord = Code(0x80075270);
        if (aboardWord >> 16 != 0x2402 || footWord >> 16 != 0x2402 || countWord >> 16 != 0x2402)
            throw new InvalidDataException($"Unverified encounter periods: 80075260={aboardWord:x8}, 80075264={footWord:x8}, 80075270={countWord:x8}.");
        AboardPeriod = (int)(aboardWord & 0xffff); FootPeriod = (int)(footWord & 0xffff); EncounterCount = (int)(countWord & 0xffff);
        // 0x800923dc / 0x80072324 / 0x800928f0: the fader starts at 0xf8, loses 4 a frame; the busy flag clears below zero.
        // 0x80072318/0x80072320: the set-up's fader draw mode 8009cca4 = 2 (abr 2: the tile's level is subtracted from the frame).
        Expect("world-map fade", (0x800923dc, 0x240200f8), (0x80072324, 0x24020004), (0x80072318, 0x24020002), (0x80072320, 0xac22cca4), (0x8007232c, 0xac22d3cc));
        FadeTop = 0xf8; FadeStep = 4; FadeBlend = 2;
        FadeFrames = FadeTop / FadeStep + 1;
        // 0x8008a384: the party leader's speed +4a on foot, map units per 30 Hz frame.
        Expect("world-map walking speed", (0x8008a384, 0x24020008));
        FootSpeed = 8;
        // 0x80091ba4..0x80091bb8: camera distance 0x460, pitch -0x260; 0x80072bd8 SetGeomScreen(0x100).
        Expect("world-map camera", (0x80091ba4, 0x3c020046), (0x80091bb0, 0x2402fda0), (0x80072bd8, 0x24040100));
        CameraDistance = 0x460; CameraPitch = 0x260; Projection = 0x100;
        // 0x80084d38..0x80084d44: the landmark collision search (0x80084d00, called at 0x800955f4) tests only placements
        // whose instance flags (+4, copied from placement +2 at 0x80084698) have bit 0 set.
        Expect("landmark collision gate", (0x80084d38, 0x96220004), (0x80084d40, 0x30420001), (0x800955f4, 0x0c021340));
        LandmarkCollisionFlag = 1;
        Expect("landmark instance init and draw", (0x800847a8, 0x26310054), (0x800847f0, 0x24020001), (0x800849bc, 0x84e20000), (0x800849c4, 0x144000bc));
        uint hide = Code(0x800847f4);
        if (hide >> 16 != 0xa462 || (hide & 0xffff) % 0x54 != 0) throw new InvalidDataException($"Unverified landmark hiding: 800847f4 holds {hide:x8}, not sh $v0, n*0x54($v1).");
        HiddenPlacement = (int)(hide & 0xffff) / 0x54;
        // The map runs native routines, not scripts: the mode table and the task list are code addresses of this program.
        bool Code_(uint address) => address >= ProgramBase && address < ProgramBase + program.Length && (address & 3) == 0;
        for (int mode = 0; mode < Modes.Length; mode++)
        {
            Modes[mode] = ((uint)Word(0x8009a058 + mode * 12), (uint)Word(0x8009a05c + mode * 12), (uint)Word(0x8009a060 + mode * 12));
            if (!Code_(Modes[mode].Init) || !Code_(Modes[mode].Update) || !Code_(Modes[mode].Free)) throw new InvalidDataException($"World-map mode {mode} (0x8009a058) names a routine outside the program.");
            if (mode < 8 && Modes[mode] != (0x80071cdc, 0x80072238, 0x8007299c)) throw new InvalidDataException($"World-map mode {mode} is not the playable map (0x80071cdc / 0x80072238 / 0x8007299c).");
        }
        var tasks = new System.Collections.Generic.List<(uint, uint)>();
        for (int task = 0; ; task++)
        {
            uint init = (uint)Word(0x80099e8c + task * 8), update = (uint)Word(0x80099e90 + task * 8);
            if (init == 0 && update == 0) break;
            if (!Code_(init) || !Code_(update)) throw new InvalidDataException($"World-map task {task} (0x80099e8c) names a routine outside the program.");
            tasks.Add((init, update));
        }
        Tasks = tasks.ToArray();
        if (Tasks.Length != 15 || Tasks[7] != (0x8008e190, 0x8008e76c) || Tasks[12] != (0x80092be4, 0x80092c70)) throw new InvalidDataException("Unverified world-map task list (0x80099e8c): 15 tasks with the Yggdrasil at 7 and the exit prompt at 12.");
        // 80059179 on the map (the main menu's body byte, which the frame loop's L2+R2 test 800714c8..800714d4 also reads): the
        // playable set-up clears it (80072918) and, when the configuration index 8009c610 (80071bf0) is 0, starts emitter 0xe
        // and sets it to 1 (8007291c..80072938). The map menu (800758c0) saves and restores it around the menu (80075920,
        // 80075d28); no other map routine writes it.
        Expect("map body byte", (0x80072910, 0x8c42c610), (0x80072918, 0xa0209179), (0x8007291c, 0x14400007), (0x80072920, 0x2404000e), (0x80072930, 0x24020001),
            (0x80072938, 0xa0229179), (0x800714cc, 0x90429179), (0x800714d4, 0x1440006f), (0x80071bf0, 0x2482ffff), (0x80071bf8, 0xac22c610));
        GearGateConfiguration = 0;
        Minimap = ReadMinimap();
        Yggdrasil = ReadYggdrasil(executable);
        Controls = ReadControls(Yggdrasil.Arctangent);
    }

    private int Offset(long address, int size)
    {
        long offset = address - ProgramBase;
        if (offset < 0 || offset + size > _program.Length) throw new InvalidDataException($"Address {address:x8} lies outside the world-map program.");
        return (int)offset;
    }
    /// <summary>The map loop's pause gate (800716a0..80071704: fader 8009c178, leave 8009d804, loop 8009d554, due battle
    /// 8009d80c, start 0x800 pressed) and the pause 8007634c (play-time word 80059488 kept and put back, voices 80037ee4 /
    /// 80037e8c, the picture 8001fab4(0x88, 0x64), start ends the wait) that <see cref="WorldMapTasks"/> reimplements.</summary>
    /// <summary>80071d20..80071d98, the set-up's party sprites: per slot the id 8006f368 + slot (0xff: none), its bank file id + 2
    /// (80071d3c) and its Gear's, the character record's +0 (8006d940 + id * 0xa4) + 0x13 (80071d6c / 80071d80), each through
    /// 800288ec and the loader 80031bdc into 8009cd34 + 4 * slot and 8009bdf8 + 4 * slot.</summary>
    /// <summary>The program's data directory 0x24 holds the party's map sprite banks; 80071d20..80071d4c loads 800288ec(id + 2)
    /// for every party slot whose id is not 0xff, so the ids 0..11 have a bank: 11, the field guest, draws file 11 (on both discs
    /// a byte copy of file 0).</summary>
    public const int PartySpriteDirectory = 0x24, PartySprites = XenoWorld.FieldGuest + 1;
    /// <summary>The directory 0x24 file of a party slot's character (80071d38: 800288ec(id + 2), the program's numbering two
    /// ahead of the directory's).</summary>
    public static int PartySpriteFile(int identity) => identity is >= 0 and < PartySprites ? identity : throw new ArgumentOutOfRangeException(nameof(identity), identity, "The map loads a sprite bank for party ids 0..11 (0xff: an empty slot).");

    /// <summary>The party tasks' walks to and from the Gears (<see cref="WorldMapLeader"/> phases 0x10..0x12 and 0x28..0x2d,
    /// messages 2 / 6; <see cref="WorldMapGear"/> messages 4 / 7 and phases 0x10..0x12; <see cref="WorldMapGearFollower"/>
    /// messages 2 / 4 / 5): the instruction words those owners reimplement.</summary>
    public void ExpectPartyChains() => Expect("world-map party chains", (0x8008a898, 0xa022bd60), (0x8008a89c, 0x24020010), (0x8008afac, 0x00021840), (0x8008afb8, 0x00031900),
        (0x8008afe4, 0x00021840), (0x8008aff0, 0x00031900), (0x8008a7b4, 0x8e020058), (0x8008a7c4, 0x24420001), (0x8008ae6c, 0xa6030086), (0x8008aeac, 0xa6030106),
        (0x8008aed0, 0x2631cec4), (0x8008b0bc, 0xa020f8e5), (0x8008b0c0, 0xae020058), (0x8008b1f0, 0x24050005), (0x8008b22c, 0x24050005), (0x8008b034, 0x0c022fb2),
        (0x8008c8c4, 0x24020010), (0x8008c8dc, 0xa022f8e5), (0x8008c8e8, 0x8e220058), (0x8008cfd8, 0x24050005), (0x8008d004, 0x24050005), (0x8008d704, 0x24020040),
        (0x8008d728, 0x080235d1), (0x8008da68, 0x24050007), (0x8008d9a8, 0x8c620228), (0x8008db84, 0x24050002), (0x8008dba0, 0xa472fe86));

    public void ExpectPartySprites()
    {
        foreach (var (address, code) in new (long, uint)[]
        {
            (0x80071d28, 0x9030f368), (0x80071d30, 0x1216001c), (0x80071d38, 0x0c00a23b), (0x80071d3c, 0x26040002), (0x80071d6c, 0x9024d940),
            (0x80071d7c, 0x0c00a23b), (0x80071d80, 0x24840013),
        })
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified map party sprites: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
    }

    public void ExpectPause()
    {
        foreach (var (address, code) in new (long, uint)[]
        {
            (0x800716a0, 0x8c42c178), (0x800716b4, 0x8c42d804), (0x800716c8, 0x8c42d554), (0x800716dc, 0x8c42d80c), (0x800716f0, 0x9442bd10), (0x800716f8, 0x30420800),
            (0x80071704, 0x0c01d8d3), (0x80076358, 0x8e319488), (0x800763c4, 0x0c00dfb9), (0x800763dc, 0x24040088), (0x800763e0, 0x0c007ead), (0x800763e4, 0x24050064),
            (0x800764e4, 0x30420800), (0x800764f0, 0x0c00dfa3), (0x80076578, 0xac319488),
        })
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified map pause: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
    }

    /// <summary>The instruction words <see cref="WorldMapPackage.SurfaceHeight"/> reimplements (80093a5c, 80093660, 800935dc):
    /// the corner offsets, the wave shifts, the split bit, the triangle tables and the plane division.</summary>
    public void ExpectSurfaceHeight()
    {
        if (_surfaceVerified) return;
        foreach (var (address, code) in new (long, uint)[]
        {
            (0x80093a94, 0x00178cc2), (0x80093a98, 0x32310007), (0x80093a9c, 0x00119a40), (0x80093acc, 0x00021100), (0x80093ad0, 0x0002a0c3),
            (0x80093b0c, 0x00071d03), (0x80093b04, 0x000210c0), (0x80093b54, 0x82c20004), (0x80093ba4, 0x82c20024), (0x80093be4, 0x82c20028),
            (0x80093c30, 0x30420080), (0x80093c40, 0x8c42b254), (0x80093c54, 0x8c63b25c), (0x80093d00, 0x8c63b244), (0x80093d14, 0x8c63b24c),
            (0x80093dd4, 0x0c012936), (0x80093de0, 0x0c01235f), (0x80093e44, 0x0c024d77), (0x80093e54, 0x00021300),
            (0x80093674, 0x8c63d160), (0x80093724, 0x8c24c184), (0x80093618, 0x0043001a),
        })
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified surface height routine: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
        _surfaceVerified = true;
    }
    private bool _surfaceVerified;

    /// <summary>The instruction words <see cref="WorldMapPackage.GroundHeight"/> reimplements (80093978, 80093740): the split bit,
    /// the corner bytes, the 0x10 edges, the triangle tables, the normal and plane calls and the final shift.</summary>
    public void ExpectGroundHeight()
    {
        if (_groundVerified) return;
        ExpectSurfaceHeight();
        foreach (var (address, code) in new (long, uint)[]
        {
            (0x800939d8, 0x30420080), (0x800939e4, 0xafa00020), (0x800939f4, 0x00021300), (0x800939f8, 0xafa20020), (0x80093a00, 0x80820004), (0x80093a08, 0x00021300),
            (0x80093a1c, 0x0c024dd0), (0x80093a2c, 0x0c024d77), (0x80093a3c, 0x000210c0), (0x800937b4, 0x8c42b254), (0x800937c8, 0x8c63b25c), (0x8009387c, 0x8c63b244),
            (0x80093890, 0x8c63b24c), (0x800937e0, 0x24020010), (0x800937e8, 0x2402fff0), (0x80093804, 0x80820028), (0x8009381c, 0x80820024), (0x80093944, 0x0c012936), (0x80093950, 0x0c01235f),
        })
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified ground height routine: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
        _groundVerified = true;
    }
    private bool _groundVerified;

    /// <summary>A routine's instruction words from <paramref name="start"/> up to <paramref name="end"/> (exclusive) hashed with
    /// SHA-256: a conversion that inlines a routine's constants (with their addresses) checks the whole routine at once.</summary>
    public string Digest(long start, long end)
    {
        var bytes = new byte[end - start];
        for (long address = start; address < end; address += 4) System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan((int)(address - start)), Code(address));
        return System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant()[..16];
    }

    /// <summary>Whether the range lies inside the program file's image (its code and initialised data, not the bss).</summary>
    public bool InImage(long address, int size) { long offset = address - ProgramBase; return offset >= 0 && offset + size <= _program.Length; }

    /// <summary>The emitter routines <see cref="WorldMapEffects"/> reimplements: the table init 80088f64, start 80089160, stop
    /// 800894c8, release 80089514, the spawn 80089748 and the move 80089580 (table words [8009bcc0] / [8009bdf4], the record
    /// offsets, the draws, the kernel calls).</summary>
    public void ExpectEffects()
    {
        if (_effectsVerified) return;
        foreach (var (address, code) in new (long, uint)[]
        {
            (0x80088f70, 0x8c42bcc0), (0x80088fb4, 0x0c00c6f7), (0x80088fc0, 0xac22bdf4), (0x80089180, 0x8c63bcc0), (0x8008918c, 0x9122004f), (0x800891f4, 0x34420080),
            (0x80089208, 0xa482fffa), (0x8008920c, 0xac83ffec), (0x800892a0, 0xacc0fffc), (0x80089318, 0xa482fffc), (0x800894fc, 0x3042007f), (0x80089540, 0x84a20002),
            (0x80089554, 0xa4a00000), (0x80089788, 0x9223004b), (0x800897a0, 0x1040000d), (0x800897c8, 0x26b5ffff), (0x800897d8, 0x8622000e), (0x800897f4, 0x9622000c),
            (0x80089808, 0x8622000a), (0x8008983c, 0x144000f0), (0x8008984c, 0xa4770000), (0x80089858, 0x0c012a4b), (0x80089868, 0x0c01273b), (0x80089884, 0x30420fff),
            (0x80089888, 0x2442f800), (0x800898c0, 0x0c01235f), (0x800898f0, 0x0043001a), (0x80089924, 0x00450018), (0x80089b2c, 0x8e220030), (0x80089b84, 0x0c012ccb),
            (0x80089be0, 0x3442009d), (0x80089bf4, 0x24420001), (0x80089c24, 0xae220000), (0x80089c3c, 0x0c022560), (0x800895a0, 0x00055403), (0x800895e8, 0x01cb7021),
            (0x80089608, 0x94c40038), (0x8008964c, 0x00441021), (0x800896ac, 0x01421024), (0x8008970c, 0x9462000a), (0x80089714, 0x2442ffff),
        })
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified map effect emitters: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
        _effectsVerified = true;
    }
    private bool _effectsVerified;

    /// <summary>The base matrix 8009a180 (identity in the installed program) the angle routine 80097070 starts from and the
    /// object tasks copy.</summary>
    public Xeno.Battling.BattlingMatrix BaseMatrixValue()
    {
        var m = new Xeno.Battling.BattlingMatrix();
        m.M00 = Half(0x8009a180); m.M01 = Half(0x8009a182); m.M02 = Half(0x8009a184);
        m.M10 = Half(0x8009a186); m.M11 = Half(0x8009a188); m.M12 = Half(0x8009a18a);
        m.M20 = Half(0x8009a18c); m.M21 = Half(0x8009a18e); m.M22 = Half(0x8009a190);
        m.Tx = Word(0x8009a194); m.Ty = Word(0x8009a198); m.Tz = Word(0x8009a19c);
        return m;
    }

    /// <summary>80097070 over any matrix into an angle triple: false when its row 2 x and z are both 0 (the routine then
    /// leaves the angles as they were). yaw = ratan2(m20, m22) &amp; 0xfff; the matrix times the base turned by the yaw
    /// (RotMatrixY 8004afec, MulMatrix0 8004920c) gives pitch = ratan2(m12, m11); that times the base turned by the pitch
    /// (RotMatrixX 8004ae4c) gives roll = -ratan2(m10, m11).</summary>
    public bool AnglesOf(in Xeno.Battling.BattlingMatrix matrix, out short pitch, out short yaw, out short roll)
    {
        pitch = yaw = roll = 0;
        if ((matrix.M20 | matrix.M22) == 0) return false;
        var arctangent = Yggdrasil.Arctangent;
        yaw = (short)(arctangent.Atan2(matrix.M20, matrix.M22) & 0xfff);
        var turned = BaseMatrixValue(); Xeno.Battling.BattlingMath.RotMatrixY(yaw, ref turned);
        var product = new Xeno.Battling.BattlingMatrix(); Xeno.Battling.BattlingMath.MulMatrix0(matrix, turned, ref product);
        pitch = (short)arctangent.Atan2(product.M12, product.M11);
        var tilted = BaseMatrixValue(); Xeno.Battling.BattlingMath.RotMatrixX(pitch, ref tilted);
        var rolled = new Xeno.Battling.BattlingMatrix(); Xeno.Battling.BattlingMath.MulMatrix0(product, tilted, ref rolled);
        roll = (short)-arctangent.Atan2(rolled.M10, rolled.M11);
        return true;
    }

    /// <summary>The cylinders (8008bfd4 register into 8009be6c with the count 8009bd04 wrapping at 32; 8008c040 test), the
    /// ship's own radius 0x40 / height 0x20 and lift 0x18000 (8008f0bc..8008f0cc, 8008f42c), and 8008e078 (the moving objects'
    /// exits: hit byte 8009d738, owner 8009bd60 against slots 0xf and 0x10, their records 8009b6c4 / 8009b6d4 into 8009d7d8
    /// and names 8009b6d0 / 8009b6e0 into 8009bd24).</summary>
    public void ExpectCylinders()
    {
        foreach (var (address, code) in ObjectExitWords)
            if (Code(address) != code) throw new System.IO.InvalidDataException($"Unverified cylinders / object exits: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
    }
    private static readonly (long, uint)[] ObjectExitWords = [
        (0x8008e07c, 0x9042d738), (0x8008e088, 0x2402000f), (0x8008e09c, 0x24020010), (0x8008e0b4, 0x9463b6d0), (0x8008e0bc, 0x2442b6c4), (0x8008e0cc, 0x9463b6e0),
        (0x8008e0d4, 0x2442b6d4), (0x8008e0dc, 0xac22d7d8), (0x8008e0e4, 0xa423bd24), (0x8008bfdc, 0x2463be6c), (0x8008bfe4, 0x8508bd04), (0x8008c01c, 0x3108001f),
        (0x8008c028, 0xac470010), (0x8008c02c, 0xa4460014), (0x8008c084, 0x8442bd04), (0x8008c08c, 0x2631be6c), (0x8008c0b0, 0x0064102a), (0x8008c0e8, 0x0062182a),
        (0x8008c120, 0x0c024d4d), (0x8008c148, 0x0c012313), (0x8008c15c, 0x0083102a), (0x8008c168, 0x24620010), (0x8008c16c, 0x0082102a), (0x8008f0c8, 0x24050040),
        (0x8008f0cc, 0x24060020), (0x8008f42c, 0x24050040), (0x8008f430, 0x24060020), (0x8008f0bc, 0x3c030001), (0x8008f0c0, 0x34638000),
    ];

    public short Half(long address) => BinaryPrimitives.ReadInt16LittleEndian(_program.AsSpan(Offset(address, 2)));
    public int Word(long address) => BinaryPrimitives.ReadInt32LittleEndian(_program.AsSpan(Offset(address, 4)));
    public uint Code(long address) => BinaryPrimitives.ReadUInt32LittleEndian(_program.AsSpan(Offset(address, 4)));
    private int[] Halves(long address, int count) { var values = new int[count]; for (int index = 0; index < count; index++) values[index] = Half(address + index * 2); return values; }
    /// <summary>The 16-bit immediate of the instruction at the address when its opcode matches (addiu by default).</summary>
    private int? Immediate(long address, uint opcode = 9) { uint code = Code(address); return code >> 26 == opcode ? (int)(code & 0xffff) : null; }

    private void Expect(string what, params (long Address, uint Code)[] words)
    {
        foreach (var (address, code) in words)
            if (Code(address) != code) throw new InvalidDataException($"Unverified {what}: {address:x8} holds {Code(address):x8}, expected {code:x8}.");
    }
    private void ExpectImmediates(string what, uint opcode, params (long Address, int Value)[] values)
    {
        foreach (var (address, value) in values)
            if (Immediate(address, opcode) != value) throw new InvalidDataException($"Unverified {what}: {address:x8} holds {Code(address):x8}, expected immediate {value:x}.");
    }

    private WorldMapMinimapRules ReadMinimap()
    {
        // 80073e30 builds the background POLY_FT4: screen (0xd0,0x78)..(0x137,0xd7), uv (0,0x80)..(0x7f,0xff), grey 0x80, 4-bit
        // page (0x380,0x100) with abr 0, clut (0x100,0x1fe). 80073fd4: eight POLY_G3 of the radar (code 0x30) red (0xff,0x40,
        // 0x40) after a DR_TPAGE abr 1 (80073fa8); 80074040: 64 TILEs 2x2 (code 0x60), colour (0x80,0x80,0x10). 800740b8: the
        // radar shape 8009a340 at map x/315 + 0x30, z/341 + 0x78; points are bits of the field variable pair 254/255: bit 24
        // the saved Yggdrasil, 25 the drifting object, 26 the Thames at x/315 + 0xcf, z/341 + 0x77, others table 8009b6f4.
        ExpectImmediates("minimap background", 9, (0x80073e50, 0xd0), (0x80073e5c, 0x78), (0x80073e60, 0x137), (0x80073e74, 0xd7), (0x80073e88, 0x80), (0x80073e9c, 0x7f), (0x80073eb0, 0xff), (0x80073e3c, 0x380), (0x80073f30, 0x100), (0x80073f44, 0x1fe));
        ExpectImmediates("minimap radar and points", 9, (0x80073fe4, 0x30), (0x80073fe8, 0xff), (0x80073fec, 0x40), (0x80073fac, 1), (0x80074048, 0x60), (0x8007404c, 0x80), (0x80074050, 0x10), (0x80074054, 2));
        Expect("minimap placement", (0x8007414c, 0x3c02d00d), (0x80074154, 0x344200d1), (0x80074160, 0x3c06300c), (0x8007416c, 0x34c60301), (0x80072bc8, 0x24020100));
        ExpectImmediates("minimap placement", 9, (0x80074190, 0x30), (0x800741b4, 0x78), (0x800743b0, 0xcf), (0x800743dc, 0x77), (0x80074488, 0xd0), (0x80074498, 0x78), (0x800740cc, 0xa340), (0x800742dc, 0xb6f4));
        var shape = Halves(0x8009a340, 48); var triangles = new (int X, int Z)[4][];
        for (int triangle = 0; triangle < 4; triangle++)
        {
            triangles[triangle] = new (int, int)[3];
            for (int corner = 0; corner < 3; corner++) triangles[triangle][corner] = (shape[triangle * 12 + corner * 4], shape[triangle * 12 + corner * 4 + 1]);
        }
        var points = new (int X, int Y)[32];
        for (int index = 0; index < 32; index++) points[index] = (Half(0x8009b6f4 + index * 4), Half(0x8009b6f6 + index * 4));
        return new((0xd0, 0x78, 0x137 - 0xd0 + 1, 0xd7 - 0x78 + 1), 0x1e, (0x1fe << 6) | (0x100 >> 4), (0, 0x80, 0x80, 0x80), 0x80,
            triangles, (0xd0, 0x78), (315, 341), (0xff, 0x40, 0x40),
            254, (0xd0, 0x78), (0xcf, 0x77), new Dictionary<int, string> { [24] = "yggdrasil", [25] = "drift", [26] = "thames" }, points, 2, (0x80, 0x80, 0x10));
    }

    private WorldMapYggdrasilRules ReadYggdrasil(byte[] executable)
    {
        // Yggdrasil task (init 8008e190, update 8008e76c): speed +4a by type through 800709f8 (none, 0xc at 8008e23c, 0x20 at
        // 8008e244); arrival mode 3 (8008e4bc) starts state 0x28 over the waypoints of 8009b1ac; state 0x29 steps until within
        // 5 units (8008bef8/8008bf58); the heading turns 0x10 a frame (8008fe0c); state 0x2a waits 0x40 then names field 0x50
        // entry 1 (8008fef8..8008ff38).
        Expect("Yggdrasil departure", (0x8008e4c0, 0x24020028), (0x8008fcc8, 0x8422b1ac), (0x8008fcec, 0x8422b1b0), (0x8008fd44, 0x24020004), (0x8008fd58, 0x24030040),
            (0x8008fef8, 0x24020050), (0x8008ff0c, 0x24020001), (0x8008fe0c, 0x2442fff0), (0x8008fe1c, 0x24420010), (0x8008fdc0, 0x28420801), (0x8008fdec, 0x28420011),
            (0x8008bef8, 0x28420005), (0x8008bf58, 0x28420005), (0x8008e240, 0x2402000c), (0x8008e244, 0x24020020));
        var speeds = new int?[5];
        for (int type = 0; type < 5; type++)
            speeds[type] = Code(0x800709f8 + type * 4) switch
            {
                0x8008e234 => null, 0x8008e23c => 0xc, 0x8008e244 => 0x20,
                var target => throw new InvalidDataException($"Yggdrasil type {type} jumps to {target:x8} (800709f8), which sets no established speed."),
            };
        var waypoints = new (int X, int Z)[4];
        for (int index = 0; index < 4; index++) waypoints[index] = (Half(0x8009b1ac + index * 8), Half(0x8009b1b0 + index * 8));
        // The kernel ratan2 octant (8004b32c reads 80057030, 1025 halfwords) that 800941c4 aims with.
        var arctangent = BattlingArctangent.FromExecutable(executable);
        return new()
        {
            Speeds = speeds, Arrive = 5, Turn = 0x10, Arctangent = arctangent, Octant = arctangent.Octant,
            Departures = new() { [3] = new(waypoints, 0x40, 0x50, 1) },
        };
    }

    private WorldMapControlRules ReadControls(BattlingArctangent arctangent)
    {
        // Player control of the Yggdrasil (task 7 state 3, 8008ee78) and the map Gear (task 4 state 1, 8008c95c); see
        // WorldMapControlRules for each value's consumer.
        Expect("world-map player control", (0x8008efcc, 0x28420081), (0x8008efec, 0x2442ff80), (0x8008effc, 0x24420080), (0x8008eec8, 0x3c060006), (0x8008eed0, 0x34c68000),
            (0x8008e15c, 0x26100100), (0x8008e160, 0x2a021000), (0x8008e110, 0x24140002), (0x8008f8d8, 0x2442f800), (0x8008f0bc, 0x3c030001), (0x8008f0c0, 0x34638000),
            (0x8008e2dc, 0x3c03fffc), (0x8008f23c, 0x24030003), (0x8008f260, 0x24020004), (0x8008f268, 0x24020028), (0x8008f668, 0x24030003), (0x8008f414, 0x3c100001), (0x8008f424, 0x36108000),
            (0x8008f63c, 0x36640090), (0x8008f64c, 0x36640090), (0x8008f658, 0x0c024fc6), (0x8008f4a0, 0x0c01d4a3), (0x8008c57c, 0x2403000c), (0x8008d1c4, 0x21840), (0x8008d1d0, 0x31940), (0x8008d340, 0x24020002), (0x8008f9a4, 0x30423fff));
        var ship = Directions(0x80070bb4, 0x80090ee0); var gear = Directions(0x80070b84, 0x80090d34);
        for (int index = 0; index < 12; index++) if (ship[index] != gear[index]) throw new InvalidDataException($"The Gear (80070b84) and Yggdrasil (80070bb4) pad tables differ at direction {index + 1}.");
        // The player task's on-foot pad read 80090a84 (table 80070b54) turns the same way.
        var foot = Directions(0x80070b54, 0x80090b50);
        for (int index = 0; index < 12; index++) if (foot[index] != gear[index]) throw new InvalidDataException($"The on-foot (80070b54) and Gear (80070b84) pad tables differ at direction {index + 1}.");
        // Party Gears (tasks 5 and 6, update 8008d678) stand 0xf and 0x1f records behind the leader's 32-record trail cursor.
        Expect("world-map party Gears", (0x8008d438, 0x2403000f), (0x8008ddb4, 0x2403001f), (0x8008dbe8, 0x21840), (0x8008dbf4, 0x31940), (0x8008dc20, 0x21840), (0x8008dc2c, 0x31940), (0x8008d2f4, 0x2406001f));
        // The parked hull's height and cylinder (8008eb30..8008eb58), the Gear's cylinder test and its table (8008cb28..8008cb80,
        // 8008cc24..8008cc40), the re-board (Gear 8008c9cc / 8008cd04..8008cf2c, party Gears 8008d6e0 / 8008d8ec..8008d994, the
        // ship's message 4 8008e7ac..8008e8a0 and its rise 8008f6ec..8008f728).
        Expect("world-map re-board", (0x8008eb48, 0x24060040), (0x8008eb4c, 0x24070400), (0x8008eb50, 0x2442f000), (0x8008eb54, 0x0c022ff5), (0x8008cb2c, 0x24050018), (0x8008cb30, 0x24060030),
            (0x8008cc30, 0x24050018), (0x8008cc40, 0x24060030), (0x8008cb4c, 0x24020007), (0x8008cb68, 0x24c60003), (0x8008cb78, 0x9422b180), (0x8008c9cc, 0x24020008), (0x8008d07c, 0x96220020),
            (0x8008ce38, 0x0c025071), (0x8008d8f8, 0x0c025071), (0x8008e7ac, 0x24020004), (0x8008e7c8, 0x24420001), (0x8008e81c, 0x34424000), (0x8008e820, 0x30501fff), (0x8008e888, 0x3c050001),
            (0x8008e88c, 0x34a58000), (0x8008e874, 0xa6420020), (0x8008e87c, 0xac34be10), (0x8008f6f4, 0x24420800), (0x8008f704, 0x24020003), (0x8008f708, 0xae43002c), (0x8008ea94, 0xa420bd04));
        Expect("world-map party members on foot", (0x8008b3b4, 0x2402000f), (0x8008b3b8, 0xae020058), (0x8008bc38, 0x2402001e), (0x8008bc3c, 0xae020058), (0x8008b738, 0x8e220058));
        var moves = new bool[6];
        for (int index = 0; index < 6; index++) moves[index] = Half(0x8009b180 + index * 2) != 0;
        return new()
        {
            Directions = ship, ShipTurn = 0x80, DisembarkDistance = 0x68000, DisembarkStep = 0x100, DisembarkMover = 2, Descent = 0x800, DrivingLift = 0x18000, ArrivalLift = -0x40000,
            ShipTerrain = 3, SeaSpray = 0x28, GearSpeed = 0xc, GearWalkOut = 0x60, Arrive = 5, Arctangent = arctangent, FollowerSpacing = [0xf, 0x1f], WalkerSpacing = [0xf, 0x1e], WalkerSpeed = 8, LeaderSpeed = 8, MemberWalkOut = 0x30, Trail = 32,
            ParkedLift = -0x1000, ShipRadius = 0x40, ShipHeight = 0x400, GearRadius = 0x18, GearHeight = 0x30, CylinderMoves = moves, BoardLift = 0x18000, Rise = 0x800,
        };
    }

    /// <summary>The pad's direction nibble jump table: each target loads the camera heading and either stores it (sw, 0) or
    /// adds the immediate of the addiu at target + 0xc; <paramref name="keep"/> keeps the heading (null).</summary>
    private int?[] Directions(long table, uint keep)
    {
        var values = new int?[12];
        for (int index = 0; index < 12; index++)
        {
            uint target = Code(table + index * 4);
            if (target == keep) continue;
            if (Code(target) >> 16 != 0x3c02 || Code(target + 4) >> 16 != 0x9442) throw new InvalidDataException($"Pad direction {index + 1} of {table:x8} jumps to {target:x8}, which does not load the camera heading.");
            uint last = Code(target + 0xc);
            values[index] = (last >> 26) switch { 9 => (short)(last & 0xffff), 0x29 => 0, _ => throw new InvalidDataException($"Pad direction {index + 1} of {table:x8}: {target + 0xc:x8} holds {last:x8}, neither addiu nor sh.") };
        }
        return values;
    }

    /// <summary>The party members' tasks 2 and 3 (inits 8008b2bc / 8008bb40, update 8008b644): walking speed +0x4a = 8
    /// (8008b3ac), emitter group task + 0x2e (8008b7c0, 8008b7ec, 8008b85c; stop 8008b870), message 1's target +6 (8008b93c),
    /// the party Gears' group task + 0x28 (8008d820, 8008d84c; stop 8008d8ac) and message 8's vanish (8008da7c..8008db54: id 7
    /// skips it, group task + 1 started 8008dad0, countdowns 8 and 0x10, pose 3 8008db40); the in-Gear byte of a present slot
    /// in travel modes 4..7 (8008b460); the re-board's on-foot branch (8008cd5c message 1, 8008cd80 the target, 8008cd7c
    /// message 8); the leader's on-foot cylinder test (8008a9e0 radius 0x10, 8008a9e4 height 0x20) and its list reset
    /// 8008ab60.</summary>
    /// <summary>The player task on foot (8008a2c8 / 8008a72c): speed +0x4a = 8 (8008a384 / 8008a394), the mover 80095414 and
    /// its retry (8008a958 / 8008a9ac), the cylinder tests of the destination and of its own place (8008a9f8 / 8008ab04) and the
    /// table 8009b180 (8008aa40); circle at the Yggdrasil's cylinder (owner 7, 8008a87c) starts phase 8 (8008a888); the
    /// re-board's messages (8008ac1c / 8008ac34 / 8008ad04: 80097770), the aim 8008ad48, the walk 8008ad9c and the report
    /// (8008ae18, message 4 at 8008ae1c); phase 0x2a's +0x58 (8008b0c0); the Gear tasks' ended init (8008c400 / 8008c404:
    /// j 8008c44c with 3, which stores +0x24 = 1 and the place 0 at 8008c450..8008c460).</summary>
    public void ExpectLeader() => Expect("world-map player task on foot", (0x8008a384, 0x24020008), (0x8008a394, 0xa602004a), (0x8008a958, 0x0c025505), (0x8008a9ac, 0x0c025505),
        (0x8008a9f8, 0x0c023010), (0x8008ab04, 0x0c023010), (0x8008aa40, 0x9422b180), (0x8008a87c, 0x24020007), (0x8008a888, 0x24020008), (0x8008ac1c, 0x0c025ddc), (0x8008ac34, 0x0c025ddc),
        (0x8008ad04, 0x0c025ddc), (0x8008ae18, 0x0c025ddc), (0x8008ae1c, 0x24050004), (0x8008ad48, 0x0c025071), (0x8008ad9c, 0x0c022fb2), (0x8008b0c0, 0xae020058),
        (0x8008c400, 0x08023113), (0x8008c404, 0x24120003), (0x8008c450, 0xa6020024), (0x8008c460, 0xae000028));

    public void ExpectPartyMembers() => Expect("world-map party members", (0x8008b3ac, 0x24020008), (0x8008b7c0, 0x2644002e), (0x8008b7ec, 0x2644002e), (0x8008b85c, 0x2644002e),
        (0x8008b870, 0x0c022532), (0x8008b6c4, 0xa6200004), (0x8008b8bc, 0x26240028), (0x8008b93c, 0x86240006), (0x8008d820, 0x26440028), (0x8008d84c, 0x26440028), (0x8008d8ac, 0x0c022532),
        (0x8008da88, 0x24020007), (0x8008da90, 0x26440001), (0x8008dad0, 0x0c022458), (0x8008dadc, 0x24030008), (0x8008db10, 0x24030010), (0x8008db40, 0x0c009176), (0x8008b460, 0x3c038007),
        (0x8008cd5c, 0x0c025ddc), (0x8008cd7c, 0x0c025ddc), (0x8008cd80, 0xa4620106), (0x8008a9e0, 0x24050010), (0x8008a9e4, 0x24060020), (0x8008ab60, 0xa420bd04),
        (0x8008b6dc, 0x24020028), (0x8008b6b4, 0x24020030), (0x8008b9d4, 0x00021840), (0x8008b9e0, 0x00031900), (0x8008ba0c, 0x00021840), (0x8008ba18, 0x00031900),
        (0x8008ba48, 0x24020040), (0x8008ba54, 0xa020f8e4), (0x8008ba78, 0x24a500a8), (0x8008bae4, 0x24040001), (0x8008baec, 0x24050006));

    /// <summary>800715dc..80071680: L2+R2 seats a slot when its character record's +0 (8006d940 + id * 0xa4, 80071600) is not
    /// 0xff. An empty slot's id 0xff reads 8006d940 + 0xff * 0xa4 = 80077c9c, a byte of this program; true when it is not 0xff
    /// (the empty slot is seated: its in-Gear byte becomes 1).</summary>
    public bool VacantSlotSeated
    {
        get
        {
            Expect("vacant slot seating", (0x80071600, 0x9022d940), (0x800715e4, 0x00021880));
            return (Code(0x8006d940 + 0xff * 0xa4) & 0xff) != 0xff;
        }
    }

    /// <summary>The landmark instance init 80084580..800847c4 as <see cref="WorldMapCutscene.PlaceInstances"/> reads it: the
    /// placement words copied to the instance (z negated) and the angles turned into its matrix.</summary>
    public void ExpectInstanceInit() => Expect("landmark instance init", (0x80084688, 0xa4600000), (0x80084694, 0xa4620002), (0x800846a0, 0xa4620004), (0x800846ac, 0xac620008), (0x800846b8, 0xac62000c),
        (0x800846c4, 0x00021023), (0x800846c8, 0xac620010), (0x800846d4, 0xa4620018), (0x800846e0, 0xa462001a), (0x800846ec, 0x0c012a4b), (0x800846f0, 0xa462001c), (0x800847c4, 0xaca00050));

    /// <summary>800758c0's resume words: +0x1836 = 1 (800758c8..800758e8), +0x231c = (8009bd3a + 0x2000) &amp; 0x3fff
    /// (800758d4..800758f8); 80075d20 clears +0x1836.</summary>
    public void ExpectMenuWords() => Expect("map menu resume words", (0x800758cc, 0x2442ee6a), (0x800758dc, 0x24040001), (0x800758e8, 0xa4440000), (0x800758d8, 0x9463bd3a),
        (0x800758ec, 0x24632000), (0x800758f0, 0x30633fff), (0x800758f8, 0xa423f950), (0x80075d20, 0xa420ee6a));

    /// <summary>0x80071b9c for arrival modes below 8.</summary>
    public int Configuration(int progress) { int index = 0; foreach (int threshold in ProgressThresholds) if (progress >= threshold) index++; return index; }

    /// <summary>0x80071b9c: the map record an arrival loads. A mode below 8 takes the configuration of the story progress;
    /// a mode of 8 or more (a cutscene) its own record, index mode + 1 (0x8009b58c + mode*8).</summary>
    public int MapRecord(int mode, int progress)
    {
        mode &= 0x7fff;
        if (mode < 8) return Configuration(progress);
        if (mode >= Modes.Length) throw new ArgumentOutOfRangeException(nameof(mode), mode, "The mode table 0x8009a058 has 19 modes.");
        return mode + 1;
    }

    /// <summary>The disc files of a map record (a configuration 0..8 or a cutscene record): directory 0x24 entry base + n - 2
    /// is map file b+n.</summary>
    public int FileIndex(XenoDisc disc, int configuration, int number)
    {
        if ((uint)configuration >= (uint)MapRecords.Length) throw new ArgumentOutOfRangeException(nameof(configuration), configuration, "The world-map program has twenty map records (0x8009b584).");
        return disc.Directories[DataDirectory] + MapRecords[configuration].Base + number - 2;
    }
}
