// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Tests.BattleFx;

/// <summary>`motion FILE`: retail cases of retail_motion_cases.py: 80022cdc over an arena's terrain (ground 800ba8f4, the
/// walkmesh walk 800a5914/800a5d54/800a5a48, scan 800a579c, plane height 800a5be8), the approach callback tick 800b5854
/// and the distance task tick 800bf73c, against the C# interpreter on the same records.</summary>
internal static class MotionCases
{
    private static readonly int[] Pointers = [0x20, 0x24, 0x44, 0x48, 0x4c, 0x50, 0x54, 0x58, 0x60, 0x64, 0x68, 0x6c, 0x70, 0x74, 0x7c, 0x88];

    private sealed class Host() : BattleEffectHostBase(() => 0)
    {
        public override void GearAnimation(int slot, int sourceMask, int animation) => throw new InvalidOperationException("no Gear in a retail case");
    }

    public static int Run(string path, string image)
    {
        using var disc = XenoDisc.OpenImage(image);
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var configs = new System.Collections.Generic.Dictionary<int, byte[]>();
        int total = 0, failed = 0; var kinds = new System.Collections.Generic.SortedDictionary<string, (int, int)>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            string kind = item.GetProperty("kind").GetString()!; int arena = item.GetProperty("arena").GetInt32(); total++;
            if (!configs.TryGetValue(arena, out var config)) configs[arena] = config = disc.DirectoryFile(BattleArenaSource.ArenaDirectory, 5 + arena * 2)[4..];
            var vm = new BattleEffectVm(new Host()) { Terrain = new BattleTerrain(config) };
            var task = new BattleEffectTask { Name = "case", Code = new byte[0x200] };
            Convert.FromHexString(item.GetProperty("record").GetString()!).CopyTo(task.Record, 0);
            var expected = Convert.FromHexString(item.GetProperty("after").GetString()!);
            string problem = "";
            try
            {
                if (kind == "motion") vm.Motion(task);
                else if (kind == "approach")
                {
                    vm.WatchApproach(task, item.GetProperty("threshold").GetInt32(), 0x123, item.GetProperty("previous").GetInt32(), item.GetProperty("animation").GetInt32());
                    vm.TickWatches();
                    bool fired = task.Cursor == 0x123;
                    if (fired != (item.GetProperty("cursor").GetUInt32() == 0x80190123)) problem = $"fired {fired}";
                }
                else vm.WatchDistance(task, item.GetProperty("threshold").GetInt32(), _ => { }, item.GetProperty("previous").GetInt32());
                if (kind == "distance") vm.TickWatches();
            }
            catch (Exception error) when (error is BattleEffectException or InvalidDataException or OverflowException) { problem = error.Message; }
            // Arming (800b5924 / 800bf7c8) sets +ac bit 5; the retail case runs only the tick.
            if (kind != "motion") task.Record[0xac] &= 0xdf;
            foreach (int pointer in Pointers) for (int b = 0; b < 4; b++) { task.Record[pointer + b] = 0; expected[pointer + b] = 0; }
            if (problem == "")
            {
                var differences = Enumerable.Range(0, BattleEffectTask.RecordSize).Where(i => expected[i] != task.Record[i]).Select(i => $"+{i:x2} {task.Record[i]:x2}!={expected[i]:x2}").ToList();
                if (differences.Count > 0) problem = string.Join(' ', differences.Take(8));
            }
            var (pass, fail) = kinds.GetValueOrDefault(kind);
            if (problem == "") kinds[kind] = (pass + 1, fail); else { kinds[kind] = (pass, fail + 1); failed++; if (fail < 3) Console.WriteLine($"CASE {kind} arena {arena}: {problem}"); }
        }
        Console.WriteLine($"BATTLEFX_MOTION cases={total} failed={failed} " + string.Join(' ', kinds.Select(kv => $"{kv.Key}:{kv.Value.Item1}/{kv.Value.Item1 + kv.Value.Item2}")));
        return failed == 0 ? 0 : 1;
    }
}
