// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Disc;

/// <summary>One bone of a rig: the model block it draws (-1 none), its parent (-1 root) and its base pose (source units).</summary>
public readonly record struct RigBone(int Model, int Parent, short RotationX, short RotationY, short RotationZ, short X, short Y, short Z);

/// <summary>One bone pose sample: rotation (x, y, z; 4096 = one turn) and translation (source units) per bone.</summary>
public sealed record RigPoseSample(int[,] Rotations, int[,] Translations);

/// <summary>One mecha program instruction: opcode (low byte), argument (high byte), operand bytes and program offset.</summary>
public readonly record struct RigInstruction(int Offset, int Opcode, int Argument, byte[] Operands);

/// <summary>
/// The one rig decoder's result (field rigs, party Gear battle banks, enemy Gears): geometry and textures through the one
/// model decoder, bones (links + base pose), configuration, and the animation resource: part 0 the poses (decoded here,
/// with their delta tracks and root motion), then one mecha program per animation (split into instructions here; run by
/// the Gear action interpreter).
/// </summary>
public sealed class GearRigData
{
    public required int Resource { get; init; }
    public required PsxVram Vram { get; init; }
    public required VramPictureSet Textures { get; init; }
    public required MeshModel Geometry { get; init; }
    public required RigBone[] Bones { get; init; }
    /// <summary>Config s16 at +8 / 4096.</summary>
    public required double Scale { get; init; }
    /// <summary>The configuration record (model part 3, entry 0) the Gear setup reads (800a8d80, 801e75c4).</summary>
    public byte[] Configuration { get; init; } = [];
    /// <summary>Config flag 4 clear: textures and pages move to (576,256) / CLUT row 252.</summary>
    public required bool Relocated { get; init; }
    public required int DefaultPose { get; init; }
    /// <summary>The animation resource's parts (programs from part 1 of its second-to-last part), for the Gear program interpreter.</summary>
    public required byte[][] Animation { get; init; }
    /// <summary>Config +10 bit 7.</summary>
    public required bool DefaultPoseDynamic { get; init; }
    /// <summary>The model resource's parts (0 textures, 1 model blocks, 2 bone links, 3 configuration).</summary>
    public required byte[][] ModelParts { get; init; }
    /// <summary>Pose records (animation part 0), empty slots kept.</summary>
    public byte[][] Poses => Animation[0].Length == 0 ? [] : ResourceContainer.Split(Animation[0]);
    /// <summary>Program of animation n (animation part n+1); empty when the slot is null.</summary>
    public byte[][] Programs => Animation[1..];
    /// <summary>The bytes the program table's end entry points at. The table holds count + 1 offsets after the pose entry's;
    /// the last is the container's end (in every field rig), where the resource's next part follows in the loaded file.
    /// A program start names it for animation = count (801e35d0 reads the table entry unchecked: field 2's rig 29 after
    /// its event). Null when the table has no such end entry.</summary>
    public byte[]? TableEnd { get; init; }

    /// <summary>800aa934 / 801e35d0's table read: animation n's program, the table end's bytes for n = count, null for an
    /// empty slot or past the end.</summary>
    public byte[]? Program(int animation)
    {
        var programs = Programs;
        if ((uint)animation < (uint)programs.Length) return programs[animation].Length > 0 ? programs[animation] : null;
        return animation == programs.Length ? TableEnd : null;
    }

