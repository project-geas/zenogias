// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Xeno.Combat;

/// <summary>Command (01..74, table 8006fc3c, dispatcher 8007ef6c) or clause (80..9b, table 8006fe0c, 8007f8c0).</summary>
public enum EnemyAiOpcodeKind { Command, Clause }

/// <summary>
/// One enemy AI opcode: its dispatch-table thunk, the function the thunk calls (0 when the thunk does the work
/// itself) and whether the thunk keeps the function's return value as the new context cursor (move s1, v0).
/// Every instruction is four bytes: opcode, a, b, c (the dispatcher's common exit 8007f89c -> 80079934 adds 4;
/// the clause dispatcher's exit 8007fb14 does the same).
/// </summary>
public sealed record EnemyAiOpcode(int Code, EnemyAiOpcodeKind Kind, uint Thunk, uint Function, bool ReturnsCursor)
{
    public const int Length = 4;
    public string Name => $"{Code:x2}";
}

/// <summary>Raised when an AI program cannot run: names the interpreter, opcode, operand bytes and script address.</summary>
public sealed class EnemyAiException : Exception
{
    public EnemyAiException(string message, int pc, int code, string operands)
        : base($"enemy AI interpreter: {message} (opcode {(code < 0 ? "--" : code.ToString("x2"))} at 0x{pc:x4}, bytes {operands})")
    { Pc = pc; Code = code; Operands = operands; }
    public int Pc { get; }
    public int Code { get; }
    public string Operands { get; }
}

/// <summary>The one enemy AI opcode table (generated from the overlay's two dispatch tables).</summary>
public static partial class EnemyAiOpcodes
{
    /// <summary>800799c8/80079ab0/80079c24: these two bytes end a routine.</summary>
    public const int End = 0xfd, EndAlternate = 0xff;
    private static EnemyAiOpcode?[]? _table;
    private static EnemyAiOpcode?[] Table => _table ??= Build();

    private static EnemyAiOpcode?[] Build()
    {
        var table = new EnemyAiOpcode?[0x100];
        foreach (var info in Generated)
        {
            if (table[info.Code] is not null) throw new InvalidOperationException($"Duplicate enemy AI opcode {info.Name}.");
            table[info.Code] = info;
        }
        return table;
    }

    public static IEnumerable<EnemyAiOpcode> All { get { foreach (var info in Table) if (info is not null) yield return info; } }

    /// <summary>The table row of an opcode byte, or null (00, 75..7f: the command dispatcher's default 8007f888;
    /// 9c..fc: the clause dispatcher's default exit; fd/ff end the routine).</summary>
    public static EnemyAiOpcode? Find(int code) => (uint)code < 0x100 ? Table[code] : null;

    public static string Bytes(ReadOnlySpan<byte> code, int pc, int count) => XenoBinary.HexBytes(code, pc, count);
}
