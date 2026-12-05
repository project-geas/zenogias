// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Combat;

namespace Xeno.Tests.GearVm;

/// <summary>`builders FILE`: the record builders (BattleActionRecords.Builders) against retail step lists of 800879a8,
/// 800819a4, 80087af0, 8008add0, 8008b908, 8008c4a8 and 80080b64 run in the sandbox (retail/retail_builder_cases.py): every
/// record byte, the index and both accumulators after the steps.</summary>
internal static class BuilderCases
{
    internal static DamagePacket[] Packets(JsonElement step)
    {
        var amounts = step.GetProperty("amounts").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        var types = step.GetProperty("types").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        var packets = new DamagePacket[BattleState.SlotCount];
        for (int slot = 0; slot < packets.Length; slot++) packets[slot] = new DamagePacket { Type = types[slot] == 0xff ? -1 : types[slot], Amount = amounts[slot] };
        return packets;
    }

    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        int total = 0, failed = 0, steps = 0; var kinds = new SortedDictionary<string, int>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            total++;
            var records = new BattleActionRecords();
            string error = "";
            try
            {
                foreach (var step in item.GetProperty("steps").EnumerateArray())
                {
                    string kind = step.GetProperty("kind").GetString()!; steps++;
                    kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                    int Int(string name) => step.GetProperty(name).GetInt32();
                    bool Bool(string name) => step.GetProperty(name).GetBoolean();
                    switch (kind)
                    {
                        case "index": records.SetIndex(Int("record")); break;
                        case "choose": records.ResetKinds(0xff, Int("slot"), BattleActionRecords.Bit(Int("target"))); break;
                        case "approach": records.ApproachRecord(Int("slot"), Int("character"), Int("target")); break;
                        case "attack": records.AttackInput(Int("slot"), Int("target"), Bool("flagged"), Int("record"), Packets(step), true); break;
                        case "ability": records.AbilityInput(Int("slot"), Int("mask"), Int("flagged_enemies"), Int("record"), Packets(step), true); break;
                        case "item": records.ItemInput(Int("slot"), Int("mask"), Int("flagged_enemies"), Int("word"), Packets(step), true); break;
                        case "combo":
                        {
                            var inputs = step.GetProperty("inputs").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                            var lists = step.GetProperty("packets").EnumerateArray().Select(Packets).ToArray();
                            var perInput = new DamagePacket[inputs.Length][]; int next = 0;
                            for (int i = 0; i < inputs.Length; i++) perInput[i] = inputs[i] == 0xff ? [] : lists[next++];
                            records.ComboInput(Int("slot"), Int("target"), Bool("flagged"), inputs, perInput, true); break;
                        }
                        case "return": records.Return(Int("slot")); break;
                        default: throw new InvalidOperationException($"unknown step {kind}");
                    }
                }
            }
            catch (InvalidOperationException e) { error = e.Message; }
            var differences = new List<string>();
            if (error.Length > 0) differences.Add(error);
            var expected = Convert.FromHexString(item.GetProperty("records").GetString()!);
            for (int i = 0; i < expected.Length; i++)
            {
                int mine = records.Byte(i / BattleActionRecords.Size, i % BattleActionRecords.Size);
                if (mine != expected[i]) differences.Add($"r{i / BattleActionRecords.Size}+{i % BattleActionRecords.Size:x2} {mine:x}!={expected[i]:x2}");
            }
            if (records.Index != item.GetProperty("index").GetInt32()) differences.Add($"index {records.Index}!={item.GetProperty("index").GetInt32()}");
            RecordCases.CompareAccumulated(records, item, differences);
            if (differences.Count == 0) continue;
            failed++; if (failed <= 20) Console.WriteLine($"FAIL case {total - 1}: {string.Join(", ", differences.Take(8))}");
        }
        Console.WriteLine($"GEARVM_BUILDERS cases={total} failed={failed} steps={steps} " + string.Join(' ', kinds.Select(k => $"{k.Key}:{k.Value}")));
        return failed == 0 ? 0 : 1;
    }
}
