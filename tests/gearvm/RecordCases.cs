// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Combat;

namespace Xeno.Tests.GearVm;

/// <summary>`records FILE`: the action records (BattleActionRecords) against retail 80085350 / 80085388 / 80085454 step
/// lists run in the sandbox (retail/retail_record_cases.py): every record byte and both accumulators after the steps.</summary>
internal static class RecordCases
{
    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        int total = 0, failed = 0, steps = 0; var kinds = new SortedDictionary<string, int>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            total++;
            var records = new BattleActionRecords();
            foreach (var step in item.GetProperty("steps").EnumerateArray())
            {
                string kind = step.GetProperty("kind").GetString()!; int record = step.GetProperty("record").GetInt32(); steps++;
                kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                if (kind == "reset") records.ResetAccumulators();
                else if (kind == "clear") { records.SetIndex(record); records.Clear(); }
                else
                {
                    var packets = BuilderCases.Packets(step);
                    records.CommitTotals(packets); records.Commit(record, packets);
                }
            }
            var differences = new List<string>();
            var expected = Convert.FromHexString(item.GetProperty("records").GetString()!);
            for (int i = 0; i < expected.Length; i++)
            {
                int mine = records.Byte(i / BattleActionRecords.Size, i % BattleActionRecords.Size);
                if (mine != expected[i]) differences.Add($"r{i / BattleActionRecords.Size}+{i % BattleActionRecords.Size:x2} {mine:x}!={expected[i]:x2}");
            }
            CompareAccumulated(records, item, differences);
            if (differences.Count == 0) continue;
            failed++; if (failed <= 20) Console.WriteLine($"FAIL case {total - 1}: {string.Join(", ", differences.Take(8))}");
        }
        Console.WriteLine($"GEARVM_RECORDS cases={total} failed={failed} steps={steps} " + string.Join(' ', kinds.Select(k => $"{k.Key}:{k.Value}")));
        return failed == 0 ? 0 : 1;
    }

    internal static void CompareAccumulated(BattleActionRecords records, JsonElement item, List<string> differences)
    {
        var types0 = Convert.FromHexString(item.GetProperty("accumulated_types").GetString()!);
        var amounts0 = Convert.FromHexString(item.GetProperty("accumulated_amounts").GetString()!);
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            if (records.AccumulatedType(slot) != types0[slot]) differences.Add($"800d2d5c+{slot:x} {records.AccumulatedType(slot):x}!={types0[slot]:x2}");
            int amount = Xeno.XenoBinary.U16(amounts0, 2 * slot);
            if (records.AccumulatedAmount(slot) != amount) differences.Add($"800d2d70+{2 * slot:x} {records.AccumulatedAmount(slot):x}!={amount:x4}");
        }
    }
}
