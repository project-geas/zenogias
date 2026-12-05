// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The playable map's object tasks (runtime/worldmap/WorldMapSeaObjects*.cs: the list 8009a034[configuration] from slot
/// 15, every routine pair a typed task: the Thames 80087c6c / 80087fd0, the drifting object 80088570 / 80088720, the turned pair
/// 800877e0 / 80087804, the spinning pair 800879a8 / 80087a8c with its packet writer 80087904, the story object 80088b40 /
/// 80088d00, the standing cylinders 80088ea0 / 80088f1c, 80088d64 / 80088de4, 80088e1c / 80088e68 and the idle 80088f54 /
/// 80088f5c; the cylinders 8008bfd4 / 8008c040) beside the typed Yggdrasil at sea (WorldMapShip: its height over the ground
/// 80093978 and the sea surface 80093a5c at the map's draw clock, the saved cells 8008e034, the cylinder test on every accepted
/// step, the objects' exits 8008e078) against the retail tasks run by tests/validate_worldmap_sea_objects.py --export-cases: per
/// configuration and script, after the first runner pass and every frame, the ship's place, height, heading, state, shown name,
/// message, object exit, encounter step and saved cells, every object slot's state and whole record, the landmark instances
/// from 4 on (shown flag, rotation, place, parent), the instances' packet buffers, the cylinder test's hit and owner, the
/// cylinder list and count, the Thames's heading history, the campaign words +0x1844..+0x1856 and the emitter calls.</summary>
internal static class WorldMapSeaObjectsContracts
{
    private const int ShipInstances = 4;

