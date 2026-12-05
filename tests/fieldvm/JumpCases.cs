// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>
/// The jump cases of retail_mover_cases.py (kind "jump"): the controlled actor on a real field walkmesh, drawn by the party
/// sprite bank of drawing 0 on the one sprite interpreter over its <see cref="FieldActor.Model"/> record, run frame by frame
/// as retail runs them: a7 (the player's script), the actor frame (<see cref="FieldInterpreter.ActorFrame"/>, 8008110c after
/// the scripts) and the draw pass's sprite tick (80023210 under 80075360's conditions). Every frame's script entity words,
/// the object record (pointers excluded), its program cursor, the travel record, a7's words, the pad mask and the pad
/// resets (80035db0) are compared with retail's.
/// </summary>
internal static class JumpCases
{
    private const int Start = 0x200;
    private static readonly int[] Pointers = [0x20, 0x24, 0x44, 0x48, 0x4c, 0x50, 0x54, 0x58, 0x60, 0x64, 0x68, 0x6c, 0x70, 0x74, 0x7c, 0x88];

    /// <summary>The host's part of 800821f4 and the travel record, as XenoFieldHost keeps them for a sprite object.</summary>
    private sealed class Host(Func<FieldInterpreter> vm) : UnboundFieldHost(0, 0xff, 0xff)
    {
        public BattleEffectTask Task = null!;
        public new BattleEffectVm Sprites = null!;
        public override void ActorChanged(int actor, ActorChange change)
        {
            if (change != ActorChange.Animation) return;
            var entity = vm().Entities[actor];
            if ((entity.Flags4 & 0x2000) != 0) throw new InvalidOperationException("a Gear actor's animation (801e8330) is outside the jump cases");
            int animation = (short)Actor(actor).Animation; if (animation == 0xff) animation = 0;
            if ((entity.Flags4 & 0x1000000) == 0) Sprites.StartAnimation(Task, animation);   // 800822c8: 800245d8
        }
        public override int? TravelSignal(int actor) => Task.Signal;
        /// <summary>80080968's word as XenoFieldHost reads it: the actor's triangle on its layer of the one walk surface.</summary>
        public override int SurfaceMaterial(int actor)
        {
            if (vm().WalkSurface is not { } surface) return 0;
            int layer = ActorLayer(actor);
            return (uint)layer < (uint)surface.Layers ? unchecked((int)surface.MaterialOf(layer, Actor(actor).Triangles[layer & 3])) : 0;
        }
    }

    private sealed class Objects : IBattleEffectHost
    {
        private static InvalidOperationException Battle(string what) => new($"jump case sprite program: {what} is a battle's");
        public int Random() => throw Battle("ac");
        public int ActionResult(BattleEffectTask task) => throw Battle("f8");
        public bool ComboActive => throw Battle("the Combo flag");
        public void Drew(BattleEffectTask task) { }
        public void Sound(BattleEffectTask task, object soundSet, int sound, uint routine) => throw Battle("a sound set");
        public void StopSound(BattleEffectTask task, object soundSet, int sound) => throw Battle("a sound set");
        public void Fade(int mode, int red, int green, int blue, int duration) => throw Battle("ca");
        public void Shake(int x, int y, int z, int duration) => throw Battle("cb");
        public void GearAnimation(int slot, int sourceMask, int animation) => throw Battle("a Gear reaction");
        public void FrameCamera(int mask) => throw Battle("the camera");
        public (int X, int Z) Home(int slot) => throw Battle("a home");
        public int Character(int slot) => throw Battle("a combatant");
        public void HitCue(BattleEffectTask task) => throw Battle("8b");
        public BattleEffectTask? SlotSprite(int slot) => null;
        public void Spawned(BattleEffectTask child) { }
        public void Released(BattleEffectTask task) { }
    }

