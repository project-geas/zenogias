// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace Xeno.Tests.BattleVm;

/// <summary>
/// RUNTIME_PLAN "no special handling" for the battle interpreters (enemy AI, battle events): the same rules as
/// tests/fieldvm/ArchitectureRules.cs, extended with enemy-set, enemy-type and event numbers. Interpreter code never
/// compares a battle, formation, enemy set/type, event, field, actor or stage identifier with a number, switches on
/// one, or keeps an allowlist. Runs after every build of BattleVmTests.csproj and in the unit run.
/// </summary>
internal static class ArchitectureRules
{
    private static readonly Regex[] Rules = ArchitectureRuleRunner.BuildRules(
        @"\b[A-Za-z_]*(?:[Ff]ield|[Aa]ctor|[Bb]attle|[Ff]ormation|[Ss]tage|[Mm]ap|[Ee]nemySet|[Ee]nemyType|[Ee]vent(?:Number|Program)?\b|[Ss]etNumber)[A-Za-z_]*\b(?:\s*\[[^\]]*\])?",
        "Fields|Actors|Battles|Formations|Stages|Enemies|Events|Sets",
        "Fields|Actors|Battles|Formations|Enemies|Events|Sets");

    private static readonly string[] BadSamples = ["if (formation == 12) return;", "if (EnemyType != 3) x();", "bool b = 70 == battleNumber;", "if (enemySet is 4 or 5)", "switch (Event) { }", "var VerifiedBattles = new[] {1};", "x = enemyType switch { 2 => 1 };", "if (EventNumber == 41) y();"];
    private static readonly string[] GoodSamples = ["if (target == 0xff) return;", "for (int slot = 3; slot < BattleState.SlotCount; slot++)", "if (op >= 0x80)", "int type = battle[slot].EnemyType;"];

    /// <summary>The enemy AI and battle event interpreter sources.</summary>
    public static IEnumerable<string> Sources(string root)
    {
        foreach (string folder in new[] { Path.Combine(root, "gameplay", "runtime", "combat", "ai"), Path.Combine(root, "gameplay", "runtime", "battle") })
            if (Directory.Exists(folder))
                foreach (string path in Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)) yield return path;
    }

    public static int Run(string root) =>
        ArchitectureRuleRunner.Run(root, Sources(root), Rules, BadSamples, GoodSamples,
            "battle architecture rules", "interpreter files", "battle/formation/enemy/event-number condition or allowlist", requireFiles: true);
}
