// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Disc;

namespace Xeno;

/// <summary>
/// Backend-free conversion of decoded Xenogears fields (<see cref="FieldSceneData"/>) and battle arenas
/// (<see cref="BattleArenaData"/>) into <see cref="PortableFieldDocument"/> + <see cref="RasterImage"/> textures
/// for <see cref="IPortableFieldPresentation.LoadField"/>. Zero Godot references.
/// </summary>
public static class PortableFieldDiscDocument
{
    public const string ObjectLightSet = "field-objects";
    public const string PanoramaLayer = "field.panorama", GradientLayer = "field.gradient", PanoramaTexture = "field-panorama";

    public static (PortableFieldDocument Document, Dictionary<string, RasterImage> Textures) Build(FieldSceneData data)
    {
        var models = BuildModels(data.Models, null);
        var objects = new List<PortableSceneObject>(data.Objects.Count);
        foreach (var row in data.Objects)
        {
            objects.Add(new PortableSceneObject(
                row.Id.ToString(),
                row.Model,
                Vec3(row.Position),
                Vec3(row.RotationRadians),
                Vector3.One,
                Visible: (row.Flags & 0x20) == 0 || row.Sprite,
                Flags: row.Flags,
                Sprite: row.Sprite,
                Grounded: row.Grounded,
                SurfaceOffset: (float)row.SurfaceOffset));
        }

        var entries = new List<PortableFieldEntrance>(data.Entrances.Count);
        foreach (var entrance in data.Entrances)
            entries.Add(new PortableFieldEntrance(new Vector3(entrance.X / 64f, 0f, entrance.Z / 64f), entrance.Layer, entrance.Camera, (float)entrance.Facing));

        var walkmeshes = new List<PortableWalkLayer>(data.Walkmesh.Layers.Length);
        for (int index = 0; index < data.Walkmesh.Layers.Length; index++)
        {
            var layer = data.Walkmesh.Layers[index];
            var vertices = new Vector3[layer.VertexCount];
            for (int v = 0; v < layer.VertexCount; v++)
                vertices[v] = new Vector3(layer.Vertices[v * 3] / 64f, -layer.Vertices[v * 3 + 1] / 64f, layer.Vertices[v * 3 + 2] / 64f);
            var triangles = new PortableWalkTriangle[layer.Triangles.Length];
            for (int i = 0; i < layer.Triangles.Length; i++)
            {
                var t = layer.Triangles[i];
                triangles[i] = new PortableWalkTriangle(
                    t.A, t.B, t.C, t.AB, t.BC, t.CA,
                    Walkable: t.Walkable,
                    MaterialIndex: t.Material,
                    MaterialFlags: unchecked((int)t.MaterialFlags),
                    BlockedClasses: t.BlockedClasses,
                    JumpBlockedClasses: t.JumpBlockedClasses,
                    JumpUphill: t.Steep,
                    Flags: t.Flags);
            }
            walkmeshes.Add(new PortableWalkLayer { Vertices = vertices, Triangles = triangles, UnwalkableBlocks = index == 0 });
        }

        var movementLayers = new int[Math.Max(0, data.Walkmesh.Layers.Length - 1)];
        for (int i = 0; i < movementLayers.Length; i++) movementLayers[i] = i;

        var textures = new Dictionary<string, RasterImage>(StringComparer.Ordinal);
        foreach (var (name, picture) in FieldScenePictures.Collect(data))
            textures[name] = ToRaster(picture);
        textures[PanoramaTexture] = new RasterImage(1, 1);

        var bgLayers = new List<PortableBackgroundLayerSpec>
        {
            new() { Resource = PanoramaLayer, Mode = "panorama", Texture = PanoramaTexture, Enabled = false, ReferenceSize = new Vector2(320, 224), PixelSize = Vector2.One, Distance = 64, Height = 0, Turns = 0, Priority = -127 },
            new() { Resource = GradientLayer, Mode = "gradient", Enabled = false, ReferenceSize = new Vector2(320, 224), Distance = 64, Height = 0, Colors = [Vector3.Zero, Vector3.Zero, Vector3.Zero], Priority = -128 },
        };

        var document = new PortableFieldDocument
        {
            FieldId = data.Field,
            Models = models,
            Objects = objects,
            Entrances = entries,
            Walkmeshes = walkmeshes,
            PresentationHz = 30,
            MovementClasses = new Dictionary<string, int> { ["player"] = 4, ["actor"] = 1 },
            MovementLayers = movementLayers,
            ActorSpeed = 4f * 30f / 64f,
            Lighting = new PortableFieldLighting(
                new Vector3(30f / 255f, 30f / 255f, 30f / 255f),
                [new PortableDirectionalLightSpec("0", new Vector3(504f / 4096f, 4033f / 4096f, -504f / 4096f), new Vector3(0.5f, 0.5f, 0.5f))]),
            Shadow = new PortableShadowSpec("actor-shadow", new Vector2(0.75f, 0.75f)),
            Compass = new PortableCompassSpec(
                new Vector2(266, 166), 128, 0x1080, 1024, 1280, new Vector2(16, 10),
                256, 768, 1536, 0x40 / 4096f, 4,
                "compass-dial", "compass-letters", "compass-pointer", "compass-shadow"),
            BackgroundLayers = bgLayers,
            SourceArchiveSha256 = data.ArchiveSha256,
        };
        return (document, textures);
    }

