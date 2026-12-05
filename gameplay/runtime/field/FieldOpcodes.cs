// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Xeno.Field;

/// <summary>How an instruction leaves the PC (what a static decoder follows).</summary>
public enum OpcodeFlow
{
    /// <summary>Operand bytes not established from retail: decoding stops with an error.</summary>
    Unknown,
    /// <summary>PC += length when the instruction completes (it may wait first).</summary>
    Next,
    /// <summary>PC = u16 operand at TargetOffset.</summary>
    Jump,
    /// <summary>Condition true: PC += length; false: PC = u16 operand at TargetOffset.</summary>
    Branch,
    /// <summary>Pushes PC+length on the entity stack and jumps to the target.</summary>
    Call,
    /// <summary>Pops the entity stack (or ends the slot when empty).</summary>
    Return,
    /// <summary>Ends (or parks) the running slot; no successor.</summary>
    Stop,
}

/// <summary>Where an opcode's operand layout comes from.</summary>
public enum Evidence
{
    Unknown,
    /// <summary>The retail handler was run in the MIPS sandbox over several operand fills; PC advance consistent.</summary>
    Sandbox,
    /// <summary>The retail handler's own PC update (addiu N; sh +0xcc), read statically.</summary>
    Static,
    /// <summary>Handler read by hand; the note cites addresses.</summary>
    Manual,
    /// <summary>Only an outside table supports the length; not yet confirmed in retail.</summary>
    Unconfirmed,
}

/// <summary>One field opcode: code (0x00..0xff, or 0x100|x for fe x), the retail handler, its length in bytes counted
/// from the opcode byte (fe included), flow and target operand offset.</summary>
public sealed record OpcodeInfo(int Code, uint Handler, int Length, OpcodeFlow Flow, int TargetOffset, Evidence Evidence, string Note)
{
    public bool Extended => Code >= 0x100;
    public string Name => Extended ? $"fe{Code & 0xff:x2}" : $"{Code:x2}";
}

/// <summary>A decoded instruction.</summary>
public readonly record struct FieldInstruction(int Pc, OpcodeInfo Opcode, int Length)
{
    public int Code => Opcode.Code;
    public int Next => Pc + Length;
}

/// <summary>Raised when a script cannot be decoded or an opcode is not implemented: names the interpreter, opcode, operand bytes and script address.</summary>
public sealed class FieldScriptException : Exception
{
    public FieldScriptException(string message, int pc, int code, string operands) : base($"field interpreter: {message} (opcode {(code >= 0x100 ? $"fe{code & 0xff:x2}" : $"{code:x2}")} at 0x{pc:x4}, bytes {operands})")
    {
        Pc = pc; Code = code; Operands = operands;
    }
    public int Pc { get; }
    public int Code { get; }
    public string Operands { get; }
}

/// <summary>
/// The one field opcode table: 256 primary opcodes (handler table 800ae2a0, dispatch 800a1f68) and the fe family
/// (fe dispatcher 800869b8 adds 1 to the PC and dispatches through 800ae6a0, 0xe3 entries). Lengths are counted
/// from the first opcode byte, so an fe instruction's length includes the fe byte.
/// </summary>
public static partial class FieldOpcodes
{
    public const int Extended = 0xfe, ExtendedCount = 0xe3;
    private static OpcodeInfo?[]? _table;
    private static OpcodeInfo?[] Table => _table ??= Build();

    private static OpcodeInfo?[] Build()
    {
        var table = new OpcodeInfo?[0x200];
        foreach (var info in Generated)
        {
            if (table[info.Code] is not null) throw new InvalidOperationException($"Duplicate opcode {info.Name}.");
            table[info.Code] = info;
        }
        return table;
    }

    public static IEnumerable<OpcodeInfo> All
    {
        get { foreach (var info in Table) if (info is not null) yield return info; }
    }

    /// <summary>The opcode at <paramref name="pc"/> (one byte, or fe + one byte).</summary>
    public static OpcodeInfo At(ReadOnlySpan<byte> code, int pc)
    {
        if ((uint)pc >= (uint)code.Length) throw new FieldScriptException("PC outside the script code", pc, -1, "");
        int op = code[pc];
        if (op == Extended)
        {
            if (pc + 1 >= code.Length) throw new FieldScriptException("truncated fe opcode", pc, Extended, Bytes(code, pc, 1));
            int sub = code[pc + 1];
            if (sub >= ExtendedCount) throw new FieldScriptException($"fe sub-opcode {sub:x2} is past the 0x{ExtendedCount:x} retail handlers", pc, 0x100 | sub, Bytes(code, pc, 2));
            op = 0x100 | sub;
        }
        return Table[op] ?? throw new FieldScriptException("opcode has no table row", pc, op, Bytes(code, pc, 2));
    }

    /// <summary>Decodes one instruction; operand-dependent lengths are resolved from the operand bytes as retail does.</summary>
    public static FieldInstruction Decode(ReadOnlySpan<byte> code, int pc)
    {
        var info = At(code, pc);
        int length = info.Flow == OpcodeFlow.Unknown ? 0 : info.Length;
        if (length <= 0) length = DynamicLength(info, code, pc);
        if (pc + length > code.Length) throw new FieldScriptException($"instruction of {length} bytes runs past the code end 0x{code.Length:x}", pc, info.Code, Bytes(code, pc, code.Length - pc));
        return new FieldInstruction(pc, info, length);
    }

    /// <summary>Lengths that depend on an operand (handlers that switch on a mode byte).</summary>
    /// Each rule cites the handler (see the table note for addresses).
    private static int DynamicLength(OpcodeInfo info, ReadOnlySpan<byte> code, int pc)
    {
        if (pc + 2 >= code.Length) throw new FieldScriptException("truncated mode operand", pc, info.Code, Bytes(code, pc, code.Length - pc));
        int first = code[pc + 1], second = code[pc + 2];
        int length = info.Code switch
        {
            0x10 => first == 0 ? 9 : 2,              // 80098cac: start (operands to flags +8) or continuation
            0x11 => first == 0 ? 9 : 4,              // 80098c3c: continuation carries its tick count
            0x57 => (first & 3) == 3 ? 2 : 11,       // 80099214: mode & 3
            0x177 => second switch { 0 or 2 => 3, 1 => 12, _ => 0 }, // 8008a2e8: phase
            0x1dd => second switch { 0 or 1 => 7, 2 or 3 => 3, _ => 0 }, // 800871b0: mode
            0x15c => second switch { 0 or 1 => 3, 2 => 5, _ => 0 }, // 800a0fd8: mode
            0x127 => second switch { 0 => 5, 1 or 2 or 3 => 3, _ => 0 }, // 8008b328: mode
            0x1b0 => second == 1 ? 3 : 7,               // 8008aacc: mode
            0x1d4 => second switch { 0 or 2 => 3, 1 or 3 => 11, _ => 0 }, // 80086fd0: mode
            _ => 0,
        };
        if (length > 0) return length;
        throw new FieldScriptException($"operand layout not established from retail (handler {info.Handler:x8})", pc, info.Code, Bytes(code, pc, Math.Min(12, code.Length - pc)));
    }

    /// <summary>Branch/jump/call target of a decoded instruction.</summary>
    public static int Target(ReadOnlySpan<byte> code, FieldInstruction instruction) =>
        instruction.Opcode.TargetOffset < 0 ? -1 : BinaryPrimitives.ReadUInt16LittleEndian(code[(instruction.Pc + instruction.Opcode.TargetOffset)..]);

    public static string Bytes(ReadOnlySpan<byte> code, int pc, int count) => XenoBinary.HexBytes(code, pc, count);
}
