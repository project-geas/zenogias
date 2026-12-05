// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battle;

/// <summary>One event actor's routine state (event state [800d3278] + actor*0x38).</summary>
public sealed class BattleEventActor
{
    /// <summary>+0x00: the eight slots' routine cursors.</summary>
    public readonly ushort[] Pc = new ushort[8];
    /// <summary>+0x10: the slots' priority bytes (0xff = free; 801e5768 runs the highest-numbered occupied slot).</summary>
    public readonly byte[] Priority = new byte[8];
    /// <summary>+0x18: the routine entry each slot runs.</summary>
    public readonly byte[] Routine = new byte[8];
    /// <summary>+0x20 / +0x21: the running slot and its routine entry.</summary>
    public byte Current, CurrentRoutine;
    /// <summary>+0x22 (set at start), +0x23: the routine this actor last requested of another (0xff none), +0x24: the portrait.</summary>
    public byte Flags22 = 0xff, Requested = 0xff, Portrait = 0xff;
    /// <summary>+0x26 / +0x28: the OP2B wait counter and its active flag (the vsync tick 8008a49c counts it down).</summary>
    public short WaitTicks;
    public bool Waiting;
    /// <summary>+0x2c / +0x30 / +0x35: the choreography resource and handle bound to this participant, and whether one is bound.</summary>
    public int ChoreographyResource, ChoreographyHandle;
    public bool ChoreographyBound;
    /// <summary>+0x34: the OP23 Gear action phase (0 idle, 2 running, 1 finished).</summary>
    public byte GearPhase;
}

/// <summary>
/// The one battle event interpreter (event overlay 801e879c, table 801e5030). It runs the event program from the disc
/// (<see cref="BattleEventProgram"/>) with the retail scheduling: a call runs whole actor passes until an OP22 has been
/// executed; each actor slice is one drawn frame (800716d8 before the slice) of at most four instructions, each through
/// the actor's highest occupied slot (801e5768); a handler returns its instruction length when it completes and 0 to
/// stay on the instruction. Variables are the event bank (<see cref="BattleCinematicState.Variables"/>, [800d3278]+0x394);
/// operands go through the one decoder 801e57f8; flags go to the encounter's event state; engine work goes to the
/// <see cref="IBattleEventHost"/>. Handlers never look at which battle, formation or event they run in.
/// </summary>
public sealed partial class BattleEventInterpreter
{
    public const int SliceInstructions = 4, Participants = 16;

    public BattleEventInterpreter(BattleEventProgram program, BattleCinematicState state, IBattleEventHost host, Func<int, int>? party = null)
    {
        Program = program; State = state; Host = host; PartyCharacter = party ?? (_ => 0xff);
        Actors = new BattleEventActor[Math.Max(program.ActorCount, Participants)];
        for (int index = 0; index < Actors.Length; index++) Actors[index] = new BattleEventActor();
        Start();
        State.Dialogue = DialogueDefaults;
    }

    public BattleEventProgram Program { get; }
    public BattleCinematicState State { get; }
    public IBattleEventHost Host { get; }
    /// <summary>800d2d24 + position: the character in each party position (0xff empty), read by 801e5a98 and OP1B.</summary>
    public Func<int, int> PartyCharacter { get; }
    /// <summary>The actor states (at least sixteen: participants and Gear indices address the same array).</summary>
    public BattleEventActor[] Actors { get; }
    /// <summary>[800d3278]+0x380: the operand registers 801e57f8 fills.</summary>
    public readonly short[] Operands = new short[8];
    /// <summary>[800d3278]+0x794: the actor order of a pass.</summary>
    public readonly byte[] Order = new byte[Participants];
    /// <summary>[800d3278]+0x801: OP22 stores 2; the pass end counts it down and the call ends when it reaches 1.</summary>
    public byte ReturnCounter;
    /// <summary>[800d3278]+0x804 + participant: a sprite instruction waits for the sprite's end-of-animation callback.</summary>
    public readonly bool[] Busy = new bool[Participants];
    /// <summary>801e9c20 + participant: the sprite instruction of this participant has started.</summary>
    public readonly bool[] Started = new bool[Participants];
    /// <summary>801e9c10: the dialogue window defaults (x, y, width, height, flags) that event start (801e5420) and every
    /// closed window (801e7160) copy to [800d3278]+0x7f6..0x7fe, and that OP1A uses for a zero operand.</summary>
    public static readonly FieldDialogueStyle DialogueDefaults = new() { X = 0x7fff, Y = 0x7fff, Width = 0x10, Height = 0x8, Flags = 0x1f0 };
    /// <summary>[800d3278]+0x81e: the music volume byte OP2F leaves.</summary>
    public byte MusicVolume;
    /// <summary>800d2d50 (OP21): party end-animation selector 1, not the field result byte.</summary>
    public bool EndResultOne => State.SkipEndAnimations;
    /// <summary>A call is in progress (between its first pass and the pass that executed OP22).</summary>
    public bool Calling { get; private set; }
    /// <summary>The pass position (index into <see cref="Order"/>) of the next actor slice.</summary>
    public int Cursor { get; private set; }
    public long Executed { get; private set; }
    /// <summary>The last handler is inside a routine that runs battle frames itself (battle event 39's 800baf48): the next
    /// frame runs the same actor's instruction again instead of the next actor's slice.</summary>
    public bool Holding { get; internal set; }
    /// <summary>The running actor and its routine cursor during a handler.</summary>
    public int Actor { get; private set; }
    public int Pc { get; private set; }

