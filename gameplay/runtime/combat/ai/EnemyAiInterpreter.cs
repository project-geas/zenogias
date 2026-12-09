// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Combat;

namespace Xeno.Combat;

/// <summary>
/// The one enemy AI interpreter. It runs an enemy's program straight from its disc file (<see cref="EnemyAiScript"/>)
/// as the battle overlay's routine loops do (turn 800799c8, reaction 80079ab0, end of turn 80079c24): instructions of
/// four bytes (opcode, a, b, c) until FD or FF; an opcode of 80 and above goes to the clause dispatcher 8007f8c0
/// (table 8006fe0c), and a false result skips the group (80079948); any other opcode goes to the command dispatcher
/// 8007ef6c (table 8006fc3c), which threads the context cursor. One handler per opcode
/// (<see cref="EnemyAiInterpreter.Commands"/>, <see cref="EnemyAiInterpreter.Clauses"/>) acts on the encounter's typed
/// owners: the enemy's variables (<see cref="EnemyMemory"/>, 800d3400 + e*64), the action contexts
/// (<see cref="EnemyDecisions.Contexts"/>, 800d2e5c), the entity records, and the combat rules through the command
/// executor. Handlers never look at which battle, formation or enemy type they run in.
/// </summary>
public sealed partial class EnemyAiInterpreter
{
    /// <summary>Context buffer 800d2e5c: 0x100 bytes, 32 rows of 8 (zeroed by every routine runner).</summary>
    public const int ContextBytes = 0x100;

    private EnemyAiInterpreter() { World = null!; Battle = null!; CommandsExecutor = null!; Script = null!; Memory = null!; }

    /// <summary>Binds the runner to one enemy's routine (the routine runners take the slot and phase as arguments).</summary>
    private void Bind(XenoWorld world, CommandExecutor<XenoWorld, CombatCommand> commands, EnemyAiScript script, int slot, BattleProgram phase)
    {
        var battle = world.Battle ?? throw new InvalidOperationException("Enemy AI runs inside an encounter.");
        if (slot is < 3 or >= BattleState.SlotCount || !battle[slot].Filled) throw new ArgumentException($"Battle slot {slot} holds no enemy.", nameof(slot));
        World = world; Battle = battle; CommandsExecutor = commands; Script = script; Slot = slot; Phase = phase;
        Memory = battle.Decisions.Enemies[slot - 3]; Executed = 0;
    }

    public XenoWorld World { get; private set; }
    public BattleState Battle { get; private set; }
    public CommandExecutor<XenoWorld, CombatCommand> CommandsExecutor { get; private set; }
    public EnemyAiScript Script { get; private set; }
    /// <summary>The acting enemy's battle slot (enemy index e = slot - 3).</summary>
    public int Slot { get; private set; }
    public BattleProgram Phase { get; private set; }
    public EnemyMemory Memory { get; private set; }
    public BattleParticipant Self => Battle[Slot];
    /// <summary>The routine's program counter (offset in the AI file; retail keeps the address on the stack).</summary>
    public int Pc { get; private set; }
    /// <summary>The context cursor (s1 of the runner), threaded through 8007ef6c.</summary>
    public int Cursor;
    /// <summary>80079ab0: the reaction program executed opcode 62 (80079bb0), so the runner returns 1.</summary>
    public bool EndsTurn;
    public long Executed { get; private set; }
    /// <summary>A routine is running on this runner.</summary>
    internal bool Running;

    public ReadOnlySpan<byte> Code => Script.Code;

    /// <summary>Operand bytes of the current instruction.</summary>
    public int A => Byte(1);
    public int B => Byte(2);
    public int C => Byte(3);
    /// <summary>b | c &lt;&lt; 8: the 16-bit literal commands 05/29 and clauses 82/84/86/8c/90 read.</summary>
    public int Literal => B | C << 8;

    internal int Byte(int offset)
    {
        int at = Pc + offset;
        if ((uint)at >= (uint)Code.Length) throw Error("instruction runs past the end of the AI file");
        return Code[at];
    }

    // ---- runs ------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs one enemy decision: the program of <paramref name="phase"/> for the enemy in <paramref name="slot"/>.
    /// The contexts it leaves become the enemy's plan (8007942c reads them row by row until a type-0 row) and the
    /// decision is published as ready (<see cref="EnemyDecisions.ReadySlot"/>/<see cref="EnemyDecisions.ReadyProgram"/>),
    /// the state the battle cycle consumes. Returns the runner's own result (80079ab0: 1 after opcode 62).
    /// </summary>
    public static CommandResult Decide(XenoWorld world, CommandExecutor<XenoWorld, CombatCommand> commands, EnemyAiScript script, int slot, BattleProgram phase)
    {
        var battle = world.Battle ?? throw new InvalidOperationException("Enemy AI runs inside an encounter.");
        int type = battle[slot].EnemyType;
        int start = script.Start(type, EnemyAiScript.ProgramOf(phase));
        if (start < 0) return new(false, $"Enemy type {type} has no {phase} program.");
        var begun = commands.ExecuteChild(world, new CombatCommand(CombatOperation.BeginDecision));
        if (!begun.Succeeded) return begun;
        // The battle keeps one runner (no allocation per decision); a decision that starts while it runs gets its own.
        var ai = battle.Decisions;
        var run = ai.Runner is { Running: false } kept ? kept : new EnemyAiInterpreter();
        ai.Runner ??= run;
        run.Bind(world, commands, script, slot, phase);
        run.Running = true;
        try { run.Run(start); } finally { run.Running = false; }
        if (phase == BattleProgram.Reaction) ai.ReactionEndsTurn = run.EndsTurn;
        var planned = run.PublishPlan();
        if (!planned.Succeeded) return planned;
        switch (phase) { case BattleProgram.Turn: ai.TurnSlot = -1; break; case BattleProgram.Reaction: ai.ReactionSlot = -1; break; default: ai.EndTurnSlot = -1; break; }
        ai.ReadySlot = slot; ai.ReadyProgram = phase;
        return CommandResult.Success;
    }

