// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battle;

/// <summary>The one handler of every battle event opcode. Each returns the instruction length when the instruction
/// completes, or 0 to run it again in the actor's next slice (as the retail handler returns to 801e9314).</summary>
public sealed partial class BattleEventInterpreter
{
    private static readonly Func<BattleEventInterpreter, int>?[] Handlers = Build();

    public static bool IsImplemented(int code) => (uint)code < (uint)Handlers.Length && Handlers[code] is not null;

    /// <summary>The battle state OP4B writes (participant entity +0x36); set by the battle that owns the event.</summary>
    public Xeno.Combat.BattleState? Battle { get; init; }

    private static Func<BattleEventInterpreter, int>?[] Build()
    {
        var table = new Func<BattleEventInterpreter, int>?[BattleEventOpcodes.Count];
        void On(int code, Func<BattleEventInterpreter, int> handler)
        {
            if (table[code] is not null) throw new InvalidOperationException($"Battle event opcode {code:x2} already has a handler.");
            table[code] = handler;
        }

        // ---- routine flow --------------------------------------------------------------------------------------
        // 801e5c1c: the running slot ends (+0x18/+0x10 = ff, cursor ffff); slot 0 restarts at entry 1 with priority 7
        // and routine 1, current slot 0, +0x23 = ff. The thunk ends the actor's slice. Returns 0.
        On(0x00, static ev =>
        {
            var self = ev.Self; int slot = self.Current;
            self.Routine[slot] = 0xff; self.Priority[slot] = 0xff; self.Pc[slot] = 0xffff;
            self.Routine[0] = 1; self.Current = 0; self.Priority[0] = 7; self.Requested = 0xff;
            self.Pc[0] = (ushort)ev.Program.Entry(ev.Actor, 1);
            return 0;
        });
        // 801e5ce4: cursor = u16 at +1.
        On(0x01, static ev => { ev.Self.Pc[ev.Self.Current] = (ushort)ev.Word(1); return 0; });
        // 801e5d24: two operands (mode 0 with the flags byte +5), 801e58ec(a, b, flags & f): true -> 8, else cursor = u16 at +6.
        On(0x02, static ev =>
        {
            ev.Decode(2, ev.Byte(5), false);
            if (Compare(ev.Operand(0), ev.Operand(1), ev.Byte(5))) return 8;
            ev.Self.Pc[ev.Self.Current] = (ushort)ev.Word(6);
            return 0;
        });
        // 801e5dcc: requests routine (byte +2 & 1f) of actor (byte +1) in its first free slot 1..7 (801e57c4) with
        // priority (byte +2 >> 5); no free slot -> 0 (retry).
        On(0x03, static ev => ev.Request());
        // 801e5f8c: as 03, then waits until no slot of the actor runs that routine and its current routine differs.
        On(0x05, static ev =>
        {
            int target = ev.Byte(1), entry = ev.Byte(2) & 0x1f;
            var self = ev.Self;
            if (self.Requested != entry) { ev.Request(); return 0; }
            var other = ev.TargetActor(target);
            for (int slot = 0; slot < 8; slot++) if (other.Routine[slot] == self.Requested) return 0;
            if (self.Requested == other.CurrentRoutine) return 0;
            self.Requested = 0xff;
            return 3;
        });
        // ---- variables ---------------------------------------------------------------------------------------------
        // 801e6084: two operands (mode 0, flags +5); variable (u16 +1) = the second.
        On(0x06, static ev => { ev.Decode(2, ev.Byte(5), false); ev.Variable(ev.Word(1)) = (short)ev.Operand(1); return 6; });
        // 801e6304 / 801e633c: variable += 1 / -= 1.
        On(0x0d, static ev => { ev.Variable(ev.Word(1))++; return 3; });
        On(0x0e, static ev => { ev.Variable(ev.Word(1))--; return 3; });

        // ---- dialogue ----------------------------------------------------------------------------------------------
        // 801e71d4: 801e6ce8(message u16 +1, portrait +0x24, flags +3) -> 4 once the window closed, else 0. The routine
        // reads the style [800d3278]+0x7f6 (BattleCinematicState.Dialogue) and, closing, copies the defaults back (801e7160).
        On(0x18, static ev => ev.Host.Dialogue(ev.Actor, ev.Word(1), ev.Self.Portrait, ev.Byte(3)) ? 4 : 0);
        // 801e7230: 801e6ce8(message u16 +2, portrait byte +1, flags +4) -> 5 once the window closed, else 0 (Perfect
        // Works Build's event 27 is the first program to reach it).
        On(0x19, static ev => ev.Host.Dialogue(ev.Actor, ev.Word(2), ev.Byte(1), ev.Byte(4)) ? 5 : 0);
        // 801e7278: five operands (mode 1); x, y, width, height = the operand (unsigned halfword) or, when zero, the
        // default (801e9c10); flags = the fifth.
        On(0x1a, static ev =>
        {
            ev.Decode(5);
            double Pick(int index, double fallback) => ev.Operands[index] != 0 ? ev.OperandU16(index) : fallback;
            var defaults = DialogueDefaults;
            ev.State.Dialogue = new() { X = Pick(0, defaults.X), Y = Pick(1, defaults.Y), Width = Pick(2, defaults.Width), Height = Pick(3, defaults.Height), Flags = (uint)ev.OperandU16(4) };
            return 11;
        });
        // 801e7314: portrait (+0x24) = byte +1; f3 and above name a party position (800d2c31 + code = 800d2d24[code - f3]).
        On(0x1b, static ev =>
        {
            int code = ev.Byte(1);
            ev.Self.Portrait = (byte)(code >= 0xf3 ? ev.PartyCharacter(code - 0xf3) : code);
            return 2;
        });

        // ---- screen, camera, sound ---------------------------------------------------------------------------------
        // 801e7358 / 801e736c: 800c3e4c = 2 / 1 (battle camera mode).
        On(0x1c, static ev => { ev.State.CameraMode = 2; return 1; });
        On(0x1d, static ev => { ev.State.CameraMode = 1; return 1; });
        // 801e7380 / 801e73d4: 800b39c0(frames, 2, ff ff ff) darkens to black; (frames, 2, 0 0 0) releases.
        On(0x1e, static ev => { ev.Decode(1); ev.Host.Fader(ev.OperandU16(0), 2, 0xff, 0xff, 0xff); return 3; });
        On(0x1f, static ev => { ev.Decode(1); ev.Host.Fader(ev.OperandU16(0), 2, 0, 0, 0); return 3; });
        // 801e786c: 800b39c0(byte +5, byte +1, +2, +3, +4).
        On(0x28, static ev => { ev.Host.Fader(ev.Byte(5), ev.Byte(1), ev.Byte(2), ev.Byte(3), ev.Byte(4)); return 6; });
        // 801e78a8: 800b3658(&{x, y, z}, ticks).
        On(0x29, static ev => { ev.Decode(4); ev.Host.SceneShake(ev.Operand(0), ev.Operand(1), ev.Operand(2), ev.OperandU16(3)); return 9; });
        // 801e7ea4: +0x81e = volume byte; 801e7de4(volume, ticks).
        On(0x2f, static ev => { ev.Decode(2); ev.MusicVolume = (byte)ev.OperandU8(0); ev.Host.MusicFade(ev.OperandU16(0), ev.OperandU16(1)); return 5; });
        // 801e7f70: 80039f18(bank << 16 | sound, volume, pan); the fourth operand zero = the event bank.
        On(0x31, static ev => { ev.Decode(4); ev.Host.Sound(ev.Operand(3) != 0, ev.OperandU16(0), ev.Operand(1), ev.Operand(2)); return 9; });
        // 801e7ff4: 8003a2e4(bank << 16 | sound, volume); the third operand zero = the event bank.
        On(0x41, static ev => { ev.Decode(3); ev.Host.SoundVolume(ev.Operand(2) != 0, ev.OperandU16(0), ev.OperandU16(1)); return 7; });
        // 801e8750: 800b838c(set, clip).
        On(0x48, static ev => { ev.Decode(2); ev.Host.Voice(ev.OperandU16(0), ev.OperandU16(1)); return 5; });
        // 801e9b2c after the choreography removal of 36.
        On(0x40, static ev => { ev.RemoveChoreography(); ev.Host.ResetCamera(); return 3; });

        // ---- the battle and the field ------------------------------------------------------------------------------
        // 801e746c: 800c3d44 = 1 and the halt byte +0x800 = 1; the routine continues.
        On(0x20, static ev => { ev.State.Halt(); return 1; });
        // 801e748c: 800d2d50 = 1 (800715a0 selects no party end animations; no outcome or reward write).
        On(0x21, static ev => { ev.State.SkipEndAnimations = true; return 1; });
        // 801e74a0: +0x801 = 2: this pass ends the call.
        On(0x22, static ev => { ev.ReturnCounter = 2; return 1; });
        // 801e74b8: 800d2fc4 = 1, the halt byte and the battle end byte 800c48ea = 1.
        On(0x37, static ev => { ev.State.RequestEnd(); return 1; });
        // 801e775c: 800c3d5c = 1 (a defeat returns 3 to the field).
        On(0x25, static ev => { ev.State.ScriptedDefeat = true; return 1; });
        // 801e7700: 8005947c = formation + 1 (zero: none) and 8005954c = entry mode, also when the formation byte is ff
        // (nothing queued): the entry mode write is unconditional.
        On(0x24, static ev =>
        {
            ev.Decode(2);
            int queued = (ev.OperandU8(0) + 1) & 0xff;
            try
            {
                ev.State.SelectedEntry = BattleEntryRegisters.Mode(ev.OperandU8(1));
                ev.State.Chain = queued == 0 ? null : ChainedBattle.Queue(queued - 1, ev.OperandU8(1));
            }
            catch (ArgumentException error) { throw ev.Error("chained formation or entry mode outside the owner's domain: " + error.Message); }
            return 5;
        });
        // 801e7770: 8006f94e/50/52/54 = field, yaw, entry, mode; 8001ac94.
        On(0x26, static ev =>
        {
            ev.Decode(4);
            int field = ev.OperandU16(0), yaw = ev.OperandU16(1), entry = ev.OperandU16(2), mode = ev.OperandU16(3);
            ev.State.ReturnDestination = new FieldDestination(field, entry, mode, WorldMap: (field & 0x4000) != 0 ? new WorldMapArrival(yaw, mode) : null);
            ev.Host.ReturnDestination(field, yaw, entry, mode);
            return 9;
        });
        // 801e77e4: the movie request bytes and frame count.
        On(0x27, static ev => { ev.Decode(4); ev.Host.Movie(ev.OperandU8(0) | 0x80, ev.OperandU8(1), ev.OperandU8(2), ev.OperandU16(3)); return 9; });
        // 801e7424: 8005942c = the operand's low byte (the field return presentation).
        On(0x49, static ev => { ev.Decode(1); ev.State.FieldReturn = (BattleReturnMode)ev.OperandU8(0); return 3; });
        // 801e80f0: party slot 0 boards its Gear.
        // The routine steps battle frames itself until the boarding's drawing is over (800baf48): the interpreter holds.
        On(0x39, static ev =>
        {
            bool boarded;
            try { boarded = ev.Host.Mount(); } catch (InvalidOperationException refused) { throw ev.Error(refused.Message); }
            if (boarded) return 1;
            ev.Holding = true; return 0;
        });
        // 801e86d0 / 801e86f4: party status window open / close.
        On(0x42, static ev => { ev.Host.PartyStatus(true); return 1; });
        On(0x43, static ev => { ev.Host.PartyStatus(false); return 1; });
        // 801e8718: every slot's 800d3368 record +0x35 = 0.
        On(0x44, static ev => { ev.Host.ClearSpriteHighlights(); return 1; });
        // 801e7660: 8009c0e0(0).
        On(0x4a, static ev => { ev.Host.BattleRoutine9c0e0(); return 1; });
        // 801e7684: the participant's entity +0x36 |= 1.
        On(0x4b, static ev =>
        {
            ev.Decode(1);
            int slot = ev.Participant(ev.Operand(0));
            var battle = ev.Battle ?? throw ev.Error("OP4B needs the encounter's entity records");
            if (slot >= Xeno.Combat.BattleState.SlotCount || !battle[slot].Filled) throw ev.Error($"OP4B names slot {slot}, which holds no combatant");
            battle[slot].Character.Status36 |= 1;
            return 3;
        });

        // ---- Gears and choreography --------------------------------------------------------------------------------
        // 801e74e0: Gear action of actor state (code - f3): idle -> start (800aa384(gear, mask(target + d), action)),
        // phase 2, 0; finished (1) -> 800b8d04 + 800bfba0, phase 0, 7; running -> 0.
        On(0x23, static ev =>
        {
            ev.Decode(3);
            int gear = (ev.OperandU16(0) - 0xf3) & 0xffff;
            var state = ev.TargetActor(gear);
            switch (state.GearPhase)
            {
                case 0:
                    state.GearPhase = 2;
                    ev.Host.GearAction(gear, Mask(ev.OperandU8(1) + 0xd), ev.OperandU16(2));
                    return 0;
                case 1:
                    ev.Host.GearActionRetire(); state.GearPhase = 0;
                    return 7;
                default: return 0;
            }
        });
        // 801e75f0: 800aa320(code - f3, mask(target + d), animation).
        On(0x38, static ev => { ev.Decode(3); ev.Host.GearAnimation((ev.OperandU16(0) - 0xf3) & 0xffff, Mask(ev.OperandU8(1) + 0xd), ev.OperandU16(2)); return 7; });
        // 801e7914: binds choreography asset (second operand) to participant state (code + d) unless one is bound.
        On(0x35, static ev =>
        {
            ev.Decode(2);
            int index = (ev.OperandU8(0) + 0xd) & 0xff; var state = ev.TargetActor(index);
            if (state.ChoreographyBound) return 5;
            (state.ChoreographyResource, state.ChoreographyHandle) = ev.Host.BindChoreography(index, ev.OperandU16(1));
            state.ChoreographyBound = true;
            return 5;
        });
        // 801e79e0: 801e9958(handle, clip) when the participant has a bound choreography.
        On(0x2a, static ev =>
        {
            ev.Decode(2);
            var state = ev.TargetActor((ev.OperandU8(0) + 0xd) & 0xff);
            if (state.ChoreographyBound) ev.Host.Choreography(state.ChoreographyHandle, ev.OperandU16(1));
            return 5;
        });
        // 801e7b08 -> 801e7a5c: removes the participant's bound choreography.
        On(0x36, static ev => { ev.RemoveChoreography(); return 3; });

        // ---- waits ---------------------------------------------------------------------------------------------
        // 801e7b58: first execution arms the actor's counter (+0x26 = operand * 2, +0x28 = 1); 3 once it reached 0.
        On(0x2b, static ev =>
        {
            var self = ev.Self;
            if (!self.Waiting) { ev.Decode(1); self.Waiting = true; self.WaitTicks = (short)(ev.Operand(0) * 2); }
            if (self.WaitTicks != 0) return 0;
            self.Waiting = false;
            return 3;
        });

        // ---- sprites -------------------------------------------------------------------------------------------
        // 801e818c: 801e9430(participant, signed animation).
        On(0x3a, static ev => { ev.Decode(2); ev.Host.SpriteAnimation(ev.Participant(ev.Operand(0)), ev.Operand(1)); return 5; });
        // 801e81ec / 801e823c: 801e950c / 801e9550(participant).
        On(0x3b, static ev => { ev.Decode(1); ev.Host.SpriteAnimationRestart(ev.Participant(ev.Operand(0))); return 3; });
        On(0x3c, static ev => { ev.Decode(1); ev.Host.SpritePlaybackReset(ev.Participant(ev.Operand(0))); return 3; });
        // 801e82dc (3e, turn) / 801e83c0 (3f): start once (busy, started), then 9 when the sprite callback cleared busy.
        On(0x3e, static ev => ev.Travel(turn: true));
        On(0x3f, static ev => ev.Travel(turn: false));
        // 801e84a4: every execution clears the damage records (80085388, [800c3eac]+2da = 0) and stores the damage
        // type; the first starts the attack; 9 once the attacker's animation ended.
        On(0x45, static ev =>
        {
            ev.Decode(4);
            int attacker = ev.Sprite(ev.Operand(0)), target = ev.Participant(ev.Operand(1));
            ev.Host.PrepareScriptedDamage(target, ev.OperandU8(3));
            if (!ev.Started[attacker])
            {
                ev.Busy[attacker] = true; ev.Started[attacker] = true;
                ev.Host.SpriteAttack(attacker, target, ev.Operand(2));
                return 0;
            }
            if (ev.Busy[attacker]) return 0;
            ev.Started[attacker] = false;
            return 9;
        });
        // 801e8600: 80085388, then 801e9700(caster, ability) and 801e9760(caster, target).
        On(0x46, static ev =>
        {
            ev.Decode(3);
            int caster = ev.Participant(ev.Operand(0)), target = ev.Participant(ev.Operand(1));
            ev.Host.AbilityCast(caster, target, ev.OperandU16(2));
            return 7;
        });
        return table;
    }

