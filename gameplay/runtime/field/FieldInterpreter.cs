// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Xeno.Field;

/// <summary>
/// The one field script interpreter (field overlay 800a1ec8 / 800a2030 / 800a2e00). One opcode table
/// (<see cref="FieldOpcodes"/>), one handler per opcode, shared operand decoding and variables. Handlers never look at
/// which field or actor they run in; differences come from the state they read.
/// </summary>
public sealed partial class FieldInterpreter
{
    /// <summary>Instructions one actor may run per frame (800a2250: 800a1ec8(8)).</summary>
    public const int FrameInstructions = 8;
    /// <summary>800a1ef8: a run that reaches 0x401 instructions ends there: 800a1f28 prints "EVENTLOOP ERROR" (unless the
    /// debug word 800c268c is set) and both paths return (800a2018). The actor keeps its PC and goes on in its next run.</summary>
    public const int RunawayLimit = 0x401;
    /// <summary>Runs cut at <see cref="RunawayLimit"/> (retail's "EVENTLOOP ERROR" prints), and the last one's actor and PC.</summary>
    public int Runaways { get; private set; }
    public (int Actor, int Pc) LastRunaway { get; private set; }
    /// <summary>05/06 at their native four-deep limit (800a1870): the actor yields without changing its call state.</summary>
    public long CallStackOverflows { get; private set; }
    public (int Actor, int Pc) LastCallStackOverflow { get; private set; }
    /// <summary>Budget of a synchronous run (field start 800a2f30, 800a2400): 0xffff.</summary>
    public const int Unlimited = 0xffff;

    private readonly Action<FieldInterpreter>?[] _handlers = new Action<FieldInterpreter>?[0x200];

    /// <param name="objectFlags">Object-table flags of each actor (archive +0x190 rows); actors past the table get 0.</param>
    public FieldInterpreter(FieldScript script, FieldVariableBank variables, IFieldHost host, IReadOnlyList<ushort>? objectFlags = null)
    {
        Script = script; Variables = variables; Host = host;
        Entities = new FieldScriptEntity[script.ActorCount];
        for (int actor = 0; actor < Entities.Length; actor++)
            Entities[actor] = new FieldScriptEntity { ObjectFlags = objectFlags is null ? (ushort)0xf00 : actor < objectFlags.Count ? objectFlags[actor] : (ushort)0 };
        RegisterLogic();
        RegisterSound();
        RegisterActors();
        RegisterCamera();
        RegisterControl();
        RegisterDialogue();
        RegisterEncounters();
        RegisterJump();
        RegisterWalkTo();
        RegisterWalkTo3D();
        RegisterBattle();
        RegisterMovies();
        RegisterRigs();
        RegisterPictures();
        RegisterExits();
        RegisterParticles();
        RegisterMenus();
        RegisterParty();
        RegisterTriggers();
        RegisterCameraOrbit();
        RegisterCampaign();
        RegisterDrawing();
        RegisterWords();
        RegisterRecords();
        RegisterValues();
        RegisterGearBoarding();
    }

