// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>
/// Power components +10h of a physical record (80096fbc). Bits 08h (on foot) and 18h (mounted) add stack bytes the routine
/// never filled, and bits 07h are read by no handler; the sum is discarded by power mode 1 (80097340) and an ether mode 2
/// (80097394). Such a record decodes and calculates exactly as the same record without those bits (same damage, same rand()
/// draws); where the sum is used (mode 0, a non-ether mode 2) the record stays refused.
/// </summary>
internal static class GearComponentEtherContracts
{
    public static void Run()
    {
        int checks = 0;
        // A mounted Ether record of the Gear-Ether shape (flags 8101h, modes 1/1, element 08h), components d8h / 04h / 00h.
        static byte[] Record(int components, int powerMode, int flags)
        {
            var raw = new byte[BattleAttackRecord.Size];
            raw[0] = 0x01; raw[1] = 0x10; raw[10] = (byte)flags; raw[11] = (byte)(flags >> 8);
            raw[0x10] = (byte)components; raw[0x11] = 20; raw[0x14] = 20; raw[0x16] = 0; raw[0x1a] = (byte)powerMode; raw[0x1b] = 1; raw[0x22] = 0x08;
            return raw;
        }
        (long Hp, uint Seed, int Type) Calculate(byte[] raw, uint seed)
        {
            var decoded = BattleAttackRecord.Decode(raw, true, out var reason) ?? throw new Exception("Gear Ether record refused: " + reason);
            using var stream = new MemoryStream(); using (var writer = new Utf8JsonWriter(stream)) { writer.WriteStartArray(); decoded.Write(writer); writer.WriteEndArray(); }
            using var records = JsonDocument.Parse(stream.ToArray());
            var world = new XenoWorld { RandomSeed = seed };
            var pilot = new CharacterState(1) { Hp = 900, MaxHp = 900, Ep = 50, MaxEp = 50, Ether = 60, CommandLoadout = 1 };
            pilot.Gear.Hp = 5000; pilot.Gear.MaxHp = 5000; pilot.Gear.EngineOutput = 3000; pilot.Gear.Fuel = 2000; pilot.Gear.MaxFuel = 2000; pilot.Gear.Attribute74 = 2;
            world.Roster.AddInactive(pilot); world.Roster.SetActive(new[] { 1 }); foreach (var actor in world.Roster.Active) actor.Available = true;
            var b = world.BeginBattle(); b[0].SetBody(true);
            var enemy = new CharacterState(3) { Hp = 4000, MaxHp = 4000, EtherDefence = 30 }; enemy.Gear.Hp = 20000; enemy.Gear.MaxHp = 20000;
            b[3].SetEnemy(enemy); b[3].SetBody(true);
            var targets = new[] { b[3] }; var profile = AttackProfile.Import(records.RootElement, b[0], targets);
            var executor = new CommandExecutor<XenoWorld, CombatCommand>(new XenogearsCombatRules());
            b.Queue.Requested = 1; b.Queue.ExpectedProgram = BattleProgram.PlayerTechnique;
            b.PlayerPlan.Add(new(BattleActionKind.Attack, TargetMask: 1 << 3));
            Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.BeginSequence, b[0])));
            Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.CalculatePlan, b[0], Targets: targets, Profiles: new[] { profile })));
            var result = (enemy.Gear.Hp, world.RandomSeed, b.Queue.Playback.Preparation[0].Impact[3].Type & 255);
            world.EndBattle();
            return result;
        }
        foreach (uint seed in new uint[] { 0x52e6b438, 0x269e0d37, 0x1818e811, 7 })
        {
            var plain = Calculate(Record(0x00, 1, 0x8101), seed);
            if (plain.Hp >= 20000) throw new Exception($"Gear Ether reference case dealt no damage (seed {seed:x}).");
            foreach (int components in new[] { 0xd8, 0xd4, 0x04, 0x18 })
            {
                var other = Calculate(Record(components, 1, 0x8101), seed); checks++;
                if (other != plain) throw new Exception($"Components {components:x2} changed a mode-1 Gear Ether result: {other} vs {plain}.");
            }
        }
        foreach (var (components, mode, flags, mounted) in new[] { (0x10, 0, 0x0000, true), (0x08, 0, 0x0000, true), (0x08, 0, 0x0000, false), (0x10, 2, 0x0000, true) })
        {
            var raw = Record(components, mode, flags); raw[0x1b] = 0; raw[0x22] = 0; checks++;
            if (BattleAttackRecord.Decode(raw, mounted, out _) != null) throw new Exception($"Components {components:x2} with a used sum (mode {mode}) decoded.");
        }
        Console.WriteLine($"GEAR_COMPONENT_ETHER_PASS checks={checks}");
    }
    private static void Check(CommandResult result) => ContractHelpers.Check(result);
}
