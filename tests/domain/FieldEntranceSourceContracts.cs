// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.Domain;

internal static class FieldEntranceSourceContracts
{
    private sealed record NativeRow(int Field, int Entry, int X, int Z, int Layer, int Heading, int Facing, int Get6, int Get8, int Declared);

    public static void Run(string cases, string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        var rows = JsonSerializer.Deserialize<NativeRow[]>(File.ReadAllText(cases), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("No original entrance rows.");
        Check(rows.Length > 0, "empty native entrance contract");
        foreach (var test in rows)
        {
            byte[] script = FieldArchive.Load(disc, test.Field).Script;
            var declared = FieldSceneSource.Entrances(script);
            Check(declared.Count == test.Declared, "native raw read expanded declared metadata");
            Check(FieldSceneSource.TryEntrance(script, test.Entry, out var row), "native table marker was lost");
            Check(row.X == test.X && row.Z == test.Z && row.Layer == test.Layer, $"native raw placement differs: field {test.Field}, entry {test.Entry}");
            int Variable(int address) => address switch { 6 => test.Get6, 8 => test.Get8, _ => throw new Exception("Unexpected entrance variable") };
            Check(FieldEntranceView.Heading(row.Camera, Variable) == test.Heading && FieldEntranceView.Facing(row.Facing, Variable) == test.Facing,
                $"native camera/facing differs: field {test.Field}, entry {test.Entry}");
            for (int index = 0; index < declared.Count; index++)
                Check(FieldSceneSource.TryEntrance(script, index, out var ordinary) && ordinary == declared[index], "declared entrance changed");

            int code = 0x84 + 64 * BinaryPrimitives.ReadInt32LittleEndian(script.AsSpan(0x80));
            int last = (script.Length - 7 - code - 1) / 7;
            Check(FieldSceneSource.TryEntrance(script, last, out _), "last complete source row was rejected");
            Reject(() => FieldSceneSource.TryEntrance(script, last + 1, out _));
            Reject(() => FieldSceneSource.TryEntrance(script, int.MaxValue, out _));
            Reject(() => FieldSceneSource.TryEntrance(script, int.MinValue, out _));
            byte[] noTable = (byte[])script.Clone(); noTable[code] = 0;
            Check(!FieldSceneSource.TryEntrance(noTable, test.Entry, out _), "non-ff code was treated as an entrance table");
            if (test.Entry >= declared.Count)
            {
                int end = code + 1 + 7 * test.Entry + 7;
                Reject(() => FieldSceneSource.TryEntrance(script[..(end - 1)], test.Entry, out _));
            }
        }
        OffBodyPhysics(disc);
        Check(rows.Any(r => r.Entry >= r.Declared && r.Layer == 255), "missing original off-actor raw-layer case");
        Check(rows.Any(r => r.Entry >= 0 && r.Entry < r.Declared), "missing ordinary declared-row case");
        Console.WriteLine($"FIELD_ENTRANCE_SOURCE_PASS native_rows={rows.Length} declared_metadata=1 raw_layer=1 camera_facing=1 source_bounds=1");
    }

    private static void OffBodyPhysics(XenoDisc disc)
    {
        var archive = FieldArchive.Load(disc, 612); var mesh = new FieldWalkmesh(archive.Walkmesh);
        var at = new Fixed3(13894 << 16, 0, 29952 << 16);
        (FieldInterpreter Vm, UnboundFieldHost Host) Make()
        {
            var host = new UnboundFieldHost { ControlledActor = 1, Walkmesh = mesh };
            host.Positions[1] = at; host.Layers[1] = 255;
            var vm = new FieldInterpreter(new FieldScript(archive.Script), new FieldVariableBank(new ScriptVariables(), new ScriptVariables()), host);
            vm.Entities[1].Flags0 = 0x24431; vm.Entities[1].Flags4 = 0x04100400; vm.Entities[1].ObjectFlags = 0x260;
            host.Actor(1).Carrier = 0xff;
            return (vm, host);
        }
        var stable = Make();
        for (int frame = 0; frame < 3; frame++) stable.Vm.Commit(1, int.MaxValue, 0);
        Check(stable.Host.ActorPosition(1) == at && stable.Host.ActorLayer(1) == 255 && stable.Vm.Entities[1].Flags0 == 0x24431 &&
            stable.Vm.Entities[1].Flags4 == 0x04100400 && stable.Vm.Entities[1].ObjectFlags == 0x260,
            "OFF raw-row physics changed native stable placement/flags");
        void RejectBody(Action<FieldInterpreter, UnboundFieldHost> change)
        {
            var test = Make(); change(test.Vm, test.Host);
            try { test.Vm.Commit(1, int.MaxValue, 0); }
            catch (FieldScriptException) { return; }
            throw new Exception("Invalid-layer physics bypassed a required body guard");
        }
        RejectBody((v, h) => v.Entities[1].Flags0 &= ~1u);
        RejectBody((v, h) => v.Entities[1].Flags4 &= ~0x100000u);
        RejectBody((v, h) => v.Entities[1].ObjectFlags &= unchecked((ushort)~0x20));
        RejectBody((v, h) => h.Actor(1).Velocity = new(1, 0, 0));
        RejectBody((v, h) => h.Actor(1).Motion40 = new(0, 0, 1));
        RejectBody((v, h) => h.Actor(1).Lift = 1);
        RejectBody((v, h) => h.Actor(1).Fall = 1);
        RejectBody((v, h) => h.Actor(1).ModelSpeed = 1);
        RejectBody((v, h) => h.Actor(1).ObjectC = 1);
        RejectBody((v, h) => h.Actor(1).Object14 = 1);
        RejectBody((v, h) => h.Actor(1).Carrier = 0);
        var floor = mesh.Layers[0]; var t = floor.Triangles[0];
        int x = (floor.Vertices[t.A * 3] + floor.Vertices[t.B * 3] + floor.Vertices[t.C * 3]) / 3;
        int z = (floor.Vertices[t.A * 3 + 2] + floor.Vertices[t.B * 3 + 2] + floor.Vertices[t.C * 3 + 2]) / 3;
        Check(floor.Surface(x, z, out int height) >= 0, "physics negative case has no real surface");
        RejectBody((v, h) => h.Positions[1] = new(x << 16, 0, z << 16));
        var ordinary = Make(); ordinary.Host.Positions[1] = new(x << 16, height << 16, z << 16); ordinary.Host.Layers[1] = 0;
        ordinary.Vm.LocateSurface(1); ordinary.Vm.ActorsSettled = true;
        var normalPosition = ordinary.Host.ActorPosition(1); ordinary.Vm.Commit(1, int.MaxValue, 0);
        Check(ordinary.Host.ActorLayer(1) == 0 && ordinary.Host.ActorPosition(1) == normalPosition, "ordinary stationary physics changed");
        Console.WriteLine("FIELD_OFF_BODY_BOUNDARY_PASS native_stability=1 strict_negative_guards=12 ordinary_layer=1");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new Exception("Entrance lookup accepted bytes outside the source script");
    }
    private static void Check(bool okay, string message) => ContractHelpers.Require(okay, message);
}
