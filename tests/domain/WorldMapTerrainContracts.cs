// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battling;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>The map's terrain (runtime/worldmap/WorldMapTerrainDraw.cs: 800983a0, 8009932c with 800987ac, 80099708, 8009980c)
/// against the retail draw run by tests/validate_worldmap_terrain.py --export-cases: per record the fog CLUT rows 800931d8 makes
/// from the record's rows (0, 0x1e0) / (0, 0x1e1); per case (view 8009c808, camera target, draw clock and phase, screen offset y,
/// the record's depth cue) the chunk words 8009d618, the tile words 8009d650 and every linked triangle in link order: its
/// ordering-table slot, the template's code word (POLY_FT3 0x24, colour 0x80), the three screen corners, CLUT, page and texels.</summary>
internal static class WorldMapTerrainContracts
{
    public static void Run(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        int fogRows = 0;
        foreach (var fog in document.RootElement.GetProperty("fog").EnumerateArray())
        {
            var vram = new PsxVram(); var source = fog.GetProperty("source");
            for (int row = 0; row < 2; row++) vram.Write(0, 0x1e0 + row, 256, 1, source[row].EnumerateArray().Select(static e => (ushort)e.GetInt32()).ToArray());
            WorldMapTerrainDraw.FogCluts(program, vram);
            var rows = fog.GetProperty("rows");
            for (int half = 0; half < 2; half++)
            {
                var retail = rows[half].EnumerateArray().Select(static e => (ushort)e.GetInt32()).ToArray();
                var ours = vram.Read(0, WorldMapTerrainDraw.FogRow + half * WorldMapTerrainDraw.FogLevels, 256, WorldMapTerrainDraw.FogLevels);
                for (int index = 0; index < retail.Length; index++)
                    if (retail[index] != ours[index]) throw new Exception($"Record {fog.GetProperty("record").GetInt32()} fog row {half * 32 + index / 256} entry {index % 256}: retail {retail[index]:x4}, ours {ours[index]:x4}.");
                fogRows += WorldMapTerrainDraw.FogLevels;
            }
        }
        var draws = new Dictionary<int, (WorldMapPackage Map, WorldMapTerrainDraw Draw)>();
        int cases = 0, triangles = 0, hidden = 0; var cluts = new SortedSet<int>();
        foreach (var expected in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            int record = expected.GetProperty("record").GetInt32();
            if (!draws.TryGetValue(record, out var draw)) { var map = WorldMapPackage.Load(set, 1, record, program); draws[record] = draw = (map, new WorldMapTerrainDraw(map)); }
            var v = expected.GetProperty("view").EnumerateArray().Select(static e => e.GetInt32()).ToArray();
            var view = new BattlingMatrix { M00 = (short)v[0], M01 = (short)v[1], M02 = (short)v[2], M10 = (short)v[3], M11 = (short)v[4], M12 = (short)v[5], M20 = (short)v[6], M21 = (short)v[7], M22 = (short)v[8], Tx = v[9], Ty = v[10], Tz = v[11] };
            var target = expected.GetProperty("target"); int tx = target[0].GetInt32(), tz = target[1].GetInt32();
            string at = $"record {record} case {cases}";
            draw.Draw.Visibility(view, tx, tz);
            var chunks = expected.GetProperty("chunks").EnumerateArray().Select(static e => (short)e.GetInt32()).ToArray();
            var tiles = expected.GetProperty("tiles").EnumerateArray().Select(static e => (short)e.GetInt32()).ToArray();
            if (!chunks.SequenceEqual(draw.Draw.Chunks)) throw new Exception($"{at}: chunk words retail [{string.Join(',', chunks)}], ours [{string.Join(',', draw.Draw.Chunks)}].");
            if (!tiles.SequenceEqual(draw.Draw.Tiles)) throw new Exception($"{at}: tile words retail [{string.Join(',', tiles)}], ours [{string.Join(',', draw.Draw.Tiles)}].");
            var linked = new List<WorldMapTriangle>();
            draw.Draw.Draw(view, tx, tz, (tx >> 23, tz >> 23), expected.GetProperty("clock").GetInt32(), expected.GetProperty("phase").GetInt32(), program.Projection, expected.GetProperty("centre").GetInt32(), WorldMapTrees.Cue(draw.Map), linked);
            var rows = expected.GetProperty("triangles").EnumerateArray().Select(static p => p.EnumerateArray().Select(static e => e.GetInt64()).ToArray()).ToArray();
            if (rows.Length != linked.Count) throw new Exception($"{at}: retail linked {rows.Length} triangles, ours {linked.Count}.");
            for (int index = 0; index < rows.Length; index++)
            {
                var t = linked[index];
                long[] ours = [t.Depth >> 4, 0x24808080, t.X0, t.Y0, t.X1, t.Y1, t.X2, t.Y2, t.Clut, t.Page, t.Uv0, t.Uv1, t.Uv2];
                if (!ours.SequenceEqual(rows[index])) throw new Exception($"{at} triangle {index}: retail [{string.Join(',', rows[index])}], ours [{string.Join(',', ours)}].");
                cluts.Add(t.Clut);
            }
            cases++; triangles += rows.Length; hidden += chunks.Count(static c => c == -1);
        }
        if (cases == 0 || triangles == 0 || cluts.Count < 3) throw new Exception("The terrain cases draw nothing, or no fog.");
        Console.WriteLine($"XENO_WORLDMAP_TERRAIN_PASS records={draws.Count} cases={cases} triangles={triangles} hidden_chunks={hidden} cluts={cluts.Count} fog_rows={fogRows}");
    }
}
