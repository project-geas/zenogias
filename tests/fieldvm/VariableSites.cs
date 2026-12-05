// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>
/// Every reachable instruction (walked from each actor entry, as <see cref="MenuSites"/>) on both discs whose operand bytes
/// hold the variable offset as a u16 at any position after the opcode: a superset of the instructions that read or write
/// the variable, to be classified by hand. Prints VARIABLE_SITE disc:field actor slot pc bytes.
/// </summary>
internal static class VariableSites
{
    public static int Run(string[] images, int variable)
    {
        int sites = 0;
        foreach (var image in images)
        {
            using var disc = XenoDisc.OpenImage(image);
            for (int index = 0; index < FieldArchive.FieldCount(disc); index++)
            {
                var raw = disc.Field(index); if (!FieldArchive.IsArchive(raw)) continue;
                FieldScript script; try { script = new FieldScript(new FieldArchive(raw).Script); } catch { continue; }
                var code = script.Code.Span; var seen = new HashSet<int>();
                for (int actor = 0; actor < script.ActorCount; actor++)
                    for (int slot = 0; slot < FieldScript.SlotsPerActor; slot++)
                    {
                        if (script.Entry(actor, slot) == 0) continue;
                        MenuSites.WalkSlot(code, script.Entry(actor, slot), seen, (bytes, pc, instruction) =>
                        {
                            int start = instruction.Opcode.Code >= 0x100 ? 2 : 1;
                            for (int at = pc + start; at + 2 <= instruction.Next; at++)
                                if (XenoBinary.U16(bytes, at) == variable)
                                {
                                    Console.WriteLine($"VARIABLE_SITE {disc.DiscNumber}:{index} actor={actor} slot={slot} pc={pc:x4} at=+{at - pc} op={instruction.Opcode.Name} bytes={FieldOpcodes.Bytes(bytes, pc, instruction.Next - pc)}");
                                    sites++; break;
                                }
                        });
                    }
            }
        }
        Console.WriteLine($"VARIABLE_SITES variable={variable:x4} sites={sites}");
        return 0;
    }
}
