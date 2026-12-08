// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Xeno.Disc;

/// <summary>
/// The one decoder of the 40-byte battle calculation record (battle bank directory 12 file 1: part 3 the common enemy
/// records, part 4 + character the on-foot records, part 16 + Gear the Gear records; 801e54e0..801e55f8 copies them).
/// It names the result kind byte +16h through the on-foot result table (dispatcher 80094310) or, for a mounted attacker
/// (80094230 -> 8009c198), the Gear result table 800c34dc, with the operands each handler reads. A record whose handler
/// or operands the typed rules do not model is not decoded: <see cref="Decode"/> returns the reason instead, and the
/// encounter keeps that record absent, so using it is refused rather than approximated.
/// Output is the operation object <c>AttackProfile.Import</c> binds (field names are its contract).
/// </summary>
public static class BattleAttackRecord
{
    public const int Size = 40;
    /// <summary>The record flags a Gear result may carry: 100h (the dispatcher's cast roll), 1, 2000h and 8000h (bits the
    /// Gear path 8009c198 never tests).</summary>
    private const int GearDispatcherFlags = 0xa101;

    public sealed record Decoded(string Operation, IReadOnlyList<(string Name, int Value)> Fields)
    {
        public void Write(Utf8JsonWriter writer)
        {
            writer.WriteStartObject(); writer.WriteString("operation", Operation);
            foreach (var (name, value) in Fields) writer.WriteNumber(name, value);
            writer.WriteEndObject();
        }
    }

    /// <summary>The bytes the evaluation's last step copies to 800d2ca4..a7 (80099fb0 on foot, 8009c9c4 for a Gear):
    /// record +20h..+23h, published to an enemy target's reaction inputs (80079840).</summary>
    public static ReadOnlySpan<byte> Descriptor(ReadOnlySpan<byte> record) => record.Slice(0x20, 4);

    /// <summary>Decode one record; <paramref name="reason"/> says why a record has no modelled handler.</summary>
    public static Decoded? Decode(ReadOnlySpan<byte> attack, bool mounted, out string? reason)
    {
        if (attack.Length != Size) { reason = "Invalid original attack record length."; return null; }
        (var decoded, reason) = Decode(attack, mounted);
        // 8009c28c..8009c2b4 (a Gear) and 80094310..80094344 (on foot): the dispatcher clears the failed-cast byte 800d2dc4
        // and, for a command-loadout-1 attacker and record flag 100h, rolls 80096824 against the Ether (+5bh) plus the
        // record's +14h, whatever the kind.
        if (decoded != null && (U16(attack, 10) & 0x100) != 0 && !System.Linq.Enumerable.Any(decoded.Fields, field => field.Name == "cast_bonus"))
            decoded = decoded with { Fields = [.. decoded.Fields, ("cast_bonus", attack[0x14])] };
        return decoded;
    }