    /// <summary>The interpreter of a field archive's script section, its actors flagged from the object table.</summary>
    public static FieldInterpreter ForArchive(Xeno.Disc.FieldArchive archive, FieldVariableBank variables, IFieldHost host)
    {
        var flags = new ushort[archive.ObjectsCount];
        // 80071444 -> 8007153c: a sprite row (flags 0x40) starts hidden (+0x58 |= 0x20). Only a drawing opcode (0b, fe 15, 16,
        // fe 21, ...) clears 0x20; the startup's default drawing (800a2f40, bank member 0) leaves it, so an actor whose script
        // draws nothing is never shown.
        for (int index = 0; index < flags.Length; index++) flags[index] = (ushort)((archive.Object(index).Flags & 0x40) != 0 ? archive.Object(index).Flags | 0x20 : archive.Object(index).Flags);
        var interpreter = new FieldInterpreter(new FieldScript(archive.Script), variables, host, flags);
        // 800713a0..800713e0: the field load gives every actor record its object row's flags (+0x58) and rotation
        // (+0x50 / +0x52 / +0x54); 46's talk point and the turn opcodes start from that rotation.
        for (int index = 0; index < flags.Length; index++)
        {
            var row = archive.Object(index); var words = host.Actor(index);
            words.RotationX = (ushort)row.RotationX; words.RotationY = (ushort)row.RotationY; words.RotationZ = (ushort)row.RotationZ;
            // 8007153c..8007157c: a sprite row has no rotation.
            if ((row.Flags & 0x40) != 0) { words.RotationX = 0; words.RotationY = 0; words.RotationZ = 0; }
        }
        Xeno.Disc.FieldModel[]? models = null;
        interpreter.ObjectModel = actor =>
        {
            if ((uint)actor >= (uint)flags.Length) return null;
            var row = archive.Object(actor);
            if (row.Sprite) return null;
            models ??= Xeno.Disc.FieldModelDecoder.DecodeSet(archive.Models);
            if (row.Model >= models.Length) throw new InvalidOperationException($"object {actor} names model {row.Model} of the field's {models.Length}");
            return models[row.Model].Blocks.Length > 0 ? models[row.Model].Blocks[0] : null;
        };
        interpreter.CreateEntities(flags.Length);
        return interpreter;
    }

    /// <summary>
    /// The field load's object loop (8007138c..80071598) hands every object to 80080f44, which creates the script entity of
    /// each one below the script's actor count (800afbfc); its initialiser 80080a74 (<see cref="CreateEntity"/>) sets the
    /// creation words and draws the kernel random (8003fa38 at 80080cb8) once into +0x102. The draws come in object order,
    /// before the startup scripts, and advance the one seed; the scene placed the objects.
    /// </summary>
    public void CreateEntities(int objects)
    {
        for (int actor = 0; actor < Math.Min(objects, Entities.Length); actor++) CreateEntity(actor);
    }

    public FieldScript Script { get; }
    public FieldVariableBank Variables { get; }
    public IFieldHost Host { get; }
    public FieldScriptEntity[] Entities { get; }

    /// <summary>800afd1c: the running actor.</summary>
    public int Actor { get; private set; }
    /// <summary>800b0078: the running actor's script entity.</summary>
    public FieldScriptEntity Entity => Entities[Actor];
    /// <summary>800b00c0: an instruction ended the actor's frame (waits, yields).</summary>
    public bool Yielded;
    /// <summary>800affec: the running slot ended (00, 0d with an empty stack). While clear, a run is not limited by its
    /// budget and ignores yields: startup scripts run until they end.</summary>
    public bool SlotEnded;
    /// <summary>800afc7c: the run's instruction budget.</summary>
    public int Budget;
    /// <summary>800afc74: drawings set up since field start cleared it for this actor's entry 0 (800a2f10); 80076ac0
    /// counts each one at its end (80077164..80077174), and 800a2f40 gives an actor whose entry 0 made none the default
    /// drawing (field bank member 0).</summary>
    public int DrawingsMade;

    /// <summary>80076ac0 for a drawing from the field's sprite banks (or a Gear-graphics member): the host draws it and
    /// 800afc74 counts it.</summary>
    private void DrawSprite(int actor, in FieldSpriteSetup setup) { Host.ActorSprite(actor, setup); DrawingsMade++; }
    /// <summary>80076ac0 from party slot <paramref name="slot"/>'s bank (8005a414 + 4*slot); counted in 800afc74.</summary>
    private void DrawPartySprite(int actor, int character, int slot, int clutBank = 1) { Host.PartyMemberSprite(actor, character, slot, clutBank); DrawingsMade++; }
    /// <summary>80076ac0(actor, 0, [8005a414], 1, 0, 0, 1), the absent member's drawing; counted in 800afc74.</summary>
    private void DrawAbsent(int actor) { Host.AbsentPartyMember(actor); DrawingsMade++; }
    /// <summary>800c4268: dialogue windows opened (or attempted past the gates) this frame; 8009c5a8 opens one per frame.</summary>
    public int DialoguesOpened;
    /// <summary>Instructions executed since the interpreter was created (diagnostics).</summary>
    public long Executed { get; private set; }

