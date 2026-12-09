// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>
/// On-foot ether records of two shapes the disc holds: an ether Recovery (kind 6, flags 0101h; 800957d8) and an ether
/// physical record with power mode 2 and defence mode 0 (flags 8501h; 80096fbc / 80097610). The Recovery runs
/// 8009ac48(recipient, 1) first, which acts only for an ether record; the defence step skips the +84h bit 100h boost for an
/// ether record (8009768c..800976c8).
/// </summary>
internal static class EtherRecordContracts
{
    public static void Run()
    {
        int checks = 0;
        static byte[] Record(int kind, int flags, int power, int powerMode, int defenceMode)
        {
            var raw = new byte[BattleAttackRecord.Size];
            raw[0] = 0x02; raw[1] = 0x10; raw[10] = (byte)flags; raw[11] = (byte)(flags >> 8);
            raw[0x11] = (byte)power; raw[0x16] = (byte)kind; raw[0x1a] = (byte)powerMode; raw[0x1b] = (byte)defenceMode;
            return raw;
        }
        (DamagePacket Packet, BattleParticipant Target) Calculate(byte[] raw, Action<CharacterState> prepare, bool party, bool mounted = false)
        {
            var decoded = BattleAttackRecord.Decode(raw, false, out var reason) ?? throw new Exception("Ether record refused: " + reason);
            using var stream = new MemoryStream(); using (var writer = new Utf8JsonWriter(stream)) { writer.WriteStartArray(); decoded.Write(writer); writer.WriteEndArray(); }
            using var records = JsonDocument.Parse(stream.ToArray());
            var world = new XenoWorld { RandomSeed = 0x52e6b438 };
            world.Roster.AddInactive(new CharacterState(4) { Hp = 900, MaxHp = 900, Ep = 60, MaxEp = 60, Ether = 70, CommandLoadout = 4 });
            world.Roster.AddInactive(new CharacterState(2) { Hp = 100, MaxHp = 800, Defence = 60, Armour = 40, EtherDefence = 30, CommandLoadout = 2 });
            world.Roster.SetActive(new[] { 4, 2 }); foreach (var actor in world.Roster.Active) actor.Available = true;
            var b = world.BeginBattle(); b[0].SetBody(false); b[1].SetBody(mounted);
            b[3].SetEnemy(new CharacterState(3) { Hp = 9000, MaxHp = 9000, Defence = 60, Armour = 40, EtherDefence = 30 }); b[3].SetBody(false);
            var target = party ? b[1] : b[3]; prepare(target.Character);
            var targets = new[] { target }; var profile = AttackProfile.Import(records.RootElement, b[0], targets);
            var executor = new CommandExecutor<XenoWorld, CombatCommand>(new XenogearsCombatRules());
            b.Queue.Requested = 1; b.Queue.ExpectedProgram = BattleProgram.PlayerTechnique;
            b.PlayerPlan.Add(new(BattleActionKind.Attack, TargetMask: 1 << target.Slot));
            Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.BeginSequence, b[0])));
            Check(executor.ExecuteImmediate(world, new CombatCommand(CombatOperation.CalculatePlan, b[0], Targets: targets, Profiles: new[] { profile })));
            return (b.Queue.Playback.Preparation[0].Impact[target.Slot], target);
        }
        // Ether Recovery on a loadout-2 recipient with +88h bit 400h: descriptors of records 22, 24..32 become 2000h.
        var (healed, citan) = Calculate(Record(6, 0x0101, 5, 0, 0), static t => t.Status88 = 0x400, party: true);
        checks++; if ((healed.Type & 255) != 2 || healed.Amount != 800 * 5 / 10) throw new Exception($"Ether Recovery result {healed.Type}/{healed.Amount}.");
        checks++; if (citan.RecordDescriptors[22] != 0x2000 || citan.RecordDescriptors[23] != 0 || citan.RecordDescriptors[32] != 0x2000 || citan.RecordDescriptors[33] != 0 || citan.Character.Status88 != 0)
            throw new Exception("Ether Recovery did not run 8009ac48 on the loadout-2 recipient.");
        var (_, plain) = Calculate(Record(6, 0x0000, 5, 0, 0), static t => t.Status88 = 0x400, party: true);
        checks++; if (plain.RecordDescriptors[22] != 0) throw new Exception("A non-ether Recovery ran the ether-only 8009ac48 step.");
        // The same on a mounted loadout-2 recipient with Gear +80h (entity +124h) bit 2000h: Gear records 21, 23..28 (8009acfc..8009ad48).
        var (_, gear) = Calculate(Record(6, 0x0101, 5, 0, 0), static t => { t.Gear.Status80 = 0x2000; t.Gear.MaxHp = 9000; t.Gear.Hp = 9000; }, party: true, mounted: true);
        checks++; if (gear.GearRecordDescriptors[21] != 0x2000 || gear.GearRecordDescriptors[22] != 0 || gear.GearRecordDescriptors[28] != 0x2000 || gear.GearRecordDescriptors[29] != 0 || (gear.Character.Gear.Status80 & 0x2000) != 0)
            throw new Exception("Ether Recovery did not run 8009ac48 on the mounted loadout-2 recipient.");
        // Ether mode 2 / defence 0 (flag 8000h: always hits): offence = Ether term * power / 20 (80097394), defence = defence
        // plus armour (800977bc), amount = (5 * offence - 4 * defence) plus the spread (ether multipliers 5/4).
        var ether = Calculate(Record(0, 0x8501, 25, 2, 0), static _ => { }, party: false).Packet;
        int offence = 70 * 25 / 20, defence = 60 + 40, low = 5 * offence - 4 * defence;
        checks++; if ((ether.Type & 255) != 0 || ether.Amount < low || ether.Amount >= low + low / 10 + 2) throw new Exception($"Ether mode-2 record: type {ether.Type} amount {ether.Amount}, expected {low}..{low + low / 10 + 1}.");
        Console.WriteLine($"ETHER_RECORD_PASS checks={checks} recovery={healed.Amount} mode2={ether.Amount}");
    }
    private static void Check(CommandResult result) => ContractHelpers.Check(result);
}