    public static (PortableFieldDocument Document, Dictionary<string, RasterImage> Textures) BuildArena(BattleArenaData data)
    {
        var billboards = data.ModelModes.ConvertAll(mode => mode switch { 1 => "y", 2 => "full", _ => "none" });
        var models = BuildModels(data.Models, billboards);
        var objects = new List<PortableSceneObject>(data.Objects.Count);
        foreach (var o in data.Objects)
            objects.Add(new PortableSceneObject(o.Id.ToString(), o.Model, Vec3(o.Position), Vector3.Zero, Vector3.One, Visible: true, Sprite: false, DepthMode: o.Mode));

        var walkmeshes = new List<PortableWalkLayer>();
        if (data.TerrainTriangles.Length > 0)
        {
            var vertices = new Vector3[data.TerrainVertices.Length / 3];
            for (int i = 0; i < vertices.Length; i++)
                vertices[i] = new Vector3((float)data.TerrainVertices[i * 3], (float)data.TerrainVertices[i * 3 + 1], (float)data.TerrainVertices[i * 3 + 2]);
            var t = data.TerrainTriangles;
            var triangles = new PortableWalkTriangle[t.Length / 7];
            for (int i = 0; i < triangles.Length; i++)
            {
                int at = i * 7;
                triangles[i] = new PortableWalkTriangle(t[at], t[at + 1], t[at + 2], t[at + 3], t[at + 4], t[at + 5], Walkable: true, Flags: t[at + 6]);
            }
            walkmeshes.Add(new PortableWalkLayer { Vertices = vertices, Triangles = triangles });
        }

        var bgLayers = new List<PortableBackgroundLayerSpec>();
        foreach (var layer in data.Layers)
        {
            switch (layer)
            {
                case ArenaGradient g:
                {
                    var cols = new Vector3[g.Colors.Length];
                    for (int i = 0; i < cols.Length; i++) cols[i] = Vec3(g.Colors[i]);
                    bgLayers.Add(new PortableBackgroundLayerSpec
                    {
                        Resource = ArenaLayerResource(bgLayers.Count), Mode = "gradient", Colors = cols, ReferenceSize = new Vector2(320, 224),
                        Height = (float)g.Height, Distance = (float)g.Distance, Priority = -128,
                        BandWidth = g.BandWidth is { } b ? (float)b : null,
                        LowerAnchorScale = g.LowerAnchorScale is { } l ? (float)l : null,
                    });
                    break;
                }
                case ArenaCloudPlane c:
                {
                    var curve = new Vector2[c.PitchTiltCurve.Length];
                    for (int i = 0; i < curve.Length; i++) curve[i] = new Vector2((float)c.PitchTiltCurve[i][0], (float)c.PitchTiltCurve[i][1]);
                    bgLayers.Add(new PortableBackgroundLayerSpec
                    {
                        Resource = ArenaLayerResource(bgLayers.Count), Mode = "plane", Texture = c.Texture, Height = (float)c.PlaneHeight,
                        CameraHeightScale = 0.25f, WorldPeriod = (float)c.WorldPeriod,
                        UvVelocity = new Vector2((float)c.UvVelocity[0], (float)c.UvVelocity[1]),
                        PitchTiltCurve = curve, Priority = -127,
                    });
                    break;
                }
                case ArenaPanorama p:
                {
                    bgLayers.Add(new PortableBackgroundLayerSpec
                    {
                        Resource = ArenaLayerResource(bgLayers.Count), Mode = "panorama", Texture = p.Texture, PixelSize = new Vector2(p.Width, p.PixelHeight),
                        ReferenceSize = new Vector2(320, 224), Height = (float)p.Height, Distance = (float)p.Distance,
                        Turns = (float)p.Turns, FillBackground = false, Priority = -126,
                        DistanceScaleOffset = p.DistanceScale is { } s ? (float)s.Offset : null,
                        DistanceScaleStep = p.DistanceScale is { } s2 ? (float)s2.Step : null,
                    });
                    break;
                }
            }
        }

        var textures = new Dictionary<string, RasterImage>(StringComparer.Ordinal);
        foreach (string key in data.Textures.Order) textures[key] = ToRaster(data.Textures.Pictures[key]);
        foreach (var (name, picture) in data.LayerPictures) textures[name] = ToRaster(picture);

        var document = new PortableFieldDocument
        {
            Models = models,
            Objects = objects,
            Walkmeshes = walkmeshes,
            InitialCameraEye = Vec3(data.CameraEye),
            InitialCameraTarget = Vec3(data.CameraTarget),
            BackgroundLayers = bgLayers,
            EnvironmentModelCount = data.Models.Count,
        };
        return (document, textures);
    }