    /// <summary>80089c08: the slot's bit.</summary>
    private static int Mask(int slot) => (slot & 0xff) < 16 ? 1 << (slot & 0xff) : 0;

    private BattleEventActor TargetActor(int index)
    {
        if ((uint)index >= (uint)Actors.Length) throw Error($"actor state {index} is outside the event's actor states");
        return Actors[index];
    }

    /// <summary>801e5dcc: the request shared by 03 and 05.</summary>
    private int Request()
    {
        int target = Byte(1), packed = Byte(2), entry = packed & 0x1f;
        var other = TargetActor(target);
        int free = 1;
        while (free < 8 && other.Priority[free] != 0xff) free++;
        if (free == 8) return 0;
        Self.Requested = (byte)entry;
        other.Priority[free] = (byte)(packed >> 5);
        other.Pc[free] = (ushort)Program.Entry(target, entry);
        other.Routine[free] = (byte)entry;
        return 3;
    }

    /// <summary>801e7a5c: 801e9ad4(handle) and 800320e8(resource) for the participant (code + d), unbound.</summary>
    private void RemoveChoreography()
    {
        Decode(1);
        var state = TargetActor((OperandU8(0) + 0xd) & 0xff);
        if (!state.ChoreographyBound) return;
        Host.RemoveChoreography(state.ChoreographyHandle, state.ChoreographyResource);
        state.ChoreographyBound = false;
    }

    /// <summary>A participant whose sprite instruction keeps busy/started bytes (sixteen of each).</summary>
    private int Sprite(int code)
    {
        int participant = Participant(code);
        if (participant >= Participants) throw Error($"participant {participant} is past the sixteen sprite wait bytes");
        return participant;
    }

    private int Travel(bool turn)
    {
        Decode(4);
        int participant = Sprite(Operand(0));
        if (!Started[participant])
        {
            Busy[participant] = true; Started[participant] = true;
            Host.SpriteTravel(participant, Operand(1), Operand(2), Operand(3), turn);
            return 0;
        }
        if (Busy[participant]) return 0;
        Started[participant] = false;
        return 9;
    }
}
