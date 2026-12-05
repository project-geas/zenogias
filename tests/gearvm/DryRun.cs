// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Tests.GearVm;

/// <summary>`dryrun [FRAMES]`: every Gear program on both discs (field rigs, party battle banks, enemy Gears) started on a
/// controller built from its rig by the one decoder and run for FRAMES frames (800aaa20 each) on a host with no battle:
/// counts programs that run to their frames, end or stop on themselves, and the first refusal of the others by opcode.
/// `rig R A [FRAMES]`: field rig R animation A, its pose per frame (bone rotations), for the presentation proof.</summary>
internal static class DryRun
{
    internal class Host : IGearHost
    {
        public (int Triangle, int Height) Ground(int x, int y, int z, int hint) => (-1, y);
        public int Random() => 0x1234;
        public int LandingGround(GearController controller, int x, int z) => 0;
        public int FollowGround(GearController controller, int x, int y, int z) => y;
    }

    public static int Run(string[] discs, int frames)
    {
        int programs = 0, ran = 0; var kinds = new SortedDictionary<string, (int Programs, int Ran)>(); var refused = new SortedDictionary<string, (int Count, string Example)>(); long instructions = 0;
        for (int number = 1; number <= discs.Length; number++)
        {
            using var disc = XenoDisc.OpenImage(discs[number - 1]);
            var overlay = XenoDisc.Unpack(disc.DirectoryFile(GearRigSource.BattleOverlayDirectory, GearRigSource.BattleOverlayFile));
            foreach (var set in GearPrograms.All(disc))
            {
                GearRigData rig;
                try
                {
                    var parts = set.Name.Split('.');
                    rig = parts[0] switch
                    {
                        "field" => GearRigSource.Load(disc, int.Parse(parts[1])),
                        "party" => GearRigSource.PartyGear(disc, overlay, int.Parse(parts[1])),
                        _ => GearRigSource.EnemyGear(disc, int.Parse(parts[1]), int.Parse(parts[2])),
                    };
                }
                catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException or IndexOutOfRangeException) { continue; }
                for (int animation = 0; animation < rig.Programs.Length; animation++)
                {
                    if (rig.Programs[animation].Length == 0) continue;
                    programs++; string kind = set.Name.Split('.')[0]; kinds.TryGetValue(kind, out var k); kinds[kind] = (k.Programs + 1, k.Ran);
                    var vm = new Xeno.Battle.GearVm(new Host()) { ConditionValue = Xeno.Battle.GearVm.Distance };
                    var controller = new GearController { Skeleton = GearSkeleton.FromRig(rig), Name = set.Name, Slot = 0 };
                    controller.Skeleton.Set8(0, 6, 1);
                    // A copy: 30/31 count in the program bytes.
                    var copies = rig.Programs.Select(p => (byte[])p.Clone()).ToArray();
                    controller.Programs = a => a < copies.Length && copies[a].Length > 0 ? copies[a] : null;
                    controller.MotionScale = (int)Math.Round(rig.Scale * 4096); controller.Set8(0x34, 1);
                    try
                    {
                        vm.Start(controller, animation);
                        for (int frame = 0; frame < frames; frame++) vm.Frame(controller, 1, 0);
                        ran++; kinds[kind] = (kinds[kind].Programs, kinds[kind].Ran + 1);
                    }
                    catch (Exception error) when (error is GearProgramException or System.IO.InvalidDataException)
                    {
                        string message = error.Message;
                        int at = message.IndexOf("opcode ", StringComparison.Ordinal);
                        string key = at >= 0 && message.Contains("not implemented") ? message.Substring(at, 9) : message.Length > 90 ? message[..90] : message;
                        refused.TryGetValue(key, out var seen);
                        refused[key] = (seen.Count + 1, seen.Example ?? $"{number}:{set.Name}.{animation}");
                    }
                    instructions += vm.Executed;
                }
            }
        }
        Console.WriteLine($"GEARVM_DRYRUN programs={programs} ran_{frames}_frames={ran} refused={programs - ran} instructions={instructions} " + string.Join(' ', kinds.Select(p => $"{p.Key}={p.Value.Ran}/{p.Value.Programs}")));
        foreach (var (key, value) in refused.OrderByDescending(item => item.Value.Count).Take(40)) Console.WriteLine($"  {value.Count,6} {key} (e.g. {value.Example})");
        return 0;
    }

    public static int Rig(string disc1, int resource, int animation, int frames)
    {
        using var disc = XenoDisc.OpenImage(disc1);
        var rig = GearRigSource.Load(disc, resource);
        var vm = new Xeno.Battle.GearVm(new Host()) { ConditionValue = Xeno.Battle.GearVm.Distance };
        var controller = new GearController { Skeleton = GearSkeleton.FromRig(rig), Name = $"field.{resource}" };
        controller.Skeleton.Set8(0, 6, 1);
        controller.Programs = rig.Program;
        controller.MotionScale = (int)Math.Round(rig.Scale * 4096); controller.Set8(0x34, 1);
        vm.Start(controller, animation);
        var poses = new HashSet<string>();
        for (int frame = 0; frame < frames; frame++)
        {
            vm.Frame(controller, 1, 0);
            var s = controller.Skeleton;
            string pose = string.Join(",", Enumerable.Range(1, s.Count - 1).Select(r => $"{s.S16(r, 0x54)}/{s.S16(r, 0x56)}/{s.S16(r, 0x58)}"));
            poses.Add(pose);
            if (frame % 15 == 0) Console.WriteLine($"  frame {frame} cursor 0x{controller.Cursor:x} bone1 rot {s.S16(Math.Min(1, s.Count - 1), 0x54)},{s.S16(Math.Min(1, s.Count - 1), 0x56)},{s.S16(Math.Min(1, s.Count - 1), 0x58)} root ({s.S32(0, 0x5c)},{s.S32(0, 0x60)},{s.S32(0, 0x64)})");
        }
        Console.WriteLine($"GEARVM_RIG rig={resource} animation={animation} frames={frames} distinct_poses={poses.Count} instructions={vm.Executed}");
        return poses.Count > 1 ? 0 : 1;
    }
}

