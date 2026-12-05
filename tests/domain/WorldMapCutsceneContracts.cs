// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The typed cutscene modes (runtime/worldmap/WorldMapCutscene.cs) against the retail program run by
/// tests/validate_worldmap_cutscenes.py --export-cases: per mode and pad script the set-up's task list, then every frame
/// every task slot's whole 0x80-byte record and the program's shared words (angles, camera record, up vector, focus, target,
/// distance, fader step and blend, fading, frame hook, draw clock, loop enabled, exit code), then the free routine's
/// destination. The program is the installed disc's.</summary>
internal static class WorldMapCutsceneContracts
{
    private static WorldMapPackage GetPackage(Xeno.Disc.XenoDiscSet set, WorldMapProgram program, System.Collections.Generic.Dictionary<int, WorldMapPackage> packages, int record) =>
        packages.TryGetValue(record, out var package) ? package : packages[record] = WorldMapPackage.Load(set, 1, record, program);

    public static void Run(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        var packages = new System.Collections.Generic.Dictionary<int, WorldMapPackage>();
        WorldMapPackage Package(int mode) => GetPackage(set, program, packages, program.MapRecord(mode, 0));
        int cases = 0, frames = 0, slots = 0, instanceRecords = 0, calls = 0, effectFrames = 0, drawFrames = 0, packetFrames = 0, writtenFrames = 0, cloudFrames = 0, cloudQuads = 0; long liveParticles = 0, drawnPackets = 0; var modes = new System.Collections.Generic.SortedSet<int>();
        foreach (var expected in document.RootElement.EnumerateArray())
        {
            int mode = expected.GetProperty("mode").GetInt32(); string script = expected.GetProperty("script").GetString()!;
            var map = WorldMapCutscene.Start(program, mode, Package(mode), expected.GetProperty("arrival").GetInt32());
            // The kernel generator 8003fa38: the campaign's one generator started at the oracle's seed word 8005a1fc.
            var world = new XenoWorld { RandomSeed = expected.GetProperty("seed").GetUInt32() }; map.Random = world.NextRandom;
            // 800863e0 (the set-up's clouds, drawn from the same generator): as WorldMapTasks.StartCutscene starts them.
            map.StartClouds(world.NextRandom);
            if (map.Routines.Update != expected.GetProperty("setup").GetUInt32() || map.Routines.Free != expected.GetProperty("free").GetUInt32()) throw new Exception($"Mode {mode}: routines {map.Routines.Update:x8}/{map.Routines.Free:x8} differ from the oracle's.");
            var registered = map.Tasks.Where(slot => slot.Update != 0).Select(slot => (slot.Init, slot.Update)).ToArray();
            var tasks = expected.GetProperty("tasks").EnumerateArray().Select(pair => (pair[0].GetUInt32(), pair[1].GetUInt32())).ToArray();
            if (!registered.SequenceEqual(tasks)) throw new Exception($"Mode {mode}: tasks {string.Join(' ', registered.Select(t => $"{t.Init:x8}/{t.Update:x8}"))} differ from the set-up's.");
            static string Calls(System.Collections.Generic.IEnumerable<WorldMapCutsceneCall> calls) => string.Join(' ', calls.Select(call => $"{call.Routine:x8}({string.Join(',', call.Arguments)})"));
            static string Retail(JsonElement calls) => string.Join(' ', calls.EnumerateArray().Select(call => { var values = call.EnumerateArray().Select(value => value.GetInt64()).ToArray(); return $"{values[0]:x8}({string.Join(',', values.Skip(1))})"; }));
            if (Calls(map.SetUpCalls) != Retail(expected.GetProperty("calls"))) throw new Exception($"Mode {mode}: set-up calls [{Calls(map.SetUpCalls)}], retail [{Retail(expected.GetProperty("calls"))}].");
            int frame = 0;
            foreach (var row in expected.GetProperty("frames").EnumerateArray())
            {
                map.Advance(row.GetProperty("held").GetInt32(), row.GetProperty("pressed").GetInt32());
                string where = $"mode {mode} script {script} frame {frame}";
                var records = row.GetProperty("slots").EnumerateArray().Select(slot => Convert.FromHexString(slot.GetString()!)).ToArray();
                for (int slot = 0; slot < records.Length; slot++)
                {
                    var mine = map.Tasks[slot].Record;
                    for (int offset = 0; offset < 0x80; offset++)
                        if (mine[offset] != records[slot][offset]) throw new Exception($"{where}: task slot {slot} ({map.Tasks[slot].Init:x8}/{map.Tasks[slot].Update:x8}) byte +{offset:x2} is {mine[offset]:x2}, retail {records[slot][offset]:x2}.");
                    slots++;
                }
                if (map.Tasks[records.Length].Update != 0) throw new Exception($"{where}: slot {records.Length} holds a task retail does not.");
                var words = row.GetProperty("words");
                void Check(string name, int[] mine)
                {
                    var retail = words.GetProperty(name).EnumerateArray().Select(value => value.GetInt32()).ToArray();
                    if (!mine.SequenceEqual(retail)) throw new Exception($"{where}: {name} [{string.Join(',', mine)}], retail [{string.Join(',', retail)}].");
                }
                void One(string name, int mine) { int retail = (int)words.GetProperty(name).GetInt64(); if (mine != retail) throw new Exception($"{where}: {name} {mine}, retail {retail}."); }
                Check("angles", [map.Pitch, map.Yaw, map.Roll]); Check("camera", map.Camera.Select(value => (int)value).ToArray()); Check("up", map.Up);
                Check("focus", map.Focus[..3]); Check("target", map.Target[..3]); Check("position", map.Position);
                var view = map.View; Check("view", [view.M00, view.M01, view.M02, view.M10, view.M11, view.M12, view.M20, view.M21, view.M22, view.Tx, view.Ty, view.Tz]);
                Check("window", map.Window);
                var instances = words.GetProperty("instances").EnumerateArray().ToArray();
                if (instances.Length != map.Instances.Length) throw new Exception($"{where}: {map.Instances.Length} landmark instances, retail {instances.Length}.");
                for (int index = 0; index < instances.Length; index++)
                {
                    var i = map.Instances[index]; var r = i.Rotation;
                    int[] mine = [r.M00, r.M01, r.M02, r.M10, r.M11, r.M12, r.M20, r.M21, r.M22, i.X, i.Y, i.Z, i.Parent, i.Hidden];
                    var retail = instances[index].EnumerateArray().Select(value => value.GetInt32()).ToArray();
                    if (!mine.SequenceEqual(retail)) throw new Exception($"{where}: landmark instance {index} [{string.Join(',', mine)}], retail [{string.Join(',', retail)}].");
                    instanceRecords++;
                }
                if (words.TryGetProperty("lengths", out _)) Check("lengths", System.Array.ConvertAll(WorldMapCutsceneRoutines.Rain.Lengths(map) ?? [], value => (int)value));
                if (Calls(map.Calls) != Retail(words.GetProperty("calls"))) throw new Exception($"{where}: calls [{Calls(map.Calls)}], retail [{Retail(words.GetProperty("calls"))}].");
                calls += map.Calls.Count;
                One("distance", map.Distance); One("fade_step", map.FadeStep); One("fade_colour", map.FadeBlend); One("fading", map.Fading);
                if ((uint)map.Hook != words.GetProperty("hook").GetUInt32()) throw new Exception($"{where}: hook {map.Hook:x8}.");
                if (words.TryGetProperty("effects", out var effects) && effects[0].GetString() != "")
                {
                    var (emitterDigest, particleDigest) = (map.Effects ?? throw new Exception($"{where}: retail runs emitters, the map has none.")).Digests();
                    if (emitterDigest != effects[0].GetString() || particleDigest != effects[1].GetString() || map.Effects.Live != effects[2].GetInt32())
                        throw new Exception($"{where}: emitters {emitterDigest} particles {particleDigest} live {map.Effects.Live}, retail {effects[0]} {effects[1]} {effects[2]}.");
                    effectFrames++; liveParticles += map.Effects.Live;
                }
                // 80089c78: the packets the particles' draw linked (screen corners, depth, colour, draw word, texels).
                if (words.TryGetProperty("draw", out var draw))
                {
                    string digest = WorldMapParticleDraw.Digest(map.Packets);
                    if (digest != draw[0].GetString() || map.Packets.Count != draw[1].GetInt32()) throw new Exception($"{where}: particle packets {digest} x{map.Packets.Count}, retail {draw[0]} x{draw[1]}.");
                    drawFrames++; drawnPackets += map.Packets.Count;
                }
                // The draw-only writers' packet state of every landmark instance (both buffers' first two packets).
                if (words.TryGetProperty("packets", out var packetLists))
                {
                    var bytes = map.Instances.SelectMany(instance => instance.Packets.Bytes()).ToArray();
                    string digest = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes))[..16].ToLowerInvariant();
                    if (digest != packetLists.GetString()) throw new Exception($"{where}: instance packets {digest}, retail {packetLists.GetString()}; written: {string.Join(" ", map.Instances.Select((instance, index) => (instance, index)).Where(pair => pair.instance.Packets.Bytes().Any(b => b != 0)).Select(pair => $"{pair.index}:{Convert.ToHexString(pair.instance.Packets.Bytes())}"))}.");
                    packetFrames++; if (map.Instances.Any(instance => instance.Packets.Stride != 0)) writtenFrames++;
                }
                // 80086798: the cloud quads the draw task linked this frame (the GPU's order on both sides).
                if (words.TryGetProperty("clouds", out var cloudRows))
                {
                    var retailQuads = cloudRows.EnumerateArray().Select(q => q.EnumerateArray().Select(e => e.GetInt32()).ToArray()).Select(v => new WorldMapQuad(v[0], (short)v[1], (short)v[2], (short)v[3], (short)v[4], (short)v[5], (short)v[6], (short)v[7], (short)v[8],
                        (byte)v[9], (byte)v[10], (byte)v[11], (ushort)v[13], (ushort)v[14], (ushort)v[15], (ushort)v[16], (ushort)v[17], (ushort)v[18], (v[12] & 2) != 0)).ToList();
                    WorldMapQuadOrder.DrawOrder(retailQuads);
                    if (!map.CloudQuads.SequenceEqual(retailQuads))
                    {
                        int first = Enumerable.Range(0, Math.Min(retailQuads.Count, map.CloudQuads.Count)).FirstOrDefault(i => map.CloudQuads[i] != retailQuads[i], Math.Min(retailQuads.Count, map.CloudQuads.Count));
                        throw new Exception($"{where}: {map.CloudQuads.Count} cloud quads, retail {retailQuads.Count}; first difference at {first}: {(first < map.CloudQuads.Count ? map.CloudQuads[first].ToString() : "none")} vs {(first < retailQuads.Count ? retailQuads[first].ToString() : "none")}.");
                    }
                    cloudFrames++; cloudQuads += retailQuads.Count;
                }
                One("clock", map.Clock); One("enabled", map.Enabled); One("exit_code", map.ExitCode);
                if (world.RandomSeed != words.GetProperty("seed").GetUInt32()) throw new Exception($"{where}: random seed {world.RandomSeed:x8}, retail {words.GetProperty("seed").GetUInt32():x8}.");
                frame++; frames++;
            }
            if (!map.Ended) throw new Exception($"Mode {mode} script {script}: the loop did not end where retail's did.");
            var exit = map.Leave(); var retailExit = expected.GetProperty("exit");
            if (exit.Field != retailExit.GetProperty("field").GetInt32() || exit.Heading != retailExit.GetProperty("heading").GetInt32() || exit.Entry != retailExit.GetProperty("entry").GetInt32() || exit.Keep != (retailExit.GetProperty("keep").GetInt32() != 0))
                throw new Exception($"Mode {mode} script {script}: exit {exit} differs from retail {retailExit}.");
            cases++; modes.Add(mode);
        }
        // Every cutscene mode through the shared set-up and free: converted, or refused with the routine it stops at.
        int converted = 0;
        for (int mode = 8; mode < program.Modes.Length; mode++)
        {
            string result;
            try
            {
                var map = WorldMapCutscene.Start(program, mode, Package(mode)); var (field, entry) = WorldMapCutsceneRoutines.Destination(map);
                result = $"converted tasks={map.Tasks.Count(slot => slot.Update != 0)} returns={field}:{entry}"; converted++;
            }
            catch (Exception error) when (error is NotSupportedException or InvalidDataException) { result = "refused: " + error.Message; }
            Console.WriteLine($"XENO_WORLDMAP_CUTSCENE_MODE mode={mode} setup={program.Modes[mode].Update:x8} free={program.Modes[mode].Free:x8} record={program.MapRecord(mode, 0)} base={program.MapRecords[program.MapRecord(mode, 0)].Base} {result}");
        }
        Console.WriteLine($"XENO_WORLDMAP_CUTSCENE_CONTRACT_PASS converted_modes={converted}  cases={cases} frames={frames} task_records={slots} instance_records={instanceRecords} calls={calls} effect_frames={effectFrames} live_particles={liveParticles} draw_frames={drawFrames} drawn_packets={drawnPackets} packet_frames={packetFrames} written_frames={writtenFrames} cloud_frames={cloudFrames} cloud_quads={cloudQuads} modes={string.Join(',', modes)}");
    }
    /// <summary>Every cutscene mode's set-up (8..18) as the shared set-up decodes it (WorldMapCutsceneRoutines.Stores)
    /// against the retail routine run by the oracle (--export-setups): the tasks it registers, in order, and every word it
    /// stores that the shared set-up converts (fader blend and step, leave countdown, draw form, frame hook, focus). A
    /// set-up the decoder refuses is listed with the reason.</summary>
    public static void SetUps(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        int matched = 0, refused = 0, words = 0, tasks = 0, minimaps = 0;
        foreach (var expected in document.RootElement.EnumerateArray())
        {
            int mode = expected.GetProperty("mode").GetInt32(); uint setup = expected.GetProperty("setup").GetUInt32();
            if (program.Modes[mode].Update != setup) throw new Exception($"Mode {mode}: set-up {program.Modes[mode].Update:x8}, retail {setup:x8}.");
            var registered = expected.GetProperty("tasks").EnumerateArray().Select(pair => (pair[0].GetUInt32(), pair[1].GetUInt32())).ToArray();
            System.Collections.Generic.List<(uint Address, int? Value)> stores; System.Collections.Generic.List<(uint Init, uint Update)> registrations;
            try { (stores, registrations) = WorldMapCutsceneRoutines.Stores(program, setup); }
            catch (Exception error) when (error is InvalidDataException) { Console.WriteLine($"XENO_WORLDMAP_CUTSCENE_SETUP_REFUSED mode={mode} {error.Message}"); refused++; continue; }
            if (!registrations.SequenceEqual(registered)) throw new Exception($"Mode {mode}: decoded tasks {string.Join(' ', registrations.Select(t => $"{t.Init:x8}/{t.Update:x8}"))} differ from the retail set-up's.");
            tasks += registrations.Count;
            var retail = expected.GetProperty("words"); string unconverted = "";
            foreach (var (address, value) in stores)
            {
                if (!retail.TryGetProperty(address.ToString("x8"), out var word)) continue;
                if (value is not int known) { unconverted += $" {address:x8}=computed"; continue; }
                if ((uint)known != word.GetUInt32()) throw new Exception($"Mode {mode}: the set-up stores {known:x} at {address:x8}, retail {word.GetUInt32():x}.");
                words++;
            }
            // 80073e30: a set-up that builds the minimap's packets is the only one whose draw task shows it.
            if (expected.TryGetProperty("minimap_built", out var built))
            {
                var started = WorldMapCutscene.Start(program, mode, WorldMapPackage.Load(set, 1, mode + 1, program));
                if (started.MinimapBuilt != (built.GetInt32() != 0)) throw new Exception($"Mode {mode}: minimap built {started.MinimapBuilt}, retail {built.GetInt32()}.");
                minimaps++;
            }
            Console.WriteLine($"XENO_WORLDMAP_CUTSCENE_SETUP_MATCH mode={mode} tasks={registrations.Count}{(unconverted.Length > 0 ? " computed:" + unconverted : "")}");
            matched++;
        }
        Console.WriteLine($"XENO_WORLDMAP_CUTSCENE_SETUPS_PASS modes={matched} refused={refused} tasks={tasks} words={words} minimap_checks={minimaps}");
    }

    /// <summary>The playable map's effects (<see cref="WorldMapEncounters.StartEffects"/>, <see cref="WorldMapEncounters.FootTrail"/>,
    /// <see cref="WorldMapEncounters.DrawEffects"/>) against the retail set-up instructions, 8008c1dc / 800894c8 of the party
    /// task, 80089748 and 80089c78 run by the oracle (--export-playable): per frame the emitter and particle digests, the live
    /// count, the drawn packets' digest and count and the seed word.</summary>
    public static void Playable(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        int cases = 0, frames = 0, drawn = 0, live = 0, cameraFrames = 0, returns = 0; var records = new System.Collections.Generic.SortedSet<int>();
        var yaws = new System.Collections.Generic.HashSet<int>(); var distances = new System.Collections.Generic.HashSet<int>(); var steps = new System.Collections.Generic.SortedSet<int>();
        static int PitchWord(WorldMapCamera camera) => camera.PitchAccumulated;
        foreach (var expected in document.RootElement.EnumerateArray())
        {
            int record = expected.GetProperty("record").GetInt32();
            if (program.MapRecord(1, expected.GetProperty("progress").GetInt32()) != record) throw new Exception($"Progress {expected.GetProperty("progress")}: record {program.MapRecord(1, expected.GetProperty("progress").GetInt32())}, retail {record}.");
            var package = WorldMapPackage.Load(set, 1, record, program);
            var owner = new WorldMapEncounters(package, true);
            var world = new XenoWorld { RandomSeed = expected.GetProperty("seed").GetUInt32() };
            owner.StartEffects(1); int frame = 0; WorldMapCamera? camera = null; int[]? last = null;
            int battle = expected.TryGetProperty("battle_frame", out var battleFrame) ? battleFrame.GetInt32() : -1;
            foreach (var row in expected.GetProperty("frames").EnumerateArray())
            {
                if (frame == battle) { BattleReturn($"record {record} battle at frame {frame}", world, owner, expected.GetProperty("returned")); returns++; }
                var place = row.GetProperty("place").EnumerateArray().Select(value => value.GetInt32()).ToArray();
                string where = $"record {record} frame {frame}";
                // The followed place's height is the ground under it (80093978, as the mover 80095414 stands the party).
                if (package.GroundHeight(place[0], place[2]) != place[1]) throw new Exception($"{where}: ground {package.GroundHeight(place[0], place[2]):x}, retail {place[1]:x}.");
                if (camera == null)
                {
                    // The set-up's inits read the place before the first frame's move (camera_start: x, y, z, 0, heading).
                    var at = expected.GetProperty("camera_start").EnumerateArray().Select(value => value.GetInt32()).ToArray();
                    if (package.GroundHeight(at[0], at[2]) != at[1]) throw new Exception($"{where}: start ground differs.");
                    owner.Follow(at[0], at[2]); owner.StartCamera(1, at[4]); camera = owner.Camera!;
                }
                // The oracle rows are places: a frame moves when its place differs from the last (the leader's velocity).
                owner.FootTrail(last != null && (last[0] != place[0] || last[2] != place[2]), place[0], place[1], place[2], place[3]); last = place;
                owner.Follow(place[0], place[2]); owner.CameraFrame(row.GetProperty("held").GetInt32(), place[3]); cameraFrames++;
                static int[] Ints(JsonElement array) => ContractHelpers.Ints(array);
                var c = camera; var view = c.View;
                int[] mine = [view.M00, view.M01, view.M02, view.M10, view.M11, view.M12, view.M20, view.M21, view.M22, view.Tx, view.Ty, view.Tz];
                void Same(string what, int[] own, int[] retail) { if (!own.SequenceEqual(retail)) throw new Exception($"{where}: {what} [{string.Join(',', own)}], retail [{string.Join(',', retail)}]."); }
                Same("target 8009be28", c.Target, Ints(row.GetProperty("target_words")));
                Same("angles 8009bd38", [c.Pitch, c.Yaw, c.Roll], Ints(row.GetProperty("angles")));
                Same("camera 8009bd40", c.Camera.Select(value => (int)value).ToArray(), Ints(row.GetProperty("camera")));
                Same("distance 8009d3f0", [c.Distance], [row.GetProperty("distance").GetInt32()]);
                Same("view 8009c808", mine, Ints(row.GetProperty("view")));
                var slots = row.GetProperty("slots");
                Same("slot 9 (+0x20, +0x22 unused, +0x28.., +0x50..)", [c.WorldState, 0, .. c.Place, c.Wanted, c.Step, c.Accumulated, c.Goal, c.Lagging], Ints(slots[0])[..11]);
                Same("slot 10", [c.CameraState, (short)c.Frames, c.Index, c.WantedDistance, c.WantedPitch, PitchWord(c), (int)c.PitchTable, (int)c.LimitTable], [Ints(slots[1])[0], Ints(slots[1])[1] , .. Ints(slots[1])[6..9], Ints(slots[1])[10], Ints(slots[1])[11], Ints(slots[1])[12]]);
                yaws.Add(c.Yaw); distances.Add(c.Distance); steps.Add(c.Index);
                owner.DrawEffects(world.NextRandom, view, c.Target[0] >> 12, c.Target[2] >> 12, row.GetProperty("centre").GetInt32());
                var effects = row.GetProperty("effects"); var (emitters, particles) = owner.Effects!.Digests();
                if (emitters != effects[0].GetString() || particles != effects[1].GetString() || owner.Effects.Live != effects[2].GetInt32()) throw new Exception($"{where}: emitters {emitters} particles {particles} live {owner.Effects.Live}, retail {effects[0]} {effects[1]} {effects[2]}.");
                var draw = row.GetProperty("draw"); string digest = WorldMapParticleDraw.Digest(owner.Packets);
                if (digest != draw[0].GetString() || owner.Packets.Count != draw[1].GetInt32()) throw new Exception($"{where}: particle packets {digest} x{owner.Packets.Count}, retail {draw[0]} x{draw[1]}.");
                if (world.RandomSeed != row.GetProperty("seed").GetUInt32()) throw new Exception($"{where}: random seed {world.RandomSeed:x8}, retail {row.GetProperty("seed").GetUInt32():x8}.");
                frame++; frames++; drawn += owner.Packets.Count; live += owner.Effects.Live;
            }
            cases++; records.Add(record);
        }
        Console.WriteLine($"XENO_WORLDMAP_PLAYABLE_EFFECTS_PASS cases={cases} frames={frames} battle_returns={returns} live_particles={live} drawn_packets={drawn} records={string.Join(',', records)} camera_frames={cameraFrames} views_from=80091430,800914d0,80091b54,80091c18,80091ff8,80096f18,80097440 yaws={yaws.Count} distances={distances.Count} distance_steps={string.Join('/', steps)}");
    }

    /// <summary>The map's state after a battle (<see cref="WorldMapEncounters.ReturnFromBattle"/>) against the retail return the
    /// oracle runs (validate_worldmap_cutscenes.battle_return: the save 80075460, the module runner's clear 80019560 of
    /// 8009bbb4..8009d80c, the set-up's stores, the restore 8007565c, 80088f64, 80097cb8, 8007290c..8007293c): the L2+R2 words,
    /// the encounters due, the cylinder count, the draw form, the draw clock and wave phase, the screen offset, the camera
    /// angles, record, up vector, view, target, window and distance, and the emitter and particle digests.</summary>
    private static void BattleReturn(string where, XenoWorld world, WorldMapEncounters owner, JsonElement returned)
    {
        // The player holds L2+R2 as the battle starts: the pad read (80090a18 in the oracle; FootToggle's read here, with an exit
        // shown so it only reads) leaves 8009c7e8 set.
        owner.FootToggle(world, 3, true, owner.X, owner.Z);
        if ((owner.ToggleHeld ? 1 : 0) != returned.GetProperty("left_toggle_held").GetInt32()) throw new Exception($"{where}: L2+R2 held {owner.ToggleHeld} as the battle starts, retail {returned.GetProperty("left_toggle_held")}.");
        var words = returned.GetProperty("words");
        owner.ReturnFromBattle();
        var c = owner.Camera!; var view = c.View;
        static int[] Ints(JsonElement array) => ContractHelpers.Ints(array);
        void Same(string what, int[] own, int[] retail) { if (!own.SequenceEqual(retail)) throw new Exception($"{where}: {what} [{string.Join(',', own)}], retail [{string.Join(',', retail)}]."); }
        void Word(string what, int own, string key) => Same(what, [own], [words.GetProperty(key).GetInt32()]);
        Word("L2+R2 held 8009c7e8", owner.ToggleHeld ? 1 : 0, "toggle_held");
        Word("encounters due 8009d80c", owner.Due, "due");
        Word("cylinder count 8009bd04", owner.SeaObjects?.Cylinders.Count ?? 0, "count");
        Word("draw form 8009d144", c.DrawForm, "form");
        Word("draw clock 8009c5bc", owner.Surface.Clock, "clock");
        Word("wave phase 8009c618", owner.Surface.Phase, "phase");
        Same("angles 8009bd38", [c.Pitch, c.Yaw, c.Roll], Ints(words.GetProperty("angles")));
        Same("camera record 8009bd40", c.Camera.Select(value => (int)value).ToArray(), Ints(words.GetProperty("camera")));
        Same("up 8009bd50", c.Up, Ints(words.GetProperty("up")));
        Same("view 8009c808", [view.M00, view.M01, view.M02, view.M10, view.M11, view.M12, view.M20, view.M21, view.M22, view.Tx, view.Ty, view.Tz], Ints(words.GetProperty("view")));
        Same("target 8009be28", c.Target, Ints(words.GetProperty("target")));
        Same("window 8009bbb4", c.Window, Ints(words.GetProperty("window")));
        Same("distance 8009d3f0", [c.Distance], [words.GetProperty("distance").GetInt32()]);
        var effects = words.GetProperty("effects"); var (emitters, particles) = owner.Effects!.Digests();
        if (emitters != effects[0].GetString() || particles != effects[1].GetString() || owner.Effects.Live != effects[2].GetInt32()) throw new Exception($"{where}: emitters {emitters} particles {particles} live {owner.Effects.Live}, retail {effects[0]} {effects[1]} {effects[2]}.");
    }

    /// <summary>The sea surface 80093a5c (<see cref="WorldMapPackage.SurfaceHeight"/>) against the retail routine run by the
    /// oracle (--export-surface): random points of several records' terrain at random draw clocks and wave phases.</summary>
    public static void Surface(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var program = WorldMapProgram.Load(set.Disc(1));
        var packages = new System.Collections.Generic.Dictionary<int, WorldMapPackage>();
        int points = 0, nonzero = 0; var records = new System.Collections.Generic.SortedSet<int>();
        foreach (var row in document.RootElement.EnumerateArray())
        {
            var v = row.EnumerateArray().Select(value => value.GetInt64()).ToArray();
            int record = (int)v[0];
            var package = GetPackage(set, program, packages, record);
            int mine = package.SurfaceHeight((int)v[1], (int)v[2], (int)v[3], (int)v[4]);
            if (mine != (int)v[5]) throw new Exception($"Surface of record {record} at ({v[1]:x}, {v[2]:x}) clock {v[3]:x} phase {v[4]:x}: {mine:x}, retail {v[5]:x}.");
            points++; if (mine != 0) nonzero++; records.Add(record);
        }
        Console.WriteLine($"XENO_WORLDMAP_SURFACE_PASS points={points} nonzero={nonzero} records={string.Join(',', records)}");
    }
}
