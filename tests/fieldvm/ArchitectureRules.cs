// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Xeno.Tests.FieldVm;

/// <summary>
/// RUNTIME_PLAN "no special handling": interpreter and decoder code never branches on a field, actor, battle or
/// formation number and keeps no allowlists. Scans the source with comments and strings removed and fails on:
/// a comparison or pattern test of a field/actor/battle/formation/stage/map identifier against a number (0xff, the
/// retail "no actor" value, excepted); a switch on such an identifier; an allowlist-style name.
/// Runs after every build of the test project (FieldVmTests.csproj) and in the unit run.
/// </summary>
internal static class ArchitectureRules
{
    private static readonly Regex[] Rules = ArchitectureRuleRunner.BuildRules(
        @"\b[A-Za-z_]*(?:[Ff]ield|[Aa]ctor|[Bb]attle|[Ff]ormation|[Ss]tage|[Mm]ap)[A-Za-z_]*\b(?:\s*\[[^\]]*\])?",
        "Fields|Actors|Battles|Formations|Stages",
        "Fields|Actors|Battles|Formations");

    private static readonly string[] BadSamples = ["if (field == 490) return;", "if (Actor != 3) x();", "bool b = 12 == actorIndex;", "if (battle is 4 or 5)", "switch (Field) { }", "var VerifiedFields = new[] {1};", "x = field switch { 2 => 1 };"];
    private static readonly string[] GoodSamples = ["if (target == 0xff) return;", "int actors = Entities.Length;", "if ((uint)actor >= (uint)Entities.Length) throw", "for (int slot = 0; slot < 3; slot++)"];

    /// <summary>The interpreter, decoder and archive code.</summary>
    public static IEnumerable<string> Sources(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "gameplay", "runtime", "field"), "*.cs", SearchOption.AllDirectories)
            .Append(Path.Combine(root, "gameplay", "runtime", "disc", "FieldArchive.cs"));

    public static int Run(string root) =>
        ArchitectureRuleRunner.Run(root, Sources(root), Rules, BadSamples, GoodSamples,
            "architecture rules", "interpreter/decoder files", "field/actor/battle-number condition or allowlist");
}