    public ReadOnlySpan<byte> Code => Script.Code.Span;

    // ---- handler registry ----------------------------------------------------------------------------------------

    /// <summary>Registers the one handler of an opcode (0x00..0xff, or 0x100|x for fe x).</summary>
    public void Register(int code, Action<FieldInterpreter> handler)
    {
        if ((uint)code >= 0x200) throw new ArgumentOutOfRangeException(nameof(code));
        if (_handlers[code] is not null) throw new InvalidOperationException($"Opcode {Name(code)} already has a handler.");
        _handlers[code] = handler;
    }

    public bool IsImplemented(int code) => (uint)code < 0x200 && _handlers[code] is not null;

    /// <summary>The codes the interpreter implements (a fresh interpreter registers every handler).</summary>
    public static Func<int, bool> ImplementedSet()
    {
        var probe = new FieldInterpreter(new FieldScript(new byte[FieldScript.EntryTable]), new FieldVariableBank(new ScriptVariables(0, 0x400), new ScriptVariables(0x400, 0x400)), new UnboundFieldHost());
        return probe.IsImplemented;
    }

    private static string Name(int code) => code >= 0x100 ? $"fe{code & 0xff:x2}" : $"{code:x2}";

    // ---- execution ------------------------------------------------------------------------------------------------

    /// <summary>One instruction at the entity's PC (800a1f38..800a1f70: dispatch through 800ae2a0; fe through 800ae6a0).</summary>
    public void Step()
    {
        var code = Code;
        int pc = Entity.Pc;
        var info = FieldOpcodes.At(code, pc);
        var handler = _handlers[info.Code];
        if (handler is null)
        {
            int length = info.Flow == OpcodeFlow.Unknown ? 0 : info.Length;
            string bytes = FieldOpcodes.Bytes(code, pc, length > 0 ? length : 12);
            throw new FieldScriptException($"opcode not implemented (actor {Actor}, slot {Entity.CurrentSlot}, retail handler {info.Handler:x8})", pc, info.Code, bytes);
        }
        handler(this);
        Executed++;
    }

    /// <summary>
    /// 800a1ec8(n): runs the current actor until the budget is spent, a yield after an ended slot, a suspension, or 0x401
    /// instructions (<see cref="RunawayLimit"/>).
    /// While <see cref="SlotEnded"/> is clear the budget is lifted to 0xffff after every instruction (800a1f8c).
    /// </summary>
    public void Run(int budget)
    {
        Yielded = false;
        Budget = budget;
        if (budget <= 0) return;
        for (int count = 0; ; )
        {
            if (count >= RunawayLimit) { Runaways++; LastRunaway = (Actor, Entity.Pc); return; }   // 800a1ef8..800a1f30
            Step();
            if (!SlotEnded) Budget = Unlimited;
            if (Suspended) return;
            if (Yielded && SlotEnded) return;
            count++;
            if (count >= Budget) return;
        }
    }

    /// <summary>Selects the running actor (the globals 800afd1c / 800b0078 / 800b06b8).</summary>
    public void Select(int actor)
    {
        if ((uint)actor >= (uint)Entities.Length) throw new ArgumentOutOfRangeException(nameof(actor), $"Actor {actor} of {Entities.Length}.");
        Actor = actor;
    }