    public ReadOnlySpan<byte> Code => Program.Code.Span;
    private BattleEventActor Self => Actors[Actor];

    /// <summary>801e52xx start: every slot free, slot 0 at entry 0 with priority 0, actor order identity.</summary>
    private void Start()
    {
        for (int actor = 0; actor < Actors.Length; actor++)
        {
            var state = Actors[actor];
            Array.Fill(state.Pc, (ushort)0xffff); Array.Fill(state.Priority, (byte)0xff); Array.Fill(state.Routine, (byte)0xff);
            if (actor < Participants) Order[actor] = (byte)actor;
            if (actor >= Program.ActorCount) continue;
            state.Priority[0] = 0; state.Pc[0] = (ushort)Program.Entry(actor, 0); state.Routine[0] = 0; state.Current = 0;
            state.Requested = 0xff; state.Portrait = 0xff;
        }
    }

    // ---- calls, passes and slices ---------------------------------------------------------------------------------

    /// <summary>The battle asks for a run (800712e4, 80071e14, 80072110, 80079db0, 80071548). A halted event refuses
    /// (801e87d0). Returns whether a call started.</summary>
    public bool BeginCall()
    {
        if (State.Halted) return false;
        Calling = true; Cursor = 0; State.CombatActive = false;
        return true;
    }

    /// <summary>
    /// One engine frame of a call: the vsync tick (8008a49c), then the next actor's slice (801e8810 draws the frame
    /// before it). After the last actor the pass ends (801e9378): a pending OP22 count ends the call, which hands the
    /// battle back (<see cref="BattleCinematicState.CombatActive"/>). Returns whether the call is still running.
    /// </summary>
    public bool Frame()
    {
        if (!Calling) return false;
        if (!ClockCountsWaits) Tick();
        if (Cursor < Program.ActorCount) Slice(Order[Cursor]);
        if (Holding) return true;
        Cursor++;
        if (Cursor < Program.ActorCount) return true;
        Cursor = 0;
        if (ReturnCounter != 0 && --ReturnCounter == 1)
        {
            Calling = false; State.CombatActive = true;
        }
        return Calling;
    }

    /// <summary>The battle clock counts the OP2B waits down once per vertical blank (8008a9c0 -> 8008a3ec in HUD mode 2,
    /// <see cref="BattleFrameClock"/>); otherwise <see cref="Frame"/> counts them once per call.</summary>
    public bool ClockCountsWaits { get; set; }

    /// <summary>8008a49c: each actor's active OP2B counter counts down once per vsync, never below zero.</summary>
    public void Tick()
    {
        foreach (var state in Actors)
            if (state.Waiting) { state.WaitTicks--; if (state.WaitTicks < 0) state.WaitTicks = 0; }
    }

    /// <summary>801e8818..801e9350: up to four instructions of one actor; OP00 ends the slice.</summary>
    public void Slice(int actor)
    {
        for (int budget = SliceInstructions; budget > 0; budget--)
            if (Step(actor) == 0 || Holding) break;
    }

    /// <summary>One instruction of <paramref name="actor"/> (801e8818..801e934c): slot selection, the handler, the
    /// returned length added to the running slot's cursor. Returns the opcode.</summary>
    public int Step(int actor)
    {
        Actor = actor;
        var state = Self;
        Pc = Select(state);
        int op = Byte(0);
        var info = BattleEventOpcodes.Find(op) ?? throw Error($"opcode {op:x2} is past the 0x4c-entry table (default 801e9314)");
        var handler = Handlers[op] ?? throw Error($"opcode not implemented (actor {actor}, retail thunk {info.Thunk:x8} -> {info.Function:x8})");
        Holding = false;
        int length = handler(this);
        state.Pc[state.Current] = (ushort)(state.Pc[state.Current] + length);
        Executed++;
        return op;
    }

