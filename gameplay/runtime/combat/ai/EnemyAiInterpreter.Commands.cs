// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Combat;

/// <summary>The one handler of every enemy AI command and clause. Each cites the function its dispatch-table thunk
/// calls (see <see cref="EnemyAiOpcodes"/>); operands are the instruction bytes a, b, c.</summary>
public sealed partial class EnemyAiInterpreter
{
    private static readonly Action<EnemyAiInterpreter>?[] CommandHandlers = BuildCommands();
    private static readonly Func<EnemyAiInterpreter, bool>?[] ClauseHandlers = BuildClauses();

    /// <summary>The opcodes with a handler (commands and clauses).</summary>
    public static bool IsImplemented(int code) =>
        code is EnemyAiOpcodes.End or EnemyAiOpcodes.EndAlternate || code == 0x99 ||
        (code < 0x80 ? (uint)code < (uint)CommandHandlers.Length && CommandHandlers[code] is not null : code - 0x80 < ClauseHandlers.Length && ClauseHandlers[code - 0x80] is not null);

    private static Action<EnemyAiInterpreter>?[] BuildCommands()
    {
        var table = new Action<EnemyAiInterpreter>?[0x75];
        void On(int code, Action<EnemyAiInterpreter> handler)
        {
            if (table[code] is not null) throw new InvalidOperationException($"Enemy AI command {code:x2} already has a handler.");
            table[code] = handler;
        }
        // 8007a828: context[cursor*8 + a] = b; a type byte (a == 0) closes the row and advances the cursor. The bug-fix
        // program also stores operand c into 800c2048 (8007a854: lbu 3(a2)); the rebalanced one stores the byte after the
        // instruction (lbu 4(a2), the next instruction's code).
        On(0x01, static ai =>
        {
            ai.SetRowContext(ai.A, ai.B);
            if (ai.Battle.Program.AiCameraSkipOperand != 0) ai.Battle.CameraSkip = ai.Byte(ai.Battle.Program.AiCameraSkipOperand);
            if (ai.A == 0) ai.Cursor++;
        });
        // 8007a874: context[cursor*8 + a] = byte[b].
        On(0x02, static ai => ai.SetRowContext(ai.A, ai.Bytes(ai.B)));
        // 8007a900: byte[a] = b.
        On(0x04, static ai => ai.Bytes(ai.A) = (byte)ai.B);
        // 8007a92c: word[a] = b | c << 8.
        On(0x05, static ai => ai.Words(ai.A) = (ushort)ai.Literal);
        // 8007a968: cell[a] = (b | c << 8) << 4 (28.4 fixed point).
        On(0x06, static ai => ai.Cells(ai.A) = ai.Literal << 4);
        // 8007a9a8: shared halfword 8005a3a0[a] = b.
        On(0x07, static ai => ai.World.EnemySharedWords[ai.A] = (ushort)ai.B);
        // 8007a9d0: byte[a] += b, saturating at 0xff.
        On(0x08, static ai => { int sum = ai.Bytes(ai.A) + ai.B; ai.Bytes(ai.A) = (byte)(sum < 0x100 ? sum : 0xff); });
        // 8007aa1c: byte[a] -= b, clamped at zero.
        On(0x09, static ai => { int value = ai.Bytes(ai.A) - ai.B; ai.Bytes(ai.A) = (byte)(value < 0 ? 0 : value); });
        // 8007abd8: word[a] += b | c << 8, saturating at 0xffff. 8007ac30: word[a] -= the literal, clamped at zero.
        On(0x10, static ai => { int value = ai.Words(ai.A) + ai.Literal; ai.Words(ai.A) = (ushort)(value > 0xffff ? 0xffff : value); });
        On(0x11, static ai => { int value = ai.Words(ai.A) - ai.Literal; ai.Words(ai.A) = (ushort)(value < 0 ? 0 : value); });
        // 8007aaf4: byte[a] = byte[a] % b (divu: a zero divisor leaves HI = the dividend).
        On(0x0c, static ai => { int value = ai.Bytes(ai.A), divisor = ai.B; ai.Bytes(ai.A) = (byte)(divisor == 0 ? value : value % divisor); });
        // 8007b310: word[c] = word[a] | word[b].
        On(0x26, static ai => ai.Words(ai.C) = (ushort)(ai.Words(ai.A) | ai.Words(ai.B)));
        // 8007b3b0 -> 80079ed8(self, a, b, store): byte property a of the acting enemy's own record = b.
        On(0x28, static ai => EntityRecordFields.WriteByte(ai.Self.Character, EntityRecordFields.ByteOffset(ai.A), ai.B));
        // 8007b3e4 -> 8007a280(self, a, b | c << 8, store): word property a of the acting enemy = the literal.
        On(0x29, static ai => EntityRecordFields.WriteWord(ai.Self.Character, EntityRecordFields.WordOffset(ai.A), ai.Literal));
        // 8007b424: byte[a] = byte property b of the first combatant in word[c] (80079e7c; 80079ed8 read).
        On(0x2a, static ai => ai.Bytes(ai.A) = (byte)ai.ReadByteProperty(FirstMasked(ai.Words(ai.C)), ai.B));
        // 8007b4b8: byte property b of the first combatant in word[c] = byte[a]; a party combatant instead puts
        // context type 20 in the buffer's first byte (800d2e5c) and advances the cursor.
        On(0x2b, static ai =>
        {
            int target = FirstMasked(ai.Words(ai.C));
            if (target < 3) { ai.SetContext(0, 0x20); ai.Cursor++; return; }
            ai.WriteEntity(target).Invoke(record => EntityRecordFields.WriteByte(record, EntityRecordFields.ByteOffset(ai.B), ai.Bytes(ai.A)));
        });
        // 8007b578: word[a] = word property b of the first combatant in word[c] (8007a280 read).
        On(0x2c, static ai => ai.Words(ai.A) = (ushort)ai.ReadWordProperty(FirstMasked(ai.Words(ai.C)), ai.B));
        // 8007b608: word property b of the first combatant in word[c] = word[a]; a party combatant instead puts
        // context type 20 at 800d2e5c and advances the cursor (as 2b).
        On(0x2d, static ai =>
        {
            int target = FirstMasked(ai.Words(ai.C));
            if (target < 3) { ai.SetContext(0, 0x20); ai.Cursor++; return; }
            ai.WriteEntity(target).Invoke(record => EntityRecordFields.WriteWord(record, EntityRecordFields.WordOffset(ai.B), ai.Words(ai.A)));
        });
        // 8007b6c0: b == 1: cell[a] = the Gear HP word (entity +104) of the first combatant in word[c];
        // b == 2: cell[a] = the word at 8006ef58; any other b: no store.
        On(0x2e, static ai =>
        {
            if (ai.B == 1) { var record = ai.Entity(FirstMasked(ai.Words(ai.C))); ai.Cells(ai.A) = record is null ? 0 : unchecked((int)record.Gear.Hp); }
            // 8006ef58 is 0 in every battle: crt0 (80019524) zeroes 800592b8..8006faec at boot; its only store (8001c3ac,
            // 999999999) runs in 8001c1a8 only with 80059178 set, and the only caller chain (8001c634 -> 8001c748) is entered
            // from the field (80079e98) and the world map (80071914) right after each clears 80059178 (80079e3c / 80071900).
            // Every disc file (raw and LZSS-unpacked) was scanned for stores to it and calls to 8001c634 / 8001c1a8.
            else if (ai.B == 2) ai.Cells(ai.A) = 0;
        });
        // 8007b7b0: a party combatant (first in word[c]) gets context type 20 at 800d2e5c and the cursor advances;
        // an enemy's Gear maximum HP (+108, b == 0) or Gear HP (+104, b != 0) = cell[a].
        On(0x2f, static ai =>
        {
            int target = FirstMasked(ai.Words(ai.C));
            if (target < 3) { ai.SetContext(0, 0x20); ai.Cursor++; return; }
            int value = ai.Cells(ai.A); bool current = ai.B != 0;
            ai.WriteEntity(target).Invoke(record => { if (current) record.Gear.Hp = unchecked((uint)value); else record.Gear.MaxHp = unchecked((uint)value); });
        });
        // 8007b8d4: word[a] = shared halfword 8005a3a0[b]. 8007b914: shared[b] = word[a].
        On(0x30, static ai => ai.Words(ai.A) = ai.World.EnemySharedWords[ai.B]);
        On(0x31, static ai => ai.World.EnemySharedWords[ai.B] = ai.Words(ai.A));
        // 8007bb2c: entity +156 (halfword) = a | b << 8: the gold reward.
        On(0x3a, static ai => ai.Self.GoldReward = (uint)(ai.A | ai.B << 8));
        // 8007bb70: entity +155/+153/+151 = a/b/c: the secondary drop's class, item and chance.
        On(0x3b, static ai => ai.Self.SecondaryDrop = new(ai.A, ai.B, ai.C));
        // 8007bbd8: entity +154/+152/+150 = a/b/c: the primary drop.
        On(0x3c, static ai => ai.Self.PrimaryDrop = new(ai.A, ai.B, ai.C));
        // 8007bc40: context[cursor*8 + a] = b, context[cursor*8 + a + 1] = c.
        On(0x3d, static ai => { ai.SetRowContext(ai.A, ai.B); ai.SetRowContext(ai.A + 1, ai.C); });
        // 8007bc84: byte[a] = 8001bd40(0, b).
        On(0x3e, static ai => { int value = ai.World.RandomRange(0, ai.B); ai.Bytes(ai.A) = (byte)value; });
        // Party target choice (8007bd5c 40, 8007bea8 41 same row, 8007c1a4 43 other row, 8007c9d4 4a mounted):
        // the combat rule draws as retail does and stores the mask in word[a]; b != 0 allows protected targets.
        On(0x40, static ai => ai.ChooseTarget(false, TargetRow.Any));
        On(0x41, static ai => ai.ChooseTarget(false, TargetRow.Same));
        On(0x43, static ai => ai.ChooseTarget(false, TargetRow.Other));
        On(0x4a, static ai => ai.ChooseTarget(true, TargetRow.Any));
        // 8007c040 (42), 8007c33c (44), 8007cb20 (4b): word[a] = 0, then a random enemy 3..10 passing
        // 8007a628(slot, b): 42 on foot in the acting enemy's row, 44 on foot in another row, 4b mounted.
        On(0x42, static ai => ai.ChooseEnemy(static (ai, slot) => !ai.Battle[slot].Mounted && ai.Battle[slot].Row == ai.Self.Row));
        On(0x44, static ai => ai.ChooseEnemy(static (ai, slot) => !ai.Battle[slot].Mounted && ai.Battle[slot].Row != ai.Self.Row));
        On(0x4b, static ai => ai.ChooseEnemy(static (ai, slot) => ai.Battle[slot].Mounted));
        // 8007c678: word[a] = mask of the party slot with the lowest HP (+4c; a later slot wins ties) passing
        // 8007a628(slot, b); slot 0's mask when none passes.
        On(0x47, static ai => ai.Lowest(static record => (uint)record.Hp & 0xffff, mounted: false, first: 0, end: 3));
        // 8007c75c: the same over the enemy slots 3..10 (word[a] = slot 0's mask when none passes).
        On(0x48, static ai => ai.Lowest(static record => (uint)record.Hp & 0xffff, mounted: false, first: 3, end: BattleState.SlotCount));
        // 8007d6a8: the same over mounted party slots by Gear HP (+104, unsigned word).
        On(0x5a, static ai => ai.Lowest(static record => unchecked((uint)record.Gear.Hp), mounted: true, first: 0, end: 3));
        // 8007cea4 (4f, party) / 8007cfb8 (50, enemies): byte[a] = count in the row of the first combatant in word[b].
        On(0x4f, static ai => ai.Execute(new CombatCommand(CombatOperation.CountRow, ai.Self, Variable: ai.A, WordVariable: ai.B, Party: true)));
        On(0x50, static ai => ai.Execute(new CombatCommand(CombatOperation.CountRow, ai.Self, Variable: ai.A, WordVariable: ai.B)));
        // 8007d148: context[cursor*8 + a] = low byte of word[b], context[cursor*8 + a + 1] = high byte.
        On(0x52, static ai => { int word = ai.Words(ai.B); ai.SetRowContext(ai.A, word & 0xff); ai.SetRowContext(ai.A + 1, word >> 8); });
        // 8007d1dc: word[a] = a random visible combatant whose command loadout is b. 8007d344: a reserve enemy.
        On(0x54, static ai => ai.Execute(new CombatCommand(CombatOperation.ChooseMatchingLoadout, ai.Self, Variable: ai.A, Group: ai.B)));
        On(0x56, static ai => ai.Execute(new CombatCommand(CombatOperation.ChooseHiddenEnemy, ai.Self, Variable: ai.A, AllowProtected: ai.B != 0)));
        // 8007d5b0 (58): byte[a] = party slots 0..2 whose entity +7c has no c000 bit (no filled or placement test).
        // 8007d610 (59): enemies 3..10 that are filled, placed (byte 800c3eb7 zero) and without c000.
        On(0x58, static ai => { int count = 0; for (int slot = 0; slot < 3; slot++) if ((ai.Status7c(slot) & 0xc000) == 0) count++; ai.Bytes(ai.A) = (byte)count; });
        On(0x59, static ai => { int count = 0; for (int slot = 3; slot < BattleState.SlotCount; slot++) if (ai.Standing(slot)) count++; ai.Bytes(ai.A) = (byte)count; });
        // Table entry 8006fc3c + 61*4 is the dispatcher's common exit: no handler runs. The reaction runner alone
        // tests the opcode first (80079bb0, see Run).
        On(0x62, static _ => { });
        // 8007e154: the placement byte 800c3eb7 = a; without bit 80 the enemy leaves its formation row (800883ac).
        On(0x63, static ai => ai.Execute(new CombatCommand(CombatOperation.SetHidden, ai.Self, Group: ai.A)));
        // 8007e1d0: word[a] = the acting enemy's mask.
        On(0x64, static ai => ai.Words(ai.A) = (ushort)Mask(ai.Slot));
        // 8007e234 (65, party) / 8007e334 (66, enemies): word[a] = mask of the standing combatants
        // (filled, placed, +7c without c000); b == 1 only mounted ones, b == 2 only those on foot.
        On(0x65, static ai => ai.StandingMask(0, 3));
        On(0x66, static ai => ai.StandingMask(3, BattleState.SlotCount));
        // 8007e438: word[a] = the party slots in the row of the first combatant in word[b].
        On(0x67, static ai => ai.Execute(new CombatCommand(CombatOperation.SelectPartyRow, ai.Self, Variable: ai.A, WordVariable: ai.B)));
        // 8007e674: the acting enemy's pending damage packet: amount 0 (800d2c54 + slot*4), type 4 (800d2c88 + slot).
        On(0x69, static ai => { ai.Battle.Damage[ai.Slot].Amount = 0; ai.Battle.Damage[ai.Slot].Type = 4; });
        // 8007e6f0: cell[c] = cell[a] - cell[b].
        On(0x6b, static ai => ai.Cells(ai.C) = unchecked(ai.Cells(ai.A) - ai.Cells(ai.B)));
        // 8007e7c0: the event program's halfword bank ([800d3278] + 0x394 + a*2) = b, nothing else. The event reads it
        // when the battle loop next calls it (80071e14, 80072110, 80079db0; XenogearsCombatRules.OfferEvent).
        On(0x70, static ai =>
        {
            var script = ai.Battle.Script ?? throw ai.Error("the encounter has no battle event state for the variable write");
            script.Variables[ai.A] = (short)ai.B;
        });
        // 8007e7e4: for the three party entities, b != 0 sets and b == 0 clears bit 800c3468[a + 7] (0x8000 >> (a + 7))
        // of the command word +7a.
        On(0x71, static ai =>
        {
            int index = ai.A + 7;
            if (index >= 16) throw ai.Error($"command bit {index} reads past the 16-entry bit table 800c3468");
            int bit = 0x8000 >> index;
            for (int slot = 0; slot < 3; slot++)
            {
                var record = ai.Entity(slot); if (record is null) continue;
                record.CommandsEnabled = ai.B != 0 ? record.CommandsEnabled | bit : record.CommandsEnabled & ~bit;
            }
        });
        // 8007e8ac: the first byte of formation route (a, b) ([800d3364] + a*64 + b*8 + 0x140) = c; a zero byte is
        // an open route between the two rows.
        On(0x72, static ai =>
        {
            if (ai.A >= 8 || ai.B >= 8) throw ai.Error("formation route outside the eight rows of the table");
            ai.Battle.AccessibleRows[ai.A, ai.B] = ai.C == 0;
        });
        // 8007e8e0: 800d2dc0 = (first combatant in word[a]) + 1, the actor the turn selector 800723e0 takes next.
        On(0x73, static ai => ai.Battle.Timing.ForcedActor = FirstMasked(ai.Words(ai.A)) + 1);
        // 8007e934 -> 80078508: every slot reloads its readiness.
        On(0x74, static ai => ai.Execute(new CombatCommand(CombatOperation.ReloadAllReadiness)));
        return table;
    }