    private static ushort U16(byte[] data, int at) => at >= 0 && at + 2 <= data.Length ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at)) : throw new InvalidDataException($"Gear pose read at 0x{at:x} is outside its {data.Length} bytes.");
    internal static short S16(byte[] data, int at) => (short)U16(data, at);

    /// <summary>The base pose: pose 0, which must be complete and uncompressed (encoding 1, flags 0).</summary>
    public RigPoseSample BasePose()
    {
        if (Poses.Length == 0) throw new InvalidDataException("Gear has no poses.");
        var pose = Poses[0];
        if (U16(pose, 6) != 1 || (U16(pose, 4) & 3) != 0) throw new InvalidDataException("Gear base pose requires a complete uncompressed pose.");
        return Pose(pose, new RigPoseSample(new int[Bones.Length, 3], new int[Bones.Length, 3])).Sample;
    }

    /// <summary>A pose record's first sample over <paramref name="from"/>: header u16 duration +2, flags +4 (bit 0 keeps rotations,
    /// bit 1 translations), encoding +6, rotation and translation bone counts +12/+14; samples from +24 (after the track
    /// descriptors for encoding 0).</summary>
    public (RigPoseSample Sample, int Cursor) Pose(byte[] data, RigPoseSample from)
    {
        var rotations = (int[,])from.Rotations.Clone(); var translations = (int[,])from.Translations.Clone();
        int flags = U16(data, 4), encoding = U16(data, 6), nr = U16(data, 12), nt = U16(data, 14);
        int cursor = encoding == 0 ? 24 + (nr + 1) * 6 : 24;
        for (int bone = 0; bone < rotations.GetLength(0); bone++)
        {
            if ((flags & 1) == 0 && bone < nr) { for (int axis = 0; axis < 3; axis++) rotations[bone, axis] = S16(data, cursor + axis * 2); cursor += 6; }
            if ((flags & 2) == 0 && bone < nt) { for (int axis = 0; axis < 3; axis++) translations[bone, axis] = S16(data, cursor + axis * 2); cursor += 6; }
        }
        return (new(rotations, translations), cursor);
    }

    /// <summary>
    /// Every sample of a pose record (encoding 0 carries per-bone delta tracks: s16 rotation offset, s16 translation offset,
    /// u8 modes; mode low nibble 0 absolute s16, 1 s8 delta with -128 escaping to an absolute s16; bits 4..6 skip an axis).
    /// US battle overlay 0x800a08cc..0934 assigns absolute values.
    /// </summary>
    public List<RigPoseSample> Keyframes(byte[] data, RigPoseSample from, bool loop)
    {
        int duration = U16(data, 2), encoding = U16(data, 6);
        var (first, payload) = Pose(data, from);
        var samples = new List<RigPoseSample> { first };
        if (encoding != 0) return samples;
        int nr = U16(data, 12), bones = first.Rotations.GetLength(0);
        var tracks = new List<(int Bone, int Kind, int Cursor, int Mode)>();
        for (int bone = 0; bone < Math.Min(bones, nr); bone++)
        {
            int at = 24 + (bone + 1) * 6;
            int rotation = S16(data, at), translation = S16(data, at + 2), rotationMode = data[at + 4], translationMode = data[at + 5];
            foreach (var (kind, offset, mode) in new[] { (0, rotation, rotationMode), (1, translation, translationMode) })
            {
                if (offset < 0) continue;
                if ((mode & 15) is not (0 or 1)) throw new InvalidDataException($"Gear animation channel mode {mode & 15} (bone {bone}, {(kind == 0 ? "rotation" : "translation")}) is not decoded.");
                tracks.Add((bone, kind, payload + offset, mode));
            }
        }
        var r = (int[,])first.Rotations.Clone(); var p = (int[,])first.Translations.Clone();
        for (int tick = 0; tick < Math.Max(1, loop ? duration : duration - 1); tick++)
        {
            for (int index = 0; index < tracks.Count; index++)
            {
                var (bone, kind, cursor, mode) = tracks[index];
                var values = kind == 0 ? r : p;
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((mode & (16 << axis)) != 0) continue;
                    bool absolute = (mode & 15) == 0; int value;
                    if (absolute) { value = S16(data, cursor); cursor += 2; }
                    else
                    {
                        if (cursor >= data.Length) throw new InvalidDataException("Gear animation track runs past its pose.");
                        value = (sbyte)data[cursor++];
                        if (value == -128) { value = S16(data, cursor); cursor += 2; absolute = true; }
                    }
                    values[bone, axis] = (absolute ? value : values[bone, axis] + value);
                }
                tracks[index] = (bone, kind, cursor, mode);
            }
            samples.Add(new((int[,])r.Clone(), (int[,])p.Clone()));
        }
        return samples;
    }

    /// <summary>
    /// The root's delta stream (first descriptor of an encoding-0 pose, mode 2): per sample (x, y, z) source units before the
    /// Gear scale; null when the pose has no root translation stream.
    /// </summary>
    public List<(short X, short Y, short Z)>? RootMotion(byte[] data, bool loop)
    {
        if (data.Length < 24) throw new InvalidDataException("Truncated Gear root-motion header.");
        int duration = U16(data, 2), flags = U16(data, 4), encoding = U16(data, 6);
        if (encoding != 0) return null;
        int rotation = S16(data, 24), offset = S16(data, 26), mode = data[29];
        if (rotation >= 0) throw new InvalidDataException("A Gear root rotation stream is not decoded.");
        if (offset < 0) return null;
        if ((mode & 15) != 2) throw new InvalidDataException($"Gear root translation stream mode {mode & 15} is not decoded.");
        int nr = U16(data, 12), nt = U16(data, 14);
        int cursor = 24 + (nr + 1) * 6 + ((flags & 1) != 0 ? 0 : nr * 6) + ((flags & 2) != 0 ? 0 : nt * 6) + offset;
        var deltas = new List<(short, short, short)>();
        for (int sample = 0; sample < Math.Max(1, loop ? duration : duration - 1); sample++)
        {
            var point = new short[3];
            for (int axis = 0; axis < 3; axis++) if ((mode & (16 << axis)) == 0) { point[axis] = S16(data, cursor); cursor += 2; }
            deltas.Add((point[0], point[1], point[2]));
        }
        return deltas;
    }

    /// <summary>Operand bytes per field mecha opcode (handler table 801dc040; operands after the u16 opcode/argument word).</summary>
    public static readonly IReadOnlyDictionary<int, int> OperandBytes = new Dictionary<int, int>
    {
        [0x00] = 0, [0x01] = 2, [0x08] = 0, [0x09] = 0, [0x0a] = 0, [0x0c] = 0, [0x10] = 0, [0x11] = 2, [0x13] = 4, [0x19] = 0, [0x1d] = 18,
        [0x1e] = 0, [0x21] = 0, [0x23] = 2, [0x32] = 2, [0x37] = 2, [0x41] = 6, [0x48] = 0, [0x4b] = 6, [0x4c] = 6, [0x4d] = 6, [0x62] = 8,
    };

    /// <summary>Splits a program into instructions up to its first 00 (end); an opcode without a known operand size stops with its offset.</summary>
    public static List<RigInstruction> Disassemble(byte[] program)
    {
        var result = new List<RigInstruction>(); int pc = 0;
        while (pc + 2 <= program.Length)
        {
            int op = program[pc], argument = program[pc + 1];
            if (!OperandBytes.TryGetValue(op, out int size)) throw new InvalidDataException($"Gear program opcode 0x{op:x2} at 0x{pc:x} has no known operand size.");
            if (pc + 2 + size > program.Length) throw new InvalidDataException($"Gear program opcode 0x{op:x2} at 0x{pc:x} runs past the program.");
            result.Add(new(pc, op, argument, program[(pc + 2)..(pc + 2 + size)]));
            pc += 2 + size;
            if (op == 0) break;
        }
        return result;
    }
}

