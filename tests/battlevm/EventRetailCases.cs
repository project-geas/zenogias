// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;
using Xeno.Combat;

namespace Xeno.Tests.BattleVm;

/// <summary>
/// Runs the states of retail_event_cases.py (one instruction through the event overlay's own slot selection, handler
/// and cursor update, engine routines stubbed and recorded) through <see cref="BattleEventInterpreter.Step"/> and
/// compares the actor states, variables, operand registers, dialogue style, halt and OP22 bytes, sprite wait bytes,
/// music byte, damage types, entity +0x36, the battle globals and every engine routine call with its arguments.
/// </summary>
internal static class EventRetailCases
{
    private const int Actors = 4;

    /// <summary>The host that records each engine routine as the retail stub records it: address and arguments.</summary>
    private sealed class Recorder : IBattleEventHost
    {
        public readonly List<long[]> Calls = new();
        public readonly int[] DamageTypes = new int[16];
        public bool DialogueDone;
        private void Add(params long[] call) => Calls.Add(call);
        public bool Dialogue(int actor, int message, int portrait, int flags) { Add(0x801e6ce8, message, portrait, flags); return DialogueDone; }
        public void Fader(int frames, int mode, int red, int green, int blue) => Add(0x800b39c0, frames, mode, red, green, blue);
        public void GearAction(int gear, int targetMask, int action) => Add(0x800aa384, gear, targetMask, action);
        public void GearActionRetire() { Add(0x800b8d04); Add(0x800bfba0); }
        public void GearAnimation(int gear, int targetMask, int animation) => Add(0x800aa320, gear, targetMask, animation);
        public void ReturnDestination(int field, int yaw, int entry, int mode) => Add(0x8001ac94);
        public (int, int, int, int) LastMovie;
        public void Movie(int mode, int file, int fade, int frames) => LastMovie = (mode, file, fade, frames);
        public void SceneShake(int x, int y, int z, int ticks) => Add(0x800b3658, x, y, z, ticks);
        public void Choreography(int handle, int clip) => Add(0x801e9958, unchecked((uint)handle), clip);
        public (int Resource, int Handle) BindChoreography(int participant, int asset) { Add(0x80032e88, asset, 0); Add(0x801e9978, 0x5678); return (0x5678, 0x1234); }
        public void RemoveChoreography(int handle, int resource) { Add(0x801e9ad4, unchecked((uint)handle)); Add(0x800320e8, unchecked((uint)resource)); }
        public void ResetCamera() => Add(0x801e9b2c);
        public void MusicFade(int volume, int ticks) => Add(0x801e7de4, volume, ticks);
        public void Sound(bool resident, int sound, int volume, int pan) => Add(0x80039f18, (resident ? 0x22 : 0x11) << 16 | sound, volume, pan);
        public void SoundVolume(bool resident, int sound, int volume) => Add(0x8003a2e4, (resident ? 0x22 : 0x11) << 16 | sound, volume);
        public bool Mount() { Add(0x80088490, 0); Add(0x800baf48, 0); Add(0x800883ac, 0); return true; }
        public void SpriteAnimation(int participant, int animation) => Add(0x801e9430, participant, animation);
        public void SpriteAnimationRestart(int participant) => Add(0x801e950c, participant);
        public void SpritePlaybackReset(int participant) => Add(0x801e9550, participant);
        public void SpriteTravel(int participant, int x, int y, int z, bool turn) => Add(turn ? 0x801e95e4 : 0x801e9694, participant, x, y, z);
        public void PrepareScriptedDamage(int target, int damageType) { Add(0x80085388); if ((uint)target < 16) DamageTypes[target] = damageType; }
        public void SpriteAttack(int attacker, int target, int animation) { Add(0x801e9894, attacker, target); Add(0x800286cc); Add(0x801e9430, attacker, animation); }
        public void AbilityCast(int caster, int target, int ability) { Add(0x80085388); Add(0x801e9700, caster, ability); Add(0x801e9760, caster, target); }
        public void PartyStatus(bool open) => Add(open ? 0x8007ff14 : 0x800800e8, 0);
        public void ClearSpriteHighlights() { }
        public void Voice(int set, int clip) => Add(0x800b838c, set, clip);
        public void BattleRoutine9c0e0() => Add(0x8009c0e0, 0);
    }