    private static Func<EnemyAiInterpreter, bool>?[] BuildClauses()
    {
        var table = new Func<EnemyAiInterpreter, bool>?[0x1c];
        void On(int code, Func<EnemyAiInterpreter, bool> handler)
        {
            if (table[code - 0x80] is not null) throw new InvalidOperationException($"Enemy AI clause {code:x2} already has a handler.");
            table[code - 0x80] = handler;
        }
        // 8007f928 (80, 9a): true.
        On(0x80, static _ => true);
        On(0x9a, static _ => true);
        // Unsigned comparisons of byte[a] (800d3430), word[a] (800d3420) and cell[a] (800d3410) with a literal or a
        // second variable of the same bank.
        On(0x81, static ai => ai.Bytes(ai.A) == ai.B);                       // 8007e954
        On(0x82, static ai => ai.Words(ai.A) == ai.Literal);                 // 8007e98c
        On(0x83, static ai => ai.Bytes(ai.A) <= ai.B);                       // 8007e9d0
        On(0x84, static ai => ai.Words(ai.A) <= ai.Literal);                 // 8007ea08
        On(0x85, static ai => ai.Bytes(ai.A) >= ai.B);                       // 8007ea4c
        On(0x86, static ai => ai.Words(ai.A) >= ai.Literal);                 // 8007ea84
        On(0x87, static ai => ai.Bytes(ai.A) == ai.Bytes(ai.B));             // 8007eac8
        On(0x88, static ai => ai.Words(ai.A) == ai.Words(ai.B));             // 8007eb08
        On(0x89, static ai => ai.Bytes(ai.A) <= ai.Bytes(ai.B));             // 8007eb50
        On(0x8a, static ai => ai.Words(ai.A) <= ai.Words(ai.B));             // 8007eb90
        On(0x8b, static ai => (ai.Bytes(ai.A) & ai.B) != 0);                 // 8007ebd8
        On(0x8c, static ai => (ai.Words(ai.A) & ai.Literal) != 0);           // 8007ec10
        On(0x8d, static ai => (ai.Bytes(ai.A) & ai.Bytes(ai.B)) != 0);       // 8007ec54
        On(0x8e, static ai => (ai.Words(ai.A) & ai.Words(ai.B)) != 0);       // 8007ec94
        On(0x8f, static ai => ai.Bytes(ai.A) != ai.B);                       // 8007ecdc
        On(0x90, static ai => ai.Words(ai.A) != ai.Literal);                 // 8007ed14
        On(0x91, static ai => ai.Bytes(ai.A) != ai.Bytes(ai.B));             // 8007ed58
        On(0x92, static ai => ai.Words(ai.A) != ai.Words(ai.B));             // 8007ed98
        On(0x93, static ai => ai.Cells(ai.A) == ai.Cells(ai.B));             // 8007ede0
        On(0x94, static ai => unchecked((uint)ai.Cells(ai.A) <= (uint)ai.Cells(ai.B))); // 8007ee28
        // 8007ef44: the acting enemy's placement byte 800c3eb7 >> 7 (the reserve bit).
        On(0x9b, static ai => ai.Self.Reserve);
        return table;
    }