    /// <summary>
    /// Field start (800a2e00..800a2fa4): every actor's PC at entry 2 (an empty one, first byte 00, sets +4 bit
    /// 0x4000000), then at entry 0; then each actor's entry-0 script runs synchronously (budget 0xffff with the
    /// slot-ended flag clear) until it ends. An actor whose script did not set up graphics gets the default ones.
    /// </summary>
    public void Start()
    {
        for (int actor = 0; actor < Entities.Length; actor++)
        {
            Select(actor);
            int entry = Script.Entry(actor, 2);
            Entity.Pc = (ushort)entry;
            if (entry < Code.Length && Code[entry] == 0) Entity.Flags4 |= 0x4000000;
            Entity.Pc = (ushort)Script.Entry(actor, 0);
        }
        for (int actor = 0; actor < Entities.Length; actor++)
        {
            Select(actor);
            DrawingsMade = 0;                                                         // 800a2f10
            SlotEnded = false;
            Run(Unlimited);
            if (DrawingsMade == 0)                                                    // 800a2f40
            {
                var setup = new FieldSpriteSetup(0, 0, 0, 0, 0x80, 0);
                DrawSprite(actor, setup); Host.Actor(actor).Drawing = setup; Host.Actor(actor).DrawnAsMember = false; // 800a2f68
                Entity.Flags4 |= 0x800;
            }
        }
        Started = true;
        // 800a24c4: with the rigs loaded, each slot starts its animation 800b21e4[slot] (801e8330(slot, 0, animation)).
        for (int slot = 0; slot < Rigs.Count; slot++) Host.StartRigAnimation(slot, Rigs.Animation[slot]);
    }

    /// <summary>800adb1c, the one meaning of the word: scripts run in the frame loop. Field init clears it around the
    /// startup run (80071764 / 80071780 about 800a28d4) and 800a22ac around its synchronous rerun (800a23e4 / 800a2424);
    /// nothing else writes it. Readers: the scheduler's suspension (800a1f98, 800a20d8), 5f and the +0x108 writers
    /// (8009a908..8009b908: written only during a synchronous run), the music opcodes 72 / 75 (8008f7d4) and fe 3c
    /// (8008b184: rig programs start only in the frame loop). Tests set it to the state they model.</summary>
    public bool Started { get; set; }

    /// <summary>800a1f98 / 800a20d8: in the frame loop (<see cref="Started"/>) a clear 800adbe0, 800adbe4 or 800adbec
    /// (a battle launch, 56, a field change) stops the frame's scripts before the next actor and a running script after
    /// its instruction.</summary>
    public bool Suspended => Started && (Host.Control.Prepared == 0 || Host.Control.Ready == 0 || Host.Control.Exit == 0);

    /// <summary>
    /// One frame of scripts (800a2030): each scheduled actor runs its slot with the lowest priority value (ties go to
    /// the later slot); an actor with no slot starts entry 1 at priority 7 in slot 0; at most 8 instructions.
    /// </summary>
    public void Frame()
    {
        Yielded = false;
        Host.PlayerControlTicked = false; // 800a2070
        DialoguesOpened = 0; // 800a2078
        int actors = Host.FirstActorOnly ? Math.Min(1, Entities.Length) : Entities.Length;
        for (int actor = 0; actor < actors; actor++)
        {
            var entity = Entities[actor];
            if ((entity.ObjectFlags & 0xf00) == 0 || (entity.Flags4 & 0x100000) != 0) continue; // 800a20a4, 800a20c8
            if (Suspended) return;
            entity.Flags0 &= ~0x1000000u;
            Select(actor);
            if (Host.PartyActorsSuspended)
            {
                bool party = false;
                for (int slot = 0; slot < 3; slot++)
                {
                    int mapped = Host.PartyActor(slot);
                    if (mapped == 0xff) continue;
                    if (mapped == actor) { party = true; break; }
                }
                if (party) continue;
            }
            int best = FieldScriptSlot.Free;
            for (int slot = 0; slot < FieldScriptEntity.SlotCount; slot++)
            {
                int priority = entity.Slots[slot].Priority;
                if (best < priority) continue;
                best = priority;
                entity.CurrentSlot = (byte)slot;
            }
            if (best == FieldScriptSlot.Free)
            {
                var first = entity.Slots[0];
                first.Pc = (ushort)Script.Entry(actor, 1);
                entity.CurrentSlot = 0;
                first.Flags = (first.Flags & 0xffc3ffff) | 0x1c0000;
            }
            entity.Pc = entity.Current.Pc;
            SlotEnded = true;
            if ((entity.Flags0 & 1) == 0) Run(FrameInstructions);
            entity.Current.Pc = entity.Pc;
        }
    }

