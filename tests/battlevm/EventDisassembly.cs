// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Tests.BattleVm;

/// <summary>
/// `eventdis --event=N [--disc=1|2]`: the reachable instructions of battle event program N (directory 32 file 0, part 2N),
/// per actor and routine entry, with the event table's lengths (801e5030), followed through 00 (stop), 01 (jump, u16 +1)
/// and 02 (branch, u16 +6, both outcomes). Instructions are printed once, at their first routine.
/// </summary>
internal static class EventDisassembly
{
    public static int Run(string image, int number)
    {
        using var disc = XenoDisc.OpenImage(image);
        var bank = ResourceContainer.Split(disc.DirectoryFile(32, 0));
        var program = new BattleEventProgram(XenoDisc.Unpack(bank[number * 2]));
        var code = program.Code.Span; var seen = new HashSet<int>();
        Console.WriteLine($"EVENT {number}: {program.ActorCount} actors, {code.Length} code bytes");
        for (int actor = 0; actor < program.ActorCount; actor++)
            for (int entry = 0; entry < BattleEventProgram.Entries; entry++)
            {
                int start = program.Entry(actor, entry);
                if (start >= code.Length) continue;
                Console.WriteLine($"actor {actor} entry {entry} -> {start:x4}");
                EventScanner.WalkRoutine(code, start, seen,
                    (bytes, pc, info) => Console.WriteLine($"  {pc:x4}: {info.Code:x2} {Convert.ToHexString(bytes.Slice(pc + 1, info.Length - 1)).ToLowerInvariant()}  [{info.Function:x8}]"),
                    (pc, op) => Console.WriteLine($"  {pc:x4}: {op:x2} (length not established)"));
            }
        return 0;
    }
}
