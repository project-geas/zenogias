// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using System.Text.Json;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>
/// The states of retail_encounter_cases.py (a7 with 80079288 live, f7) through the runtime interpreter: the actor
/// comparison of <see cref="ActorCases"/> plus the encounter owner (countdown, period, count, 32 timers, chosen
/// formation and its music), the campaign seed and the battle request (800adbd0 / 800adbdc).
/// </summary>
internal static class EncounterCases
{
    public static int Run(string path, string disc1) => ActorCases.Run(path, disc1, "encounter", Setup, Compare);

    internal static int[] Ints(JsonElement element) => element.EnumerateArray().Select(e => e.GetInt32()).ToArray();

    private static void Setup(JsonElement item, UnboundFieldHost host)
    {
        var e = item.GetProperty("encounter"); var gates = Ints(e.GetProperty("gates"));
        host.Control.Running = gates[0]; host.Control.Ready = gates[1]; host.Control.Exit = gates[2]; host.Control.PlayerHold = item.GetProperty("held").GetInt32();
        host.RecordedSound.PendingMusic = gates[3]; host.MusicStreaming = gates[4] == 1; host.FieldLoopRunning = gates[5] != 0;
        var owner = new FieldEncounters { Countdown = e.GetProperty("countdown").GetInt32(), Period = e.GetProperty("period").GetInt32(), Count = e.GetProperty("count").GetInt32(), BattleMusic = e.GetProperty("battle_music").GetInt32() };
        var timers = Ints(e.GetProperty("timers")); for (int i = 0; i < timers.Length; i++) owner.Timers[i] = (ushort)timers[i];
        var music = Ints(e.GetProperty("music")); for (int i = 0; i < music.Length; i++) owner.Music[i] = (ushort)music[i];
        var weights = Ints(e.GetProperty("weights")); for (int i = 0; i < weights.Length; i++) owner.Weights[i] = (byte)weights[i];
        host.Encounters = owner; host.Random = new(e.GetProperty("seed").GetUInt32());
    }

    private static string? Compare(JsonElement item, UnboundFieldHost host)
    {
        var after = item.GetProperty("after").GetProperty("encounter"); var owner = host.Encounters;
        (string Name, long Retail, long Runtime)[] fields =
        [
            ("countdown 800b2294", after.GetProperty("countdown").GetInt32(), owner.Countdown), ("period 800b2298", after.GetProperty("period").GetInt32(), owner.Period),
            ("count 800b229c", after.GetProperty("count").GetInt32(), owner.Count), ("music 800b2290", after.GetProperty("battle_music").GetInt32(), (ushort)owner.BattleMusic),
            ("seed 8005a1fc", after.GetProperty("seed").GetUInt32(), host.Random.Seed),
        ];
        foreach (var (name, retail, runtime) in fields) if (retail != runtime) return $"{name} retail {retail:x}, runtime {runtime:x}";
        var timers = Ints(after.GetProperty("timers"));
        for (int i = 0; i < timers.Length; i++) if (timers[i] != owner.Timers[i]) return $"timer {i} retail {timers[i]:x}, runtime {owner.Timers[i]:x}";
        bool requested = after.GetProperty("requested").GetInt32() == 1;
        string expected = requested ? $"encounter({after.GetProperty("formation").GetInt32()})" : "";
        string runtimeCall = host.Calls.FirstOrDefault(call => call.StartsWith("encounter(", StringComparison.Ordinal)) ?? "";
        if (expected != runtimeCall) return $"battle request retail [{expected}], runtime [{runtimeCall}]";
        if (requested && (owner.Formation != after.GetProperty("formation").GetInt32() || after.GetProperty("kind").GetInt32() != 0 || after.GetProperty("running").GetInt32() != host.Control.Running))
            return $"started encounter: retail formation {after.GetProperty("formation").GetInt32()} 800594f8 {after.GetProperty("kind").GetInt32()} 800adbdc {after.GetProperty("running").GetInt32()}; runtime formation {owner.Formation} running {host.FieldRunning}";
        if (!requested && after.GetProperty("formation").GetInt32() != 0xff) return "retail stored a formation without a request";
        return null;
    }
}