    /// <summary>Runs one routine from <paramref name="start"/> and returns the finished run (contexts in
    /// <see cref="EnemyDecisions.Contexts"/>, the cursor, the opcode-62 result); no plan is published.</summary>
    public static EnemyAiInterpreter Execute(XenoWorld world, CommandExecutor<XenoWorld, CombatCommand> commands, EnemyAiScript script, int slot, BattleProgram phase, int start)
    {
        var run = new EnemyAiInterpreter(); run.Bind(world, commands, script, slot, phase);
        run.Run(start);
        return run;
    }

    /// <summary>The routine loop (800799c8..80079a98): contexts zeroed, cursor 0, run to FD/FF.</summary>
    public void Run(int start)
    {
        Array.Clear(Battle.Decisions.Contexts);
        // 80079a18 (turn routine 800799c8) / 80079d0c (end-of-turn routine 80079c24): every action record kind ffh.
        if (Phase is BattleProgram.Turn or BattleProgram.EndTurn) Battle.Records.ResetKinds();
        Cursor = 0; EndsTurn = false; Pc = start;
        while (true)
        {
            int op = Byte(0);
            if (op is EnemyAiOpcodes.End or EnemyAiOpcodes.EndAlternate) return;
            if (op >= 0x80)
            {
                if (!Clause()) SkipGroup();
                continue;
            }
            if (op == 0x62 && Phase == BattleProgram.Reaction) EndsTurn = true; // 80079bb0 (reaction runner only)
            Command(op);
        }
    }

    /// <summary>8007ef6c: one command; the thunk's function runs, the cursor is kept where the thunk keeps it, PC += 4.</summary>
    private void Command(int op)
    {
        var info = EnemyAiOpcodes.Find(op);
        var handler = (uint)op < (uint)CommandHandlers.Length ? CommandHandlers[op] : null;
        if (info is null || info.Kind != EnemyAiOpcodeKind.Command)
            throw Error($"command {op:x2} reaches the dispatcher's default 8007f888 (8007a7bc), which is not implemented");
        if (handler is null) throw Error($"opcode not implemented (slot {Slot}, {Phase}, retail thunk {info.Thunk:x8} -> {info.Function:x8})");
        handler(this);
        Cursor &= 0xff;
        Executed++;
        Pc += EnemyAiOpcode.Length;
    }

    /// <summary>
    /// 8007f8c0: evaluates the clause at PC and moves past it. Opcode 99 (8007f930) switches to OR mode: from then
    /// on each further byte of 80 or above is evaluated and ORed in, until a byte below 80 follows.
    /// Bytes 9c..fc reach the default exit and keep the previous result.
    /// </summary>
    private bool Clause()
    {
        bool result = false, any = false, or = false;
        while (true)
        {
            int op = Byte(0);
            var info = EnemyAiOpcodes.Find(op);
            if (info is { Kind: EnemyAiOpcodeKind.Clause })
            {
                if (op == 0x99) or = true;
                else
                {
                    var handler = ClauseHandlers[op - 0x80] ?? throw Error($"clause not implemented (slot {Slot}, retail thunk {info.Thunk:x8} -> {info.Function:x8})");
                    result = handler(this);
                }
            }
            Executed++;
            Pc += EnemyAiOpcode.Length;
            if (!or) return result;
            any |= result;
            if (Byte(0) < 0x80) return any;
        }
    }

    /// <summary>80079948: past every byte of 80 and above, then past everything outside 80..ef (the group's
    /// commands, FD/FF included) to the next clause.</summary>
    private void SkipGroup()
    {
        while (Byte(0) >= 0x80) Pc += EnemyAiOpcode.Length;
        while (((Byte(0) - 0x80) & 0xff) >= 0x70) Pc += EnemyAiOpcode.Length;
    }