    private static (Decoded?, string?) Decode(ReadOnlySpan<byte> attack, bool mounted)
    {
        int flags = U16(attack, 10), kind = attack[0x16];
        var fields = new List<(string, int)>();
        (Decoded?, string?) Make(string operation) => (new(operation, fields), null);
        if (mounted && kind == 1)
        {
            // 8009d354 -> 8009dbfc: every group/mask pair is the selector's (XenogearsCombatRules.GearStatus); groups 0ch/0dh
            // store a damage result (8009e0e0..8009e184: 800c34b0 + 5fa0h = 0, + 5f6ch = Gear +60h / mask or Gear +60h - 1).
            int group = attack[0x1d], mask = U16(attack, 0x1e);
            if ((flags & ~GearDispatcherFlags) != 0) return (null, $"Gear status record flags {flags:x4} besides a101h (8009c198).");
            if (group == 0x0c && mask == 0) return (null, "Gear status group 0ch divides by a zero mask (8009e110 divu).");
            fields.Add(("power", attack[0x11])); fields.Add(("accuracy", (sbyte)attack[0x1c])); fields.Add(("group", group)); fields.Add(("mask", mask));
            return Make("gear_status");
        }
        // 8009e268: the recipient Gear's armour-loss byte (+99h) is cleared; no result is stored (800c34b0 + 5fa0h stays 0).
        // The Gear dispatcher (8009c198) reads only flag 100h (the cast roll 80096824 for command loadout 1, also 8009ac48)
        // and, with no result, 800h / 4000h (the status selector 8009dbfc); flags 1, 2000h and 8000h are menu, on-foot
        // counterattack (800968c0, which the Gear path 8009c198..8009e868 never calls) and target bits it never tests.
        if (mounted && kind == 2 && (flags & ~GearDispatcherFlags) == 0) return Make("gear_defence_restore");
        // 8009e278 (Fix Frame HP): the recipient's special-options byte (+4fh) times its maximum HP (+64h) / 10. The handler
        // reads no flag; the dispatcher's flag reads are those above.
        if (mounted && kind == 3 && (flags & ~GearDispatcherFlags) == 0) return Make("gear_frame_repair");
        if (mounted && kind == 4 && flags == 0) { fields.Add(("power", attack[0x11])); return Make("gear_repair"); } // 8009e2ec
        // 8009e3c8 (table 800c34dc entry 5): the recipient's attack level (entity +148h, through 800c3d60) becomes 4 and its
        // mode-4 turn count (entity +162h) 3; no result is stored. The handler reads no record byte or flag.
        if (mounted && kind == 5 && (flags & ~GearDispatcherFlags) == 0) return Make("gear_mode4");
        if (mounted && kind is 6 or 7 && flags == 0)
        {
            // 8009e410 / 8009e48c: result 0ah removes, 0bh restores power/20 of the recipient's fuel capacity.
            fields.Add(("power", attack[0x11])); fields.Add(("stat_selector", kind == 6 ? 10 : 11)); return Make("gear_fuel");
        }
        // 8009e508: the recipient Gear's conditions +7ch lose 7f4h (Gear +7ch &= f80bh) and its pilot entity's command word
        // +7ah loses 20h (800c3e34 +7ah &= ffdfh); no result is stored.
        if (mounted && kind == 8 && flags == 0) return Make("gear_status_clear");
        if (mounted && kind == 9 && flags == 0 && attack[0x1a] < 8 && attack[0x18] <= 1 && (attack[0x1a] != 0 || attack[0x11] > 0))
        {
            // Gear result table 800c34dc entry 9 is 80096018, the on-foot kind 4 handler itself (see below): it reads the
            // mounted bit (entity +15ah bit 80h) and the Gear records 800d2d6c / 800d2dc8 the Gear dispatcher set up.
            fields.Add(("power", attack[0x11])); fields.Add(("stat_selector", attack[0x1a])); fields.Add(("accuracy", attack[0x1c])); fields.Add(("accuracy_mode", attack[0x18]));
            return Make("resource_damage");
        }
        // 8009e364 (table 800c34dc entry 10): the recipient's result is type 2 (800c34b0 + 5fa0h) with the amount the
        // attacker entity's Ether byte (800c3e00 +5bh) times the record's power +11h, a full word (+5f6ch); it reads no flag.
        if (mounted && kind == 10 && (flags & ~GearDispatcherFlags) == 0) { fields.Add(("power", attack[0x11])); return Make("gear_ether_repair"); }
        if (mounted && kind != 0) return (null, $"Unconverted Gear attack result kind {kind}.");
        // 80094310 consumes the ether flag 100h before the result call only for a command-loadout-1 attacker (cast roll
        // 80096824); healing 80095690 reads only the power byte +11h, so an ether healing record is the ordinary kind 1.
        // Status clear 80095bac reads no flag either (only accuracy +1ch and the bits of +1dh), so an ether kind 5 is the
        // ordinary one; the post-hit step's ether branch (80094828) is shared with every ether record.
        // Recovery 800957d8 reads the ether flag only through 8009ac48(recipient, 1) (see below), and never the failed-cast
        // byte, so an ether kind 6 is the ordinary one with that call.
        if ((flags & 0x100) != 0 && kind is not (0 or 1 or 2 or 5 or 6)) return (null, "Unconverted ether result kind.");
        if (kind == 0)
        {
            // An ether record's power mode +1ah: 1 is the Ether term (80097340), 2 the Ether term times power/20 (80097394);
            // its defence mode +1bh: 0 defence plus armour, where the ether flag skips the +84h bit 100h boost
            // (8009768c..800976c8, 800977bc), 1 the Ether defence (800977c4).
            if ((flags & 0x100) != 0 && (attack[0x1a] is not (1 or 2) || attack[0x1b] > 1)) return (null, "Unconverted ether power or defence selector.");
            // On foot an element's low nibble reaches only the element modifier 80096494; bits 10h / 20h also run the
            // status writes of 80095178..80095300, which are unported on foot.
            if ((flags & 0x100) == 0 && (attack[0x1a] == 1 || attack[0x1b] != 0 || (attack[0x22] & 0x30) != 0 && !mounted)) return (null, "Unverified physical stat or element selector.");
            // Flag 2000h is read only by the counterattack step 800968c0; 20h zeroes the attack term (800972f4); 800h on
            // foot runs the weapon status selector 80095b44 after the post-hit step 800946f4 with group +1dh / mask +1eh.
            // Flag 40h is read only by the on-foot hit roll (80096aec: a recipient with entity flag 80h at +15ah is missed).
            // Power components +10h: 80096fbc sums the attacker's weapon powers for bits 80h/40h/20h/10h/08h into stack bytes
            // sp+10h..14h, which it fills from the entity's four weapon slots on foot (80097088..800970b8, sp+10h..13h) and
            // from the Gear's three weapons mounted (80097000..80097030, sp+10h..12h); bits 07h are read by no handler (the
            // only other readers are the loadout-4 ammunition tests 80096b68/80096ba4 and 8009d4f0/8009d518: 80h, 10h, 20h).
            // A bit naming an unfilled stack byte (08h on foot, 18h mounted) only matters where the sum is used: power mode
            // 0 (800973cc) and mode 2 without the ether flag (800973a0); mode 1 (80097340) and an ether mode 2 (80097394)
            // replace it with the Ether term.
            int components = attack[0x10];
            bool sumUsed = attack[0x1a] == 0 || attack[0x1a] == 2 && (flags & 0x100) == 0;
            // A Gear's flag 4000h runs the status selector 8009dbfc(0) after a type-0 result (8009c3f8..8009c410) with the
            // record's accuracy +1ch, group +1dh, mask +1eh and power +11h as the duration (which of 800h / 4000h wins when
            // both are set is the program's: BattleProgramVariants.GearRecordRiderFirst).
            // On foot, flags 4000h (the record's status rider), 4 (the 6eh status clear) and 80h (the rider on the attacker) run
            // after a type-0 result (80094550..80094588; the rebalanced dispatcher adds 80h, 80095be0) with accuracy +1ch, group
            // +1dh, mask +1eh, and the power +11h or (rebalanced, flags 480h) +12h as the duration; flag 8 is the rebalanced
            // routine's pierce (8009536c). The rules refuse 80h and 8 on a retail program.
            if ((flags & ~(mounted ? 0xfd21 : 0xfded)) != 0 || sumUsed && (components & (mounted ? 0x18 : 0x08)) != 0 || attack[0x1a] > 2 || attack[0x1b] > 1 || (attack[0x22] & ~0x3f) != 0)
                return (null, "Physical record requires another weapon, element or damage handler.");
            fields.Add(("power", attack[0x11])); fields.Add(("hit_modifier", (sbyte)attack[0x15]));
            if (flags != 0) fields.Add(("attack_flags", flags));
            if (attack[0x10] != 0) fields.Add(("power_components", attack[0x10]));
            if (attack[0x1a] != 0) fields.Add(("power_mode", attack[0x1a]));
            if (attack[0x1b] != 0) fields.Add(("defence_mode", attack[0x1b]));
            if (attack[0x22] != 0) fields.Add(("element", attack[0x22]));
            if (mounted && U16(attack, 8) != 0) fields.Add(("resist_mask", U16(attack, 8)));
            if ((flags & 0x800) != 0 && !mounted) { fields.Add(("post_group", attack[0x1d])); fields.Add(("post_mask", U16(attack, 0x1e))); }
            if ((flags & 0x4084) != 0 && !mounted)
            {
                fields.Add(("rider_accuracy", attack[0x1c])); fields.Add(("rider_group", attack[0x1d])); fields.Add(("rider_mask", U16(attack, 0x1e)));
                fields.Add(("rider_duration", attack[0x12]));
            }
            if (mounted && (flags & 0x4000) != 0)
            {
                if (attack[0x1d] == 0x0c && U16(attack, 0x1e) == 0) return (null, "Gear status group 0ch divides by a zero mask (8009e110 divu).");
                fields.Add(("rider_accuracy", (sbyte)attack[0x1c])); fields.Add(("rider_group", attack[0x1d])); fields.Add(("rider_mask", U16(attack, 0x1e)));
            }
            return Make("physical");
        }
        if (kind == 3)
        {
            int chanceMode = attack[0x18], mode = attack[0x1a];
            if (chanceMode > 1 || mode is not (0 or 1 or 2 or 3 or 5)) return (null, "Unverified drain accuracy/stat selector.");
            fields.Add(("power", attack[0x11])); fields.Add(("accuracy", attack[0x1c])); fields.Add(("accuracy_mode", chanceMode)); fields.Add(("stat_selector", mode));
            return Make("drain");
        }
        if (kind == 2 && ((flags & ~0x4480) == 0 || flags is 0x0101 or 0x8101))
        {
            // A group of 10 or more skips both of 80097964's tables (80097a04, 80097bd0) and 8009b684's (8009b688): the call
            // succeeds with no bit, notice or timer (800995a0 keeps none). The Perfect Works Chu-Chu record 23 (group c0h,
            // mask 0) is one. Groups 1, 3, 4, 6 and 8 have table entries the rules do not model.
            if ((flags & 0x100) != 0 && attack[0x1d] is not (0 or 2 or 5 or 7 or 9 or >= 10)) return (null, "Unconverted Ether status group.");
            // 80095a78: 80097964(accuracy +1ch, group +1dh, mask +1eh), then 800995a0 stores duration 5 (flag 4000h) or the power.
            fields.Add(("power", attack[0x11])); fields.Add(("accuracy", attack[0x1c])); fields.Add(("group", attack[0x1d])); fields.Add(("mask", U16(attack, 0x1e)));
            if (flags != 0) fields.Add(("attack_flags", flags));
            if ((flags & 0x480) != 0) fields.Add(("duration", attack[0x12]));
            if ((flags & 0x100) != 0) fields.Add(("cast_bonus", attack[0x14]));
            return Make("status");
        }
        if (kind == 1) { fields.Add(("power", attack[0x11])); return Make("healing"); }
        if (kind == 6 && (flags & ~0x8101) == 0)
        {
            // 800957d8: flags 1 and 8000h are menu and target bits; 100h feeds the cast roll (80094310, loadout 1) and the
            // recipient call 8009ac48(slot, 1) at 80095814, which acts only for an ether record.
            fields.Add(("power", attack[0x11])); if (flags != 0) fields.Add(("attack_flags", flags));
            return Make("recovery");
        }
        if (kind == 7 && flags == 0) { fields.Add(("power", attack[0x11])); return Make("gear_repair"); }
        if (kind == 4 && attack[0x1a] < 8 && attack[0x18] <= 1 && (attack[0x1a] != 0 || attack[0x11] > 0))
        {
            // 80096018: accuracy mode 0 reads the attacker's +60h, 1 the record's +1ch; selectors 0-7 are the table 800703a0.
            fields.Add(("power", attack[0x11])); fields.Add(("stat_selector", attack[0x1a])); fields.Add(("accuracy", attack[0x1c])); fields.Add(("accuracy_mode", attack[0x18]));
            return Make("resource_damage");
        }
        if (kind == 5 && (flags & ~0x8101) == 0)
        {
            // 80095bac: one rand()%100 draw against accuracy +1ch, then the bits of +1dh clear the target's own words.
            // Flags 1 and 8000h are menu and target bits; 100h only feeds the cast roll of 80094310 (loadout 1).
            fields.Add(("accuracy", attack[0x1c])); fields.Add(("mask", attack[0x1d]));
            if ((flags & 0x100) != 0) fields.Add(("cast_bonus", attack[0x14]));
            return Make("status_clear");
        }
        return (null, $"Unconverted attack result kind {kind}.");
    }

    private static int U16(ReadOnlySpan<byte> data, int offset) => XenoBinary.U16(data, offset);
}
