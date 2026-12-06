// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Xeno.Disc;

/// <summary>One row of the archive's object table, in engine units (source / 64, y up).</summary>
public sealed record FieldSceneObject(int Id, int Flags, int Model, double[] Position, double[] RotationRadians, bool Sprite, bool Grounded, double SurfaceOffset);

/// <summary>A field entrance from the script's entry table: (x, z) source units, walkmesh layer, camera, facing.</summary>
public readonly record struct FieldEntrance(short X, short Z, byte Layer, byte Camera, byte Facing);

/// <summary>A directional light of the view setup: direction (4096 = 1) and colour as stored (the loader shifts it left 3).</summary>
public readonly record struct FieldLight(short X, short Y, short Z, ushort Red, ushort Green, ushort Blue);

/// <summary>
/// The view setup at archive +0x154 read by 8006fdec: three 16-byte lights (direction s16 x3, pad, colour u16 x3, pad),
/// each set through 80030a30 with the colour shifted left 3, then the ambient colour u16 x3 shifted left 4.
/// </summary>
public sealed record FieldViewSetup(FieldLight[] Lights, ushort AmbientRed, ushort AmbientGreen, ushort AmbientBlue)
{
    public static FieldViewSetup Read(ReadOnlySpan<byte> source)
    {
        byte[] view = source.ToArray();
        if (view.Length < 0x36) throw new InvalidDataException("Field view setup is shorter than 0x36 bytes.");
        short S(int at) => BinaryPrimitives.ReadInt16LittleEndian(view.AsSpan(at));
        ushort U(int at) => BinaryPrimitives.ReadUInt16LittleEndian(view.AsSpan(at));
        var lights = new FieldLight[3];
        for (int index = 0; index < 3; index++) lights[index] = new(S(index * 16), S(index * 16 + 2), S(index * 16 + 4), U(index * 16 + 8), U(index * 16 + 10), U(index * 16 + 12));
        return new(lights, U(0x30), U(0x32), U(0x34));
    }
}

/// <summary>One compass picture as its quads sample it: <paramref name="Texels"/> x <paramref name="Height"/> texels of depth
/// <paramref name="Depth"/> at VRAM word (<paramref name="X"/>, <paramref name="Y"/>) through CLUT word <paramref name="Clut"/>.</summary>
public readonly record struct FieldCompassPage(int X, int Y, int Depth, int Clut, int Texels, int Height)
{
    public RgbaImage Decode(PsxVram vram) => vram.DecodeSpan(X, Y, Texels, Height, Depth, Clut);
    /// <summary>The VRAM words it samples: its texels and its CLUT row.</summary>
    public (int X, int Y, int Width, int Height)[] Reads => [(X, Y, (Texels + (4 >> Depth) - 1) / (4 >> Depth), Height), ((Clut & 63) * 16, Clut >> 6, Depth == 0 ? 16 : 256, 1)];
}

/// <summary>The field compass pictures: the dial (shared TIM 0), the glyph strip (TIM 2: letters on its top 40 rows, the
/// pointer on its last 24) and the shadow (TIM 3), sampled from VRAM where the shared upload placed them.</summary>
public sealed record FieldCompassArt(FieldCompassPage Dial, FieldCompassPage Glyphs, FieldCompassPage Shadow);

/// <summary>Disc-wide inputs every field load shares: the field overlay and the shared field TIM bundle.</summary>
public sealed class FieldSharedResources
{
    public byte[] Overlay { get; }
    public byte[] SharedBundle { get; }
    public FieldVram.Placement[] Placements { get; }
    public PsxVram SharedVram { get; }
    public FieldCompassArt Compass { get; }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<XenoDisc, FieldSharedResources> Cache = new();
    /// <summary>The disc's shared field resources, read once per disc (every field load clones <see cref="SharedVram"/>;
    /// nothing writes these).</summary>
    public static FieldSharedResources For(XenoDisc disc) => Cache.GetValue(disc, static d => new FieldSharedResources(d));

    public FieldSharedResources(XenoDisc disc)
    {
        Overlay = XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        SharedBundle = disc.DirectoryFile(XenoDisc.FileTableDirectory, FieldVram.SharedFile);
        Placements = FieldVram.ReadPlacements(Overlay);
        SharedVram = new PsxVram();
        FieldVram.UploadShared(SharedVram, SharedBundle, Placements);
        Compass = ReadCompass(SharedBundle, Overlay, Placements);
    }

    /// <summary>800ade00: the compass quads' texture rows (12 bytes: depth, blend, page x, y, CLUT x, y), set by 8007a7f4
    /// (80043a1c GetTPage, 80043a58 GetClut) and 8007a5c4 for the shadow quarters (page (640,448) 4-bit, CLUT (256,242)).</summary>
    public const uint CompassPages = 0x800ade00;