    /// <summary>The resource name of the arena's backdrop layer <paramref name="index"/> (its place among the arena's layers).</summary>
    public static string ArenaLayerResource(int index) => $"arena.layer{index}";

    /// <summary>A Gear rig's models, one per bone (null for a bone that draws no block), with its pictures named under
    /// <paramref name="prefix"/>, to load into a stage while it runs (a battle's Gears are set up after its arena).</summary>
    public static (PortableModel?[] BoneModels, Dictionary<string, RasterImage> Textures) BuildGearModels(GearRigData rig, string prefix)
    {
        var textures = new Dictionary<string, RasterImage>(StringComparer.Ordinal);
        foreach (var (tname, img) in rig.Textures.Pictures) textures[prefix + tname] = ToRaster(img);
        var boneModels = new PortableModel?[rig.Bones.Length];
        for (int b = 0; b < rig.Bones.Length; b++)
        {
            int blockIdx = rig.Bones[b].Model;
            if (blockIdx < 0 || blockIdx >= rig.Geometry.Blocks.Count) continue;
            var srcBlock = rig.Geometry.Blocks[blockIdx];
            var clonedGroups = new List<MeshGroup>(srcBlock.Groups.Count);
            foreach (var g in srcBlock.Groups)
            {
                clonedGroups.Add(new MeshGroup
                {
                    Texture = string.IsNullOrEmpty(g.Texture) ? g.Texture : prefix + g.Texture,
                    Blend = g.Blend,
                    Opacity = g.Opacity,
                    Cull = g.Cull,
                    Unshaded = g.Unshaded,
                    Vertices = g.Vertices,
                    Uv = g.Uv,
                    Colors = g.Colors,
                    Normals = g.Normals,
                    Morphs = g.Morphs,
                    EnvironmentNormals = g.EnvironmentNormals,
                    EnvironmentOrigin = g.EnvironmentOrigin,
                    EnvironmentSize = g.EnvironmentSize,
                });
            }
            boneModels[b] = BuildModels([new MeshModel { Blocks = [new MeshBlock { Flags = srcBlock.Flags, Groups = clonedGroups }] }], null)[0];
        }
        return (boneModels, textures);
    }