    private static string Digest(IEnumerable<int> values)
    {
        var list = values.ToArray(); var bytes = new byte[list.Length * 4];
        for (int index = 0; index < list.Length; index++) BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * 4), list[index]);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..16];
    }

    private static int[] Instance(WorldMapLandmarkInstance i) { var r = i.Rotation; return [i.Hidden, r.M00, r.M01, r.M02, r.M10, r.M11, r.M12, r.M20, r.M21, r.M22, i.X, i.Y, i.Z, i.Parent]; }

    /// <summary>The oracle's packet buffers after 80087904 as the typed state gives them: the first filled with the oracle's
    /// pattern, then (a semi-transparent instance) each 0x28-byte packet's +7 with bit 2 and +0x16 the page, the second its copy
    /// (8003f968); else the second cleared.</summary>
    private static string Packets(WorldMapPackage map, WorldMapLandmarkInstance instance, int index)
    {
        var models = map.Section("models"); int size = BinaryPrimitives.ReadUInt16LittleEndian(models[(0x10 + instance.Model * 0x38 + 4)..]) * 0x28;
        var bytes = new byte[size * 2];
        for (int k = 0; k < size; k++) bytes[k] = (byte)(k * 13 + index * 29 + 7);
        if (instance.Packets.ModelSemi && instance.Packets.Page is int page)
        {
            ushort word = (ushort)page;
            for (int packet = 0; packet < size; packet += 0x28) { bytes[packet + 7] |= 2; BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(packet + 0x16), word); }
            Array.Copy(bytes, 0, bytes, size, size);
        }
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..16];
    }

    private static int[] Ints(JsonElement row, string key) => ContractHelpers.Ints(row, key);

    private static int _calls, _departureCalls;

    /// <summary>The object slots (state, whole record on the full rows), the instances from 4 on, the heading history, the campaign
    /// words, the cylinder list and test, and (with <paramref name="retailCalls"/>) the Thames's emitter calls against an oracle row.</summary>
    private static void Compare(string where, JsonElement row, WorldMapSeaObjectSet objects, WorldMapTravelState travel, IReadOnlyDictionary<int, List<string>>? retailCalls)
    {
        var instances = objects.Instances; var cylinders = objects.Cylinders;
        var states = objects.Tasks.Select(t => (int)t.Slot.State).ToArray();
        if (!states.SequenceEqual(Ints(row, "states"))) throw new Exception($"{where}: states [{string.Join(',', states)}], retail [{string.Join(',', Ints(row, "states"))}].");
        if (row.TryGetProperty("slot_records", out var records))
        {
            int at = 0;
            foreach (var record in records.EnumerateArray())
            {
                var retail = Convert.FromHexString(record.GetString()!); var task = objects.Tasks[at++];
                for (int offset = 0; offset < 0x80; offset++)
                    if (task.Slot.Record[offset] != retail[offset]) throw new Exception($"{where}: slot {task.SlotIndex} ({task.GetType().Name}) byte +{offset:x2} is {task.Slot.Record[offset]:x2}, retail {retail[offset]:x2}.");
            }
            int index = ShipInstances;
            foreach (var retail in row.GetProperty("instance_list").EnumerateArray())
            {
                var own = Instance(instances[index]); var theirs = retail.EnumerateArray().Select(v => v.GetInt32()).ToArray();
                if (!own.SequenceEqual(theirs)) throw new Exception($"{where}: instance {index} [{string.Join(',', own)}], retail [{string.Join(',', theirs)}].");
                index++;
            }
        }
        string slots = Digest(objects.Tasks.SelectMany(t => Enumerable.Range(0, 32).Select(w => t.Slot.Word(w * 4))));
        if (slots != row.GetProperty("slots").GetString()) throw new Exception($"{where}: object slots digest {slots}, retail {row.GetProperty("slots").GetString()}.");
        string drawn = Digest(Enumerable.Range(ShipInstances, instances.Length - ShipInstances).SelectMany(i => Instance(instances[i])));
        if (drawn != row.GetProperty("instances").GetString()) throw new Exception($"{where}: instances digest {drawn}, retail {row.GetProperty("instances").GetString()}.");
        int[] headings = objects.Thames?.Headings.Select(h => (int)h).ToArray() ?? new int[64];
        if (!headings.SequenceEqual(Ints(row, "headings"))) throw new Exception($"{where}: heading history differs.");
        int[] words = [travel.ThamesX, travel.ThamesZ, travel.ThamesRoute, travel.ThamesPlaced, travel.DriftLowX, travel.DriftX, travel.DriftLowZ, travel.DriftZ, travel.DriftPlaced, travel.DriftScriptMark];
        if (!words.SequenceEqual(Ints(row, "words"))) throw new Exception($"{where}: object words [{string.Join(',', words)}], retail [{string.Join(',', Ints(row, "words"))}].");
        if (cylinders.Count != row.GetProperty("count").GetInt32() || cylinders.Hit != row.GetProperty("hit").GetInt32() || cylinders.Owner != row.GetProperty("owner").GetInt32())
            throw new Exception($"{where}: cylinders count {cylinders.Count} hit {cylinders.Hit} owner {cylinders.Owner}, retail {row.GetProperty("count")} {row.GetProperty("hit")} {row.GetProperty("owner")}.");
        int entry = 0;
        foreach (var retail in row.GetProperty("cylinders").EnumerateArray())
        {
            var c = cylinders.Entries[entry++]; var e = retail.EnumerateArray().Select(v => v.GetInt32()).ToArray();
            if (c.Owner != e[0] || c.X != e[1] || c.Y != e[2] || c.Z != e[3] || c.Height != e[4] || c.Radius != e[5]) throw new Exception($"{where}: cylinder {entry - 1} {c}, retail [{string.Join(',', e)}].");
        }
        if (retailCalls == null) return;
        foreach (var task in objects.Tasks)
        {
            var own = task is WorldMapThames thames ? thames.Calls.Select(call => $"{call.Routine:x8}({string.Join(',', call.Arguments)})").ToList() : new List<string>();
            var theirs = retailCalls.GetValueOrDefault(task.SlotIndex) ?? new List<string>();
            if (!own.SequenceEqual(theirs)) throw new Exception($"{where}: slot {task.SlotIndex} calls [{string.Join(' ', own)}], retail [{string.Join(' ', theirs)}].");
            _calls += own.Count;
        }
    }

    private static Dictionary<int, List<string>> Calls(JsonElement row)
    {
        var result = new Dictionary<int, List<string>>();
        foreach (var slot in row.GetProperty("calls").EnumerateObject())
            result[int.Parse(slot.Name)] = slot.Value.EnumerateArray().Select(call => { var v = call.EnumerateArray().Select(x => x.GetInt64()).ToArray(); return $"{v[0]:x8}({string.Join(',', v.Skip(1))})"; }).ToList();
        return result;
    }

    public static void Run(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        var kinds = new SortedSet<string>(); int resumes = 0, reboardRise = -1;
        int cases = 0, frames = 0, hits = 0, exits = 0, calls = 0, shipCalls = 0, refusedShipCalls = 0, semi = 0, semiPrimitives = 0; var semiCorners = new SortedSet<int>(); var configurations = new SortedSet<int>(); var routines = new SortedSet<string>();
        foreach (var expected in document.RootElement.EnumerateArray())
        {
            string name = expected.GetProperty("name").GetString()!; int configuration = expected.GetProperty("configuration").GetInt32(), progress = expected.GetProperty("progress").GetInt32();
            var map = WorldMapPackage.Load(set, 1, configuration, program); var rules = map.Controls ?? throw new Exception("The map has no control rules.");
            string kind = expected.TryGetProperty("kind", out var kindElement) ? kindElement.GetString()! : "sea";
            if (kind is "departure" or "reboard")
            {
                frames += kind == "departure" ? Departure(map, expected, name, progress) : Reboard(map, expected, name, progress, ref reboardRise);
                foreach (var pair in expected.GetProperty("pairs").EnumerateArray()) routines.Add($"{(uint)pair[0].GetInt64():x8}/{(uint)pair[1].GetInt64():x8}");
                kinds.Add(kind); cases++; configurations.Add(configuration); continue;
            }
            kinds.Add(kind);
            var placed = expected.GetProperty("placed").EnumerateArray().Select(v => (ushort)v.GetInt32()).ToArray();
            var travel = new WorldMapTravelState { Flags = 0x4002, ThamesX = placed[0], ThamesZ = placed[1], ThamesRoute = placed[2], ThamesPlaced = placed[3] };
            var drifted = expected.GetProperty("drifted").EnumerateArray().Select(v => (ushort)v.GetInt32()).ToArray();
            (travel.DriftLowX, travel.DriftX, travel.DriftLowZ, travel.DriftZ, travel.DriftPlaced, travel.DriftScriptMark) = (drifted[0], drifted[1], drifted[2], drifted[3], drifted[4], drifted[5]);
            var objects = WorldMapSeaObjectSet.Start(map, travel, progress) ?? throw new Exception($"{name}: configuration {configuration} lists no objects.");
            var pairs = expected.GetProperty("pairs").EnumerateArray().Select(p => ((uint)p[0].GetInt64(), (uint)p[1].GetInt64())).ToArray();
            var mine = objects.Tasks.Select(t => (t.Slot.Init, t.Slot.Update)).ToArray();
            if (!mine.SequenceEqual(pairs)) throw new Exception($"{name}: tasks {string.Join(',', mine)}, retail {string.Join(',', pairs)}.");
            foreach (var (init, update) in pairs) routines.Add($"{init:x8}/{update:x8}");
            if (objects.Tasks.Select(t => t.SlotIndex).First() != 15) throw new Exception($"{name}: the objects do not start at slot 15.");
            var instances = objects.Instances; var cylinders = objects.Cylinders;
            var start = expected.GetProperty("start");
            var ship = new WorldMapShip(map, rules, 5, 2, start.GetProperty("x").GetInt32(), start.GetProperty("z").GetInt32(), start.GetProperty("heading").GetInt32()) { Cylinders = cylinders };
            // The previous module's 1f8000aa the oracle was seeded with (--scratch-y), as the map's entry hands it to the ship.
            if (expected.TryGetProperty("scratch_seed", out var seed)) ship.EnterScratch(seed.GetInt32());
            ship.Store(travel);
            if (ship.Y != start.GetProperty("y").GetInt32()) throw new Exception($"{name}: ship height {ship.Y:x}, retail {start.GetProperty("y").GetInt32():x}.");
            var surface = new WorldMapSurfaceClock(map.Program);
            var initial = expected.GetProperty("initial");
            if (initial.GetProperty("calls").EnumerateObject().Any(slot => slot.Value.GetArrayLength() != 0)) throw new Exception($"{name}: an init made calls.");
            Compare($"{name} init", initial, objects, travel, null);
            void ComparePackets(string where, JsonElement retail)
            {
                int index = 0;
                foreach (var digest in retail.EnumerateArray())
                {
                    string own = Packets(map, objects.Instances[index], index);
                    if (own != digest.GetString()) throw new Exception($"{where}: instance {index} packets {own}, retail {digest.GetString()}.");
                    index++;
                }
            }
            ComparePackets($"{name} init", initial.GetProperty("packets"));
            // The draw (WorldMapTasks.SemiTransparent) gives such an instance's model blend rate 3 and keeps the model's page origin
            // and depth: every primitive of its block is textured, not yet semi-transparent, on the page the writer names apart from
            // the rate bits 5..6.
            var model = Xeno.Disc.FieldModelDecoder.Decode(map.Section("models").ToArray());
            foreach (var instance in instances.Where(i => i.Packets.ModelSemi))
            {
                var block = model.Blocks[instance.Model]; int word = instance.Packets.Page!.Value;
                foreach (var primitive in block.Primitives)
                    if (!primitive.Textured || primitive.SemiTransparent || (primitive.TexturePage & ~0x60) != (word & ~0x60))
                        throw new Exception($"{name}: model {instance.Model} primitive {primitive.Command:x8} (page {primitive.TexturePage:x}, semi {primitive.SemiTransparent}, corners {primitive.Corners}) is not drawn as the packet writer's page {word:x} with only the rate changed.");
                semi++; semiPrimitives += block.Primitives.Length; semiCorners.UnionWith(block.Primitives.Select(p => p.Corners));
            }
            int frame = 0;
            foreach (var row in expected.GetProperty("frames").EnumerateArray())
            {
                int G(string key) => row.GetProperty(key).GetInt32();
                string where = $"{name} frame {frame}";
                if (kind == "battle" && frame == expected.GetProperty("battle_frame").GetInt32())
                {
                    // The battle return: the set-up's resume branch over the kept object slots (WorldMapEncounters.ResumeSeaObjects).
                    objects.Resume();
                    var returned = expected.GetProperty("returned");
                    var mineResumed = objects.Tasks.Where(t => t.Slot.State == 0).Select(t => $"{t.SlotIndex}:{t.Slot.Init:x8}").ToArray();
                    var retailResumed = returned.GetProperty("resumed").EnumerateArray().Select(r => $"{r[0].GetInt32()}:{(uint)r[1].GetInt64():x8}").ToArray();
                    if (!mineResumed.SequenceEqual(retailResumed)) throw new Exception($"{where}: resume inits [{string.Join(',', mineResumed)}], retail [{string.Join(',', retailResumed)}].");
                    resumes += mineResumed.Length;
                    Compare($"{where} return", returned, objects, travel, null);
                    ComparePackets($"{where} return", returned.GetProperty("packets"));
                }
                // After the return the runner passes the ship's slot through its resume init 8008e4f4 once instead of the update
                // (WorldMapShip.Resume: the ship stands that frame and makes no emitter call).
                if (row.TryGetProperty("ship_resumed", out var resumed) && resumed.GetInt32() == 1) ship.Resume(travel.TravelMode(false));
                else ship.Frame(G("held"), G("pressed"), 0, surface, travel);
                objects.Advance(objects.Frame(travel, progress)); surface.Advance();
                if (ship.X != G("x") || ship.Z != G("z") || ship.Y != G("y") || ship.Heading != G("heading") || ship.State != G("state"))
                    throw new Exception($"{where}: ship ({ship.X},{ship.Y},{ship.Z}) h{ship.Heading:x} state {ship.State}, retail ({G("x")},{G("y")},{G("z")}) h{G("heading"):x} state {G("state")}.");
                if (ship.ShownName != G("shown") || ship.Message != G("message")) throw new Exception($"{where}: shown {ship.ShownName} message {ship.Message}, retail {G("shown")} {G("message")}.");
                uint record = row.GetProperty("exit_record").GetUInt32();
                bool objectExit = record is 0x8009b6c4 or 0x8009b6d4;
                if (objectExit != (ship.ObjectExit != null)) throw new Exception($"{where}: object exit {ship.ObjectExit}, retail record {record:x8}.");
                if ((ship.Stepped ? 1 : 0) != G("stepped")) throw new Exception($"{where}: encounter step {ship.Stepped}, retail {G("stepped")}.");
                int[] saved = [travel.YggdrasilX, travel.YggdrasilY, travel.YggdrasilZ, travel.YggdrasilHeading];
                if (!saved.SequenceEqual(Ints(row, "saved"))) throw new Exception($"{where}: saved cells [{string.Join(',', saved)}], retail [{string.Join(',', Ints(row, "saved"))}].");
                Compare(where, row, objects, travel, Calls(row));
                // The Yggdrasil task's emitter calls (8008ef4c..8008f9f4) against the retail log; a start the ship refused
                // (WorldMapShip.StaleSpray) is the retail spray start at the scratch place it did not write.
                var ownShip = ship.Calls.Select(call => $"{call.Routine:x8}({string.Join(',', call.Arguments)})").ToList();
                var retailShip = row.GetProperty("ship_calls").EnumerateArray().Select(call => { var v = call.EnumerateArray().Select(x => x.GetInt64()).ToArray(); return $"{v[0]:x8}({string.Join(',', v.Skip(1))})"; }).ToList();
                foreach (var _ in ship.Refused)
                {
                    // Refused only where retail's y (1f8000aa) holds no map routine's write (the sandbox's untouched scratch pad
                    // stands for the previous module's); x and z are 80094a5c's destination cells either way.
                    int at = retailShip.FindIndex(call => call.StartsWith("80089160(3,", StringComparison.Ordinal));
                    if (at < 0) throw new Exception($"{where}: the ship refused a spray start retail did not make.");
                    if (G("scratch_y_written") != 0) throw new Exception($"{where}: the ship refused the spray start, but a map routine had written 1f8000aa.");
                    var args = retailShip[at][9..^1].Split(',').Select(int.Parse).ToArray();
                    if (args[2] != ship.StaleCells.X || args[4] != ship.StaleCells.Z) throw new Exception($"{where}: the refused spray's cells ({ship.StaleCells.X},{ship.StaleCells.Z}), retail ({args[2]},{args[4]}).");
                    retailShip.RemoveAt(at); refusedShipCalls++;
                }
                if (!ownShip.SequenceEqual(retailShip)) throw new Exception($"{where}: ship calls [{string.Join(' ', ownShip)}], retail [{string.Join(' ', retailShip)}].");
                shipCalls += ownShip.Count;
                if (cylinders.Hit != 0) hits++; if (objectExit) exits++;
                frame++; frames++;
            }
            ComparePackets($"{name} end", expected.GetProperty("final_packets"));
            cases++; configurations.Add(configuration);
        }
        Console.WriteLine($"XENO_WORLDMAP_SEA_OBJECTS_PASS cases={cases} kinds={string.Join(',', kinds)} frames={frames} resume_inits={resumes} reboard_rise_frame={reboardRise} hit_frames={hits} object_exit_frames={exits} calls={calls + _calls} ship_emitter_calls={shipCalls} ship_refused={refusedShipCalls} departure_ship_calls={_departureCalls} semi_transparent_instances={semi} semi_transparent_primitives={semiPrimitives} corners={string.Join('/', semiCorners)} configurations={string.Join(',', configurations)} routines={string.Join(',', routines)}");
    }
    /// <summary>The scripted departure (WorldMapEncounters.BeginDeparture / AdvanceDeparture with the object tasks after the
    /// ship) against a departure row set: the ship's place, heading, state and saved cells (+0x182e the height), the objects.</summary>
    private static int Departure(WorldMapPackage map, JsonElement expected, string name, int progress)
    {
        var world = new XenoWorld(); var travel = world.WorldMap; travel.Flags = 0x4002; world.Variables.Write(0, progress);
        var start = expected.GetProperty("start"); travel.YggdrasilHeading = (ushort)start.GetProperty("heading").GetInt32();
        var owner = new WorldMapEncounters(map, false);
        var place = new WorldMapArrivalPlace(start.GetProperty("x").GetInt32() << 12, null, start.GetProperty("z").GetInt32() << 12, travel.YggdrasilHeading, WorldMapArrivalSource.SavedPlace);
        owner.BeginDeparture(world, 3, place);
        var objects = owner.SeaObjects ?? throw new Exception($"{name}: the departure started no object tasks.");
        var ship = owner.Departure!;
        int[] Saved() => [travel.YggdrasilX, travel.YggdrasilY, travel.YggdrasilZ, travel.YggdrasilHeading];
        if (!Saved().SequenceEqual(Ints(start, "saved"))) throw new Exception($"{name}: saved cells after the init [{string.Join(',', Saved())}], retail [{string.Join(',', Ints(start, "saved"))}].");
        Compare($"{name} init", expected.GetProperty("initial"), objects, travel, null);
        int frame = 0;
        foreach (var row in expected.GetProperty("frames").EnumerateArray())
        {
            string where = $"{name} frame {frame}"; int G(string key) => row.GetProperty(key).GetInt32();
            bool done = owner.AdvanceDeparture(world);
            if (ship.X != G("x") || ship.Z != G("z") || ship.Heading != G("heading") || ship.State != G("state") || ship.Y != G("y") || done != (G("done") == 1))
                throw new Exception($"{where}: departure ({ship.X},{ship.Y},{ship.Z}) h{ship.Heading:x} state {ship.State:x} done {done}, retail ({G("x")},{G("y")},{G("z")}) h{G("heading"):x} state {G("state"):x} done {G("done")}.");
            if (!Saved().SequenceEqual(Ints(row, "saved"))) throw new Exception($"{where}: saved cells [{string.Join(',', Saved())}], retail [{string.Join(',', Ints(row, "saved"))}].");
            Compare(where, row, objects, travel, Calls(row));
            // 8008fe44..8008fe8c: the departure's wake start every frame.
            var own = ship.Calls.Select(call => $"{call.Routine:x8}({string.Join(',', call.Arguments)})").ToList();
            var retail = row.GetProperty("ship_calls").EnumerateArray().Select(call => { var v = call.EnumerateArray().Select(x => x.GetInt64()).ToArray(); return $"{v[0]:x8}({string.Join(',', v.Skip(1))})"; }).ToList();
            if (!own.SequenceEqual(retail)) throw new Exception($"{where}: departure calls [{string.Join(' ', own)}], retail [{string.Join(' ', retail)}].");
            _departureCalls += own.Count;
            frame++;
        }
        return frame;
    }

    /// <summary>The Gears' re-board beside the objects (WorldMapEncounters.BeginGears / AdvanceControl, the one owner of the
    /// Gears, the parked ship and the object tasks) against the retail runner over tasks 1..7 and the object slots: the ship's
    /// place and state, the board and the rise, and every object row before, during and after it.</summary>
    private static int Reboard(WorldMapPackage map, JsonElement c, string name, int progress, ref int riseFrame)
    {
        int I(JsonElement row, int index) => row[index].GetInt32();
        var world = new XenoWorld(); var ids = c.GetProperty("ids"); var members = new int[3];
        for (int slot = 0; slot < 3; slot++) { members[slot] = I(ids, slot); world.Roster.AddInactive(new CharacterState(members[slot])); }
        world.Roster.SetActive(members);
        for (int slot = 0; slot < 3; slot++) { var member = world.PartyRecord(slot)!; world.AssignGear(member, member.Id); member.Mounted = true; }
        var words = c.GetProperty("words");
        for (int slot = 0; slot < 3; slot++) for (int part = 0; part < 3; part++) world.Variables.Write(WorldMapEncounters.GearWords + slot * 6 + part * 2, I(words[slot], part));
        world.Variables.Write(0, progress);
        var ygg = c.GetProperty("yggdrasil"); var travel = world.WorldMap;
        travel.Flags = (ushort)c.GetProperty("flags").GetInt32(); travel.YggdrasilX = (ushort)I(ygg, 0); travel.YggdrasilY = (ushort)I(ygg, 1); travel.YggdrasilZ = (ushort)I(ygg, 2); travel.YggdrasilHeading = (ushort)I(ygg, 3);
        var placeRow = c.GetProperty("place");
        var place = new WorldMapArrivalPlace(I(placeRow, 0), 0, I(placeRow, 1), c.GetProperty("heading").GetInt32(), WorldMapArrivalSource.SavedPlace);
        var owner = new WorldMapEncounters(map, false) { Arrival = place };
        owner.BeginGears(world, place);
        var objects = owner.SeaObjects ?? throw new Exception($"{name}: the Gears' arrival started no object tasks.");
        var ship = owner.Ship ?? throw new Exception($"{name}: no parked Yggdrasil.");
        if (!ReferenceEquals(ship.Cylinders, objects.Cylinders)) throw new Exception($"{name}: the ship and the objects keep two cylinder lists (8009be6c is one).");
        var frames = c.GetProperty("frames"); int count = 0, boarded = -1;
        for (int frame = 0; frame < frames.GetArrayLength(); frame++)
        {
            var f = frames[frame]; string where = $"{name} frame {frame}";
            if (frame > 0)
            {
                var happened = owner.AdvanceControl(world, f.GetProperty("held").GetInt32(), f.GetProperty("pressed").GetInt32(), 0, false);
                if (happened == WorldMapShipEvent.Boarded) boarded = frame;
            }
            var s = f.GetProperty("tasks")[6]; int phase = I(s, 1) == 0 ? 1 : I(s, 1);
            if (ship.X != I(s, 4) || ship.Z != I(s, 6) || ship.State != phase) throw new Exception($"{where}: ship ({ship.X},{ship.Z}) state {ship.State:x}, retail {s}.");
            if (ship.State == 3 && riseFrame < 0) riseFrame = frame;
            Compare(where, f.GetProperty("objects"), objects, travel, null);
            count++;
        }
        if (boarded < 0 || !owner.Aboard || ship.State != 3) throw new Exception($"{name}: the re-board did not end aboard in state 3.");
        return count;
    }
}
