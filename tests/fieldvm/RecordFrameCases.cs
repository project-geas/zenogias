// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>
/// Runs the states of retail_record_frame_cases.py (the original 800a31e8 in the MIPS sandbox) through
/// <see cref="FieldInterpreter.RecordFrame"/> and compares the variable bank, the accumulated buttons, the resume words, the
/// record's variable copies, the clock counter and the record's whole bank +0x1930 (which lags the bank by the words the
/// step writes after its copy). It also checks on the retail side that the record's +0x1d34 bytes become the party
/// characters (the roster is the record).
/// </summary>
internal static class RecordFrameCases
{
    private const int ActorCount = 4;

    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        int passed = 0, failed = 0, frozen = 0;
        foreach (var item in document.RootElement.EnumerateArray())
        {
            string? mismatch;
            try { mismatch = Compare(item); }
            catch (Exception error) { mismatch = "threw " + error.Message; }
            if (item.GetProperty("frozen").GetInt32() != 0) frozen++;
            if (mismatch is null) passed++;
            else if (++failed <= 5) Console.WriteLine($"MISMATCH record step case {item.GetProperty("seed").GetInt32()}: {mismatch}");
        }
        Console.WriteLine($"record step cases: {passed} match, {failed} differ ({frozen} frozen)");
        return failed == 0 ? 0 : 1;
    }

    private static int[] Ints(JsonElement array) => EncounterCases.Ints(array);

    private static string? Compare(JsonElement item)
    {
        var file = new byte[FieldScript.EntryTable + ActorCount * 64 + 0x400];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FieldScript.ActorCountOffset), ActorCount);
        var campaign = new ScriptVariables(0, 0x400); var field = new ScriptVariables(0x400, 0x400);
        var bank = new FieldVariableBank(campaign, field);
        var vars = Convert.FromHexString(item.GetProperty("vars").GetString()!);
        for (int offset = 0; offset < 0x400; offset += 2) bank.Write(offset, BinaryPrimitives.ReadUInt16LittleEndian(vars.AsSpan(offset)));
        var host = new UnboundFieldHost(Ints(item.GetProperty("party")))
        {
            Buttons = item.GetProperty("pad").GetInt32(), AccumulatedButtons = item.GetProperty("accumulated").GetInt32(),
            BattleCounter = item.GetProperty("counter").GetInt32(), ResultByte = item.GetProperty("result").GetInt32(),
            ControlledActor = item.GetProperty("controlled").GetInt32(),
            ClockTicks = item.GetProperty("clock_ticks").GetInt32(), ClockMode = item.GetProperty("clock_mode").GetInt32(),
        };
        var vm = new FieldInterpreter(new FieldScript(file), bank, host);
        host.Control.RecordFrozen = item.GetProperty("frozen").GetInt32() == 1;
        var characters = Ints(item.GetProperty("characters")); var inGear = Ints(item.GetProperty("in_gear"));
        for (int slot = 0; slot < 3; slot++) { host.Characters[slot] = characters[slot]; host.InGear[slot] = inGear[slot] == 1; }
        var recordVars = Convert.FromHexString(item.GetProperty("record_vars").GetString()!);
        for (int offset = 0; offset < 0x400; offset += 2) host.RecordVariables.Write(offset, BinaryPrimitives.ReadUInt16LittleEndian(recordVars.AsSpan(offset)));
        vm.RecordEntryCopy = item.GetProperty("record_entry").GetInt32(); vm.RecordCameraCopy = item.GetProperty("record_camera").GetInt32();
        var before = Ints(item.GetProperty("resume"));
        host.Menus.Resume.Field = before[0]; host.Menus.Resume.Camera = before[1]; host.Menus.Resume.Position = before[2]; host.Menus.Resume.Entry = before[3]; host.Menus.Resume.Music = before[4];
        host.Control.Field = unchecked((int)item.GetProperty("field").GetUInt32());
        host.RecordedSound.RequestedMusic = unchecked((int)item.GetProperty("music").GetUInt32());
        host.Camera.Pitch = item.GetProperty("pitch").GetInt32(); host.Camera.ViewHeading = item.GetProperty("heading").GetInt32();
        var actors = item.GetProperty("actors");
        for (int actor = 0; actor < ActorCount; actor++)
        {
            var words = actors[actor]; var at = Ints(words.GetProperty("position"));
            host.Actor(actor).Direction106 = (ushort)words.GetProperty("direction").GetInt32();
            host.Layers[actor] = words.GetProperty("layer").GetInt32();
            host.Positions[actor] = new Fixed3(at[0], at[1], at[2]);
        }
        var play = Ints(item.GetProperty("play"));
        host.PlayClock = (play[0], play[1], play[2]);

        vm.RecordFrame();

        var after = item.GetProperty("after");
        bool isFrozen = host.Control.RecordFrozen;
        var expected = Convert.FromHexString(after.GetProperty("vars").GetString()!);
        for (int offset = 0; offset < 0x400; offset += 2)
        {
            int retail = BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(offset)), runtime = bank.Read(offset, true) & 0xffff;
            if (retail != runtime) return $"variable {offset:x}: retail {retail:x4}, runtime {runtime:x4}";
        }
        if (after.GetProperty("accumulated").GetInt32() != (host.AccumulatedButtons & 0xffff)) return $"800afc6c retail {after.GetProperty("accumulated").GetInt32():x}, runtime {host.AccumulatedButtons:x}";
        var resume = Ints(after.GetProperty("resume")); var r = host.Menus.Resume;
        int[] runtimeResume = [r.Field & 0xffff, r.Camera & 0xffff, r.Position & 0xffff, r.Entry & 0xffff, r.Music & 0xffff];
        if (!resume.SequenceEqual(runtimeResume)) return $"resume words retail {string.Join(',', resume.Select(v => v.ToString("x")))}, runtime {string.Join(',', runtimeResume.Select(v => v.ToString("x")))}";
        if (after.GetProperty("record_entry").GetInt32() != (vm.RecordEntryCopy & 0xffff) || after.GetProperty("record_camera").GetInt32() != (vm.RecordCameraCopy & 0xffff))
            return $"record copies retail {after.GetProperty("record_entry").GetInt32():x}/{after.GetProperty("record_camera").GetInt32():x}, runtime {vm.RecordEntryCopy:x}/{vm.RecordCameraCopy:x}";
        if (after.GetProperty("clock_ticks").GetInt32() != host.ClockTicks || after.GetProperty("clock_mode").GetInt32() != host.ClockMode) return $"clock retail {after.GetProperty("clock_ticks").GetInt32()}/{after.GetProperty("clock_mode").GetInt32():x}, runtime {host.ClockTicks}/{host.ClockMode:x}";
        // The record side of the model: not frozen, retail's +0x1d34 holds the party characters and +0x1930 the bank.
        var record1d34 = Ints(after.GetProperty("record1d34"));
        var expected1d34 = isFrozen ? Ints(item.GetProperty("record1d34")) : characters.Select(c => c & 0xff).ToArray();
        if (!record1d34.SequenceEqual(expected1d34)) return $"retail +0x1d34 {string.Join(',', record1d34)} is not {string.Join(',', expected1d34)}";
        // 800a30fc copies the bank into the record before the clock, the Gear places and the published words 0xc..0x22 are
        // written, so the record holds those from the step before; a frozen step leaves the record alone.
        var record = Convert.FromHexString(after.GetProperty("record_bank").GetString()!);
        for (int offset = 0; offset < 0x400; offset += 2)
        {
            int retail = record[offset] | record[offset + 1] << 8, runtime = host.RecordVariables.Read(offset, false);
            if (retail != runtime) return $"record bank +0x{0x1930 + offset:x}: retail {retail:x4}, runtime {runtime:x4}";
        }
        return null;
    }
}