    // ---- shared operand decoding (used by every handler) ----------------------------------------------------------

    public int U8(int offset) => Code[Entity.Pc + offset];
    /// <summary>800acdb8: u16 at PC+offset.</summary>
    public int U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Code[(Entity.Pc + offset)..]);
    /// <summary>800acd7c: s16 at PC+offset.</summary>
    public int S16(int offset) => BinaryPrimitives.ReadInt16LittleEndian(Code[(Entity.Pc + offset)..]);

    /// <summary>800a3018: reads variable byte offset <paramref name="variable"/>, unsigned when the script's bitmap says so.</summary>
    public int Get(int variable)
    {
        bool unsigned = Script.IsUnsigned(variable);
        if ((uint)variable >= FieldVariableBank.Length && Host.ReadOutsideVariables(variable, unsigned, out int value)) return value;
        return Variables.Read(variable, unsigned);
    }
    /// <summary>800a3074: stores the low 16 bits.</summary>
    /// <summary>Diagnostic (route lane only): sees each script store as (actor, pc, variable, value).</summary>
    public static Action<int, int, int, int>? StoreWatch;
    public void Set(int variable, int value)
    {
        StoreWatch?.Invoke(Actor, Entity.Pc, variable, value);
        if ((uint)variable >= FieldVariableBank.Length && Host.WriteOutsideVariables(variable, value)) return;
        Variables.Write(variable, value);
    }

    /// <summary>800acdec: u16 at PC+offset; bit 15 set = the literal value &amp; 0x7fff, otherwise a variable reference.</summary>
    public int ImmediateOrVariable(int offset)
    {
        int word = U16(offset);
        return (word & 0x8000) != 0 ? word & 0x7fff : Get(word);
    }

    /// <summary>
    /// 8009cf78/8009cfbc/8009d000/8009d044/...: operand at PC+offset is a signed literal when <paramref name="mask"/> is
    /// set in the flags byte <paramref name="flags"/>, otherwise a variable reference.
    /// </summary>
    public int Operand(int offset, int flags, int mask) => (flags & mask) != 0 ? S16(offset) : Get(U16(offset));

    /// <summary>8009cdb4: actor operand byte; 0xff/0xfe/0xfd = party slot 0/1/2, 0xfb = the running actor.</summary>
    public int ActorOperand(int offset)
    {
        int value = U8(offset);
        return value switch
        {
            0xff => Host.PartyActor(0),
            0xfe => Host.PartyActor(1),
            0xfd => Host.PartyActor(2),
            0xfb => Actor,
            _ => value,
        };
    }

    /// <summary>8009cd7c: <see cref="ActorOperand"/>, with 0xff (an empty party slot, or none) read as the actor of
    /// party slot 0 (8005a444).</summary>
    public int ActorOperandOrLeader(int offset)
    {
        int actor = ActorOperand(offset);
        return actor == 0xff ? Host.PartyActor(0) : actor;
    }

    public void Advance(int length) => Entity.Pc = (ushort)(Entity.Pc + length);
    public void JumpTo(int pc) => Entity.Pc = (ushort)pc;

    /// <summary>The running slot ends (00 at 800a1b70): priority free, no script, the run stops at the next yield check.</summary>
    public void EndSlot()
    {
        var slot = Entity.Current;
        slot.Flags |= 0x3c0000;
        slot.Script = 0xff;
        SlotEnded = true;
        Yielded = true;
    }

    public FieldScriptException Error(string message) => new(message + $" (actor {Actor})", Entity.Pc, FieldOpcodes.At(Code, Entity.Pc).Code, FieldOpcodes.Bytes(Code, Entity.Pc, 8));
}