    // ---- helpers shared by the handlers ----------------------------------------------------------------------------

    private int ReadByteProperty(int slot, int selector) => Entity(slot) is { } record ? EntityRecordFields.ReadByte(record, EntityRecordFields.ByteOffset(selector)) : 0;
    private int ReadWordProperty(int slot, int selector) => Entity(slot) is { } record ? EntityRecordFields.ReadWord(record, EntityRecordFields.WordOffset(selector)) : 0;

    /// <summary>A store into another combatant's record; the sentinel and an empty slot have no owner.</summary>
    private Action<Action<CharacterState>> WriteEntity(int slot) => write =>
    {
        var record = Entity(slot) ?? throw Error($"store into entity {slot}, which holds no combatant");
        write(record);
    };

    /// <summary>Entity +7c of a slot (zero for an empty slot).</summary>
    private int Status7c(int slot) => Entity(slot)?.Status7c ?? 0;

    /// <summary>Filled, placed (800c3eb7 zero) and entity +7c without c000 (8007d610, 8007e234, 8007e334).</summary>
    private bool Standing(int slot) => Battle[slot].Filled && Battle[slot].HiddenState == 0 && (Battle[slot].Character.Status7c & 0xc000) == 0;

    private void StandingMask(int first, int end)
    {
        int mask = 0;
        for (int slot = first; slot < end; slot++)
        {
            if (!Standing(slot)) continue;
            if (B == 1 && !Battle[slot].Mounted || B == 2 && Battle[slot].Mounted) continue;
            mask |= Mask(slot);
        }
        Words(A) = (ushort)mask;
    }

