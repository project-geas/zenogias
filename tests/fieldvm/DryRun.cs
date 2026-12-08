// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>run --field=N [--frames=K] [--pad=HEX] [--entry=E]: field start and K frames on a host with no engine (the pad word held every
/// frame); reports where it stops and the first random encounter the field's own scripts request.</summary>
internal static class DryRun
{
    public static int Run(string image, int field, int frames, int pad = 0, int entry = 0)
    {
        using var disc = XenoDisc.OpenImage(image);
        var archive = new FieldArchive(disc.Field(field));
        var script = new FieldScript(archive.Script);
        // New Game's party characters (kernel directory 16 file 1, +0x1d34) and the field overlay's tables.
        var state = disc.DirectoryFile(16, 1); var overlay = XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        var arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(disc.Executable());
        var host = new DryRunHost(arctangent, 0xff, 0xff, 0xff) { Japanese = disc.IsJapanese, FieldFile = number => disc.DirectoryFile(XenoDisc.FileTableDirectory, number - 2), Overlay = address => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(overlay.AsSpan((int)((uint)address - FieldVram.OverlayBase))), DialogueBlock = archive.Dialogue, TriggerBlock = archive.Triggers, Walkmesh = new FieldWalkmesh(archive.Walkmesh) };
        for (int slot = 0; slot < 3; slot++) host.Characters[slot] = state[0x1d34 + slot];
        host.Encounters = FieldEncounters.ForSection(archive.Encounters); host.Buttons = pad;
        host.ControlledActor = 0;   // 80070ac8: field init
        for (int actor = 0; actor < script.ActorCount; actor++) host.Positions[actor] = default;
        // The field load's interpreter: object flags from the archive and the entity-creation draws (ForArchive).
        var vm = FieldInterpreter.ForArchive(archive, new FieldVariableBank(new ScriptVariables(0, 0x400), new ScriptVariables(0x400, 0x400)), host);
        vm.Set(2, entry);   // +0x2320: the entrance the field is entered by (variable 2)
        var missing = new System.Collections.Generic.SortedDictionary<string, int>();
        if (Environment.GetEnvironmentVariable("FIELDVM_SKIP") == "1")
            foreach (var info in FieldOpcodes.All)
                if (!vm.IsImplemented(info.Code) && info.Flow is OpcodeFlow.Next)
                {
                    var name = info.Name;
                    vm.Register(info.Code, machine => { missing[name] = missing.GetValueOrDefault(name) + 1; machine.Advance(FieldOpcodes.Decode(machine.Code, machine.Entity.Pc).Length); });
                }
        try
        {
            vm.Start();
            Console.WriteLine($"field {field}: startup done ({vm.Executed} instructions)");
            var screen = new CountingScreen(); var movies = new FieldMovieLoop(host.Movie, host.RecordedSound, screen);
            for (int frame = 0; frame < frames; frame++)
            {
                if (movies.Running)
                {
                    if (movies.FieldWork != FieldMovieFrame.None) vm.Frame();
                    screen.Shown = screen.Shown < 0 ? host.Movie.FirstFrame : screen.Shown + 2;   // 15 movie frames a second at 30 field frames
                    if (movies.Frame(() => 0)) Console.WriteLine($"field {field}: frame {frame}: movie loop ended at movie frame {host.Movie.Frame}");
                    continue;
                }
                host.Pictures.BeginFrame();                  // 80073f50: the swap clears the ordering table
                vm.Host.Camera.Frame(vm.Host); vm.Frame();   // 80073230 then 800a2030, as the field loop
                vm.ActorFrame();                             // 8008110c: walks recorded as host calls (no surface: the step only)
                host.Rigs.Frame(vm, host);                   // 8007554c -> 8007520c: the Gear slots (after the draw pass hands them their actors)
                host.Pictures.Frame(host);                   // 800757f0 / 800757f8
                if (host.Calls.Find(call => call.StartsWith("encounter(", StringComparison.Ordinal)) is { } started)
                {
                    var owner = host.Encounters;
                    Console.WriteLine($"field {field}: frame {frame}: {started} (weights {string.Join(',', owner.Weights)}, period {owner.Period}, count {owner.Count}, music {owner.BattleMusic:x}, seed {host.Random.Seed:x8})");
                    break;
                }
                if (movies.Begin(1)) { screen.Shown = -1; Console.WriteLine($"field {field}: frame {frame}: movie file {screen.File} sector {screen.Sector} frames {host.Movie.FirstFrame}..{host.Movie.LastFrame} state {host.Movie.State} xa channel {screen.Audio} cues {host.Movie.CueList}"); }
            }
            Console.WriteLine($"field {field}: {frames} frames, {vm.Executed} instructions; encounters period {host.Encounters.Period} count {host.Encounters.Count} countdown {host.Encounters.Countdown}, controlled {host.ControlledActor}");
            if (vm.Runaways > 0) Console.WriteLine($"  runaway runs (EVENTLOOP ERROR, 800a1f28): {vm.Runaways}, last actor {vm.LastRunaway.Actor} at 0x{vm.LastRunaway.Pc:x4}");
            foreach (string call in host.Calls) if (call.StartsWith("rig", StringComparison.Ordinal)) Console.WriteLine($"  {call}");
            var pictures = host.Pictures;
            Console.WriteLine($"  pictures: vram calls {host.VramCalls.Count} [{string.Join(" ", System.Linq.Enumerable.Take(host.VramCalls, 6))}] strips {pictures.Strips.Count} palette rows {(pictures.Capture?.Length ?? 0) / 256} screen mode {pictures.ScreenMode}");
            var walks = new SortedDictionary<int, int>();
            foreach (var call in host.Calls)
                if (call.StartsWith("walk(", StringComparison.Ordinal) && !call.EndsWith(",0,0,0)", StringComparison.Ordinal)) { int actor = int.Parse(call[5..call.IndexOf(',')]); walks[actor] = walks.GetValueOrDefault(actor) + 1; }
            Console.WriteLine($"  actor flags: surfaces (+4 0x80) [{string.Join(",", System.Linq.Enumerable.Where(System.Linq.Enumerable.Range(0, vm.Entities.Length), a => (vm.Entities[a].Flags4 & 0x80) != 0))}] boxes (+0 0x2000) [{string.Join(",", System.Linq.Enumerable.Where(System.Linq.Enumerable.Range(0, vm.Entities.Length), a => (vm.Entities[a].Flags0 & 0x2000) != 0))}] talk (+4 0x180) [{string.Join(",", System.Linq.Enumerable.Where(System.Linq.Enumerable.Range(0, vm.Entities.Length), a => (vm.Entities[a].Flags4 & 0x180) != 0))}]");
            Console.WriteLine($"  sprites: {string.Join(" ", System.Linq.Enumerable.Select(host.Sprites, s => $"{s.Actor}:m{s.Setup.BankMember}/s{s.Setup.VramSlot}/c{s.Setup.ClutBank}.{s.Setup.ClutX}"))} | {string.Join(" ", System.Linq.Enumerable.Where(host.Calls, c => c.StartsWith("member(", StringComparison.Ordinal) || c.StartsWith("absent(", StringComparison.Ordinal)))}");
            Console.WriteLine($"  walking frames per actor: {string.Join(" ", System.Linq.Enumerable.Select(walks, kv => $"{kv.Key}:{kv.Value}"))}");
            for (int actor = 0; actor < vm.Entities.Length; actor++)
            {
                var entity = vm.Entities[actor];
                Console.WriteLine($"  actor {actor}: slot {entity.CurrentSlot} pc {entity.Pc:x4} op {FieldOpcodes.Bytes(vm.Code, entity.Pc, 6)} +0 {entity.Flags0:x8} +4 {entity.Flags4:x8} objflags {entity.ObjectFlags:x4} dir {vm.Host.Actor(actor).Direction:x4}");
            }
            // The sprite table: each sprite actor's drawing and whether the draw pass shows it (80075ee0: +0x58 bit 0x20 and
            // +4 bit 0x2000000 clear), as tests/fieldvm's retail actor tool prints it.
            for (int actor = 0; actor < vm.Entities.Length; actor++)
            {
                var entity = vm.Entities[actor];
                if ((entity.ObjectFlags & 0x40) == 0) continue;
                bool visible = (entity.ObjectFlags & 0x20) == 0 && (entity.Flags4 & 0x2000000) == 0;
                Console.WriteLine($"SPRITE actor={actor} bank={host.Drawn.GetValueOrDefault(actor, "none")} visible={(visible ? 1 : 0)} flags58={entity.ObjectFlags:x4}");
            }
            if (missing.Count > 0) Console.WriteLine("skipped (analysis only): " + string.Join(" ", System.Linq.Enumerable.Select(missing, kv => $"{kv.Key}x{kv.Value}")));
            return 0;
        }
        catch (FieldScriptException error)
        {
            Console.WriteLine($"field {field}: stopped after {vm.Executed} instructions: {error.Message}");
            foreach (string call in host.Calls) if (call.StartsWith("rig", StringComparison.Ordinal)) Console.WriteLine($"  {call}");
            if (missing.Count > 0) Console.WriteLine("skipped (analysis only): " + string.Join(" ", System.Linq.Enumerable.Select(missing, kv => $"{kv.Key}x{kv.Value}")));
            return 1;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or Xeno.Battle.GearProgramException)
        {
            // A refusal outside the interpreter's own errors (a host, decoder or owner): where the running actor stood.
            Console.WriteLine($"field {field}: stopped after {vm.Executed} instructions: {error.GetType().Name}: {error.Message} (actor {vm.Actor}, pc 0x{vm.Entity.Pc:x4})");
            foreach (string call in host.Calls) if (call.StartsWith("rig", StringComparison.Ordinal)) Console.WriteLine($"  {call}");
            return 1;
        }
    }

    /// <summary>A movie screen that shows the frames the dry run hands it.</summary>
    private sealed class CountingScreen : IFieldMovieScreen
    {
        public int File, Sector, Audio; public int Shown = -1;
        public void Play(int file, int sector, int firstFrame, int audioChannel, FieldMovie request) { File = file; Sector = sector; Audio = audioChannel; }
        public int ShownFrame => Shown;
        public bool Ended => false;
        public void Stop() { }
    }
}