    /// <summary>
    /// 80070cc8 draws the compass from shared TIMs 0, 2 and 3 as uploaded (800776fc): each quad samples the page and CLUT of
    /// its row of <see cref="CompassPages"/>, which must be where the TIM was placed; its size is the TIM's.
    /// </summary>
    private static FieldCompassArt ReadCompass(byte[] bundle, byte[] overlay, FieldVram.Placement[] placements)
    {
        FieldCompassPage Page(int row, int index)
        {
            int at = FieldVram.OverlayOffset(overlay, CompassPages) + row * 12;
            if (at + 12 > overlay.Length) throw new InvalidDataException("Field overlay too short for the compass pages at 800ade00.");
            short S(int offset) => BinaryPrimitives.ReadInt16LittleEndian(overlay.AsSpan(at + offset));
            int depth = S(0), x = S(4), y = S(6), clutX = S(8), clutY = S(10);
            var tim = FieldVram.SharedTim(bundle, index); var placed = placements[index];
            if (tim.Clut == null || tim.PixelMode != depth || depth > 1) throw new InvalidDataException($"Shared compass TIM {index} is not a {4 << depth}-bit TIM with a CLUT.");
            if (placed.X != x || placed.Y != y || placed.ClutX != clutX || placed.ClutY != clutY) throw new InvalidDataException($"Compass page row {row} ({x},{y}) CLUT ({clutX},{clutY}) is not where shared TIM {index} was placed.");
            return new(x, y, depth, clutY << 6 | clutX >> 4, tim.Pixels.Width * (4 >> depth), tim.Pixels.Height);
        }
        var art = new FieldCompassArt(Page(0, 0), Page(1, 2), Page(2, 3));
        if ((art.Dial.Texels, art.Dial.Height, art.Glyphs.Texels, art.Glyphs.Height, art.Shadow.Texels, art.Shadow.Height) != (64, 64, 16, 64, 32, 32)) throw new InvalidDataException("Shared compass artwork has unexpected sizes.");
        return art;
    }
}

/// <summary>Everything the field scene needs from one field's disc files: geometry, walkmesh, pictures and placements.</summary>
public sealed class FieldSceneData
{
    public required int Field { get; init; }
    public required FieldArchive Archive { get; init; }
    public required PsxVram Vram { get; init; }
    public required VramPictureSet Textures { get; init; }
    public required FieldModel[] SourceModels { get; init; }
    public required List<MeshModel> Models { get; init; }
    public required List<FieldSceneObject> Objects { get; init; }
    public required FieldWalkmesh Walkmesh { get; init; }
    public required List<FieldEntrance> Entrances { get; init; }
    public required FieldViewSetup View { get; init; }
    public required FieldCompassArt Compass { get; init; }
    public required int ArchiveImages { get; init; }
    public required string ArchiveSha256 { get; init; }
}

/// <summary>Builds <see cref="FieldSceneData"/> for any field index from the original files. No per-field cases.</summary>
public static class FieldSceneSource
{
    /// <param name="scrollingModels">Models drawn with whole texture pages because a script scrolls their UVs (the
    /// field interpreter knows which; empty means none).</param>
    public static FieldSceneData Load(XenoDisc disc, int field, FieldSharedResources shared, IReadOnlySet<int>? scrollingModels = null)
    {
        var archive = FieldArchive.Load(disc, field);
        var vram = shared.SharedVram.Clone();
        // The load uploads the sprite pages (80070f80) before the texture stream's sectors land (the CD callback 8002bbd8 writes
        // them after the archive is in): where the stream covers a page's rows, its pictures stay.
        FieldVram.UploadSpritePages(vram, archive.Raw, archive.SpritePages);
        FieldVram.UploadStream(vram, archive.TextureStream);
        int archiveImages = FieldVram.UploadArchiveImages(vram, archive.Images);
        var textures = new VramPictureSet(vram);
        var sourceModels = FieldModelDecoder.DecodeSet(archive.Models);
        var view = FieldViewSetup.Read(archive.View); var lighting = new FieldLighting(view);
        var models = new List<MeshModel>(sourceModels.Length);
        // 800714b0..800714bc: each object's model is built with its build mode (object flags & 0xc) >> 2; a model whose
        // objects all have mode 0 gets the FT3 / FT4 packets' unwritten colour. A model shared with a lit object keeps the
        // lit build.
        var unwritten = new bool[sourceModels.Length]; var lit = new bool[sourceModels.Length];
        foreach (var row in archive.Objects())
            if (!row.Sprite && (uint)row.Model < (uint)sourceModels.Length) { if ((row.Flags & 0xc) == 0) unwritten[row.Model] = true; else lit[row.Model] = true; }
        for (int index = 0; index < sourceModels.Length; index++)
        {
            try { models.Add(FieldModelMeshes.Build(sourceModels[index], textures, scrollingModels?.Contains(index) ?? false, lighting: lighting, unwrittenColour: unwritten[index] && !lit[index], litBuild: lit[index])); }
            catch (InvalidDataException error) { throw new InvalidDataException($"Model {index}: {error.Message}", error); }
        }
        var objects = new List<FieldSceneObject>();
        foreach (var row in archive.Objects())
        {
            bool sprite = row.Sprite;
            var position = new[] { row.X / 64.0, -row.Y / 64.0, row.Z / 64.0 };
            var rotation = SceneRotation(row.RotationX, row.RotationY, row.RotationZ);
            double offset = 0;
            if (!sprite && (row.Flags & 0x10) != 0 && row.Model < models.Count)
            {
                // Horizontal overlays share their floor's exact depth; a small lift replaces the PS1 draw order.
                double low = double.PositiveInfinity, high = double.NegativeInfinity;
                foreach (var block in models[row.Model].Blocks) foreach (var group in block.Groups) for (int at = 1; at < group.Vertices.Count; at += 3) { low = Math.Min(low, group.Vertices[at]); high = Math.Max(high, group.Vertices[at]); }
                if (low <= high && high - low < 1 / 4096.0) offset = 0.005;
            }
            objects.Add(new(row.Index, row.Flags, row.Model, position, rotation, sprite, sprite && (row.Flags & 0x80) == 0, offset));
        }
        foreach (var model in models) foreach (var block in model.Blocks) foreach (var group in block.Groups) group.Cull ??= "front";
        return new()
        {
            Field = field, Archive = archive, Vram = vram, Textures = textures, SourceModels = sourceModels, Models = models, Objects = objects,
            Walkmesh = new FieldWalkmesh(archive.Walkmesh), Entrances = Entrances(archive.Script), View = view,
            Compass = shared.Compass, ArchiveImages = archiveImages, ArchiveSha256 = Convert.ToHexStringLower(SHA256.HashData(archive.Raw)),
        };
    }

