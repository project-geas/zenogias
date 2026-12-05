// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>Gear result kind 10 (8009e364, table 800c34dc entry 10): type 2 with the attacker entity's Ether byte (+5bh)
/// times the record's power; the record's ether flag only feeds the cast roll of a loadout-1 attacker.</summary>
internal static class GearEtherRepairContracts
{
    public static void Run()
    {
        var raw = new byte[BattleAttackRecord.Size];
        raw[0] = 0x00; raw[1] = 0x10; raw[10] = 0x01; raw[11] = 0x81; raw[0x11] = 50; raw[0x16] = 10;
        var decoded = BattleAttackRecord.Decode(raw, true, out var reason) ?? throw new Exception("Gear kind 10 refused: " + reason);
        if (decoded.Operation != "gear_ether_repair") throw new Exception("Gear kind 10 decoded as " + decoded.Operation);
        if (BattleAttackRecord.Decode(raw, false, out _) != null) throw new Exception("On-foot kind 10 decoded.");
        using var stream = new MemoryStream(); using (var writer = new Utf8JsonWriter(stream)) { writer.WriteStartArray(); decoded.Write(writer); writer.WriteEndArray(); }
        using var records = JsonDocument.Parse(stream.ToArray());
        var world = new XenoWorld { RandomSeed = 0x1818e811 };
        var caster = new CharacterState(7) { Hp = 900, MaxHp = 900, Ep = 60, MaxEp = 60, Ether = 61, CommandLoadout = 7 };
        caster.Gear.Hp = 9000; caster.Gear.MaxHp = 9000;
        var ally = new CharacterState(0) { Hp = 900, MaxHp = 900 }; ally.Gear.Hp = 1000; ally.Gear.MaxHp = 9000;
        world.Roster.AddInactive(caster); world.Roster.AddInactive(ally); world.Roster.SetActive(new[] { 7, 0 }); foreach (var actor in world.Roster.Active) actor.Available = true;
        var b = world.BeginBattle(); b[0].SetBody(true); b[1].SetBody(true);
        var targets = new[] { b[1] }; var profile = AttackProfile.Import(records.RootElement, b[0], targets);
        var executor = new CommandExecutor<XenoWorld, CombatCommand>(new XenogearsCombatRules());
        b.Queue.Requested = 1; b.Queue.ExpectedProgram = BattleProgram.PlayerTechnique;
        b.PlayerPlan.Add(new(BattleActionKind.Attack, TargetMask: 1 << 1));
        uint seed = world.RandomSeed;
        Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.BeginSequence, b[0])));
        Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.CalculatePlan, b[0], Targets: targets, Profiles: new[] { profile })));
        var packet = b.Queue.Playback.Preparation[0].Impact[1];
        if ((packet.Type & 255) != 2 || packet.Amount != 61 * 50) throw new Exception($"Gear kind 10 result {packet.Type}/{packet.Amount}, expected 2/{61 * 50}.");
        if (world.RandomSeed != seed) throw new Exception("Gear kind 10 drew rand() for a loadout-7 caster.");
        Console.WriteLine($"GEAR_ETHER_REPAIR_PASS amount={packet.Amount}");
    }
    private static void Check(CommandResult result) => ContractHelpers.Check(result);
}
