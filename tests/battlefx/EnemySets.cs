// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Xeno.Disc;

namespace Xeno.Tests.BattleFx;

/// <summary>`sets`: every field formation's enemy set (both discs), and whether the one roster reader reads its sprite
/// roster (sets whose enemies are all Gears read no sprite roster in the battle).</summary>
internal static class EnemySets
{
    private static IEnumerable<(int Field, int Battle, BattleFormation Row)> Formations(XenoDisc disc)
    {
        for (int field = 0; field < 800; field++)
        {
            byte[] encounters;
            try { encounters = FieldArchive.Load(disc, field).Encounters; } catch (Exception) { continue; }
            if (encounters.Length < 0x210) continue;
            for (int battle = 0; battle < 16; battle++)
            {
                var row = new BattleFormation(BattleArenaSource.Formation(encounters, battle));
                if (Enumerable.Range(0, 8).Any(row.HasEnemy)) yield return (field, battle, row);
            }
        }
    }

    /// <summary>The enemy sets the disc's field formations name (directory 13 holds a set's AI file and roster at 2s / 2s+1
    /// for these; its later files are other data).</summary>
    public static SortedSet<int> Named(XenoDisc disc) => new(Formations(disc).Select(f => f.Row.EnemySet));

    public static int Run(string[] discs)
    {
        int failures = 0;
        for (int number = 1; number <= discs.Length; number++)
        {
            using var disc = XenoDisc.OpenImage(discs[number - 1]);
            var used = new SortedDictionary<int, List<string>>();
            foreach (var (field, battle, row) in Formations(disc))
            {
                if (!used.TryGetValue(row.EnemySet, out var where)) used[row.EnemySet] = where = new();
                bool onFoot = Enumerable.Range(0, 8).Any(i => row.HasEnemy(i) && !row.EnemyMounted(i));
                where.Add($"{field}.{battle}{(onFoot ? "" : "g")}");
            }
            int refused = 0;
            foreach (var (set, where) in used)
            {
                bool onFoot = where.Any(w => !w.EndsWith('g'));
                try { EnemySpriteRoster.Load(disc, set); }
                catch (Exception error) when (onFoot) { refused++; failures++; Console.WriteLine($"  disc {number} set {set} (on foot: {string.Join(' ', where.Take(6))}): {error.Message}"); }
                catch (Exception) { }
            }
            Console.WriteLine($"BATTLEFX_SETS disc={number} sets={used.Count} max_set={used.Keys.Max()} on_foot_refused={refused}");
        }
        return failures == 0 ? 0 : 1;
    }
}
