// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Xeno.Battle;

/// <summary>How an event instruction leaves the routine cursor.</summary>
public enum BattleEventFlow { Unknown, Next, Jump, Branch, Stop }

/// <summary>One battle event opcode: the thunk in the 76-entry table 801e5030, the handler function it calls, the
/// instruction length the handler returns when it completes (0 = not established), flow and branch target offset.</summary>
public sealed record BattleEventOpcode(int Code, uint Thunk, uint Function, int Length, BattleEventFlow Flow, int TargetOffset)
{
    public string Name => $"{Code:x2}";
}

/// <summary>Raised when an event program cannot run: names the interpreter, opcode, operand bytes and address.</summary>
public sealed class BattleEventException : Exception
{
    public BattleEventException(string message, int pc, int code, string operands)
        : base($"battle event interpreter: {message} (opcode {(code < 0 ? "--" : code.ToString("x2"))} at 0x{pc:x4}, bytes {operands})")
    { Pc = pc; Code = code; Operands = operands; }
    public int Pc { get; }
    public int Code { get; }
    public string Operands { get; }
}

/// <summary>The one battle event opcode table (801e5030, interpreter 801e879c; opcodes 4c and above reach the
/// default exit 801e9314).</summary>
public static partial class BattleEventOpcodes
{
    public const int Count = 0x4c;
    private static BattleEventOpcode?[]? _table;
    private static BattleEventOpcode?[] Table => _table ??= Build();

    private static BattleEventOpcode?[] Build()
    {
        var table = new BattleEventOpcode?[Count];
        foreach (var info in Generated)
        {
            if (table[info.Code] is not null) throw new InvalidOperationException($"Duplicate battle event opcode {info.Name}.");
            table[info.Code] = info;
        }
        return table;
    }

    public static IEnumerable<BattleEventOpcode> All { get { foreach (var info in Table) if (info is not null) yield return info; } }
    public static BattleEventOpcode? Find(int code) => (uint)code < Count ? Table[code] : null;

    public static string Bytes(ReadOnlySpan<byte> code, int pc, int count) => XenoBinary.HexBytes(code, pc, count);
}

/// <summary>
/// A battle event program as it is on the disc (directory 32 file 0, part 2e for event e, LZSS-unpacked): the actor
/// count at +0x40, eight u16 routine entries per actor from +0x44 (the interpreter reads them through [800d39d0]),
/// and the code after the table (code base [800d3278] + 0x390).
/// </summary>
public sealed class BattleEventProgram
{
    public const int ActorCountOffset = 0x40, EntryTable = 0x44, Entries = 8;
    public BattleEventProgram(ReadOnlyMemory<byte> file)
    {
        if (file.Length < EntryTable) throw new ArgumentException("A battle event program is shorter than its header.");
        int actors = BinaryPrimitives.ReadInt32LittleEndian(file.Span[ActorCountOffset..]);
        if (actors is < 0 or > 16 || file.Length < EntryTable + actors * Entries * 2) throw new ArgumentException($"Invalid battle event actor count {actors}.");
        File = file; ActorCount = actors; Code = file[(EntryTable + actors * Entries * 2)..];
    }
    public ReadOnlyMemory<byte> File { get; }
    public ReadOnlyMemory<byte> Code { get; }
    public int ActorCount { get; }
    /// <summary>Routine entry <paramref name="entry"/> of <paramref name="actor"/> (header +0x44 + actor*16 + entry*2).</summary>
    public int Entry(int actor, int entry) => BinaryPrimitives.ReadUInt16LittleEndian(File.Span[(EntryTable + actor * Entries * 2 + entry * 2)..]);
}
