// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Xeno.Disc;

/// <summary>One fighter the battle loader seats from the live party (801e53dc): its character, its live Gear
/// assignment (record byte +a0h, -1 for none) and whether its party slot rides that Gear (state+22b1+n, 801e40d4).</summary>
public readonly record struct BattleFighter(int Character, int Gear, bool Mounted);

/// <summary>
/// Everything <c>BattleEncounter</c> reads about one formation, decoded from the disc at load time into the encounter's
/// source shape: the formation row, enemy records and arena layout (<see cref="BattleSource"/>), every fighter's attack
/// banks (<see cref="BattleBank"/>, <see cref="BattleAttackRecord"/>), the overlay's control, chain and Deathblow tables
/// (<see cref="BattleOverlayTables"/>), the consumables, the Result tables and the cursor colours of the executable.
/// Enemy decisions are not part of it: the enemy AI interpreter runs the set's programs (<c>EnemyAiInterpreter</c>).
/// The party is the live party: <paramref name="fighters"/> come from the campaign, and each fighter gets both of its
/// banks, as the loader copies them (801e54e0..801e55f8).
/// </summary>
public static class BattleEncounterSource
{
    public const int KernelDirectory = 16, KernelFile = 1;
    /// <summary>Formation flag 10h (801e5384): party slot 0 fights beside two guest Gears. 801e5490..801e54a0 seats
    /// character 10 in battle slots 1 and 2, 801e5534..801e5548 gives both Gear 11h.</summary>
    public const int EscortFlag = 0x10, EscortCharacter = 10, EscortGear = 0x11;
    /// <summary>Result delivery: drop class n goes to inventory bank DropCategories[n] (the Result commit 801e42c4).</summary>
    public static readonly int[] DropCategories = [1, 2, 0, 3, 4];

    public static JsonDocument Build(XenoDisc disc, int field, int formationIndex, IReadOnlyList<BattleFighter> fighters, Func<int, byte?>? aboveUnpack = null) =>
        Build(disc, field, FieldArchive.Load(disc, field).Encounters, formationIndex, fighters, aboveUnpack);

