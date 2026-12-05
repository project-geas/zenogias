// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>The cases of retail_mover_cases.py: the walk step (FieldWalkSurface.Step: 8007bac0 / 8007b814) and the move
/// (FieldInterpreter.Commit: 80084a40) for actor 0 on a real field walkmesh, every word they write compared.</summary>
internal static class MoverCases
{
    private const int ActorCount = 4;

    public static int Run(string path, string disc)
    {
        Xeno.Battling.BattlingArctangent arctangent;
        using (var image = Xeno.Disc.XenoDisc.OpenImage(disc)) arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(image.Executable());
        using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(path));
        var raw = new Dictionary<string, byte[]>();
        foreach (var mesh in document.RootElement.GetProperty("walkmeshes").EnumerateObject()) raw[mesh.Name] = Convert.FromHexString(mesh.Value.GetString()!);
        int passed = 0, failed = 0, gap = 0, gapSteps = 0;
        var kinds = new SortedDictionary<string, (int Pass, int Fail)>();
        int number = -1;
        foreach (var item in document.RootElement.GetProperty("cases").EnumerateArray())
        {
            number++;
            string kind = item.GetProperty("kind").GetString()!;
            if (kind == "jump") continue;                                                              // JumpCases
            string label = kind + (item.GetProperty("target").ValueKind == JsonValueKind.String ? ":" + item.GetProperty("target").GetString()!.Split(':')[0] : "");
            string? mismatch;
            try { mismatch = Compare(item, raw, arctangent); }
            catch (Exception error) { mismatch = "threw " + error.Message + (Environment.GetEnvironmentVariable("FIELDVM_TRACE") == "1" ? error.StackTrace : ""); }
            if (item.GetProperty("target").ValueKind == JsonValueKind.String && item.GetProperty("target").GetString() == "gap") { gap++; if (mismatch == null && item.GetProperty("after").GetProperty("result").GetInt32() == 0) gapSteps++; }
            var tally = kinds.GetValueOrDefault(label);
            if (mismatch == null) { passed++; tally.Pass++; }
            else { failed++; tally.Fail++; if (failed <= 10) Console.WriteLine($"MISMATCH #{number} {label} field {item.GetProperty("actor").GetProperty("field").GetString()}: {mismatch}"); }
            kinds[label] = tally;
        }
        Console.WriteLine($"retail mover cases: {passed} match, {failed} differ ({string.Join(" ", kinds.Select(k => $"{k.Key}:{k.Value.Pass}/{k.Value.Pass + k.Value.Fail}"))}); field 15 gap: {gapSteps} of {gap} steps taken as retail takes them");
        int jumpsFailed = JumpCases.Run(document.RootElement, raw, disc, arctangent, out string jumps);
        Console.WriteLine(jumps);
        return failed == 0 && jumpsFailed == 0 ? 0 : 1;
    }

    private static int[] Ints(JsonElement e) => EncounterCases.Ints(e);

    private static string? Compare(JsonElement item, Dictionary<string, byte[]> raw, Xeno.Battling.BattlingArctangent arctangent)
    {
        var a = item.GetProperty("actor"); var after = item.GetProperty("after");
        var mesh = new Xeno.Disc.FieldWalkmesh(raw[a.GetProperty("field").GetString()!]);   // fresh: 80 never runs here
        var file = new byte[FieldScript.EntryTable + ActorCount * 64 + 0x400];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FieldScript.ActorCountOffset), ActorCount);
        var bank = new FieldVariableBank(new ScriptVariables(0, 0x400), new ScriptVariables(0x400, 0x400));
        var host = new UnboundFieldHost(new[] { 0, 1, 2 }) { Atan2 = arctangent.Atan2, ControlledActor = a.GetProperty("controlled").GetInt32() };
        host.Walkmesh = mesh; host.PartyActorsSuspended = a.GetProperty("suspended").GetInt32() != 0; host.MoveMask = 0x1234;
        var vm = new FieldInterpreter(new FieldScript(file), bank, host) { ActorsSettled = true };
        vm.Trail.KeepUp = (byte)a.GetProperty("keep_up").GetInt32();
        var entity = vm.Entities[0]; var actor = host.Actor(0);
        entity.Flags0 = a.GetProperty("flags0").GetUInt32(); entity.Flags4 = a.GetProperty("flags4").GetUInt32();
        var triangles = Ints(a.GetProperty("triangles")); for (int l = 0; l < 4; l++) actor.Triangles[l] = (short)triangles[l];
        int layer = a.GetProperty("layer").GetInt32(); host.SetActorLayer(0, layer);
        actor.Material = (int)a.GetProperty("material").GetUInt32(); actor.Height = (ushort)a.GetProperty("height").GetInt32();
        var p = Ints(a.GetProperty("position")); var position = new Fixed3(p[0], p[1], p[2]); host.Positions[0] = position; actor.Located = position;
        var n = Ints(a.GetProperty("normal")); host.Normals[0] = (n[0], n[1], n[2]);
        actor.WalkHeight = (short)a.GetProperty("walk_height").GetInt32(); actor.Carrier = (byte)a.GetProperty("carrier").GetInt32();
        actor.Elevation = (short)a.GetProperty("elevation").GetInt32(); actor.Fall = a.GetProperty("fall").GetInt32();
        actor.Lift = a.GetProperty("lift").GetInt32(); actor.Gravity = a.GetProperty("gravity").GetInt32(); actor.Ground = (short)a.GetProperty("model_ground").GetInt32();
        var s = Ints(a.GetProperty("step")); var step = new Fixed3(s[0], s[1], s[2]);

        // The walk step, as 80082bb8 hands it over (a zeroed wall-edge buffer, as the oracle's).
        var surface = vm.WalkSurface!;
        var body = new FieldWalkSurface.Body
        {
            Flags0 = entity.Flags0, Flags4 = entity.Flags4, Layer = layer, Position = position, Velocity = actor.Velocity,
            WalkHeight = actor.WalkHeight, Elevation = actor.Elevation, Material = actor.Material,
        };
        Array.Copy(actor.Triangles, body.Triangles, 4);
        var edge = default(FieldWalkSurface.Edge);
        int result = surface.Step(body, ref step, a.GetProperty("direction").GetInt32(), a.GetProperty("ground").GetBoolean(), host.PartyActorsSuspended, ref edge);
        entity.Flags0 = body.Flags0; actor.WalkHeight = body.WalkHeight;
        if (result != after.GetProperty("result").GetInt32()) return $"walk ({(a.GetProperty("ground").GetBoolean() ? "8007bac0" : "8007b814")}) retail {after.GetProperty("result").GetInt32()}, runtime {result}";
        var rs = Ints(after.GetProperty("step"));
        if (rs[0] != step.X || rs[1] != step.Y || rs[2] != step.Z) return $"walk step retail ({rs[0]:x},{rs[1]:x},{rs[2]:x}), runtime ({step.X:x},{step.Y:x},{step.Z:x})";
        var walked = after.GetProperty("walk");
        if (walked.GetProperty("flags0").GetUInt32() != entity.Flags0) return $"walk +0 retail {walked.GetProperty("flags0").GetUInt32():x}, runtime {entity.Flags0:x}";
        if (walked.GetProperty("walk_height").GetInt32() != actor.WalkHeight) return $"walk +0x72 retail {walked.GetProperty("walk_height").GetInt32()}, runtime {actor.WalkHeight}";
        if (!after.TryGetProperty("commit", out _)) return null;

        actor.Velocity = step;
        vm.Commit(0, a.GetProperty("carrier_top").GetInt32(), a.GetProperty("count").GetInt32());
        var m = after.GetProperty("moved");
        var at = host.Positions[0]; var mp = Ints(m.GetProperty("position"));
        if (mp[0] != at.X || mp[1] != at.Y || mp[2] != at.Z) return $"move +0x20 retail ({mp[0]:x},{mp[1]:x},{mp[2]:x}), runtime ({at.X:x},{at.Y:x},{at.Z:x})";
        if (m.GetProperty("flags0").GetUInt32() != entity.Flags0) return $"move +0 retail {m.GetProperty("flags0").GetUInt32():x}, runtime {entity.Flags0:x}";
        var mt = Ints(m.GetProperty("triangles"));
        if (!mt.SequenceEqual(actor.Triangles.Select(t => (int)t))) return $"move +8 retail [{string.Join(',', mt)}], runtime [{string.Join(',', actor.Triangles)}]";
        if (m.GetProperty("layer").GetInt32() != host.ActorLayer(0)) return $"move +0x10 retail {m.GetProperty("layer").GetInt32()}, runtime {host.ActorLayer(0)}";
        if ((int)m.GetProperty("material").GetUInt32() != actor.Material) return $"move +0x14 retail {m.GetProperty("material").GetUInt32():x}, runtime {actor.Material:x}";
        var mn = Ints(m.GetProperty("normal")); var hn = host.Normals[0];
        if (mn[0] != hn.X || mn[1] != hn.Y || mn[2] != hn.Z) return $"move +0x50 retail ({mn[0]},{mn[1]},{mn[2]}), runtime {hn}";
        if (m.GetProperty("walk_height").GetInt32() != actor.WalkHeight) return $"move +0x72 retail {m.GetProperty("walk_height").GetInt32()}, runtime {actor.WalkHeight}";
        if (m.GetProperty("carrier").GetInt32() != actor.Carrier) return $"move +0x74 retail {m.GetProperty("carrier").GetInt32():x}, runtime {actor.Carrier:x}";
        if (m.GetProperty("fall").GetInt32() != actor.Fall) return $"move +0xf0 retail {m.GetProperty("fall").GetInt32():x}, runtime {actor.Fall:x}";
        if (m.GetProperty("lift").GetInt32() != actor.Lift) return $"move model +0x10 retail {m.GetProperty("lift").GetInt32():x}, runtime {actor.Lift:x}";
        if (m.GetProperty("ground").GetInt32() != actor.Ground) return $"move model +0x84 retail {m.GetProperty("ground").GetInt32()}, runtime {actor.Ground}";
        if (m.GetProperty("mask").GetInt32() != host.MoveMask) return $"800adb00 retail {m.GetProperty("mask").GetInt32():x}, runtime {host.MoveMask:x}";
        return null;
    }
}