/// <summary>
/// A Gear/3D rig from the disc: directory 4 file 0x6bb+2r (model resource: textures, model, bone links, config) and
/// 0x6ba+2r (animation resource), file numbers counted from 2 as the disc's tables are. Geometry goes through the one
/// field-model decoder and mesh builder; the textures through the one model-texture loader.
/// </summary>
public static class GearRigSource
{
    public const int ModelFile = 0x6bb - 2, AnimationFile = 0x6ba - 2;
    /// <summary>Rig pairs run from file 0x6ba up to the special sprite resources at 0x77a: 96 rig numbers.</summary>
    public const int Count = (0x77a - 0x6ba) / 2;

    public static GearRigData Load(XenoDisc disc, int resource) =>
        Load(resource, disc.DirectoryFile(XenoDisc.FileTableDirectory, ModelFile + resource * 2), disc.DirectoryFile(XenoDisc.FileTableDirectory, AnimationFile + resource * 2));

    public static GearRigData Load(int resource, byte[] modelResource, byte[] animationResource)
    {
        var model = ResourceContainer.Split(modelResource); var animation = ResourceContainer.Split(animationResource);
        if (model.Length < 4) throw new InvalidDataException($"Rig {resource} model resource has {model.Length} parts; four expected.");
        var config = ResourceContainer.Split(model[3])[0];
        if (config.Length < 14) throw new InvalidDataException($"Rig {resource} config is {config.Length} bytes.");
        bool relocate = (BinaryPrimitives.ReadUInt16LittleEndian(config.AsSpan(12)) & 4) == 0;
        var vram = new PsxVram();
        ModelTextures.Upload(vram, model[0], relocate);
        var textures = new VramPictureSet(vram, relocate);
        var geometry = FieldModelMeshes.Build(FieldModelDecoder.Decode(model[1]), textures);
        var links = new List<(int Model, int Parent)>();
        for (int offset = 0; offset + 4 <= model[2].Length; offset += 4)
        {
            short block = BinaryPrimitives.ReadInt16LittleEndian(model[2].AsSpan(offset)), parent = BinaryPrimitives.ReadInt16LittleEndian(model[2].AsSpan(offset + 2));
            if (block != -1 && (block < 0 || block >= geometry.Blocks.Count)) break;
            links.Add((block, parent));
        }
        if (animation.Length < 2) throw new InvalidDataException($"Rig {resource} animation resource has {animation.Length} parts.");
        var programs = AnimationParts(animation);
        var pose = ResourceContainer.Split(programs[0])[0];
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(pose.AsSpan(4)), encoding = BinaryPrimitives.ReadUInt16LittleEndian(pose.AsSpan(6));
        if (encoding != 1 || (flags & 3) != 0) throw new InvalidDataException($"Rig {resource} base pose uses encoding {encoding} with flags {flags:#x}; a complete uncompressed pose (encoding 1) is required.");
        int rotations = BinaryPrimitives.ReadUInt16LittleEndian(pose.AsSpan(12)), translations = BinaryPrimitives.ReadUInt16LittleEndian(pose.AsSpan(14)), cursor = 24;
        var bones = new RigBone[links.Count];
        for (int index = 0; index < links.Count; index++)
        {
            short rx = 0, ry = 0, rz = 0, x = 0, y = 0, z = 0;
            if (index < rotations) { rx = GearRigData.S16(pose, cursor); ry = GearRigData.S16(pose, cursor + 2); rz = GearRigData.S16(pose, cursor + 4); cursor += 6; }
            if (index < translations) { x = GearRigData.S16(pose, cursor); y = GearRigData.S16(pose, cursor + 2); z = GearRigData.S16(pose, cursor + 4); cursor += 6; }
            var (block, parent) = links[index];
            if (parent >= links.Count || parent == index) throw new InvalidDataException($"Rig {resource} bone {index} has parent {parent}.");
            bones[index] = new(block, parent, rx, ry, rz, x, y, z);
        }
        return new()
        {
            Resource = resource, Vram = vram, Textures = textures, Geometry = geometry, Bones = bones, Scale = BinaryPrimitives.ReadInt16LittleEndian(config.AsSpan(8)) / 4096.0,
            Relocated = relocate, DefaultPose = config[10] & 127, DefaultPoseDynamic = (config[10] & 128) != 0, Animation = programs, ModelParts = model,
            TableEnd = TableEndPart(animation), Configuration = config,
        };
    }