    public static List<PortableModel> BuildModels(IReadOnlyList<MeshModel> source, IReadOnlyList<string>? billboards)
    {
        var models = new List<PortableModel>(source.Count);
        for (int index = 0; index < source.Count; index++)
        {
            var blocks = new List<PortableModelBlock>(source[index].Blocks.Count);
            foreach (var block in source[index].Blocks)
            {
                var surfaces = new List<PortableSurface>(block.Groups.Count);
                foreach (var group in block.Groups)
                {
                    int vCount = group.Vertices.Count / 3;
                    var positions = ToVec3Array(group.Vertices);
                    var uvs = ToVec2Array(group.Uv);
                    var floatColors = ToVec4Array(group.Colors);
                    var normals = group.Normals.Count > 0 && group.Normals.Count == group.Vertices.Count ? ToVec3Array(group.Normals) : Array.Empty<Vector3>();
                    Vector3[]? lightNormals = !group.Unshaded && group.EnvironmentNormals == null && group.LightNormals.Count == group.Vertices.Count ? ToVec3Array(group.LightNormals) : null;
                    float[]? orderCorners = group.OrderCorners.Count != 0 && group.OrderCorners.Count == group.Vertices.Count * 4 ? ToFloatArray(group.OrderCorners) : null;
                    List<Vector3[]>? morphs = null;
                    if (group.Morphs.Count != 0)
                    {
                        morphs = new List<Vector3[]>(group.Morphs.Count);
                        foreach (var m in group.Morphs) morphs.Add(ToVec3Array(m));
                    }
                    PortableEnvironmentMap? env = group.EnvironmentNormals != null
                        ? new PortableEnvironmentMap(ToVec3Array(group.EnvironmentNormals), ToFloatArray(group.EnvironmentOrigin), ToFloatArray(group.EnvironmentSize))
                        : null;
                    surfaces.Add(new PortableSurface
                    {
                        TextureName = group.Texture,
                        Blend = group.Blend,
                        Opacity = (float)group.Opacity,
                        Cull = group.Cull ?? "none",
                        Unshaded = group.Unshaded,
                        LightSet = group.MatrixLit ? ObjectLightSet : null,
                        DepthCue = group.DepthCued,
                        OrderCorners = orderCorners,
                        Billboard = billboards != null ? billboards[index] : null,
                        Positions = positions,
                        Normals = normals,
                        LightNormals = lightNormals,
                        Uvs = uvs,
                        FloatColours = floatColors,
                        Morphs = morphs,
                        Environment = env,
                    });
                }
                blocks.Add(new PortableModelBlock { Flags = block.Flags, Surfaces = surfaces });
            }
            models.Add(new PortableModel { Blocks = blocks });
        }
        return models;
    }