    private void ChooseTarget(bool mounted, TargetRow row) =>
        Execute(new CombatCommand(CombatOperation.ChooseTarget, Self, Variable: A, Mounted: mounted, AllowProtected: B != 0, TargetRow: row));

    /// <summary>8007c040/8007c33c/8007cb20: collect, then 8001bd40(0, count - 1) picks one (no draw for one).</summary>
    private void ChooseEnemy(Func<EnemyAiInterpreter, int, bool> placement)
    {
        Words(A) = 0;
        Span<int> candidates = stackalloc int[8];
        int count = 0;
        for (int slot = 3; slot < BattleState.SlotCount; slot++)
            if (Eligible(slot, B != 0) && placement(this, slot)) candidates[count++] = slot;
        if (count == 0) return;
        Words(A) = (ushort)Mask(candidates[World.RandomRange(0, count - 1)]);
    }

    /// <summary>8007c678/8007d6a8: the party slot with the lowest value (unsigned, &lt;= so a later slot wins ties)
    /// passing 8007a628(slot, b), mounted for 5a; index 0 when none passes.</summary>
    private void Lowest(Func<CharacterState, uint> value, bool mounted, int first, int end)
    {
        uint lowest = mounted ? uint.MaxValue : 0xffff;
        int chosen = 0;
        for (int slot = first; slot < end; slot++)
        {
            if (!Eligible(slot, B != 0) || mounted && !Battle[slot].Mounted) continue;
            uint current = value(Battle[slot].Character);
            if (current > lowest) continue;
            lowest = current; chosen = slot;
        }
        Words(A) = (ushort)Mask(chosen);
    }
}