    /// <summary>The part after the program table's container when the table's end entry (index count + 1 counting the pose
    /// entry) is the container's length.</summary>
    private static byte[]? TableEndPart(byte[][] animationResource)
    {
        var table = animationResource[^2];
        int count = BinaryPrimitives.ReadInt32LittleEndian(table);
        int at = 4 + count * 4;
        if (at + 4 > table.Length || BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(at)) != table.Length) return null;
        return animationResource[^1];
    }

    /// <summary>The parts of an animation resource's second-to-last part: part 0 the poses, part n+1 animation n's program.</summary>
    public static byte[][] AnimationParts(byte[][] animationResource) => ResourceContainer.Split(animationResource[^2]);
    public static byte[][] AnimationParts(byte[] animationResource) => AnimationParts(ResourceContainer.Split(animationResource));

    /// <summary>Battle overlay: directory 1 file 0x10 (LZSS), loaded at 8006faf0.</summary>
    public const int BattleOverlayDirectory = 1, BattleOverlayFile = 0x10 - 2;
    /// <summary>800c3508: per party Gear, the directory 41 file number of its battle control data (model = number - 1).</summary>
    public const uint PartyGearTable = 0x800c3508, BattleOverlayBase = 0x8006faf0;
    public const int PartyGearDirectory = 41, EnemyDirectory = 13;

    /// <summary>A party Gear's battle rig (800c3508 table of the battle overlay).</summary>
    public static GearRigData PartyGear(XenoDisc disc, byte[] battleOverlay, int gear)
    {
        int at = checked((int)(PartyGearTable - BattleOverlayBase)) + gear * 2;
        if (gear < 0 || at >= battleOverlay.Length) throw new InvalidDataException($"Party Gear {gear} is outside the battle overlay's table at 800c3508.");
        int start = battleOverlay[at];
        if (start == 0) throw new InvalidDataException($"Party Gear {gear} has no battle model bank (800c3508 entry 0).");
        return Load(gear, disc.DirectoryFile(PartyGearDirectory, start - 1), disc.DirectoryFile(PartyGearDirectory, start));
    }

    /// <summary>800a96b4(n): the ability Gear's files, the files 2n+1 (model) and 2n+2 (animation resource) of directory 28h
    /// (80028470(28h, 0): the directory table entry 28h + 0; 800a9540 reads the party Gears' from 28h + 1), the engine's
    /// numbering 2n-1 and 2n.</summary>
    public static GearRigData AbilityGear(XenoDisc disc, int number) =>
        Load(0x100 + number, disc.DirectoryFile(AbilityGearDirectory, number * 2 - 1), disc.DirectoryFile(AbilityGearDirectory, number * 2));
    public const int AbilityGearDirectory = 40;

    /// <summary>
    /// The roster entry whose model and control data each Gear entry of an enemy set uses, as 801e6314 resolves it:
    /// twelve-byte entries from +8 (control offset, model offset, Gear byte at +8). A model word of 8 or more is a model;
    /// a smaller one names the entry it shares (801e64a8), and the walk ends there (801e66c8).
    /// </summary>
    public static Dictionary<int, int> EnemyGearModels(byte[] roster)
    {
        if (roster.Length < 8 || roster[0] is < 1 or > 8 || 8 + roster[0] * 12 > roster.Length) throw new InvalidDataException("Enemy roster header is invalid.");
        var models = new Dictionary<int, int>(); bool ended = false;
        for (int index = 0; index < roster[0]; index++)
        {
            int control = BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(8 + index * 12)), model = BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(12 + index * 12));
            bool gear = roster[16 + index * 12] != 0;
            if (!gear) { if (ended && model >= 8) throw new InvalidDataException($"Enemy roster entry {index} follows a shared Gear entry and is never loaded."); continue; }
            if (model >= 8)
            {
                if (ended) throw new InvalidDataException($"Enemy roster entry {index} follows a shared Gear entry and is never loaded.");
                if (!(8 + roster[0] * 12 <= control && control < model && model < roster.Length)) throw new InvalidDataException($"Enemy roster entry {index} has control {control:#x} and model {model:#x} outside its roster.");
                models[index] = index;
            }
            else
            {
                if (!models.TryGetValue(model, out int owner) || owner != model) throw new InvalidDataException($"Shared enemy Gear entry {index} names entry {model}, which loads no model.");
                models[index] = model; ended = true;
            }
        }
        return models;
    }

    /// <summary>
    /// 801e6314's texture places for the enemy Gears (the arguments 801e6528..801e65cc hand 800a8bf0): x starts at roster
    /// +1 * 40h + 140h (801e6384..801e6398); a Gear entry (+8 set, model 8 or more) takes x and moves it on 40h
    /// (801e644c / 801e6528), a sprite entry (+8 clear) with a model moves it on its u32 +0 (80022a00) * 40h, to 0 past
    /// 2c0h (801e6644..801e6660); a shared entry (model below 8) ends the walk (801e66c8). Each slot 3..10 whose type
    /// (800c3eb0 + 1ch slot + 6, <paramref name="type"/>) is the entry or a later entry that shares it (801e64a8..801e6510)
    /// takes (x, 100h) and CLUT (0, slot - k + 1c0h), k its rank among them (801e658c..801e65bc).
    /// </summary>
    public static Dictionary<int, (int X, int Y, int ClutX, int ClutY)> EnemyTexturePlaces(byte[] roster, Func<int, int> type)
    {
        if (roster.Length < 8 || 8 + roster[0] * 12 > roster.Length) throw new InvalidDataException("Enemy roster header is invalid.");
        int count = roster[0], x = roster[1] * 0x40 + 0x140;
        var places = new Dictionary<int, (int, int, int, int)>();
        var types = new int[11]; for (int slot = 3; slot < 11; slot++) types[slot] = type(slot);
        for (int index = 0; index < count; index++)
        {
            int model = BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(12 + index * 12));
            if (roster[16 + index * 12] == 0)
            {
                if ((uint)model < 8) continue;
                if (model + 4 > roster.Length) throw new InvalidDataException($"Enemy roster sprite entry {index}'s picture at {model:#x} lies outside the roster (80022a00).");
                x = unchecked(x + (BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(model)) << 6));
                if (x > 0x2c0) x = 0;
                continue;
            }
            if ((uint)model < 8) break;
            for (int later = index + 1; later < count; later++)
                if (roster[16 + later * 12] != 0 && BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(12 + later * 12)) == index)
                    for (int slot = 3; slot < 11; slot++) if (types[slot] == later) types[slot] = index;
            int at = (short)x, rank = 0; x += 0x40;
            for (int slot = 3; slot < 11; slot++)
                if (types[slot] < 8 && types[slot] == index) places[slot] = (at, 0x100, 0, (short)(slot - rank++ + 0x1c0));
        }
        return places;
    }

    /// <summary>An enemy Gear's rig: entry <paramref name="entry"/> of enemy set <paramref name="set"/> (directory 13 file 2s+1).</summary>
    public static GearRigData EnemyGear(XenoDisc disc, int set, int entry)
    {
        var roster = disc.DirectoryFile(EnemyDirectory, set * 2 + 1);
        int control = BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(8 + entry * 12)), model = BinaryPrimitives.ReadInt32LittleEndian(roster.AsSpan(12 + entry * 12));
        return Load(entry, roster[model..], roster[control..]);
    }
}