    /// <summary>Arguments the retail routine reads (the stub records all four registers).</summary>
    private static readonly Dictionary<long, int> Arity = new()
    {
        [0x801e6ce8] = 3, [0x800b39c0] = 5, [0x800aa384] = 3, [0x800b8d04] = 0, [0x800bfba0] = 0, [0x800aa320] = 3, [0x8001ac94] = 0, [0x800b3658] = 4,
        [0x801e9958] = 2, [0x80032e88] = 2, [0x801e9978] = 1, [0x801e9ad4] = 1, [0x800320e8] = 1, [0x801e9b2c] = 0, [0x801e7de4] = 2, [0x80039f18] = 3,
        [0x8003a2e4] = 2, [0x80088490] = 1, [0x800baf48] = 1, [0x800883ac] = 1, [0x801e9430] = 2, [0x801e950c] = 1, [0x801e9550] = 1, [0x801e95e4] = 4,
        [0x801e9694] = 4, [0x80085388] = 0, [0x801e9894] = 2, [0x800286cc] = 0, [0x801e9700] = 2, [0x801e9760] = 2, [0x8007ff14] = 1, [0x800800e8] = 1,
        [0x800b838c] = 2, [0x8009c0e0] = 1,
    };
    private static readonly HashSet<long> Pointers = [0x801e9958, 0x801e9ad4, 0x800320e8];

