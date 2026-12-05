// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>Where the menu request opcodes occur: field, actor, entry slot, operand (fe 58 / 59 / 5a / 56 / cf literal or variable).</summary>
internal static class MenuSites
{
    public static int Run(string image, int opcode)
    {
        using var disc = XenoDisc.OpenImage(image);
        for (int index = 0; index < FieldArchive.FieldCount(disc); index++)
        {
            var raw = disc.Field(index); if (!FieldArchive.IsArchive(raw)) continue;
            FieldScript script; try { script = new FieldScript(new FieldArchive(raw).Script); } catch { continue; }
            var code = script.Code.Span;
            for (int actor = 0; actor < script.ActorCount; actor++)
                for (int slot = 0; slot < FieldScript.SlotsPerActor; slot++)
                {
                    if (script.Entry(actor, slot) == 0) continue;
                    WalkSlot(code, script.Entry(actor, slot), new HashSet<int>(), (bytes, pc, instruction) =>
                    {
                        if (instruction.Opcode.Code != opcode) return;
                        string operand = instruction.Next - pc >= 4 ? $" operand={XenoBinary.U16(bytes, pc + 2):x4}" : "";
                        Console.WriteLine($"MENU_SITE {disc.DiscNumber}:{index} actor={actor} slot={slot} pc={pc:x4}{operand} bytes={FieldOpcodes.Bytes(bytes, pc, instruction.Next - pc)}");
                    });
                }
        }
        return 0;
    }

    internal delegate void SlotVisitor(ReadOnlySpan<byte> code, int pc, FieldInstruction instruction);

    internal static void WalkSlot(ReadOnlySpan<byte> code, int entry, HashSet<int> seen, SlotVisitor visit)
    {
        var pending = new Stack<int>(); pending.Push(entry);
        while (pending.Count > 0)
        {
            int pc = pending.Pop();
            while ((uint)pc < (uint)code.Length && seen.Add(pc))
            {
                FieldInstruction instruction; try { instruction = FieldOpcodes.Decode(code, pc); } catch { break; }
                visit(code, pc, instruction);
                var flow = instruction.Opcode.Flow;
                if (flow is OpcodeFlow.Jump or OpcodeFlow.Branch or OpcodeFlow.Call) pending.Push(FieldOpcodes.Target(code, instruction));
                if (flow is OpcodeFlow.Jump or OpcodeFlow.Return or OpcodeFlow.Stop) break;
                pc = instruction.Next;
            }
        }
    }
}