    public static int Run(JsonElement root, Dictionary<string, byte[]> raw, string disc, Xeno.Battling.BattlingArctangent arctangent, out string summary)
    {
        byte[] overlay; Xeno.Disc.SpriteBank bank;
        using (var image = Xeno.Disc.XenoDisc.OpenImage(disc))
        {
            overlay = Xeno.Disc.XenoDisc.Unpack(image.DirectoryFile(Xeno.Disc.FieldVram.OverlayDirectory, Xeno.Disc.FieldVram.OverlayFile));
            bank = new Xeno.Disc.SpriteBank(Xeno.Disc.XenoDisc.Unpack(image.DirectoryFile(Xeno.Disc.XenoDisc.FileTableDirectory, 3)));   // field file 5
        }
        int passed = 0, failed = 0, frames = 0, landed = 0, ledge = 0, across = 0;
        var kinds = new SortedDictionary<string, (int Pass, int Fail)>();
        var fieldBanks = new Dictionary<(int, int), Xeno.Disc.SpriteBank>();
        int number = -1;
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            number++;
            if (item.GetProperty("kind").GetString() != "jump") continue;
            string label = "jump:" + item.GetProperty("target").GetString();
            string? mismatch;
            var caseBank = bank;
            if (item.GetProperty("actor").TryGetProperty("gear_bank", out var gearFile))
            {
                // A party member riding its Gear draws the slot Gear actor's object (op 16 exchanges entity +4 with
                // 8006f990 + 4*slot, 800a0a3c..800a0ac0), which 5c (800a0228) draws from the slot's bank: directory 4 file N.
                int file = gearFile.GetInt32();
                if (!fieldBanks.TryGetValue((-1, file), out caseBank!))
                {
                    using var image = Xeno.Disc.XenoDisc.OpenImage(disc);
                    fieldBanks[(-1, file)] = caseBank = new Xeno.Disc.SpriteBank(Xeno.Disc.XenoDisc.Unpack(image.DirectoryFile(Xeno.Disc.XenoDisc.FileTableDirectory, file)));
                }
            }
            else if (item.GetProperty("actor").TryGetProperty("bank", out var member))
            {
                // A field's own sprite member (the party's Gear drawing under fe 1e: 800a09a4..800a09fc), not drawing 0.
                int field = member[0].GetInt32(), index = member[1].GetInt32();
                if (!fieldBanks.TryGetValue((field, index), out caseBank!))
                {
                    using var image = Xeno.Disc.XenoDisc.OpenImage(disc);
                    var archive = Xeno.Disc.FieldArchive.Load(image, field);
                    fieldBanks[(field, index)] = caseBank = new Xeno.Disc.SpriteBank(Xeno.Disc.FieldArchive.Members(archive.SpriteBanks)[index].ToArray());
                }
            }
            try { mismatch = Compare(item, raw, arctangent, overlay, caseBank); }
            catch (Exception error) { mismatch = "threw " + error.Message + (Environment.GetEnvironmentVariable("FIELDVM_TRACE") == "1" ? error.StackTrace : ""); }
            var retail = item.GetProperty("frames").EnumerateArray().ToList();
            frames += retail.Count;
            if (retail.Any(f => (f.GetProperty("flags0").GetUInt32() & 0x800) != 0) && (retail[^1].GetProperty("flags0").GetUInt32() & 0x800) == 0) landed++;
            if (item.GetProperty("target").GetString() == "ledge")
            {
                ledge++;
                if (mismatch == null && (retail[^1].GetProperty("position")[0].GetInt32() >> 16) < -800) across++;
            }
            var tally = kinds.GetValueOrDefault(label);
            if (mismatch == null) { passed++; tally.Pass++; }
            else { failed++; tally.Fail++; if (failed <= 10) Console.WriteLine($"MISMATCH #{number} {label} field {item.GetProperty("actor").GetProperty("field").GetString()}: {mismatch}"); }
            kinds[label] = tally;
        }
        summary = $"retail jump cases: {passed} match, {failed} differ ({string.Join(" ", kinds.Select(k => $"{k.Key}:{k.Value.Pass}/{k.Value.Pass + k.Value.Fail}"))}; {frames} frames, {landed} jumped and landed); field 15 ledge: {across} of {ledge} across the gap as retail";
        return failed;
    }

    private static int[] Ints(JsonElement e) => EncounterCases.Ints(e);

    private static string? Compare(JsonElement item, Dictionary<string, byte[]> raw, Xeno.Battling.BattlingArctangent arctangent, byte[] overlay, Xeno.Disc.SpriteBank bank)
    {
        var a = item.GetProperty("actor");
        var mesh = new Xeno.Disc.FieldWalkmesh(raw[a.GetProperty("field").GetString()!]);
        var file = new byte[FieldScript.EntryTable + 64 + Start + 0x400];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FieldScript.ActorCountOffset), 1);
        file.AsSpan(FieldScript.EntryTable + 64 + Start, 0x400).Fill(0xa7);                          // the player's script: a7 every frame
        var variables = new FieldVariableBank(new ScriptVariables(0, 0x400), new ScriptVariables(0x400, 0x400));
        FieldInterpreter vm = null!;
        var host = new Host(() => vm)
        {
            Atan2 = arctangent.Atan2, ControlledActor = 0, Walkmesh = mesh, MoveMask = 0xffff,
            Overlay = address => BinaryPrimitives.ReadUInt16LittleEndian(overlay.AsSpan((int)((uint)address - Xeno.Disc.FieldVram.OverlayBase))),
            AlternatePadDirections = a.GetProperty("alternate").GetInt32() != 0, SurfacePushScale = 0x1000, SurfacePushHeading = 0,
        };
        host.Camera.ViewHeading = a.GetProperty("view").GetInt32();
        for (int index = 0; index < 4; index++) host.DialogueWindows[index].Choice = -1;
        var launch = Ints(a.GetProperty("launch"));
        host.LaunchTicks = launch[0]; host.LaunchCounter = launch[1]; host.LaunchEnabled = launch[2]; host.LaunchAnimation = launch[3];
        vm = new FieldInterpreter(new FieldScript(file), variables, host) { ActorsSettled = true };
        vm.Trail.KeepUp = (byte)a.GetProperty("keep_up").GetInt32();
        vm.Trail.Index[0] = a.GetProperty("trail").GetInt32(); vm.StillFrames = (short)a.GetProperty("still").GetInt32(); vm.JumpTrailIndex = 0x5a5a;
        var entity = vm.Entities[0]; var actor = host.Actor(0);
        entity.Pc = Start; entity.ObjectFlags = 0x240;
        entity.Flags0 = a.GetProperty("flags0").GetUInt32(); entity.Flags4 = a.GetProperty("flags4").GetUInt32();
        var triangles = Ints(a.GetProperty("triangles")); for (int l = 0; l < 4; l++) actor.Triangles[l] = (short)triangles[l];
        host.SetActorLayer(0, a.GetProperty("layer").GetInt32());
        actor.Material = (int)a.GetProperty("material").GetUInt32(); actor.Height = (ushort)a.GetProperty("height").GetInt32(); actor.Radius = (ushort)a.GetProperty("radius").GetInt32();
        var p = Ints(a.GetProperty("position")); var position = new Fixed3(p[0], p[1], p[2]); host.Positions[0] = position; actor.Located = position;
        actor.Previous = position.Integer;
        var n = Ints(a.GetProperty("normal")); host.Normals[0] = (n[0], n[1], n[2]);
        actor.WalkHeight = (short)a.GetProperty("walk_height").GetInt32(); actor.Carrier = 0xff; actor.Linked = 0xff;
        actor.AnimationSpeed = 0x100; actor.Character = 0; actor.IdleAnimation = 0; actor.Animation = 0; actor.WalkAnimation = (ushort)a.GetProperty("walk_animation").GetInt32();
        actor.Direction = actor.Direction106 = actor.Direction108 = 0x8000; actor.TurnRate11E = 0x200;
        Convert.FromHexString(a.GetProperty("record").GetString()!).CopyTo(actor.Model, 0);

        // The drawn object: the party bank's set attached (+44 = +48), its picture origin 0, alias table, the travel record.
        var sprites = new BattleEffectVm(new Objects()) { OverlayStep = false, FrameSkip = 1, Arctangent = arctangent };
        var task = new BattleEffectTask(actor.Model) { Name = "jump case", Primary = bank, Code = bank.Data, Attached = bank, Travel = new byte[BattleEffectTask.TravelSize] };
        task.Animations = animation => (bank.Data, bank.AnimationHeader(animation));
        task.AliasTable = bank.AnimationTable + ((bank.U16(bank.AnimationTable) & 0x3f) + 1) * 2;
        task.SetObject16(6, 0x1000); task.SetObject16(8, 0x1000); task.SetObject16(0xa, 0x1000);
        host.Task = task; host.Sprites = sprites;
        sprites.StartAnimation(task, 0);                                                              // 80076f38

        int frame = 0;
        foreach (var expected in item.GetProperty("frames").EnumerateArray())
        {
            var pad = item.GetProperty("pads")[frame];
            host.Buttons = pad[0].GetInt32(); host.PressedButtons = pad[1].GetInt32(); host.PlayerControlTicked = false;
            vm.Select(0); vm.Yielded = false; vm.Step();                                              // a7
            vm.ActorFrame();                                                                          // 8008110c
            if ((entity.ObjectFlags & 0x60) == 0x40 && (entity.Flags4 & 0x600) != 0x200 && (entity.Flags4 & 0x1000) == 0 && (entity.Flags0 & 1) == 0)
                sprites.Tick(task);                                                                   // 80075360..800753fc: 80023210
            string? problem = Words(expected, vm, host, task);
            if (problem != null) return $"frame {frame} (pad {pad[0].GetInt32():x4}/{pad[1].GetInt32():x2}): {problem} [runtime velocity ({actor.Velocity.X:x},{actor.Velocity.Y:x},{actor.Velocity.Z:x}) +0x72 {actor.WalkHeight} mask {host.MoveMask:x}]";
            frame++;
        }
        return null;
    }

    private static string? Words(JsonElement e, FieldInterpreter vm, Host host, BattleEffectTask task)
    {
        var entity = vm.Entities[0]; var actor = host.Actor(0);
        string? Check(string name, long retail, long runtime) => retail == runtime ? null : $"{name} retail {retail:x}, runtime {runtime:x}";
        string? Triple(string name, int[] retail, Fixed3 runtime) => retail[0] == runtime.X && retail[1] == runtime.Y && retail[2] == runtime.Z ? null : $"{name} retail ({retail[0]:x},{retail[1]:x},{retail[2]:x}), runtime ({runtime.X:x},{runtime.Y:x},{runtime.Z:x})";
        var normal = host.Normals[0];
        var problem = Check("+0", e.GetProperty("flags0").GetUInt32(), entity.Flags0)
            ?? Check("+4", e.GetProperty("flags4").GetUInt32(), entity.Flags4)
            ?? Triple("+0x20", Ints(e.GetProperty("position")), host.Positions[0])
            ?? Check("+0x10", e.GetProperty("layer").GetInt32(), host.ActorLayer(0))
            ?? (Ints(e.GetProperty("triangles")).SequenceEqual(actor.Triangles.Select(t => (int)t)) ? null : $"+8 retail [{string.Join(',', Ints(e.GetProperty("triangles")))}], runtime [{string.Join(',', actor.Triangles)}]")
            ?? Check("+0x14", e.GetProperty("material").GetUInt32(), (uint)actor.Material)
            ?? Triple("+0x30", Ints(e.GetProperty("velocity")), actor.Velocity)
            ?? Triple("+0x50", Ints(e.GetProperty("normal")), new Fixed3(normal.X, normal.Y, normal.Z))
            ?? Check("+0x72", e.GetProperty("walk_height").GetInt32(), actor.WalkHeight)
            ?? Check("+0x74", e.GetProperty("carrier").GetInt32(), actor.Carrier)
            ?? Check("+0xf0", e.GetProperty("fall").GetInt32(), actor.Fall)
            ?? Check("+0xe8", e.GetProperty("animation").GetInt32(), (short)actor.Animation)
            ?? Check("+0x104", e.GetProperty("direction")[0].GetInt32(), actor.Direction)
            ?? Check("+0x106", e.GetProperty("direction")[1].GetInt32(), actor.Direction106)
            ?? Check("program +64", e.GetProperty("cursor").GetInt32(), task.Cursor)
            ?? Check("program +58", e.GetProperty("header").GetInt32(), task.Header)
            ?? Check("800adb02", e.GetProperty("still").GetInt32(), vm.StillFrames)
            ?? Check("800adb28", e.GetProperty("jump_trail").GetInt32(), vm.JumpTrailIndex)
            ?? Check("800b2342", e.GetProperty("launch_counter").GetInt32(), (short)host.LaunchCounter)
            ?? Check("800adb00", e.GetProperty("mask").GetInt32(), host.MoveMask)
            ?? Check("80035db0 calls", e.GetProperty("resets").GetInt32(), host.PadResets);
        if (problem != null) return problem;
        var record = (byte[])actor.Model.Clone();
        foreach (int pointer in Pointers) for (int b = 0; b < 4; b++) record[pointer + b] = 0;
        var retail = Convert.FromHexString(e.GetProperty("record").GetString()!);
        var differences = Enumerable.Range(0, BattleEffectTask.RecordSize).Where(i => retail[i] != record[i]).Select(i => $"+{i:x2} {record[i]:x2}!={retail[i]:x2}").ToList();
        if (differences.Count > 0) return "object record (runtime!=retail) " + string.Join(' ', differences.Take(8));
        var travel = Convert.FromHexString(e.GetProperty("travel").GetString()!);
        if (!travel.SequenceEqual(task.Travel!)) return $"travel record retail {Convert.ToHexStringLower(travel)}, runtime {Convert.ToHexStringLower(task.Travel!)}";
        return null;
    }
}