    /// <summary>801e5768: the highest-numbered slot whose priority byte is not 0xff becomes current (+0x20, +0x21).</summary>
    private static int Select(BattleEventActor state)
    {
        int chosen = state.Current;
        for (int slot = 0; slot < 8; slot++) if (state.Priority[slot] != 0xff) chosen = slot;
        state.Current = (byte)chosen; state.CurrentRoutine = state.Routine[chosen];
        return state.Pc[chosen];
    }

    /// <summary>The scene's report that a sprite finished its animation (801e93e8 clears +0x804).</summary>
    public void SpriteFinished(int participant) { if ((uint)participant < Participants) Busy[participant] = false; }
    /// <summary>The scene's report that a Gear action ended (+0x34 = 1 for the gear's actor state).</summary>
    public void GearActionFinished(int gear) { if ((uint)gear < (uint)Actors.Length && Actors[gear].GearPhase == 2) Actors[gear].GearPhase = 1; }

    // ---- operand decoding shared by every handler ------------------------------------------------------------------

    public int Byte(int offset)
    {
        int at = Pc + offset;
        if ((uint)at >= (uint)Code.Length) throw Error("instruction runs past the end of the event code");
        return Code[at];
    }
    public int Word(int offset) => Byte(offset) | Byte(offset + 1) << 8;

    /// <summary>[800d3278]+0x394: the event variable at byte offset <paramref name="raw"/> &amp; 0xfffe.</summary>
    public ref short Variable(int raw)
    {
        int index = (raw & 0xfffe) >> 1;
        if (index >= State.Variables.Length) throw Error($"variable {index} is outside the 512-word bank");
        return ref State.Variables[index];
    }

    /// <summary>
    /// 801e57f8(pc, count, flags, mode): fills <see cref="Operands"/> from the <paramref name="count"/> words at +1.
    /// Mode 1: a word with bit 15 set is the literal &amp; 0x7fff, otherwise a variable. Mode 0: bit (7 - i) of
    /// <paramref name="flags"/> marks word i as a literal (all 16 bits), otherwise a variable.
    /// </summary>
    public void Decode(int count, int flags, bool mode)
    {
        for (int index = 0; index < count; index++)
        {
            int word = Word(1 + index * 2);
            bool literal = mode ? (word & 0x8000) != 0 : ((flags << index) & 0x80) != 0;
            Operands[index] = literal ? (short)(mode ? word & 0x7fff : word) : Variable(word);
        }
    }
    /// <summary>Mode-1 decoding of <paramref name="count"/> operands (the form most handlers use).</summary>
    public void Decode(int count) => Decode(count, 0, true);
    public int Operand(int index) => Operands[index];
    public int OperandU16(int index) => (ushort)Operands[index];
    public int OperandU8(int index) => Operands[index] & 0xff;

    /// <summary>801e5a98: a code below 0x10 is a character, resolved to its party position (0 when absent); any
    /// other code is a battle slot plus 13.</summary>
    public int Participant(int code)
    {
        code &= 0xff;
        if (code >= 0x10) return (code - 0xd) & 0xff;
        for (int position = 0; position < 3; position++)
        {
            int character = PartyCharacter(position);
            if (character != 0xff && character == code) return position;
        }
        return 0;
    }

    /// <summary>801e58ec(a, b, flags &amp; 0xf): the comparison of OP02 (table 801e5000).</summary>
    public static bool Compare(int left, int right, int mode)
    {
        short a = (short)left, b = (short)right;
        return (mode & 0xf) switch
        {
            0 => a == b,
            1 => a != b,
            2 => a > b,
            3 => a < b,
            4 => a >= b,
            5 => a <= b,
            6 => ((a & b) & 0xffff) != 0,
            7 => a != b,
            8 => ((a | b) & 0xffff) != 0,
            9 => Bit(a, b),
            10 => !Bit(a, b),
            _ => false,
        };
    }

    /// <summary>80089c9c(value, bit): value &amp; (1 &lt;&lt; bit) for a bit below 16, else 0 (table 800c3448).</summary>
    private static bool Bit(int value, int bit) => (bit & 0xff) < 16 && (value & 0xffff & (1 << (bit & 0xff))) != 0;

    public BattleEventException Error(string message) =>
        new(message + $" (actor {Actor})", Pc, Pc < Code.Length ? Code[Pc] : -1, BattleEventOpcodes.Bytes(Code, Pc, 8));
}