/// <summary>`programs`: per field rig, the program table: null slots and whether its end entry (count + 1 after the pose
/// entry) is the container's end, so that animation = count runs the part that follows (<see cref="GearRigData.TableEnd"/>).</summary>
internal static class ProgramTables
{
    public static int Run(string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        int nulls = 0, ends = 0, rigs = 0, homes = 0;
        for (int rig = 0; rig < GearRigSource.Count; rig++)
        {
            GearRigData data;
            try { data = GearRigSource.Load(disc, rig); } catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException or IndexOutOfRangeException) { continue; }
            rigs++;
            for (int a = 0; a < data.Programs.Length; a++) if (data.Programs[a].Length == 0) nulls++;
            if (data.Programs.Length > 0 && data.Programs[0].Length > 0)
            {
                // 800ace70: animation 0 places the root at the Gear's own home with 4a fdh (who else would after 8009ec4c).
                bool home = false;
                try { foreach (var (_, i) in GearProgramDecoder.Reachable(data.Programs[0])) if (i.Opcode == 0x4a && i.Argument == 0xfd) home = true; } catch (System.IO.InvalidDataException) { }
                if (home) homes++;
            }
            if (data.TableEnd != null) ends++;
            else Console.WriteLine($"rig {rig}: the program table has no end entry");
        }
        // The battle's party Gears: animation 0 (started at setup, 800a9464) places the root at the home (4a fdh, 800ace70).
        var overlay = XenoDisc.Unpack(disc.DirectoryFile(GearRigSource.BattleOverlayDirectory, GearRigSource.BattleOverlayFile));
        int party = 0, partyHomes = 0;
        for (int gear = 0; gear < 64; gear++)
        {
            GearRigData data;
            try { data = GearRigSource.PartyGear(disc, overlay, gear); } catch (Exception) { break; }
            party++;
            try { foreach (var (_, i) in GearProgramDecoder.Reachable(data.Programs[0])) if (i.Opcode == 0x4a && i.Argument == 0xfd) { partyHomes++; break; } } catch (System.IO.InvalidDataException) { }
            // Each 04 (800ab1fc: bundle file 800c3530[index] + argument) the Gear's programs reach.
            var bundles = new SortedSet<string>();
            for (int animation = 0; animation < data.Programs.Length; animation++)
            {
                var program = data.Programs[animation];
                try { foreach (var (at, i) in GearProgramDecoder.Reachable(program)) if (i.Opcode == 0x04) bundles.Add($"{(short)(program[at + 2] | program[at + 3] << 8)}+{i.Argument}"); } catch (System.IO.InvalidDataException) { }
            }
            Console.WriteLine($"GEARVM_PARTY_GEAR gear={gear} bundles={string.Join(',', bundles)}");
        }
        Console.WriteLine($"GEARVM_PROGRAM_TABLES rigs={rigs} end_entry={ends} null_slots={nulls} field_rig_home_4a_fd={homes} party_gears={party} party_home_4a_fd={partyHomes}");
        return 0;
    }
}