    /// <summary>The contexts become the plan (one typed AppendAction per row until a type-0 row; 8007942c).</summary>
    private CommandResult PublishPlan()
    {
        var contexts = Battle.Decisions.Contexts;
        for (int row = 0; row < contexts.GetLength(0); row++)
        {
            int type = contexts[row, 0];
            if (type == 0) break;
            var kind = ContextKind(type) ?? throw new EnemyAiException($"context type {type:x2} (row {row}) has no action owner in the plan (8007942c case {type:x2})", Pc, -1, "");
            if (Phase == BattleProgram.Reaction && kind is not (BattleActionKind.ShowName or BattleActionKind.Delay or BattleActionKind.HideName or BattleActionKind.FollowUp))
                throw new EnemyAiException($"reaction context {type:x2} (row {row}) would evaluate inside the reaction (80078998 before the player's commit); not modelled", Pc, -1, "");
            var appended = CommandsExecutor.ExecuteChild(World, new CombatCommand(CombatOperation.AppendAction, Cursor: row, ActionKind: kind));
            if (!appended.Succeeded) return appended;
        }
        return CommandResult.Success;
    }

    /// <summary>Context types of 8007942c's table (800794a0..800795c4) that the plan owns.</summary>
    private static BattleActionKind? ContextKind(int type) => type switch
    {
        5 => BattleActionKind.FollowUp,
        1 => BattleActionKind.Attack,
        2 => BattleActionKind.Approach,
        3 => BattleActionKind.DefaultAnimation,
        4 => BattleActionKind.Animation,
        7 => BattleActionKind.CopyEnemy,
        12 => BattleActionKind.ShowName,
        13 => BattleActionKind.PrepareAbility,
        14 => BattleActionKind.Delay,
        15 => BattleActionKind.Camera,
        16 => BattleActionKind.HideName,
        _ => null,
    };

    // ---- shared operand access (every handler goes through these) ---------------------------------------------------

    /// <summary>800d3430 + e*64 + index: the enemy's sixteen byte variables.</summary>
    public ref byte Bytes(int index)
    {
        if ((uint)index >= (uint)Memory.Bytes.Length) throw Error($"byte variable {index} is outside the enemy's sixteen");
        return ref Memory.Bytes[index];
    }
    /// <summary>800d3420 + e*64 + index*2: the eight word variables.</summary>
    public ref ushort Words(int index)
    {
        if ((uint)index >= (uint)Memory.Words.Length) throw Error($"word variable {index} is outside the enemy's eight");
        return ref Memory.Words[index];
    }
    /// <summary>800d3410 + e*64 + index*4: the four 32-bit resource cells.</summary>
    public ref int Cells(int index)
    {
        if ((uint)index >= (uint)Memory.Fixed.Length) throw Error($"resource cell {index} is outside the enemy's four");
        return ref Memory.Fixed[index];
    }
    /// <summary>800d2e5c + offset: one byte of the context buffer.</summary>
    public void SetContext(int offset, int value)
    {
        if ((uint)offset >= ContextBytes) throw Error($"context byte 0x{offset:x} is outside the 0x100-byte buffer 800d2e5c");
        Battle.Decisions.Contexts[offset >> 3, offset & 7] = unchecked((byte)value);
    }
    /// <summary>The context byte <paramref name="offset"/> of the current row (cursor*8 + offset).</summary>
    public void SetRowContext(int offset, int value) => SetContext(Cursor * 8 + offset, value);

    /// <summary>80089c08: the slot's bit in the mask table 800c3448.</summary>
    public static int Mask(int slot) => 1 << slot;

    /// <summary>80079e7c: the lowest slot 0..10 whose bit is set in <paramref name="mask"/>; 11 (the zeroed sentinel
    /// entity after the eleven combatants) when none is.</summary>
    public static int FirstMasked(int mask)
    {
        for (int slot = 0; slot < BattleState.SlotCount; slot++) if ((mask & (1 << slot)) != 0) return slot;
        return BattleState.SlotCount;
    }

    /// <summary>8007a628(slot, allowProtected): filled (800d2dcc), placement byte zero (800c3eb7), entity +7c without
    /// c002 and, unless allowed, +84 without the protected bit 20.</summary>
    public bool Eligible(int slot, bool allowProtected)
    {
        var target = Battle[slot];
        if (!target.Filled || target.HiddenState != 0) return false;
        var record = target.Character;
        if ((record.Status7c & 0xc002) != 0) return false;
        return allowProtected || (record.Status84 & 0x20) == 0;
    }

    /// <summary>The entity record of a slot: the combatant's, the sentinel for 11, null for an empty slot (reads zero).</summary>
    public CharacterState? Entity(int slot) => slot >= BattleState.SlotCount ? Battle.Decisions.Sentinel : Battle[slot].Filled ? Battle[slot].Character : null;

    public CommandResult Execute(in CombatCommand command)
    {
        var result = CommandsExecutor.ExecuteChild(World, command);
        if (!result.Succeeded) throw Error(result.Error ?? "combat rule refused the command");
        return result;
    }

    public EnemyAiException Error(string message) =>
        new(message + $" (slot {Slot})", Pc, Pc < Code.Length ? Code[Pc] : -1, EnemyAiOpcodes.Bytes(Code, Pc, EnemyAiOpcode.Length));
}
