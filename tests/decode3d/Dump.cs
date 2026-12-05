// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using Xeno.Disc;

namespace Xeno.Tests.Decode3d;

/// <summary>Writes a field decoded from the disc in the converted document's schema (field.json + PNGs) for comparison.</summary>
internal static class Dump
{
    public static void Write(FieldSceneData data, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, image) in FieldScenePictures.Collect(data)) Png.Write(Path.Combine(folder, name + ".png"), image);
        using var stream = File.Create(Path.Combine(folder, "field.json"));
        using var w = new Utf8JsonWriter(stream);
        void Numbers(string name, System.Collections.Generic.IEnumerable<double> values) { w.WriteStartArray(name); foreach (double v in values) w.WriteNumberValue(v); w.WriteEndArray(); }
        w.WriteStartObject();
        w.WriteNumber("schema", 1); w.WriteNumber("field", data.Field);
        WriteModels(w, data.Models, null);
        w.WriteStartArray("objects");
        foreach (var o in data.Objects)
        {
            w.WriteStartObject(); w.WriteNumber("id", o.Id); w.WriteNumber("flags", o.Flags); w.WriteNumber("model", o.Model);
            Numbers("position", o.Position); Numbers("rotation_radians", o.RotationRadians); w.WriteBoolean("sprite", o.Sprite); w.WriteBoolean("grounded", o.Grounded);
            if (o.SurfaceOffset != 0) w.WriteNumber("surface_offset", o.SurfaceOffset);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("entries");
        foreach (var e in data.Entrances) { w.WriteStartObject(); Numbers("position", [e.X / 64.0, 0, e.Z / 64.0]); w.WriteNumber("layer", e.Layer); w.WriteNumber("camera", e.Camera); w.WriteNumber("facing", e.Facing); w.WriteEndObject(); }
        w.WriteEndArray();
        w.WriteStartArray("walkmeshes");
        for (int index = 0; index < data.Walkmesh.Layers.Length; index++)
        {
            var layer = data.Walkmesh.Layers[index];
            w.WriteStartObject(); w.WriteStartArray("vertices");
            for (int v = 0; v < layer.VertexCount; v++) { w.WriteStartArray(); w.WriteNumberValue(layer.Vertices[v * 3] / 64.0); w.WriteNumberValue(-layer.Vertices[v * 3 + 1] / 64.0); w.WriteNumberValue(layer.Vertices[v * 3 + 2] / 64.0); w.WriteEndArray(); }
            w.WriteEndArray(); w.WriteStartArray("triangles");
            foreach (var t in layer.Triangles)
            {
                w.WriteStartObject();
                Numbers("vertices", [t.A, t.B, t.C]); Numbers("neighbours", [t.AB, t.BC, t.CA]);
                w.WriteNumber("material_index", t.Material); w.WriteNumber("material", t.MaterialFlags); w.WriteNumber("blocked_classes", t.BlockedClasses); w.WriteNumber("jump_blocked_classes", t.JumpBlockedClasses);
                w.WriteBoolean("jump_uphill", t.Steep); w.WriteBoolean("walkable", t.Walkable); w.WriteNumber("flags", t.Flags);
                if (t.Steep || t.Slip) w.WriteNumber("slide_speed", (t.Steep ? 12 : 6) * 30 / 64.0);
                if (t.Pushes)
                {
                    w.WriteStartObject("surface_push"); w.WriteNumber("speed", t.PushSpeed * 30 / 64.0); w.WriteNumber("heading", t.PushHeading * Math.Tau / 4096 + Math.PI / 2);
                    w.WriteBoolean("grounded", (t.MaterialFlags & 0x8000) != 0); w.WriteBoolean("airborne", (t.MaterialFlags & 0x4000) != 0); w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteBoolean("unwalkable_blocks", index == 0); w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static void WriteModels(Utf8JsonWriter w, System.Collections.Generic.IReadOnlyList<MeshModel> models, System.Collections.Generic.IReadOnlyList<string>? billboards)
    {
        void Numbers(string name, System.Collections.Generic.IEnumerable<double> values) { w.WriteStartArray(name); foreach (double v in values) w.WriteNumberValue(v); w.WriteEndArray(); }
        void Triples(string name, System.Collections.Generic.IReadOnlyList<double> values, int size)
        {
            w.WriteStartArray(name);
            for (int at = 0; at < values.Count; at += size) { w.WriteStartArray(); for (int k = 0; k < size; k++) w.WriteNumberValue(values[at + k]); w.WriteEndArray(); }
            w.WriteEndArray();
        }
        int modelIndex = 0;
        w.WriteStartArray("models");
        foreach (var model in models)
        {
            w.WriteStartObject(); w.WriteStartArray("blocks");
            foreach (var block in model.Blocks)
            {
                w.WriteStartObject(); w.WriteStartArray("groups");
                foreach (var g in block.Groups)
                {
                    w.WriteStartObject();
                    w.WriteString("texture", g.Texture); w.WriteString("blend", g.Blend); w.WriteNumber("opacity", g.Opacity);
                    Triples("vertices", g.Vertices, 3); Triples("normals", g.Normals, 3); Triples("uv", g.Uv, 2); Triples("colors", g.Colors, 4);
                    w.WriteStartArray("morphs"); foreach (var morph in g.Morphs) { w.WriteStartArray(); for (int at = 0; at < morph.Count; at += 3) { w.WriteStartArray(); w.WriteNumberValue(morph[at]); w.WriteNumberValue(morph[at + 1]); w.WriteNumberValue(morph[at + 2]); w.WriteEndArray(); } w.WriteEndArray(); } w.WriteEndArray();
                    if (g.EnvironmentNormals != null)
                    {
                        w.WriteStartObject("environment"); Triples("normals", g.EnvironmentNormals, 3); Numbers("origin", g.EnvironmentOrigin); Numbers("size", g.EnvironmentSize); Numbers("texels", [128, 128]); w.WriteEndObject();
                    }
                    if (g.Cull != null) w.WriteString("cull", g.Cull);
                    if (billboards != null) { w.WriteString("billboard", billboards[modelIndex]); }
                    if (g.Unshaded) w.WriteBoolean("unshaded", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray(); w.WriteNumber("flags", block.Flags); w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteEndObject(); modelIndex++;
        }
        w.WriteEndArray();
    }
}

internal static class ArenaDump
{
    public static void Write(BattleArenaData data, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (string key in data.Textures.Order) Png.Write(Path.Combine(folder, key + ".png"), data.Textures.Pictures[key]);
        foreach (var (name, image) in data.LayerPictures) Png.Write(Path.Combine(folder, name + ".png"), image);
        using var stream = File.Create(Path.Combine(folder, "arena.json"));
        using var w = new Utf8JsonWriter(stream);
        void Numbers(string name, System.Collections.Generic.IEnumerable<double> values) { w.WriteStartArray(name); foreach (double v in values) w.WriteNumberValue(v); w.WriteEndArray(); }
        w.WriteStartObject();
        Dump.WriteModels(w, data.Models, data.ModelModes.ConvertAll(mode => mode switch { 1 => "y", 2 => "full", _ => "none" }));
        w.WriteStartArray("objects");
        foreach (var o in data.Objects) { w.WriteStartObject(); w.WriteNumber("id", o.Id); w.WriteNumber("model", o.Model); Numbers("position", o.Position); Numbers("rotation_radians", [0, 0, 0]); w.WriteBoolean("sprite", false); w.WriteNumber("depth_mode", o.Mode); w.WriteEndObject(); }
        w.WriteEndArray();
        w.WriteStartArray("walkmeshes");
        if (data.TerrainTriangles.Length > 0)
        {
            w.WriteStartObject(); w.WriteStartArray("vertices");
            for (int at = 0; at < data.TerrainVertices.Length; at += 3) { w.WriteStartArray(); for (int k = 0; k < 3; k++) w.WriteNumberValue(data.TerrainVertices[at + k]); w.WriteEndArray(); }
            w.WriteEndArray(); w.WriteStartArray("triangles");
            for (int at = 0; at < data.TerrainTriangles.Length; at += 7)
            {
                w.WriteStartObject(); var t = data.TerrainTriangles;
                Numbers("vertices", [t[at], t[at + 1], t[at + 2]]); Numbers("neighbours", [t[at + 3], t[at + 4], t[at + 5]]); w.WriteNumber("flags", t[at + 6]); w.WriteBoolean("walkable", true);
                w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartObject("camera"); Numbers("target", data.CameraTarget); Numbers("eye", data.CameraEye); w.WriteEndObject();
        w.WriteStartArray("background_layers");
        foreach (var layer in data.Layers)
        {
            w.WriteStartObject();
            switch (layer)
            {
                case ArenaGradient g:
                    w.WriteString("mode", "gradient"); w.WriteStartArray("colors"); foreach (var c in g.Colors) { w.WriteStartArray(); foreach (double v in c) w.WriteNumberValue(v); w.WriteEndArray(); } w.WriteEndArray();
                    Numbers("reference_size", [320, 224]); w.WriteNumber("height", g.Height); w.WriteNumber("distance", g.Distance);
                    if (g.BandWidth is { } band) w.WriteNumber("band_width", band);
                    if (g.LowerAnchorScale is { } lower) w.WriteNumber("lower_anchor_scale", lower);
                    w.WriteNumber("priority", -128); break;
                case ArenaCloudPlane c:
                    w.WriteString("mode", "plane"); w.WriteString("texture", c.Texture); w.WriteNumber("height", c.PlaneHeight); w.WriteNumber("camera_height_scale", 0.25); w.WriteNumber("world_period", c.WorldPeriod);
                    Numbers("uv_velocity", c.UvVelocity); w.WriteStartArray("pitch_tilt_curve"); foreach (var p in c.PitchTiltCurve) { w.WriteStartArray(); w.WriteNumberValue(p[0]); w.WriteNumberValue(p[1]); w.WriteEndArray(); } w.WriteEndArray();
                    w.WriteNumber("priority", -127); break;
                case ArenaPanorama p:
                    w.WriteString("texture", p.Texture); Numbers("pixel_size", [p.Width, p.PixelHeight]); Numbers("reference_size", [320, 224]); w.WriteNumber("height", p.Height); w.WriteNumber("distance", p.Distance); w.WriteNumber("turns", p.Turns); w.WriteBoolean("fill_background", false);
                    if (p.DistanceScale is { } scale) { w.WriteStartObject("distance_scale"); w.WriteNumber("offset", scale.Offset); w.WriteNumber("step", scale.Step); w.WriteNumber("levels", 256); w.WriteNumber("quantum", 1 / 64.0); w.WriteEndObject(); }
                    w.WriteNumber("priority", -126); break;
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}

internal static class RigDump
{
    public static void Write(GearRigData data, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (string key in data.Textures.Order) Png.Write(Path.Combine(folder, key + ".png"), data.Textures.Pictures[key]);
        using var stream = File.Create(Path.Combine(folder, "rig.json"));
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        Dump.WriteModels(w, [data.Geometry], null);
        w.WriteStartArray("bones");
        foreach (var b in data.Bones) { w.WriteStartArray(); foreach (int v in new[] { b.Model, b.Parent, b.RotationX, b.RotationY, b.RotationZ, b.X, b.Y, b.Z }) w.WriteNumberValue(v); w.WriteEndArray(); }
        w.WriteEndArray();
        w.WriteNumber("scale", data.Scale); w.WriteBoolean("relocated", data.Relocated); w.WriteNumber("default_pose", data.DefaultPose);
        w.WriteEndObject();
    }
}