    private static string Normalize(long address, IEnumerable<long> arguments)
    {
        var values = arguments.Take(Arity.GetValueOrDefault(address, 4)).Select((value, index) =>
        {
            if (address == 0x80032e88 && index == 0 && value >= 0x80100000) value = (value - 0x80100000) / 16 - 1; // [801e9c38] + 4 + asset*4 -> asset
            return Pointers.Contains(address) && index == 0 ? value & 0xffffffff : value & 0xffff;
        });
        return $"{address:x8}({string.Join(",", values.Select(v => v.ToString("x")))})";
    }

    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        int passed = 0, failed = 0;
        var perOpcode = new SortedDictionary<string, (int Pass, int Fail)>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            string name = item.GetProperty("op").GetInt32().ToString("x2");
            string? mismatch;
            try { mismatch = Compare(item); }
            catch (Exception error) { mismatch = "threw " + error.Message; }
            var tally = perOpcode.GetValueOrDefault(name);
            if (mismatch is null) { passed++; tally.Pass++; }
            else { failed++; tally.Fail++; if (tally.Fail <= 2) Console.WriteLine($"MISMATCH {name}: {mismatch}"); }
            perOpcode[name] = tally;
        }
        Console.WriteLine($"BATTLEVM_EVENT_RETAIL cases={passed + failed} match={passed} differ={failed} opcodes={perOpcode.Count} ({string.Join(" ", perOpcode.Select(kv => $"{kv.Key}:{kv.Value.Pass}/{kv.Value.Pass + kv.Value.Fail}"))})");
        return failed == 0 ? 0 : 1;
    }

    private static string? Compare(JsonElement item)
    {
        var code = Convert.FromHexString(item.GetProperty("code").GetString()!);
        var file = new byte[0x44 + Actors * 16 + code.Length];
        BitConverter.TryWriteBytes(file.AsSpan(0x40), Actors);
        var entries = item.GetProperty("entries");
        for (int actor = 0; actor < Actors; actor++) for (int entry = 0; entry < 8; entry++) BitConverter.TryWriteBytes(file.AsSpan(0x44 + actor * 16 + entry * 2), (ushort)entries[actor][entry].GetInt32());
        code.CopyTo(file, 0x44 + Actors * 16);
        var globals = item.GetProperty("globals");
        // The encounter whose entities OP4B marks: three party members, enemies in 3..10.
        var (world, battle, state) = EventDryRun.BeginSampleBattle();
        for (int slot = 0; slot < BattleState.SlotCount; slot++) battle[slot].Character.Status36 = item.GetProperty("entity36")[slot].GetInt32();
        state.CameraMode = globals.GetProperty("camera").GetInt32();
        state.FieldReturn = (BattleReturnMode)globals.GetProperty("fieldReturn").GetInt32();
        for (int index = 0; index < 512; index++) state.Variables[index] = (short)item.GetProperty("variables")[index].GetInt32();
        var party = item.GetProperty("party").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        var host = new Recorder { DialogueDone = item.GetProperty("dialogue").GetInt32() != 0 };
        var ev = new BattleEventInterpreter(new BattleEventProgram(file), state, host, position => party[position]) { Battle = battle };
        var actors = item.GetProperty("actors");
        for (int index = 0; index < 16; index++)
        {
            var a = actors[index]; var s = ev.Actors[index];
            for (int slot = 0; slot < 8; slot++) { s.Pc[slot] = (ushort)a.GetProperty("pc")[slot].GetInt32(); s.Priority[slot] = (byte)a.GetProperty("priority")[slot].GetInt32(); s.Routine[slot] = (byte)a.GetProperty("routine")[slot].GetInt32(); }
            s.Current = (byte)a.GetProperty("current").GetInt32(); s.CurrentRoutine = (byte)a.GetProperty("currentRoutine").GetInt32(); s.Requested = (byte)a.GetProperty("requested").GetInt32();
            s.Portrait = (byte)a.GetProperty("portrait").GetInt32(); s.WaitTicks = (short)a.GetProperty("waitTicks").GetInt32(); s.Waiting = a.GetProperty("waiting").GetBoolean();
            s.ChoreographyResource = unchecked((int)a.GetProperty("resource").GetUInt32()); s.ChoreographyHandle = unchecked((int)a.GetProperty("handle").GetUInt32());
            s.GearPhase = (byte)a.GetProperty("gearPhase").GetInt32(); s.ChoreographyBound = a.GetProperty("bound").GetBoolean();
        }
        for (int index = 0; index < 8; index++) ev.Operands[index] = (short)item.GetProperty("operands")[index].GetInt32();
        int Style(int index) => item.GetProperty("style")[index].GetInt32() & 0xffff;
        state.Dialogue = new() { X = Style(0), Y = Style(1), Width = Style(2), Height = Style(3), Flags = (uint)Style(4) };
        ev.ReturnCounter = (byte)item.GetProperty("counter").GetInt32();
        for (int index = 0; index < 16; index++) { ev.Busy[index] = item.GetProperty("busy")[index].GetBoolean(); ev.Started[index] = item.GetProperty("started")[index].GetBoolean(); }
        ev.MusicVolume = (byte)item.GetProperty("music").GetInt32();

        ev.Step(item.GetProperty("actor").GetInt32());

        var after = item.GetProperty("after"); var errors = new List<string>();
        void Check(string what, long expected, long actual) { if (expected != actual && errors.Count < 6) errors.Add($"{what} retail {expected:x} runtime {actual:x}"); }
        for (int index = 0; index < 16; index++)
        {
            var a = after.GetProperty("actors")[index]; var s = ev.Actors[index];
            for (int slot = 0; slot < 8; slot++) { Check($"a{index}.pc[{slot}]", a.GetProperty("pc")[slot].GetInt32(), s.Pc[slot]); Check($"a{index}.priority[{slot}]", a.GetProperty("priority")[slot].GetInt32(), s.Priority[slot]); Check($"a{index}.routine[{slot}]", a.GetProperty("routine")[slot].GetInt32(), s.Routine[slot]); }
            Check($"a{index}.current", a.GetProperty("current").GetInt32(), s.Current); Check($"a{index}.requested", a.GetProperty("requested").GetInt32(), s.Requested);
            Check($"a{index}.portrait", a.GetProperty("portrait").GetInt32(), s.Portrait); Check($"a{index}.wait", a.GetProperty("waitTicks").GetInt32(), s.WaitTicks); Check($"a{index}.waiting", a.GetProperty("waiting").GetInt32(), s.Waiting ? 1 : 0);
            Check($"a{index}.resource", a.GetProperty("resource").GetUInt32(), unchecked((uint)s.ChoreographyResource)); Check($"a{index}.handle", a.GetProperty("handle").GetUInt32(), unchecked((uint)s.ChoreographyHandle));
            Check($"a{index}.gear", a.GetProperty("gearPhase").GetInt32(), s.GearPhase); Check($"a{index}.bound", a.GetProperty("bound").GetInt32(), s.ChoreographyBound ? 1 : 0);
            if (index == item.GetProperty("actor").GetInt32()) Check($"a{index}.currentRoutine", a.GetProperty("currentRoutine").GetInt32(), s.CurrentRoutine);
        }
        int op = item.GetProperty("op").GetInt32();
        if (op is not (0x00 or 0x01 or 0x03 or 0x05 or 0x0d or 0x0e or 0x18 or 0x1b or 0x1c or 0x1d or 0x20 or 0x21 or 0x22 or 0x25 or 0x28 or 0x37 or 0x39 or 0x42 or 0x43 or 0x44 or 0x4a))
            for (int index = 0; index < 8; index++) Check($"operand[{index}]", (short)after.GetProperty("operands")[index].GetInt32(), ev.Operands[index]);
        for (int index = 0; index < 512; index++) Check($"var[{index}]", after.GetProperty("variables")[index].GetInt32(), state.Variables[index]);
        double[] style = [state.Dialogue.X, state.Dialogue.Y, state.Dialogue.Width, state.Dialogue.Height, state.Dialogue.Flags];
        for (int index = 0; index < 5; index++) Check($"style[{index}]", after.GetProperty("style")[index].GetInt32() & 0xffff, (long)style[index] & 0xffff);
        Check("halt", after.GetProperty("halt").GetInt32(), state.Halted ? 1 : 0);
        Check("counter", after.GetProperty("counter").GetInt32(), ev.ReturnCounter);
        for (int index = 0; index < 16; index++) { Check($"busy[{index}]", after.GetProperty("busy")[index].GetInt32(), ev.Busy[index] ? 1 : 0); Check($"started[{index}]", after.GetProperty("started")[index].GetInt32(), ev.Started[index] ? 1 : 0); }
        Check("music", after.GetProperty("music").GetInt32(), ev.MusicVolume);
        for (int index = 0; index < 16; index++) Check($"damageType[{index}]", after.GetProperty("damageTypes")[index].GetInt32(), host.DamageTypes[index]);
        for (int slot = 0; slot < BattleState.SlotCount; slot++) Check($"entity36[{slot}]", after.GetProperty("entity36")[slot].GetInt32(), battle[slot].Character.Status36 & 0xffff);
        var g = after.GetProperty("globals");
        Check("camera", g.GetProperty("camera").GetInt32(), state.CameraMode);
        Check("haltedByScript", g.GetProperty("haltedByScript").GetInt32(), state.HaltedByScript ? 1 : 0);
        Check("endRequested", g.GetProperty("endRequested").GetInt32(), state.EndRequested ? 1 : 0);
        Check("endByte", g.GetProperty("endByte").GetInt32(), state.EndRequested ? 1 : 0);
        Check("scriptedDefeat", g.GetProperty("scriptedDefeat").GetInt32(), state.ScriptedDefeat ? 1 : 0);
        Check("endResultOne", g.GetProperty("endResultOne").GetInt32(), ev.EndResultOne ? 1 : 0);
        Check("chainFormation", g.GetProperty("chainFormation").GetInt32(), state.Chain is { } chain ? chain.Formation + 1 : 0);
        // 8005954c is written also when the formation byte is ff (no chain); the runtime keeps the entry mode only with a chain.
        if (state.Chain is { } queued) Check("chainEntry", g.GetProperty("chainEntry").GetInt32(), (int)queued.Entry);
        Check("fieldReturn", g.GetProperty("fieldReturn").GetInt32(), (int)state.FieldReturn);
        if (op == 0x26 && state.ReturnDestination is { } destination)
        {
            Check("returnField", g.GetProperty("returnField").GetInt32(), destination.Field); Check("returnEntry", g.GetProperty("returnEntry").GetInt32(), destination.Entry); Check("returnMode", g.GetProperty("returnMode").GetInt32(), destination.Mode);
            if (destination.WorldMap is { } arrival) Check("returnYaw", g.GetProperty("returnYaw").GetInt32(), arrival.CameraYaw);
        }
        if (op == 0x27)
        {
            var (mode, movie, fade, frames) = host.LastMovie;
            Check("movieMode", g.GetProperty("movieMode").GetInt32(), mode); Check("movieFile", g.GetProperty("movieFile").GetInt32(), movie);
            Check("movieFade", g.GetProperty("movieFade").GetInt32(), fade); Check("movieFrames", g.GetProperty("movieFrames").GetInt32(), frames);
            Check("movieFlag", g.GetProperty("movieFlag").GetInt32(), 1); Check("movieRequest", g.GetProperty("movieRequest").GetInt32(), 1);
        }
        var retail = after.GetProperty("calls").EnumerateArray().Select(call => { var values = call.EnumerateArray().Select(v => v.GetInt64()).ToArray(); return Normalize(values[0], values.Skip(1)); }).ToList();
        var runtime = host.Calls.Select(call => Normalize(call[0], call.Skip(1))).ToList();
        if (!retail.SequenceEqual(runtime)) errors.Add($"calls retail [{string.Join(" ", retail)}] runtime [{string.Join(" ", runtime)}]");
        world.EndBattle();
        return errors.Count == 0 ? null : string.Join("; ", errors);
    }
}