    public static (PortableFieldDocument Document, Dictionary<string, RasterImage> Textures) BuildWorldMap(WorldMapScene scene)
    {
        var meshModels = new List<MeshModel>(scene.Terrain.Blocks.Count + scene.Landmarks.Count + 1);
        var billboards = new List<string>(scene.Terrain.Blocks.Count + scene.Landmarks.Count + 1);
        var objects = new List<PortableSceneObject>(scene.Terrain.Blocks.Count + scene.Landmarks.Count + 512);
        for (int chunk = 0; chunk < scene.Terrain.Blocks.Count; chunk++)
        {
            meshModels.Add(new MeshModel { Blocks = [scene.Terrain.Blocks[chunk]] });
            billboards.Add("none");
            objects.Add(new PortableSceneObject(
                WorldMapScene.TerrainObject(chunk).ToString(System.Globalization.CultureInfo.InvariantCulture),
                meshModels.Count - 1,
                Vector3.Zero,
                Vector3.Zero,
                Vector3.One,
                Visible: true));
        }
        foreach (var landmark in scene.Landmarks)
        {
            meshModels.Add(new MeshModel { Blocks = [landmark.Block] });
            billboards.Add("none");
            var lp = landmark.Source;
            const float toRad = MathF.Tau / 4096f;
            objects.Add(new PortableSceneObject(
                (100 + landmark.Placement).ToString(System.Globalization.CultureInfo.InvariantCulture),
                meshModels.Count - 1,
                new Vector3(lp.X / 64f, -lp.Y / 64f, lp.Z / 64f),
                new Vector3(-lp.RotationX * toRad, lp.RotationY * toRad, -lp.RotationZ * toRad),
                Vector3.One,
                Visible: true));
        }
        var textures = new Dictionary<string, RasterImage>(scene.Pictures.Pictures.Count + 1, StringComparer.Ordinal);
        foreach (var (name, img) in scene.Pictures.Pictures)
            textures[name] = ToRaster(img);
        try
        {
            var treeImg = scene.Vram.DecodePage(WorldMapTrees.Page, (0x1f0 << 6) | (0xf0 >> 4), 0, 0x40, 32, 48);
            textures["wm-tree"] = ToRaster(treeImg);
            var treeGroup = new MeshGroup { Texture = "wm-tree", Cull = "none", Unshaded = true };
            // PS1 WorldMapTrees corners: (-0x18,-0x48,0)..(0x18,0,0) -> (-0.375, 1.125, 0)..(0.375, 0, 0) in Y-up world units.
            double[] verts = [-0.375, 1.125, 0, 0.375, 1.125, 0, -0.375, 0, 0, 0.375, 1.125, 0, 0.375, 0, 0, -0.375, 0, 0];
            double[] uvs = [0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1];
            treeGroup.Vertices.AddRange(verts);
            treeGroup.Uv.AddRange(uvs);
            for (int v = 0; v < 6; v++) treeGroup.Colors.AddRange([1, 1, 1, 1]);
            int treeModelIndex = meshModels.Count;
            meshModels.Add(new MeshModel { Blocks = [new MeshBlock { Groups = [treeGroup] }] });
            billboards.Add("full");
            var trees = new WorldMapTrees(scene.Map);
            int treeIdx = 0;
            for (int chunk = 0; chunk < 256; chunk++)
            {
                foreach (var t in trees.Chunk(chunk))
                {
                    objects.Add(new PortableSceneObject(
                        $"tree_{treeIdx++}",
                        treeModelIndex,
                        new Vector3((ushort)t.X / 64f, -t.Y / 64f, -(ushort)t.Z / 64f),
                        Vector3.Zero,
                        Vector3.One,
                        Visible: true));
                }
            }
        }
        catch { }
        objects.Add(new PortableSceneObject("player", -1, Vector3.Zero, Vector3.Zero, Vector3.One, Visible: true));
        var models = BuildModels(meshModels, billboards);
        var bgLayers = new List<PortableBackgroundLayerSpec>
        {
            new()
            {
                Resource = "worldmap.sky",
                Mode = "gradient",
                Enabled = true,
                ReferenceSize = new Vector2(320, 224),
                Distance = 64,
                Height = 0,
                Colors = [Bgr24(WorldMapSky.Deep), Bgr24(WorldMapSky.Upper), Bgr24(WorldMapSky.Lower)],
                Priority = -128,
            },
        };
        var doc = new PortableFieldDocument
        {
            Models = models,
            Objects = objects,
            PresentationHz = 30,
            BackgroundLayers = bgLayers,
        };
        return (doc, textures);
    }

    private static Vector3 Bgr24(uint c) => new((c & 0xff) / 255f, ((c >> 8) & 0xff) / 255f, ((c >> 16) & 0xff) / 255f);

    public static RasterImage ToRaster(RgbaImage img) =>
        img.Width > 0 && img.Height > 0 ? new RasterImage(img.Width, img.Height, RasterFormat.Rgba8, img.Pixels) : new RasterImage(1, 1);

    private static Vector3 Vec3(double[] v) => new((float)v[0], (float)v[1], (float)v[2]);
    private static float[] ToFloatArray(IReadOnlyList<double> v) { var r = new float[v.Count]; for (int i = 0; i < r.Length; i++) r[i] = (float)v[i]; return r; }
    private static Vector2[] ToVec2Array(IReadOnlyList<double> v) { var r = new Vector2[v.Count / 2]; for (int i = 0; i < r.Length; i++) r[i] = new((float)v[i * 2], (float)v[i * 2 + 1]); return r; }
    private static Vector3[] ToVec3Array(IReadOnlyList<double> v) { var r = new Vector3[v.Count / 3]; for (int i = 0; i < r.Length; i++) r[i] = new((float)v[i * 3], (float)v[i * 3 + 1], (float)v[i * 3 + 2]); return r; }
    private static Vector4[] ToVec4Array(IReadOnlyList<double> v) { var r = new Vector4[v.Count / 4]; for (int i = 0; i < r.Length; i++) r[i] = new((float)v[i * 4], (float)v[i * 4 + 1], (float)v[i * 4 + 2], (float)v[i * 4 + 3]); return r; }
}
