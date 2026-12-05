// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Wol.Engine.Combat;
using Xeno.Combat;

namespace Xeno.Tests.BattleVm;

/// <summary>
/// Runs the states of retail_ai_cases.py (the overlay's own turn runner 800799c8 in the MIPS sandbox) through
/// <see cref="EnemyAiInterpreter"/> on the typed owners and compares every modelled cell: the enemy's cells, words and
/// bytes, the context buffer, the rand seed, the shared bank, the event bank, route bytes, the forced actor, damage
/// packets, placement bytes, formation rows and the entity cells of every combatant.
/// </summary>
internal static class AiRetailCases
{
    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        int passed = 0, failed = 0, refused = 0;
        var perOpcode = new SortedDictionary<string, (int Pass, int Fail)>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            string name = item.GetProperty("op").GetInt32().ToString("x2");
            string? mismatch;
            try { mismatch = Compare(item); }
            catch (EnemyAiException error) when (error.Message.Contains("which holds no combatant", StringComparison.Ordinal))
            {
                // A store through a mask naming an empty slot: retail writes the vacant entity memory; the runtime
                // has no owner for it and stops with a precise error instead (counted, not compared).
                refused++; continue;
            }
            catch (Exception error) { mismatch = "threw " + error.Message; }
            var tally = perOpcode.GetValueOrDefault(name);
            if (mismatch is null) { passed++; tally.Pass++; }
            else
            {
                failed++; tally.Fail++;
                if (tally.Fail <= 2) Console.WriteLine($"MISMATCH {name} {item.GetProperty("code").GetString()}: {mismatch}");
            }
            perOpcode[name] = tally;
        }
        Console.WriteLine($"BATTLEVM_AI_RETAIL cases={passed + failed + refused} match={passed} differ={failed} refused_vacant_store={refused} opcodes={perOpcode.Count} ({string.Join(" ", perOpcode.Select(kv => $"{kv.Key}:{kv.Value.Pass}/{kv.Value.Pass + kv.Value.Fail}"))})");
        return failed == 0 ? 0 : 1;
    }

    private static readonly HashSet<int> Bytes = [0x4, 0x56, 0xe0, 0xe3, 0x58, 0x59, 0x5a, 0x2d, 0x5b, 0x5c, 0x5e, 0x5f, 0x60, 0x13c, 0xb6, 0x140, 0x141, 0x142, 0x150, 0x151, 0x152, 0x153, 0x154, 0x155];

    private static void Set(BattleParticipant participant, int offset, long value)
    {
        var record = participant.Character;
        switch (offset)
        {
            case 0x7a: record.CommandsEnabled = (int)value; return;
            case 0x104: record.Gear.Hp = value; return;
            case 0x108: record.Gear.MaxHp = value; return;
            case 0x150: participant.PrimaryDrop = participant.PrimaryDrop with { Chance = (int)value }; return;
            case 0x151: participant.SecondaryDrop = participant.SecondaryDrop with { Chance = (int)value }; return;
            case 0x152: participant.PrimaryDrop = participant.PrimaryDrop with { Item = (int)value }; return;
            case 0x153: participant.SecondaryDrop = participant.SecondaryDrop with { Item = (int)value }; return;
            case 0x154: participant.PrimaryDrop = participant.PrimaryDrop with { Class = (int)value }; return;
            case 0x155: participant.SecondaryDrop = participant.SecondaryDrop with { Class = (int)value }; return;
            case 0x156: participant.GoldReward = (uint)value; return;
        }
        if (Bytes.Contains(offset)) EntityRecordFields.WriteByte(record, offset, (int)value);
        else EntityRecordFields.WriteWord(record, offset, (int)value);
    }

    private static long Get(BattleParticipant participant, int offset)
    {
        var record = participant.Character;
        return offset switch
        {
            0x7a => record.CommandsEnabled & 0xffff,
            0x104 => unchecked((uint)record.Gear.Hp),
            0x108 => unchecked((uint)record.Gear.MaxHp),
            0x150 => participant.PrimaryDrop.Chance & 0xff,
            0x151 => participant.SecondaryDrop.Chance & 0xff,
            0x152 => participant.PrimaryDrop.Item & 0xff,
            0x153 => participant.SecondaryDrop.Item & 0xff,
            0x154 => participant.PrimaryDrop.Class & 0xff,
            0x155 => participant.SecondaryDrop.Class & 0xff,
            0x156 => participant.GoldReward & 0xffff,
            _ => Bytes.Contains(offset) ? EntityRecordFields.ReadByte(record, offset) : EntityRecordFields.ReadWord(record, offset),
        };
    }

    /// <summary>A synthetic AI file: every type's table at 0x10, programs 0/2/3 at 0x20 (the case's code).</summary>
    private static EnemyAiScript Script(byte[] code) => UnitTests.Script(code);

    private static string? Compare(JsonElement item)
    {
        var code = Convert.FromHexString(item.GetProperty("code").GetString()!);
        int slot = item.GetProperty("slot").GetInt32();
        var entities = item.GetProperty("entities"); var placement = item.GetProperty("placement");
        var world = new XenoWorld();
        var party = new List<int>();
        for (int index = 0; index < 3; index++)
        {
            if (entities[index].ValueKind == JsonValueKind.Null) continue;
            world.Roster.AddInactive(new CharacterState(index) { Available = true, Mounted = placement[index].GetProperty("mounted").GetBoolean() });
            party.Add(index);
        }
        world.Roster.SetActive(party.ToArray());
        var battle = world.BeginBattle();
        battle.Script = new BattleCinematicState();
        for (int index = 3; index < BattleState.SlotCount; index++)
        {
            if (entities[index].ValueKind == JsonValueKind.Null) continue;
            battle[index].SetEnemy(new CharacterState(20 + index) { Mounted = placement[index].GetProperty("mounted").GetBoolean() });
            battle[index].EnemyType = 0;
        }
        for (int index = 0; index < BattleState.SlotCount; index++)
        {
            bool filled = entities[index].ValueKind != JsonValueKind.Null;
            if (battle[index].Filled != filled) return $"setup: slot {index} filled {battle[index].Filled}, case {filled}";
            var participant = battle[index]; var where = placement[index];
            participant.Row = where.GetProperty("row").GetInt32(); participant.Member = where.GetProperty("member").GetInt32(); participant.HiddenState = (byte)where.GetProperty("state").GetInt32();
            if (!filled) continue;
            foreach (var cell in entities[index].EnumerateObject()) Set(participant, Convert.ToInt32(cell.Name, 16), cell.Value.GetInt64());
        }
        battle.SentinelRow = placement[11].GetProperty("row").GetInt32();
        var memory = battle.Decisions.Enemies[slot - 3]; var source = item.GetProperty("memory");
        for (int index = 0; index < 4; index++) memory.Fixed[index] = unchecked((int)source.GetProperty("cells")[index].GetUInt32());
        for (int index = 0; index < 8; index++) memory.Words[index] = (ushort)source.GetProperty("words")[index].GetInt32();
        for (int index = 0; index < 16; index++) memory.Bytes[index] = (byte)source.GetProperty("bytes")[index].GetInt32();
        world.RandomSeed = item.GetProperty("seed").GetUInt32();
        for (int index = 0; index < 256; index++) world.EnemySharedWords[index] = (ushort)item.GetProperty("shared")[index].GetInt32();
        for (int index = 0; index < 64; index++) battle.Script.Variables[index] = (short)item.GetProperty("event")[index].GetInt32();
        for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) battle.AccessibleRows[a, b] = item.GetProperty("routes")[a][b].GetInt32() == 0;
        battle.Timing.ForcedActor = item.GetProperty("forced").GetInt32();
        for (int index = 0; index < 11; index++) { battle.Damage[index].Amount = item.GetProperty("damage")[index][0].GetInt32(); battle.Damage[index].Type = item.GetProperty("damage")[index][1].GetInt32(); }
        for (int index = 0; index < 32; index++) battle.Formations[index] = new() { Count = item.GetProperty("formations")[index][0].GetInt32(), MemberMask = item.GetProperty("formations")[index][1].GetInt32() };

        var commands = new CommandExecutor<XenoWorld, CombatCommand>(new XenogearsCombatRules());
        EnemyAiInterpreter.Execute(world, commands, Script(code), slot, BattleProgram.Turn, 0x20);

        var after = item.GetProperty("after"); var errors = new List<string>();
        void Check(string what, long expected, long actual) { if (expected != actual && errors.Count < 6) errors.Add($"{what} retail {expected:x} runtime {actual:x}"); }
        for (int index = 0; index < 4; index++) Check($"cell[{index}]", after.GetProperty("cells")[index].GetUInt32(), unchecked((uint)memory.Fixed[index]));
        for (int index = 0; index < 8; index++) Check($"word[{index}]", after.GetProperty("words")[index].GetInt32(), memory.Words[index]);
        for (int index = 0; index < 16; index++) Check($"byte[{index}]", after.GetProperty("bytes")[index].GetInt32(), memory.Bytes[index]);
        var contexts = Convert.FromHexString(after.GetProperty("contexts").GetString()!);
        for (int index = 0; index < 0x100; index++) Check($"context[{index:x}]", contexts[index], battle.Decisions.Contexts[index >> 3, index & 7]);
        Check("seed", after.GetProperty("seed").GetUInt32(), world.RandomSeed);
        for (int index = 0; index < 256; index++) Check($"shared[{index}]", after.GetProperty("shared")[index].GetInt32(), world.EnemySharedWords[index]);
        for (int index = 0; index < 64; index++) Check($"event[{index}]", after.GetProperty("event")[index].GetInt32(), battle.Script.Variables[index]);
        for (int a = 0; a < 4; a++) for (int b = 0; b < 4; b++) Check($"route open[{a},{b}]", after.GetProperty("routes")[a][b].GetInt32() == 0 ? 1 : 0, battle.AccessibleRows[a, b] ? 1 : 0);
        Check("forced", after.GetProperty("forced").GetInt32(), battle.Timing.ForcedActor);
        for (int index = 0; index < 11; index++) { Check($"damage[{index}]", after.GetProperty("damage")[index][0].GetInt32(), battle.Damage[index].Amount); Check($"damage type[{index}]", after.GetProperty("damage")[index][1].GetInt32(), battle.Damage[index].Type & 0xff); }
        for (int index = 0; index < 32; index++) { Check($"formation[{index}].count", after.GetProperty("formations")[index][0].GetInt32(), battle.Formations[index].Count & 0xff); Check($"formation[{index}].mask", after.GetProperty("formations")[index][1].GetInt32(), battle.Formations[index].MemberMask & 0xff); }
        for (int index = 0; index < BattleState.SlotCount; index++)
        {
            if (!battle[index].Filled) continue;
            Check($"placement[{index}]", after.GetProperty("placement")[index].GetInt32(), battle[index].HiddenState);
            foreach (var cell in after.GetProperty("entities")[index].EnumerateObject()) Check($"entity[{index}]+{cell.Name}", cell.Value.GetInt64(), Get(battle[index], Convert.ToInt32(cell.Name, 16)));
        }
        world.EndBattle();
        return errors.Count == 0 ? null : string.Join("; ", errors);
    }
}