/// <summary>`disasm KIND N [ANIMATION]` (field R / party G): the reachable instructions of a rig's programs.</summary>
internal static class Disassembly
{
    public static int Run(string image, string kind, int number, int only)
    {
        using var disc = XenoDisc.OpenImage(image);
        var rig = kind == "party" ? GearRigSource.PartyGear(disc, XenoDisc.Unpack(disc.DirectoryFile(GearRigSource.BattleOverlayDirectory, GearRigSource.BattleOverlayFile)), number) : GearRigSource.Load(disc, number);
        for (int animation = 0; animation < rig.Programs.Length; animation++)
        {
            if (only >= 0 && animation != only) continue;
            var program = rig.Programs[animation]; if (program.Length == 0) continue;
            Console.WriteLine($"animation {animation} ({program.Length} bytes)");
            try
            {
                foreach (var (at, i) in GearProgramDecoder.Reachable(program))
                    Console.WriteLine($"  {at:x4}: {i.Opcode:x2} {i.Argument:x2} {Convert.ToHexString(program, at + 2, i.Length - 2).ToLowerInvariant()}");
            }
            catch (System.IO.InvalidDataException error) { Console.WriteLine($"  {error.Message}"); }
        }
        return 0;
    }
}

/// <summary>`abilities`: every 71 (800addf8, the ability resource 73 casts) in the reachable programs of the field/enemy rigs,
/// the party Gears and the Gear bundles of directory 2ah, with its operand.</summary>
internal static class AbilityScan
{
    public static int Run(string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        void Scan(string name, byte[]? program)
        {
            if (program == null || program.Length == 0) return;
            try
            {
                foreach (var (_, i) in GearProgramDecoder.Reachable(program))
                    if (i.Opcode == 0x71 && i.Offset + 3 < program.Length) Console.WriteLine($"ABILITY71 {name} at 0x{i.Offset:x} argument {i.Argument} resource {program[i.Offset + 2] | program[i.Offset + 3] << 8}");
            }
            catch (System.IO.InvalidDataException) { }
        }
        for (int rig = 0; rig < GearRigSource.Count; rig++)
        {
            GearRigData data;
            try { data = GearRigSource.Load(disc, rig); } catch (Exception error) when (error is System.IO.InvalidDataException or ArgumentException or IndexOutOfRangeException) { continue; }
            for (int a = 0; a < data.Programs.Length; a++) Scan($"rig {rig} animation {a}", data.Programs[a]);
        }
        var overlay = XenoDisc.Unpack(disc.DirectoryFile(GearRigSource.BattleOverlayDirectory, GearRigSource.BattleOverlayFile));
        for (int gear = 0; gear < 64; gear++)
        {
            GearRigData data;
            try { data = GearRigSource.PartyGear(disc, overlay, gear); } catch (Exception) { break; }
            for (int a = 0; a < data.Programs.Length; a++) Scan($"party gear {gear} animation {a}", data.Programs[a]);
        }
        int files = Xeno.Battle.BattleEffectBanks.DirectorySize(disc, Xeno.Battle.BattleEffectBanks.GearBundleDirectory);
        for (int file = 0; file < files; file++)
        {
            byte[][] parts;
            try { parts = ResourceContainer.Split(disc.DirectoryFile(Xeno.Battle.BattleEffectBanks.GearBundleDirectory, file)); } catch (Exception) { continue; }
            if (parts.Length < 2 || parts[0].Length < 8) continue;
            byte[][] animations;
            try { animations = ResourceContainer.Split(parts[0]); } catch (Exception) { continue; }
            for (int entry = 1; entry < animations.Length; entry++) Scan($"bundle file {file + 2} animation {entry + 0x4f:x}", animations[entry]);
        }
        return 0;
    }
}