    /// <summary>The same over the formation buffer 800658dc as its starter filled it (a field's encounter section, a world-map
    /// region's block); <paramref name="field"/> only names the battle.</summary>
    public static JsonDocument Build(XenoDisc disc, int field, byte[] encounters, int formationIndex, IReadOnlyList<BattleFighter> fighters, Func<int, byte?>? aboveUnpack = null)
    {
        var source = BattleSource.Load(disc, BattleArenaSource.Formation(encounters, formationIndex));
        var f = source.Formation; bool escort = (f.Flags & EscortFlag) != 0;
        if (fighters.Count is < 1 or > 3) throw new ArgumentException($"A battle seats one to three fighters, not {fighters.Count}.");
        if (escort && (fighters.Count != 1 || !fighters[0].Mounted)) throw new ArgumentException("A guest-Gear formation seats party slot 0 alone, mounted (801e4120).");
        var bank = new BattleBank(disc); var overlay = new BattleOverlayTables(disc); var kernel = disc.DirectoryFile(KernelDirectory, KernelFile); GearKernelRecords.Register(kernel);
        bool anyOnFoot = false;
        foreach (var fighter in fighters) anyOnFoot |= !fighter.Mounted;
        for (int index = 0; index < 8; index++) anyOnFoot |= f.HasEnemy(index) && !f.EnemyMounted(index);
        var layout = BattleLayout.Read(source.ArenaConfiguration, anyOnFoot);

        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("schema", 1); w.WriteNumber("field", field); w.WriteNumber("formation", formationIndex); w.WriteNumber("formation_flags", f.Flags);
            w.WriteStartArray("party_rows"); for (int slot = 0; slot < 3; slot++) w.WriteNumberValue(f.PartyRow(slot)); w.WriteEndArray();
            WriteEnemies(w, source);
            WriteLayout(w, layout);
            WriteEnemyAttacks(w, source, bank.CommonAttacks);
            var kits = new List<(int Character, int Gear)>();
            foreach (var fighter in fighters) { kits.Add((fighter.Character, -1)); if (fighter.Gear >= 0) kits.Add((fighter.Character, fighter.Gear)); }
            if (escort) kits.Add((EscortCharacter, EscortGear));
            var chain = overlay.BasicChain();
            w.WriteStartArray("party_attacks");
            var seen = new HashSet<(int, int)>();
            foreach (var (character, gear) in kits) if (seen.Add((character, gear))) WriteKit(w, overlay, chain, character, gear, gear >= 0 ? bank.GearAttacks(gear) : bank.CharacterAttacks(character));
            w.WriteEndArray();
            WriteRecordDelays(w, bank, fighters, escort, aboveUnpack);
            w.WriteStartArray("attack_chain"); foreach (byte entry in chain) w.WriteNumberValue(entry); w.WriteEndArray();
            var (patterns, rows) = overlay.DeathblowPatterns();
            w.WriteStartObject("deathblow_patterns");
            w.WriteStartArray("patterns"); foreach (var pattern in patterns) { w.WriteStartArray(); foreach (int code in pattern) w.WriteNumberValue(code); w.WriteEndArray(); } w.WriteEndArray();
            w.WriteStartArray("rows"); foreach (int row in rows) w.WriteNumberValue(row); w.WriteEndArray();
            w.WriteEndObject();
            WriteControls(w, overlay, disc.Executable());
            var items = bank.Items; if (items.Length < BattleBank.ItemCount * BattleBank.ItemSize) throw new InvalidDataException("Truncated consumable table.");
            // The rest of part 2 lies past the 48 records at 800d2500: the patched on-foot driver (8009b368) reads the byte at
            // +0ch of row (ammunition - 32h) as the element of Billy's ammunition.
            w.WriteStartArray("ammunition_elements");
            for (int at = BattleBank.ItemCount * BattleBank.ItemSize + 0xc; at < items.Length; at += BattleBank.ItemSize) w.WriteNumberValue(items[at]);
            w.WriteEndArray();
            w.WriteStartArray("items");
            for (int index = 0; index < BattleBank.ItemCount; index++) { w.WriteStartArray(); for (int at = 0; at < BattleBank.ItemSize; at++) w.WriteNumberValue(items[index * BattleBank.ItemSize + at]); w.WriteEndArray(); }
            w.WriteEndArray();
            w.WriteStartObject("results");
            BattleResultTables.Write(w, BattleResultTables.Load(disc));
            // Bit 8000h of the kernel's word +22b6h is an installed battle rule (the campaign owns only bits 1000h-4000h).
            w.WriteBoolean("standard_progression", (BinaryPrimitives.ReadUInt16LittleEndian(kernel.AsSpan(0x22b6)) & 0x8000) != 0);
            w.WriteBoolean("silent_result", (f.Flags & 8) != 0);
            w.WriteStartArray("categories"); foreach (int category in DropCategories) w.WriteNumberValue(category); w.WriteEndArray();
            w.WriteEndObject();
            if (escort) WriteEscort(w, kernel);
            w.WriteStartObject("source"); w.WriteNumber("enemy_set", f.EnemySet); w.WriteBoolean("event_enabled", f.EventEnabled); w.WriteBoolean("disc", true); w.WriteEndObject();
            w.WriteEndObject();
        }
        return JsonDocument.Parse(stream.ToArray());
    }

    private static void WriteEnemies(Utf8JsonWriter w, BattleSource source)
    {
        var f = source.Formation;
        w.WriteStartArray("enemies");
        for (int index = 0; index < 8; index++)
        {
            if (!f.HasEnemy(index)) continue;
            if (f.EnemyType(index) >= EnemyRecord.Count) throw new InvalidDataException($"Formation enemy {index} names type {f.EnemyType(index)} of an eight-type set.");
            var enemy = source.Enemies[f.EnemyType(index)];
            if (f.EnemyMounted(index) && (enemy.Gear[0x99] != 0 || enemy.Gear[4] != 0)) throw new NotSupportedException($"Enemy set {f.EnemySet} type {enemy.Type}: the Gear record's armour-loss (+99h) or ammunition (+4) byte has no modelled rule.");
            w.WriteStartObject(); w.WriteNumber("slot", 3 + index); w.WriteNumber("type", enemy.Type); w.WriteNumber("row", f.EnemyRow(index)); w.WriteBoolean("hidden", f.EnemyHidden(index)); w.WriteBoolean("mounted", f.EnemyMounted(index));
            using (var fields = CharacterRecordLayout.Fields(enemy.Character, enemy.Gear)) { w.WritePropertyName("character"); fields.WriteTo(w); }
            w.WriteNumber("exp", enemy.Exp); w.WriteNumber("gold", enemy.Gold); w.WriteNumber("entity_flags", enemy.EntityFlags); w.WriteNumber("stop_ticks", enemy.StopTicks);
            w.WriteStartArray("status_timers"); foreach (byte t in enemy.StatusTimers) w.WriteNumberValue(t); w.WriteEndArray();
            w.WriteStartArray("drops"); for (int p = 0; p < 2; p++) { var (c, i, k) = enemy.Drop(p); w.WriteStartObject(); w.WriteNumber("category", k); w.WriteNumber("item", i); w.WriteNumber("chance", c); w.WriteEndObject(); } w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WritePoint(Utf8JsonWriter w, double x, double z) { w.WriteStartObject(); w.WriteNumber("x", x); w.WriteNumber("y", 0); w.WriteNumber("z", z); w.WriteEndObject(); }

    private static void WriteLayout(Utf8JsonWriter w, BattleLayout layout)
    {
        w.WriteStartArray("positions"); foreach (var row in layout.Positions) { w.WriteStartArray(); foreach (var (x, z) in row) WritePoint(w, x, z); w.WriteEndArray(); } w.WriteEndArray();
        w.WriteStartArray("gear_positions"); foreach (var row in layout.GearPositions) { w.WriteStartArray(); foreach (var (x, z) in row) WritePoint(w, x, z); w.WriteEndArray(); } w.WriteEndArray();
        w.WriteStartArray("routes");
        foreach (var origin in layout.Routes)
        {
            w.WriteStartArray();
            foreach (var route in origin) { w.WriteStartArray(); foreach (var (x, z, jump) in route) { w.WriteStartObject(); w.WritePropertyName("position"); WritePoint(w, x, z); w.WriteNumber("animation", jump ? 3 : 2); w.WriteEndObject(); } w.WriteEndArray(); }
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteStartArray("accessible"); foreach (var origin in layout.Accessible) { w.WriteStartArray(); foreach (bool a in origin) w.WriteBooleanValue(a); w.WriteEndArray(); } w.WriteEndArray();
    }

    /// <summary>Decode every record of a bank; absent (null) where the record has no modelled handler.</summary>
    private static BattleAttackRecord.Decoded?[] DecodeAll(byte[] records, bool mounted)
    {
        var decoded = new BattleAttackRecord.Decoded?[records.Length / BattleAttackRecord.Size];
        for (int index = 0; index < decoded.Length; index++) decoded[index] = BattleAttackRecord.Decode(Record(records, index), mounted, out _);
        return decoded;
    }
    private static ReadOnlySpan<byte> Record(byte[] records, int index) => records.AsSpan(index * BattleAttackRecord.Size, BattleAttackRecord.Size);

    private static void WriteRecords(Utf8JsonWriter w, string name, string descriptors, byte[] records, BattleAttackRecord.Decoded?[] decoded)
    {
        w.WriteStartArray(name); foreach (var record in decoded) if (record == null) w.WriteNullValue(); else record.Write(w); w.WriteEndArray();
        w.WriteStartArray(descriptors);
        for (int index = 0; index < decoded.Length; index++)
        {
            if (decoded[index] == null) { w.WriteNullValue(); continue; }
            w.WriteStartArray(); foreach (byte value in BattleAttackRecord.Descriptor(Record(records, index))) w.WriteNumberValue(value); w.WriteEndArray();
        }
        w.WriteEndArray();
    }

    /// <summary>The common bank serves every enemy: an on-foot attacker's records through the on-foot result table, a
    /// mounted attacker's through the Gear table (80094230 -> 8009c198), whose basic records 0..2 become 15..17 against a
    /// recipient on foot (8009ca90).</summary>
    private static void WriteEnemyAttacks(Utf8JsonWriter w, BattleSource source, byte[] common)
    {
        WriteRecords(w, "enemy_attacks", "enemy_attack_descriptors", common, DecodeAll(common, false));
        bool mounted = false; for (int index = 0; index < 8; index++) mounted |= source.Formation.HasEnemy(index) && source.Formation.EnemyMounted(index);
        if (mounted) WriteRecords(w, "enemy_gear_attacks", "enemy_gear_attack_descriptors", common, DecodeAll(common, true));
    }

    /// <summary>
    /// "record_delays": byte 27h (signed) of the 240 attack records 801e54e0..801e5600 copies for the three party slots: each
    /// seated character's on-foot bank (5f0h bytes from bank part 4 + character) to [800c34b0] + 1058h + slot*5f0h, and the
    /// Gear bank of the entity's Gear byte (an ff byte reads Gear 0, 801e5554..801e5568; party slots 1 and 2 of a guest-Gear
    /// formation take Gear 11h, 801e5520..801e5548) to + 2228h + slot*690h. A slot without a character (7fh) is skipped and
    /// keeps the battle BSS's zero (0). The reload 80098af8 reads them (XenogearsCombatRules.ReloadValue).
    /// </summary>
    private static void WriteRecordDelays(Utf8JsonWriter w, BattleBank bank, IReadOnlyList<BattleFighter> fighters, bool escort, Func<int, byte?>? above)
    {
        const int Foot = 38, Gear = 42, Size = BattleAttackRecord.Size;
        var delays = new sbyte?[BattleRecordDelayLayout.RecordDelayCount];
        for (int slot = 0; slot < 3; slot++)
        {
            // 801e5488..801e54ac: a guest-Gear formation seats the guest character in party slots 1 and 2.
            int character = slot < fighters.Count ? fighters[slot].Character : escort ? EscortCharacter : -1;
            if (character < 0)
            {
                // 801e54e8: an empty slot (7fh) is skipped; its two copies keep the battle BSS's zero (the module clear
                // 80019560; the retail sandbox's loader run on 247.15 with two fighters leaves slot 2's banks all zero).
                for (int record = 0; record < Foot; record++) delays[slot * Foot + record] = 0;
                for (int record = 0; record < Gear; record++) delays[3 * Foot + slot * Gear + record] = 0;
                continue;
            }
            int gear = escort && slot > 0 ? EscortGear : slot < fighters.Count && fighters[slot].Gear is >= 0 and < 0xff ? fighters[slot].Gear : 0;
            byte[] foot = bank.CharacterAttacks(character), gears = bank.GearAttacks(gear);
            for (int record = 0; record < Foot; record++) delays[slot * Foot + record] = CopiedByte(foot, record * Size + 0x27, above);
            for (int record = 0; record < Gear; record++) delays[3 * Foot + slot * Gear + record] = CopiedByte(gears, record * Size + 0x27, above);
        }
        // 801e561c..801e5640: the common attack bank (directory word +10h, bank part 3) copied 1f40h bytes to + 35d8h, right
        // after the Gear banks (800d02c0).
        byte[] common = bank.CommonAttacks;
        for (int record = 0; record < BattleRecordDelayLayout.CommonRecords; record++)
            delays[BattleRecordDelayLayout.PartyRecordDelays + record] = CopiedByte(common, record * Size + 0x27, above);
        w.WriteStartArray("record_delays"); foreach (sbyte? delay in delays) { if (delay is { } known) w.WriteNumberValue(known); else w.WriteNullValue(); } w.WriteEndArray();
    }

    /// <summary>
    /// Byte <paramref name="at"/> of the loader's fixed-size copy (5f0h, 690h, 1f40h) of an unpacked bank. 80032e88 unpacks
    /// into a mode-1 block of the unpacked length (rounded to 4) taken from the top of the free heap, right under the
    /// entry's piece buffer (retail sandbox, 247.15 / 268.14), so past the bank the copy reads the rounding (an earlier
    /// unpack's bytes), the 8-byte heap header (absolute addresses), then the block above: <paramref name="above"/> gives
    /// its byte at an offset (the standard entry's piece buffer, Xeno.Combat.BattleEntryCapture.Byte; null when the battle
    /// start laid none out or the byte is not decided). Null where none of that is modelled; the reload 80098af8 refuses it.
    /// </summary>
    private static sbyte? CopiedByte(byte[] bank, int at, Func<int, byte?>? above)
    {
        if (at < bank.Length) return unchecked((sbyte)bank[at]);
        int past = at - ((bank.Length + 3) & ~3) - 8;
        return past >= 0 && above?.Invoke(past) is { } value ? unchecked((sbyte)value) : null;
    }

    private static void WriteKit(Utf8JsonWriter w, BattleOverlayTables overlay, byte[] chain, int character, int gear, byte[] records)
    {
        bool mounted = gear >= 0; var decoded = DecodeAll(records, mounted); int count = decoded.Length;
        int Byte(int index, int offset) => records[index * BattleAttackRecord.Size + offset];
        int U16(int index, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(records.AsSpan(index * BattleAttackRecord.Size + offset));
        w.WriteStartObject(); w.WriteNumber("character", character); w.WriteNumber("gear", gear);
        WriteRecords(w, "records", "descriptors", records, decoded);
        // Techniques: on foot, ability n of ability word 1 is record 22+n (8008b28c menu, 8008ae68 queue) and its drawing
        // number is that record index (8008ae4c..8008b004); mounted, ability n of ability word 3 is record 21+n (8008aed4).
        w.WriteStartArray("techniques");
        for (int ability = 0; ability < 16; ability++)
        {
            int index = (mounted ? 21 : 22) + ability;
            if (index >= count || decoded[index] == null) continue;
            w.WriteStartObject(); w.WriteNumber("ability", ability); w.WriteNumber("record", index);
            w.WriteNumber("animation", mounted ? Byte(index, 2) : index); w.WriteNumber("cost", Byte(index, 0x13)); w.WriteNumber("descriptor", U16(index, 0));
            if (mounted) w.WriteNumber("prepare", -1);
            else { var (effect, prepare) = overlay.TechniqueDrawing(character, index); w.WriteNumber("effect", effect); w.WriteNumber("prepare", prepare); }
            w.WriteEndObject();
        }
        w.WriteEndArray();
        if (mounted)
        {
            // Special Options 0..3 are records 37..40 (8008cfb8 lists, 8008cde4 queues); fuel cost +24h; disable bits of the
            // command word +7ah (800c324e..323a). An option whose record does not decode stays listed, uninstalled.
            int[] disable = [4, 2, 1, 0x1000];
            if (count >= 41)
            {
                w.WriteStartArray("special_options");
                for (int option = 0; option < 4; option++)
                {
                    int index = 37 + option; bool empty = true; foreach (byte value in Record(records, index)) empty &= value == 0;
                    if (empty) { w.WriteNullValue(); continue; }
                    w.WriteStartObject(); w.WriteNumber("option", option); w.WriteNumber("record", index); w.WriteNumber("animation", Byte(index, 2)); w.WriteNumber("descriptor", U16(index, 0));
                    w.WriteNumber("cost", U16(index, 0x24)); w.WriteNumber("disable", disable[option]);
                    if (decoded[index] == null) { BattleAttackRecord.Decode(Record(records, index), true, out var reason); w.WriteBoolean("installed", false); w.WriteString("reason", reason); }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            // 8009a2d4 copies the fuel word +24h of the first fifteen slot records; 80083948 selects 3+3*tier+input.
            w.WriteStartArray("gear_attacks");
            for (int index = 0; index < 15; index++) { w.WriteStartObject(); w.WriteNumber("record", index); w.WriteNumber("animation", Byte(index, 2)); w.WriteNumber("fuel", U16(index, 0x24)); w.WriteEndObject(); }
            w.WriteEndArray();
            // Records 15..17: the basic records 0..2 and the mode-4 records 12..14 against a recipient on foot (8009ca90);
            // their animation byte +2 becomes the action's kind (8009c418..8009c428 -> 800d2c98 -> 80087e24).
            if (count >= 18) { w.WriteStartArray("gear_foot_animations"); for (int index = 15; index < 18; index++) w.WriteNumberValue(Byte(index, 2)); w.WriteEndArray(); }
        }
        else
        {
            // On-foot Deathblow rows 0..6 are records 7..13 (80087af0 queues chain-1 for chain row+8); the queued action and
            // drawing number is the same index. A row whose record has no modelled handler is not installed.
            w.WriteStartArray("foot_deathblows");
            for (int row = 0; row < 7; row++) { w.WriteStartObject(); w.WriteNumber("row", row); w.WriteNumber("record", 7 + row); w.WriteNumber("animation", 7 + row); w.WriteNumber("combo_cost", Byte(7 + row, 0x17)); w.WriteBoolean("installed", 7 + row < count && decoded[7 + row] != null); w.WriteEndObject(); }
            w.WriteEndArray();
        }
        // Gear inputs: step 0 costs nothing (action_points -1), record = input, fuel +24h; on foot the basic chain names the
        // next row (one-based record) and the input's AP is input+1.
        w.WriteStartArray("inputs");
        for (int step = 0; step < 8; step++)
        {
            w.WriteStartArray();
            for (int input = 0; input < 3; input++)
            {
                int next = chain[step * 3 + input];
                w.WriteStartObject();
                w.WriteNumber("record", mounted ? input : next - 1); w.WriteNumber("animation", mounted ? Byte(input, 2) : next - 1);
                w.WriteNumber("action_points", mounted ? step == 0 ? -1 : 0 : input + 1); w.WriteNumber("fuel", mounted ? U16(input, 0x24) : 0);
                w.WriteNumber("next_chain", mounted ? 0 : next); w.WriteBoolean("relocate", !mounted);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>Command loadouts (overlay templates), the circle-menu routes (the ring handlers' branches, <see cref="MenuRoutes"/>)
    /// and the target cursor's 64 colours: the executable's sine table at 800523f0, (s + 4096) >> 6 plus 128, clamped.</summary>
    private static void WriteControls(Utf8JsonWriter w, BattleOverlayTables overlay, byte[] executable)
    {
        w.WriteStartObject("controls");
        // Per party character (801e5014's rule for character 7) the sixteen loadouts' mappings.
        w.WriteStartArray("loadouts");
        for (int character = 0; character < Xeno.Disc.BattleOverlayTables.PartyCharacters; character++)
        {
            w.WriteStartArray();
            foreach (var row in overlay.Loadouts(character)) { w.WriteStartArray(); foreach (int entry in row) w.WriteNumberValue(entry); w.WriteEndArray(); }
            w.WriteEndArray();
        }
        w.WriteEndArray();
        w.WriteStartObject("routes");
        foreach (var (menu, directions) in MenuRoutes)
        {
            w.WriteStartArray(menu.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var route in directions) { w.WriteStartArray(); foreach (int value in route) w.WriteNumberValue(value); w.WriteEndArray(); }
            w.WriteEndArray();
        }
        w.WriteEndObject();
        int sineOffset = XenoExecutable.FileOffset(executable, 0x800523f0u);
        w.WriteStartArray("marker_colors");
        for (int phase = 0; phase < 64; phase++)
        {
            int at = sineOffset + phase * 64 * 4;
            w.WriteNumberValue(Math.Min(255, ((BinaryPrimitives.ReadInt16LittleEndian(executable.AsSpan(at)) + 4096) >> 6) + 128));
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>
    /// The circle menus' directional routes (right, down, left, up): destination and the command-word bit that disables it,
    /// then the alternate destination taken when it is disabled. On-foot ring pages 1-4/7-10; Gear ring handlers 800829f4,
    /// 80082bb0, 80082d4c, 80082f7c, 800830a8, 80083340, 80083580, 80083748 (pages 10h-13h, 15h-18h).
    /// </summary>
    public static readonly (int Menu, int[][] Directions)[] MenuRoutes =
    [
        (1, [[7, 0x400], [2, 0x10], [3, 0], [4, 0x20, 10, 0x100]]),
        (2, [[1, 0x40, 7, 0x400], [8, 0x10], [3, 0], [4, 0x20, 10, 0x100]]),
        (3, [[1, 0x40, 7, 0x400], [2, 0x10], [9, 0x80], [4, 0x20, 10, 0x100]]),
        (4, [[1, 0x40, 7, 0x400], [2, 0x10], [3, 0], [10, 0x100]]),
        (7, [[1, 0x40], [8, 0x10], [9, 0x80, 3, 0], [10, 0x100, 4, 0x20]]),
        (8, [[7, 0x400, 1, 0x40], [2, 0x10], [9, 0x80, 3, 0], [10, 0x100, 4, 0x20]]),
        (9, [[7, 0x400, 1, 0x40], [8, 0x10], [3, 0], [10, 0x100, 4, 0x20]]),
        (10, [[7, 0x400, 1, 0x40], [8, 0x10], [9, 0x80, 3, 0], [4, 0x20]]),
        (0x10, [[0x15, 4], [0x11, 8], [0x12, 0], [0x13, 0x200, 0x18, 0x800]]),
        (0x11, [[0x10, 0x40], [0x16, 8], [0x12, 0], [0x13, 0x200, 0x18, 0x800]]),
        (0x12, [[0x10, 0x40], [0x11, 8], [0x17, 0x80], [0x13, 0x200, 0x18, 0x800]]),
        (0x13, [[0x10, 0x40], [0x11, 8], [0x12, 0], [0x18, 0x800]]),
        (0x15, [[0x10, 0x40], [0x16, 8], [0x17, 0x80, 0x12, 0], [0x18, 0x800, 0x13, 0x200]]),
        (0x16, [[0x15, 4, 0x10, 0x40], [0x11, 8], [0x17, 0x80, 0x12, 0], [0x18, 0x800, 0x13, 0x200]]),
        (0x17, [[0x15, 4, 0x10, 0x40], [0x16, 8], [0x12, 0], [0x18, 0x800, 0x13, 0x200]]),
        (0x18, [[0x15, 4, 0x10, 0x40], [0x16, 8], [0x17, 0x80, 0x12, 0], [0x13, 0x200]]),
    ];

    /// <summary>Formation flag 10h: the guests' Gear record is the kernel New Game block's (state+978h + 11h*0a4h; no
    /// roster owns Gear 11h) and 8009b098 overwrites both guest entities: HP and maximum HP 100, hit 20, evade 15, enabled
    /// commands 1fbfh, Gear attack-level ceiling 0.</summary>
    private static void WriteEscort(Utf8JsonWriter w, byte[] kernel)
    {
        w.WriteStartObject("escort");
        w.WriteStartArray("slots"); w.WriteNumberValue(1); w.WriteNumberValue(2); w.WriteEndArray();
        w.WriteNumber("character", EscortCharacter); w.WriteNumber("gear", EscortGear);
        int at = 0x978 + EscortGear * CharacterRecordLayout.Size;
        using (var record = CharacterRecordLayout.Fields(kernel.AsSpan(at, CharacterRecordLayout.Size), kernel.AsSpan(at, CharacterRecordLayout.Size)))
        {
            w.WriteStartObject("gear_record");
            foreach (var field in record.RootElement.EnumerateObject()) if (field.Name.StartsWith("gear_", StringComparison.Ordinal)) field.WriteTo(w);
            w.WriteEndObject();
        }
        w.WriteStartObject("record");
        w.WriteNumber("hp", 100); w.WriteNumber("max_hp", 100); w.WriteNumber("hit", 20); w.WriteNumber("evade", 15); w.WriteNumber("commands_enabled", 0x1fbf); w.WriteNumber("max_attack_level", 0);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}

/// <summary>Layout of the reload-delay table (byte 27h of each copied attack record): per party slot the on-foot bank
/// (5f0h copy, 38 records) and the Gear bank (690h copy, 42 records), then the common attack bank (200 records at 800d02c0).</summary>
public static class BattleRecordDelayLayout
{
    public const int FootRecords = 38, GearRecords = 42, CommonRecords = 200, PartyRecordDelays = 3 * (FootRecords + GearRecords),
        RecordDelayCount = PartyRecordDelays + CommonRecords;
}
