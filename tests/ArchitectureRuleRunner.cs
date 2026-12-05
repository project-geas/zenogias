// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Xeno.Tests;

/// <summary>Shared scanner for RUNTIME_PLAN "no special handling" architecture rules across field, battle, and gear VMs.</summary>
internal static class ArchitectureRuleRunner
{
    private const string Number = @"(?:0x[0-9A-Fa-f]+|\d+)";

    public static Regex[] BuildRules(string subject, string allowlistSuffixes, string containsTargets) =>
    [
        new($@"{subject}\s*(?:==|!=|<=|>=|<|>)\s*(?!0xff\b|0xFF\b){Number}\b"),
        new($@"\b(?!0xff\b|0xFF\b){Number}\s*(?:==|!=|<=|>=|<|>)\s*{subject}"),
        new($@"{subject}\s+is\s+(?:not\s+)?\(?\s*(?!0xff\b){Number}"),
        new($@"switch\s*\(\s*{subject}\s*\)"),
        new($@"{subject}\s+switch\b"),
        new($@"\b(?:Verified|Allowed|Allowlist|Whitelist|Supported)(?:{allowlistSuffixes})\b"),
        new($@"\b(?:{containsTargets})\s*\.\s*Contains\s*\("),
    ];

    public static int Run(string root, IEnumerable<string> sources, Regex[] rules, string[] badSamples, string[] goodSamples, string label, string fileKind, string violationKind, bool requireFiles = false)
    {
        if (!badSamples.All(line => rules.Any(rule => rule.IsMatch(Strip(line)))) || !goodSamples.All(line => !rules.Any(rule => rule.IsMatch(Strip(line)))))
        {
            Console.WriteLine($"{label}: self-test failed");
            return 1;
        }
        int violations = 0, files = 0;
        foreach (string path in sources)
        {
            files++;
            var lines = Strip(File.ReadAllText(path)).Split('\n');
            for (int index = 0; index < lines.Length; index++)
                foreach (var rule in rules)
                    if (rule.IsMatch(lines[index]))
                    {
                        violations++;
                        Console.WriteLine($"ARCHITECTURE {Path.GetRelativePath(root, path)}:{index + 1}: {violationKind}: {lines[index].Trim()}");
                    }
        }
        Console.WriteLine($"{label}: {files} {fileKind}, {violations} violations");
        return violations == 0 && (!requireFiles || files > 0) ? 0 : 1;
    }

    /// <summary>Removes comments, string and character literals (keeping line breaks).</summary>
    public static string Strip(string source)
    {
        var text = Regex.Replace(source, @"/\*.*?\*/", match => new string('\n', match.Value.Count(c => c == '\n')), RegexOptions.Singleline);
        text = Regex.Replace(text, @"//[^\n]*", "");
        text = Regex.Replace(text, @"\$?@?""(?:[^""\\\n]|\\.)*""", "\"\"");
        text = Regex.Replace(text, @"'(?:[^'\\\n]|\\.)'", "' '");
        return text;
    }
}