    /// <summary>
    /// An object's rotation in the scene's Euler angles (Y, X, Z composed as Ry Rx Rz, the scene's order): 800718d0 builds the
    /// object matrix with 8003f738 from its angles (+0x50, 4096 = a turn), which is Rx Ry Rz (its first column is
    /// (cZ cY, sZ cX + cZ sY sX, sZ sX - cZ sY cX)); in the scene's axes (y negated) that is Rx(-x) Ry(y) Rz(-z).
    /// </summary>
    public static double[] SceneRotation(int x, int y, int z)
    {
        double a = -x * Math.Tau / 4096, b = y * Math.Tau / 4096, c = -z * Math.Tau / 4096;
        double ca = Math.Cos(a), sa = Math.Sin(a), cb = Math.Cos(b), sb = Math.Sin(b), cc = Math.Cos(c), sc = Math.Sin(c);
        // R = Rx(a) Ry(b) Rz(c): the entries the YXZ angles are read from.
        double r02 = sb, r12 = -sa * cb, r22 = ca * cb, r10 = sa * sb * cc + ca * sc, r11 = ca * cc - sa * sb * sc;
        double ex = Math.Asin(Math.Clamp(-r12, -1, 1));
        return [ex, Math.Atan2(r02, r22), Math.Atan2(r10, r11)];
    }

    /// <summary>
    /// The entrance table that opens the script code: after u32[32], the u32 actor count at +0x80 and 64-byte actor
    /// tables, code starting with 0xff holds (first script offset - 1) / 7 seven-byte rows (x, z s16; layer, camera,
    /// facing u8).
    /// </summary>
    public static List<FieldEntrance> Entrances(byte[] script)
    {
        var result = new List<FieldEntrance>();
        int code = EntranceCode(script);
        int first = BinaryPrimitives.ReadUInt16LittleEndian(script.AsSpan(0x84));
        if (script[code] != 0xff || first == 0 || (first - 1) % 7 != 0) return result;
        for (int index = 0; index < (first - 1) / 7; index++)
        {
            TryEntrance(script, index, out var row);
            result.Add(row);
        }
        return result;
    }

    /// <summary>8009fa54 checks the code's 0xff marker, then reads seven bytes at 1 + 7 * entry. The first
    /// actor's script offset describes the declared rows, but is not a native lookup bound: hidden/off actors can
    /// read following script bytes before their initializer switches them off. Keep the complete source buffer as
    /// the bound, without changing the raw layer, camera or facing bytes.</summary>
    public static bool TryEntrance(byte[] script, int entry, out FieldEntrance row)
    {
        int code = EntranceCode(script);
        row = default;
        if (script[code] != 0xff) return false;
        long offset = code + 1L + 7L * entry;
        if (offset < 0 || offset > script.Length - 7L)
            throw new InvalidDataException($"Field entrance {entry} reads seven bytes outside its {script.Length}-byte script (8009fa54).");
        int at = (int)offset;
        row = new(BinaryPrimitives.ReadInt16LittleEndian(script.AsSpan(at)), BinaryPrimitives.ReadInt16LittleEndian(script.AsSpan(at + 2)), script[at + 4], script[at + 5], script[at + 6]);
        return true;
    }

    private static int EntranceCode(byte[] script)
    {
        if (script.Length < 0x86) throw new InvalidDataException("Field script is shorter than its header.");
        int actors = BinaryPrimitives.ReadInt32LittleEndian(script.AsSpan(0x80));
        long code = 0x84L + 64L * actors;
        if (actors < 0 || code >= script.Length) throw new InvalidDataException($"Field script lists {actors} actors past its end.");
        return (int)code;
    }
}
